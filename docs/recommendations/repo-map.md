# Repository map: player state, tasks and recommendations

Which repository owns what, how they talk to each other, and what has to change together. Written while
planning the guided profit optimization feature ([plan.md](plan.md)), but it describes the existing system and
applies to any change in this area.

Last checked against the code: 2026-12-05. File paths and symbol names are given instead of line numbers.
When a statement here turns out to be wrong, fix it in the same change that found it.

All repositories sit side by side in one directory (`.../dev/hypixel/`). Paths below are relative to it.

## Repositories and roles

| Repository | Role in this area |
|---|---|
| `SkyUserState` (project `SkyPlayerState.csproj`) | Player state built from mod uploads, task catalog and estimator, gear models. Home of the recommendation engine. `SkyPlayerState` next to it is a stale copy: ignore it. |
| `SkyModCommands` | Holds the websocket to the mod. Implements `/cofl <command>`, forwards chat, tab and scoreboard, renders chat output and info displays. |
| `SkyBackendForFrontend` (BFF) | Shared library, referenced as a project by SkyModCommands and SkyApi: settings, goal guide models, the per-user mod channel, the minion calculator, DI wiring for service clients. |
| `SkyApi` | Public HTTP gateway. Receives chest and inventory contents from the mod, premium checks, goal guide service, swagger for the website. |
| `dev` (HypixelSkyblock core) | Core library referenced as a project by every backend repo. |
| `SkyCrafts` | Craft, forge, Kat and NPC profit. |
| `SkyBazaar`, `SkyBazaarFlipper` | Bazaar prices and order books; spread, demand, copper and fleet flips. |
| `SkySniper` | Auction price estimates. |
| `SkyItems` | Item names and categories. |
| `SkyPlayerInfo` | Cache of the Hypixel profile API (forge, greenhouse, collections, banking). Generated client `Coflnet.Sky.PlayerInfo.Client` (`Client/generate.sh`, Package workflow; 0.1.0 adds `data/garden`, not yet published). |
| `hypixel-react` | Website. Calls SkyApi through the orval client in `api/_generated`. |

## Identities

| Key | Meaning | Used by |
|---|---|---|
| Minecraft **name** | Key of the state blob | `StateObject.PlayerId`, every `/PlayerState/{playerId}` and `/Task/{playerId}` route |
| Minecraft **uuid** | Key of the side tables | `accessory_bag`, `player_storage2`, `task_player_stats`, history periods |
| **Profile id** | SkyBlock profile | `ExtractedInfo.CurrentProfileId`, clustering key of per-profile tables |
| **User id** | Coflnet account | `UpdateMessage.UserId`, settings, the per-user mod channel |

Calling a state route with a uuid returns an empty state without an error. From the mod, pass
`socket.SessionInfo.McName`.

A mod session declares its own Minecraft name. Only `UserId` shows that the sender is logged in, and only
`SessionInfo.VerifiedMc` (known to SkyModCommands, not carried in `UpdateMessage`) shows that the account
owns that Minecraft account.

## Data flows

### Mod to player state

```
mod ──websocket──> SkyModCommands ──┐  chatBatch, uploadTab, uploadScoreboard
                                    ├──> Kafka topic sky-state-update ──> SkyUserState
mod ──HTTP──────> SkyApi ───────────┘  chest / inventory (UpdateKind.INVENTORY)
```

- SkyModCommands: `Commands/State/ChatBatchCommand.cs`, `UploadTabCommand.cs`, `UploadScoreboardCommand.cs`
  call `IStateUpdateService.Produce(playerName, UpdateMessage)` (BFF `Services/StateUpdateService.cs`).
- SkyApi: `Services/Description/ModDescriptionService.cs` `ProduceInventory`, called for the mod's
  description requests. **Chest contents never pass through SkyModCommands.**
- The menu's position: the mod (`SkyblockModFabric`, `CoflModClient` `posToUpload` via the
  `InteractionPosition` helper) records the block of a right-clicked container block, or of an armor stand
  (minions), and attaches it only to a container screen that opens within 2 s. It travels as
  `position {x,y,z}` in the upload body → SkyApi `InventoryData.Position` → `ChestView.Position`. No
  backend change is needed to use it; listeners read `msg.Chest.Position`.
