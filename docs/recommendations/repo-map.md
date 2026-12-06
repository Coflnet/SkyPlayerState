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
| `SkyPlayerInfo` | Cache of the Hypixel profile API (forge, greenhouse, collections, banking). Has no generated client. |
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
- Task results: `Services/Tasks/TaskExecutionService.cs` builds a `TaskParams` (state, history, owned items,
  profile snapshot, prices, mayor, estimates) and runs the tasks registered in `TaskCatalog.cs`.
  `BuildContext` / `ContextFor` give the state alone plus a lazy, memoised `TaskParams` (`PlayerTaskContext`).
- Recommendations (`Services/Recommendations/`, routes under `/Recommendation/player/{name}`): providers are
  listed once in `RecommendationProviderRegistry` (pinned by its test); `RecommendationEngine` builds the plan
  (45 s cache, never cached when degraded); `RecommendationFocusService` serves the one focused item, its pin
  and revision in the Redis hash `recfocus:{uuid}` (written by Lua, 6 h TTL); preferences in the Cassandra
  table `recommendation_prefs` (LOCAL_QUORUM, at most 200 item rows per player).

### Player state to consumers

REST only, through the generated client `Coflnet.Sky.PlayerState.Client`:

- SkyModCommands: `Services/TaskService.cs` (`ITaskApi`) and several commands (`IPlayerStateApi`).
- SkyApi: `Services/Tasks/PublicTaskService.cs` (`/Task/estimates` → `api/tasks`), gear setups.
- BFF: accessories, skills, bit mappings.

SkyUserState itself calls SkyApi through `Coflnet.Sky.Api.Client` (pet leveling, minions, Kat, forge, copper
flips) and SkyCrafts, SkyBazaar and SkyItems through their clients. The profile service is called with
hand-written HTTP (`ProfileSnapshotService`, `ProfileForgeClient`) because SkyPlayerInfo has no client.

### Server to mod

```
SkyApi ──publish──> Redis channel mod:user:{userId} ──> SkyModCommands session ──> mod
```

- Contract: BFF `Services/ModUserChannel.cs`, kinds `execute`, `display`, `expect`. It runs on the events
  Redis (`EVENTS_REDIS_HOST`), which is not the Redis SkyUserState uses for state (`REDIS_HOST`).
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
scoreboard, purse and bazaar order uploads (hook in `MinecraftSocket.InvokeCommand`, debounced to 10 s) and at
the plan's `NextEventAt` (checked on the ping, never blocking); `GuideSlot.Tick` re-sends after 420 s. The chat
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
| Forge | SkyCrafts `/Forge/all`; per-player filter BFF `ForgeFlipService` and SkyUserState `ForgeFlipService` | Crafts.Client `IForgeApi`, Api.Client `api/flip/forge` |
| Crafts | SkyCrafts `/Crafts/profit`; SkyApi `api/craft/profit` | Crafts.Client `ICraftsApi` |
| Bazaar prices, flips | SkyBazaar, SkyBazaarFlipper | Bazaar.Client, Bazaar.Flipper.Client |
| Bazaar orders of a player | SkyUserState `Bazaar/` (`StateObject.BazaarOffers`) | PlayerState.Client |
| Composter | SkyUserState `ComposterService`, `ComposterTask` | task result only |
| Coins per copper | SkyUserState `Services/Tasks/CopperValue.cs` | `GET /Bit/copper` |
| Mutation to copper | SkyBazaarFlipper `MutationFlipService` | `api/flip/copper` |
| Minions | BFF `Services/MinionCalculator.cs`, `minion_data.json`; SkyApi `api/minions/best` | Api.Client |
| Pet leveling | SkyApi `Services/PetLevelingService.cs` | Api.Client `api/flip/pet/leveling` |
| Gear payback, resale | SkyApi `Services/Tasks/Setups/` | `api/tasks/{slug}/setups[/details]` |

`minion_data.json` exists as byte-identical copies in BFF and in SkyUserState `Services/Tasks/`.

## What has to change together

### Generated clients

- Each service has `Client/generate.sh` with a `VERSION`. CI publishes the NuGet package when that file
  changes on `main`. A new or changed endpoint means bumping `VERSION`.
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

SkyUserState (publishes its client) → SkyApi → SkyModCommands with BFF → website.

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
