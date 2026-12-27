using System;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using Dalamud.Utility;
using MapMammet.Classes;

var failed = 0;
void Check(string what, bool ok)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) failed++;
}

// Map 1 is a plain zone, map 2 has another scale and an offset. Every other map doesn't exist.
MarkerStore NewStore() => new(
    id => id switch { 1 => new MapScale(100, 0, 0), 2 => new MapScale(200, -50, 120), _ => null },
    icon => icon < 100000);

const string two = """[{"id":"a","mapId":1,"x":10.5,"z":-20,"iconId":60561,"title":"A","detail":"d","radius":5},{"id":"b","mapId":2,"mapX":11.2,"mapY":9.4}]""";

var store = NewStore();
Check("two markers accepted", store.Add("P", two, false) == 2);
var a = store.ForMap(1).Single();
Check("fields kept", a is { Source: "P", Id: "a", IconId: 60561, Title: "A", Detail: "d", Radius: 5 } && a.Position == new Vector2(10.5f, -20));
Check("no icon becomes [?]", store.ForMap(2).Single().IconId == MarkerStore.DefaultIcon);
Check("unknown map has none", store.ForMap(9).Count == 0);

// Dalamud's own conversion is the reference for map coordinates.
foreach (var (map, want) in new[] { (new MapScale(100, 0, 0), new Vector2(21.4f, 7.9f)), (new MapScale(200, -50, 120), new Vector2(11.2f, 9.4f)), (new MapScale(95, 0, -300), new Vector2(30.1f, 40.2f)) }) {
    var back = MapUtil.WorldToMap(MarkerStore.MapToWorld(want, map), map.OffsetX, map.OffsetY, map.SizeFactor);
    Check($"map coordinates {want} at scale {map.SizeFactor} come back as {back}", Vector2.Distance(back, want) < 0.05f);
}

Check("same ID replaces", store.Add("P", """[{"id":"a","mapId":1,"x":1,"z":2}]""", false) == 1 && store.ForMap(1).Single().Position == new Vector2(1, 2));
Check("other markers stay on add", store.ForMap(2).Count == 1);
Check("sources are separate", store.Add("Q", """[{"id":"a","mapId":1,"x":3,"z":4}]""", false) == 1 && store.ForMap(1).Count == 2);
Check("set replaces only its source", store.Add("P", """[{"id":"c","mapId":1,"x":5,"z":6}]""", true) == 1 && store.ForMap(2).Count == 0 && store.ForMap(1).Count == 2);
Check("counts", store.Sources.Select(s => $"{s.Key}{s.Value}").SequenceEqual(["P1", "Q1"]));
Check("remove", store.Remove("P", "c") && !store.Remove("P", "c") && !store.Remove("Z", "c"));
Check("clear", store.Clear("Q") == 1 && store.Clear("Q") == 0 && store.Sources.Count == 0 && store.ForMap(1).Count == 0);
Check("set with [] empties", store.Add("P", two, false) == 2 && store.Add("P", "[]", true) == 0 && store.Sources.Count == 0);

Check("bad markers skipped, good one kept", store.Add("P", """
    [null, {"mapId":1,"x":1,"z":1}, {"id":"noMap","mapId":77,"x":1,"z":1}, {"id":"noPos","mapId":1},
     {"id":"half","mapId":1,"x":1}, {"id":"big","mapId":1,"x":1e39,"z":1}, {"id":"ok","mapId":1,"x":1,"z":1,"iconId":999999,"radius":-4}]
    """, true) == 1);
Check("bad icon and radius fixed", store.ForMap(1).Single() is { Id: "ok", IconId: MarkerStore.DefaultIcon, Radius: 0 });

foreach (var bad in new[] { "", "nope", "null", "{}", """[{"id":5}]""", """[{"id":"a","mapId":-1,"x":1,"z":1}]""" }) {
    var threw = false;
    try { store.Add("P", bad, true); } catch (JsonException) { threw = true; }
    Check($"refused: '{bad}'", threw && store.ForMap(1).Count == 1);
}

var many = JsonSerializer.Serialize(Enumerable.Range(0, 600).Select(i => new { id = $"{i}", mapId = 1, x = i, z = 0, title = new string('t', 500) }));
Check("capped per source", store.Add("P", many, true) == MarkerStore.MaxPerSource);
Check("a full source can still update", store.Add("P", """[{"id":"0","mapId":1,"x":9,"z":9}]""", false) == 1);
Check("long text shortened", store.ForMap(1).Max(m => m.Title.Length) == MarkerStore.MaxTextLength);

var busy = NewStore();
Parallel.For(0, 2000, i => {
    busy.Add($"P{i % 4}", two, i % 2 == 0);
    foreach (var m in busy.ForMap(1)) _ = m.Id;
    if (i % 5 == 0) busy.Clear($"P{i % 4}");
});
Check("parallel use", busy.Sources.All(s => s.Value == 2));

// Hunt marks. Map 2 has an offset and another scale; territory 20 is on it.
var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
var hour = TimeSpan.FromHours(1);
MapScale? Scale(uint id) => id switch { 1 => new MapScale(100, 0, 0), 2 => new MapScale(200, -50, 120), _ => null };
HuntMarks NewHunts() => new(t => t is 20 ? 2u : 0u, Scale, id => id switch { 7 => new HuntMob("Laideronnette", 3), 8 => new HuntMob("Forneus", 2), _ => new HuntMob("", 0) });
T Convert<T>(object value) => Newtonsoft.Json.JsonConvert.DeserializeObject<T>(Newtonsoft.Json.JsonConvert.SerializeObject(value))!;

