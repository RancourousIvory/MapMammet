using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Utility.Signatures;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiLib.Classes;
using TerraFX.Interop.DirectX;

namespace MapMammet.MapRenderer;

public unsafe partial class MapRenderer
{
    private delegate void ImmediateContextProcessCommands(ImmediateContext* commands, RenderCommandBufferGroup* bufferGroup, uint a3);

    [Signature("E8 ?? ?? ?? ?? 48 8B 4B 30 FF 15 ?? ?? ?? ??", DetourName = nameof(OnImmediateContextProcessCommands))]
    private readonly Hook<ImmediateContextProcessCommands>? immediateContextProcessCommandsHook = null;

    private const int MaxMaskAttempts = 10;
    private const int MaskDelayMs = 200;

    // The draw code, the render hook and the fog task share this state. Results and failures carry the generation
    // they were made for, so nothing from the previous map can apply to the current one.
    private volatile bool requestUpdatedMaskingTexture;
    private int maskAttempts;
    private long fogGeneration;
    private long fogFailedGeneration = -1;

    private bool FogFailed => Volatile.Read(ref fogFailedGeneration) == Volatile.Read(ref fogGeneration);

    private IDalamudTextureWrap? fogTexture;
    private int lastKnownDiscoveryFlags;
    private readonly Stopwatch textureLoadStopwatch = new();

    private static int CurrentDiscoveryFlags => AtkStage.Instance()->GetNumberArrayData(NumberArrayType.AreaMap2)->IntArray[2];

    private void LoadFogHooks()
    {
        Service.Hooker.InitializeFromAttributes(this);
        immediateContextProcessCommandsHook?.Enable();
    }

    private void UnloadFogHooks()
    {
        immediateContextProcessCommandsHook?.Dispose();
    }

    private void OnImmediateContextProcessCommands(ImmediateContext* commands, RenderCommandBufferGroup* bufferGroup, uint a3) =>
        HookSafety.ExecuteSafe(() =>
        {
            // Delay by a certain amount of time because the game hasn't loaded the new mask texture yet.
            if (requestUpdatedMaskingTexture && textureLoadStopwatch is { IsRunning: true, ElapsedMilliseconds: > MaskDelayMs }) {
                var generation = Volatile.Read(ref fogGeneration);
                var bgTexPath = $"{AgentMap.Instance()->SelectedMapBgPath.ToString()}.tex";
                var mask = GetPrebakedTextureBytes();
                maskAttempts++;

                if (Volatile.Read(ref fogGeneration) != generation) {
                    // The map changed while reading; the new map has its own request pending.
                }
                else if (mask is not null) {
                    requestUpdatedMaskingTexture = false;
                    textureLoadStopwatch.Stop();

                    Task.Run(() => LoadFogTexture(mask, bgTexPath, generation));
                }
                else if (maskAttempts >= MaxMaskAttempts) {
                    // The native map's discovery mask is unavailable. Show the map without fog rather than
                    // leaving it covered by the plain parchment background indefinitely.
                    Service.Log.Warning("[Map Mammet] Could not read the fog of war mask, showing the map without fog.");
                    requestUpdatedMaskingTexture = false;
                    textureLoadStopwatch.Stop();
                    Volatile.Write(ref fogFailedGeneration, generation);
                }
                else {
                    textureLoadStopwatch.Restart();
                }
            }

            immediateContextProcessCommandsHook!.Original(commands, bufferGroup, a3);
        }, Service.Log, "Exception during OnImmediateContextProcessCommands");

    private void ResetFogState()
    {
        Interlocked.Increment(ref fogGeneration);
        // Force a fresh mask for the new map even if its discovery flags happen to equal the previous map's.
        lastKnownDiscoveryFlags = int.MinValue;
        requestUpdatedMaskingTexture = false;
        textureLoadStopwatch.Stop();
        maskAttempts = 0;
    }

    private void SwapFogTexture(IDalamudTextureWrap? texture)
    {
        // Dalamud defers the actual release of a disposed wrap to the end of the frame, so this is safe from any thread.
        var old = Interlocked.Exchange(ref fogTexture, texture);
        if (!ReferenceEquals(old, texture)) old?.Dispose();
    }

    private void DrawFogOfWar()
    {
        if (!System.SystemConfig.ShowFogOfWar) return;
        if (CurrentDiscoveryFlags == AgentMap.Instance()->SelectedMapDiscoveryFlag) return;
        if (CurrentDiscoveryFlags == -1) return;
        if (AgentMap.Instance()->SelectedMapBgPath.Length is 0) return; // No parchment to build fog from.

        var flagsChanged = lastKnownDiscoveryFlags != CurrentDiscoveryFlags;
        lastKnownDiscoveryFlags = CurrentDiscoveryFlags;

        if (flagsChanged) {
            Service.Log.Debug("[Fog of War] Discovery Bits Changed, updating fog texture.");
            Interlocked.Increment(ref fogGeneration);
            SwapFogTexture(null);
            maskAttempts = 0;
            requestUpdatedMaskingTexture = true;
            textureLoadStopwatch.Restart();
        }

        if (FogFailed) return;

        if (Volatile.Read(ref fogTexture) is { } texture) {
            DrawMapTexture(texture);
        }
        else if (Service.TextureProvider.GetFromGame($"{AgentMap.Instance()->SelectedMapBgPath.ToString()}.tex").GetWrapOrDefault() is { } background) {
            // Cover the map while the fog is being calculated so unexplored areas are not revealed.
            DrawMapTexture(background);
        }
    }