- Not forwarded to SkyUserState: `uploadInventory`, `updatePurse`, `updateBits`, `uploadBazaarOrders`
  (kept in `SessionInfo` in SkyModCommands), `updateLocation`, `updateServer` (no-ops).
- `UpdateMessage` exists twice and is kept in step by hand: `SkyUserState/Models/UpdateMessage.cs` and
  `SkyBackendForFrontend/Models/StateUpdate/UpdateMessage.cs`. A new field or `UpdateKind` goes into both.

### Inside SkyUserState

- `Services/PlayerStateBackgroundService.cs` consumes the topic. Updates of one player run serially, under
  the state's lock, through the listeners registered with `AddHandler<T>(UpdateKind)`, in registration order.
- Listeners derive from `Services/Listener/UpdateListener.cs` and recognise a menu by `args.msg.Chest?.Name`.
  They write into `StateObject` / `ExtractedInfo`, or into their own Cassandra table through a service
  (`AccessoryBagService`, `StorageService`, `SkillService`).
- Minion advice (WP8b): `Services/Minions/` holds the pure model (`MinionFillModel`, `MinionMechanics`, `Derpy*` calendar/schedule/claim and term planners, `MinionChest`/`MinionChests`, `MinionRowFilter`) and the singletons `PlacedMinionCache`, `MinionExperience` (+ warm-up), `PetLevelingSource`; providers `MinionCollectProvider` (`minion_collect`) and `MinionPlaceProvider` (`minion_place`, from the tab count `ExtractedInfo.MinionCounts`, key 90, written by `PlacedMinionListener` on `UpdateKind.Tab`). Minion Chest rows are stored in `placed_minions` under key `chest:x,y,z`. Per-item "until Derpy" marker via `RecommendationPreferenceUpdate.Until`; `Recommendation.Actions` carries the buttons. Registered in `Startup.cs` (resolution pinned by `MinionStartupWiring.Tests.cs`).
- Minion setup advice (WP8c): `MinionSetupProvider` (`minion_setup`, type investment) reads the rows through `PlacedMinionCache` and asks `IMinionSetupCache` (`Services/Minions/MinionSetupCache.cs`, stale-while-revalidate per profile and query, never waits for the remote call, one call per 2 min, failure cache) for the SkyApi evaluation behind `IMinionSetupEvaluator`; `ApiMinionSetupEvaluator` calls `POST /api/minions/evaluate` through the generated client (Api.Client 0.9.0, `API_BASE_URL`). SkyApi owns the effect data (`MinionSetupData`), the provider only ranks and words the answer.
- `MinionPlaceProvider` uses the shared `ApiMinionPlacementRanking` for free slots and links to `/cofl minion`.
- `BazaarListener` reads the Community Shop limit and pending upgrade into `ExtractedInfo` keys 97 and 115. The orders menu stamps `BazaarObservedAt` and `BazaarObservedProfileId` (state key 22). `BazaarSlotProvider` requires a menu after the last profile switch. It assumes 21 slots without a current limit and raises that estimate if more orders are open.
- Placed minions (WP8a): `PlacedMinionListener` parses the minion menu (`PlacedMinionParser`) and writes table
  `placed_minions` (partition `profile_id` uuid, clustering `minion_key`, TTL 180 days: players regularly go that long between collecting, across mayor terms) through `IPlacedMinionStore`
  (`CassandraPlacedMinionStore`, created lazily; `InMemoryPlacedMinionStore`). Writes are single-partition batches with
  `USING TIMESTAMP` = the upload's `ReceivedAt`, so older views never overwrite newer rows (also across pods).
  `minion_key` is `x,y,z` from `msg.Chest.Position`; without a position it is `sig:` + generator tag, sorted upgrades and
  shipping (no fuel, it expires), so identical unlocated minions collapse into one row (accepted until the mod sends
  positions); a positioned observation deletes all `sig:` rows of its generator. Rows are not removed on pickup or an
  upgrade change and live up to 180 days: consumers (8b) must act on recently seen rows only (`SeenAt`). The store uses the
  driver's LINQ mapping (`Table<MinionRow>`, no prepared CQL). The listener also sets `ExtractedInfo.MinionsSeenAt`
  (profile id to last menu time, key 89); `MinionProvider` (`minion_scan`) decides from it alone.
  Scan progress (WP8d): `ExtractedInfo.MinionScans` (key 104, `MinionScanPass` per profile) is maintained by
  `PlacedMinionListener` via `Services/Minions/MinionScans.cs`; `MinionProvider` and the refresh scan of
  `MinionCollectProvider` fill `GuideStep.Done/Total` from it (n opened of the tab count's placed value, `MinionCounts`);
  SkyModCommands `GuideDisplayRenderer.Progress` prints "(n/m)" / "(n opened)". `Recommendation.Positions`
  (`MinionScanPositions`, from `IPlacedMinionCache`) lists the last scan's minions still to open (row batch filter, forgotten positions dropped, only with a fresh "Your Island" zone); SkyModCommands `GuideHighlights` sends
  them as `highlightBlocks` (see the 8d row in plan.md).
- Auction slots (WP6): `ManageAuctionsListener` + `ManageAuctionsParser` count the own auctions (running, sold, expired, ended with unknown outcome, and co-op members' as "others") of the
  "Manage Auctions" menu per profile into `ExtractedInfo.AuctionSlots` (key 95); `AuctionSlotsProvider` (`auction_slots`) reads
  only that (no side table, no SkyApi auctions call). The slot limit is not shown by the menu, it is the constant
  `AuctionSlotsProvider.SlotLimit` (unverified). Pointers go to `/cofl craft` (SkyModCommands `CraftsCommand`) and `/ah`.
  **The advisor evaluation must not read side tables like `placed_minions` per evaluation** (read explosion): use state
  flags; 8b reads the table only when `minion_collect` is enabled and not snoozed, cached per profile (`DueAt`) and
  refreshed when a minion menu is seen. 8b idea: "collect for Derpy" leaves storage almost, not fully, filled when the
  Derpy mayor term starts (mayor history: `IElectionPeriodsApi` / `IMayorApi` of `Coflnet.Sky.Mayor.Client`, see
  `Services/Tasks/CurrentMayorService.cs`). The table is cleared per profile in `PlayerDataDeletionService`.
- Bank (WP7): `BankListener` + `BankParser` read the "Bank", "Personal Bank Account", "Co-op Bank Account" and "Bank Deposit" menus per profile into
  `ExtractedInfo.Bank` (key 98: balances, tier, limit, the player's effective interest tranches, interest share of a co-op member's personal
  account = 20%, deposit view time); `BankProvider` (`bank`, group "Coins") reads only that. Interest is paid at each SkyBlock season start
  (every 31 h, `BankInterest.NextPayout` via `SkyblockCalendar`), the menu countdown is hour-rounded and unused. Open it with `/bank`
  (SkyBlock menu "Personal Bank" item) or a Banker in the Hub.
- Garden visitors (WP9): `VisitorListener` + `VisitorParser` read a visitor's menu (title = visitor name, items "Accept Offer"/"Refuse Offer") and the
  "Visitor's Logbook" per profile into `ExtractedInfo.Visitors` (key 102); `GardenVisitorsProvider` (`garden_visitors`, group "Garden") values offers
  with `VisitorValuation` (copper x `CopperValue.Current` + priceable item rewards - price of requested items, bazaar instant-buy price for items to buy via `RecommendationContext.BuyPrices`) and
  reads only state. Offers expire after 8 min or on the "OFFER ACCEPTED" chat line (`VisitorParser.OfferLifetime`). Fixtures `Mock/visitorOffers.json`, `Mock/visitorLogbook.json`.
- Greenhouse (WP10): `GreenhouseListener` + `GreenhouseParser` read the "Crop Diagnostics" menu (growth cycle from Age, Stage and Next Stage) and
  the "(n/2) All Mutations" pages (ANALYZED/DISCOVERED/UNKNOWN per mutation) per profile into `ExtractedInfo.Greenhouse` (key 109; key 110 reserved);
  the entry exists only after one of them proved a Greenhouse. The grid (what grows where) is world state and never reaches SkyUserState. Mutation
  data (rarity, surfaces, stages, recipe, drops, copper) is the embedded `Services/Greenhouse/greenhouse-mutations.json` (`GreenhouseCatalog`,
  provenance inside, balance changes often). `GreenhouseProvider` (`greenhouse`, group "Garden") emits the top 3 mutations as investments (rate per plant slot,
  parent cost, payback) and never scans. SkyBazaarFlipper's `MutationFlipService` (`api/flip/copper`) is not called.
- Update order: SkyApi may defer an inventory update by up to ~6 s (waiting for the user id), so an older update can
  reach Kafka after a newer one. `UpdateMessage.ReceivedAt` (when the mod's request started) is the real order.
  **A listener that overwrites stored data last-write-wins must compare `ReceivedAt`** and skip the write when the
  update is older (a default `ReceivedAt` is unknown and applies). Use `ReceivedAtGuard.TryClaim(args, key)`
  (`StateObject.DataReceivedAt`, MessagePack key 19), or an existing timestamp (`BazaarUpdatedAt`, `PowderSeenAt`,
  the `GearSnapshot` `*At` fields). Listeners that diff against the previous view read `args.OutOfOrderView`
  (set by `RecentViewsUpdate`, which does not queue an older view) and skip. Additive listeners (samples,
  counters, set unions, max merges) need no guard.
- The live state is held in memory by the pod that owns the player's Kafka partition. It is saved whole to
  Cassandra (`skyPlayerState`, throttled) and mirrored to Redis (`pstate:<name>`, short TTL).
  **REST requests are usually served by another pod and read the mirror, which can lag by seconds. A REST
  handler must not write into the state blob**: the owning pod overwrites it on its next save. Per-player data
  written over REST needs its own table; data that must enter the state goes through Kafka
  (`TaskClaimListener` is the example).
- Write guard (`Services/StateWriteGuard.cs`, applied in `PlayerStateBackgroundService.Update` before any
  listener): `StateObject.AuthenticatedSince` is stamped by the first update carrying a `UserId`. Later updates
  without `UserId` for that player are diverted to a throw-away in-memory state (`!anonym:claimed:<name>`,
  never persisted) where only `StateWriteGuard.DivertedHandlers` run. A new listener is skipped there by
  default; add it to that list only if it writes nothing per player. `Achievement` is the only kind trusted
  without `UserId` (server-side producer). Metric `sky_playerstate_diverted_updates{kind}`.
  With `StateWriteGuard:VerifiedSenders` a logged-in sender must also have verified the account
  (`Services/VerifiedSenderCheck.cs`, confirmed senders stored in `StateObject.VerifiedUserIds`).
- Task results: `Services/Tasks/TaskExecutionService.cs` builds a `TaskParams` (state, history, owned items,
  profile snapshot, prices, mayor, estimates) and runs the tasks registered in `TaskCatalog.cs`.
  `BuildContext` / `ContextFor` give the state alone plus a lazy, memoised `TaskParams` (`PlayerTaskContext`).
- Recommendations (`Services/Recommendations/`, routes under `/Recommendation/player/{name}`): providers are
  listed once in `RecommendationProviderRegistry` (pinned by its test); `RecommendationEngine` builds the plan
  (45 s cache, never cached when degraded). Requests never wait for the full plan: `GetPlanWithin` evaluates
  the checklist now and, stale-while-revalidate, takes values, task-list sections and provider states from the
  last plan of the same profile (≤ 10 min) while the full build runs in the background. Without such a plan the
  task-list providers are `pending` (`skipped` for a degraded context, which is never built). Preferences: REST
  requests always read the store; only focus push runs may reuse a copy read in the last 5 s.
  `RecommendationFocusService` serves the one focused item (evaluated in the focus scope against live state,
  never waiting for the plan; a shown focus stays while it is due and visible; travel steps of an active task
  (`GuideStep.Travel`) are rechecked against the player's location on every read by `TravelRefresh`; unpin keeps
  the pinned focus only when this replica has no usable plan) with its pin, revision and the
  last snapshot in the Redis hash `recfocus:{uuid:N}` (fields `pinKind`, `pinId`, `rev`, `hash`, `snap`, `src`,
  `at`, `read`; written by Lua, 6 h TTL). `src` is the `StateObject.AppliedAt` (MessagePack key 20, strictly
  increasing per update) of the state the snapshot came from: a snapshot of an older state (the 60 s Redis
  mirror on another pod) never replaces a newer one for 2 min. Preferences in the Cassandra table
  `recommendation_prefs` (LOCAL_QUORUM, at most 200 item rows per player); a preference change drops the
  stored snapshot.
  `GET /Recommendation/player/{playerId}/focus/stored` (client `GetStoredFocus`) returns that stored snapshot
  without evaluating anything or reading the player state: the name resolves through the Redis key
  `recfocus:name:{lowercase name}` (written with every stamp, same 6 h TTL; `PlayerDataDeletionService` deletes it with the session, an old name of a renamed account only expires), then one HMGET of `snap`, `read`, `at`, `rev`.
  Active sessions only: 204 when the name is unknown, the mod did not read the focus within 15 min (`read`), the
  snapshot was forgotten by a preference change (`at` missing) or Redis fails (warning log, no name). `Revision` is the
  stored `rev`. A renamed account's old name keeps pointing at its uuid until the TTL ends. Buy steps (prep gear and consumables, forge and
  Kat materials, the Kat pet, composter and task `/bz` steps whose tag the items-names api knows) carry `GuideStep.Purchase` `{tag, name, amount, onOrder, market: "bazaar"|"auction"}`, also when done. `amount` is the REMAINING
  count to buy beyond the inventory, the current profile's sack ledger where the step counts it (`ExtractedInfo.SackCounts`,
  a lower bound from `[Sacks]` chat via `SackLedger`, which skips a message redelivered within 10 s by the hashes of the
  last 8 in `ExtractedInfo.RecentSackMessages`, and starts over on a profile switch; storage is not seen, and the inventory upload lags by seconds, so a just bought
  stack may still show as missing) and the player's open Bazaar buy orders; `null` when the step does not know it
  (composter and task `/bz` clicks; prep gear "Get X" is 1); 0 on a step waiting for its buy order. `onOrder` (client
  0.28.0) is the unfilled count of the open buy orders the step counts on, capped at what the step still needs and split
  over the steps of the same item; null without one or when the need is unknown (`OpenBuyOrders`, see plan.md). A waiting
  step also carries `orderFilledBaseline`/`orderCountedAt` (bookkeeping for the recheck, displays ignore them) and its
  progress in `GuideStep.done`/`total`.
- Upgrade payback (WP14, `Services/Recommendations/Investments/`): `StatUpgradeProvider` (`upgrade_stat`) and
  `ModifierUpgradeProvider` (`upgrade_modifier`), both NeedsTaskList, fill `RecommendationPlan.Investments` for the
  current and the best active task only. Inputs, all already in memory: the player's stats (`CurrentStatResolver`: tab
  widget or `BaseStats` + `CurrentGear`), the gear profiles (`GearProfileCatalog.Embedded`, rate models in
  `Services/Tasks/Gear/`), the measured effects of the last hourly `GearModelService` derivation
  (`IMeasuredGearEffects`), the task estimates (personal rate, drops for the revenue shares, tracked minutes for
  hours per week) and the cached clean prices. `PaybackCalculator` is the one payback formula. Changing a rate
  model, `GearChangeKeys` or `GearModifierEffect` changes what these offer; the payback figures are in
  `ValueEstimate` (`PaybackDays` is new, so the PlayerState client needs a VERSION bump before consumers read it).
