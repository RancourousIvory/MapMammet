using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using KamiLib.Classes;
using KamiLib.Extensions;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using MapMammet.Classes;
using MapMammet.Extensions;
using MapType = FFXIVClientStructs.FFXIV.Client.UI.Agent.MapType;

namespace MapMammet.Controllers;

public unsafe class IntegrationsController : IDisposable
{
    private readonly Hook<AgentMap.Delegates.ShowMap>? showMapHook;
    private readonly Hook<AgentMap.Delegates.OpenMap>? openMapHook;

    public IntegrationsController()
    {
        showMapHook ??=
            Service.Hooker.HookFromAddress<AgentMap.Delegates.ShowMap>(AgentMap.MemberFunctionPointers.ShowMap,
                OnShowHook);
        openMapHook ??=
            Service.Hooker.HookFromAddress<AgentMap.Delegates.OpenMap>(AgentMap.MemberFunctionPointers.OpenMap,
                OnOpenMapHook);

        if (Service.ClientState is { IsPvP: false })
        {
            EnableIntegrations();
        }

        Service.ClientState.EnterPvP += DisableIntegrations;
        Service.ClientState.LeavePvP += EnableIntegrations;
    }

    public void Dispose()
    {
        DisableIntegrations();

        showMapHook?.Dispose();
        openMapHook?.Dispose();

        Service.ClientState.EnterPvP -= DisableIntegrations;
        Service.ClientState.LeavePvP -= EnableIntegrations;
    }

    private void EnableIntegrations()
    {
        Service.Log.Debug("Enabling Integrations");

        showMapHook?.Enable();
        openMapHook?.Enable();

        // System.AreaMapController.EnableIntegrations();
        System.FlagController.EnableIntegrations();
    }

    private void DisableIntegrations()
    {
        Service.Log.Debug("Disabling Integrations");

        showMapHook?.Disable();
        openMapHook?.Disable();

        // System.AreaMapController.DisableIntegrations();
        System.FlagController.DisableIntegrations();
    }

    private void OnShowHook(AgentMap* agent, bool a1, bool a2) =>
        HookSafety.ExecuteSafe(() =>
        {
            Service.Log.Verbose("[OnShow] Beginning Show");

            // If you managed to open the window while the agent says it should be closed
            if (System.MapWindow.IsOpen && AgentMap.Instance()->AddonId is 0)
            {
                Service.Log.Debug("[OnShow] MapWindow can not be open now.");
                System.MapWindow.Close();
            }
            
            if (!ShouldShowMap())
            {
                Service.Log.Debug("[OnShow] Condition to open map is rejected, aborting.");
                return;
            }

            if (AgentMap.Instance()->AddonId is not 0 &&
                AgentMap.Instance()->CurrentMapId != AgentMap.Instance()->SelectedMapId)
            {
                if (!System.SystemConfig.KeepOpen)
                {
                    AgentMap.Instance()->Hide();
                }

                Service.Log.Verbose("[OnShow] Vanilla tried to return to current map, aborted.");
                return;
            }

            if (System.SystemConfig.KeepOpen)
            {
                Service.Log.Verbose("[OnShow] Keeping Open");
                return;
            }

            showMapHook!.Original(agent, a1, a2);
        }, Service.Log, "Exception during OnShowHook");

    private void OnOpenMapHook(AgentMap* agent, OpenMapInfo* mapInfo) =>
        HookSafety.ExecuteSafe(() =>
        {
            var selectedBefore = agent->SelectedMapId;
            openMapHook!.Original(agent, mapInfo);

            Service.Log.Debug($"[OpenMap] Type={mapInfo->Type} MapId={mapInfo->MapId} QuestId={mapInfo->QuestId} " +
                                    $"SelectedBefore={selectedBefore} " +
                                    $"Selected={agent->SelectedMapId} MarkerMap={agent->SelectedMapSub} " +
                                    $"TempMarkers={agent->TempMapMarkerCount} Current={agent->CurrentMapId}");

            switch (mapInfo->Type)
            {
                case MapType.QuestLog:
                    ProcessQuestLink(agent, mapInfo, selectedBefore);
                    break;

                case MapType.GatheringLog:
                    ProcessGatheringLink(agent, mapInfo);
                    break;

                case MapType.FlagMarker:
                    ProcessFlagLink(agent);
                    break;

                case MapType.Bozja:
                    ProcessForayLink(agent, mapInfo);
                    break;

                case MapType.MobHunt:
                case MapType.SharedFate:
                case MapType.Teleport:
                case MapType.Treasure:
                    ProcessTeleportLink(agent, mapInfo);
                    break;

                // This appears to get triggered after a Teleport/Shared Fate teleport event.
                case MapType.Centered:

                case MapType.AetherCurrent:
                default:
                    Service.Log.Debug($"[OpenMap] Ignoring MapType: {mapInfo->Type}");
                    break;
            }

            if (System.SystemConfig.AutoZoom)
            {
                MapRenderer.MapRenderer.Scale =
                    DrawHelpers.GetMapScaleFactor() * System.SystemConfig.AutoZoomScaleFactor;
            }
        }, Service.Log, "Exception during OpenMap");

