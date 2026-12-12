# Task audit, batch 4: ten more money-making methods (2026-12-08)

Read-only audit on worktree `wt-batch4` (branch `task-batch4`, commit `70ac5ec`). It builds on `meta-audit-2026-12.md` and
`next-batch-2026-12.md` and does not repeat their methods: Galatea foraging, mining, hunting, the fishing tasks covered
there, farming volumes, Tarantula, Kuudra, End nodes, Lunar Moth, Critter Safari, the thin-market pricing and Blaze are
left out. No code was changed.

## Prioritized changes (impact x confidence)

| # | Change | Method | Impact | Confidence | Decision? |
|---|---|---|---|---|---|
| 1 | Charge Garden Visitor hand-ins. Items bought for a visitor and items taken from sacks never show up as a cost. | Garden Visitors | High: 356 h and 437 players. The headline is likely 2-3x too high. | High that costs are missing; medium on the fix | Yes: how to value hand-ins |
| 2 | Find out why bought Titanic Experience Bottles are not discounted. 16 of 40 sampled reward summaries carry a purchase at exactly the bottle's price. | Experimentation Table | High: 607 players. Titanic is 36% of the value. Other tasks may be hit too. | High that the bottles were bought; root cause unverified | No |
| 3 | Book slayer quest costs (50k per T4 boss before discounts). Today nothing books them. | Voidgloom, Sven, Revenant, Tarantula, Blaze | Medium-high: 5-15% of each slayer rate | High that they are missing; needs an in-game capture | Yes: capture plus whether to model the Aatrox discount |
| 4 | Stop publishing Exportable Carrots as a formula-only 12.7M/h. Fix where Rift crafts land. | Exportable Carrots (Rift) | Medium: a fake headline with 0 h of data | High | Yes: hide or reseed |
| 5 | Treat other-crop loot in crop tasks as pest loot. Make sure pest drops cannot reclassify a crop period. | Mushroom Farming and all crop tasks | Medium: 8-29% of each crop task, Mushroom 29% | Medium: pest origin is inferred | Partly |
| 6 | Make Sven robust to the Wolf Tooth price spike. Separate the Hub Ruins low-tier periods. | Sven Slayer | Medium: 80% of value rests on one item whose price rose 4.5x | Medium | No |
| 7 | Publish runs per hour and per-run figures for the Catacombs floors. Check the zone value after deploy. | M7/F7/M5/M6 | Medium: 220-330 h per floor | Medium | Yes: how to show the "open only good chests" spread |
| 8 | Kill coins (purse) are untracked. | Ghost (The Mist), any mob grind | Medium: about 7M/h claimed for ghosts | Low-medium | Yes: purse tracking is a product call |
| 9 | Reseed Diver Fragment, verify contest coupons and note the temporary Sea Creature Chance boost. | Moonglade/Torrhus Sea Creatures | Low-medium | Medium | No |
| 10 | One task for Zealot grinding, with or without shards. | Zealot (Hunting) and Zealots (FD) | Low | Medium | No |
| - | Voidgloom T4 needs no change beyond item 3. Rates match the wiki odds times Magic Find. | T4 Voidglooms | - | - | - |

## Method and caveats

- **Live stats:**
  - Fetched from `GET https://sky.coflnet.com/api/tasks` and `/api/tasks/<slug>` on 2026-12-08 at about 14:45 UTC (209 tasks).
  - **They still show the deploy before `70ac5ec`.** `critter-safari-party-loot-share` (unregistered in `70ac5ec`) is still listed.
  - Drop prices equal today's insta-sell (Plasma 304,807, Wolf Tooth 2,817), not the new weighted price.
  - Best zones still disagree with the headline for the Catacombs floors (M7 10.0M against 17.6M). Re-check after the deploy.
- **Loki:**
  - Datasource uid `efoq7ur2y2r5sa`. I used "Profit summary for" lines (2026-12-05..08), "Dungeon chest cost ... charged" lines (24 h) and per-location counts (72 h).
  - Player names from the logs are replaced with "Player N".
- **Bazaar:** prices come from `https://sky.coflnet.com/api/bazaar/<tag>/snapshot`, and monthly means of the `sell` field from `/history`.
- **Claims:** two research dossiers (wiki, patch notes and YouTube transcripts; 2026-12-08).
  - YouTube rate-limited the transcript fetches (HTTP 429). Several relevant videos have **only a title or description**. They are marked "not read" and none of their numbers are used as evidence.
- **Labels:** **[V]** verified (wiki, patch notes, our code or logs). **[C]** creator claim. **[I]** my inference.
- **0.27.3 (2026-11-17) mechanics used below [V]** (wiki Magic_Find, Changelog/2026/November_17):
  - Magic Find (MF) now applies to every drop: base x (1 + MF/100), and above 100% it can double a drop.
  - The MF cap fell from 900 to 500.
  - Slayer tables use flat chances.
  - Ghost rare drop chances went up 3-4x.
  - Mushroom NPC price fell from 10 to 3.5.
  - Garden Visitors did not change in 0.27.3 (they changed on 2026-10-27).

## 1. Catacombs M7 (with F7, M6, M5)

**Live** (all of it is net of chest costs):

| Task | coins/h | h | ppl | chest cost/h | Kismet/h | Wither Ess/h | top loot |
|---|---|---|---|---|---|---|---|
| m7 | 17.59M | 220.1 | 120 | -18.68M | -2.71 (3.69M) | 391 | Implosion 0.05/h 8.2M; Recomb 0.54/h 5.9M; Fifth Star 4.8M; Shadow Warp 4.5M; Handle 0.01/h 4.4M |
| f7 | 6.68M | 329.6 | 322 | -4.83M | -0.68 | 108 | Recomb 2.7M; Handle 2.2M; Implosion 1.8M; Wither Catalyst 1.4M |
| m6 | 20.96M | 121.8 | 140 | -16.67M | -0.40 | 548 | Recomb 12.3M; Fourth Star 11.4M; Giant Killer VII 2.9M; Giant's Sword 2.6M |
| m5 | 2.79M | 99.3 | 126 | **-22.98M** | -0.22 | 885 | Recomb 6.8M; Legion 2.49/h 5.3M; Third Star 4.9M |