- Focus push (WP3, `Services/Recommendations/Push/`): after an update with a `UserId` is applied to a real
  state, `FocusPushService` schedules (400 ms debounce, coalescing) a re-evaluation for players whose mod read
  the focus within 15 min, on a copy taken under the per-player lock. A changed focus is stamped as a new
  revision and announced on the events Redis (`EVENTS_REDIS_HOST`, set on talos; off when unset; needs the
  fleet NetworkPolicy allow rule to sky-event-broker-redis:6379). `RedisFocusPublisher` bounds a publish to 1 s
  and pauses after a failure (30 s doubling to 5 min). A failed or slow session check on the state Redis counts as
  inactive for 60 s (one warning per failure streak). Metric `sky_playerstate_focus_push{result}`.

### Player state to consumers

REST only, through the generated client `Coflnet.Sky.PlayerState.Client`:

- SkyModCommands: `Services/TaskService.cs` (`ITaskApi`) and several commands (`IPlayerStateApi`).
- SkyApi: `Services/Tasks/PublicTaskService.cs` (`/Task/estimates` → `api/tasks`), gear setups.
- BFF: accessories, skills, bit mappings.

SkyUserState itself calls SkyApi through `Coflnet.Sky.Api.Client` (pet leveling, minions, Kat, forge, copper
flips) and SkyCrafts, SkyBazaar and SkyItems through their clients. The profile service is called with
hand-written HTTP (`ProfileSnapshotService` for the member JSON, `ProfileForgeClient`) until they move to the generated `Coflnet.Sky.PlayerInfo.Client`; the Garden XP read (`IGardenDataSource`) uses a Refit-generated client for the profile service’s Garden route.

