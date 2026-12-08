# Task tracking: next batch of improvements (2026-12-08)

Read-only audit on worktree `wt-event-tasks` (commit `f5913af`). Builds on `meta-audit-2026-12.md`; nothing implemented
there is re-proposed. Event-only loot (`EventOnlyLoot.cs`) is out of scope (separate redesign).

## Method and caveats

- **Live stats**: `GET https://sky.coflnet.com/api/tasks` and `/api/tasks/<slug>`, fetched 2026-12-08 ~12:00 UTC
  (207 tasks). These still reflect the previous deploy: the Mining Fiesta, Flexbone, Moonglade woodcutting, Ender Nodes and
  Treasure Hoarder changes from the last batch are not visible yet, so Glossy Gemstone and Spooky loot still show up.
- **Loki**: `{service_name="sky-player-state"} |= "Profit summary for"`, last 24-72 h, plus `count_over_time` /
  `sum_over_time` with `unwrap` on the item counts. Summaries come every ~5 min per player (steady players: 300-325 s
  apart) or at every zone change. Player names are replaced by "Player A/B/..." below.
- **Bazaar**: `https://sky.coflnet.com/api/bazaar/<tag>/snapshot` (`sellPrice` = insta-sell, the price tasks use,
  `PriceMerge.cs:30-31`).
- **Sweep**: every task's top drops (>= 8% of its value) checked against the tag being named anywhere in its class
  (`MethodName` lookup). This flags many intended shared-list drops (dungeon loot, gem qualities); the items below are the
  hand-checked real leaks.

## Ranked improvements

Ranking = popularity (tracked hours, contributors, how visible the headline is) x how wrong the number is.

### 1. Lunar Moth Trapping: bait is not charged per moth and trap backlogs are rated on seconds of play

- **Task**: `lunar-moth-trapping` - **31.10M/h** headline, 23.2 h, 20 players, best zone The Garden **91.2M/h**.
  Drops: Sunset I 55.5/h (30.6M), Lunar Moth shard 143.9/h (21.4M), three compacted flowers ~50/h each (7.6M),
  Moondew **-12/h** (-5.9M, the formula top-up, not observed).
- **Evidence (Loki)**:
  - Player A (active trapping): a summary every 23-41 s, each one moth: `76x ENCHANTED_WILD_ROSE, 76x ENCHANTED_SUNFLOWER,
    77x ENCHANTED_MOONFLOWER, 1x COMPACTED_* each, 1-3x SUNSET_1, 3x SHARD_LUNAR_MOTH` -> ~100 moths/h.
  - Player B (trap backlog): `4x SUNSET_1` at Plot - 10, `4x` at Plot - 11, `4x` at The Garden, all within 6 s; the same
    pattern an hour earlier at four plots. The books came out of traps that filled while the player was away, but the
    period time is the few seconds of collection.
  - No summary of either player holds a matching Moondew loss.