**Claims:**
- **M5, sevyie, "LOOT FROM 100 M5 RUNS!" (2026-11-25, after 0.27.3) [C]:**
  - About 30M/h: 100 runs in about 4 h (25 runs/h) gave 120M net.
  - Loot: 37 Legion, 7 Recombobulators, 2 Master Stars and 4 Shadow Assassin Chestplates (about 216M gross).
- **M7 and F7:** no post-patch loot video could be read. Older ones were found but not read: EnsyL (2025-08-24) and macmacoo (2023).
- **hypersword (2026-11-23) [C]:** "floor carries 70-75M/h". That is income from customers, so it cannot be tracked.

**Wiki [V]** (Floor_VII and Dungeon_Reward_Chest):
- A Bedrock chest costs a base 2M plus the added cost of the item it rolled (Handle +98M, the three scrolls +48M, Fifth Star +7M, Recombobulator +4M).
- First-roll chances: Handle 0.1296%, each scroll 0.1799%, Fifth Star 0.2159%, Recombobulator 3.6% (9.07% at S+ with maximum bonuses).
- The chest shows its contents before you pay. 0.27.3 changed no chest table.

**Expected value per M7 run [I]**, at today's prices, opening the Bedrock chest only when its roll is worth more than the cost:
- Per roll, chance x (price - added cost - 2M):
  - Handle 0.414M
  - Implosion 0.218M
  - Shadow Warp 0.214M
  - Wither Shield 0.203M
  - Fifth Star 0.173M
  - Recombobulator 0.175M
  - Wither Catalyst 0.017M
- That sums to about **1.4M per run at base odds**, or about 2.3-3M with S+ bonuses.
- At the code's 7 runs/h that is **10-21M/h**. The live 17.59M fits inside that range. **M7 is explained.**

**Code:**
- `DungeonTasks.cs:7-93` is the shared base for all floors:
  - Evidence: `DUNGEON_CHEST_COST` and `DUNGEON_RUN`.
  - Observed costs: Kismet Feather, Dungeon Chest Key and Architect's First Draft.
  - The rare pool is the floor's chest loot.
- The M7 formula (`DungeonTasks.cs:298-314`) is 7 runs/h, 600 Wither Essence/h and Handle 0.1296% per run. The comment calls it "an inference from forum reports".
- Chest costs (`DungeonRewardListener.cs:384-399`): charged only after a later purse reading confirms the coins were spent, at the full price including the added cost. Essence is parsed from the chest's contents.
- Dungeon Hub periods up to 30 minutes after the floor count toward the floor (`DungeonRewardAttribution.cs:26,53-63`). Later Croesus claims go to the **hidden** `DungeonChestClaimsTask` (`CoverageGapTasks.cs:237-257`), so their loot leaves the floor rates.

**Findings:**
1. **Run rate is not published, and the paid-chest counts disagree with the formula's 7 runs/h [V+I].**
   - Loki, 24 h, chests charged on M7: 105 Bedrock, 32 Obsidian, 36 Emerald, 13 Diamond, 14 Gold.
   - That averages about 1.55M per paid chest. At 18.68M of chest cost per tracked hour, that is **about 12 paid chests per tracked hour**.
   - Dungeon Chest Keys are rare (-0.06/h). If a run normally opens one paid chest, that means about 12 runs/h, well above the formula's 7.
   - Possible explanations: very fast parties, Croesus claims opening more than one chest, or tracked time shorter than real time.
   - `DUNGEON_RUN` is counted per run (`DungeonRewardListener.cs:322`) but neither published nor logged at Information level, so this cannot be settled from the outside.
2. **M5's chest cost eats its loot [V].**
   - In 24 h there were 92 Bedrock chests charged on M5 (cost about 2.1M each). Gross loot is about 25.8M per tracked hour against 23.0M of chest cost.
   - In practice the population opens the 2M+ Bedrock chest nearly every run and roughly breaks even. sevyie nets about 1.2M per run by running 25 runs/h and opening selectively.
   - Per-run loot rates are similar: Legion about 22% per run here (2.49/h ÷ ~11 runs/h) against 37% for sevyie; Recombobulator 5.7% against 7%.
   - So the gap is **run speed (about 11/h against 25/h) and chest choice**, not tracking.
3. **Zone values:** the floor and late-reward zone credit was implemented in batch 1 (item 9). M7, M5 and M6 still show zone values far from the headline, so this needs a check after the deploy.
4. **Essence from mobs and secrets** goes to essence storage and is not tracked. Only chest essence is.
   - This is small: essence is 5.6% of the M7 rate.
5. **Croesus claims after 30 minutes** leave the floor tasks for the hidden claims task. That lowers the floor rates for players who claim in bulk.
   - It is unmeasured. It is the opposite of the Kuudra time question.

