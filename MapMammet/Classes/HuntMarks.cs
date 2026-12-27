using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace MapMammet.Classes;

// The three types below mirror what Hunt Helper and Hunt Alerts send. Dalamud converts between plugins' types through
// JSON by member name, and hands the converted object on to later subscribers. So the names must stay as they are, and
// every field the sender has must be here even when Map Mammet doesn't use it.

/// <summary> One mark in Hunt Helper's train list. The position is in map coordinates. </summary>
public sealed class HuntHelperMob
{
    public string? Name { get; set; }
    public uint MobID { get; set; }
    public uint TerritoryID { get; set; }
    public uint MapID { get; set; }
    public uint Instance { get; set; }
    public Vector2 Position { get; set; }
    public bool Dead { get; set; }
    public DateTime LastSeenUTC { get; set; }
}

/// <summary> Hunt Alerts' message for an S rank ("srank") or a train that is starting ("new_hunt"). </summary>
public sealed class HuntAlert
{
    public const string SRank = "srank";
    public const string Train = "new_hunt";

    public string? Message { get; set; }
    public string? HuntType { get; set; }
    public string? HuntKind { get; set; }
    public uint HuntWorldId { get; set; }
    public uint CurrentWorldId { get; set; }
    public uint CurrentWorldRegionGroupId { get; set; }
    public uint HuntWorldRegionGroupId { get; set; }
    public DateTimeOffset PostedTime { get; set; }
    public long PostedEpoch { get; set; }
    public uint StartingAetheryteId { get; set; }
    public uint StartingTerritoryTypeId { get; set; }
    public int Instance { get; set; }

    /// <summary> Map coordinates; 0, 0 when unknown. For a train this is close to the aetheryte it starts at. </summary>
    public Vector2? MapLocationCoords { get; set; }

    // ReSharper disable once InconsistentNaming
    public uint? creatureNameId { get; set; }
    public string? MessageId { get; set; }
}

/// <summary> Hunt Alerts' message for an S rank that was killed. </summary>
public sealed class HuntDeath
{
    public string? World { get; set; }
    public uint HuntWorldId { get; set; }
    public string? CreatureName { get; set; }
    public uint? CreatureNameId { get; set; }
    public int Instance { get; set; }
    public long DeathEpoch { get; set; }
    public string? MessageId { get; set; }
}

/// <summary> What the game data says about a hunt mark. Rank is 1 for B, 2 for A, 3 for S, and 0 if it isn't one. </summary>
public readonly record struct HuntMob(string Name, byte Rank);

/// <summary>
/// Turns Hunt Helper's train and Hunt Alerts' messages into map markers. Has no game or Dalamud calls of its own, and
/// isn't thread safe: use it from the framework thread.
/// </summary>
public sealed class HuntMarks(Func<uint, uint> mapOfTerritory, Func<uint, MapScale?> findMap, Func<uint, HuntMob> findMob)
{
    public const uint SRankIcon = 61712;
    public const uint ARankIcon = 61710;
    public const uint BRankIcon = 61708;
    public const uint TrainIcon = 60468;

    /// <summary> A train has long left its first aetheryte by then. </summary>
    public static readonly TimeSpan TrainStartAge = TimeSpan.FromMinutes(60);

    private readonly Dictionary<(string? Type, uint World, uint Creature, uint Territory, int Instance), (HuntAlert Alert, DateTime Posted)> alerts = [];

    public void AddAlert(HuntAlert alert, DateTime now)
    {
        if (alert.HuntType is not (HuntAlert.SRank or HuntAlert.Train)) return;
        // Nowhere to put it. Also keeps an earlier alert for the same mark that did have a position.
        if (alert.MapLocationCoords is not { X: > 0, Y: > 0 } || alert.HuntWorldId is 0) return;

        var posted = alert.PostedEpoch is > 0 and < 253402300800 ? DateTimeOffset.FromUnixTimeSeconds(alert.PostedEpoch).UtcDateTime : now;
        if (posted > now) posted = now;

        alerts[(alert.HuntType, alert.HuntWorldId, alert.creatureNameId ?? 0, alert.StartingTerritoryTypeId, Math.Max(alert.Instance, 1))] = (alert, posted);
    }