    private void ProcessQuestLink(AgentMap* agent, OpenMapInfo* mapInfo, uint selectedBefore)
    {
        Service.Log.Debug("[OpenMap] Processing QuestLog Event");

        // Always mark this open as coming from a link, even if the lookup below fails; otherwise the window's
        // "follow on open" behaviour snaps back to the map the player is standing in.
        System.MapWindow.ProcessingCommand = true;

        // The game says which map it placed the link's markers on (e.g. a quest's "Gathering Location" choice);
        // that beats guessing from the quest title, which only knows the current step's NPC location.
        var targetMapId = mapInfo->MapId is not 0 ? mapInfo->MapId : TempMarkerMapId(agent);

        // The game switched maps itself (e.g. Map -> "Gathering Location"): that is the answer, don't override it
        // with a guess from the quest title, which only knows the current step's map.
        if (targetMapId is 0 && agent->SelectedMapId != selectedBefore) {
            targetMapId = agent->SelectedMapId;
            Service.Log.Debug($"[OpenMap] Game selected MapId: {targetMapId}, using it.");
        }

        targetMapId = ZoneInsteadOfRegion(agent, targetMapId);

        if (targetMapId is 0) {
            try {
                targetMapId = GetMapIdForQuest(mapInfo) ?? 0;
            }
            catch (Exception e) {
                Service.Log.Warning(e, "[OpenMap] Quest map lookup failed, keeping the map the game selected.");
            }
        }

        if (targetMapId is 0) {
            // Nothing better known; keep whatever the game itself selected for this quest.
            Service.Log.Debug($"[OpenMap] No quest map found, keeping game selection MapId: {agent->SelectedMapId}");
        }
        else if (agent->SelectedMapId != targetMapId) {
            Service.Log.Debug($"[OpenMap] Opening MapId: {targetMapId}");
            OpenMap(targetMapId);
        }
        else {
            Service.Log.Debug($"[OpenMap] Already in MapId: {targetMapId}");
        }

        if (System.SystemConfig.CenterOnQuest) {
            ref var targetMarker = ref agent->TempMapMarkers[0].MapMarker;
            CenterOnMarker(targetMarker);
            Service.Log.Debug($"[OpenMap] Centering Map on X = {targetMarker.X}, Y = {targetMarker.Y}");
        }
    }

    private void ProcessGatheringLink(AgentMap* agent, OpenMapInfo* mapInfo)
    {
        Service.Log.Debug("[OpenMap] Processing GatheringLog Event");

        System.MapWindow.ProcessingCommand = true;

        // The game sets up the gathering markers for the target map but leaves the selected map alone; the vanilla
        // map addon would switch, so this plugin has to do it itself.
        var targetMapId = ZoneInsteadOfRegion(agent, mapInfo->MapId is not 0 ? mapInfo->MapId : TempMarkerMapId(agent));

        if (targetMapId is not 0 && agent->SelectedMapId != targetMapId) {
            Service.Log.Debug($"[OpenMap] Opening MapId: {targetMapId}");
            OpenMap(targetMapId);
        }

        // Center after switching, the scale factor belongs to the selected map.
        if (System.SystemConfig.CenterOnGathering)
        {
            ref var targetMarker = ref agent->TempMapMarkers[0].MapMarker;

            CenterOnMarker(targetMarker);
            Service.Log.Debug($"[OpenMap] Centering Map on X = {targetMarker.X}, Y = {targetMarker.Y}");
        }
    }