**Proposed changes:**
- (a) Publish `DUNGEON_RUN` per hour and "net per run" on the floor tasks.
- (b) Once run counts exist, replace `M7Task.RunsPerHour = 7` with the median run length (the TODO at `DungeonTasks.cs:305`).
- (c) Credit a Croesus claim of a floor named in the Croesus menu (the menu lists the floor per run) to that floor as a late reward without time. This is the same rule batch 1 used for chest claims.
- Effect: per-run comparability with creator claims (sevyie's 1.2M per run against our about 0.25M per run on M5), plus a correct M7 formula.
- Confidence: medium. **Decision:** whether the public M5/M7 figure should also show an "only open profitable chests" estimate, computed from the chest contents seen before the purchase (`PendingDungeonChestCharge.Contents`).
- Tests:
  - A Croesus claim for M7 more than 30 minutes after the run credits M7.
  - `DUNGEON_RUN` appears in the published per-hour rate.

## 2. Voidgloom Seraph T4

**Live:**
- `t4-voidglooms` 7.12M, 175.0 h, 212 players.
- Zones: Void Sepulture 8.1M (167), Zealot Bruiser Hideout 4.8M (90).
- Drops: Judgement Core 0.032/h at 102M = 3.25M (46%); Summoning Eye 1.29/h = 1.75M (25%); Null Sphere 2,552/h at 448 = 1.14M (16%). There are no costs.

**Claims:**
- No post-patch Voidgloom coins/h could be read. Nitroze, "The Magic Find effect on slayers is crazy" (2026-11-23), was not read.
- Trusteed (2026-11-21) [C]: Magic Find raised slayer income about 25% (on Blaze).

**Wiki [V]** (Voidgloom_Seraph; flat table since 0.27.3):
- Per boss: Null Sphere 32-64 (100%), Summoning Eye 1%, Judgement Core 0.075%, Pocket Espresso Machine 0.5%, Null Atom 5%.
- The T4 quest costs **50,000**.

**Cross-check [I]:**
- At about 180 MF, a boss gives about 48 x 2.8 = 134 Null Spheres, so 2,552 Null Sphere/h means about 19 bosses/h.
- Judgement Core expected: 0.075% x 2.8 x 19 = 0.040/h. Observed: 0.032/h. **The tracked rates agree with the wiki odds times MF.**
- Summoning Eyes from the boss come to about 0.5/h. The rest (0.8/h) are Special Zealot eyes from Hideout fights. Those are legitimate there, because zealots there spawn the boss.

**Code:** `SlayerTasks.cs:303-347`:
- Detection: Null Sphere plus boss-only drops; Summoning Eye is evidence only.
- At the Hideout only boss drops prove the fight (`:321-322`).
- Formula: Null Sphere 2,500 plus Summoning Eye 2 (reseeded 2026-12-08, `:336`).
- The late Null Sphere reward uses a 5-minute guess (`SlayerTasks.cs:168-170`).

**Findings:**
1. **The quest cost is missing [V].** No code books slayer quest coins (searches for `slayer.?quest`, `QuestCost` and purse handling find none). Only dungeon and Kuudra chest costs read the purse (`DungeonRewardListener.cs`, `KuudraKeyCost.cs`).
   - At about 19 bosses/h: **about 0.95M/h, 13% of the rate**. Mayor Aatrox's Slashed Pricing (not active now: mayor Finnegan) would halve it.
2. **The rate is luck-heavy [V]:** Judgement Core is 46% of the value, from about 5.6 cores pooled.
3. **Null Sphere price jumped 4x after the patch [V]** (`/history`): Nov 1-17 mean 76-93, 2026-12-07 400.
   - At the Oct mean (122) the sphere line would be 0.3M/h instead of 1.14M/h. The new 7-day median pricing should damp this.
4. **T3 and T4 are pooled under the name "T4 Voidglooms".** The drop table does not tell the tiers apart. It is small: few players run T3 for money.

**Proposed changes:** item 3 of the top list (quest costs). Optionally a "luck share" note when one rare item is at least 40% of the rate. Confidence high for the cost gap.

## 3. Sven Packmaster

**Live:**
- `sven-slayer` 18.34M, 80.9 h, 122 players.
- Zones: Spirit Cave 21.6M (37), Soul Cave 16.4M (42), **Howling Cave 6.8M (56)**.
- **Wolf Tooth 5,234/h at 2,817 = 14.75M (80%)**, Overflux 0.86M, Golden Tooth 0.58M.
- Equal amounts of Enchanted Jungle, Dark Oak and Acacia Log (about 0.3M/h together).

**Claims:**
- Nitroze, "TIER 5 Wolf Slayer is actually insane!" (2026-11-18): not read (429).
- No readable coins/h claim. **Not reproducible from claims.**

**Wiki [V]** (Sven_Packmaster, Wolf_Tooth):
- Wolf Tooth per boss: T4 16-32, **T5 32-64** (a fifth tier exists). Overflux 0.075%, Red Claw Egg 0.2%.
- The item pages still show older odds (Red Claw Egg 0.12%, Overflux 0.0385%). I trust the boss table, which is marked as the flat-rate version.
- Golden Tooth is **crafted** (128 Wolf Tooth plus 32 Enchanted Gold Ingot), not dropped.
- Quest cost: 50,000 for T4 (garbled page; verify in game).

**Loki [V]:**
- One steady Howling Cave player logs 75-461 Wolf Teeth per 5-minute summary (about 3,000/h).
- Hub Ruins periods log 6-22 teeth alongside Bone (low-tier quests).

**Code:** `SlayerTasks.cs:391-414`:
- Zones: Howling Cave, Soul Cave, Spirit Cave and **Ruins** (Hub).
- Detection: Wolf Tooth, Hamster Wheel, Red Claw Egg, Furball, Overflux.
- Formula: Wolf Tooth 5,300 (reseeded from the live rate).
- Requirements are only the family unlock (`:395`). No tier.

**Findings:**
1. **Price spike [V]:** Wolf Tooth monthly mean 513 (Oct), 901 (Nov), 1,872 (Dec). Daily: 416 on 11-15, 1,381 on 11-19, 2,067 on 12-07.
   - Supply went up with Magic Find, yet the price rose 4.5x. Most likely a new sink (crafts or the T5 boss, unverified).
   - At the October price the task would be about 6M/h. The headline depends on a demand shock that may revert.
2. **Tiers and zones are pooled [V]:**
   - The Ruins (T1-T3, a Hub zone) sit in the same task as Park T4/T5.
   - Howling Cave's 6.8M against Spirit Cave's 21.6M points at different tiers or speeds per zone.
   - A tier cannot be read from the loot except via the tooth count per boss, and bosses are not counted.
3. **Quest cost is missing** (item 3). The teeth imply at least 40 bosses/h for top players at T4/T5 (3,000/h ÷ 24-72 per boss with MF), so at least 2M/h of quest cost.
4. **The logs are unexplained [I]:** about 9 each of three Enchanted Log types per 5 minutes in every Howling Cave summary. That points at a pet or tool perk rather than boss loot. They are 1.8% of the rate, so I leave them alone.

**Proposed changes:**
- (a) Drop "Ruins" from `SvenSlayerTask.Locations` and leave Hub wolf quests to the Hub tasks, or give them a "Sven Slayer (low tier)" task.
- (b) Add a "price moved more than 2x in 30 days" flag on the published drop when it carries at least 50% of the value. The data is already there (`PriceHistory.cs`).
- Effect: Sven loses its low-tier dilution, and the public figure carries a visible volatility warning.
- Confidence: medium.
- Test: a Ruins period with 22 Wolf Teeth and 21 Bone is not Sven Slayer.

## 4. Ghosts in The Mist

**Live:**
- `ghost-the-mist` 20.51M, 78.8 h, 77 players (The Mist 22.2M).
- **Plasma 28.1/h** (8.57M); **Sorrow 31.7/h** (3.29M); Fine Sapphire, Amber, Jade and Topaz about 25-38/h each; five Flawed gem types about 2,000/h each (together about 7.6M of gems); Ghost shard 0.85M.

**Claims:**

| Source | Date | Claim | Setup |
|---|---|---|---|
| sevyie, "Are GHOSTS still GOOD after the MF Revamp?" [C] | 2026-11-24 | 1 h: 26.7M without Sorrow and Plasma, 41.3M with them, plus 7.2M of raw coins, so 48.5M of drops. Another 14.6M from forging Umber plates. About 62M/h in total. | 201 MF on ghosts, Sorrow armor with Topaz, Mithril Golem pet. Sorrow priced about 150-180k, Plasma about 327-354k. |
| offset, "Ghost Guide (0.27.3 update)" [C] | 2026-11-22 | About 60M/h at about 5,000 kills/h; about 40% from gemstones. | |

The two creators agree with each other.

**Wiki [V]** (Ghost):
- 0.27.3 raised Volta 0.2% to 1%, Sorrow 0.12% to 0.4%, Plasma 0.1% to 0.4%.
- A 1M coin drop at 0.01%, not affected by MF.
- The patch post itself says the table is "not changed". The wiki gives explicit before/after values, so I trust the wiki.

**Comparison [I]:**
- sevyie's Sorrow and Plasma at his prices (14.6M) mean about 29 of each per hour. **Our pooled 31.7 Sorrow and 28.1 Plasma per hour equal his rate**: the rare drops are tracked correctly.
- Sorrow fell to about 102k (Nov mean 169k, Dec 104k). At today's prices sevyie's drops are about 38M.
- The gap to our 20.5M:
  - **Gems:** about 7.6M/h for us against roughly 20M for him. Topaz slots and Heart of the Mountain perks are a gear difference.
  - **Raw coins:** 7.2M/h for him, untracked for us. 5,000 kills x about 1.4k Scavenger kill coins fits his figure. The 0.01% 1M drop alone would be about 0.5M/h.
- Forge flipping is a separate method.

**Code:** `MobFarmTasks.cs:412-450` (`GhostMistTask`):
- Zone: The Mist. Detection: Sorrow, Volta or Plasma.
- **The formula is stale:** Volta 25, Sorrow 8, Plasma 10, and `ActionsPerHour = 2000`, from production medians of 2026-09 (before the patch, `:422-423`).
- The gems count as common gains. They are legitimate: the earlier audit found them as a per-kill reward in equal amounts.

**Findings:**
1. **Kill coins are untracked [V]**, for ghosts and for every mob grind. Purse changes are only booked for dungeon and Kuudra chests (`CollectionListener.cs:1373-1375` only stores the purse). Up to 7M/h here [C].
2. **Stale formula [V].** It only matters for a cold start: the task has 78.8 h of data.

**Proposed changes:**
- (a) Reseed `GhostMistTask` to the post-patch medians: Sorrow about 30, Plasma about 28, Volta from the live rate, and about 5,000 actions/h (offset's figure). Test in `ReseededFormulas.Tests.cs`.
- (b) **Decision:** whether to estimate kill coins.
  - One option: a purse-delta line limited to periods with no bazaar, auction or NPC trade.
  - Risk: purse changes from trades that leave no trace in chat would be booked as income.
- Effect: (a) small; (b) up to +35% for ghosts, and also lifts every mob grind.
- Confidence: (a) high; (b) low.

## 5. Zealots (The End)

**Live:**
- `zealot-hunting` 7.80M, 54.8 h, 169 players (19 decayed minutes each).
- Zones: Hideout 10.9M (104), Dragon's Nest 7.2M (125).
- Summoning Eye 4.65/h (6.28M, 80%).
- `zealots-fd` 4.76M, 38.2 h, 229 players (Hideout 8.4M).

**Claims:**
- **sevyie, "Is Zealot Grinding really CRAZY in 2026?" (2026-10-22, before the patch) [C]:** 1 h, 26 Summoning Eyes (35.7M) plus 1.7M of shards, about 40M.
  - Setup: about 33 Tracking, Enderman pet, Zealuck, Dodo shard.
  - He called it "kind of disappointed".

**Wiki [V]** (Special_Zealot):
- Spawn chance 1/420 per Zealot kill, raised by Bruiser kills, the Enderman pet and Zealuck.
- The Summoning Eye is a 100% drop, **not affected by Magic Find**. So 0.27.3 is neutral for zealot income apart from small pearl changes.

**Gap:**
- Pooled 4.65 eyes/h and best zone about 7.5 eyes/h, against 26 for sevyie (3.5-5.6x).
- Reason: Special Zealot spawn boosts (pet, Zealuck, Tracking) and many short visits. **Explained (setup)**; the claim is pre-patch, but the patch does not affect eyes.

**Code:**
- `HuntingTasks.cs:248-266` (Zealot (Hunting)): detection needs a Zealot or Special Zealot shard; the eye is evidence only. Formula: 3 eyes/h.
- `ZealotsFdTask` is the same grind without shards.
- Summoning Eye prices and Ender Dragon consumption were handled in batch 2.

**Findings:**
- One method is split into two tasks by whether the player has a Salt or charm active. That is the same pattern batch 1 fixed for Thyst.
- 398 players are spread over two numbers (7.8M and 4.8M), and a dedicated grinder's figure is diluted in both.

**Proposed change:**
- Make Zealots (FD) the single "Zealot grinding" task, with shards as additional loot, or make Zealot (Hunting) a derived view (`DerivedFrom`, like Sludge Mining's Gem Mixture variant).
- Publish the top-player figure (PR #101, still not passed through by SkyApi according to batch 1).
- Effect: one honest number. Low money impact. Confidence: medium.
- Test: a Hideout period with 3 Summoning Eyes and 2 Zealot shards and one without shards land in the same task.

## 6. Mushroom Farming (Garden)

**Live:**
- `mushroom-farming` 15.52M, 257.0 h, 208 players (Garden zone 26.8M).
- Enchanted Huge Mushroom (both) 57/h = 5.0M; Enchanted Red and Brown Mushroom 3,738/h = 2.1M.
- **Other crops: Enchanted Baked Potato 54.5/h (2.01M), Enchanted Golden Carrot 18.8/h, Enchanted Wheat 1,006/h, Enchanted Potato 1,765/h, Box of Seeds 17.5/h.** Together 4.5M = **29%**.
- Pest items: Cropie, Overclocker, Vinyl, Rarefinder.

**Claims:**
- **Nitroze (2026-11-14, before the patch) [C]:** regular farming "about 5-7M/h" after the nerf, pest farming 20-30M.
- **yTed (2026-11-17) [C]:** about 34M/h maximum with pest farming (a carrot farm).
- No mushroom-specific figure was found.

**Wiki and live prices [V]:**
- The NPC mushroom price is 3.5 (was 10). The Enchanted mushroom (552-560) and the Enchanted Huge Mushroom (87.9k = 3.43 per raw) sit on that floor.
- The mushroom crop itself: about 2.06M raw/h x 3.45 = **about 7.1M/h**, inside Nitroze's band for strong setups.

**Cross-crop loot in every crop task [V]** (live drop lists, items of another crop):

| Task | Other-crop share | Examples |
|---|---|---|
| Mushroom | 29.0% | Enchanted Baked Potato 55/h, Enchanted Golden Carrot 19/h, Enchanted Wheat 1,006/h |
| Potato | 25.8% | Enchanted Red Mushroom 557/h, Enchanted Brown Mushroom 542/h |
| Cactus | 20.0% | Polished Pumpkin 25/h, Enchanted Baked Potato 23/h |
| Wild Rose | 19.5% | |
| Cocoa | 18.5% | |
| Wheat | 17.2% | |
| All others | 8-15% | |

**Code:**
- `GardenTasks.cs:252-261` (detection is the mushroom forms only; formula Enchanted Red 700/h, Enchanted Brown 400/h).
- All crop tasks share `Locations ["Garden"]` (`:112-123`).
- `BreakdownLines.Pests` (`BreakdownLines.cs:49-71`) counts only `PestEvidence.Items` and pest shards, **not crops of another type**.

**Findings [I]:**
- The other crops are most likely **pest drops**: each pest type drops its own crop (scaled by fortune per extra pest drop, which 0.27.3 cut 3-4x), plus Box of Seeds and similar.
- The other explanation, switching plots within a period, fits the raw-crop rows (Enchanted Wheat) but not the steady top-tier rows (Enchanted Baked Potato at 36.9k each).
- A pest kill's crop value can exceed the period's own crop: one Enchanted Baked Potato (36.9k) is worth 66 Enchanted Mushrooms. **A mushroom period with a Locust kill can then classify as Potato Farming** when the classifier breaks ties by value. Potato Farming's 26% of mushrooms fits that, but it is not proven.

**Proposed changes:**
- (a) `BreakdownLines.Pests`: also count, in a crop task, the crop forms of other crops (`PestEvidence.Crops` minus the task's own `DetectionItems`). This makes the mayor-dependent pest share visible (Finnegan's Pest Eradicator is active now).
- (b) Classifier: for Garden periods, choose the crop task by raw-equivalent crop volume, not coin value, when pest items or pest shards are present.
- Verify the pest-to-crop drop table on the wiki (Pests page) before coding.
- Effect: the "From pests" line grows by 8-29% of each crop task, and the crop tasks stop swapping periods.
- Tests:
  - A Garden period with 3,000 Enchanted Red Mushroom, 2 Enchanted Baked Potato and 1 Locust Larva is Mushroom Farming, with the potatoes in the pest line.
- Confidence: medium. **Partly a decision:** a breakdown line only, or a reclassification as well.

## 7. Garden Visitors

**Live:**
- `garden-visitors` 2.18M, **356.1 h, 437 players** (Garden zone 7.5M).
- Gains 2.65M/h: Copper 676/h x 1,376.5 = 0.93M, Jacob's Ticket 0.37M, Overclocker 0.30M, Visitor's Gratitude 0.23M, Dedication IV 0.16M.
- **Costs only 0.36M/h** (Mutant Nether Wart 2.2/h, Enchanted Golden Carrot 1.7/h, Enchanted Diamond 22.7/h, ...).

**Claims:**
- **excst & mJay, "This Copper Method is KINDA Broken..." (2026-01-21) [C]:** refuse most Uncommon offers, take high-copper offers.
  - Example: 5 Enchanted Baked Potato (about 373k) for 58 copper, "a good deal".
  - Counter-example: 6 Enchanted Golden Carrot (about 500k) for 31 copper.
  - So an offer typically **costs** 6-16k coins per copper. That is above our copper value of 1,376.
- No coins/h claim exists: visitors are a copper sink and source, not a money method.

**Wiki [V]** (Visitors):
- A base cooldown of 15 minutes, up to 10 queue slots, offline spawning.
- Requests scale up to 95k-190k base items at Garden XV, compacted where possible.
- 2026-10-27 changes: the unique-visitor cooldown cut was removed, and the Gratitude accessories now give a copper bonus.

**Loki [V]** (The Garden, 3 h, periods with copper and no crop items):
- Player 1: 665 copper with **686,670 BAZAAR_PURCHASE**, no items.
- Player 2: 554 copper, Quickdraw Chip and Overclocker with **1,047,512 BAZAAR_PURCHASE**.
- Player 3: 992 copper and nothing else.
- Player 4: 382 copper and nothing else.
- Hand-ins almost never appear as negative counts. Players buy the requested items on the bazaar (SkyHanni shopping list), or the visitor takes them from sacks.

**Code:**
- `GardenTasks.cs:312-351`: detection is visitor rewards plus `SKYBLOCK_COPPER`. `ConsumedItemsAreCosts = true`. `MinimumPeriodDuration` is 15 minutes.
- Copper is booked from the scoreboard (`CollectionListener.cs:136-161`).
- `TaskPeriodFolder.FilterOwnedItems` (`TaskPeriodFolder.cs:773-783`) drops the `BAZAAR_PURCHASE` coins for every task that is not a purchase sink.
- `PurchaseDiscount` takes the bought items off the gains. The visitor hand-in of those items then nets to 0.
- **Result: the coins spent buying the request never reach the task.**
- Sack hand-ins are booked only if the "[Sacks] Removed items" chat line arrives (`CollectionListener.cs:101-102`) and lands in the same period. The samples show none.

**Findings [V+I]:**
- The rewards are counted, but the cost of the copper is mostly not.
- In the samples, about 1,000-1,900 coins were spent per copper. With copper valued at 1,376, **the copper line alone (0.93M/h) is roughly paid for by the purchases**.
- The real net is probably the non-copper rewards minus any premium: **about 0.3-1.2M/h, not 2.18M/h**.
- The Garden zone value (7.5M) is even further off.

**Proposed changes:**
- (a) In a Garden Visitors period with a copper gain, count the period's `BAZAAR_PURCHASE` coins as the cost (a narrow purchase-sink rule for this task only).
- (b) Better: charge the "Items Required" of the accepted offer at market price.
  - The advisor already reads visitor offers (commit `7072002`, "Advise which Garden visitor offers to accept or refuse"), so the parser exists.
  - Accepting the offer is the event: charge it when the copper gain follows within the period.
  - This also covers hand-ins from sacks.
- (c) Check with a replay whether "[Sacks] Removed items" lines exist at all for visitor hand-ins.
- Effect: the headline falls toward its real economics (copper bought at a price). Players can see "visitors cost X coins per copper".
- Tests:
  - A Garden period with 665 copper and 686,670 bazaar purchase coins folds to Garden Visitors with a cost of 686,670.
  - A crop period with a purchase is unchanged.
- Confidence: high that the costs are missing; medium on (b).
- **Decision:** value hand-ins from your own farm at market price (opportunity cost), or only coins actually spent?

## 8. Galatea sea creature fishing for shards (Moonglade and Torrhus)

**Live:**
- **`moonglade-sea-creatures-hunting` 17.47M**, 44.6 h, 47 players. Zones: Driptoad Delve 21.7M, Murkwater Loch 11.1M.
  - **Diver Fragment 4.64/h at 2.31M = 10.71M (61%)**; Whale Bait -191/h (-1.81M); Enchanted Mangrove Log 474/h (1.56M); Enchanted Sea Lumies 1.42M; **Agatha Coupon 98/h (0.98M)**; Mangcore 1.73/h.
- **`torrhus-sea-creatures-hunting` 17.06M**, 44.8 h, 41 players. Zones: Spring Depths 25.5M, Spring Path 23.1M, Torrhus Springs 15.2M.
  - Torrid shard 2.85M; Enchanted Ruby Veilshroom 2.46M; Veilshroom Bunch 2.20M; Enchanted Helix Log 1.97M; Whale Bait -1.28M; **Miria Coupon 50/h (0.91M)**.

**Claims:**
- **0uter, "The ONLY Torrhus Fishing Guide You'll Ever Need" (2026-11-29) [C]:** "20 mil, maybe 30 on a good day", up to "close to 50".
  - About a quarter of the profit comes from shards. Setup: Flying Fish pet, Abyssal armor, three Salts.
- ffazon (2026-06-12, title only): 32-45M/h, not read. IWasChosen (2026-11-20) chapters "Treasure Shard Fishing" and "Atoll Fishing": not read.

**Wiki [V]:**
- Diver Fragment (Emperor's Skull) is a 20% drop of The Loch Emperor (1% catch weight).
- Nessie: Mound of Seagrass 2.5% (up from 2% in 0.27.3), Mangcore 10%, 32 Enchanted Mangrove Logs.
- Torrid and Giant Isopod drop Enchanted Helix Log and Ruby Veilshroom at 100%. Isopod Husk 2.5% (up from 2%).
- Whale Bait is consumed per cast and refunded when nothing is caught.
- Nov 17: a temporary rod Sea Creature Chance boost, "reverted with the Fishing Outpost update".
- Nov 18: the fisher no longer gets the killer's Magic Find.

**Gap:**
- 0uter's baseline of 20-30M matches our best zones (Spring Depths 25.5M, Driptoad 21.7M). The pooled 17M includes slower fishers. **Explained.**

**Code:**
- `FishingTasks.cs:859-899` (Moonglade) and `HuntingGapTasks.cs:414-460` (Torrhus).
- Logs are evidence only. Bear feeding, tree gifts and lathering are foreign.
- Formula costs: Whale Bait 200/h plus 1/24 Exalted Lushlilac Bonbon.

**Findings:**
1. **Diver Fragment formula is stale [V]:** the seed is `DIVER_FRAGMENT 1`, based on "production pooled 1.06/h" (`FishingTasks.cs:882`). Live is 4.64/h.
   - Magic Find on all drops (0.27.3) plausibly explains the rise: 20% x (1 + MF/100).
   - The market is thin: 5,593 insta-sells per week (about 33/h server-wide). The price fell from 2.9M (Nov 10) to 2.1-2.3M (Dec).
2. **Contest coupons [I]:** Agatha and Miria coupons are foraging contest hand-ins. Sea creature logs plausibly count for the log contest, but that is unverified. They are 5-6% of each task.
3. **Temporary Sea Creature Chance boost [V]:** catch rates now include a boost the patch says will be reverted. Today nothing would flag the rate as temporary.

**Proposed changes:**
- (a) Reseed Diver Fragment to about 4/h.
- (b) Add a `ScheduledChanges` note ("rod Sea Creature Chance boost is temporary") on the fishing tasks once Hypixel dates the Fishing Outpost update.
- (c) Verify in game whether sea creature logs count for Agatha/Miria contests. If not, add the coupons to `IsForeignClaimLoot` for these tasks.
- Effect: small. Confidence: medium.
- Test: `ReseededFormulas.Tests` pins Diver Fragment within 2x of 4.6/h.

## 9. Exportable Carrots (Rift)

**Live:**
- `exportable-carrots` **12.68M/h published with 0.0 h and 0 contributors**. It is formula-only: 1,536 Exportable Carrots/h at 8,350, minus 32 Grand Experience Bottles/h.

**Claims (none read; titles and descriptions only):**
- vdxr, "30-60M/hr Rift Money Making Method" (2026-02-24): description says 30M/h.
- Xentyl, 30M/h (2025-10-05).
- Outcro, 32M/h (2025-04-30).
- All are before the patch and before the price fell.

**Wiki [V]:**
- Recipe: 1 Scribe Crux + 1 Nearly-Whole Carrot + 1 Volt Crux makes 64 Exportable Carrots.
- Half-Eaten Carrots cannot be traded. The finished carrots leave the Rift through the transfer chest.
- Sinks: Carrolyn's quest (3,000) and Capsaicin Eyedrops (128 each).

**Prices and market [V]:**
- Monthly mean: 13,862 (May), 5,972 (Sep), 6,409 (Nov), 5,470 (Dec). Today 8,350 insta-sell, 14,949 insta-buy.
- 176k insta-sells per week, **about 1,050/h server-wide**. The formula's 1,536/h for **one** player is more than the whole market absorbs.

**Loki [V]** (72 h, every summary with the item):
- Rift crafts land at location **"Unknown"**: Player 5: +64 carrots, -3 Nearly-Whole Carrot, -3 Scribe Crux, -3 Volt Crux, Timite, Youngite. Two other players show the same pattern.
- Retrievals land in the overworld (Player 6 at Your Island, +896).
- Several summaries show the carrots being **consumed** (Eyedrops crafts, -256, -512, -1152).
- Rift zones do appear as locations otherwise (The Rift 591, Colosseum 1,405, Wyld Woods 65 periods), but **Half-Eaten Cave never appears**.

**Code:**
- `RiftFarmingTasks.cs:8-70`:
  - `Locations ["Rift"]`. Detection: the product only.
  - One Dimensional Infusion budgeted as 32 Grand Experience Bottles/h.
  - `MinimumPeriodDuration` derived from 4,096/h.
- `"Unknown"` is the default `CurrentLocation` before any scoreboard area is read (`CollectionListener.cs:1696`, `HiddenTasks.cs:125-133`). It belongs to a hidden task.
- The fake carrot crafting recipes are already deactivated (`TaskCatalog.cs:60-61,331,346`).

**Findings [V]:**
- The published figure is not measured. The crafts we see never reach the task (location "Unknown").
- Retrieval in the overworld would count as a second gain if that period were ever classified.
- The seed exceeds the market's absorption.
- With the new weighted price (0.7 x median sell offer, near 14.9k), the formula-only figure could **rise to about 18-20M/h** after the deploy.

**Proposed changes:**
- (a) Mark the task `Hidden` until real sessions exist, as already done for Wilted Berberis (`RiftFarmingTasks.cs:74-76`). Alternatively cap the seed at a market-absorbable rate (about 300/h).
- (b) Investigate why Rift periods with Rift items resolve to "Unknown": a missing area line in the upload, or the stale-location rule. Use the three sample players' scoreboard uploads.
- (c) Count Exportable Carrots only at the craft (the negative Nearly-Whole Carrot plus the positive output). Treat a transfer-chest retrieval as a transfer.
- Effect: removes a fake 12.7M (soon about 19M) headline. Confidence: high.
- Test: a Your Island period with +896 carrots and nothing else is not Exportable Carrots.
- **Decision:** hide or reseed.

## 10. Experimentation Table

**Live:**
- `experimentation-table` 18.27M, 74.9 h, **607 players** (zone "Your Island" 30.5M). Limited, daily.
- **Titanic Experience Bottle 11.31/h at 580k = 6.56M (36%)**; Sharpness VII 0.05/h = 3.73M (20%); Protection VI 1.73M; Growth VI 1.72M; Cubism VI 1.61M; Execute VI 1.37M.

**Claims:**
- No daily-profit claim was found. fightBck (2026-01-13) and Unmystified (2025-06-07) were not read.
- Wiki [V]: three charges per 24 h, up to three bought extra games (XP levels plus Bits). Ananke Feather now feeds only this RNG meter, at 150k meter XP (0.27.3). The Dec 7 patch added other sources for Growth, Sharpness and Protection VII.

**Loki [V]** (Your Island, 24 h):
- 174 summaries gain Titanic bottles; 55 of them also have a `BAZAAR_PURCHASE`.
- **Of 40 sampled, 16 carry a purchase of exactly one or two bottles at the insta-buy price:**
  - Player 7 600,150 / 1 bottle
  - Player 8 595,494 / 1
  - Player 9 595,492 / 1
  - Player 10 595,495 / 1
  - Player 11 600,156 / 1
  - Player 12 600,148 / 2
  - Player 13 1,200,310 / 1
  - ... and others.
- Bottle insta-buy today is 600,149, about 595.5k earlier.
- The bottle stays as a +1 gain in the same summary. The **purchase discount did not take it off**.

**Code:**
- `LimitedTasks.cs:94-118`: detection is the experience bottles, Experiment the Fish and Metaphysical Serum. Rare drops: Growth, Protection, Sharpness and Power VI.
- `PurchaseListener.cs:51-69` (`DiscountBoughtItems`): the purchase is discounted only if `GetTagForName("Titanic Experience Bottle")` resolves. Otherwise only the 45-second product-page guard (`PurchaseDiscount.cs:26`) protects.

**Findings:**
1. **Bought bottles are counted as rewards [V].** About 30-40% of the Titanic gains on the island sit next to a matching purchase.
   - The root cause is unverified. Candidates:
     - The name does not resolve to a tag.
     - The purchase is made outside the product page (an instant buy from search or a claimed buy order).
     - The inventory increase arrives more than 60 seconds after the chat line.
   - This **may hit every task** (any bought item whose name does not resolve).
2. **Sharpness VII [I]:** it is not in the Superpairs book pool the dossier could confirm (the VI books are). It probably came from elsewhere: a storage move, a trade, or a Scorpius-trial source. It is 20% of the rate from about 4 books.
3. **Anvil combines on the island [I]:** combining two books books the output as a gain and drops the consumed inputs (negative counts are dropped for this task). A combined tier VII from two counted VI books would be counted twice. I could not verify that this happens.

**Proposed changes:**
- (a) Reproduce with a replay test using the chat line "[Bazaar] Bought 1x Titanic Experience Bottle for 600,148 coins!" followed by +1 `TITANIC_EXP_BOTTLE`. Fix the name resolution or the timing. Add a regression test in `PurchaseDiscount.Tests.cs`.
- (b) Restrict the task's rare pool to the wiki's Superpairs reward list, so Sharpness VII and other non-table books are dropped (the `SourceRestrictedLoot` pattern in reverse: the task's own `RareDrops` only).
- Effect: -10 to -30% on this task, and fewer purchase leaks across all tasks. Confidence: high for (a); medium for (b).

## Cross-cutting

- **Slayer quest costs** (item 3): no listener reads the quest start ("SLAYER QUEST STARTED") or completion. The mod's chat filter (pinned BFF regex, see `SkyModCommands` Dockerfile `SHARED_GOALS_REVISION`) probably does not pass them either.
  - Option A: capture the start line and charge the tier's quest cost per boss, with the Aatrox discount when he is mayor.
  - Option B: charge a fixed cost per boss inferred from the guaranteed drop count (Null Sphere, Wolf Tooth). Fragile now that Magic Find multiplies those.
  - **Needs an in-game capture and a decision.**
- **Purchase discount misses** (item 2) matter beyond the Experimentation Table. One Loki query on "1x X + purchase at X's insta-buy" per task would size it.
- **Kill coins** (item 8): a product decision. Purse tracking would also cover Ghost, Zealot and every mob grind.

## Questions for the user

1. Garden Visitors: charge the coins actually spent buying requested items, or value every hand-in at market price (opportunity cost of your own crops)?
2. Slayer quest costs: may we capture the quest start chat line (mod or BFF regex change) and charge the tier cost per boss? Should Aatrox's discount be modelled?
3. Kill coins: track purse gains in mob-grind periods without trades, or keep them out?
4. Exportable Carrots: hide until real data exists, or keep a lower market-capped seed?
5. Catacombs: also show an "open only profitable chests" estimate next to the observed rate, from chest contents seen before the purchase?
6. Crop tasks: pest crops as a breakdown line only, or also change the classifier to decide by crop volume?

## Not chosen this round

- Scatha mining: the pet odds were raised about 4.2x in 0.27.3. Creators measured it as a gamble (Trusteed: 38 Scathas, 0 pets).
- Crimson lava fishing: reworked in #98/#99.
- Umber mining: overlaps the tungsten claim from batch 1.
- Revenant: it gets the slayer quest cost (item 3).

## Sources

- **Live data:**
  - `https://sky.coflnet.com/api/tasks` and `/api/tasks/{m5,m6,m7,f7}` (2026-12-08).
  - `/api/bazaar/<tag>/snapshot` and `/history` for WOLF_TOOTH, NULL_SPHERE, PLASMA, SORROW, VOLTA, EXPORTABLE_CARROTS, SUMMONING_EYE, TITANIC_EXP_BOTTLE, DIVER_FRAGMENT, ENCHANTED_HUGE_MUSHROOM_1, KISMET_FEATHER, DUNGEON_CHEST_KEY.
- **Loki** (uid `efoq7ur2y2r5sa`), 2026-12-05..08:
  - Profit summaries with WOLF_TOOTH, EXPORTABLE_CARROTS, SKYBLOCK_COPPER (Garden, no crops), TITANIC_EXP_BOTTLE at Your Island.
  - "Dungeon chest cost" counts by chest and floor (24 h).
  - Profit summary locations for Rift zones (72 h).
- **Wiki** (https://hypixelskyblock.minecraft.wiki/w/...): Magic_Find, Changelog/2026/November_17, Changelog/2026/November_24/1, Floor_VII, Floor_VI, Floor_V, Dungeon_Reward_Chest, Dungeon_Chest_Key, Kismet_Feather, Voidgloom_Seraph, Sven_Packmaster, Wolf_Tooth, Golden_Tooth, Slayer, Ghost, Zealot, Special_Zealot, Zealot_Bruiser, Scatha, Mushroom, Mooshroom_Cow_Pet, Visitors, Sea_Creatures, The_Loch_Emperor, Nessie, Torrid, Giant_Isopod, Whale_Bait, Exportable_Carrots, Half-Eaten_Carrot, Experiments, Ananke_Feather.
- **Patch notes:**
  - https://hypixel.net/threads/hypixel-skyblock-0-27-3-magic-find-rework-accessory-bag-revamp-and-more.6169127/ (2026-11-17)
  - hypixel.net threads 6173701 (Nov 18), 6178301 (Dec 7), 6165200 (Oct 27 visitors).
- **Videos with transcripts read:**
  - sevyie, "Are GHOSTS still GOOD after the MF Revamp?" (2026-11-24); "LOOT FROM 100 M5 RUNS!" (2026-11-25); "Is Zealot Grinding really CRAZY in 2026?" (2026-10-22).
  - offset, "Ghost Guide (0.27.3 Magic Find Rework Update)" (2026-11-22).
  - Trusteed, "I Tested MAX Magic Find After Hypixel Nerfed It" (2026-11-21).
  - 0uter, "The ONLY Torrhus Fishing Guide You'll Ever Need" (2026-11-29, https://www.youtube.com/watch?v=EgIjJjACIJA).
  - excst & mJay, "This Copper Method is KINDA Broken..." (2026-01-21, https://www.youtube.com/watch?v=RK8bRkQU_C8).
  - yTed, "How To Make 34m/Hr After The Farming Nerf" (2026-11-17, https://www.youtube.com/watch?v=wXJ-M3_pZCQ).
  - Nitroze, "How should you make money after the Farming nerf?" (2026-11-14, https://www.youtube.com/watch?v=J1TkyH1EaX8).
  - hypersword, "Best Money Making Methods For Every Stage" (2026-11-23, https://www.youtube.com/watch?v=0NfOwML6Nf4).
- **Videos not read (title or description only):** Nitroze "TIER 5 Wolf Slayer is actually insane!" (2026-11-18), "The Magic Find effect on slayers is crazy..." (2026-11-23); vdxr "30-60M/hr Rift Money Making Method" (2026-02-24); ffazon Galatea shard fishing (2026-06-12); IWasChosen "10 BEST MONEY MAKING METHODS" (2026-11-20); EnsyL M7 (2025-08-24); fightBck Experimentation (2026-01-13).