    public void AddDeath(HuntDeath death)
    {
        foreach (var (key, (alert, _)) in alerts.ToList()) {
            if (key.Type is not HuntAlert.SRank) continue;

            var sameMessage = !string.IsNullOrEmpty(death.MessageId) && death.MessageId == alert.MessageId;
            var sameMark = death.CreatureNameId is { } creature && creature is not 0 && creature == key.Creature
                           && death.HuntWorldId == key.World && Math.Max(death.Instance, 1) == key.Instance;

            if (sameMessage || sameMark) alerts.Remove(key);
        }
    }

    /// <summary> The alerts for one world as markers. Drops the ones that are too old. </summary>
    public List<MarkerRequest> FromAlerts(uint currentWorld, DateTime now, TimeSpan maxAge)
    {
        foreach (var (key, (_, posted)) in alerts.ToList()) {
            var limit = key.Type is HuntAlert.Train && TrainStartAge < maxAge ? TrainStartAge : maxAge;
            if (now - posted > limit) alerts.Remove(key);
        }

        var markers = new List<MarkerRequest>();

        foreach (var (key, (alert, posted)) in alerts) {
            if (key.World != currentWorld || alert.MapLocationCoords is not { } position) continue;

            string title;
            uint icon;
            if (key.Type is HuntAlert.Train) {
                title = string.IsNullOrWhiteSpace(alert.HuntKind) ? "Hunt train starts here" : $"Hunt train starts here ({alert.HuntKind})";
                icon = TrainIcon;
            }
            else {
                var name = findMob(key.Creature).Name;
                title = name.Length is 0 ? "S rank" : $"S rank: {name}";
                icon = SRankIcon;
            }

            markers.Add(new MarkerRequest
            {
                Id = $"{key.Type}-{key.Creature}-{key.Territory}-{key.Instance}",
                MapId = mapOfTerritory(key.Territory),
                MapX = position.X,
                MapY = position.Y,
                IconId = icon,
                Title = title,
                // Hunt Alerts also says 1 for zones without instances, so 1 isn't worth showing.
                Detail = $"{(key.Instance > 1 ? $"Instance {key.Instance}\n" : string.Empty)}Reported {Age(now - posted)}",
            });
        }

        return markers;
    }

    /// <summary> Hunt Helper's train as markers. It doesn't say which world a mark was seen on. </summary>
    public List<MarkerRequest> FromTrain(IEnumerable<HuntHelperMob?> train, DateTime now, TimeSpan maxAge, bool showDead)
    {
        var markers = new List<MarkerRequest>();

        foreach (var mob in train) {
            if (mob is null || (mob.Dead && !showDead)) continue;

            var age = now - AsUtc(mob.LastSeenUTC);
            if (age > maxAge) continue;

            var mapId = mob.MapID is not 0 ? mob.MapID : mapOfTerritory(mob.TerritoryID);
            if (findMap(mapId) is not { SizeFactor: > 0 } map) continue;

            var position = HuntHelperToWorld(mob.Position, map.SizeFactor);
            var known = findMob(mob.MobID);
            var name = string.IsNullOrWhiteSpace(mob.Name) ? known.Name : mob.Name;
            var (rank, icon) = known.Rank switch
            {
                3 => ("S rank: ", SRankIcon),
                1 => ("B rank: ", BRankIcon),
                2 => ("A rank: ", ARankIcon),
                _ => (string.Empty, ARankIcon),
            };

            markers.Add(new MarkerRequest
            {
                Id = $"{mob.MobID}-{mapId}-{mob.Instance}",
                MapId = mapId,
                X = position.X,
                Z = position.Y,
                IconId = icon,
                Title = $"{rank}{name}{(mob.Dead ? " (dead)" : string.Empty)}",
                Detail = $"{(mob.Instance > 0 ? $"Instance {mob.Instance}\n" : string.Empty)}Last seen {Age(age)}",
            });
        }

        return markers;
    }

    /// <summary>
    /// Undoes Hunt Helper's own conversion. It leaves out the map's offset, so <see cref="MarkerStore.MapToWorld"/>
    /// would be wrong for it on maps that have one.
    /// </summary>
    public static Vector2 HuntHelperToWorld(Vector2 coordinates, uint sizeFactor)
        => (coordinates - Vector2.One - new Vector2(2048.0f / sizeFactor)) * 50.0f;

    private static DateTime AsUtc(DateTime time)
        => time.Kind is DateTimeKind.Local ? time.ToUniversalTime() : time;

    private static string Age(TimeSpan age) => age.TotalMinutes switch
    {
        < 1 => "just now",
        < 60 => $"{(int)age.TotalMinutes} min ago",
        _ => $"{(int)age.TotalHours} h {age.Minutes} min ago",
    };
}