    // For a quest in another zone the game opens the region overview (e.g. Yok Tural, a map with no territory) and keeps
    // the zone it wants highlighted in SelectedMapSub. The vanilla map lets you click through; go straight to the zone.
    private static uint ZoneInsteadOfRegion(AgentMap* agent, uint mapId)
    {
        if (mapId is 0) return 0;

        var maps = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>();
        if (!maps.TryGetRow(mapId, out var map) || map.TerritoryType.RowId is not 0) return mapId;

        var zoneId = agent->SelectedMapSub;
        if (zoneId is 0 || zoneId == mapId) return mapId;
        if (!maps.TryGetRow(zoneId, out var zone) || zone.TerritoryType.RowId is 0) return mapId;

        Service.Log.Debug($"[OpenMap] MapId {mapId} is a region map, opening zone MapId {zoneId} instead.");
        return zoneId;
    }

    // The map the game's temporary (link) markers belong to, or 0 when there are none.
    private static uint TempMarkerMapId(AgentMap* agent)
        => agent->TempMapMarkerCount > 0 ? agent->SelectedMapSub : 0;

    private static void ProcessFlagLink(AgentMap* agent)
    {
        Service.Log.Debug("[OpenMap] Processing FlagMarker Event");

        if (System.SystemConfig.CenterOnFlag)
        {
            ref var targetMarker = ref agent->FlagMapMarkers[0].MapMarker;

            CenterOnMarker(targetMarker);
            Service.Log.Debug($"[OpenMap] Centering Map on X = {targetMarker.X}, Y = {targetMarker.Y}");
        }

        System.MapWindow.ProcessingCommand = true;
    }

    private static void ProcessForayLink(AgentMap* agent, OpenMapInfo* mapInfo)
    {
        Service.Log.Debug("[OpenMap] Processing Bozja Event");

        var eventMarker =
            agent->EventMarkers.FirstOrNull(marker => marker.DataId == mapInfo->FateId && marker.Flags == 0x40);
        if (eventMarker is not null)
        {
            CenterOnMarker(eventMarker.Value);
        }

        System.MapWindow.ProcessingCommand = true;
    }

    private void ProcessTeleportLink(AgentMap* agent, OpenMapInfo* mapInfo)
    {
        Service.Log.Debug("[OpenMap] Processing Teleport Event");

        var targetMapId = mapInfo->MapId;

        if (agent->CurrentMapId != targetMapId)
        {
            Service.Log.Debug($"[OpenMap] Opening MapId: {targetMapId}");

            OpenMap(mapInfo->MapId);

            System.MapWindow.ProcessingCommand = true;

            return;
        }

        Service.Log.Debug($"[OpenMap] Already in MapId: {targetMapId}, aborting.");
        System.MapWindow.ProcessingCommand = true;
    }

    public void OpenMap(uint mapId)
    {
        AgentMap.Instance()->OpenMapByMapId(mapId, 0, true);

        // Since this is effecting state, we need to keep an eye on it for potential issues.
        AgentMap.Instance()->ResetMapMarkers();
    }

    public void OpenOccupiedMap() => OpenMap(AgentMap.Instance()->CurrentMapId);

    private static void CenterOnMarker(MapMarkerBase marker)
    {
        var coordinates = new Vector2(marker.X, marker.Y) / 16.0f * DrawHelpers.GetMapScaleFactor() -
                          DrawHelpers.GetMapOffsetVector();

        System.SystemConfig.FollowPlayer = false;
        System.MapRenderer.DrawOffset = -coordinates;
    }

    private static void CenterOnMarker(MapMarkerData marker)
    {
        var coordinates = marker.Position.AsMapVector() * DrawHelpers.GetMapScaleFactor() -
                          DrawHelpers.GetMapOffsetVector();

        System.SystemConfig.FollowPlayer = false;
        System.MapRenderer.DrawOffset = -coordinates;
    }

    public static bool ShouldShowMap()
    {
        if (Service.ClientState is { IsLoggedIn: false } or { IsPvP: true }) return false;
        if (System.SystemConfig.HideInCombat && Service.Condition.IsInCombat()) return false;
        if (System.SystemConfig.HideBetweenAreas && Service.Condition.IsBetweenAreas()) return false;
        if (System.SystemConfig.HideWithGameGui && !IsNamePlateAddonVisible()) return false;
        if (System.SystemConfig.HideWithGameGui && Control.Instance()->TargetSystem.TargetModeIndex is 1) return false;

        return true;
    }