- **Wiki** (https://hypixelskyblock.minecraft.wiki/w/Lunar_Moth): moths spawn only in Pest/Mouse/Vermin Traps baited
  with Moondew; Sunset I 35%; Enchanted Sunflower/Moonflower/Wild Rose each "2 + 1 every 11 Farming Fortune" at 100%; no
  spawn rate or hourly cap on the page. The code's 12 moths/h ceiling (`BaitsPerHour`, from "about 1 Pest per 15
  Minutes" per trap) is contradicted by ~100 moths/h for Player A.
- **Economics**: one moth gives 0.35 x 551k (Sunset) + ~3 shards x 149k (only when lassoed) + ~60k of flowers = 0.25-0.70M
  and burns one Moondew at **491k**. Net per moth is -0.24M..+0.21M; the 31M/h headline books the gains of 50-150
  moths/h against 12 Moondew/h.
- **Code**: `HuntingTasks.cs:326` (`BaitsPerHour = 12`), `:330` (`FormulaCosts MOONDEW`), `:333` (drops scaled to the
  same 12/h), `:337` (`MaxCostScale` = 1 caps the cost top-up at the formula).
- **Proposed change**: charge Moondew per moth, not per hour. Count moths from the period (`max(Sunset / 0.35,
  flower triplets)`; a flower triplet = one of each of the three enchanted flowers in equal count) and top the observed
  Moondew up to that count (a per-drop cost scale instead of `MaxCostScale` per hour). Mark the task
  `MostlyPassive` (traps fill offline), like Composter/Forge (`ComposterTask.cs:27`), so the published figure is per
  trap-hour, not per collection-second.
- **Regression test** (`HuntingFishingAudit.Tests.cs`): a 5-minute period with 10 flower triplets, 4 Sunset I and 30
  moth shards and no Moondew folds with a Moondew cost of 10 x 491k; a period with 12 Sunset I collected in 6 s does not
  publish more than the per-moth net.
- **Effect**: headline from 31M to roughly 0-10M/h (net of bait), Garden best zone no longer 91M.
- **Risk**: Hunting Fortune changes shards per moth, so shards are not a moth counter; flower triplets are. Mayor
  Finnegan (Pest Eradicator) may be what raises the spawn rate now.
- **Needs**: user decision (passive vs active rating) and one in-game capture: does every moth consume one Moondew,
  and how many moths does a trap hold while offline.
- **Implemented** (2026-12-08, user decision: passive, per moth): `LunarMothTrappingTask` is `TaskType.Passive`; each moth
  (`LunarMothCount`: flower triplet / 77, compacted = 160, floored by Sunset I books, books beyond the flower count's
  expectation / 0.35, shards / 3) is charged one Moondew on top of the Moondew seen spent (no per-hour cap) and counts for
  5 minutes (12 moths per hour of three baited traps), in the fold, the personal view and the zone seconds. Published
  coins/hour = net of 12 moths. Tests in `LunarMothTrapping.Tests.cs`.

### 2. Lunar Moth kills leak into Moonflower/Sunflower/Wild Rose farming through `CropBulk`

- **Tasks**: `moonflower-farming` 21.34M (141.8 h, 125 players), `wild-rose-farming` 19.87M (78.1 h, 126),
  `sunflower-farming` 15.58M (61.3 h, 106).
- **Evidence**: each flower task holds the other two flowers at moth-like ratios: Moonflower Farming has Compacted Wild
  Rose 26.4/h (6.4%) and Ench Wild Rose 1,819/h; Sunflower Farming Compacted Wild Rose 19/h + Compacted Moonflower 7.3/h;
  Wild Rose Farming Compacted Sunflower 23.5/h. Sunset I appears in Moonflower Farming (0.2/h). One moth drops ~77 of
  each flower (Loki, Player A), so 10 moths in a 5-minute period are ~9.2k enchanted flowers/h of each.
- **Code**: `HuntingTasks.cs:340-345`: `CropBulk` gives a period with >= 6,000/h of one enchanted crop to farming. A
  moth-heavy period crosses it with flowers that are moth loot.
- **Proposed change**: exclude the flower triplet (equal counts of the three enchanted flowers) from `CropBulk`'s count,
  or skip the bulk rule when `SHARD_LUNAR_MOTH`/Sunset is present and the three flowers are within ±10% of each other.
- **Regression test** (`MethodDetection.Tests.cs`): a Garden period with 770x each of the three enchanted flowers,
  4 Sunset I and 30 moth shards classifies as Lunar Moth Trapping; a period with 8,000 Ench Moonflower only stays
  Moonflower Farming.
- **Effect**: flower tasks lose ~5-10% (the cross-flower and Sunset value), Lunar Moth Trapping gets its periods.
- **Risk**: low; real farming yields one flower per plot.
- **Implemented** (2026-12-08): `LunarMothTrappingTask.CropBulk` now ignores the flower triplet (equal Ench Sunflower/Moonflower/Wild Rose within 10%); tests in GatheringTaskAudit.Tests.cs.

### 3. Honeycomb Gathering swallows Critter Safari runs (island key "Torrhus")

- **Task**: `honeycomb-gathering` 12.60M, 51.4 h, 149 players. Best zone **Critter Safari 21.7M (39 players)**, ahead of
  Torrhus Canyon 10.2M (147).
- **Evidence**: Safari-only shards are 7.97M of its 11.68M top-20 value (68%): Hideonwall 14/h, Hideonfloor 10.2/h,
  Bluebird 31.6/h, Snoozle, Chuckwalla, Fluffling, Parakeet, Strongarm, Mantis Shrimp, Gimmiegold, Flitter, Gemzie, Macaw.
  Honeycomb itself is 1.0M (Ench Honeycomb 64.6/h).
- **Code**: `ForagingTasks.cs:146` `Locations => ["Torrhus"]`. The Torrhus Canyon hunting task already warns that the
  island key covers the Critter Safari (`HuntingTasks.cs:586`).
- **Proposed change**: `ExcludedZones => ["Critter Safari", "Critter Safari Entrance"]` on Honeycomb Gathering (or list
  the canyon zones explicitly, as `TorrhusCanyonHuntingTask` does). `tiki-hunting` also lists Critter Safari as a best
  zone (8.2M, 3 players): exclude it there too.
- **Regression test** (`GatheringTaskAudit.Tests.cs`): a Critter Safari period with 2 Honeycomb and 6 Hideonwall shards
  classifies as a Critter Safari biome task, not Honeycomb Gathering.
- **Effect**: Honeycomb Gathering drops to ~4M/h; the Safari biome tasks gain ~10-15 h of runs.
- **Risk**: none.
- **Implemented** (2026-12-08): Honeycomb Gathering and Tiki (Hunting) exclude Critter Safari and Critter Safari Entrance (`TorrhusLandZones.SafariZones`); test in GatheringTaskAudit.Tests.cs.

### 4. Critter Safari loot share task absorbs most Safari runs

- **Tasks**: `critter-safari-party-loot-share` **14.52M**, 86.7 h, 76 players vs the four biome tasks `forest` 3.96M
  (14.3 h), `haunted` 3.14M (10.1 h), `cavern` 2.03M (5.6 h), `icy` 2.46M (1.7 h) - the loot share task holds 73% of
  Safari hours.
- **Evidence**: its drops are the union of all four biomes' shards (Hideonwall 25.5/h, Hideonfloor 20.7/h, Bluebird
  50.3/h, Snoozle 22/h, ...). Any loot-share chat marker moves the whole run, own catches included, into it.