// Dalamud converts between the plugins' types the same way. These have the senders' member names.
var world = new Vector2(123.4f, -321.5f);
Vector2 AsHuntHelper(Vector2 w, float size) => new(2048 / size + w.X / 50 + 1, 2048 / size + w.Y / 50 + 1);
object Mob(uint id, uint map, bool dead, double minutes, uint instance = 0) => new { Name = id == 8 ? "Forneus" : "", MobID = id, TerritoryID = 20u, MapID = map, Instance = instance, Position = AsHuntHelper(world, 200), Dead = dead, LastSeenUTC = now.AddMinutes(-minutes) };
var hunts = NewHunts();
var train = Convert<System.Collections.Generic.List<HuntHelperMob>>(new[] { Mob(8, 2, false, 5, 2), Mob(7, 0, false, 0), Mob(8, 2, true, 5), Mob(8, 2, false, 61, 3), Mob(8, 99, false, 1) });
var fromTrain = hunts.FromTrain(train, now, hour, false);
Check("train: dead, old and unknown map left out", fromTrain.Count == 2);
Check("train: position undone, offset map", Vector2.Distance(new Vector2(fromTrain[0].X!.Value, fromTrain[0].Z!.Value), world) < 0.05f);
Check("train: title, detail, icon", fromTrain[0] is { Title: "A rank: Forneus", Detail: "Instance 2\nLast seen 5 min ago", IconId: HuntMarks.ARankIcon, MapId: 2 });
Check("train: missing map and name filled in", fromTrain[1] is { Title: "S rank: Laideronnette", Detail: "Last seen just now", MapId: 2, IconId: HuntMarks.SRankIcon });
Check("train: dead shown on request", hunts.FromTrain(train, now, hour, true).Any(m => m.Title == "A rank: Forneus (dead)"));
Check("train: store accepts them", NewStore().Add("Hunt Helper", JsonSerializer.Serialize(fromTrain), true) == 2);

HuntAlert Alert(string type, uint? creature, uint huntWorld, float x, double minutes, int instance = 1, string id = "m1") => Convert<HuntAlert>(new { Message = "text", HuntType = type, HuntKind = "Dawntrail", HuntWorldId = huntWorld, CurrentWorldId = 5u, CurrentWorldRegionGroupId = 1u, HuntWorldRegionGroupId = 1u, PostedTime = new DateTimeOffset(now), PostedEpoch = new DateTimeOffset(now.AddMinutes(-minutes)).ToUnixTimeSeconds(), StartingAetheryteId = 3u, StartingTerritoryTypeId = 20u, Instance = instance, MapLocationCoords = (Vector2?)new Vector2(x, x), creatureNameId = creature, MessageId = id });
hunts.AddAlert(Alert("srank", 7, 5, 11.2f, 3, 2), now);
hunts.AddAlert(Alert("srank", 7, 5, 0, 1, 2), now);
hunts.AddAlert(Alert("srank", 7, 6, 11.2f, 3), now);
hunts.AddAlert(Alert("new_hunt", 0, 5, 9, 10), now);
hunts.AddAlert(Alert("other", 7, 5, 9, 10), now);
var alerts = hunts.FromAlerts(5, now, 2 * hour);
Check("alerts: only this world, unknown spot ignored", alerts.Count == 2);
Check("alerts: S rank", alerts.Any(m => m is { Title: "S rank: Laideronnette", Detail: "Instance 2\nReported 3 min ago", MapId: 2, MapX: 11.2f, IconId: HuntMarks.SRankIcon }));
Check("alerts: train start", alerts.Any(m => m is { Title: "Hunt train starts here (Dawntrail)", Detail: "Reported 10 min ago", IconId: HuntMarks.TrainIcon }));
Check("alerts: other world", hunts.FromAlerts(6, now, 2 * hour).Count == 1);
Check("alerts: store accepts them", NewStore().Add("Hunt Alerts", JsonSerializer.Serialize(alerts), true) == 2);

HuntDeath Death(uint? creature, uint huntWorld, int instance, string id) => Convert<HuntDeath>(new { World = "x", HuntWorldId = huntWorld, CreatureName = "Laideronnette", CreatureNameId = creature, Instance = instance, DeathEpoch = 1L, MessageId = id });
hunts.AddDeath(Death(7, 5, 1, "d"));
Check("death: another instance keeps it", hunts.FromAlerts(5, now, 2 * hour).Count == 2);
hunts.AddDeath(Death(7, 5, 2, "d"));
Check("death: removes only that mark", hunts.FromAlerts(5, now, 2 * hour).Count == 1 && hunts.FromAlerts(6, now, 2 * hour).Count == 1);
Check("alerts: train start goes after an hour, S rank stays", hunts.FromAlerts(5, now.AddMinutes(55), 2 * hour).Count == 0 && hunts.FromAlerts(6, now.AddMinutes(55), 2 * hour).Count == 1);
Check("alerts: S rank goes at the age limit", hunts.FromAlerts(6, now.AddHours(2), 2 * hour).Count == 0);

Console.WriteLine(failed == 0 ? "All checks passed." : $"{failed} checks failed.");
return failed;