    private static bool IsNamePlateAddonVisible() =>
        !RaptureAtkUnitManager.Instance()->UiFlags.HasFlag(UiFlags.Nameplates);

    /// <summary>
    /// Works out which map a quest-log "map" link points at when the game did not supply a MapId.
    /// The link only carries the quest/leve title (plus a QuestId hint), so this matches by name, uses the hint
    /// to choose between same-named entries, and refuses to guess when same-named entries point at different maps.
    /// Returns null when nothing reliable is found.
    /// </summary>
    private static uint? GetMapIdForQuest(OpenMapInfo* mapInfo)
    {
        var title = StripQuestIcon(new ReadOnlySeStringSpan(mapInfo->TitleString.AsSpan()).ExtractText());
        if (title.Length is 0) return null;

        var hintId = mapInfo->QuestId;

        // Accepted leves.
        var leveHits = new List<(uint Id, uint MapId)>();
        foreach (var leveQuest in QuestManager.Instance()->LeveQuests) {
            if (leveQuest.LeveId is 0) continue;
            if (!Service.DataManager.GetExcelSheet<Leve>().TryGetRow(leveQuest.LeveId, out var leve)) continue;
            if (!IsNameMatch(leve.Name.ExtractText(), title)) continue;

            // Crafting leves have no start location; their levemete is the best known location.
            var mapId = MapOf(leve.LevelStart.ValueNullable) ?? MapOf(leve.LevelLevemete.ValueNullable);
            if (mapId is not null) leveHits.Add((leveQuest.LeveId, mapId.Value));
        }

        if (Pick(leveHits, hintId, title) is { } leveMap) return leveMap;

        // Accepted quests: the location of the current step.
        var questHits = new List<(uint Id, uint MapId)>();
        foreach (var quest in QuestManager.Instance()->NormalQuests) {
            if (quest.QuestId is 0) continue;
            if (!Service.DataManager.GetExcelSheet<Quest>().TryGetRow(quest.QuestId + 65536u, out var questData)) continue;
            if (!IsNameMatch(questData.Name.ExtractText(), title)) continue;

            var mapId = questData.TodoParams
                .Where(param => param.ToDoCompleteSeq == quest.Sequence)
                .SelectMany(param => param.ToDoLocation)
                .Select(location => MapOf(location.ValueNullable))
                .FirstOrDefault(map => map is not null);

            if (mapId is not null) questHits.Add((questData.RowId, mapId.Value));
        }

        if (Pick(questHits, hintId, title) is { } questMap) return questMap;

        // Not accepted yet: where the quest is picked up. Prefer quests not already completed.
        var issuerHits = new List<(uint Id, uint MapId)>();
        foreach (var quest in Service.DataManager.GetExcelSheet<Quest>()) {
            if (!IsNameMatch(quest.Name.ExtractText(), title)) continue;
            if (MapOf(quest.IssuerLocation.ValueNullable) is { } mapId) issuerHits.Add((quest.RowId, mapId));
        }

        if (issuerHits.Count > 1) {
            var open = issuerHits.FindAll(hit => !QuestManager.IsQuestComplete(hit.Id));
            if (open.Count > 0) issuerHits = open;
        }

        return Pick(issuerHits, hintId, title);
    }

    private static uint? MapOf(Level? level) => level is { Map.RowId: not 0 and var mapId } ? mapId : null;

    private static uint? Pick(List<(uint Id, uint MapId)> hits, uint hintId, string title)
    {
        if (hits.Count is 0) return null;
        if (hits.Count is 1) return hits[0].MapId;

        // Quest row ids start at 65536; the hint may be either form.
        if (hintId is not 0) {
            var hinted = hits.FindAll(hit => hit.Id == hintId || (hit.Id & 0xFFFF) == hintId);
            if (hinted.Count is 1) return hinted[0].MapId;
        }

        if (hits.All(hit => hit.MapId == hits[0].MapId)) return hits[0].MapId;

        Service.Log.Debug($"[OpenMap] '{title}' matches {hits.Count} entries on different maps, not guessing.");
        return null;
    }

    // Quest names can start with a private-use quest icon glyph followed by a space.
    private static string StripQuestIcon(string name) => name.TrimStart('', '').TrimStart();

    private static bool IsNameMatch(string name, string title)
        => string.Equals(StripQuestIcon(name), title, StringComparison.OrdinalIgnoreCase);
}
