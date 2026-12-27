using System;
using System.IO;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Data.Files;
using MapMammet.Classes;

namespace MapMammet.MapRenderer;

public unsafe partial class MapRenderer : IDisposable
{
    public static float Scale
    {
        get => System.SystemConfig.MapScale;
        set => System.SystemConfig.MapScale = value;
    }

    public Vector2 DrawOffset { get; set; }
    public Vector2 DrawPosition { get; private set; }

    // Markers, offsets and fog all assume a 2048x2048 map, so every map texture is drawn at that size
    // whatever its real resolution (HD texture mods).
    private static readonly Vector2 MapTextureSize = new(2048.0f, 2048.0f);

    private const int MaxBlendAttempts = 3;
    private const int BlendRetryDelayMs = 2000;

    // Only touched on the draw thread, except completedBlend (handed over from the loader task, under blendLock)
    // and blendGeneration.
    private readonly object blendLock = new();
    private IDalamudTextureWrap? blendedTexture;
    private string blendKey = string.Empty;
    private bool blendLoading;
    private bool blendFailed;
    private int blendAttempts;
    private long blendRetryAt;
    private long blendGeneration;
    private BlendResult? completedBlend;

    public MapRenderer()
    {
        LoadFogHooks();
    }

    public void Dispose()
    {
        UnloadFogHooks();

        Interlocked.Increment(ref blendGeneration);
        Interlocked.Increment(ref fogGeneration);
        TakeCompletedBlend()?.Texture?.Dispose();
        SwapBlendedTexture(null);
        SwapFogTexture(null);
    }

    public void CenterOnGameObject(IGameObject obj) => CenterOnCoordinate(new Vector2(obj.Position.X, obj.Position.Z));

    public void CenterOnCoordinate(Vector2 coord) => DrawOffset = -coord * DrawHelpers.GetMapScaleFactor() + DrawHelpers.GetMapOffsetVector();

    public void DrawBaseTexture()
    {
        UpdateScaleLimits();
        UpdateDrawOffset();

        DrawBackgroundTexture();
    }

    public void DrawDynamicElements()
    {
        DrawFogOfWar();
        DrawMapMarkers();
    }

    private void UpdateScaleLimits() => Scale = Math.Clamp(Scale, 0.05f, 20.0f);

    private void UpdateDrawOffset()
    {
        var childCenterOffset = ImGui.GetContentRegionAvail() / 2.0f;
        var mapCenterOffset = new Vector2(1024.0f, 1024.0f) * Scale;

        DrawPosition = childCenterOffset - mapCenterOffset + DrawOffset * Scale;
    }

    private void DrawBackgroundTexture()
    {
        var fgTexPath = $"{AgentMap.Instance()->SelectedMapPath.ToString()}.tex";
        var hasBackground = AgentMap.Instance()->SelectedMapBgPath.Length is not 0;
        var bgTexPath = hasBackground ? $"{AgentMap.Instance()->SelectedMapBgPath.ToString()}.tex" : string.Empty;
        var key = $"{bgTexPath}|{fgTexPath}";

        AdoptCompletedBlend();

        if (blendKey != key) {
            // Map changed: invalidate in-flight loads and fog that belongs to the previous map.
            Interlocked.Increment(ref blendGeneration);
            SwapFogTexture(null);
            ResetFogState();
            SwapBlendedTexture(null);
            blendKey = key;
            blendAttempts = 0;
            blendLoading = false;
            blendFailed = false;
            blendRetryAt = 0;
        }

        if (!hasBackground) {
            // Foreground-only maps go straight to the GPU, which handles BC1 transparency correctly.
            DrawGameTexture(fgTexPath);
            return;
        }

        if (blendedTexture is null && !blendLoading && !blendFailed && Environment.TickCount64 >= blendRetryAt) {
            StartBlendLoad(key, bgTexPath, fgTexPath);
        }

        if (blendedTexture is { } texture) {
            DrawMapTexture(texture);
        }
        else if (blendLoading && blendAttempts is 1) {
            // Show the parchment for the moment the blend takes. The unblended foreground has very different
            // colours and would flash on every map change.
            DrawGameTexture(bgTexPath);
        }
        else {
            // The blend failed or is being retried: the plain map is better than an empty window.
            DrawGameTexture(fgTexPath);
        }
    }

    private void DrawGameTexture(string texPath)
    {
        if (Service.TextureProvider.GetFromGame(texPath).GetWrapOrDefault() is { } texture) {
            DrawMapTexture(texture);
        }
        else {
            // Always submit an item: the window checks whether the last item (the map) is hovered.
            ImGui.SetCursorPos(DrawPosition);
            ImGui.Dummy(MapTextureSize * Scale);
        }
    }

