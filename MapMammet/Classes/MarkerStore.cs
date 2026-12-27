using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MapMammet.Classes;

/// <summary>
/// One marker as another plugin sends it. The position is either world X/Z, or the map coordinates players see.
/// </summary>
public sealed class MarkerRequest
{
    public string? Id { get; set; }
    public uint MapId { get; set; }
    public float? X { get; set; }
    public float? Z { get; set; }
    public float? MapX { get; set; }
    public float? MapY { get; set; }
    public uint IconId { get; set; }
    public string? Title { get; set; }
    public string? Detail { get; set; }
    public float Radius { get; set; }
}

/// <summary> A checked marker. The position is world X/Z and the radius is in yalms. </summary>
public sealed record PluginMarker(string Source, string Id, uint MapId, Vector2 Position, uint IconId, string Title, string Detail, float Radius);

/// <summary> The Map sheet columns needed to turn map coordinates into world ones. </summary>
public readonly record struct MapScale(uint SizeFactor, int OffsetX, int OffsetY);

/// <summary>
/// Markers grouped by the plugin that owns them. Any thread may change them; the draw thread reads a snapshot.
/// </summary>
public sealed class MarkerStore(Func<uint, MapScale?> findMap, Func<uint, bool> isUsableIcon)
{
    public const int MaxPerSource = 500;
    public const int MaxTextLength = 200;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private readonly object gate = new();
    private readonly Dictionary<string, Dictionary<string, PluginMarker>> sources = [];

    private volatile Dictionary<uint, PluginMarker[]> byMap = [];
    private volatile KeyValuePair<string, int>[] counts = [];

    /// <summary> Every source that has markers, by name, with how many it has. </summary>
    public IReadOnlyList<KeyValuePair<string, int>> Sources => counts;

    public IReadOnlyList<PluginMarker> ForMap(uint mapId) => byMap.TryGetValue(mapId, out var markers) ? markers : [];

    /// <summary>
    /// Adds the markers in a JSON array, replacing ones with the same ID. With <paramref name="replaceAll"/> the
    /// source's other markers are removed. Returns how many markers were accepted.
    /// </summary>
    /// <exception cref="JsonException">The text isn't a JSON array of markers. Nothing was changed.</exception>
    public int Add(string source, string json, bool replaceAll)
    {
        var requests = JsonSerializer.Deserialize<List<MarkerRequest?>>(json, JsonOptions)
                       ?? throw new JsonException("Expected an array of markers.");

        // Checked before taking the lock: this reads game data.
        var markers = requests.Select(request => Check(source, request)).OfType<PluginMarker>().ToList();

        lock (gate) {
            if (!sources.TryGetValue(source, out var owned)) sources[source] = owned = [];
            if (replaceAll) owned.Clear();

            var accepted = 0;
            foreach (var marker in markers) {
                if (owned.Count >= MaxPerSource && !owned.ContainsKey(marker.Id)) continue;
                owned[marker.Id] = marker;
                accepted++;
            }

            Publish();
            return accepted;
        }
    }

    public bool Remove(string source, string id)
    {
        lock (gate) {
            if (!sources.TryGetValue(source, out var owned) || !owned.Remove(id)) return false;
            Publish();
            return true;
        }
    }

    /// <summary> Removes all of a source's markers and returns how many there were. </summary>
    public int Clear(string source)
    {
        lock (gate) {
            if (!sources.Remove(source, out var owned)) return 0;
            Publish();
            return owned.Count;
        }
    }

    private PluginMarker? Check(string source, MarkerRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Id)) return null;
        if (findMap(request.MapId) is not { SizeFactor: > 0 } map) return null;

        Vector2 position;
        if (request is { X: { } x, Z: { } z }) position = new Vector2(x, z);
        else if (request is { MapX: { } mapX, MapY: { } mapY }) position = MapToWorld(new Vector2(mapX, mapY), map);
        else return null;

        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y)) return null;

        return new PluginMarker(source, request.Id, request.MapId, position,
            request.IconId is not 0 && isUsableIcon(request.IconId) ? request.IconId : DefaultIcon,
            Shorten(request.Title), Shorten(request.Detail),
            float.IsFinite(request.Radius) ? Math.Max(request.Radius, 0.0f) : 0.0f);
    }

    /// <summary> The game's [?] icon. </summary>
    public const uint DefaultIcon = 60071;

    /// <summary> Turns the map coordinates players see (1 to about 42) into world X/Z. </summary>
    public static Vector2 MapToWorld(Vector2 coordinates, MapScale map)
    {
        var scale = map.SizeFactor / 100.0f;
        return new Vector2(Axis(coordinates.X, map.OffsetX), Axis(coordinates.Y, map.OffsetY));

        float Axis(float value, int offset) => ((value - 1.0f) * scale / 41.0f * 2048.0f - 1024.0f) / scale - offset;
    }

    private static string Shorten(string? text)
    {
        text = text?.Trim() ?? string.Empty;
        return text.Length <= MaxTextLength ? text : $"{text[..(MaxTextLength - 3)]}...";
    }

    // Call with the lock held.
    private void Publish()
    {
        byMap = sources.Values.SelectMany(owned => owned.Values)
            .GroupBy(marker => marker.MapId)
            .ToDictionary(group => group.Key, group => group.ToArray());

        counts = sources.Where(pair => pair.Value.Count > 0)
            .Select(pair => KeyValuePair.Create(pair.Key, pair.Value.Count))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToArray();
    }
}
