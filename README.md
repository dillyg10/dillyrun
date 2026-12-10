# dillyrun - Guildrun Utility Mod

[![Download latest release](https://img.shields.io/badge/Download-latest%20release-238636)](https://github.com/dillyg10/dillyrun/releases/latest)

A Windows mod for Guildrun Demo that adds fight replays, second-by-second combat stats, formation warnings, and shop reminders. Built for Guildrun Demo **0.5.14** with **MelonLoader 0.7.3**.

## Features

- **Fight replays.** Replay the last recorded battle from its results or leaderboard screen. Pause, skip back to results, change battle speed, and right-click a hero on the field or in the party bar to inspect them. Playback includes health and status indicators, damage numbers, combat effects, voices, and battle music. An incomplete recording disables Replay. If playback diverges from the original, it returns to results.
- **Advanced Stats.** Open this tab on the fight results screen to compare the whole party or inspect one hero. Graphs show damage dealt, damage taken, healing, shielding, and changes to combat stats. Switch between cumulative values and per-second changes, then hover a point or bar for its values. Relic damage gets its own selector when recorded.
- **Combat events.** Show ability casts, Rush expirations, Stall triggers, and enemy casts and deaths on the graphs. Ally deaths have red markers. Hover a Rush marker to see its active window, including overlapping activations.
- **Fight summary.** Results lists generated shards by source and includes them in Total Earned. Hover Total Rushes or Total Stalls in Tracker for a source breakdown and arrows to the contributing equipment, abilities, and relics.
- **Rush and Stall counts.** Relevant tooltips and Compendium ability cards show how many current sources can trigger each keyword.
- **Formation warnings.** Before combat, a red warning on Fight flags unmet positioning conditions. Hover Fight to see arrows to the affected equipment on the field and abilities in the party bar. The Rift Seal also warns when its wearer cannot advance a remaining class quest.
- **Frozen shop reminder.** The Auction House shows portraits from your frozen shop. Matching auction heroes get a gold highlight and a snowflake beside their rank, even when their rank differs from the frozen offer.
- **Shop pity bar.** Track progress toward an Act 1 A-rank or Act 2 S-rank hero. After five misses, the bar turns gold and shows the chance on the next fresh regular shop roll. Hover the bar for the rules.

## Download and install

1. Close Guildrun Demo. In Steam, right-click **Guildrun Demo** and choose **Manage → Browse local files**.
2. Choose one download from the [latest release](https://github.com/dillyg10/dillyrun/releases/latest).
   - [With MelonLoader](https://github.com/dillyg10/dillyrun/releases/latest/download/dillyrun-with-MelonLoader.zip) for a first-time mod installation.
   - [Mod only](https://github.com/dillyg10/dillyrun/releases/latest/download/dillyrun-mod-only.zip) if MelonLoader is already installed.
3. Extract the contents into the game folder, alongside Guildrun.exe. Both downloads place the mod at Mods/dillyrun.dll. If upgrading from the development build, remove Mods/GuildrunUtility.dll so only one copy loads.
4. Launch the game through Steam. Allow time for MelonLoader to finish setup on first launch. Complete a fresh fight to use Replay.

To uninstall dillyrun, close the game and remove Mods/dillyrun.dll.

### Linux (Steam Proton)

The mod also runs under Proton. After the steps above, and before launching:

1. Set the game's Steam launch options (**Properties → General**) so Wine loads MelonLoader's version.dll:

   ~~~
   WINEDLLOVERRIDES="version=n,b" %command%
   ~~~
2. Install the .NET 6 runtime into the game's Proton prefix by extracting the [Windows x64 runtime ZIP](https://builds.dotnet.microsoft.com/dotnet/Runtime/6.0.36/dotnet-runtime-6.0.36-win-x64.zip):

   ~~~sh
   unzip dotnet-runtime-6.0.36-win-x64.zip -d ~/.local/share/Steam/steamapps/compatdata/4425970/pfx/drive_c/"Program Files"/dotnet
   ~~~

If the mod does not load, check MelonLoader/Latest.log in the game folder.

## Build from source

With the .NET 6 SDK and the game's MelonLoader-generated IL2CPP assemblies installed, run:

~~~powershell
dotnet build mod/dillyrun.csproj -c Release
~~~

The output is outputs/dillyrun.dll. Set the MSBuild properties GameDir and Net6Runtime if your game or runtime is installed in a different location.