- **Code**: `HuntingGapTasks.cs:201` (detection = `SAFARI_LOOT_SHARE`), `:224` (the biome tasks veto any period with
  the marker).
- **Proposed change**: let the biome tasks keep the run and book the shared shards as a breakdown line ("from other
  players' catches"), or make the loot share task win only when the shared shards are the majority of the run's value.
  Needs a decision on what the public number should mean (a solo-capsule run vs a full instance).
- **Regression test** (`HuntingGapTasks.Tests.cs`): a run with 6 own Hideonfloor catches, 2 shared shards and the loot
  share marker classifies as Critter Safari (Forest).
- **Effect**: biome tasks get 4x more data; the 14.5M figure (inflated by other players' catches) stops being the
  headline Safari method.
- **Needs**: user decision.
- **Implemented** (2026-12-08, user decision: split by shard biome, no loot share task): `CritterSafariPartyTask` is
  unregistered; the biome tasks no longer veto the marker. A run with the marker and shards of two or more biomes is split
  at fold time (`MethodTask.FoldParts`, `CritterSafariLootShare`): each biome task gets its biome's shards with the run's
  full time (other items stay with the classified biome), so a party's total is the sum of the biome rates; values,
  realized ledger and zone values add up to the run's. The personal view counts the same part (`MethodTask.OwnParts`).
  Runs without the marker are not split. Tests in `CritterSafariLootShare.Tests.cs` and `HuntingGapTasks.Tests.cs`.

### 5. Single-item tasks priced off thin or wide-spread bazaar products

| Task | headline | top item (share) | bazaar insta-sell / insta-buy | weekly insta-sells |
|---|---|---|---|---|
| bladesoul | 16.57M (3.2 h, 63 ppl, 3 min each) | Magma Urchin 1.3/h (88%) | 11.20M / 12.46M | 1,543 |
| barbarian-duke-x | 18.71M (5.6 h) | Magma Urchin 0.8/h (50%) | same | same |
| mage-outlaw | 3.54M | Magma Urchin 0.2/h (58%) | same | same |
| corleone | 18.75M (47.7 h, 40 ppl) | Corleonite 18.4/h @950k (91%) | 800k / 980k | 18,497 |
| x-y-and-z-mystic-marsh | 19.93M (0.8 h) | Y 186.8/h @100,001 (95%) | Y 100k / 153k; X 10k / **100k** | 9,617 |
| cobblestone-mining | 0.46M | DIAMOND_ORE 18/h @20,000 (74%) | not on the bazaar (AH) | - |

- Corleone's own price (950k) is above today's insta-sell (800k), so the published drop price is stale or comes from a
  different price source than the snapshot.
- **Code**: `PriceMerge.cs:30-31` (positive bazaar sell price always wins).
- **Proposed change**: for a task whose top item is >= 80% of its value, price that item with a volume guard
  (e.g. min(insta-sell, 7-day median sell) when weekly insta-sells < 5,000), and show "depends on one item" on the task.
  `DIAMOND_ORE` (an AH-only block) should be valued like Diamond x1 or dropped.
- **Regression test** (`PriceMerge.Tests.cs`): a product with a 10x spread and < 5,000 weekly sells is priced at the
  guarded value; Bladesoul's formula estimate uses it.
- **Effect**: Bladesoul/Duke/Corleone headlines become robust to one listing; Cobblestone Mining loses its fake 74%.
- **Needs**: user decision (pricing policy).
- **Decided and implemented** (2026-12-08): every bazaar product is valued at 0.7 x 7-day median sell offer + 0.3 x
  current instant-sell price, capped at 2x the instant-sell price and at 1.2x for items the sacks hold (`BazaarTaskPrice`,
  `SackItems` = NEU `constants/sacks.json`; medians from SkyBazaar `/movement` samples refreshed hourly in
  `BazaarWeeklyMedians`), gains and costs alike; vanilla ore blocks and Stick are valued at their NPC sell price
  (`VanillaPriceOverrides`, NPC prices from SkyItems `/items/npcSell`). Each estimate also carries the rate at instant-sell
  prices and how long an hour's bazaar loot takes to sell through sell offers (`TaskSellAnalysis`, 10% of the weekly
  instant buys). Compactor inputs across a period end are no longer counted twice (`TaskPeriodFolder.IsCompactionInput`).

### 6. Formula seeds far off the live rate (cold-start and thin-task estimates)

The last batch reseeded gems, foraging, Flint, Flare and Thyst. Thin tasks where the 2 pseudo-hours of formula still
dominate the published rate (implied formula = (published x (h+2) - observed x h) / 2):

| Task | file:line | formula | live observed | published | observed sum |
|---|---|---|---|---|---|
| matcho | `MobFarmTasks.cs:91` | 260 shards/h (~18.8M) | 16.6 shards/h, 0.7 h | 13.56M | 2.8M |
| kuudra-t4 | `KuudraTasks.cs:254` | `PaidChestFormulaDrops(100)` (~0.7M implied) | essence 5,716/h, 0.5 h | 2.51M | 9.6M |
| water-worm-fishing | `FishingTasks.cs:309` | Worm Membrane 9/h | 139/h, 0.3 h | 1.26M | 6.1M |
| obsidian-defender-hunting | `HuntingTasks.cs:223` | shard 180/h | 35.5/h, 2.8 h | 2.00M | - |
| coal-mining | `GemMiningTasks.cs:180` | Ench Coal 500/h | 24,650/h, 73.9 h | 35.10M | - |

- Matcho spawns only after the Blazing Volcano erupts (every 120-150 min, `MobFarmTasks.cs:92`), so 260/h is 15x the
  live rate. Kuudra T4 sits between T3 (14.05M) and T5 (70.0M) but its formula pulls it to 2.51M.
- **Proposed change**: reseed to the live medians (Matcho ~17/h, Obsidian Defender ~36/h, Water Worm membranes
  ~140/h, Coal ~20k Ench Coal/h, Kuudra T4 from T3/T5 chest counts).
- **Regression test**: extend `ReseededFormulas.Tests.cs` with these tasks (within 2x of the documented medians).
- **Effect**: Matcho 13.6M -> ~3M; Kuudra T4 2.5M -> ~8-10M; small for mature tasks.
- **Risk**: none.
- **Implemented** (2026-12-08): Matcho 17/h, Obsidian Defender 36/h, Water Worm membrane 140/h, Ench Coal 20,000/h, tests in ReseededFormulas.Tests.cs. Kuudra T4 NOT changed: its chest counts (teeth 2.43, essence 800 + 100) already lie between T3 and T5 and match the observed 5,716 essence/h; the gap is the unmodelled rolled loot, not a seed.

### 7. Sack notification redelivery is ignored by the booking path

- **Code**: `CollectionListener.cs:402` calls `SackLedger.Apply(...)` and drops its result; `:417-436` then books every
  sack line into `ItemsCollectedRecently` regardless. `SackLedger.cs:22-33` returns false both for a redelivery within
  10 s and for an anonymous state, so the caller cannot simply return on false.
- **Evidence searched**: the three heaviest Magma Fields coal miners (Players C/D/E, 24 h) logged 4,047-7,211 Ench Coal
  per 5-minute summary with steady values (no 2x spikes), and the repeated identical Garden summaries turned out to be
  real Lunar Moth kills (item 1). No Loki line records a redelivery today, so the double booking is neither proven nor
  ruled out for crops.
- **Proposed change**: make `Apply` return an enum (`Applied`, `Redelivery`, `Anonymous`), skip the booking on
  `Redelivery`, and log at Information `"Ignored redelivered sack notification for {playerId}: {count} items"` so one
  deploy shows how often it happens.
- **Regression test** (`CollectionListenerInventory.Tests.cs`, next to
  `RedeliveredSackNotificationIsAppliedToTheLedgerOnce`): the same "Added items:" text twice within 10 s adds the
  items to `ItemsCollectedRecently` once; 11 s apart adds them twice; an anonymous state still books them.
- **Effect**: closes the open audit item; size unknown until the log runs (cheap insurance).
- **Risk**: two genuinely identical sack batches inside 10 s (same items, same counts) would be booked once.
- **Implemented** (2026-12-08): `SackLedger.Apply` returns `ApplyResult` (Applied/Redelivery/Anonymous); `HandleSackNotification` returns early with an Information log on Redelivery; tests in CollectionListenerInventory.Tests.cs and SackLedger.Tests.cs.

### 8. Blue Jay hunting is invisible (Torrhus Canyon hunting is a fallback)

- **Tasks**: `torrhus-canyon-hunting` 2.23M, 0.2 h, 3 players; its value is 97% Timil shards (fishing-net critter),
  Blue Jay shards show up only as strays (Helix Foraging 1.0/h, Tiki 1.3/h, Hideonsun 1.0/h).
- **Claim**: IWasChosen Blue Jay (Torrhus Heights) 40M/h; Blue Jay shard insta-sell **35.8k** (insta-buy 91.3k, 7.8k
  weekly sells) -> ~1,100 shards/h needed.
- **Code**: `HuntingTasks.cs:582-600`: `Fallback => true` (only periods without another task) with five critters pooled;
  a Blue Jay session next to Helix trees goes to Helix Foraging.
- **Proposed change**: a dedicated `Blue Jay (Hunting)` task (Torrhus Heights, detection `SHARD_BLUE_JAY`, not a
  fallback) with a `BulkYield`-style claim of >= 20 Blue Jay shards/h over Helix Foraging; keep the canyon task as the
  fallback for the other critters.
- **Regression test** (`HuntingGapTasks.Tests.cs`): a Torrhus Heights period with 12 Blue Jay shards and 150 Ench Helix
  Logs classifies as Blue Jay (Hunting).
- **Effect**: the method becomes measurable; today there is no number to compare the 40M claim with.
- **Needs**: in-game capture of a Blue Jay session (shards per catch with Hunting Fortune) to set the threshold.

### 9. Lapis Mining is mostly Lapis Zombie loot

- **Task**: `lapis-mining` 0.84M, 6.6 h, 88 players (4.5 decayed min each). Lapis armor pieces 14.4/h (0.59M) and
  Lapis Zombie shards 168/h (0.19M) are 93% of the value; Ench Lapis 18/h is 1%.
- **Code**: `GemMiningTasks.cs:1012-1013` (Lapis Quarry, detection `INK_SACK:4`/Ench Lapis; armor and shards are
  undeclared common gains).
- **Proposed change**: `ZoneExcludedItems["Lapis Quarry"] = [LAPIS_ARMOR_*, SHARD_LAPIS_ZOMBIE]` so those periods go to
  `lapis-zombie-hunting` (`CoverageGapTasks.cs:175`); same for Cobblestone Mining's lapis armor and Miner outfit
  pieces.
- **Regression test** (`GatheringTaskAudit.Tests.cs`): a Lapis Quarry period with 2 Lapis Helmets, 40 Lapis Zombie
  shards and 300 lapis is Lapis Zombie (Hunting).
- **Effect**: Lapis Mining shows the real mining rate; Lapis Zombie Hunting gets its ~6 h.
- **Risk**: low (small task).
- **Implemented** (2026-12-08): Lapis Mining excludes Lapis armor pieces (tags LAPIS_ARMOR_HELMET/CHESTPLATE/LEGGINGS/BOOTS, not verifiable in repo data) and SHARD_LAPIS_ZOMBIE at the Lapis Quarry; Cobblestone Mining left alone (an existing test keeps shard+cobblestone periods there).

### 10. End mob tasks hold Zealot Crystal Fragments

- **Tasks**: `obsidian-defender-hunting` 2.00M (35 players): Crystal Fragment 6.5/h = 49% of value, shard 37/h; `seer`
  2.65M: Crystal Fragment 12.3/h = 64%; `bruiser-hunting` 0.75M: 39%.
- **Code**: `HuntingTasks.cs:219-223`, `MobFarmTasks.cs:241-244`, `HuntingTasks.cs:268`. Crystal Fragments come from
  Zealots (and Endermen), not from these mobs.
- **Proposed change**: declare Crystal Fragment as Zealot-family loot via `SourceRestrictedLoot` (the Flexbone pattern,
  `IsForeignClaimLoot`, `TaskPeriodFolder.cs:682`) so non-Zealot End hunts drop it in the fold.
- **Regression test** (`SourceRestrictedLoot.Tests.cs`): an Obsidian Defender fold drops Crystal Fragment; Zealot
  Hunting keeps it.
- **Effect**: these three tasks fall by 40-65% to their shard value.
- **Risk**: confirm on the wiki that Obsidian Defenders/Seers do not drop Crystal Fragments.
- **Implemented** (2026-12-08): Wiki confirms Crystal Fragments drop from Zealots, End Stone Protector placements and dragon Ender Crystals, not Obsidian Defenders; CRYSTAL_FRAGMENT is source-restricted to Zealot (Hunting), Zealots (FD) and Ender Dragon in SourceRestrictedLoot.cs.

### 11. Pest farming as one method (open item)

- **Evidence**: pest loot (Vinyls, Jelly, Dung, Plant Matter, Cropie, Overclocker, Rarefinder chip, Copper, pest shards)
  is 6-28% of every crop task's top-20 value: Nether Wart 28%, Melon 23%, Sugar Cane 17%, Cocoa 17%, Pumpkin 17%, Wheat
  15%, Potato 12%, Mushroom/Sunflower 10%, Moonflower 9%, Carrot/Wild Rose 7%, Cactus 6%. Standalone `pest` 3.80M
  (34.9 h, 177 players) and `pest-hunting` 5.37M (20.4 h). Mayor Finnegan's Pest Eradicator is active now.
- **Proposed change**: no new task: show a "from pests" breakdown line on crop tasks (sum of `PestEvidence.Items`,
  `GardenTasks.cs:27-42`, plus pest shards) and tag that share as mayor-dependent. A separate "pest farming" task would
  split the same periods again.
- **Regression test** (`GardenTask.Tests.cs`): the breakdown of a Melon Farming fold with 2 Vinyls and 3 Jelly reports
  their value under "pests".
- **Effect**: the "74M pest hunting while farming" claim becomes comparable (crop rate + pest line).
- **Needs**: user decision (breakdown line vs task).

### 12. Ender Dragon publishes a negative rate

- **Task**: `ender-dragon` **-1.88M/h**, 60.7 h, 220 players. Summoning Eyes -7.44/h (-10.05M) against ~8.2M of loot.
- **Evidence (Loki)**: placements are booked correctly (`-4x SUMMONING_EYE, 3-4x SLEEPING_EYE, 4-8x REMNANT_OF_THE_EYE`
  and the loot in the same or next summary). Typical own-eye fights lose 3-12M each at insta-sell (a 12-eye
  fight: Protector chestplate, Strong leggings and chestplate, Unstable chestplate, 56 Strong and 39 Unstable fragments;
  -11.9M). So the number is real economics, not a tracking bug.
- **Code**: `MiscTasks.cs:33-70` (`BookPlacedSummoningEyes` at `CollectionListener.cs:884-902`).
- **Proposed change**: present it honestly: "loses ~X per fight at insta-sell prices unless you get a rare drop"; or
  publish the median fight instead of the pooled mean. Wiki
  (https://hypixelskyblock.minecraft.wiki/w/Sleeping_Eye): a withdrawn Sleeping Eye reverts to a Summoning Eye, which
  the inventory diff books as a positive eye that `Zealots (FD)` claims; small, worth a test.
- **Regression test** (`CombatTaskAudit.Tests.cs`): a Dragon's Nest period with `-1 SLEEPING_EYE, +1 SUMMONING_EYE`
  (withdrawal) nets to zero eyes and is not a Zealot period.
- **Needs**: user decision (how to show a negative method).

### 13. Glacite Mineshafts by key use (open item, data refreshed)

- Live: Umber Key -0.79/h, Tungsten Key -0.84/h (-5.1M/h together), Skeleton Key +0.03/h gained (1.30M);
  `GemMiningTasks.cs:770` (`FormulaCosts`), `:773` (`FullValueCostItems` Skeleton Key).
- **Recommendation**: a breakdown line ("keyed corpses: +X loot, -Y keys"), not a task: shaft type and corpses are
  random, so a player cannot choose "keyless" as a method. Decision still open.

### 14. Kuudra time between runs (open item)

- Unchanged since the last audit (T5 70.0M headline, 19.8 h, essence 76%). Still a product decision: attribute
  Forgotten Skull/queue gaps between consecutive same-tier runs to the tier, or label the rate "per run-hour".

### 15. Shard fusion (Fusion Machine) is not tracked

- No code path mentions fusion (`grep -i fusion Services/` finds nothing). Fused shards land in the Hunting Box, so the
  inventory diff never sees them; only chat could.
- **Needs**: in-game capture of the Fusion Machine chat lines (input shards consumed, output shard) before a
  `TrackShardGain`-style parser (`CollectionListener.cs:82`) can book it as a crafting-like conversion (inputs as cost,
  output as gain).

## Checked, no change needed

- **Flawed Ruby 80k/h** (`GemMiningTasks.cs:840`): plausible. Loki shows shaft ruby miners at 1,625-8,440 Flawed + 9-80k
  Rough Ruby per 5-minute summary (Players F/G/H, Glacite Mineshafts and Tunnels), i.e. 20-100k Flawed/h. 2026 mining
  volumes are this high across ores: three coal miners log 48-86k Ench Coal/h (2,100-3,800 coal/s) consistently.
- **Flint 60M / End Stone 38M**: the best Flint summary is 1,289 Ench Flint in 5 min (~15.5k/h, ~35M/h at 2,273),
  matching IWasChosen's 44M at mid-2026 prices; 60M stays unreproduced. End Stone's best summaries are 458-780 Ench End
  Stone per 5 min (~5.5-9.4k/h, 1.3-2.2M/h): the 38M claim is not reproducible.
- **INK_SACK at 4,900**: not an outlier. Insta-sell 4,900 / insta-buy 6,726, 4.9M weekly insta-sells; Enchanted Ink Sac
  (230k) is below 80x, i.e. crafting it loses money.
- **Ghost gems** (`ghost-the-mist`: 5 gem types at equal ~2,000 Flawed/h): every Loki summary shows the five rough
  types in equal multiples of 40 next to Ghost shards, Volta, Sorrow and Plasma (and equal Gemstone/Glacite/Mithril
  powder), i.e. a ghost kill reward, not a leak. The wiki drop table does not list it (likely a newer reward).
- **Lotus Atoll turtles + Flippy Floppy**: `lotus-lily-pad-critters` (8.74M; Sea Shine 21.9/h, Flipflopper 36.9/h) is
  Jules' ~10M method; Tewtil is the turtle task (1.01M). Explained.
- **Fossil Excavation 2.33M**: the gems/Umber/Tungsten are excavator payouts (`GemMiningTasks.cs:912-962`), not a tunnel
  leak; Suspicious Scrap is the real cost (265/h x 133k).
- **Sludge Mining (Gem Mixture)** sharing Sludge Mining's hours is the intended derived task (`DerivedFrom`).

## Condensed ranking

1. Lunar Moth bait per moth + passive rating - `HuntingTasks.cs:326-337` (decision + capture)
2. Lunar Moth kills leak into flower farming via `CropBulk` - `HuntingTasks.cs:340-345`
3. Honeycomb Gathering excludes the Critter Safari - `ForagingTasks.cs:146`
4. Critter Safari loot share task vs biome tasks - `HuntingGapTasks.cs:201,224` (decision)
5. Thin-market price guard for single-item tasks - `PriceMerge.cs:30-31` (decision)
6. Reseed Matcho/Kuudra T4/Water Worm/Obsidian Defender/Coal formulas - `MobFarmTasks.cs:91`, `KuudraTasks.cs:254`,
   `FishingTasks.cs:309`, `HuntingTasks.cs:223`, `GemMiningTasks.cs:180`
7. Honor sack redelivery + log it - `CollectionListener.cs:402`, `SackLedger.cs:22-33`
8. Dedicated Blue Jay (Hunting) task - `HuntingTasks.cs:582-600` (capture)
9. Lapis Mining hands zombie loot to Lapis Zombie Hunting - `GemMiningTasks.cs:1012-1013`
10. Crystal Fragment is Zealot-only loot - `HuntingTasks.cs:219-223`, `MobFarmTasks.cs:241`, `TaskPeriodFolder.cs:682`
11. Pest breakdown line on crop tasks - `GardenTasks.cs:27-42` (decision)
12. Ender Dragon negative headline presentation + Sleeping Eye withdrawal test - `MiscTasks.cs:33-70` (decision)
13. Mineshafts key breakdown line - `GemMiningTasks.cs:770-773` (decision)
14. Kuudra between-run time - `KuudraTasks.cs` (decision)
15. Shard fusion tracking - `CollectionListener.cs:82` (capture)

## Sources

- Live: `https://sky.coflnet.com/api/tasks`, `/api/tasks/{lunar-moth-trapping,honeycomb-gathering,glacite-mineshafts}`,
  `/api/bazaar/<tag>/snapshot` for INK_SACK, ENCHANTED_INK_SACK, CORLEONITE, MAGMA_URCHIN, LUMINO_FIBER, X, Y, Z,
  ENCHANTMENT_ULTIMATE_SUNSET_1, SHARD_LUNAR_MOTH, MOONDEW, ENCHANTED_COAL, SHARD_BLUE_JAY, VOLTA, FLAWED_RUBY_GEM.
- Loki (uid `efoq7ur2y2r5sa`), 2026-12-05..08: Profit summaries for Magma Fields coal, Garden Sunset I, The Mist gems,
  Dragon's Nest eyes, Flawed Ruby > 1,500, Ench Flint/End Stone > 300.
- Wiki: https://hypixelskyblock.minecraft.wiki/w/Lunar_Moth, /w/Sleeping_Eye, /w/Ghost, /w/Magma_Fields.