    private void LoadFogTexture(MaskTexture mask, string bgTexPath, long generation)
    {
        try {
            if (Volatile.Read(ref fogGeneration) != generation) return;

            var bgFile = GetTexFile(bgTexPath);

            if (bgFile is null) {
                Service.Log.Warning($"[Map Mammet] Failed to load fog background {bgTexPath}, showing the map without fog.");
                Volatile.Write(ref fogFailedGeneration, generation);
                return;
            }

            var timer = Stopwatch.StartNew();
            var fog = BuildFog(MapTextureDecoder.Decode(bgFile), mask);
            Service.Log.Debug($"Fog of War Calculated in {timer.ElapsedMilliseconds} ms");

            if (Volatile.Read(ref fogGeneration) != generation) return;

            var texture = Service.TextureProvider.CreateFromRaw(RawImageSpecification.Rgba32(fog.Width, fog.Height), fog.Pixels);

            if (Volatile.Read(ref fogGeneration) != generation) {
                texture.Dispose();
                return;
            }

            SwapFogTexture(texture);
        }
        catch (Exception e) {
            Service.Log.Warning(e, "[Map Mammet] Failed to build the fog of war texture, showing the map without fog.");
            Volatile.Write(ref fogFailedGeneration, generation);
        }
    }

    /// <summary>
    /// Builds the fog overlay: the background texture, visible only where the discovery mask says the area is unexplored.
    /// The low-resolution mask (typically 128x128) is stretched over the full texture and its edges softened.
    /// </summary>
    private static RgbaImage BuildFog(RgbaImage background, MaskTexture mask)
    {
        var width = background.Width;
        var height = background.Height;
        var pixels = background.Pixels;

        // Coverage per pixel, from the blocky upscaled mask.
        var coverage = new byte[width * height];

        Parallel.For(0, height, y => {
            var maskY = (int)((long)y * mask.Height / height);

            for (var x = 0; x < width; x++) {
                var maskX = (int)((long)x * mask.Width / width);
                var maskIndex = maskY * mask.RowPitch + maskX * 4;

                coverage[x + y * width] = Math.Max(mask.Pixels[maskIndex + 0], Math.Max(mask.Pixels[maskIndex + 1], mask.Pixels[maskIndex + 2]));
            }
        });

        // Separable box blur; the radius scales with the texture so HD textures look the same.
        var radius = Math.Max(1, 8 * width / 2048);
        var blurred = BoxBlur(BoxBlur(coverage, width, height, radius, horizontal: true), width, height, radius, horizontal: false);

        Parallel.For(0, height, y => {
            for (var x = 0; x < width; x++) {
                var index = x + y * width;

                // Keep fully covered pixels solid, and never make transparent background pixels opaque.
                var alpha = coverage[index] is 255 ? (byte)255 : blurred[index];
                pixels[index * 4 + 3] = Math.Min(alpha, pixels[index * 4 + 3]);
            }
        });

        return background;
    }

    private static byte[] BoxBlur(byte[] source, int width, int height, int radius, bool horizontal)
    {
        var result = new byte[source.Length];
        var lines = horizontal ? height : width;
        var length = horizontal ? width : height;

        Parallel.For(0, lines, line => {
            int At(int i) => horizontal ? i + line * width : line + i * width;

            var sum = 0;
            var count = 0;

            for (var i = 0; i < Math.Min(radius, length); i++) {
                sum += source[At(i)];
                count++;
            }

            for (var i = 0; i < length; i++) {
                var add = i + radius;
                var remove = i - radius - 1;

                if (add < length) {
                    sum += source[At(add)];
                    count++;
                }

                if (remove >= 0) {
                    sum -= source[At(remove)];
                    count--;
                }

                result[At(i)] = (byte)(sum / count);
            }
        });

        return result;
    }

    private sealed record MaskTexture(byte[] Pixels, int Width, int Height, int RowPitch);

    private static MaskTexture? GetPrebakedTextureBytes()
    {
        var addon = Service.GameGui.GetAddonByName<AddonAreaMap>("AreaMap");
        if (addon is null) return null;

        var componentMap = (void*)Marshal.ReadIntPtr((nint)addon, 0x430);
        if (componentMap is null) return null;

        var texturePointer = (Texture*)Marshal.ReadIntPtr((nint)componentMap, 0x270);
        if (texturePointer is null) return null;

        var device = (ID3D11Device*)Service.PluginInterface.UiBuilder.DeviceHandle;
        var texture = (ID3D11Texture2D*)texturePointer->D3D11Texture2D;
        if (texture is null) return null;

        D3D11_TEXTURE2D_DESC description;
        texture->GetDesc(&description);

        description.ArraySize = 1;
        description.BindFlags = 0;
        description.MipLevels = 1;
        description.MiscFlags = 0;
        description.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
        description.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;

        ID3D11Texture2D* stagingTexture;
        if (device->CreateTexture2D(&description, null, &stagingTexture) < 0)
            return null;

        ID3D11DeviceContext* context;
        device->GetImmediateContext(&context);

        context->CopyResource((ID3D11Resource*)stagingTexture, (ID3D11Resource*)texture);

        D3D11_MAPPED_SUBRESOURCE mapped;
        if (context->Map((ID3D11Resource*)stagingTexture, 0, D3D11_MAP.D3D11_MAP_READ, 0, &mapped) < 0) {
            context->Release();
            stagingTexture->Release();
            return null;
        }

        var bufferSize = (int)(description.Height * mapped.RowPitch);
        var pixelData = new byte[bufferSize];

        Marshal.Copy((IntPtr)mapped.pData, pixelData, 0, bufferSize);

        context->Unmap((ID3D11Resource*)stagingTexture, 0);
        context->Release();
        stagingTexture->Release();

        if (description.Width is 0 || description.Height is 0 || mapped.RowPitch < description.Width * 4) return null;

        return new MaskTexture(pixelData, (int)description.Width, (int)description.Height, (int)mapped.RowPitch);
    }
}
