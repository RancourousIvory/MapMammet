using System;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Lumina.Excel.Sheets;
using MapMammet.Classes;

namespace MapMammet.Controllers;

/// <summary>
/// Lets other plugins put markers on the map. The calls are described in IPC.md; keep the two in step, and raise
/// <see cref="ApiVersion"/> when a change would break a caller.
/// </summary>
public sealed class IpcController : IDisposable
{
    public const int ApiVersion = 1;

    private const string Prefix = "MapMammet.";

    private readonly ICallGateProvider<int> apiVersion = Service.PluginInterface.GetIpcProvider<int>($"{Prefix}ApiVersion");
    private readonly ICallGateProvider<string, string, int> addMarkers = Service.PluginInterface.GetIpcProvider<string, string, int>($"{Prefix}AddMarkers");
    private readonly ICallGateProvider<string, string, int> setMarkers = Service.PluginInterface.GetIpcProvider<string, string, int>($"{Prefix}SetMarkers");
    private readonly ICallGateProvider<string, string, bool> removeMarker = Service.PluginInterface.GetIpcProvider<string, string, bool>($"{Prefix}RemoveMarker");
    private readonly ICallGateProvider<string, int> clearMarkers = Service.PluginInterface.GetIpcProvider<string, int>($"{Prefix}ClearMarkers");
    private readonly ICallGateProvider<object?> ready = Service.PluginInterface.GetIpcProvider<object?>($"{Prefix}Ready");
    private readonly ICallGateProvider<object?> closing = Service.PluginInterface.GetIpcProvider<object?>($"{Prefix}Closing");

    public MarkerStore Markers { get; } = new(FindMap, IsUsableIcon);

    public IpcController()
    {
        apiVersion.RegisterFunc(() => ApiVersion);
        addMarkers.RegisterFunc((source, json) => Add(source, json, false));
        setMarkers.RegisterFunc((source, json) => Add(source, json, true));
        removeMarker.RegisterFunc((source, id) => source is not null && id is not null && Markers.Remove(source, id));
        clearMarkers.RegisterFunc(source => source is null ? 0 : Markers.Clear(source));

        Service.PluginInterface.ActivePluginsChanged += OnActivePluginsChanged;
    }

    /// <summary> Tells other plugins the calls work. Send once everything else has loaded. </summary>
    public void AnnounceReady() => Send(ready);

    public void Dispose()
    {
        Service.PluginInterface.ActivePluginsChanged -= OnActivePluginsChanged;

        Send(closing);

        apiVersion.UnregisterFunc();
        addMarkers.UnregisterFunc();
        setMarkers.UnregisterFunc();
        removeMarker.UnregisterFunc();
        clearMarkers.UnregisterFunc();
    }

    // Returns -1 when the call itself was wrong, so callers can tell that from an empty result.
    private int Add(string? source, string? json, bool replaceAll)
    {
        // Only checks that the plugin is installed: one that is still loading doesn't count as loaded yet.
        if (source is null || !Service.PluginInterface.InstalledPlugins.Any(plugin => plugin.InternalName == source)) {
            Service.Log.Warning($"[IPC] Markers refused: '{source}' isn't the internal name of an installed plugin.");
            return -1;
        }

        try {
            var accepted = Markers.Add(source, json ?? string.Empty, replaceAll);
            Service.Log.Debug($"[IPC] {source} {(replaceAll ? "set" : "added")} {accepted} markers.");
            return accepted;
        }
        catch (JsonException e) {
            Service.Log.Warning($"[IPC] Markers from {source} refused: {e.Message}");
            return -1;
        }
    }

    // A plugin that is turned off can't clear its own markers any more.
    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs args)
    {
        if (args.Kind is not PluginListInvalidationKind.Unloaded) return;

        foreach (var name in args.AffectedInternalNames) {
            Markers.Clear(name);
        }
    }

    // A listener's error must not stop this plugin from loading or unloading.
    private static void Send(ICallGateProvider<object?> message)
    {
        try {
            message.SendMessage();
        }
        catch (Exception e) {
            Service.Log.Warning(e, "[IPC] Another plugin failed to handle a message.");
        }
    }

    internal static MapScale? FindMap(uint mapId)
        => mapId is not 0 && Service.DataManager.GetExcelSheet<Map>().TryGetRow(mapId, out var map)
            ? new MapScale(map.SizeFactor, map.OffsetX, map.OffsetY)
            : null;

    private static bool IsUsableIcon(uint iconId)
        => !DrawHelpers.IsDisallowedIcon(iconId) && Service.TextureProvider.TryGetIconPath(iconId, out _);
}
