# DillyRun for Guildrun Demo

[![Download latest release](https://img.shields.io/badge/Download-latest%20release-238636)](https://github.com/dillyg10/dillyrun/releases/latest)

DillyRun lets you try builds in the Playground, revisit past runs in Match History, and see what happened in a fight. It also helps you catch missed bonuses before combat and decide when to reroll or freeze the shop. Built for **Guildrun Demo 0.5.14** on Windows with **MelonLoader 0.7.3**.

[Playground](#playground) · [Match History](#match-history) · [Guildrun Wrapped](#guildrun-wrapped) · [Post-combat](#improved-post-combat) · [Fight warnings](#fight-warnings) · [Shop](#improved-shop) · [Installation](#download-and-install) · [Changelog](CHANGELOG.md)

<a href="https://www.youtube.com/watch?v=0wbKUWzrnh8"><img src="https://i.ytimg.com/vi/0wbKUWzrnh8/maxresdefault.jpg" alt="Watch the DillyRun overview on YouTube" width="640"></a>

[▶ Watch the DillyRun overview on YouTube](https://www.youtube.com/watch?v=0wbKUWzrnh8)

## Playground

Choose **Playground** from the main menu to try a build against a fight of your choice. Practice fights stay out of Match History and leave your campaign untouched. **You can’t open the Playground while a run is active**, including through the Play buttons in Match History.

![Playground board with a party hero, a reserve hero, equipment, and the Change Fight button](docs/images/playground.png)

### Build your team

Click an empty party or reserve slot to add a hero. Pick a B-rank specialization, try different class upgrades, and equip items. Search by name, description, or base stat. For example, `omnivamp` finds items with that stat, and `attack` skips items that only give Attack Speed.

| Add heroes to your lineup | Compare specializations before choosing one |
| --- | --- |
| ![Searchable party picker with hero portraits](docs/images/playground-party.png) | ![Ming’s three B-rank choices and their effects](docs/images/playground-specializations.png) |

Use the **+** under your relics to add one. You can also edit individual stats and set your shard balance, shards generated, Rush and Stall counts, and rerolls. This lets you try a late-run build without playing through the earlier fights.

### Pick an opponent

Open **Change Fight** to browse formations by act and floor. In **Act 1** or **Act 2**, open **No challenge** to see the six challenges and their effects. Choose one, then click a formation to apply it. To remove it, select **No challenge** and click the formation again.

Choose **Trials** and a tier to try Single Combat, Endurance, Demolition, or Rematch. The game shows the objective below **Change Fight**. You can also jump to an Endless floor or build your own encounter by adding enemies, dragging them into position, and adjusting their stats individually.

![Change Fight showing six enemy formation previews for Act 2, Floor 7](docs/images/playground-fights.png)

| Search for a relic | Build a custom encounter |
| --- | --- |
| ![Add Relic picker showing relic names and icons](docs/images/playground-relics.png) | ![Adding Frost Dragons with the enemy picker](docs/images/playground-enemies.png) |

Click **Fight**, review the results, then choose **Proceed** to return to the board. Change one thing and try again. Press **H** to hide or show the editor controls. **Leave** saves your standalone layout for next time. Playground can also open layouts saved by the standalone Integrated Sandbox.

In a fight you build from scratch, targeting and critical hits can vary between attempts. To retry a fight with its original setup, open it from [Match History](#revisit-a-fight).

## Match History

Open **Match History** from the main menu or the Escape menu. **Runs from before you installed DillyRun are included** if Guildrun’s local log archives still contain them. DillyRun imports those logs on first use and records new runs directly, including your B-rank choices. History is saved locally in `UserData/DillyRun/MatchHistory` under the game folder.

In **Red Rift**, you can win a fight and still lose the run by failing a requirement. Match History shows both results separately. It also corrects older entries automatically when the saved data confirms a loss.

![Match History with final party and reserve lineups, upgrades, items, relics, and run counters](docs/images/match-history.png)

### Guildrun Wrapped

Open **Match History → Stats** to compare the heroes and relics you start with to the ones you finish with. See your top four picks in each category and your favorite B-rank specializations. **Share** copies the card to your clipboard on Windows so you can paste it straight into Discord.

![Guildrun Wrapped in v1.5 showing favorite heroes and specializations, run records, items, relics, and lifetime totals](docs/images/guildrun-wrapped.png)

- **Explore your builds.** Hover a hero, specialization, item, or relic for its in-game tooltip. Your most played guild appears alongside its members. Hover the guild banner to read its Compendium entry.
- **Compare difficulties.** Hover **Games played** or **Wins** for the Red Rift, SSS, and Other totals. Beating the dragon counts as a campaign win even if you lose on an Endless floor.
- **Check your records.** See your longest weekly Red Rift streak from your Guildrun profile, your longest win streak across weeks, and your highest Endless floor. Rushes, shards generated, and Stalls each show your lifetime total and your best single run.

Stats includes completed runs imported from older logs. Starting picks come from Act 1, Fight 1. If that fight is missing, the run still counts toward your other stats.

Each hero and equipped item counts once per run across your final party and reserve, even if you equipped multiple copies. Item rankings exclude Rift Seal and temporary crystals. **Most played relic** counts Common, Rare, Epic, and Legendary relics you finished with. DillyRun saves a local index so reopening Stats doesn’t require reading every fight again.

### Find a build

Each row shows the result, difficulty, duration, final party and reserve, equipment, upgrades, relics, and totals for Rush, Stall, and shards generated. Hover portraits and icons to inspect the build.

- Search for several terms together with commas, such as `Ming, Red Rift, Tempered`.
- **Advanced Search** lets you combine filters for result, difficulty, hero, item, relic, specialization, and class upgrade. Search the choices by name or tooltip text.
- By default, search checks the final lineup. Turn on **Search fights** to find builds you used earlier, even if you later sold a hero or changed their upgrades. All terms must match within the same fight or the final row.
- Older logs sometimes leave a B-rank choice uncertain. Hover **?** to see the candidates and use **Possible matches** to include them in a search.

### Revisit a fight

Click a run to see how your team changed from fight to fight. Each row shows the opponents, how long the battle lasted, the result, and the items and relics you had at the time. A gray portrait with a skull marks a fallen hero.

Hover the gold diamond beside a challenge to read its modifier, or the blue diamond beside a trial to see which trial you played. With **Search fights** enabled, you can also search for names such as `Rapid Growth` or `Endurance`.

![Expanded run with both teams, fight durations, defeated heroes, and Play buttons](docs/images/match-history-fights.png)

Choose **Play** to load a copy of that fight into the Playground. Try a different formation or upgrade, then **Leave** to return to the same spot in Match History. Your original record stays intact. If an old log leaves a specialization marked **?**, the Playground selects the first listed option. You can change it before fighting.

You can browse history during a run, but **Play** stays disabled until the run ends. To watch a recorded fight as it happened, use [Replay on the results screen](#replay-and-show-recap).

When available, **Play** restores the original combat seed, party order, individual heroes and enemies, their positions, the act boss effect and its starting stacks, and temporary effects from event choices. This helps keep targeting and critical hits consistent when you retry a fight.

Playground replays use the recorded challenge or trial objective when available. If an older log only identifies the trial, the Playground uses the default objective for that fight’s tier. Missing details can change how the fight plays out.

## Improved post-combat

![Battle results with Tracker, Hero Stats, Advanced Stats, Rush and Stall totals, Replay, and Show recap](docs/images/post-combat.png)

### Tracker and trigger counts

Hover a hero’s bars to see where their damage, healing, and shielding came from. The winged boot and blue hand count **Rush** and **Stall** triggers in this fight. Hover either square to see how many times each source triggered. Red arrows point to the contributing relics, equipment, and abilities on the HUD.

**Results** lists shards generated during combat alongside your battle rewards. An item such as Thief’s Dagger gets its own line, so you can tell what the dagger earned separately from its holder. **Total Earned** includes those shards.

### Advanced Stats

Start with the star selected to compare everyone, or pick a portrait to focus on one hero. Match the portrait borders to the lines. Hover a line to highlight that hero across all visible graphs. Backup heroes who contributed damage, healing, or shielding keep their portraits across tabs, even on charts where they have no line.

- Use the left buttons to explore damage dealt, damage taken, healing and shielding, or combat attributes. Look for the coin bag to inspect relic contributions.
- Switch from totals to **Delta** to see changes each second. Hover a bar for the change and the resulting value. For example, an opening Attack bonus appears as a gain, then as a loss when it expires.
- Use the right buttons to show ability casts, Rush expirations, Stall triggers, and enemy actions. Hover a Rush icon to highlight when it was active. Red portrait outlines mark deaths.

### Replay and Show recap

Click **Replay** beside Proceed on the results screen to watch a recorded fight. Pause, change speed, or click a hero or enemy on the field to inspect their stats at that point in the replay. You can also right-click a hero on the party bar. Fast-forward skips the rest of playback and returns to results. Replay is unavailable if the recording is incomplete.

Already in the shop? Expand the damage tracker and click **Show recap** to review the previous battle without leaving your current screen. Switch between Tracker, Hero Stats, and Advanced Stats. Hover items, abilities, and stats on the hero cards, or hold Shift for more detail. Use **Close** or **×** to return.

## Fight warnings

![Hovering Fight draws red arrows to equipment on the field and the Emergency Rewind hourglass](docs/images/fight-warnings.png)

When **Fight** pulses red, hover it and follow the arrows before starting combat. You can still fight with a warning active.

### Hero positioning

Check the highlighted item or ability for its placement requirement. For example, moving a hero into the right row can restore a missing bonus. The warning updates as you change your formation.

### Rift Seal

If the wearer’s classes can no longer advance the remaining class objectives, the arrow points to the seal. Move it to a hero whose class still needs wins.

### Emergency Rewind

On **Act 1’s fifth regular fight**, an arrow points to the hourglass if Emergency Rewind is still available. Hover the hourglass to see the stored shards and a reminder that a defeat will cash them in. The reminder stays off during trials and when you field just one hero, even if you have heroes in reserve.

Choose which reminders appear under **Settings → DillyRun → Fight warnings**. Rift Seal, item placement, ability placement, and Emergency Rewind each have their own switch.

## Improved shop

![Shop with an A-rank pity tracker at 4/5, Freeze Shop and Key Fragment reminders, and Stall Active on Patient Flask](docs/images/shop.png)

### Pity tracker

The bar beside Proceed tracks progress toward an **A-rank hero in Act 1** or an **S-rank hero in Act 2**. In the screenshot, **4/5** means four fresh rolls have missed the target. After the fifth miss, the gold bar shows your chance on the next fresh roll. Seeing the target rank resets the counter. Frozen offers add no pity.

### Auction House freeze and Key Fragment reminders

Hover a pulsing **Proceed** button in the last regular shop before the first campfire. An arrow points to **Freeze Shop** so you can carry heroes into the Auction House for a chance at higher ranks. Freezing clears that reminder. At the auction, portraits show your frozen lineup, and a gold highlight and snowflake identify matching heroes.

Before the first two campfires, a separate arrow points to an available, unpurchased **Key Fragment**. The extra shop after Emergency Rewind skips both reminders. Toggle them independently under **Settings → DillyRun → Shop warnings**.

### Rush and Stall counters

Check **Rush Active** or **Stall Active** before buying an item that benefits from triggers. In the screenshot, Patient Flask shows **Stall Active: 1**, meaning your current lineup has one eligible Stall. **Triggered** counts what has already happened in the run. **Active** counts what your current setup can trigger.

These counts also appear on relevant upgrade choices and Compendium cards. Press **Tab** to see active counts in parentheses beside the run totals, including zero. Backup-only effects count in reserve, and separate timers count individually.

## Download and install

1. Close Guildrun Demo. In Steam, right-click **Guildrun Demo** and choose **Manage → Browse local files**.
2. Choose one download from the [latest release](https://github.com/dillyg10/dillyrun/releases/latest).
   - [With MelonLoader](https://github.com/dillyg10/dillyrun/releases/latest/download/dillyrun-with-MelonLoader.zip) for a first-time mod installation.
   - [Mod only](https://github.com/dillyg10/dillyrun/releases/latest/download/dillyrun-mod-only.zip) if MelonLoader is already installed.
3. Extract the contents into the game folder, alongside Guildrun.exe. Both downloads place the mod at Mods/dillyrun.dll. If upgrading from the development build, remove Mods/GuildrunUtility.dll so only one copy loads.
4. Launch the game through Steam. Allow time for MelonLoader to finish setup on first launch. Complete a fresh fight to use Replay.

To uninstall dillyrun, close the game and remove Mods/dillyrun.dll.

### Update notifications

DillyRun checks GitHub for the latest public release when you reach the main menu. If an update is available, a notice above the wishlist links to that version's release notes and downloads. **Skip this version** dismisses the notice until a newer release comes out, even after restarting the game.

Checks are on by default and run at most once an hour during a session. Turn them off under **Settings → DillyRun → General → Check for dillyrun updates**. You choose when to download and install an update.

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

### macOS (Apple Silicon, experimental)

DillyRun runs on the macOS Steam build with a patched MelonLoader and Il2CppInterop. The Windows downloads do not work there. See [macos/README.md](macos/README.md) for the full setup.

## Build from source

With the .NET 6 SDK and the game's MelonLoader-generated IL2CPP assemblies installed, run the following command.

~~~powershell
dotnet build mod/dillyrun.csproj -c Release
~~~

The output is outputs/dillyrun.dll. Set the MSBuild properties GameDir and Net6Runtime if your game or runtime is installed in a different location.