    private void DrawMapTexture(IDalamudTextureWrap texture)
    {
        ImGui.SetCursorPos(DrawPosition);
        ImGui.Image(texture.Handle, MapTextureSize * Scale);
    }

    private void StartBlendLoad(string key, string bgTexPath, string fgTexPath)
    {
        blendLoading = true;
        blendAttempts++;

        var generation = Volatile.Read(ref blendGeneration);
        var attempt = blendAttempts;

        Task.Run(() => {
            IDalamudTextureWrap? texture = null;
            Exception? error = null;

            try {
                texture = LoadTexture(bgTexPath, fgTexPath);
            }
            catch (Exception e) {
                error = e;
            }

            if (texture is null) {
                Service.Log.Warning(error, $"[Map Mammet] Failed to build map background for {key} (attempt {attempt}/{MaxBlendAttempts})");
            }

            lock (blendLock) {
                // The map changed or the plugin unloaded meanwhile. Nobody will pick this up, and it must not
                // replace a newer result that is waiting.
                if (Volatile.Read(ref blendGeneration) != generation) {
                    texture?.Dispose();
                    return;
                }

                completedBlend?.Texture?.Dispose();
                completedBlend = new BlendResult(generation, key, texture);
            }
        });
    }

    private BlendResult? TakeCompletedBlend()
    {
        lock (blendLock) {
            var result = completedBlend;
            completedBlend = null;
            return result;
        }
    }

    private void AdoptCompletedBlend()
    {
        if (TakeCompletedBlend() is not { } result) return;

        if (result.Generation != Volatile.Read(ref blendGeneration) || result.Key != blendKey) {
            result.Texture?.Dispose();
            return;
        }

        blendLoading = false;

        if (result.Texture is not null) {
            SwapBlendedTexture(result.Texture);
        }
        else if (blendAttempts >= MaxBlendAttempts) {
            // Give up on blending for this map; the plain map texture keeps being drawn.
            blendFailed = true;
        }
        else {
            blendRetryAt = Environment.TickCount64 + BlendRetryDelayMs;
        }
    }

    private void SwapBlendedTexture(IDalamudTextureWrap? texture)
    {
        // Dalamud defers the actual release of a disposed wrap to the end of the frame, so this is safe mid-draw.
        var old = blendedTexture;
        blendedTexture = texture;
        if (!ReferenceEquals(old, texture)) old?.Dispose();
    }

    /// <summary>
    /// Runs on the thread pool: only uses the path snapshot taken on the draw thread.
    /// </summary>
    private static IDalamudTextureWrap? LoadTexture(string bgTexPath, string fgTexPath)
    {
        var bgFile = GetTexFile(bgTexPath);
        var fgFile = GetTexFile(fgTexPath);

        if (bgFile is null || fgFile is null) return null;

        var blended = MapTextureDecoder.Blend(MapTextureDecoder.Decode(bgFile), MapTextureDecoder.Decode(fgFile));

        return Service.TextureProvider.CreateFromRaw(RawImageSpecification.Rgba32(blended.Width, blended.Height), blended.Pixels);
    }

    private static TexFile? GetTexFile(string rawPath)
    {
        var path = Service.TextureSubstitutionProvider.GetSubstitutedPath(rawPath);

        try {
            var file = Path.IsPathRooted(path)
                ? Service.DataManager.GameData.GetFileFromDisk<TexFile>(path)
                : Service.DataManager.GetFile<TexFile>(path);

            if (file is not null) return file;
        }
        catch (Exception e) {
            Service.Log.Warning(e, $"[Map Mammet] Failed to read map texture {path}");
        }

        // A texture mod can point at a missing or unreadable file; fall back to the game's own texture.
        if (path != rawPath) {
            Service.Log.Warning($"[Map Mammet] Replacement for {rawPath} could not be loaded, using the original texture.");
            return Service.DataManager.GetFile<TexFile>(rawPath);
        }

        return null;
    }

    private sealed record BlendResult(long Generation, string Key, IDalamudTextureWrap? Texture);

    private void DrawMapMarkers()
    {
        DrawStaticMapMarkers();
        DrawDynamicMarkers();
        DrawGameObjects();
        DrawGroupMembers();
        DrawTemporaryMarkers();
        DrawGatheringMarkers();
        DrawFieldMarkers();
        DrawPluginMarkers();
        DrawPlayer();
        DrawStaticTextMarkers();
        DrawFlag();
    }
}