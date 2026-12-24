# Changelog

## v1.5

### Guildrun Wrapped

Open **Match History → Stats** to see your favorites and records across completed runs, including runs from before you installed DillyRun when Guildrun’s logs are still available.

- See your four most played heroes and their most picked B-rank specializations, your favorite items and relics, and your most played guild. Rankings use the final party and reserve. Starter and Unique relics are excluded.
- Find out which dragon you defeated most, see your three most defeated enemies, and check lifetime totals for Rushes, Stalls, and shards generated.
- Compare your longest weekly Red Rift streak with your longest streak across weeks and see your highest Endless floor. Hover **Games played** or **Wins** for a Red Rift, SSS, and Other breakdown. A dragon victory stays a win if you later lose in Endless.
- Hover heroes, specializations, items, relics, and enemies for in-game tooltips. Hover the guild to see its members. Click **Share** on Windows to copy your card to the clipboard.
- Stats saves a local index after the first import. Corrected or removed runs now update the totals, too.

### Update notifications

The main menu now links to the latest GitHub release when an update is available. Choose **Skip this version** to wait for the next one, or turn off checks under **Settings → DillyRun → General**.

### Fixes

- Fixed inflated **Stall Active** counts when several effects shared one timer. Separate timers and separate copies of an item still count individually.
- Fixed missing **Rush Active** and **Stall Active** counts on item tooltips, including when holding Shift, and a recurring tooltip error during runs.
- Fixed Match History showing stale results when an existing run was corrected without changing its filename.

## v1.4.4

### Red Rift crash fix

Fixed a crash that could happen when you lost a Red Rift fight after using Emergency Rewind. Match History now reads the outcome from the completed battle and the run summary. A rewind keeps the run open, and the final loss is recorded once.

## v1.4.3

### Campaign crash fix

Fixed a crash that could occur when starting a fight in a regular run, including Red Rift. Match History now reads the party order and act boss effect more safely and skips the party order lookup entirely for solo fights.

## v1.4.2

### Playground replays

- **Fights opened from Match History now play out more consistently.** DillyRun restores the original party order, enemy positions, and individual hero and enemy IDs when available. This helps keep targeting and critical hits consistent across retries.
- Fixed a bug that could apply **Red Rift twice** when loading a fight or clicking **Proceed**.
- Replays now use the original act boss effect and its starting stacks, including Frost, Burn, and Poison. New recordings also keep temporary combat effects from event choices.
- Fixed completed quests paying out shards, items, or heroes again when a fight loaded or reset.

### Match History

- Fixed **Red Rift losses** showing up as victories or disappearing from history. Missing a required Key Fragment, taking a reward you needed to skip, or exceeding the hero death limit now counts as a run loss. A fight you won still shows as a victory in the breakdown.
- DillyRun automatically corrects older results when the saved fight data or local logs confirm the loss. No manual reimport is needed.

### Replay limits

Older logs can be missing details such as a specialization or boss effect. Those fights may still play out differently from the original run.

## v1.4.1

### New features

- **Playground challenges** let you try all six challenges in Act 1 and Act 2. Open **Change Fight**, choose a challenge, then click a formation to apply it.
- **Trials** now use the tier you select in **Change Fight**. The game shows the objective below the button, including for Rematch.
- **Match History** marks challenges with a gold diamond and trials with a blue one. Hover to see the details, or enable **Search fights** to find them by name. **Play** restores the recorded effect when available.

### Bug fixes

- Fixed missing **Scaling Attack** and **Scaling Speed** warnings. Both check for exactly one adjacent ally.
- Fixed an issue where the **Scaling Attack** arrow could point to a health bar and **Critical Defenses** could lose its arrow when the party bar refreshed.
- **Emergency Rewind** stays quiet when you field just one hero, even with heroes in reserve.
- **Change Fight** no longer covers the challenge banner. Removed the duplicate Rematch control.

### Replay notes

Older logs sometimes omit the trial objective. In that case the Playground uses the default for that tier. Repeated Playground fights can still vary slightly in crits and targeting.

## v1.4.0

### New features

- **Playground** lets you build a party and reserve, choose upgrades, equip items, and add relics. Pick a fight by act and floor or build your own enemy formation. Adjust stats and counters, then use **Proceed** after a fight to try another variation.
- **Match History** shows your finished runs, including runs from **before you installed DillyRun** if Guildrun still has the local logs. DillyRun records new runs directly, including B-rank specializations. Expand a run to see each fight, both teams, fallen heroes, equipment, relics, and Rush, Stall, and shard counts.
- **Search** combines terms like `Ming, Red Rift, Tempered`. Advanced Search lets you filter by result, difficulty, hero, item, relic, specialization, or class upgrade. Turn on **Search fights** to find builds you changed before the end of a run.
- **Play** opens a copy of a past fight in the Playground. Try a change, then choose **Leave** to return to your place in Match History. You can browse history during a run, but **the Playground and Play buttons are unavailable while a run is active**.
- **Post-combat Replay** now lets you click an enemy on the field to inspect its stats during playback.

### Bug fixes

- **Advanced Stats** now credits backup heroes for damage, healing, and shielding that could be missing from the charts and recap. Contributing backups keep their portraits when you switch tabs, even when they have no data on the selected chart.
- **Fight warnings** no longer point to a hero because the previous occupant of that party slot had a positioning requirement. The checks use the current hero’s abilities and upgrades.
- **Rush Active and Stall Active** counts on upgrade choices stay visible when you hover, hold Shift, or return from checking the shop. Switching between descriptions no longer drops or repeats the counts.

### Known issue

Repeating the same fight in the Playground can produce small differences in crits, targeting, and other combat events. For older runs with a **?** specialization, Play starts with the first listed choice. You can change it before fighting.

## v1.3.0

### New features

- **Show recap** reopens the previous battle from the expanded damage tracker. Check rewards, hover Tracker bars and hero cards, or explore Advanced Stats without leaving the shop.
- **Fight warnings** now include an optional Emergency Rewind reminder on Act 1’s fifth regular fight. Hover Fight to find the hourglass and check how many shards you could cash in.
- **Shop warnings** remind you to freeze heroes before the Auction House and point out an unpurchased Key Fragment before the first two campfires.
- **Settings → DillyRun** lets you turn each fight and shop reminder on or off independently.
- **Rush and Stall counts** now appear on hero upgrade choices and beside your run totals in the Tab overview. The numbers in parentheses show what your current lineup can trigger.

### Bug fixes

- Replays no longer give away the outcome of a later fight with early victory music. Reduced the hitch when combat starts.
- Combat earnings now credit the item or relic that generated the shards, so Thief’s Dagger earnings no longer get lumped in with its holder’s.
- Advanced Stats now includes healing and shielding from relics, even when they dealt no damage.
- Corrected Rush and Stall counts for reserve heroes, backup-only effects, and abilities with multiple timers.
- Improved warning arrows for misplaced equipment and abilities. Trials skip the fifth-fight reminder, and the extra shop after Emergency Rewind skips the pre-campfire Proceed warning.

## v1.2.0

* Added Advanced Stats to fight results. Compare heroes across damage, healing, shielding, damage taken, and combat attributes, with per-second values and hover details.
* Added per-source shard earnings to Results and Total Earned. Tracker now shows Rush and Stall totals, source breakdowns, and arrows to contributing HUD icons.
* Added current Rush and Stall source counts to relevant tooltips and Compendium cards.
* Added a fast-forward button to skip replay playback and return to results. Closely spaced death markers now stack so their individual times can be inspected.