### Server to mod

```
SkyApi ──publish──> Redis channel mod:user:{userId} ──> SkyModCommands session ──> mod
SkyUserState ──focusChanged {minecraftUuid, revision}──> same channel ──> GuideRefresher.OnPush ──> focus GET
```

- Contract: BFF `Services/ModUserChannel.cs`, kinds `execute`, `display`, `expect`, `focusChanged`. It runs on
  the events Redis (`EVENTS_REDIS_HOST`), which is not the Redis SkyUserState uses for state (`REDIS_HOST`).
  SkyUserState cannot reference BFF: `Push/ModUserChannelContract.cs` mirrors the channel and the
  `focusChanged` message by hand, pinned by contract tests on both sides (change both together).
- Publisher: SkyApi `Services/Mod/ModUserPublisher.cs`. Receiver: SkyModCommands
  `Services/ModUserMessageHandler.cs`, subscribed per session in `ModSessionLifesycle.SubToUserCommands`.
- Messages SkyModCommands sends to the mod itself: `writeToChat`, `execute`, `expectCommand`, `infoDisplay`,
  `highlightBlocks`, `registerKeybind`, `countdown`, `playSound`.

### Info display slots

| Slot | Content | Built by | Sent by |
|---|---|---|---|
| 2 | Bazaar orders | SkyModCommands `Services/BazaarOrderDisplay.cs` | SkyModCommands directly |
| 3 | Goal guide or advisor | Goals: SkyApi `Services/Mod/GoalService.cs` with BFF `Services/Goals/GoalHud.cs`. Advisor: SkyModCommands `Services/Guide/GuideDisplayRenderer.cs` from the focus snapshot | SkyModCommands `GuideSlot` (the only writer; SkyApi's goal display arrives over the per-user channel and is intercepted in `ModUserMessageHandler`) |

Only lines carry hover text and clicks, never the title. The display needs mod version 2.x
(`BazaarOrderDisplay.Supports`). The goal display is sent with a 600 s lifetime and re-sent when its hash
changes. Goals are stored per user under the settings key `goals` (`GoalList`, with `FocusId`).

Slot 3 in SkyModCommands (`Services/Guide/`): `GuideSlot` holds the latest goal display and the latest advisor
display and shows the chosen source (remembered per user under the settings key `guideSlot`); without the
advisor (old mod, `ModSettings.HideAdvisorDisplay`, not prem+) the goal display passes through unchanged.
`GuideRefresher` pulls the focus snapshot (`RecommendationService`, generated client) after chat, tab,
scoreboard, purse and bazaar order uploads (hook in `MinecraftSocket.InvokeCommand`, debounced to 45 s), at
the plan's `NextEventAt` (checked on the ping, never blocking), right away on a `focusChanged` push (skips the
revision already shown, respects the backoff, a burst during a run gives one follow-up), and a few seconds
later while the plan is `pending`, and while the focus is `unavailable` (own retry budget, reset by every
available snapshot; once spent the display says "No advice right now"); `GuideSlot.Tick` re-sends after 420 s. The chat
view and all controls are `/cofl optimize` (alias `op`, `Commands/Guide/`), opt-in via `/cofl op` while `GuideGate.DefaultOn` is false; reads and writes need `SessionInfo.VerifiedMc`.

