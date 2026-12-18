using System;
using System.IO;
using System.Linq;
using Dalamud.Interface.ImGuiNotification;

namespace MapMammet.Data;

/// <summary>
/// Helps players who come from the original Mappy: both plugins use the same settings files, in their own folders.
/// </summary>
public static class OriginalMappy
{
    private const string InternalName = "Mappy";

    private static readonly string[] SettingsFiles = ["System.config.json", "Icons.config.json", "Flags.data.json"];

    /// <summary>
    /// On the first start, copies Mappy's settings. Never changes Mappy's own files, and never replaces existing settings.
    /// </summary>
    public static void ImportSettings()
    {
        try {
            var target = Service.PluginInterface.ConfigDirectory;
            if (target.Parent is null || SettingsFiles.Any(file => File.Exists(Path.Combine(target.FullName, file)))) return;

            var source = Path.Combine(target.Parent.FullName, InternalName);
            var files = SettingsFiles.Where(file => File.Exists(Path.Combine(source, file))).ToList();
            if (files.Count is 0) return;

            target.Create();
            foreach (var file in files) {
                File.Copy(Path.Combine(source, file), Path.Combine(target.FullName, file));
            }

            Notify(NotificationType.Success, "Copied your settings from Mappy.");
        }
        catch (Exception e) {
            Service.Log.Warning(e, "Could not copy the settings from Mappy, starting with the defaults where needed.");
        }
    }

    public static void WarnIfEnabled()
    {
        if (!Service.PluginInterface.InstalledPlugins.Any(plugin => plugin is { InternalName: InternalName, IsLoaded: true })) return;

        Notify(NotificationType.Warning, "Mappy is enabled too. Both plugins replace the map, so disable one of them.");
    }

    private static void Notify(NotificationType type, string text) => Service.NotificationManager.AddNotification(new Notification
    {
        Title = "Map Mammet",
        Type = type,
        Content = text,
    });
}
