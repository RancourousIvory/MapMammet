# Adding markers from another plugin

Other Dalamud plugins can put their own markers on Map Mammet's map. The calls use Dalamud IPC and only pass strings, numbers and booleans, so you don't need a reference to Map Mammet.

## Calls

`source` is always your plugin's `InternalName`. Each plugin has its own markers and can't change another plugin's.

| Name | Arguments | Returns |
|---|---|---|
| `MapMammet.ApiVersion` | none | `int`, currently `1`. It goes up when a change would break callers. |
| `MapMammet.AddMarkers` | `string source`, `string json` | `int`: how many markers were accepted, or `-1` if the call was refused. A marker with an ID you already used replaces the old one. |
| `MapMammet.SetMarkers` | `string source`, `string json` | The same, but your markers that aren't in the list are removed. |
| `MapMammet.RemoveMarker` | `string source`, `string id` | `bool`: whether the marker was there. |
| `MapMammet.ClearMarkers` | `string source` | `int`: how many markers were removed. |

Map Mammet also sends two messages without arguments:

- `MapMammet.Ready`: it has loaded, and has no markers yet. Send yours again.
- `MapMammet.Closing`: it is unloading.

## Markers

`json` is an array of markers:

```json
[
  { "id": "stop-1", "mapId": 13, "mapX": 21.4, "mapY": 7.9, "iconId": 60561, "title": "First stop", "detail": "Buy 3 of these" },
  { "id": "stop-2", "mapId": 13, "x": 120.5, "z": -340.0, "radius": 25 }
]
```

| Field | Needed | Meaning |
|---|---|---|
| `id` | yes | Your own name for the marker. |
| `mapId` | yes | Row in the game's `Map` sheet (not the territory). The marker only shows on that map. |
| `x`, `z` | this pair or the next | World position. |
| `mapX`, `mapY` | this pair or the one above | The coordinates players see, such as 21.4, 7.9. |
| `iconId` | no | Game icon. Without one, or if it can't be used, the marker is a [?]. |
| `title`, `detail` | no | Tooltip text, up to 200 characters each. `detail` only shows with a `title`. |
| `radius` | no | Draws a circle with this radius, in yalms. |

- Markers without an ID, a known map or a position are skipped. The rest of the list still counts.
- A plugin can have up to 500 markers.
- The call returns `-1` and changes nothing if `source` isn't an installed plugin or the JSON can't be read. The reason is in `/xllog`.
- Markers aren't saved. They go when Map Mammet or your plugin is turned off.
- You can call from any thread.
- Players can hide each plugin's markers in Map Mammet's settings.

## Example

```csharp
var ready = pluginInterface.GetIpcSubscriber<object?>("MapMammet.Ready");
ready.Subscribe(SendMarkers);   // Unsubscribe(SendMarkers) in Dispose

void SendMarkers()
{
    var json = JsonSerializer.Serialize(stops.Select(s => new { id = s.Key, mapId = s.Map, mapX = s.X, mapY = s.Y, title = s.Name }));

    try {
        pluginInterface.GetIpcSubscriber<string, string, int>("MapMammet.SetMarkers").InvokeFunc(pluginInterface.InternalName, json);
    }
    catch (IpcNotReadyError) {
        // Map Mammet isn't installed or is turned off.
    }
}
```

Call `SendMarkers()` once yourself when your plugin starts too, in case Map Mammet loaded first.