### Settings

- BFF `SettingsService.GetCurrentValue` / `UpdateSetting(userId, key, ...)` for one-off access;
  `SelfUpdatingValue<T>` for a value a session subscribes to.
- `/cofl set` reflects over `FlipSettings`, `ModSettings` (prefix `mod`), `VisibilitySettings`,
  `PrivacySettings`, `DescriptionSetting`. A new toggle is a new field with `[DataMember]` and `[SettingsDoc]`
  in the BFF model.

## Where the profit calculations live

| Topic | Owner | Reached through |
|---|---|---|
| Tasks, estimates, gear model | SkyUserState `Services/Tasks`, `Services/Gear` | PlayerState.Client `ITaskApi`, `ITaskGearApi` |
| Kat | SkyCrafts `KatUpgradeService`; SkyApi `api/kat/profit`; SkyUserState `KatTask` | Crafts.Client `IKatApi`, Api.Client |
| Buy pet for Kat (`/cofl op buy TAG RARITY`) | SkyUserState `KatTask.BuyCommand` sets the step click; SkyModCommands `PetAuctionSource` (5 cheapest active BINs, auction MySQL), `AuctionOpenWatch` (opens next on "There was an error with the auction house!", 400 ms guard after an advance, [Next] button, gone uuids skipped 10 min), `SellerHintService` → SkyProxy `IBaseApi.BaseAhPlayerIdPostAsync` once per seller per minute (also on lost flip clicks); BFF `DefaultChatRegex` must include the error line or the mod never forwards it | Proxy.Client |
| Kat buy command format | `/cofl op buy TAG RARITY [auctionUuid32hex]`: `KatTask.BuyPetCommand` appends the origin auction (dashes removed, only when valid); SkyModCommands opens that auction first, then the cheapest ones | - |
| Forge | SkyCrafts `/Forge/all`; per-player filter BFF `ForgeFlipService` and SkyUserState `ForgeFlipService` | Crafts.Client `IForgeApi`, Api.Client `api/flip/forge` |
| Crafts | SkyCrafts `/Crafts/profit`; SkyApi `api/craft/profit` | Crafts.Client `ICraftsApi` |
| Bazaar prices, flips | SkyBazaar, SkyBazaarFlipper | Bazaar.Client, Bazaar.Flipper.Client |
| Bazaar orders of a player | SkyUserState `Bazaar/` (`StateObject.BazaarOffers`) | PlayerState.Client |
| Composter | SkyUserState `ComposterService`, `ComposterTask` (profit), `ComposterListener`/`ComposterParser` (state `ExtractedInfo.Composter`), `ComposterOutlook` + `PassiveSlotProvider.Composter.cs` (advice) | state, task result |
| Coins per copper | SkyUserState `Services/Tasks/CopperValue.cs` | `GET /Bit/copper` |
| Mutation to copper | SkyBazaarFlipper `MutationFlipService` | `api/flip/copper` (not used by `GreenhouseProvider`, which has its own data file) |
| Minions | BFF `Services/MinionCalculator.cs`, `minion_data.json`; SkyApi `api/minions/best` | Api.Client |
| Minion setup advice (WP8c) | SkyApi `Controllers/MinionController.cs` `POST api/minions/evaluate`, `Services/MinionSetupEvaluator.cs`, `MinionSetupData.cs` (named fuel/upgrade/hopper effects, UNVERIFIED), `MinionMarketService.cs`; SkyUserState `MinionSetupProvider`, `MinionSetupCache`, `IMinionSetupEvaluator` | Api.Client 0.9.0 |
| Pet leveling | SkyApi `Services/PetLevelingService.cs` | Api.Client `api/flip/pet/leveling` |
| Gear payback, resale | SkyApi `Services/Tasks/Setups/` | `api/tasks/{slug}/setups[/details]` |
| Per-player upgrade payback (advisor) | SkyUserState `Services/Recommendations/Investments/` via SkyApi `POST /api/tasks/gear/resale` and the generated client | recommendation plan `investments` |

