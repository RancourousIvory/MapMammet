# Map Mammet

> [!NOTE]
> **AI disclosure:** The changes in this fork were made with the use of AI (Anthropic's Claude). The original Mappy was written by MidoriKami and is maintained by harbingerftw.

A Dalamud plugin that replaces the in-game map with a movable, resizable window.

Map Mammet is a fork of [Mappy](https://github.com/harbingerftw/Mappy), originally by **MidoriKami** and maintained by **harbingerftw**. All credit for the original plugin goes to them. This fork fixes maps that load black or blank, HD map textures, stutter when changing maps, and quest and gathering links that open the wrong map. See [NOTICE.md](NOTICE.md) for the full list of changes. If you don't need these fixes, install the official Mappy from the Dalamud plugin list instead.

## What it does

- Opens in place of the normal map, with the same key. With Dalamud's multi-monitor mode you can move it to another display.
- Lets you show, hide, resize and recolour every type of map icon.
- **Search** finds maps, aetherytes, aethernet shards and points of interest.
- **Right-click** the map for more: place a flag, or open the quest, FATE and flag history lists. Click an entry in a list to centre the map on it.
- Shows fog of war, your radar range and view cone, and can follow your character.
- Shows markers from other plugins that support it. Hide them all, or one plugin's, in the settings under **Map Functions**.
- Shows hunt marks if you use **Hunt Helper** (the marks in your train) or **Hunt Alerts** (S ranks on your current world, and where trains start). Neither is required.

It doesn't replace the minimap.

## Commands

`/mapmam` and `/mapmammet` do the same thing.

- `/mapmam`: open or close the settings.
- `/mapmam map toggle`: open or close the map.
- `/mapmam questlist toggle`, `/mapmam fatelist toggle`, `/mapmam flaglist toggle`: open or close the lists.
- `/mapmam help`: list every command.

## Coming from Mappy

The first time Map Mammet starts, it copies your Mappy settings if it finds them. Mappy's own files are never changed. Disable Mappy before you use Map Mammet, because both replace the map.

## Language support

English game clients only, for now. Want another language? [Open an issue](https://github.com/RancourousIvory/MapMammet/issues/new) and say which one you play in.

## Install

Map Mammet isn't in the official Dalamud plugin list. Add the Mammet plugins repository instead. It covers all of RancourousIvory's plugins:

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this URL into an empty row, click **+**, tick **Enabled**, and **Save**:
   ```
   https://raw.githubusercontent.com/RancourousIvory/MammetPlugins/main/repo.json
   ```
3. If you have the official **Mappy**, disable it.
4. Type `/xlplugins`, search for **Map Mammet** and install it. Updates arrive through the plugin installer like any other plugin.

Custom repositories aren't reviewed by the Dalamud team. Only add repositories you trust.

## For plugin developers

Other plugins can add markers to the map over IPC. [IPC.md](IPC.md) has the calls and an example.

## Building from source

1. Clone with `git clone --recurse-submodules https://github.com/RancourousIvory/MapMammet` (KamiLib is a submodule).
2. Build: `dotnet build MapMammet/MapMammet.csproj -c Release` (needs the .NET 10 SDK and XIVLauncher installed).
3. In game: `/xlsettings` > **Experimental** > **Dev Plugin Locations** > add the full path to `MapMammet\bin\Release\MapMammet.dll` in your clone > Save.
4. `/xlplugins` > **Dev Tools** > **Installed Dev Plugins** > enable **Map Mammet**.

The marker checks run outside the game: `dotnet run --project tests/MarkerHarness`.

## Releasing

First add a `## <version>` section to [CHANGELOG.md](CHANGELOG.md) saying what changed for players. They see it in Dalamud's plugin installer, and a release without one fails.

Push a version tag such as `v3.2.0.1`. The Release workflow builds the plugin with that version, attaches `latest.zip` to a GitHub release, and updates `repo.json` on `main`. [MammetPlugins](https://github.com/RancourousIvory/MammetPlugins) picks the new version up from there.

## License

Map Mammet is licensed under the GNU Affero General Public License v3.0 or later, the same license as Mappy. See [LICENSE](LICENSE).

Copyright (C) 2022 MidoriKami (original Mappy code), and Mappy's contributors.
Modifications copyright (C) 2026 RancourousIvory.
