# Guided profit optimization (prem+): gap breakdown, plug-in interface, work packages

Approved 2026-12-05. This is the working plan for the feature: update it when a work package lands, a
decision changes, or the code turns out to differ from what is written here. How the repositories involved
fit together is in [repo-map.md](repo-map.md).

## Status

| WP | State | Notes |
|---|---|---|
| 0 State write guard | pushed 2026-12-05 (75c69bb), observe mode | Runs with `StateWriteGuard:Enforce=false`: updates apply as before and would-be diverts are counted in `sky_playerstate_guard_would_divert{kind}`. Enforce after SkyApi ca562fc is live and the metric is checked. Ordering guard (27c350f): `ReceivedAtGuard` drops inventory views older than the last applied one per key, needed because SkyApi's delayed publish (up to 5 s waiting for the user id) can reorder uploads before Kafka. `StateWriteGuard.Decide`; updates without `UserId` for a claimed player go to a per-name throw-away state (idle 5 min, cap 200) where only an allowlist of handlers runs (fail-closed); only `Achievement` is trusted without `UserId`; failed first load no longer leaves an empty state; claim re-read once after a partition revoke. SkyApi retries the account lookup before publishing an inventory without `UserId` (separate change) |
| 1 Core | pushed 2026-12-05 (75c69bb), client 0.26.0 published | Beyond the interface above: `Recommendation.Affordable`, `RecommendationPlan.ActiveTaskAlternatives`, `DataState` "undated" (input without timestamp: Kat, forge, composter, purse), `FocusSnapshot.Status` ok/done/idle/unavailable; preference PUT body `{ disabled, snoozeMinutes }` (1 min–90 d), item ids `kind:...` ≤ 128 chars; focus GET bounded (since WP3: no plan wait, see decision 8); Kat/forge/composter have no one-cycle profit yet (WP12) |
| 2 Guide display | pushed 2026-12-06, opt-in | SkyModCommands 993c9c46, BFF 9bf4f73 + e02c623 (pin), mod 05ce619 (`parts`, block position). **Opt-in for the first rollout (user decision 2026-12-06):** the advisor runs only for users who ran `/cofl op` (alias of `/cofl optimize`); `/cofl op off` opts out. The choice is stored as `Advisor` (Unset/On/Off) in the per-user `guideSlot` setting next to the remembered source. `GuideGate.DefaultOn` (false) is the one-line switch to "on by default for prem+, opt out with `/cofl op off`" once the user has verified it in game. Users who never opted in get the goal display unchanged, no SkyUserState calls, no settings writes, one cached settings read per login (eligible sessions only, backoff 1–30 min on failure). `GuideSlot` arbiter (goal display intercepted in `ModUserMessageHandler`; switches to goals only after `/cofl goal add`/bazaar creates one; returns to the advisor when a walked goal ends; advisor content expires after 15 min without a snapshot), renderer (five lines, Now line runs the step's command such as `/warp garden`, server clicks only single-line `/…` ≤ 256 chars), `GuideRefresher` (activity pull debounced 45 s, backoff 10 s–5 min). Reads and writes need a verified MC account |
| 3 Push updates | merged (29e2d4b, BFF c9295a8, SkyModCommands 96f6293c) | **Turns on with the deploy:** talos already sets `EVENTS_REDIS_HOST=sky-event-broker-redis` for sky-player-state (`global.envVars`); without the variable the push is off and logs that once. It needs the fleet NetworkPolicy allow rule sky-player-state → sky-event-broker-redis:6379 (Coflnet/fleet 9e8a623b, applied on talos-eu 2026-12-06); without it, publishes time out after 1 s and a circuit breaker pauses them (30 s doubling to 5 min, one warning per pause). **Rollout order:** fleet policy, then the BFF commit, then the `SHARED_GOALS_REVISION` bump in the SkyModCommands Dockerfile, then SkyUserState and SkyModCommands. SkyUserState: `FocusPushService` (400 ms debounce per player, one global pending map, evaluation on a copy taken under the per-player lock, only for sessions whose focus was read within 15 min; "no session" cached 60 s and checked once per run; a failed or slow (1 s) session check on the state Redis counts as inactive for 60 s and logs once per failure streak; 0 receivers counts as inactive; push runs may use preferences read in the last 5 s, dropped by this pod's writes, while every REST request reads the store), `RecommendationFocusService.Republish` (re-evaluates against the stored snapshot, publishes only when pinned/status/focus changed), `StateObject.AppliedAt` (MessagePack key 20, strictly increasing) so a lagging mirror on another pod never overwrites a newer stored snapshot (Lua stamp, 2 min preference), `{"kind":"focusChanged","minecraftUuid":"<32 hex>","revision":N}` on `mod:user:{userId}`, mirrored in `Push/ModUserChannelContract.cs` with a contract test. Step detection: opening "The Forge", "Pet Sitter" (or Kat's chat line) or "Composter" marks the travel and open steps done (`RecentMenu`); a newer tab-list reading of the same island keeps the scoreboard zone. SkyModCommands: `focusChanged` → `GuideRefresher.OnPush` (bypasses the 45 s debounce, ignores the shown revision, respects the backoff, bursts coalesce into one follow-up, only for active advisor sessions). BFF: `ModUserChannel.FocusChangedKind`, `UserMessage.Revision`. Latency decision 8 implemented: `GetPlanWithin` never waits for the full build. With a plan of the same profile at most 10 min old it answers stale-while-revalidate: checklist evaluated now, task-list sections and states from that plan, nothing pending, while the full build runs in the background. Only without one are the task-list providers `pending`, and `/cofl op` shows "Calculating more…" and sends the refined part when ready. A degraded context (preference outage, no state) is never cached, so its missing sections are `skipped`, not pending. The focus GET never waits; forge profile call capped at 2 s and cached 10 min per profile id (callers get a copy); fallback plans are only borrowed from the same profile |
| C Captures | minion samples captured 2026-12-07 | minion menu samples captured 2026-12-07 from the production MenuSample store (fixture `Mock/placedMinions.json`); composter, bank, bazaar orders and auction menus are also present there. The mod records armor stand clicks. [Fabric PR 121](https://github.com/Coflnet/SkyblockMod/pull/121) also refreshes storage on collection and close. Live position upload verification remains open. |
| 8a Minion tracking | pushed 2026-12-07 (d291081) | `PlacedMinionListener` records every placed-minion menu of any non-anonymous state (after the WP0 guard), also for players who never used the advisor (recognised by structure: `*_GENERATOR_n` in slot 4 plus "Collect All"/"Pickup Minion" in the 90-slot view); skipped for anonymous state, alpha network and unknown profile. Table `placed_minions` (partition `profile_id`, clustering `minion_key`), TTL 180 days (players regularly go that long between collecting, across mayor terms), created lazily and retried, LocalQuorum, deleted per profile (listed and current) by `PlayerDataDeletionService`. Each write is one single-partition batch with `USING TIMESTAMP` = `SeenAt` (an older view never wins). Key `x,y,z`; without a position (mod release not out yet) `sig:<tag>\|<sorted upgrades>\|<shipping>` (no fuel), so identical minions share one row (accepted); a positioned observation deletes all `sig:` rows of its generator. Implemented with the driver's LINQ mapping (`Table<MinionRow>`, unlogged `Batch`, `SetTTL`, `SetTimestamp`, clustering range `CompareTo` delete); no hand-written CQL. **Rows can linger up to 180 days after a pickup or an upgrade/hopper change: 8b must act on recently seen rows only (`SeenAt`).** The listener also sets `ExtractedInfo.MinionsSeenAt[profileId]` (MessagePack key 89, last menu time per profile); `MinionProvider` emits `minion_scan` "Open your minions" while that map has no entry for the current profile, with zero table reads. |
| 8b Minion advice | pushed 2026-12-07 (77c42c3), client 0.30.0; mod 44b2fa96; item exp on (fleet b6eee154, k8s 2f99b5be9) | Built: `PlacedMinionCache` (per profile, keyed by `MinionsSeenAt`, single flight, 20 s re-read throttle, 60 s failure cache, 6 h idle expiry / 20k cap), `MinionCollectProvider` (`minion_collect`; zero store reads while hidden/snoozed or without a recent menu), fill model with compactor residue and Derpy 2x, `DerpySchedule` (stale-while-revalidate, election lag), claim planners. Modes: A normal ("Collect N minions", action `until_derpy`), B waiting for Derpy (marker item pref `minion_collect:until_derpy`, SnoozedUntil = term start; only overflowing stacks, action `resume_collect`), C Derpy in office (collect all, pet step first, pet exp measured 1/3 share for non-matching pets). `Recommendation.Actions` + `RecommendationPreferenceUpdate.Until = "derpy"` (400 invalid, 409 when no term scheduled). Rows older than 7 days are never acted on (a "Open your minions again" scan instead), `minion_collect:pos:x,y,z` item prefs forget a minion. Decisions: no assumed claims (the mod re-uploads on every change, claims are detected from fresh rows); hopper minions skipped in modes A/B; capacity reduced conservatively for compactor residue; `PetLevelingSource` and `MinionExperience` (item exp from `IHypixelItemStore`, warm-up with retry) feed the pet step. **Minion count**: tab widget "Minions: placed/max" is stored per profile (`ExtractedInfo.MinionCounts`, key 90) and drives `minion_place` (state only, housekeeping "N free minion slots", reading younger than 7 days). **Minion Chest**: the "Minion Chest" view is stored as row `chest:x,y,z` (capacity = non-filler container slots), attached to the one minion horizontally next to it (same Y, distance 1; ambiguous chests are counted as loose and ignored) and added to its capacity and stacks; own `SeenAt` per row, but occupancy is summed as of the minion view. Unverified: Derpy 2x/1.5x, compactor ratios, ballot lead 93 h, chest layouts and attachment rule. |
| 4 Composter | pushed 2026-12-07 | `ComposterListener` (`UpdateKind.INVENTORY`, skips alpha network, relies on the WP0 guard, `Optional`) parses the menus "Composter" and "Composter Upgrades" (`ComposterParser`, fixtures `Mock/composter.json`, `Mock/composterUpgrades.json` = real production samples, no names in them) into `ExtractedInfo.Composter`, claiming `ReceivedAtGuard.Composter`/`ComposterUpgrades` (so an older view never wins). New `Composter` fields (keys 9–12, copied by the `ExtractedInfo` copy constructor): `SeenAt`, `UpgradesSeenAt`, `MatterPerCompost`, `FuelPerCompost`; no new `ExtractedInfo` keys (91–92 stay free). **The menu has no production timer**: run time is derived (`ComposterOutlook`: 600 s / (1 + speed%) per compost, matter and fuel per compost read from the meters' "must have" lore). Stays in `PassiveSlotProvider` (partial file `PassiveSlotProvider.Composter.cs`, kind `composter` unchanged): never read or read before the first login = `composter:scan` (stale marked), matter/fuel read but upgrades never = scan for the upgrades menu (no guessed time), else `composter:running` (DueAt = run-dry time, Doing step) or `composter:fill` (due; only the resource that ran out gets a step, bazaar clicks from `ComposterTask`; waiting compost step). Value = `ComposterTask` profit/h (null when unknown), `RunsAloneMinutes` = run time of a full composter. The run-dry time can be up to one cycle early (the meters already have the in-progress compost's cost taken off). `UpgradesSeenAt` is only set when the speed line was read (a missing speed is never treated as 0), and once set the upgrades menu is the only writer of the caps. A fill also adds a step for the other resource when it runs out within 2 composts after the first or is below 25% of its cap. A read time ahead of the clock is capped (`ReceivedAtGuard.BaseTime`); a reading without paid composts is never "running". No side tables. Open: sack contents ("In your sacks") are in the lore but unused; refill is due exactly at run-dry, there is no earlier "top up" **Correction (batch 2, staged 2026-12-07):** the "Collect Compost" lore does have a timer while running ("Next Compost: HH:MM:SS", `Mock/composterRunning.json`): parsed into `NextCompostAt` (key 0), first cycle taken from it; run dry = `NextCompostAt` + N × cycle (cost taken at start, UNVERIFIED: two reads one cycle apart settle it); "Compost Available: N" > 0 is its own `composter:collect` (value N × COMPOST price, null without one; lingers until the menu is read again). |
| 5 Bazaar slots | merged, limit and profile updates in this release | `BazaarListener` reads the Community Shop account limit (14, 21 or 28) and pending Bazaar Flipper tier. A pending upgrade suppresses the Elizabeth prompt. An idle account after a pending upgrade leaves the limit unknown until a tier reading confirms it. Assume 21 without a reading, or 28 when more than 21 orders are open. Only a confirmed limit of 14 enables the upgrade prompt. A profile change requires a new orders menu. SkyBazaar accepts inactive order IDs through `OrderBook/player/profiles` to preserve them without overwriting newer fills. Deploy SkyBazaar first. Older servers fall back to individual order registration for these views. Open orders = listed, not closed, and in the latest orders menu (stamped at or before `BazaarObservedAt`, any age), expired-flagged, with unclaimed fills, or younger than 7 days. A reading needs the orders MENU (`BazaarObservedAt`, within 3 days, after login); chat lines alone (`BazaarUpdatedAt`) never count, so no "free slots" claim comes from chat alone. Fewer than half used -> `bazaar_slots:fill` housekeeping item clicking `/cofl bz list` (top flips); value null (no price lookup). Sell-offer rule: inventory items (reading under 1 h old) whose tag is on the player's own SELL offers (open or recently closed; items only ever bought are not own goods), without an open sell offer (tag, or name for chat-placed orders) and without an open or unclaimed buy order, become "Place a sell offer for N× X" steps before the flip step; with half or more used they form `bazaar_slots:sell`. Without a booster cookie `/bz` clicks are dropped and steps say "at the Bazaar in the Hub". Sacks are not used (the ledger is a lower bound). No/old menu reading -> `bazaar_slots:scan` "Open your Bazaar orders" (also done by "Co-op Bazaar Orders"). Unverified whether expired orders keep their slot until claimed. |
| 6 Auction slots | pushed 2026-12-07 | `ManageAuctionsListener` (INVENTORY, skips alpha network and unknown profile, relies on the WP0 guard) counts the own auctions of the "Manage Auctions" menu per profile into `ExtractedInfo.AuctionSlots` (MessagePack key 95, `AuctionSlotsReading`: `Active`/`Sold`/`Expired`/`SeenAt`, `Ended` (key 4, ended with unknown outcome) and `Others` (key 5, auctions of other sellers, i.e. co-op members: counted as slots in use because the limit may be shared, never as something to claim); key 96 stays reserved), only moving forward in time. From the real samples (`Mock/manageAuctions.json`, names anonymised): items are in the chest part (view size minus 36), an own auction ends in "This is your own auction!", running ones show "Ends in:", sold ones "Sold for:" / "Status: Sold!"; buttons are tag-less items ("Go Back", "Sort", "Create Auction", "Claim All" / "Claim Your Listings Only" when something ended). Sold is told from "Sold for:" / "Status: Sold!" / "Buyer:" / "Bidder:"; "Status: Expired!" is expired (unverified wording); any other ended auction is `Ended` (outcome unknown, neutral "Claim N ended auctions"). With a known player name, an auction whose "Seller:" line names someone else is skipped (**unverified:** whether co-op members' auctions carry the own-auction marker; without a seller line they count). The wording "Status: Expired!" and the "Previous Page" button (a page with it is skipped) are **unverified**. **The slot limit is not in the menu:** `AuctionSlotsProvider.SlotLimit` = 14 is an unverified constant and never drops below the auctions seen (one sample shows 27 running); the list item says the limit is assumed. `AuctionSlotsProvider` (`auction_slots`, group Trading, state only): ended auctions to claim -> `auction_slots:claim` (collect, "Claim N sold auctions"); auctions in use (running plus ended and not yet claimed, they hold their slot) below half of the limit -> `auction_slots:list` (housekeeping, OnClick `/cofl craft`, then `/ah`; without a Booster Cookie `/ah` is replaced by "... at the Auction House in the Hub" and the item warps to the Hub); no reading, a reading from before the first login or older than 6 h -> `auction_slots:scan` (stale/missing). Ended auctions keeping their slot until claimed is an assumption. No value (null): slot usage has no coin figure. **Correction (batch 2):** limit = 14 + 3 per co-op member, shared by the co-op (as SkyModCommands `FullAfVersionAdapter`). Members from `CoopMembers` (Proxy client `/v2/skyblock/profile?profile=`, members without `deletion_notice`, cached 12 h per player+profile, loaded in the background, failures retried after 10 min; fleet 47c15e28 allows sky-player-state -> sky-proxy); unknown count = 1, or 2 when co-op auctions were seen. |
| 7 Bank | merged (e8a1298) | `BankListener`/`BankParser` read "Bank", "Personal Bank Account", "Co-op Bank Account", "Bank Deposit" (menu slots only) into `ExtractedInfo.Bank` (key 98, per profile; key 99 reserved): balance, limit, tranches with the effective rates from the "Information" lore (reproduces the menu's "Projected" line), interest share (a co-op member's personal account earns 20%, read from the Bank menu or inferred from "Go Back: To Bank"; a solo player's "Personal Bank Account" earns 100%), tier; field groups merged by their own seen-at. Payout = next SkyBlock season start (31 h grid, `SkyblockCalendar`); the hour-rounded countdown is informational. `BankProvider` (`bank`, group Coins): `bank:scan` (no/old > 36 h/pre-login/incomplete reading, click `/bank`), `bank:topup` housekeeping "Deposit X before interest" when the extra interest per payout is >= 50k (DueAt payout - 15 min), suppressed after a Deposit view until an account menu is read again (no chat parsing). Unverified: 50k threshold, offline profiles paid on next login. No account-upgrade hint (payback in years). |
| 11 Pet companion | merged (e8a1298) | `PetCompanionProvider` (`pet_companion`, NeedsTaskList) attaches a `companion` to each visible active-task candidate (`AttachTo = active_task:<name>`; the engine keeps only the chosen task's one, also after promoting an alternative). Exp type per task from `Breakdown.Category` plus a by-name table (`PetExpTypes`, pinned for every registered task). Best pet = `PetLevelingSource` flip of that exp type (rarity in the name, buy click `/cofl op buy TAG RARITY uuid`, value = sell after 3.5% fee - buy, low confidence); owned or held copies of that rarity below the target level -> "Hold/Keep your X" with no value; stale pet data ignored. No exp/h per task, so no coins/h. Skipped while `active_task` is hidden. |
| 12 Kat/forge polish | merged (e8a1298) | Forge menu per profile (`ExtractedInfo.ForgeSlots`, key 100) and Heart of the Mountain tier per profile (`HotmTiers`, key 101, max-keeping, `Exact` only when a locked tier is visible); slots = HotM tier from tier 2, max 7 (from the real menus). `forge:collect` (due since the first finished slot, RefreshAt next end), `forge:busy` (DueAt earliest end), fill uses the real free count; picks above an exact HotM tier are dropped, `hotm_tier` requirement on the item. `HotmTiers.Best` feeds TaskRequirement/StatScore; the legacy profile-wide tier is used only without per-profile readings. Kat chat end time from the message time, NRE fixes. Unverified: tiers 8-10 layout, in-use Pet Sitter menu. |
| 9 Garden visitors | merged (7072002) | `VisitorListener`/`VisitorParser` (INVENTORY, skips alpha network and unknown profile, `Optional`, relies on the WP0 guard) read a visitor's menu (title = visitor name; recognised by the "Accept Offer" + "Refuse Offer" items, not by title) and the "Visitor's Logbook" into `ExtractedInfo.Visitors` (key 102, per profile: `VisitorsReading` with one `VisitorOffer` per visitor name, `LogbookSeenAt`, `NextVisitorAt`, `VisitorIntervalSeconds`). Fixtures `Mock/visitorOffers.json` (14 real samples of Tom, Duncan, Fann, Moby, Old Shaman Nyko from the production MenuSample store, no player names) and `Mock/visitorLogbook.json`. **Confirmed by samples:** offer lore layout ("Items Required:" / "Rewards:" with "+N Copper", "+N Bits", Farming XP, Garden Experience, item lines with optional " xN", then "Click to give!" or "Missing items to accept!"), rarity as first lore line of the visitor's head item, logbook "Next Visitor: 2m 59s" and "New Visitors come every 8m 11s" (the interval varies: 15m and 8m 11s seen). **UNVERIFIED:** how long a waiting visitor stays (offers age out after 8 min, `VisitorParser.OfferLifetime`, and `RefreshAt` re-evaluates then; the chat line "OFFER ACCEPTED with <name> (<RARITY>)" drops the offer earlier, the "OFFER REFUSED" wording and the colour layout are UNVERIFIED and a non-matching line changes nothing; the garden tab-list "Visitors: (N)" widget was not used, no sample of it exists, because accepting/refusing leaves no view), the layout of an offer that asks for no item, other reward currencies, the item name -> price tag aliases in `VisitorValuation` (cocoa, nether wart, mushroom blocks, Tasty Cheese = CHEESE_FUEL), the per-offer minutes (0.3 to 0.8) and the warp time. `GardenVisitorsProvider` (`garden_visitors`, group Garden, state + the context prices only, no store read, no remote call): profit per offer = copper x `CopperValue.Current` + priceable item rewards - price of the requested items (`VisitorValuation`); a requested item without a price makes the profit null and the offer is never advised (not 0); unpriced rewards (Fine Flour has no price) are left out, so the profit is a lower bound and the confidence is low (also while `CopperValue` is its fallback). Accept item `garden_visitors:offers` (housekeeping, best offer first, losers listed as "Refuse X", value = sum of the accepted profits; only losers = a refuse item with a null profit); OnClick `/warp garden` while not there; duration = offers x 0.3 to 0.8 min plus the warp. No fresh offer (none read, older than 20 min, from before the first login) = `garden_visitors:scan`, held back (`DueAt`) until the logbook's next arrival while that lies ahead. **Prices:** items still to buy (menu says "Missing items") cost the bazaar instant-buy price (`RecommendationContext.BuyPrices`, built in `TaskPriceService.Build` from the same bazaar list, 0 = no buy offer = no price), items in hand cost the market price given up; reward items are netted by the sell fee. An offer is only refused when every reward is priced and the loss exceeds max(5k, 10% of its copper value). `NextVisitorAt` is an upper bound (harvesting shortens it). The scan only shows for players with a visitor menu or logbook read for the profile, or currently on the Garden island. Open: the waiting queue is not visible without opening each visitor. |
| 8d Guided minion scan | merged (cb05fdf, SkyModCommands 469e3ced) | Progress scan: `ExtractedInfo.MinionScans` (key 104, per profile `MinionScanPass`: distinct opened row keys, last open time, `Refresh`, `Finished`), updated by `PlacedMinionListener` through `MinionScans` (no table read). A pass starts with the first minion menu while the profile has no rows or rows older than 7 days (`Refresh`: rows between 7 and 180 days old), counts distinct keys (a Minion Chest view only keeps it alive), and ends when n reaches the tab count's placed value (`MinionCounts`, only a reading under 7 days old; also checked when a newer reading arrives, so a later change of the count never revives it), or after 10 min without a new menu (positionless identical minions share a row, so such a pass can stay below m). `minion_scan` (first scan) and `minion_collect:refresh` (rows older than 7 days) put n/m in `GuideStep.Done/Total` of their step and keep Title, Summary and step text free of numbers; the focus hash already hashes step status, Done and Total, so `Republish` pushes every progress change (tested at hash level). While a pass is open `minion_collect` gives no advice (a first scan: nothing; a refresh: the refresh scan) so the focus stays on the scan. SkyModCommands: the Now line shows "(n/m)", and "(n opened)" for a scan without a known total (`GuideDisplayRenderer.Progress`). **Highlight:** `Recommendation.Positions` (`GuidePosition` x,y,z, Client 0.31.0) is filled by `MinionScanPositions` for `minion_scan` and `minion_collect:refresh` only while a pass is open: rows of the current profile with a block position, not a chest, from the last scan's batch only (seen within 7 days before the pass's `PreviousSeenAt`, stored in the pass, key 5; a first scan has no batch and lists nothing; older rows are ghosts of picked-up minions), not forgotten by the player (`minion_collect:pos:` item preference), not opened in the current pass, ordered by position, capped at 30, from `IPlacedMinionCache` (so the only table read in these two providers, cached per profile and stamp; none when the kind is hidden or no pass is open; a failed read gives no positions). Positive island gating (here, SkyModCommands has no location): only with a fresh scoreboard zone "Your Island"; an unknown or stale location, another island and a friend's island (same tab island, other zone) list nothing. A pass whose idle end hit before it finished is resumed (keys kept) by the next minion menu only with a known total above the keys opened and within 24 h of its start (`ResumeWindow`); without a total it ends for good at the idle timeout; the tab count is only a total when its reading is not older than 5 minutes before the pass start, else the display shows "(n opened)". `Positions` is part of the focus hash, so a change is pushed. SkyModCommands `GuideHighlights` (called from `GuideRefresher.Apply`) sends `highlightBlocks` while the advisor is the shown source and the focus is a scan, resends only when positions or revision change, and sends the empty list only after it sent minion positions (item-search highlights stay). `ScanPositionsAdapter` reads `Positions` by reflection until SkyModCommands references the published client 0.31.0 (then use `focus.Positions`). Limits: a source switch to the goal guide clears on the next refresh (activity, at most every 45 s), not at once; the mod keeps drawing a list until replaced or the island changes. |
| 8c Minion setup | merged (22d0403, SkyApi 1880c13), placement ranking and next-tier advice in this release, Api.Client 0.10.0 published, `ApiMinionSetupEvaluator` wired (`API_BASE_URL`, already set globally in production) | **SkyApi** `POST /api/minions/evaluate` (`MinionController.Evaluate`, `Services/MinionSetupEvaluator.cs`, data in `MinionSetupData.cs`, validation `MinionSetupValidator`, prices through the shared `MinionMarketService`, 60 s snapshot, single flight): per setup (generator tag, tier, fuel, upgrades, shipping) the coins/hour at an assumed collect interval (`awayHours`, default 12) and the single changes that raise it (fuel, upgrade into a free slot or replacing the weakest worn one, hopper) plus up to 3 other minion types at the same tier, each with item/craft cost, gain and payback; at most 64 setups, 400 on bad input, `NoStore`. Reuses `MinionCalculator`; time-limited fuels count only `duration / awayHours` of the time and cost one item per `max(duration, awayHours)`; a worn compactor is included in the estimate (a block is the sum of its parts, nine times the npc price when the raw item has no price; the Super Compactor sells the enchanted forms at market); Diamond Spreading works in any minion (0.1 per harvest, UNVERIFIED, diamond at its npc price when unlisted); Solar Panel, Flycatcher and Berberis are understood but never suggested; Inferno fuels are not modelled (reported in `unknownItems`); a minion wearing a Soulflow engine gets no figure and no advice (`unreliableFigure`); unknown, inapplicable or Soulflow upgrades are never replaced, Slayer minions are never offered as replacements; market snapshot keeps serving for up to 10 min when the bazaar fails (503 beyond that, failure cached 10 s, bounded wait). Client `VERSION` 0.9.0 in `SkyApi/Client/generate.sh`. **SkyUserState**: `MinionSetupProvider` (`minion_setup`, group Minions, type investment; per minion only its best change, equal changes (same kind and item) on several minions are one item with summed cost and gain, the swapped-out item is named in the steps; advised when the gain is at least 500 coins/h and the payback at most 14 days (UNVERIFIED tuning values); recurring fuel has no one-off cost (`UpfrontCost` 0, so the investment order treats it as free) and no payback (null, never 0); max 5 items, ranked by net gain in coins/h (the payback cap only filters); minions forgotten through `minion_collect:pos:` are skipped; rows older than 7 days are not sent), `MinionSetupCache` (stale-while-revalidate, `Get` never waits for the remote call: per profile and per query (exact setup), a changed minion has no estimate until the background refresh of the missing/expired queries returns, unchanged ones keep their last estimate even when expired and after a failed refresh; single flight, at most one call per 2 min and profile, 2 min failure cache, 3 s call timeout, 6 h idle expiry / 20k cap, only each minion's best passing change and replacement are kept; the first evaluation after a change therefore shows no advice; zero reads and zero calls while the kind is hidden, snoozed or disabled or when the minions were not seen for 7 days), `IMinionSetupEvaluator` implemented by `ApiMinionSetupEvaluator` on the generated `IMinionApiAsync` (any error, 503 included, is null, which the cache treats as a failed refresh). No new `ExtractedInfo` field. Effect numbers (fuel/upgrade boosts, durations, compactor ratios, Diamond Spreading 0.1 per harvest, Flycatcher understood but not suggested, generator tag aliases) are UNVERIFIED except the Enchanted Lava Bucket +25 %; replacement ignores the resale value of the old minion and the recipe cost of unpriced ingredients (flagged as a floor). `minion_place` uses the cached coins ranking with a 12 h collection interval, no compaction and half the purse rounded down to two significant digits (5M when unknown). Exclude Slayer minions as for setup replacements. Unpriced ingredients make cost a lower bound. Keep `/cofl minion` available when rankings are missing. |
| 10 Greenhouse | merged (9da9cc0) | `GreenhouseListener`/`GreenhouseParser` (INVENTORY, skips alpha network and unknown profile, relies on the WP0 guard, `Optional`) read two menus into `ExtractedInfo.Greenhouse` (MessagePack key 109, per profile, only after a signal; key 110 stays reserved): **"Crop Diagnostics"** (Plant Diagnostics Tool, exists only with a Greenhouse): cycle = (Age + Next Stage) / Stage from the "Growth Stage" item, taken only when "Growth Status" says Growing and the result is between 1 h 45 m and 4 h 5 m. The model counts stages from 1 at planting (UNVERIFIED; a plant shows "Stage: 1/6" at an age of 2 minutes, and a stage 0 start would give the Soggybud sample 1 h 27 m, below the floor). **"(n/2) All Mutations"**: every mutation's lore ends in ANALYZED, DISCOVERED or UNKNOWN; discovered and analyzed ones join `KnownMutations` (matched by item tag, name as fallback; only grows, the two pages add up). Not read: Carpenter (visitor offer only), Crop Guide (base drops, the data file has them, they match), Crop Analyzer (totals; its Mass Analyze lore shows more copper per mutation than the wiki table, so copper stays UNVERIFIED). Fixtures `Mock/greenhouseCropDiagnostics.json`, `greenhouseAllMutations1.json`, `greenhouseAllMutations2.json` (real samples, no names). Data file `Services/Greenhouse/greenhouse-mutations.json` (embedded, `GreenhouseCatalog`): 40 mutations with rarity, surfaces, stages, size, recipe, drops, copper, spawn chance and the base crops with NPC price and enchanted tag; stages, size, recipe and drops come from the in-game All Mutations lore of 2026-12-07 (post 2026-10-06), rarity and copper from the wiki mirror of the same day; **Greenhouse balance changes often** (2026-08-20, 2026-10-06, 2026-11-17), re-sample the menus when it does. `GreenhouseProvider` (`greenhouse`, group Garden, state only, **no scan**: nothing without a signal or with a signal from before the first login) emits the top 3 mutations as **investments** (`greenhouse:grow:<TAG>`, in `plan.Investments` sorted by payback, shown in the `/cofl op` detail view, never the focus): rate per plant slot and hour = harvest value / ((stages to harvest + 1 / spawn chance) x cycle) / size^2, cycle measured else 4 h ("the default" in the text), cost = mutation parents (`plants` per multi-slot parent, UNVERIFIED) and bought ingredients such as Fermento at the instant-buy price (grown base crops, Fire, Dead Plant and surfaces are free), payback = cost / rate, null at cost 0. Items under 1,000 coins per day per slot (`MinCoinsPerDay`, UNVERIFIED) and everything while the buy prices are missing are left out. The items carry no `RateBasis`, so the mod shows the payback instead of "+X/h · passive". The greenhouse items rely on the investment order of WP14's `SortInvestments` (payback, unknown last, then gain); `RecommendationPlanBuilder` is not changed here. Candidates: advisable mutations whose parents are base crops or known mutations (all of them while the list was never read, and the summary says so); Jerryflower, Shellfruit and Godseed are never advised (`advise` false). Harvest value = mutation item + drops: a crop piece is worth max(NPC price from the Hypixel items API (`npc_sell_price`, lastUpdated 2026-12-02), enchanted item price / 160, tags verified against NEU) in double (raw crops have no real bazaar market and the price lists are whole coins); the mutation item is the better of a sell offer (instant-buy price x (1 - bazaar tax) while buy/sell <= 3, else the instant-sell price) and, only with a derived `CopperValue`, copper x (coins per copper - 2,000 fee) ("analyzed for copper"). Low confidence, basis formula; a mutation with an unpriced item or parent is left out, nothing priced = no advice. **UNVERIFIED:** spawn chances (weights, no competing mutation), the NPC prices (`plants`), water, decay, Farming Fortune and effects on the drops, the 5 to 15 min active time, the 2,000 coins per copper fee, the Moonflower bazaar tag. No `/copper` flip or "discovered crops" source exists in SkyUserState and SkyBazaarFlipper has no client referenced here, so nothing is called; the discovered list is the All Mutations menu |
| 14 Upgrade payback | merged (d5e7469, 6cb03f2), pricing updates in this release | Two `investment` kinds, both `NeedsTaskList` (full build only, cached with the plan, each its own provider so one failing source does not hide the other), group Upgrades, ranked in `RecommendationPlan.Investments` by payback (`RecommendationPlanBuilder.SortInvestments`: free with a gain first, then calendar payback (`PaybackDays`, or `PaybackHours / 24` for wall-hour items; an active-hour item without `PaybackDays` is unknown), unknown last, then gain, then id; a quick plan keeps its fresh non-task-list investments and borrows only the task-list kinds from the last full plan, then re-sorts). **Targets** (`UpgradeTargets`): only the current task (classifier, activity within 24 h, after the first login) and the best visible active-task candidate, at most 2, each needing a positive `ServerEstimates` rate; at most 3 options per task and kind (plus the mining breakpoint, which has its own place), 6 per kind. **Current stats** (`CurrentStatResolver`, state only): tab Stats widget while doing exactly that task (≤ 30 min) when it shows the model's primary stats, else `BaseStats` of the current profile (≤ 14 d) plus the current gear's lore stats with the task's best tool (`GearBaseStats.Effective`), only with complete gear (armor and tool known, no pet or equipment dropped as too old: the base has their lore taken off); never `PlayerStats` (max-merged). Absent = unknown, never 0. **`upgrade_stat`** (`GearSetupInvestmentSource`, basis `model:<kind>`): fortune/mining/fishing models only; delta = personal rate × (RawMultiplier(player revenue shares, Factors(after), Factors(now)) − 1), stat caps on both sides, clamped to the profile's MaxMultiplier (then low confidence). Setups the player does not fully own (ownership incl. `GearOwnership` ladders and groups; storage unreadable → low confidence), skipped when a missing piece is untradeable: their totals replace only the stats the player's reading has. Mining also gets the next speed breakpoint ("+N speed is worth X/h", no item, no cost); a speed gain between breakpoints is exactly 0. Missing primary stat → one `upgrade_stat:scan` (`/stats`), never a guess. Revenue shares from the player's `TaskEstimate.Drops` (personal when the estimate is). **`upgrade_modifier`** (`ModifierInvestmentSource`, basis `measured-effect`): the hourly `GearModifierEffects` of the task matched against the player's current change-key parts (`GearChangeKeys.PartsOf`/`IsKnown`), forward or inverted (1/ratio), improvements and additions only (a part removed with a swapped piece is allowed, a removal on its own is not); delta = personal rate × (ratio − 1). Cost: enchant book of the target level, part tag, applied item × added count, unowned swapped pieces; gem slots, reforge stones and pet variants. Pet changes spanning multiple levels show the observed group effect without a purchase quote or payback. Unknown removal, unlocking or application fees leave total cost unknown. **Payback** (`PaybackCalculator`, shared): hours = (cost − resale)/gain in ACTIVE hours of the task, null for unknown cost or a gain ≤ 0; `ValueEstimate.PaybackDays` (new) = hours ÷ active hours per week × 7, the weekly hours from the decayed `PersonalTrackedMinutes` (× ln 2 / 60, steady state of the 7-day half-life). Gear setups use matching buy and resale quotes for missing items. An authenticated storage upload saves to its profile partition only when the profile line captured by Fabric matches the selected profile. Older unscoped storage remains available to /search and /networth. Reopen storage to confirm ownership for advice. Incomplete history leaves full payback available when purchase prices are known. Unaffordable items are marked (`Affordable` false). No new state fields (keys 107/108 unused). `InvestmentOption.Cost` is now `double?`. UNVERIFIED: applied-item tags (`ModifierCost.AppliedItems`), enchant book tag per level, that a setup's researched totals are what the player would reach, `/stats` opening Stats & Equipment. |
| 13 Requirement data | merged (40c913f) | Kinds `collection_tier` (key = collection tag, optional `TargetAmount` for the item deficit), `garden_level` and `item_owned` in `RequirementEvaluator`; unmet requirements carry `Deficit` + `DeficitUnit` ("skill xp", "items", "garden xp"), also `skill_level` when the XP is known. `PlayerProfileSnapshot` now keeps `SkillXp` (every `SKILL_*`), `CollectionTiers` (from `unlocked_coll_tiers`), `CollectionAmounts` and `GardenExperience`; all but the Garden come from the member JSON the snapshot already downloads (no extra call, cached 10 min with the snapshot). Garden XP is not in the member JSON: SkyPlayerInfo got `GET api/profile/{userId}/{profileId}/data/garden` and a `Client/` + Package workflow (`Coflnet.Sky.PlayerInfo.Client` 0.1.0). SkyUserState now reads Garden XP through a Refit-generated client for the verified SkyProfiles route. Garden and member reads run together and share a cache keyed by player and profile. Timeout or absent XP leaves Garden level unknown. `item_owned` uses the owned tag set (inventory, storage, worn gear, pets; not wardrobe or accessory bag). Tasks gated: Pest and the pest-capture hunting task need `garden_level` 5. Skill XP lives in the snapshot, not in `ExtractedInfo` (keys 105/106 stay unused). |
| 15 Unlock payback | merged (2f859bc) | The full plan compares progression-locked tasks against the best available active task, and shows the remaining requirements, estimated grind, missing gear, hourly gain and hours to recover the investment. |
| 16 SkyApi | in this release | `/advisor` on the website uses the generated Orval client. SkyApi requires a signed site session and Premium+, resolves the verified UUID, and serves the plan, kinds and preferences with no-store. A write must match the account shown. UUID reads report pending task providers while a cached fallback is displayed. |

## Minion coverage and discovery, 2026-12-12

The shared catalog covers 68 families including legacy Fishing. New placements exclude legacy Fishing. Sven has recipe data but no verified production rates. Missing tier stats, prices and yields stay unknown. A tier upgrade charges only its own materials and keeps the existing setup.

Open a family’s Minion Recipes menu for base action time and storage, click the tier for the full crafting grid, and open a placed minion for its setup-dependent Next Tier preview. The separate Minion Chest contributes storage only. PlayerState joins those observations at `GET /MenuSample/minion?tag=COPPER_GENERATOR_2`. It allows up to 1,000 additional sample names for known minion families, including new generators from the Hypixel item catalog. Inventory shortfalls are never treated as total costs. Missing or conflicting base stats and bills remain null. Verify new observations against an independent source before updating both copies of `minion_data.json`.

## Context

Players get separate tools today (`/cofl task`, `forge`, `bz`, `minion`, `copper`, ...) but nothing tells one
player what to do next across all of them. This feature adds a recommendation engine that checks the passive
income slots first (bazaar, auction house, Kat, forge, composter, minions, garden, bank), then recommends an
active task with a matching pet to level, and in stage 2 recommends upgrades and unlocks with a payback time.
The user stays in control: every kind of recommendation can be snoozed or disabled. It is shown through the
mod first and through SkyApi later.

Most calculations exist. What is missing is the engine that combines them, user preferences, several pieces
of player state, and a per-player payback model. The first target is the whole path working end to end with
what already exists; each gap is then one independent work package.

## Decisions

1. **The engine lives in SkyUserState**, next to the task system, because both the mod and SkyApi must get
   the same answer and it already holds the player state.
2. **Preferences are stored in SkyUserState in their own Cassandra table**, keyed by player uuid, not per
   profile. Writing them into the state blob over REST is unsafe: the live copy sits in another pod and
   overwrites it on its next save (the reason `TaskClaimListener` goes through Kafka).
3. **The default in-mod surface is the info display, not chat.** It shares HUD slot 3 with the goal guide,
   shows one focused item at a time, and updates as the player progresses (see "In-mod surface"). No chat
   reminders are built: an item that becomes due appears in the display's queue. `/cofl optimize` in chat
   stays as the detail view and as the fallback for mod versions without the display.
4. **Stage 2 does not use "personal rate × gear-score curve".** That curve is linear per stat and compares
   different players. The existing mechanistic rate models are used instead (see Stage 2).
5. **Placed-minion profit is evaluated by a new batch endpoint in SkyApi** (`MinionCalculator` lives in
   SkyBackendForFrontend, which SkyUserState cannot reference without depending on its own client).
6. **Command name `/cofl optimize`, alias `/cofl op`** (the user's choice: a hint that it is "overpowered").
7. **Player state is only written by a logged-in sender, or for a player nobody has logged in for yet.**
   Enforced once in the update pipeline, not per listener (see "State write guard"). This comes first,
   because recommendations built on state an anonymous session can overwrite are not trustworthy.
8. **Commands answer in under 1 s with actionable first steps; refinement runs in the background; the focus
   stays stable** (user decision 2026-12-06). `/cofl op` and the focus GET never wait for the full plan
   (~1,700 task estimates, active task, investments, slow profile calls): they answer from the focus scope
   (live step status) and the cheap checklist (Kat, forge, composter), and the plan marks the task-list
   providers `pending`. The expensive parts run in the engine's background build; the chat view says
   "Calculating more…" and sends them once ready, the HUD follows on its own. Refined results may change
   "Next task" and the plan view but never swap the current focus: it changes only when it is finished,
   skipped, snoozed, picked away, or becomes impossible or invalid.

## State write guard (WP0)

Today "anonymous" in SkyUserState only means "no player name" (`StateObject.IsAnonymous`,
`PlayerStateBackgroundService.StateKey`). An update that names a player but carries no `UserId` (a mod
session that is not logged in) is applied to that player's real state. That is the reported override.

- `StateObject` gets `AuthenticatedSince` (new key 18, in the copy constructor): set by the first update that
  carries a `UserId`.
- One check in `PlayerStateBackgroundService.Update`, before any handler runs: an update without `UserId`
  for a state that has `AuthenticatedSince` set is re-keyed to the anonymous state, which is never persisted.
  Community sampling (menu samples, NPC costs) keeps working; the player's state is untouched.
- An update without `UserId` for a state that was never authenticated is applied as before (rule b).
- The engine exposes `AuthenticatedSince` in the context; a provider treats input seen before it as stale and
  emits a scan, so anything written anonymously before the first login cannot drive a recommendation.
- Preference and focus writes from the mod are only sent for sessions with a verified Minecraft account
  (`SessionInfo.VerifiedMc`), since they are keyed by player.
- Regression test: an anonymous update after a logged-in one leaves the state unchanged; an anonymous update
  on a never-authenticated state still applies.
- Logged-in senders that didn't verify the account (`Services/VerifiedSenderCheck.cs`): being logged in doesn't
  prove owning the claimed player. Senders McConnect confirmed are stored on the state
  (`StateObject.VerifiedUserIds`, user id -> confirmed at, MessagePack key 21, `[JsonIgnore]`), so the owner's
  updates need no lookup. An unknown sender (or one confirmed more than a day ago) is looked up: the account's
  uuid (`McInfo.Uuid`, else the name lookup `ProfileAndNameUpdate` uses) via `connect/minecraft/{uuid}`; nobody
  verified it -> `Unclaimed`, applies as before; the sender is the named owner -> `Verified`; otherwise the sender's
  own links (`connect/user/{id}`, several emails can verify one account) decide `Verified`/`NotVerified`.
  `NotVerified` and `Unknown` (lookup failed for a sender not stored) are diverted like anonymous updates.
  Lookups time out after 3 s and never throw, a stored sender keeps writing while McConnect is down.
  No `UpdateMessage` change is needed, the uuid is never taken from the message (it is as self declared as the name).
- **Observe or enforce: `StateWriteGuard:VerifiedSenders`** (bool, default `false`, env
  `StateWriteGuard__VerifiedSenders`). Needs `MCCONNECT_BASE_URL`, without it the check is not registered and
  enabling the flag fails at startup. Off still checks and stores confirmed senders (so owners are known when it is
  switched on) and counts would-be diverts in `sky_playerstate_sender_would_divert{kind,reason}`; lookup results
  in `sky_playerstate_sender_check{result}`. Known limit: a name that changed hands keeps the old `McInfo.Uuid`,
  the new holder is diverted.

- **Observe or enforce: `StateWriteGuard:Enforce`** (bool, default `false`, read from `IConfiguration`, so the
  env var `StateWriteGuard__Enforce` works). Observe mode (default) runs the same decision but applies every
  update as before the guard existed and counts what it would have diverted in
  `sky_playerstate_guard_would_divert{kind}`. `AuthenticatedSince` is stamped from updates with a `UserId` in
  both modes, so claims are not lost when enforcement is switched on. The post-rebalance claim re-read
  (`RefreshClaimIfStale`) runs only when enforcing, and there it fails open: a failing read is logged and the
  state is treated as not claimed. In enforce mode diverted updates are counted in
  `sky_playerstate_diverted_updates{kind}`.
- **Why observe is the default:** the deployed SkyApi often publishes logged-in users' inventory updates
  without `UserId` (settings lookup timeouts), so enforcing now would drop real data.
- **Rollout order:** (1) ship the SkyApi user-id fix, (2) deploy this with observe mode and watch
  `sky_playerstate_guard_would_divert` until it only shows forged or unlogged traffic, (3) set
  `StateWriteGuard:Enforce=true`.
- **Handlers that still run on diverted updates** (`StateWriteGuard.DivertedHandlers`): `ItemIdAssignUpdate`,
  `MenuSamplerListener`, `ShensListener`, `MayorAuraListener`, `PlayerElectionListener` and, added after
  checking that none writes player state: `BitListener` (bit shop prices keyed by item tag),
  `MythologicalRitualListener` (ritual item tags, global; the player name it records is "unknown" on the
  throwaway state) and `AhBrowserListener` (name cache warming and auction wipe reports, global data).
- `AuthenticatedSince` is `[JsonIgnore]` so it stays out of the full-state REST response; Redis mirror and
  Cassandra snapshot use MessagePack only.

## What exists and what is missing

| Requirement | Exists (reuse) | Missing |
|---|---|---|
| Engine, ranking | Task catalog, `TaskExecutionService`, `TaskRequirement` | Engine, common value model, plan output |
| Snooze / disable | Nothing comparable | Preference store, API, buttons |
| Bazaar slots ≥ half | `StateObject.BazaarOffers` | Slot limit; rule "sell own goods via sell offer before buy orders" |
| Auction slots ≥ half | SkyApi `api/player/{uuid}/auctions` | Used-slot count in state, slot limit |
| Kat | `KatTask`, `KatStatus`, SkyCrafts `/Kat/profit` | Machine-readable busy/due state |
| Forge | `ForgeTask`, `ForgeItems`, `ForgeFlipService` | Due time per slot, slot count, HotM as a real requirement |
| Composter | `ComposterTask`, `ComposterService.GetBestFlip` | `ExtractedInfo.Composter` is written by `ComposterListener` (WP4) |
| Greenhouse mutations | `Services/Greenhouse/greenhouse-mutations.json` (WP10), `ExtractedInfo.Greenhouse` from the Crop Diagnostics and All Mutations menus; SkyBazaarFlipper `MutationFlipService` (`/copper`) is not called | Spawn chance, upkeep, water and decay are not modelled (the grid is world state); copper numbers unverified |
| Garden visitors | `CopperValue` (coins per copper), `GardenVisitorsTask` (realized only) | Offer parsing, per-offer profit |
| Minions | `MinionData` + `minion_data.json`, `MinionCalculator`, `/api/minions/best` | Placed-minion tracking, guided scan, collect reminder, named fuel/upgrade items |
| Pet leveling companion | SkyApi `/api/flip/pet/leveling` (level 0 → 100 per exp type) | Task → exp type map, exp per hour, intermediate levels |
| Bank interest | Nothing | Balance source, interest table |
| Upgrade payback | `Services/Tasks/Gear/` rate models, measured modifier effects, SkyApi `ResaleMath` | Per-player evaluation, stat resolver, item → stat delta, payback |
| Unlock cost and time | `TaskRequirement` deficits, `MissingItemsCost` | Rate table (collection, garden and skill data and the deficits exist since WP13) |
| SkyApi exposure | `TasksController.CheckPremium`, no-store rules | Proxy controller, account → player mapping |

## Plug-in interface (SkyUserState, `Services/Recommendations/`)

Every source of advice implements one interface. The engine knows nothing about minions or forge.

```csharp
namespace Coflnet.Sky.PlayerState.Recommendations;

public interface IRecommendationProvider
{
    IReadOnlyList<RecommendationKindInfo> Kinds { get; }   // a provider may own several kinds
    Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct);
}

public class RecommendationKindInfo
{
    public string Kind { get; set; }            // the unit a user snoozes or disables: "forge", "minion_collect"
    public string DisplayName { get; set; }
    public string Group { get; set; }           // "Garden", "Minions", "Trading", ...
    public bool DefaultEnabled { get; set; } = true;
    public double? DefaultActiveMinutesMin { get; set; }   // busy time of one cycle incl. travel; no task exposes this today
    public double? DefaultActiveMinutesMax { get; set; }   // range shown as "1–2 min"; null for open-ended kinds
    public double? OpenEndedActiveMinutes { get; set; }    // ranking-only expected minutes when there is no range (active task: 60)
    public bool NeedsTaskList { get; set; }     // only these kinds pay for running all 242 tasks
}

public static class RecommendationTypes       // strings like RequirementKinds, not an enum
{
    public const string Slot = "slot", Collect = "collect", ActiveTask = "active_task", Companion = "companion",
        Housekeeping = "housekeeping", Scan = "scan", Investment = "investment";
}

public class Recommendation
{
    public string Kind { get; set; }
    public string Id { get; set; }              // stable within the kind: "forge:2", "active_task:Mithril"
    public string Type { get; set; }
    public string Title { get; set; }           // plain text, no colour codes (SkyApi consumers)
    public string Summary { get; set; }
    public string OnClick { get; set; }
    public string TaskName { get; set; }        // registry name when backed by a ProfitTask
    public ValueEstimate Value { get; set; }
    public List<GuideStep> Steps { get; set; }              // status is recomputed from state on every evaluation
    public string StartAsGoal { get; set; }     // "/cofl goal ..." when the goal guide can walk the player through it
    public string LiveStatus { get; set; }      // one line while in progress: "1.2m/h now, 1.5m/h expected"
    public List<TaskRequirement> Requirements { get; set; } // existing types, reused
    public List<RequiredItem> RequiredItems { get; set; }
    public string AttachTo { get; set; }        // companion: "kind:id" it accompanies
    public DateTime? DueAt { get; set; }        // when it becomes actionable (drives reminders)
    public DateTime? ExpiresAt { get; set; }
    public string DataState { get; set; }       // "fresh" | "stale" | "missing"
    public DateTime? DataSeenAt { get; set; }
}

public class GuideStep                         // TaskStep has no status, so it cannot show progress
{
    public string Text { get; set; }
    public string OnClick { get; set; }
    public string Status { get; set; }          // "todo" | "doing" | "done"
    public int? Done { get; set; }              // "3 of 12 minions opened"
    public int? Total { get; set; }
}

public class FocusSnapshot                     // what the display shows; also the push payload reference
{
    public long Revision { get; set; }
    public Recommendation Focus { get; set; }
    public bool Pinned { get; set; }            // user chose it; no auto-advance away from it
    public List<Recommendation> Queue { get; set; }   // next few, title and value only
    public DateTime GeneratedAt { get; set; }
}

public class ValueEstimate                     // unknown is null, never 0
{
    public double? OneOffProfit { get; set; }   // profit of one cycle (one Kat upgrade, one forge fill)
    public double? CoinsPerHour { get; set; }
    public string RateBasis { get; set; }       // "active_hour" | "wall_hour"
    public double? ActiveMinutes { get; set; }      // expected value, used for ranking (midpoint of the range)
    public double? ActiveMinutesMin { get; set; }   // filled from the kind defaults when a provider leaves it empty
    public double? ActiveMinutesMax { get; set; }
    public double? UpfrontCost { get; set; }
    public double? ResaleValue { get; set; }
    public double? PaybackHours { get; set; }       // (cost - resale) / delta
    public double? PaybackHoursFull { get; set; }   // cost / delta
    public string Confidence { get; set; }      // "high" | "medium" | "low"
    public string Basis { get; set; }           // "personal" | "stat_bucket" | "global" | "formula" | "model:mining" | "measured-effect"
}

public sealed class RecommendationContext      // built once per request, shared by all providers
{
    public string PlayerName { get; }           // state key
    public Guid PlayerUuid { get; }
    public Guid ProfileId { get; }              // ExtractedInfo.CurrentProfileId
    public StateObject State { get; }           // read-only, may be null; live state when re-evaluating the focus
    public DateTime Now { get; }
    public long? Purse { get; }                 // null when unknown (TaskParams silently assumes 1b)
    public RecommendationPreferences Preferences { get; }
    public Dictionary<string, long> Prices { get; }             // cached, cheap
    public Task<TaskParams> TaskParams();                       // lazy: history, estimates, profile (seconds)
    public Task<TaskResult> Task(string registryName);          // memoised single task
    public Task<IReadOnlyList<TaskResult>> AllTasks();          // memoised, lazy
}

public interface IRecommendationPreferenceStore
{
    Task<RecommendationPreferences> Get(Guid playerUuid);
    Task Set(Guid playerUuid, string kind, string itemId, bool disabled, DateTime? snoozedUntil);
    Task Clear(Guid playerUuid, string kind, string itemId);
    Task DeletePlayer(Guid playerUuid);
}

// Stage 2: one more plug-in point, feeding the "investment" kinds
public interface IInvestmentSource
{
    Task<IReadOnlyList<InvestmentOption>> Find(RecommendationContext ctx, CancellationToken ct);
}

public class InvestmentOption
{
    public string Id { get; set; }
    public string TaskName { get; set; }
    public List<RequiredItem> Items { get; set; }
    public Dictionary<string, double> StatDelta { get; set; }
    public double Cost { get; set; }
    public double? ResaleValue { get; set; }
    public double? DeltaCoinsPerHour { get; set; }     // per active hour of TaskName
    public double? ActiveHoursPerWeek { get; set; }    // turns active-hour payback into calendar time
    public double? HoursToAcquire { get; set; }        // grind time for unlocks
    public string Confidence { get; set; }
    public string Basis { get; set; }
}
```

**Engine rules**

- Providers are DI singletons from one static type list used by both `Startup` and a pinning test (same idea as
  `TaskCatalog.Registration.Tests.cs`).
- Each provider runs with its own timeout and try/catch. A failed provider is listed in `ProviderStatus`, never
  silently dropped. Providers whose kinds are all suppressed are not run.
- A provider whose input is missing or stale emits a `scan` recommendation ("open your Composter",
  "open each minion: 3 of 12 seen") instead of guessing. This is the guided data request.
- Output `RecommendationPlan`: `Checklist` (slot, collect, housekeeping; sorted by profit of one cycle per
  active minute), `ActiveTask` with its `Companions`, `Investments` (sorted by payback), `Scans`,
  `Suppressed` (what snooze/disable is hiding, so nothing vanishes unnoticed), `NextEventAt`, `ProviderStatus`.
- Items the purse cannot afford are marked, not hidden.
- Short per-player plan cache (30–60 s).
- Focus scope: re-evaluating only the focused recommendation runs one provider against state and cached
  prices, without building `TaskParams`, so it is cheap enough to run after player actions.
- Default focus when the user has not picked one: the top due checklist item, otherwise the active task.

**Preferences and API**

- Table `recommendation_prefs`: `player_uuid uuid, kind text, item_id text ('' = whole kind), disabled boolean,
  snoozed_until timestamp, updated_at timestamp`. No enum or byte columns.
- Snooze and disable work on a whole kind or on one item (`active_task:Mithril`).
- Routes, all `NoStore`: `GET /Recommendation/player/{playerId}`, `GET /Recommendation/kinds`,
  `GET|PUT|DELETE /Recommendation/player/{playerId}/preferences[/{kind}[/{itemId}]]`,
  `GET|PUT|DELETE /Recommendation/player/{playerId}/focus` (`FocusSnapshot`; PUT pins a kind/item, DELETE
  returns to automatic). (`/Recommendation/{playerId}` would collide with `kinds`, a valid Minecraft name.)
- The focus is session state, kept in Redis with a TTL, not in the preference table.

## In-mod surface: the guide display

The goal guide already owns HUD slot 3: SkyApi `GoalService` builds it with `GoalHud.BuildDisplay` (header
line for the focused goal, its steps, other goals as click-to-focus lines) and pushes it over the per-user
mod channel, where `ModUserMessageHandler` forwards it to the mod as `infoDisplay`. Recommendations use the
same slot and the same layout, so there is one guide on screen, not two.

- **One writer for slot 3.** A session-level `GuideSlot` in SkyModCommands decides what is shown. It
  intercepts the goal display at the single point where it arrives (`ModUserMessageHandler`, display kind,
  id 3) and holds the latest `FocusSnapshot`. Without this, SkyApi and the advisor would overwrite each other.
- **One thing at a time, five lines at most** (layout confirmed by the user on 2026-12-05 against the click
  dummy, see the design canvas linked in the status section). The advisor view is:
  1. task title, value and duration range, "Composter is full +410k · 1–2 min" (hover: value note and
     "takes 1–2 minutes of your time, travel included"; click: `/cofl optimize`). The range comes from
     `ValueEstimate.ActiveMinutesMin/Max`; scans scale with the items left; active tasks show no range,
     their live rate is on line 2,
  2. `Now:` the current action (click runs its command; the scan count goes here, "Open each minion (18/22)";
     an active task shows its live rate here),
  3. `Then:` the next action, left out when there is none,
  4. `Next task:` exactly one line for the following task, with its value and range (click: do it first, i.e. pin),
  5. a control row `[Skip] [Snooze 2h] [More]`: Skip snoozes the item for 30 min, More opens choices in chat
     (until tomorrow, never suggest this kind, walk me through it = goal hand-off, show my goals, unpin,
     list hidden, hide display).
  The rest (all steps, other tasks, upgrades, hidden items) lives in `/cofl optimize`. The goal view keeps the
  goal guide's format plus one "▸ Advisor: …" line. The chosen source is remembered per user.
- **Several click targets on one line.** The control row needs a mod change: today a HUD line is one
  component with one click (`InfoDisplayPayloadParser` reads `text/hover/onClick` per line,
  `InfoDisplayRenderer.styleAt` returns the whole line's style). The mod must accept a line made of parts
  (each with text, hover and onClick) and resolve a click to the part under the cursor
  (`font.getSplitter().componentStyleAtWidth`). Wire format: the line object keeps `text` (the joined text)
  and a line-level `onClick` (`/cofl optimize more <id>`), and adds `parts: [{text, hover, onClick}]`. Older
  mods ignore `parts` and show the same row, where a click opens the More menu; no capability flag is needed.
  `ChatPartDto` in SkyBackendForFrontend gets the optional `Parts` list in WP2.
- **Duration ranges.** Every recommendation carries how long it takes, travel included, as a range. Kind
  defaults (Kat 1–3, Forge 1–2, Composter 1–2 min) fill what a provider leaves empty; ranking uses the
  midpoint. Follow-up (not scheduled): narrow the range per player from the time between focus and completion.
- **Hand-off to the goal guide.** A recommendation that the goal guide can already walk through (craft,
  forge, bazaar flip) carries `StartAsGoal`. Clicking it creates the goal and switches the slot to it, so the
  existing step detection and in-chest highlights are reused. When that goal completes or is removed, the slot
  returns to the advisor. This is the part of the goal display the advisor replaces: choosing what to do.
- **Detect and update.** Providers recompute step status from state on every evaluation, so progress needs
  no extra tracking: opening the composter, a minion or the bank changes state, the next evaluation shows the
  step done. Active tasks show `LiveStatus` from the existing current-task tracking instead of steps.
  When the focused item is finished the display advances to the next one, unless the user pinned a focus.
- **Refresh, two levels.** WP2 pulls the focus snapshot when the mod service sees activity it already receives
  (chat, tab, scoreboard, bazaar orders, purse), debounced, and at `NextEventAt`. WP3 adds a push from
  SkyUserState after each processed update of a player with an active focus, because chest opens never pass
  through SkyModCommands and are the main progress signal.
- **Gating and control.** Shown only on mod versions with the display (`BazaarOrderDisplay.Supports`) and to
  prem+; a `ModSettings` flag hides it, like `HideBazaarOrderDisplay` does for slot 2.

### Passive slot budget and risk (forge, Kat)

- **Budget:** a forge or Kat recommendation never asks the player to spend more than `PassiveBudget.PurseShare` (50%)
  of `RecommendationContext.Purse`. Cost = coins for what is missing (Bazaar inputs not in the inventory, at current
  prices, every coin-cost ingredient (crafted and NPC ones too, not bits/copper/motes; an unpriced ingredient makes the
  craft cost scaled by the missing share the lower bound, no price at all means unaffordable); Kat: pet unless owned
  (tag AND rarity match, an unknown rarity counts as not owned), each missing material at its own price, Kat's fee).
  The budget and the risk preference are checked again whenever a plan is re-applied (focus scope, partial plan,
  push): a plan that no longer fits the current purse or `risky_picks` drops the item. Forge: a pick gets as many slots as
  fit, a pick that does not fit one craft is skipped for the next of the top 8; if none fits, no `forge:fill` item is
  shown (nothing instead of an unaffordable start). Kat: dropped when it does not fit (the task offers one pick only).
  Unknown purse: a purse of `PassiveBudget.AssumedPurse` (10,000,000) is assumed, so the cap is 5m; the hover says
  "purse unknown, assuming 10M" (2026-12-06; before, an unknown purse meant no cap).
- **Risk (`PickRisk`, thresholds as constants there, changed 2026-12-06):** risky when the margin (net sell price minus craft
  cost, over craft cost; Kat: profit over pet + materials + fee) is under 5%, or (forge) fewer than 5 sell per day
  (`Volume`), or (forge) the sell price is more than 10% away from SkyCrafts' `Median` price AND the margin at the usual
  price is under 5%: such a pick is evaluated again selling at min(current, median) (`PickRisk.UsualPriceMargin`; the
  ingredients have no median in SkyCrafts' data, so their cost stays current), and the hover adds "At its usual price
  (1.2M) the margin is 18.5%". Below the median only the normal margin counts. Sell prices count after the auction house
  fee of 3.5% (`PassiveBudget.AuctionFee`) or the Bazaar sell tax of 1.25% (`PassiveBudget.BazaarSellTax`, the
  non-reduced rate), so margin and hover profit are net. Kat's profit is on the task's value basis
  (`min(profit, median) * 0.97`). A pick without prices is never risky and the price deviation is skipped without a
  median, but a volume of 0 counts as risky (nothing sells). Risky picks are excluded unless
  the player enabled the default-off kind `risky_picks` ("Low-margin or volatile picks", group Trading); then they are
  suggested (still budget capped) and the hover says "Risky: <reasons>". The kind is listed in `Suppressed` with
  reason `default_off`; `/cofl op enable risky_picks` turns it on.
- **Open buy orders (`OpenBuyOrders`, 2026-12-06):** every Bazaar buy step still to do (prep consumables and gear, forge and
  Kat materials, composter and task `/bz` clicks) counts the player's buy orders from `StateObject.BazaarOffers` (matched
  by tag, by name for orders without one; a step without a tag gets one from a step or an order naming the same item).
  An order is open while not expired, not closed and younger than 7 days (`BuyOrderTotals.MaxOrderAge`: orders that
  expired without a chat line, or a cancel whose refund did not match, would otherwise stay open forever). The orders of
  one item are shared out over all its buy steps in step order, so two steps never count the same order: filled but
  unclaimed items are owned and get one step "Claim N× X from your Bazaar orders" before the first; unfilled items cover
  what is left up to the step's need (`StepPurchase.OnOrder`, so a 71,680 flip order counts as 64 for a 64 step),
  `Amount` is what is left to buy beyond them ("Buy 40× X, 24 on order"); with nothing left the step waits ("Waiting
  for your buy order: 24 of 64 Moondew still to fill": the step's own share and need, never the whole order; status
  doing, Amount 0, Done/Total its progress, purchase kept so SkyApi can offer the rest instantly). Prep gear "Get X" needs 1. A step whose need is unknown (composter fill, a task's own `/bz` click) keeps
  its instruction with "(N on order)" appended, never waits, and does not keep the item from waiting on another step of
  the same item. The forge and Kat budget count unfilled and unclaimed order items as stock
  (`PassiveSlotSteps.StockCounts`), so placing the orders a plan asks for does not drop or switch the pick; per tag at
  most what the plan requires (forge: the most one pick needs for every free slot), and an order bigger than that (a flip
  order) does not count. An item whose only open buy steps wait is not actionable: `DueAt` is
  set `OpenBuyOrders.WaitingRecheck` (3 min) ahead and `LiveStatus` says it waits (a pin keeps it, showing that), the
  automatic focus moves on, a waiting active task makes way for the next actionable alternative
  (`RecommendationPlanBuilder.OrderActiveTasks`), and `NextEventAt` includes active tasks so the display asks again.
  Cached and fallback plans are checked against the current orders on every read (`RecommendationEngine.WithCurrentOrders`
  → `OpenBuyOrders.Recheck`), so a filled order makes the item due at once. A waiting step stores the item's filled count
  when it was counted (`StepPurchase.OrderFilledBaseline`, `OrderCountedAt`); the recheck credits what filled since,
  claimed or not, over the listed orders and those closed since (`BuyOrderTotals.FilledSince`, a fully claimed or
  cancelled order moves to `ClosedBazaarOffers`), shared out over the item's waiting steps. The count time is set
  `OrderPools.CountSlack` (10 min) back, so a claim that closed an order just before a count from a lagging state (or on a
  pod with a skewed clock) is in both readings; the new baseline never drops below the old one, and a step stored
  without a baseline is credited the unclaimed items instead. The rest keeps waiting while
  orders cover it and is to buy again when they no longer do (cancelled or vanished without fills). Claim steps follow
  what is unclaimed now (shrink, or drop once claimed). An item with a claim step to do comes first in the queue and the
  checklist but never replaces the current focus by itself. Queue entries keep their buy and claim steps
  (`OpenBuyOrders.OrderSteps`) so a push from the stored snapshot rechecks them too; the content hash leaves their step
  texts out (only whether they wait or can resume counts), and a push never shows such a slim entry as the focus
  (`Recommendation.IsSlim`; with only slim entries left the push status is unavailable and the next GET builds them).
  The waiting `DueAt` moves on every evaluation, so the hashes leave it out for waiting items (the revision does not
  change every minute while something waits); companions are dropped when the recheck puts another active task first.
- **Newcomer prep (`PrepSteps`):** tasks without personal history (`Breakdown.Source != "player_data"`) buy consumables
  for `PrepSteps.NewcomerSupplyMinutes` (15) minutes, `ceil(rate / 4)`, "Buy N× X (enough for 15 minutes)"; below 1 in
  15 minutes it is "Have 1× X ready". Tasks with history get no prep steps.
- **Hover (`PassiveSummary`):** `Recommendation.Summary` has at most 8 lines: per craft inputs and cost, sell price,
  market and daily volume, profit and margin, duration, the risk line and the spend against the purse; the sacks hint line
  counts toward the 8. The summary is part of the content hash, so a purse change that only changes the hover pushes.

## Stage 2 model: upgrades and unlocks

- **Stat upgrades** ("+20 mining speed"): `delta = personalRate × (RawMultiplier(shares, Factors(stats + Δ),
  Factors(stats)) − 1)`, using `MiningRateModel.TicksPerBlock` and the other models in
  `Services/Tasks/Gear/GearRateModels.cs`, `GearSetupEstimator.RawMultiplier`, and the player's `personal`
  `TaskEstimate`. Mining speed is a step function, so the output is "next breakpoint at +N is worth X/h";
  +20 can be worth exactly 0.
- **Discrete modifiers** (reforge, enchant, gem): `personalRate × (measuredRatio − 1)` from the hourly
  within-player effects in `GearModifierEffects`.
- **Unlocks**: coins = `MissingItemsCost`; time = requirement deficit ÷ rate from a refreshable table.
  Payback counts the grind as opportunity cost:
  `(cost + grindHours × currentBestRate) ÷ (unlockedRate − currentBestRate)`.
- **Refresh**: prices every 2 min, measured effects hourly, personal rates continuously; investments are
  computed on request, so they follow all three. Rate-model parameters are embedded JSON and need a deploy.
- The `task_unlock` provider reads planning estimates in units per hour from `Advisor:UnlockRates` on each evaluation. The initial skill, Garden and wheat rates in `appsettings.json` are configurable assumptions, not measured player rates. A Garden estimate of 60 XP/h corresponds to four 15 XP visitor rewards per hour. Change a skill or collection independently, or remove its rate to skip that estimate. Each step shows the assumed rate. Multiple requirements are budgeted as sequential grinds. Tasks with unknown hard requirements, missing rates, another access gate or incomplete gear pricing are omitted. Only the missing gear counts against the purse. The payback figure is hours **doing the newly unlocked task** after the preparation.
- One shared `PaybackCalculator` produces both payback figures for every source.

## Work packages

Each package after WP1 plugs in one provider or one state source and can be built independently.

| WP | Repo | Depends on | Delivers |
|---|---|---|---|
| **0 State write guard** | SkyUserState | — | `AuthenticatedSince`, the pipeline check, re-keying of anonymous updates, regression tests (see above) |
| **1 Core** | SkyUserState | 0 | `BuildContext` refactor of `TaskExecutionService` (exposes state, lazy `TaskParams`); models, engine, plan cache, focus scope and Redis focus session; preference table + deletion hook; adapters `PassiveSlotProvider` (kat, forge, composter as scan) and `ActiveTaskProvider`; controller; pinning test; client `VERSION` 0.26.0 |
| **2 Guide display** | SkyModCommands, SkyBackendForFrontend, SkyblockModFabric | 1 + published client | Client bump 0.24.0 → 0.26.0 in both; `RecommendationService`; `GuideSlot` arbiter and renderer for slot 3 (five-line layout, see "In-mod surface") incl. goal switch and hand-off; mod: HUD lines with several click targets (`parts`, backwards compatible); `ChatPartDto.Parts`; `/cofl optimize` (detail view, focus, snooze, disable, prefs) behind `ReguirePremPlus()`; pull refresh; hide flag in `ModSettings`; BFF pin bump in the Dockerfile |
| **3 Push updates** | SkyUserState, SkyModCommands, SkyBackendForFrontend | 2 | Listener that queues a debounced focus re-evaluation off the per-player lock; "focus changed" message on the per-user mod channel (new kind, revision only), mod fetches the snapshot; SkyUserState needs a connection to the events Redis |
| **C Captures** | — | — | Real title + lore samples for composter, bank, visitor, own auctions, bazaar orders and minion menus via `MenuSampleController`; check in game that minion menu uploads carry the position (the mod change that records armor-stand clicks is in place) |
| **4 Composter** | SkyUserState | 1, C | Listener writing `ExtractedInfo.Composter`; scan becomes a real slot recommendation |
| **5 Bazaar slots** | SkyUserState | 1, C | Slot limit; "at least half used"; sell-offer-before-buy-order rule for own goods |
| **6 Auction slots** | SkyUserState | 1, C | Used slots and limit; "at least half used" with pointers to crafts/flips |
| **7 Bank** | SkyUserState | 1, C | Balance source, interest table as data file, top-up reminder |
| **8a Minion tracking** | SkyUserState | 1, C | Minion listener, per-profile placed-minion table (template `StorageService`), `minion_scan` |
| **8b Minion collect** | SkyUserState | 8a | Deserialize `tierDelay`/`storage` in `MinionData`; fill-time estimate; `minion_collect` with `DueAt`; Derpy planning (partial claims, "skip until Derpy" action, pet to hold while claiming) |
| **8c Minion setup** | SkyApi, SkyUserState | 8a | Batch evaluate endpoint + Api.Client bump; `minion_setup` advice; named fuel/upgrade data and a profit-ranked pick for a free slot |
| **8d Guided scan** | SkyUserState, SkyModCommands | 8a, 3 | Scan shown in the display with live "n of m opened" (needs the push, minion menus are chest opens); highlight of already-known minion positions |
| **9 Visitors** | SkyUserState | 1, C | Offer listener; profit = copper × coins-per-copper − bazaar cost of requested items |
| **10 Greenhouse** | research, then SkyUserState | 1 | Dossier on mutation growth/yield, data file, listener for the Crop Diagnostics and All Mutations menus, `greenhouse` provider (staged, see Status) |
| **11 Pet companion** | SkyUserState | 1 | Task category → exp type map; best pet per type from `/api/flip/pet/leveling`; attaches to the active task |
| **12 Kat/forge polish** | SkyUserState | 1 | `DueAt` per slot so finished upgrades enter the display queue, forge slot count, HotM as a requirement |
| **13 Requirement data** | SkyPlayerInfo, SkyUserState | — | Generated client for SkyPlayerInfo; `collection_tier`, `garden_level`, non-purchasable `item_owned`; keep skill XP in the snapshot |
| **14 Upgrade payback** | SkyUserState | 1 | Current-stat resolver, model evaluation at arbitrary stats, per-player revenue shares, `IInvestmentSource` for setups and modifiers, `PaybackCalculator` |
| **15 Unlock payback** | SkyUserState | 13, 14 | Unlock investment source with the rate table |
| **16 SkyApi** | SkyApi, hypixel-react | 1 | Premium-plus, no-store proxy of plan and preferences; orval client; page |

Suggested order: 0 → 1 → 2 → 3, with C in parallel; then 4, 5, 6, 7, 11, 12 in any order; 8a–8d; 9; 10; then 13 → 14 → 15; 16 any time after 1.

## Pitfalls for implementers

- State is keyed by Minecraft **name**, side tables by uuid. The recommendation controller resolves UUIDs to names and verifies the state UUID before returning data.
- New `ExtractedInfo`/`StateObject` fields must be added to both copy constructors or they are silently not
  saved. Do not reuse the skipped MessagePack keys 33–39 and 75–78.
- REST reads see a Redis mirror that can lag a just-opened menu by a few seconds.
- Building `TaskParams` can take ~12 s worst case against the mod's 10 s timeout; hence lazy estimates,
  the plan cache and the focus scope.
- Every new per-player table needs a line in `PlayerDataDeletionService`.
- Listeners that write state must skip the alpha network.
- New listeners rely on the WP0 guard for anonymous senders and must not add their own `UserId` checks that
  could drift from it. Listeners that write to side tables (minions, storage-style) run on the same re-keyed
  state, so they must skip writes when the state is anonymous.
- The goal display is pushed with a 600 s lifetime and only re-sent when its hash changes; `GuideSlot` must
  re-send what it shows before that lapses.
- The pod that receives the focus REST call is usually not the pod holding the player's live state, hence the
  Redis focus session. The re-evaluation must not run inside the per-player update lock.
- The per-user mod channel runs on the events Redis (`EVENTS_REDIS_HOST`) and its contract lives in
  SkyBackendForFrontend, which SkyUserState cannot reference. WP3 mirrors the channel name and message kind by
  hand; keep the payload to a revision number and cover it with a contract test.
- The display refresh on the 59 s ping must be fire-and-forget (`SendReminders` blocks it with `.Wait()`).
- Cross-service calls only through generated clients; WP2 and WP8c wait for a published package.
- Per-user SkyApi responses must be `NoStore` (`ResponseCacheLeak.Tests.cs` enforces it).
- Gear pricing reuses SkyApi’s cached `ResaleMath` via `POST /api/tasks/gear/resale`. Each batch contains up to 64 distinct variants. The endpoint checks public item IDs independently of paid setups. A two-second timeout keeps the original pricing available on failure. The generated Api.Client 0.10.0 must be published before building SkyUserState outside local verification.

## Verification

- Per package: `dotnet build` and `dotnet test` in each touched repo (SkyUserState from a clean worktree);
  every provider and listener gets unit tests against captured fixtures, following `ComposterTask.Tests.cs`
  and `AccessoryBagListener.Tests.cs`.
- WP1: engine tests for provider failure isolation, snooze expiry, disable, suppressed listing, scan on
  missing state, and the pinned kind list. Run the service locally (port 5025) and call
  `GET /Recommendation/player/{name}` and the preference routes for a real player.
- WP2/3: command tests with the `TestSocket` pattern from `TaskCommand.SessionId.Tests.cs` and renderer tests
  on the display lines (as `TaskCommand.Tests.cs` does for chat). `GuideSlot` tests: goal and advisor never
  overwrite each other, switching works both ways, a completed goal returns the slot to the advisor.
  Then in game against the local SkyUserState: the display shows one focused item, a step flips to done after
  the matching action, the focus advances when finished and stays when pinned, snooze hides a kind until it
  expires, disable persists across reconnect, the hide flag clears the slot, an older mod version gets the
  chat view, and a non-prem+ account gets the purchase prompt.
- Each change gets an independent review of the diff before it is reported done; changes are staged, not committed.