`minion_data.json` exists as byte-identical copies in BFF and in SkyUserState `Services/Tasks/`.

## What has to change together

### Generated clients

- Each service has `Client/generate.sh` with a `VERSION`. CI publishes the NuGet package when that file
  changes on `main`. A new or changed endpoint means bumping `VERSION`.
- PlayerState.Client 0.28.0 (2026-12-06, `StepPurchase.OnOrder`) is bumped in `Client/generate.sh`; published once merged.
- Consumers pick the version in their csproj. On 2026-12-05: PlayerState.Client is 0.25.0 in SkyUserState and
  SkyApi, 0.26.0 in SkyModCommands (recommendation routes, published), 0.24.0 in BFF (the mixed versions build);
  Api.Client is 0.8.1.
- A consumer cannot be built against an endpoint until the provider is merged and published. Do not replace
  the client with hand-written HTTP in the meantime.
- After a fresh publish, restore with `--no-http-cache`.

### Pinned source revisions

- SkyModCommands `Dockerfile` clones BFF at `SHARED_GOALS_REVISION` and `dev` at a fixed commit. A BFF change
  the mod service needs (settings field, channel kind, `UpdateMessage`) must be pushed and the pin bumped.
- Locally the repos reference each other as projects (`../dev`, `../SkyBackendForFrontend`), so a local build
  uses whatever is checked out next door.

