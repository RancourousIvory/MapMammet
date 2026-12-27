# Notice

Map Mammet is a modified version of **Mappy**
(https://github.com/harbingerftw/Mappy), originally written by MidoriKami and
maintained by harbingerftw. This fork was created on 2026-12-17 from upstream
version 3.2.0.0 (commit 37bb2d1).

The KamiLib submodule (https://github.com/harbingerftw/MappyLib), also by
MidoriKami and harbingerftw, is used unchanged under the same license.

## Original copyright notice

    Copyright (C) 2022 MidoriKami

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU Affero General Public License as
    published by the Free Software Foundation, either version 3 of the
    License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU Affero General Public License for more details.

    You should have received a copy of the GNU Affero General Public License
    along with this program.  If not, see <https://www.gnu.org/licenses/>.

This fork is distributed under the same license. LICENSE has the full text.

## Changes from upstream

2026-12-17 to 2026-12-18, RancourousIvory:

- Renamed the plugin, project, assembly and C# namespace from Mappy to
  MapMammet, with its own settings folder and window names.
- Changed the chat command from `/mappy` to `/mapmam` and `/mapmammet`.
- Added a one-time copy of Mappy's settings, and a warning when Mappy is
  enabled at the same time.
- Applied the shared Mammet theme to the windows.
- Fixed the map background, fog of war and map links, as described below.
- Updated the plugin manifest (author, repository URL, description).
- Removed the funding links and IDE settings, and rewrote the README.
- Replaced the short license notice in LICENSE with the full license text. The
  notice itself is kept above.
- Added a release workflow.

2026-12-27, RancourousIvory:

- Added IPC calls that let other plugins put markers on the map (IPC.md).
- Added hunt marks read from Hunt Helper and Hunt Alerts over their IPC.

All other code is the original work of MidoriKami, harbingerftw and Mappy's
contributors.

## Background and map link fixes

### Where the bug reports come from

Upstream has GitHub issues disabled, and the original MidoriKami/Mappy repository (and its tracker) was deleted.
The archived tracker only ever had a pinned notice open. The fixes below come from reading the rendering code, plus
the root-cause write-ups in the Traditional Chinese port
[ffxiv-tc-port/Mappy](https://github.com/ffxiv-tc-port/Mappy) (commits `1ae75c9`, `075ec0c`, `2904c6d`). They
are reimplemented here, not cherry-picked.

### Fixes

| Symptom | Cause | Fix |
|---|---|---|
| Some maps are solid black (e.g. Lavender Beds), or dungeon maps (Haukke Manor, the Binding Coil, ...) have a black border; fade/transparency does nothing there | Maps with a parchment layer are blended on the CPU. Lumina's `GetRgbaImageData()` decodes BC1's transparent texels as **opaque black** (the GPU treats them as transparent) | `MapTextureDecoder` decodes BC1 with GPU alpha rules. Blend: both opaque → multiply; one opaque → that one; neither → transparent. Fog uses the same decoder |
| Map stays blank after a hiccup until you switch maps | A failed blend was cached as "done" for that map, so it was never retried | Up to 3 attempts, 2 s apart. The parchment is drawn while the first attempt runs, and the plain map texture if it fails, instead of nothing |
| Stutter when changing maps | ~30 MB decode and blend ran synchronously on the draw thread | The blend runs on the thread pool. A generation counter drops results for a map you've already left, and for a plugin that has been unloaded |
| Map shows only blank parchment (fog of war never resolves) | The fog layer covers the whole map until its mask is read. If reading the native map's mask failed once, nothing retried, so the cover stayed. Switching between two maps with the same discovery bits also never rebuilt the fog | The mask read is retried 10× and then fog is skipped (the map is shown without fog). Fog state is reset on every map change, and a failure only counts for the map it happened on |
| Garbled map, crash, or blank map with HD map texture mods (Penumbra) | Everything assumed 2048×2048 | Any texture size is supported: the background is resampled to the foreground's size, and the result is always drawn at the size the map icons expect. If a substituted texture is missing or unreadable, the game's original is used |
| Black frame / dark block around the map with "hide window background/frame" in multi-monitor mode | A window crossing the game screen's edge gets its own black OS viewport; an opaque `ChildBg` style colour also showed through | Pinned to the main viewport while its centre is on the game screen (a window fully on another monitor is left alone). `ChildBg` is transparent for the map area |
| Quest/leve "map" button opens the map you're standing in instead of the quest's map | The quest lookup threw for every crafting leve (no start location, 1,120 leves) and for 415 quest steps with no location. The crash also skipped setting `ProcessingCommand`, so the window's follow-on-open snapped to the player's map. Name matching also compared raw SeString bytes and took the first of any same-named quests | Lookup never throws. It uses the game's `QuestId` hint to choose between same-named entries, falls back to the levemete for crafting leves, strips the quest icon glyph, and refuses to guess between same-named quests on different maps. With no answer it keeps the map the game itself selected |
| Quest "Gathering Location" map choice (e.g. *The Cycle of Life*) and gathering-log links leave the map where you are | Gathering links never switched maps: the game only places the markers on the target map (`SelectedMapSub`) and leaves the switch to the vanilla map, which Mappy replaces. Quest links ignored that and guessed from the quest title, which only knows the current step's NPC map, overriding the map the game had already switched to (920 vs 855 for The Cycle of Life) | Both link types now open the link's own `MapId`, else the map the game put the markers on, else (quest links) the map the game itself switched to, before centering. The title guess is only the last resort. When that map is a region overview (no territory, e.g. Yok Tural), the zone the game highlights (`SelectedMapSub`, e.g. Urqopacha) is opened instead. Each map link logs one `[OpenMap] Type=… MapId=… MarkerMap=…` debug line (set Dalamud log level to Debug to see it) |
| Slow GPU memory growth | Fog textures were replaced without being disposed | Old fog and blend textures are disposed on swap |
