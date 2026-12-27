using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using MapMammet.Classes;

namespace MapMammet.Controllers;

/// <summary>
/// Shows marks from Hunt Helper and Hunt Alerts. Only listens and reads: it never changes anything in either plugin.
/// </summary>
public sealed class HuntController : IDisposable
{
    public const string HuntHelperSource = "Hunt Helper";
    public const string HuntAlertsSource = "Hunt Alerts";

    private const long UpdateIntervalMs = 2000;

    private readonly ICallGateSubscriber<List<HuntHelperMob>> getTrainList = Service.PluginInterface.GetIpcSubscriber<List<HuntHelperMob>>("HH.GetTrainList");
    private readonly ICallGateSubscriber<HuntAlert, object> alertReceived = Service.PluginInterface.GetIpcSubscriber<HuntAlert, object>("HuntAlerts.OnHuntAlertMessageReceived");
    private readonly ICallGateSubscriber<HuntDeath, object> deathReceived = Service.PluginInterface.GetIpcSubscriber<HuntDeath, object>("HuntAlerts.OnDeath");

    // Hunt Alerts can send from any thread.
    private readonly ConcurrentQueue<object> messages = new();
    private readonly Dictionary<string, string> sent = [];
    private readonly Dictionary<uint, byte> ranks;
    private readonly HuntMarks marks;

    private long nextUpdate;
    private bool wasOpen;
    private bool trainFailed;

    public HuntController()
    {
        ranks = Service.DataManager.GetExcelSheet<NotoriousMonster>()
            .Where(row => row.BNpcName.RowId is not 0)
            .GroupBy(row => row.BNpcName.RowId)
            .ToDictionary(group => group.Key, group => group.First().Rank);

        marks = new HuntMarks(MapOfTerritory, IpcController.FindMap, FindMob);

        alertReceived.Subscribe(OnAlert);
        deathReceived.Subscribe(OnDeath);
        Service.Framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        Service.Framework.Update -= OnUpdate;
        alertReceived.Unsubscribe(OnAlert);
        deathReceived.Unsubscribe(OnDeath);
    }

    private void OnAlert(HuntAlert alert) => messages.Enqueue(alert);

    private void OnDeath(HuntDeath death) => messages.Enqueue(death);

    private void OnUpdate(IFramework framework)
    {
        var now = DateTime.UtcNow;

        while (messages.TryDequeue(out var message)) {
            if (message is HuntAlert alert) marks.AddAlert(alert, now);
            else if (message is HuntDeath death) marks.AddDeath(death);
        }

        // Nobody sees the markers while the map is closed. Opening it updates them at once.
        var isOpen = System.MapWindow.IsOpen || System.ConfigWindow.IsOpen;
        var opened = isOpen && !wasOpen;
        wasOpen = isOpen;

        if (!isOpen || (!opened && Environment.TickCount64 < nextUpdate)) return;
        nextUpdate = Environment.TickCount64 + UpdateIntervalMs;

        var config = System.SystemConfig;
        var maxAge = TimeSpan.FromMinutes(Math.Max(config.HuntMarkMaxAge, 1));

        Show(HuntHelperSource, config.ShowHuntHelperMarks ? marks.FromTrain(GetTrain(), now, maxAge, config.ShowDeadHuntMarks) : []);
        Show(HuntAlertsSource, config.ShowHuntAlertsMarks && IsHuntAlertsLoaded() ? marks.FromAlerts(Service.PlayerState.CurrentWorld.RowId, now, maxAge) : []);
    }

    // Once it's off, nothing says when an S rank dies.
    private static bool IsHuntAlertsLoaded()
        => Service.PluginInterface.InstalledPlugins.Any(plugin => plugin is { InternalName: "HuntAlerts", IsLoaded: true });

    private List<HuntHelperMob> GetTrain()
    {
        if (!getTrainList.HasFunction) return [];

        try {
            // Hunt Helper waits for the framework thread here, so this must already be on it.
            var train = getTrainList.InvokeFunc();
            trainFailed = false;
            return train ?? [];
        }
        catch (Exception e) {
            // Once, not every two seconds.
            if (!trainFailed) Service.Log.Warning(e, "[Hunts] Hunt Helper's train could not be read.");
            trainFailed = true;
            return [];
        }
    }

    private void Show(string source, List<MarkerRequest> markers)
    {
        var json = JsonSerializer.Serialize(markers);
        if (sent.TryGetValue(source, out var last) ? last == json : markers.Count is 0) return;

        System.IpcController.Markers.Add(source, json, true);
        sent[source] = json;
    }

    private static uint MapOfTerritory(uint territoryId)
        => Service.DataManager.GetExcelSheet<TerritoryType>().TryGetRow(territoryId, out var territory) ? territory.Map.RowId : 0;

    private HuntMob FindMob(uint nameId)
    {
        var name = nameId is not 0 && Service.DataManager.GetExcelSheet<BNpcName>().TryGetRow(nameId, out var row)
            ? row.Singular.ExtractText().StripSoftHyphen()
            : string.Empty;

        return new HuntMob(name.Length is 0 ? name : char.ToUpperInvariant(name[0]) + name[1..], ranks.GetValueOrDefault(nameId));
    }
}