### Deploy order

Publish the shared minion catalog and deploy the profile-aware SkyBazaar endpoint first.

The advisor release uses the published PlayerState.Client 0.32.0 in SkyApi. Publish SkyApi’s Api.Client 0.10.0, then build SkyUserState against it. Deploy both services before enabling the website route. The SkyApi controller uses the verified UUID for the upstream request. A UUID lookup verifies the matching name-keyed state, and mod requests by name remain supported.

### SkyApi rules for per-user data

- Premium check: copy `TasksController.CheckPremium` (tiers from `PremiumTierService`).
- Per-user or tier-dependent responses: `[ResponseCache(NoStore = true, Location = None)]` and
  `DisableResponseCaching()` in the gated branch. `ResponseCacheLeak.Tests.cs` enforces it.
- The website client is regenerated with `npm run generate_api` in `hypixel-react`.

## Recipes

### Add a piece of tracked player state

1. Capture the real menu title and lore first (`MenuSampleController` holds samples; titles are normalised by
   `MenuTitleNormalizer`).
2. Write a listener (`UpdateListener`), register it in `PlayerStateBackgroundService`, skip the alpha network.
   Rely on the write guard for anonymous senders; don't add your own `UserId` checks.
3. Store it either in `ExtractedInfo` (new MessagePack key, **and** the copy constructor, or it is silently
   not saved) or in its own table keyed by uuid and profile id (template: `StorageService`).
