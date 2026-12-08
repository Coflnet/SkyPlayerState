# Task meta audit: creator claims vs. live samples (2026-12-08)

Scope: reconcile money-making claims from two research dossiers with the live community task stats, explain each gap, and
plan task changes that make tasks track one exact method. Read-only analysis against branch `event-gated-tasks`
(origin/main `cb193dc` plus the staged EventOnlyLoot / Spooky Barn / Festival Fishing / Park Squid / Blaze reseed changes).
Out of scope here: the Blaze Slayer Ashe rate (another agent), lava/magma fishing (branch `fix/lava-fishing-no-hunting-split`).

## Method and caveats

- **Samples**: `GET https://sky.coflnet.com/api/tasks` and `/api/tasks/<slug>` fetched 2026-12-08 ~10:30 UTC (207 tasks).
  Rates are community-pooled: sum of coins / sum of decayed hours over the 14-day row TTL
  (`TaskAggregateService.cs:145`), shrunk toward the formula by at most 2 pseudo-hours (`TaskEstimator.cs:32,488-514`).
  "Hours" below are decayed hours, so hours/contributor understates real session length.
- **The "top players" figure (PR #101, `TopPlayersRate.cs`) is not in the public JSON yet**: SkyApi does not pass
  `TopPlayersCoinsPerHour` through (work sits in the `SkyApi-top-players` worktree). All "top vs. pooled" statements below
  therefore lean on best-zone rates, drop volumes and the Blaze finding (pooled 37M vs. per-player median ~17.9M/h:
  heavy grinders dominate a pooled mean). Shipping that passthrough is a prerequisite for checking creator claims properly.
- **Prices**: tasks value items at bazaar insta-sell (`PriceMerge.cs:23-33`). Sell-offer prices are 1.0-3x higher
  (Treasure Hoarder shard 7.2k vs 10.8k, Flint 6.1 vs 18, End Stone 230 vs 329). Price history from
  `https://sky.coflnet.com/api/bazaar/<tag>/history` (monthly means of the `sell` field).
- **Mayor context (Hypixel election API, 2026-12-08)**: mayor Finnegan (Pest Eradicator, ...), **minister Cole with the
  Mining Fiesta perk**, running election led by Marina (426,720 votes) ahead of Diana (308,140): a Fishing Festival term is
  likely next.
- **0.27.3 (2026-11-17)** is older than the 14-day row TTL: every aggregate row now in use was written on or after
  2026-11-24, i.e. post-patch. Rates are re-priced at current bazaar prices on every read.

## Claims, samples and verdicts

Verdicts: **explained** (the gap follows from gear/price/period/extrapolation), **tracking gap** (our classification or
data misses or misattributes value), **unclear** (not reproducible from mechanics or data; needs the source video or
in-game capture).

### Galatea foraging

| Task (slug) | coins/h | h | ppl | best zones | top drops (rate/h @ price = M/h) |
|---|---|---|---|---|---|
| fig-foraging | 10.96M | 179.8 | 254 | West Reaches 15.8M, Tangleburg 11.3M, South Reaches 9.9M | Ench Fig Log 1,786 @3,204 = 5.72; Figstone 6.1 @563k = 3.42; Agatha Coupon 76 @10k = 0.76; **Flexbone 2.2 @95k = 0.21**; Tender Wood 704 @33 |
| mangrove-foraging | 12.26M | 80.7 | 131 | Murkwater Loch 18.7M, Westbound Wetlands 14.3M, South Wetlands 12.8M | **Mangcore 9.7 @550k = 5.32 (43%)**; Ench Mangrove 839 @3,236 = 2.72; Agatha 103 = 1.03; Vinesap 494 @1,342 = 0.66; Deep Root 35 @7,052 = 0.25; **Flexbone 2.4 = 0.23** |
| helix-foraging | 10.61M | 206.0 | 253 | Torrhus Heights 13.2M, Torrhus Canyon 11.6M | Ench Helix 1,438 @3,241 = 4.66; Helixis 4.5 @505k = 2.30; Miria Coupon 98 @17.6k = 1.72; Miria Prize 0.23 = 0.40 |

Claims: Candypat Fig ~40M, Mangrove ~60M, Helix 40-60M; MashClash 50-75M; Xentyl (Aug 2026) contest windows Fig 23.7M,
Mangrove 22M, Helix 22.3M incl. coupons and Forest Essence.

Reasons:
1. **Top gear vs pooled**: the pooled Fig rate is ~285k logs/h. 40M/h at today's 3,204/Ench Fig Log needs ~2M logs/h (7x).
   Prices do not explain it: Enchanted Fig/Mangrove logs *rose* since mid 2026 (Fig 1,066 in Jun -> 2,412 Dec;
   Mangrove 1,276 -> 2,655), only Helix fell (4,402 Aug -> 3,178). Creator figures are max-gear (Figstone Splitter, high
   Sweep) short-session extrapolations; best zones are 1.3-1.5x the headline already.
2. **Contest windows**: Xentyl's 22-24M are 20-minute contest windows only, ~2x the pooled all-hours rate and ~1.3-1.5x our
   best zones. Coupons are tracked (late-reward attribution, `LateReward.cs:44-74`); contest time is not separable today.
3. **Forest Essence is untracked** (chat-only currency, bazaar `ESSENCE_FOREST` insta-sell 207): Tree Gifts give 2/3/4 FE
   for Fig/Mangrove/Helix. Upper bound ~0.8M/h (2 FE x <=2k trees/h); small, needs the Tree Gift chat line captured.
   Desert Whispers (Helix gift) are `SKYBLOCK_DESERT_WHISPERS`, a non-tradable currency: no coin value.
4. **Flexbone is fishing-only** (NEU lore: "Caught as a Treasure catch in the Tomb Floodway on the Moonglade Marsh").
   Fig and Mangrove use the island key `Moonglade` as location (`ForagingTasks.cs:77,108`), and items under 1M are counted
   as common gains without a declaration gate (`TaskPeriodFolder.cs:29,414-429`). A 10-minute period where a player fished
   in Tomb Floodway and then cut trees lands in foraging because logs outvalue the catch. Size: Fig 2.2/h x 180 h = ~390
   Flexbones = ~4.6 h of fishing at Galatea Fishing's 86/h folded into Fig; Mangrove ~2.3 h. Also in Fig Honey Lathering
   (6.6% of its value) and Mossybit (4.8%). -> misattribution, small for foraging (2%).
5. **Mangcore is 43% of Mangrove's value**: a Mangrove collection item (NEU: "Mangroves' finest gift"), plausible side drop,
   but not declared anywhere for Mangrove Foraging; it only counts because it is below the 1M rare threshold.

Verdict: **explained** (gear, extrapolation, contest windows) with **minor tracking gaps** (Flexbone leak, Forest
Essence, undeclared tree cores). The larger precision problem is the reverse leak: tree loot in Galatea hunting and mob
tasks (next table).

| Task | coins/h | h | tree/fishing loot share | detail (M/h) |
|---|---|---|---|---|
| dreadwing | 4.47M | 2.7 | **66%** | Fig 2.29 (Figstone 3.9/h, Tender Wood 199/h), Mangrove 0.67 |
| mudworm-hunting | 4.16M | 5.7 | 39% | Fig 1.45 |
| invisibug-hunting | 4.47M | 4.6 | 31% | Fig 1.40 |
| fig-honey-lathering | 10.51M | 8.5 | 28% | Mangrove 1.31, Fig 0.80, Flexbone 0.69 |
| birries-hunting | 2.50M | 4.6 | 24% | Fig 0.59 |
| coralot | 4.02M | 7.2 | 12% | Fig 0.43 |

These periods are foraging with a shard on the side: Dreadwing shows Figstone at 64% of Fig Foraging's own rate.
**Tracking gap** (misattribution between tasks).

### Mining

| Task | coins/h | h | ppl | best zone | top drops |
|---|---|---|---|---|---|
| glacite-mineshafts | 50.20M | 516.8 | 374 | Mineshafts 62.8M | **Glossy 6.6 @1.395M = 9.21**; Shattered Pendant 0.0104 @629M = 6.54 (luck); Fine Peridot 105 = 3.79; Scrap 16.8 = 2.24; keys -2.62/-2.45 |
| tungsten-mining | 26.20M | 147.2 | 226 | Glacite Tunnels 31.5M | Ench Tungsten 1,199 @13.1k = 15.7; Ench Umber 388 = 5.86; Refined Mineral 11 = 1.08 |
| sapphire-mining | 43.78M | 30.1 | 62 | Precursor Remnants 57.0M | Fine Sapphire 907 = 26.1; **Glossy 6.3 = 8.82**; Flawed 10,916 = 3.57 |
| topaz-mining | 38.95M | 75.3 | 88 | Magma Fields 41.4M | Fine Topaz 606 = 18.2; Flawed 29,236 = 10.0; **Glossy 5.7 = 8.01** |
| flint-mining | 12.62M | 10.8 | 30 | Gravel Mines 12.4M | Ench Flint 5,105 @2,273 = 11.6; Flint 25,208 @6.1 = 0.15 |
| end-stone-mining | 2.41M | 3.6 | 41 | Dragon's Nest 5.45M | Ectoplasm 0.87, Ench End Stone 3,667 @230 = 0.84, Purple Candy 0.42, Pumpkin Guts 0.20 (63% Spooky) |
| diamond-mining | 8.06M | 51.2 | 138 | Royal Mines 9.3M | Ench Diamond Block 22.7 = 4.62; Ench Diamond 1,512 = 1.90 (~845k diamonds/h) |
| ender-nodes | 1.45M | 28.1 | 135 | The End 1.64M | Titanic Exp 1.05 = 0.61; Grand Exp 61 = 0.28; **Mite Gel 131 @1,836 = 0.24** |

**Mining Fiesta loot share** (Glossy Gemstone + Refined Mineral; NEU lore of both: drops only "while Mayor Cole's Mining
Fiesta is active"): iron 31%, citrine 26%, glacite 25%, jade 24%, ruby 23%, peridot 22%, amber 22%, thyst-mining 21%,
topaz 21%, sapphire 20%, onyx 19%, aquamarine 19%, mineshafts 18%, gold 17.5%, fossil 14%, CH powder 12%, mithril 10%,
tungsten 7%, umber 6%, diamond 4% (20+ tasks). Cole is minister with the Fiesta perk right now.

- **IWasChosen tungsten (Glacite Tunnels) 40M/h; Zrkzes shafts 37M (Jan 2026); offset post-0.27.3**: Mineshafts 50.2M
  minus Glossy (9.2M, Fiesta-only) and a luck-driven Shattered Pendant (6.5M from ~5 drops) is ~34.5M, in line with
  Zrkzes. Tungsten Mining pooled 26.2M (best zone 31.5M); Ench Tungsten moved 7.5k (Jun 2025) -> 16k (Mar 2026) -> 13.2k.
  **Explained** (Fiesta loot, price drift, gear).
- **sevyie gemstone 93.8M/h (Fiesta)**: live gem tasks 22-44M, ~20% of it Fiesta loot; best zones up to 57M (Sapphire,
  Precursor Remnants). 2-3x top-vs-pooled. **Explained.**
- **Flint, IWasChosen 3.6k Enchanted Flint in 15 min (~44M/h), Sweet Bootieee 60M**: 14.4k Ench Flint/h vs pooled 5.1k
  (2.8x, gear) and Ench Flint 3,166 (Jun-Jul 2026) vs 2,273 now: 14.4k x 3,100 = 44.6M. Enchanted Flint = 160 Flint
  (raw insta-sell 6.1 is below 2,273/160 = 14.2). **Explained** (gear + price). Sweet Bootieee needs ~26k/h at today's
  price: **unclear** (top tier not visible without the top-players figure).
- **End Stone, IWasChosen 18,340 Enchanted End Stone in 15 min (~38M/h)**: that is 73k Ench End Stone = 11.7M blocks/h,
  ~3,250 blocks/s, mechanically impossible even with Mining Spread; the price never exceeded ~360 (2026-09). If raw End
  Stone was meant, the claim is ~0.1M/h. Live 2.41M is 63% Spooky loot (removed by the staged EventOnlyLoot change ->
  ~0.9M/h). **Unclear** (claim not reproducible).
- **Diamond, IWasChosen 28M/h NPC-sold**: NPC 8/diamond = 3.5M diamonds/h, 4x the pooled ~845k/h. Ench Diamond price is
  flat at ~1,260 since 2025 and NPC (1,280) ~ bazaar, so price mode does not matter. **Explained** by gear spread (to be
  confirmed with the top-players figure).
- **Mineshaft corpse strategy (offset)**: keys are consumed (Umber -0.79/h, Tungsten -0.85/h, Skeleton key observed);
  the task pools keyless (Lapis) and keyed runs. Not a gap, a precision choice (improvement 13).

### Hunting

| Task | coins/h | h | ppl | min/ppl | best zone | top drops |
|---|---|---|---|---|---|---|
| thyst-hunting | 2.43M | 2.3 | 17 | 8 | Jungle 3.1M | Thyst shard 38.6 @38.6k = 1.49; Flawed Jade 774; Flawed Amethyst 236 |
| thyst-mining | 7.29M | 14.6 | 66 | 13 | Jungle 8.5M | Jungle Key 9.4 = 2.06; Glossy 1.1 = 1.55; Flawed Amethyst 3,079 = 0.93; Thyst shard 1.6 |
| treasure-hoarder-hunting | 1.40M | 13.1 | 117 | **6.7** | Upper Mines 2.5M | TH shard 78 @7.2k = 0.57; **Starfall 406 = 0.34** |
| flare-hunting | 5.87M | 1.4 | 8 | 10.5 | Magma Chamber 9.4M | **Ectoplasm 2.20, Pumpkin Guts 1.66, Purple Candy 0.52 (75% Spooky)**; Flare shard 49 @24.2k = 1.19 |
| star-sentry | 4.95M | 2.7 | 20 | 8 | Rampart's Quarry 29.4M | Star Sentry shard 249 = 4.45; Starfall 692 = 0.57 |
| rain-slime-hunting | 1.93M | 0.4 | 7 | 3.5 | - | Rain Slime shard 86 = 0.91 |
| obsidian-defender-hunting | 2.11M | 2.6 | 35 | 4.5 | Dragon's Nest 0.34M | Crystal Fragment 6.9 = 1.15; shard 37 = 0.29 |
| mochibear | 8.50M | 3.5 | 14 | 15 | Tranquility Sanctum 15.1M | Mochibear shard 163 @39.3k = 6.42 |
| pest-hunting / pest | 5.38M / 3.74M | 20.4 / 34.1 | 61 / 175 | | Garden 11.1M / 5.9M | Copper, Overclocker, Rarefinder chip |

Claims: Udex2 4-14M/h (Golden Zombies, CH Endermites via amethyst, Obsidian Defenders, Galatea pandas); IWasChosen:
Amethyst crystal hunting 64M, Treasure Hoarder 52M, Flare in the Magma Boss room 58.6M, pest hunting while farming 74M,
Blue Jay (Torrhus) 40M, Mochi Bear 20M; Jules Lotus Atoll ~10M + 22M shards sold later.

- **Udex2 4-14M**: matches the live band (Mochibear 8.5M, best zone 15.1M; Obsidian Defender 2.1M). **Explained.**
- **IWasChosen hunting figures imply 1.4k-8.6k shards/h** at current prices (Thyst 64M/33.7k = 1,900/h; TH 52M/6k =
  8,600/h; Flare 58.6M/23k = 2,550/h, or 4,300/h at Aug's 13.6k; Blue Jay 40M/28.6k = 1,400/h). Shard prices did not
  fall by that much (Thyst 22-37k, TH 5-7k, Flare 13-27k, Blue Jay 25-32k since mid 2026). Thyst is mechanically
  possible for a top amethyst miner (20% spawn per Amethyst block), Treasure Hoarder at 8.6k/h is not. **Unclear**
  (need the videos' shard counts and price mode).
- **Mochi Bear 20M**: Mochibear shard was 425k in Jun 2025 and 46-73k since; 20M at ~60k = 333/h, 2x pooled 163/h.
  **Explained** (price era + top vs pooled).
- **Treasure Hoarder 1.40M live is diluted**: 117 contributors with 6.7 decayed minutes each and Starfall at 22x the
  formula (406 vs 18/h) while the shard is 3.3x. STARFALL is a detection item (`HuntingTasks.cs:412`), so Dwarven Mines
  periods with Starfall from other sources (Star Sentry periods carry 692 Starfall/h) can land here without any capture.
  **Tracking gap.**
- **Flare 5.87M live is 75% Spooky loot**: fixed by the staged EventOnlyLoot change (-> ~1.5M/h on 1.4 h of data).
  **Tracking gap, fixed on this branch.**
- **Amethyst + Thyst is one method split into two tasks** (Thyst Mining keeps gem-heavy periods, Thyst (Hunting) the
  shard-heavy ones). **Tracking gap** (precision).
- **Pest hunting while farming 74M**: pest value sits partly in the crop tasks and partly in Pest / Pest (Hunting);
  Finnegan's Pest Eradicator is active now, so pest rates are mayor-dependent. **Unclear** (no combined method task, no
  source detail).
- **Jules Lotus Atoll turtles + Flippy Floppy ~10M + 22M shards**: lotus-atoll 1.80M (47 h), lotus-lily-pad-critters
  8.73M, lotum 2.83M, tewtil 1.01M. The 22M of "shards sold later" is not visible in any single task. **Unclear.**

### Fishing

| Task | coins/h | h | ppl | best zone | top drops |
|---|---|---|---|---|---|
| spooky-fishing (unavailable until 2026-12-13) | 28.47M | 16.9 | 30 | **Backwater Bayou 34.7M (23)** | Purple Candy 730 = 9.49; Deep Sea Orb 0.4 = 4.10; Soul Fragment 5.5 = 3.79; Pumpkin Guts 3.11 |
| bayou-hotspot-fishing | 7.51M | 64.9 | 103 | Backwater Bayou 8.8M | Alligator Skin 1.63; Broken Radar 1.48; Ink Sack 1.39 |
| water-fishing-hunting | 8.90M | 3.7 | 13 | **Jungle 17.3M (3)**, Birch Park 11.1M | Ink Sack 3.22; Carrot King 0.96; **Abyssal Miner shard 29/h = 0.87**; Water Hydra 0.77 |
| galatea-fishing | 8.84M | 6.6 | 26 | Tomb Floodway 11.8M | Flexbone 86/h = 8.17 (92%) |
| winter-fishing | 7.06M | 119.1 | 197 | Hot Springs 7.1M | Blue Ice Hunk 2.97; gifts 2.84 |

- **Fishing Festival: IWasChosen Galatea 100M/h (62M teeth); Nitroze 2025 ~30M/h; Great White tooth 10% -> 7.5%**:
  Great White Shark Tooth insta-sell rose 1.32M (Jun 2026) -> 5.68M (Nov) -> 8.95M (Dec). The 2025 estimate is from a
  price era 3-7x lower; the 25% lower drop chance is outweighed by the price. No live sample: festival loot used to spread
  into other fishing tasks; the staged FestivalFishingTask (`FishingTasks.cs:438-454`) owns it from now on but its formula
  is only `RAW_FISH 200`. **Explained** (price), plus a cold-start gap for the next (likely Marina) term.
- **Spooky fishing, sevyie 62.8M at Backwater Bayou hotspots**: Spooky Fishing pools Hub ponds and the Bayou
  (`FishingTasks.cs:221`); the Bayou zone alone is 34.7M. Deep Sea Orbs (10.25M each) make the rate luck-heavy. A spooky
  hotspot period goes to Spooky Fishing because `HasHotspotCatch` returns false on any spooky drop
  (`FishingTasks.cs:171`), so hotspot targeting is invisible. **Explained** (top vs pooled, Bayou-only, hotspots) with
  a precision gap.
- **Treasure-shard fishing in the CH Jungle with Wooden Bait, 56.8M/h**: there is no CH fishing task for it. Water Fishing
  (Hunting) lists "Crystal Hollows" next to the Hub zones (`FishingTasks.cs:872`), and its Jungle zone (17.3M, 3 players)
  is the only place Abyssal Miner shards (a CH sea creature) appear. **Tracking gap.**

### Farming

| Task | coins/h | h | ppl | best zone | top drops |
|---|---|---|---|---|---|
| cactus-farming | 26.52M | 36.7 | 87 | Garden 41.5M | Ench Cactus 236 @36.3k = 8.59; Cactus Flower 18 = 4.57; Fermento 10 = 2.57 |
| carrot-farming | 15.85M | 96.9 | 215 | Garden 22.6M | Ench Golden Carrot 137 = 5.16; Carrot Zest 12 = 3.44 |
| melon-farming | 9.94M | 29.1 | 125 | Garden 13.1M | Ench Melon Block 227 = 2.81 |
| moonflower-farming | 20.67M | 140.3 | 124 | Garden 33.1M | Compacted Moonflower 130 = 6.11; Crystalized Moonlight 24 = 5.66 |

- **Nitroze post-nerf regular farming 5-7M, pest farming 20-30M; Jules pre-nerf melon 35M; Charminizer Crimson Isle
  166M (price spike)**: all rows are post-0.27.3 (TTL) and valued at current bazaar prices, so no crop data reset is
  needed. Live crop tasks are 10-27M: they include rare crop/pest drops (Cactus Flower, Fermento, Carrot Zest, Cropie) and
  the pooled mean is pulled up by high-fortune farmers. Jules (pre-nerf) and Charminizer (spike) are **explained**
  (outdated / price spike).
- **Unclear: compacted-tier volumes look too high.** Cactus: 236 Ench Cactus (25,600 cactus each) + 6,692 Ench Cactus
  Green = ~7M cactus/h; Carrot: 137 Ench Golden Carrot is ~2.8M carrot-equivalent/h next to 3,133 Ench Carrot. A
  plausible maximum is ~1.5-2M crops/h (20 blocks/s x ~20-26x fortune). Crops travel through sacks, so this is the one
  sample family consistent with the suspected sack redelivery double booking at `CollectionListener.cs:402`
  (`SackLedger.Apply` returns false for a redelivery inside 10 s, the caller books the items anyway). Craft outputs are
  already excluded (commit `764e40c`), so crafting is not the cause. Needs a log audit, not a task change.

### Slayer, Kuudra, End

- **Tarantula (Crimson Isle) 45-50M claimed vs live 21.62M** (69 h, 72 ppl; Web 6,446/h @896 = 5.78M, Primordial Eye
  0.04/h @145M = 5.77M, Shriveled Wasp 4.30M): Tarantula Web fell from 2,404-2,874 (Oct-Dec 2025) to 747 (Dec 2026); at
  late-2025 prices the same web volume is 15.5-18.5M on its own. Plus 0.27.3 Magic Find acting like Fortune (Blaze
  finding) and rare-drop luck. **Explained** (price drift, MF, top vs pooled).
- **Kuudra T5 live 69.77M (19.8 h, 27 ppl), Crimson Essence 45,147/h = 53.2M (76%)**: Teeth 56.7/h / 3.2 per paid chest
  = 17.7 chests per tracked hour, and 45,147 / 17.7 = 2,550 essence per chest, consistent with 2,000 paid + 200 free
  chest essence (+perks). So essence is not double counted; the high rate comes from **tracked time being in-instance only**
  (~3.4 min per run; queue and Forgotten Skull time between runs is not T5 time) and fast parties. The best zone (20.2M)
  disagreed with the headline because late rewards were not added to zone shares (`TaskPeriodFolder.cs:240-256`; now
  credited without time for a Catacombs floor or Kuudra tier zone only, see improvement item 9) and
  essence/teeth are credited at the claim. Hypersword carries (~60M per party) and Fear5s (950M/h stream) are carry
  income (coins from customers), not item loot: not trackable. **Explained**, with a display gap (best zone) and an
  open design question (between-run time).
- **End nodes 15-20M/h claimed vs live 1.45M**: prices are flat since 2025 (Mite Gel 1.76-1.94k, Titanic Exp 0.45-0.58M,
  Grand Exp 4.3-5.9k). Even the dedicated formula rate (480 Mite Gel, 80 Grand, 1.5 Titanic per hour,
  `EnderNodesTask.cs:86-90`) is ~2.4M/h, so 15-20M is not reproducible from node loot. Live is additionally diluted: the
  formula comment measured ~480 Mite Gel/h from 21 players (2026-11-26..28); now 135 contributors at 12.5 decayed
  minutes each give 131/h. **Unclear** for the claim, **tracking gap** (incidental periods) for live.

## Summary table

| Claim | Live sample | Main reason | Verdict |
|---|---|---|---|
| Galatea Fig 40M / Mangrove 60M / Helix 40-60M (Candypat), 50-75M (MashClash) | 11.0 / 12.3 / 10.6M; best zones 15.8 / 18.7 / 13.2M | max gear, short extrapolation; prices rose, not fell | explained |
| Xentyl contest windows 22-24M | same | 20-min contest windows ~2x all-hours; coupons tracked, Forest Essence (<=0.8M/h) not | explained (minor gap) |
| Flexbone in Fig/Mangrove | 2.2-2.4/h | fishing-only treasure leaking via island-wide location | tracking gap |
| Tungsten tunnels 40M / shafts 37M | Tungsten 26.2M (zone 31.5M); Shafts 50.2M | shafts = 34.5M without Fiesta Glossy and pendant luck | explained |
| Gemstone 93.8M (sevyie, Fiesta) | 22-44M, zones to 57M, ~20% Fiesta | top gear; Fiesta | explained |
| Flint 44M (IWasChosen) / 60M (Sweet Bootieee) | 12.6M | 2.8x volume, Jun-Jul price 3.1k | explained / unclear |
| End Stone 38M | 2.41M (63% Spooky) | 11.7M blocks/h impossible | unclear |
| Diamond 28M NPC | 8.06M | 4x volume, price flat | explained |
| Udex2 hunting 4-14M | 2-15M band | - | explained |
| IWasChosen Thyst 64M / TH 52M / Flare 58.6M / Blue Jay 40M | 2.4 / 1.4 / 5.9 (75% Spooky) / no task | implies 1.4k-8.6k shards/h | unclear (TH, Flare: plus tracking gaps) |
| Mochi Bear 20M | 8.5M (zone 15.1M) | 2025 shard prices, top vs pooled | explained |
| Pest hunting while farming 74M | Pest 3.7M, Pest (Hunting) 5.4M, crops 10-27M | value split across tasks; Finnegan perk | unclear |
| Lotus Atoll ~10M + 22M shards | 1.8M / 8.7M / 2.8M | shards not in one task | unclear |
| Festival Galatea 100M / Nitroze 30M | no live data (task staged) | GW tooth 1.3M -> 8.9M | explained; cold-start gap |
| Spooky Bayou hotspots 62.8M | 28.5M (Bayou 34.7M) | Bayou-only + hotspots + orb luck | explained; precision gap |
| CH treasure-shard fishing 56.8M | inside Water Fishing (Hunting) 8.9M (Jungle 17.3M) | no CH task | tracking gap |
| Farming 5-7M post-nerf / pest farming 20-30M | 10-27M | rare/pest drops, pooled; compacted volumes 3-5x too high | partly explained; unclear volume |
| Melon 35M pre-nerf; Crimson 166M | 9.9M | outdated; spike | explained |
| Kuudra T5 carries ~60M/party, 950M stream | 69.8M (zone 20.2M) | in-instance hours only; carry coins untracked | explained; display gap |
| Tarantula Crimson 45-50M | 21.6M | Web 2.4-2.9k (late 2025) -> 747 | explained |
| End nodes 15-20M | 1.45M | not reproducible even at the dedicated formula (2.4M) | unclear; live dilution = tracking gap |

## Improvement plan (ranked)

Each item: what changes, where, evidence, expected effect, test, risk. Items 1-12 need only repo data and wiki/NEU facts;
13-15 need a design decision or in-game capture.

1. **Mining Fiesta as event-only loot.** Add `SkyblockEvents.MiningFiesta` (mayor or minister `HasPerk("Mining Fiesta")`,
   next to `SkyblockEvents.cs:113`) and a set `{GLOSSY_GEMSTONE, REFINED_MINERAL}` to `EventOnlyLoot.Sets`
   (`EventOnlyLoot.cs:34-38`). Remove `REFINED_MINERAL 1.7` from the Mineshaft formula (`GemMiningTasks.cs:756`),
   otherwise `IsForeign` keeps it there through `DropsByFormula`; Glossy stays a detection item (`GemMiningTasks.cs:724,737`)
   because it still proves the method. **Decision: exclude** from the permanent tasks rather than fork 20 Fiesta variants.
   The headline is then the evergreen rate; a "during Mining Fiesta: +X/h" line can follow later from the excluded value.
   Evidence: 6-31% of 20+ mining tasks (table above). Effect: gem tasks -18 to -26%, Mineshafts -18%, Gold -17.5%, Iron
   -31%. Test: `EventOnlyLoot.Tests` cases for Sapphire Mining, Glacite Mineshafts (after the formula edit) and the event
   check with minister Cole. Risk: while Cole holds the perk (now) players earn ~20% more than shown; say so in the
   availability note.
    **Implemented:** yes, with a deviation: Mining Fiesta is always excluded (fallback), also while Cole's perk is active, because `IsForeignClaimLoot` is static and sees no mayor. `SkyblockEvents.MiningFiesta` only marks the loot as event drops; `REFINED_MINERAL` is gone from the Mineshaft formula. The headline is the evergreen rate; the Fiesta bonus is not shown.
    **Implemented:** yes. Shared `MoongladeWoodcutting.Rule` (logs, Tender Wood, Vinesap) is the `BulkYield` of Invisibug, Mudworm, Birries, Coralot and Dreadwing. Figstone and Mangcore are deliberately not in the rule: their per hour thresholds (4 and 5) are crossed by one item of a 10 minute period (short periods are rated as 10 minutes) and Mangrove Foraging does not detect Mangcore, so one lucky drop turned a hunt into an unclassified period.
    **Implemented:** yes. `SourceRestrictedLoot` (Flexbone only for the tasks that list it) feeds `IsForeignClaimLoot`; the rare pool and promoted undeclared coins are filtered the same way as the common counts, so a stored foreign tag no longer sits in the rate or the published rare drops.
    **Implemented:** yes, with an absolute threshold: a period without node-only loot is foreign when it has fewer than `MinNodeDrops = 6` node drops (or too many raw pearls); the period length is not known to the rule, so no per hour rate. `NodeBulk` still claims dedicated miners.
    **Implemented:** partly different: the shard is the only detection item and Starfall is formula-only (still valued as loot of a period that has the shard), it is not an evidence item.
2. **Moonglade woodcutting yields to foraging.** Move Dreadwing's `Woodcutting` rule (`MobFarmTasks.cs:223-228`) to a
   shared rule in `ForagingTasks.cs`, add `TENDER_WOOD`, `FIGSTONE`, `MANGCORE`, `VINESAP` thresholds (Fig Foraging median
   704 Tender Wood/h, 6 Figstone/h) and set it as `BulkYield` on Invisibug (`HuntingTasks.cs:117`), Mudworm
   (`HuntingTasks.cs:458`), Birries (`HuntingTasks.cs:481`) and Coralot (`MobFarmTasks.cs:164`). Evidence: tree loot is
   66 / 39 / 31 / 24 / 12% of those tasks. Effect: those tasks drop to their shard value, Fig/Mangrove gain the periods.
   Test: a Moonglade period with 1 Invisibug shard and 300 Ench Fig Logs classifies as Fig Foraging; one with shards only
   stays Invisibug. Risk: a hunter who cuts a few trees keeps the hunt only below the threshold; set it from the medians.
3. **Fishing-only island loot is foreign outside fishing.** Mark `FLEXBONE` (NEU: Tomb Floodway treasure catch) as loot
   only the fishing tasks that list it keep, with the same pattern as `EventOnlyLoot.IsForeign` wired into
   `TaskPeriodFolder.IsForeignClaimLoot` (`TaskPeriodFolder.cs:642-644`). Galatea Fishing lists it as detection
   (`FishingTasks.cs:500`). Evidence: Fig 2.2/h, Mangrove 2.4/h, Fig Honey Lathering 7.3/h (6.6%), Mossybit 4.8%.
   Effect: -2% Fig/Mangrove, -7% Fig lathering, -5% Mossybit; drop lists lose Flexbone. Test: Fig Foraging fold drops
   Flexbone, Galatea Fishing keeps it. Risk: low; check Turbo/Medium Fishing Net crafts consume Flexbone (recipe logs show
   it) and are not loot anyway.
4. **Ender Nodes: keep incidental node periods out.** Extend `IsForeignPeriod` (`EnderNodesTask.cs:69-70`): a period
   without `NodeOnlyLoot` must reach `NodeBulk` (`EnderNodesTask.cs:20-21`, 200 Mite Gel/h or 60 Grand/h) to fold.
   Evidence: 131 Mite Gel/h live vs 480/h measured on 21 dedicated players (formula comment); contributors grew to 135
   with 12.5 decayed minutes each. Effect: rate toward the dedicated ~2-2.5M/h. Test: 10-min period with 3 Mite Gel and
   pearls -> foreign; 40 Mite Gel -> kept; a Titanic bottle alone -> kept. Risk: light but real node sessions disappear
   (they are what Zealot periods already absorb).
5. **Treasure Hoarder: the shard is mandatory, Starfall only evidence.** `DetectionItems` -> `["SHARD_TREASURE_HOARDER"]`,
   `EvidenceItems` -> `["STARFALL"]` (`HuntingTasks.cs:412`). Evidence: Starfall 406/h = 22x the formula, shard only
   3.3x; 117 contributors at 6.7 decayed minutes; Star Sentry periods carry 692 Starfall/h. Effect: Starfall-only mining
   periods leave the task, rate rises toward the dedicated hunt. Test: Upper Mines period with 40 Starfall and no shard ->
   not Treasure Hoarder. Risk: confirm on the wiki that Starfall also comes from Fallen Stars/Star Sentries (the NEU
   lore does not say); if it does not, keep Starfall and use a volume rule instead.
6. **Crystal Hollows water fishing gets its own (hunting) task.** Remove "Crystal Hollows" from Water Fishing
   (`FishingTasks.cs:612`) and Water Fishing (Hunting) (`FishingTasks.cs:872`) and add "Crystal Hollows Fishing
   (Hunting)" with CH water zones (Jungle, Goblin Holdout excluded: Water Worm Fishing owns it), detection by CH sea creature
   shards (`SHARD_ABYSSAL_MINER`, ...) and `WOODEN_BAIT`/`TREASURE_BAIT` as cost evidence. Evidence: Abyssal Miner shards
   appear only in Water Fishing (Hunting), whose Jungle zone runs at 17.3M vs 8.9M overall; creator 56.8M. Effect: Hub
   shard fishing loses CH periods; the CH method becomes visible. Test: Jungle period with Abyssal Miner shard -> new
   task; Village period -> Water Fishing (Hunting). Risk: zone list for CH water must be checked against `SkyblockZones`.
    **Implemented:** yes, with a different detection: `Crystal Hollows Fishing (Hunting)` detects any water fishing evidence and does not require a shard (both Water Fishing tasks dropped Crystal Hollows, so shard-less water periods there must not end up task-less), but declares every shard as its drop family. Goblin Holdout and Magma Fields are excluded. Festival Fishing now also covers Crystal Hollows (same exclusions) because the CH task vetoes Fishing Festival items. `WOODEN_BAIT`/`TREASURE_BAIT` as cost evidence come from the shared fishing bait list.
7. **Festival Fishing formula seed.** Replace `RAW_FISH 200` (`FishingTasks.cs:453`) with shark loot rates (Nurse/Blue/
   Tiger/Great White teeth and fins; Great White tooth 7.5% since 0.27.3) from the wiki's sea creature table. Evidence:
   Marina leads the election; GW tooth 8.95M now; a raw-fish seed shows ~0 until 2 h of data exist. Effect: a sensible
   first-day estimate. Test: formula rate > 0 with tooth prices, `FormulaDropsAt` contains the teeth. Risk: wiki shark
   spawn rates per catch need checking; the formula fades after 2 h of data anyway.
    **Implemented:** yes (shark fins and teeth with the 7.5% Great White tooth). Festival Fishing excludes Bazaar Alley and Auction House so purchased shark parts are not a catch.
8. **Spooky Fishing at Backwater Bayou as its own method.** Split "Spooky Fishing (Backwater Bayou)" (Locations
   `["Backwater Bayou"]`, priority 1) from the Hub-pond Spooky Fishing (`FishingTasks.cs:212-231`), and count hotspot drops
   as evidence there instead of vetoing (`FishingTasks.cs:171`). Evidence: Bayou zone 34.7M (23 players) vs 28.5M
   pooled; sevyie 62.8M at hotspots. Effect: the Bayou method shows its own rate, Hub ponds theirs. Test: Bayou period with
   Soul Fragment + Ink Splat -> Bayou spooky task; Village period with Werewolf Skin -> Spooky Fishing. Risk: thin data
   per event window (16.9 h total); the next window opens 2026-12-13.
    **Implemented:** yes, with two deviations: the task keeps the default priority (the mandatory spooky exclusive drops already make it specific) and hotspot drops are not evidence, they still veto Bayou Hotspot Fishing, so a spooky hotspot period is measured in the Bayou task. The Hub-pond how-to now points at the remaining zones.
9. **Kuudra zone shares include the run's claimed loot.** Late rewards re-attributed to a tier (KuudraRewardAttribution)
   are skipped by `AddZoneShares` (`TaskPeriodFolder.cs:240-256`), so T5's best zone shows 20.2M next to a 69.8M headline
   (essence 53.2M/h is booked at the claim). Credit a late reward's value to the zone of the period it is attributed to.
   Effect: best zone and headline agree for Kuudra (and other claim-heavy tasks). Test: a T5 period plus a later claim
   period -> zone value includes the claim. Risk: zone ranking for Galatea coupons changes slightly too.
    **Implemented:** yes, narrowed: only a late reward re-attributed to a Catacombs floor or Kuudra tier zone adds a zone value, without time and without counting the claimer as a zone contributor. A reward-only hand-in (Galatea coupons) stays at the hand-in NPC's location and adds no zone share. Zone values of normally folded periods are scaled by the share of the raw item value the fold kept as the task's own (event, claim and bought loot leaves the zone value too).
10. **Flare hunting: Magma Chamber only.** `Locations` -> `["Magma Chamber"]` (`HuntingTasks.cs:156`; the zone exists,
    `SkyblockZones.cs:268`). Evidence: all best-zone time is Magma Chamber; 75% of the live value was Spooky loot from
    Crimson Isle periods (staged fix). Effect: exact-method task for "Flares in the Magma Boss room". Test: Burning Desert
    period with a Flare shard -> not Flare (Hunting). Risk: none beyond fewer matches.
    **Implemented:** yes, `Locations` is `["Magma Chamber"]`.
11. **Thyst: one task for amethyst mining with lassoing.** Give Thyst Mining a `BulkYield` on `SHARD_THYST` (e.g. >= 60/h)
    so lasso sessions go to Thyst (Hunting), which already counts the gems (`HuntingGapTasks.cs:374-382`). Evidence: two
    tasks split one method (Thyst Hunting holds 774 Flawed Jade/h and 236 Flawed Amethyst/h; Thyst Mining 1.6 shards/h).
    Effect: the combined method's real rate becomes visible. Test: Jungle period with 15 Thyst shards and 400 Flawed
    Amethyst -> Thyst (Hunting). Risk: low.
    **Implemented:** yes, threshold 12 shards per hour (live 38.6/h among hunters against 1.6/h among miners); `ThystMiningTask.BulkYield` is `ThystHuntingTask.ShardBulk`. A classifier test covers a Jungle period where gems outvalue the shards.
12. **Re-seed stale formula drops (document the 0.27.3 cause).** Live/seed ratios: Ruby Flawed 1,154x, Topaz Rough 814x,
    Sapphire/Peridot Flawed 34-35x, Amber/Jade 16-18x (`GemMiningTasks.cs:97-152,831-875`); Ench Mangrove 42x, Ench Fig 12x,
    Vinesap 12x (`ForagingTasks.cs:82-85,113-116`); Flint 8.4x; and too-high seeds: Flare 200 vs 49, Thyst 432 vs 39
    (`HuntingTasks.cs:160`, `HuntingGapTasks.cs:382`), End Stone 9,000 vs 3,667 (`GemMiningTasks.cs:279`). Coordinator's
    list adds Tarantula/Sven/Voidgloom webs/teeth/spheres. Effect: small on mature tasks (the formula weighs at most 2
    pseudo-hours, `TaskEstimator.cs:508-514`), large for thin tasks (Flare 1.4 h, Thyst 2.3 h) and cold starts. Test: a
    registration test pinning each reseeded rate within 2x of the documented median. Risk: none.
    **Implemented:** yes, see `ReseededFormulas.Tests.cs` (Flare 49/h, Thyst 39/h and the gem, foraging and flint seeds).

Needs a design decision or in-game capture:

(Items 13-15 are not implemented.)

13. **Mineshafts by key use.** Report keyless (Lapis) vs keyed runs separately, e.g. a variant that requires a consumed
    Umber/Tungsten/Skeleton key (`GemMiningTasks.cs:763-766`). Data supports it (keys -0.8/h each), but corpses are random
    per shaft, so it is a strategy split, not a location; decide whether it is a task or a breakdown line.
14. **Kuudra time between runs.** Tracked T5 time is in-instance only (17.7 chests per tracked hour = ~3.4 min/run).
    Attribute Forgotten Skull/queue gaps between consecutive runs of the same tier to that tier, or label the rate "per
    run-hour". Product decision.
15. **Galatea contest windows and Forest Essence.** A contest-active marker (scoreboard or chat) and the Tree Gift chat
    line ("+N Forest Essence") would allow an "Agatha contest foraging" variant and value Forest Essence. Needs an in-game
    capture of both lines first.

Not done / needs decision:
- Mineshafts by key use (item 13): task or breakdown line.
- Kuudra time between runs (item 14): tracked T5 time stays in-instance only.
- Galatea contest marker and Forest Essence capture (item 15): needs an in-game capture of both chat lines.
- Mining Fiesta counted while active: the loot is excluded year round (item 1); showing a "during Fiesta" bonus needs the mayor in the fold path.
- Sack redelivery double booking at `CollectionListener.cs:402` (unproven; `SackLedger.Apply` returns false and the caller books anyway): needs a log audit against the cactus/carrot compacted volumes.
- The Flawed Ruby seed (80k/h) may be inflated: 80,000 Flawed Rubies per hour is not verified against the live rate.
- The player stat rare pool (`TaskEstimator` per player rows) is not filtered for foreign tags, only the shared aggregate is.

Not recommended:
- **Crop `TaskDataResets` at the 2026-11-17 nerf**: rows expire after 14 days, so the oldest row in use is from
  2026-11-24, and values use live bazaar prices. A reset would change nothing.
- **NPC price floor** (`PriceMerge.cs:23-33`): the gaps it closes are tiny (Diamond 5 vs NPC 8, Mangrove log 10 vs 14,
  Helix log 14 vs 20 on raw items only, <1% of any task).

Audit (not a task change): sack redelivery at `CollectionListener.cs:402` (books items when `SackLedger.Apply` returns
false) against the cactus/carrot compacted volumes (~7M cactus/h implied).

## Sources

- Live data: `https://sky.coflnet.com/api/tasks`, `/api/tasks/<slug>` (2026-12-08), `/api/bazaar/<tag>/snapshot` and
  `/history`; Hypixel `https://api.hypixel.net/v2/resources/skyblock/election`.
- NEU repo `upstream/master` (e3038321d, 2026-11-27): items `FLEXBONE`, `GLOSSY_GEMSTONE`, `REFINED_MINERAL`, `MANGCORE`,
  `FIGSTONE`, `HELIXIS`, `ESSENCE_FOREST`, `SKYBLOCK_DESERT_WHISPERS`, `STARFALL`.
- Wiki: https://hypixelskyblock.minecraft.wiki/w/Fig_Log, /w/Helix_Log, /w/Galatea, /w/Moonglade_Marsh#Fishing_Mechanics,
  /w/Glacite_Mineshafts, /w/Frozen_Corpses, /w/Gemstone, /w/End_Stone, /w/Ender_Node, /w/Kuudra, /w/Fishing_Festival,
  /w/Spooky_Festival, /w/Fishing_Hotspots, /w/Treasure_Hoarder, /w/Flare, /w/Thyst;
  0.27.3 notes: https://hypixel.net/threads/hypixel-skyblock-0-27-3-magic-find-rework-accessory-bag-revamp-and-more.6169127/
- Creator claims (from the two research dossiers; video IDs were not part of the condensed dossier handed to this audit):
  Candypat, MashClash, Xentyl (Aug 2026), IWasChosen, Zrkzes (Jan 2026), sevyie, offset (2026-11-30), Sweet Bootieee,
  Udex2, Jules, Nitroze, Charminizer, Fear5s.
- Blaze finding (coordinator): pooled 37M vs per-player median ~17.9M/h; 0.27.3 Magic Find acts like Fortune on 100% drops.