4. A new per-player table gets a line in `PlayerDataDeletionService`.
5. Cassandra columns: no enums, no `byte`; use `int`.
6. Tests against the captured fixture.

### Add a task

Add the class and register it in `TaskCatalog.Create()`. `TaskCatalog.Registration.Tests.cs` pins the set.
Item ids and zones must be sourced; the catalog has a history of invented ones being removed.

### Add a recommendation provider

Implement `IRecommendationProvider` in `Services/Recommendations/`, add its type to
`RecommendationProviderRegistry` and the pinned kind list in its test. Emit a `scan` recommendation when the
input is missing; set `DataSeenAt` where the state has a timestamp (`ctx.DataStateOf`). Only kinds with
`NeedsTaskList` may call `ctx.AllTasks()`. Tests follow `PassiveSlotProvider.Tests.cs`.

### Add an endpoint consumed by another service

Controller in the provider, bump `Client/generate.sh` `VERSION`, merge and let CI publish, then bump the
package version in each consumer.

### Add a `/cofl` command

Class derived from `McCommand` (or `ReadOnlyListCommand<T>`, `ArgumentsCommand`), registered in the static
constructor of `Commands/MinecraftSocket.cs`. Prem+ gate: `if (!await socket.ReguirePremPlus()) return;`.
Tests use the `TestSocket` pattern in `Commands/Tasks/TaskCommand.SessionId.Tests.cs`.

## Build and test

- `dotnet build` and `dotnet test` per repository. Tests live in the same project as `*.Tests.cs` and are
  excluded from Release builds.
- Every backend repo references `../dev`. If `../dev` holds uncommitted work that does not compile, build
  from clean git worktrees of the sibling repos placed together in one directory.
- SkyModCommands: `MinecraftSocket.IsDevMode` depends on the host name, so a test can pass locally and fail in
  the CI Docker build. Fixtures that touch user ids or socket errors set it to `false`.
