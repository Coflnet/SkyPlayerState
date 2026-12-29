using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Coflnet.Sky.PlayerState.Models;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using System.Collections;
using Coflnet.Sky.PlayerState.Services;
using System.Dynamic;
using System.Collections.Generic;
using Coflnet.Sky.Core;
using Coflnet.Sky.PlayerName.Client.Api;

namespace Coflnet.Sky.PlayerState.Controllers
{
    /// <summary>
    /// Main Controller handling tracking
    /// </summary>
    [ApiController]
    [Route("[controller]")]
    public class PlayerStateController : ControllerBase
    {
        private readonly IPersistenceService service;
        private readonly PlayerDataDeletionService deletionService;

        /// <summary>
        /// Creates a new instance of <see cref="PlayerStateController"/>
        /// </summary>
        /// <param name="service"></param>
        /// <param name="deletionService"></param>
        public PlayerStateController(IPersistenceService service, PlayerDataDeletionService deletionService)
        {
            this.service = service;
            this.deletionService = deletionService;
        }

        /// <summary>
        /// Deletes everything stored about a player, used when the account behind it is deleted.
        /// </summary>
        /// <param name="playerId">the player name the state is stored under</param>
        /// <param name="playerUuid">the minecraft uuid, needed to also drop storage, skills, transactions, bazaar and task data</param>
        /// <returns>what was removed</returns>
        [HttpDelete]
        [Route("{playerId}")]
        public async Task<PlayerDataDeletionService.DeletionSummary> DeletePlayer(string playerId, Guid playerUuid)
        {
            return await deletionService.DeletePlayer(playerId, playerUuid);
        }

        /// <summary>
        /// Retrieves bazaar order state
        /// </summary>
        /// <param name="playerId"></param>
        /// <returns></returns>
        [HttpGet]
        [Route("{playerId}/bazaar")]
        public async Task<List<Bazaar.Offer>> TrackFlip(string playerId)
        {
            var data = await service.GetStateObject(playerId);
            return Bazaar.BazaarListener.AccountOrders(data).ToList();
        }
        [HttpGet]
        [Route("{playerId}")]
        public async Task<StateObject> GetFullState(string playerId)
        {
            return await service.GetStateObject(playerId);
        }

        [HttpGet]
        [Route("{playerId}/lastChest")]
        public async Task<List<Coflnet.Sky.PlayerState.Models.Item>> GetInventory(string playerId)
        {
            var data = await service.GetStateObject(playerId);
            return data?.RecentViews?.LastOrDefault()?.Items ?? throw new CoflnetException("no_inventory", $"No inventory found for {playerId}. Make sure you use the CoflMod and opened your inventory.");
        }
        [HttpGet]
        [Route("{playerId}/limits")]
        public async Task<CoinCounter> GetLimits(string playerId, [FromServices] ICoinCounterService counterService, DateTime? date = null)
        {
            return await counterService.GetCounter(playerId, date ?? DateTime.UtcNow);
        }
        [HttpGet("{playerId}/skills")]
        public async Task<SkillService.Skill[]> GetSkills(Guid playerId, [FromServices] SkillService service)
        {
            return await service.GetSkills(playerId);
        }

        /// <summary>
        /// Lists the achievements a player has unlocked. To unlock one, send an
        /// <see cref="UpdateMessage.UpdateKind.Achievement"/> update through the state pipeline instead,
        /// so it lands on the instance holding the players live state.
        /// </summary>
        [HttpGet]
        [Route("{playerId}/achievements")]
        public async Task<List<Achievement>> GetAchievements(string playerId,
            [FromServices] IPlayerNameApi names, [FromServices] ILogger<PlayerStateController> logger,
            [FromServices] Tasks.TaskAggregateService tasks)
        {
            var data = await service.GetStateObject(playerId);
            var unlocked = new HashSet<Achievement>(data?.UnlockedAchievements ?? new());
            if (!Guid.TryParse(playerId, out var uuid) || uuid == Guid.Empty)
                return unlocked.ToList();

            // Chat is partitioned and persisted by Minecraft name; the emblem consumer reads by UUID.
            // Keep both existing stores intact, and only combine achievements with verified ownership.
            try
            {
                unlocked.UnionWith(await GetNameKeyedAchievements(uuid, names));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not read name-keyed achievements for {playerId}", playerId);
            }
            try
            {
                unlocked.UnionWith(await tasks.GetTaskAchievements(uuid));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not read tracking achievements for {playerId}", playerId);
            }
            return unlocked.ToList();
        }

        private async Task<IEnumerable<Achievement>> GetNameKeyedAchievements(Guid uuid, IPlayerNameApi names)
        {
            var name = (await names.PlayerNameNameUuidGetAsync(uuid.ToString("N")))?.Trim('"');
            if (string.IsNullOrWhiteSpace(name) || Guid.TryParse(name, out _))
                return Array.Empty<Achievement>();
            var state = await service.GetStateObject(name);
            if (state?.McInfo?.Uuid != uuid)
                return Array.Empty<Achievement>();
            return state.UnlockedAchievements ?? new HashSet<Achievement>();
        }

        [HttpGet]
        [Route("{playerId}/extracted")]
        public async Task<ExtractedInfo> GetPlayerData(string playerId)
        {
            var data = await service.GetStateObject(playerId);
            return data?.ExtractedInfo ?? throw new CoflnetException("no_player_data", $"No player data found for {playerId}. Make sure you use the CoflMod and opened the skyblock menu.");
        }

        /// <summary>
        /// Returns the players current currency balances (purse, bits, copper) as last seen on the
        /// sidebar scoreboard. Lightweight alternative to fetching the full state.
        /// </summary>
        /// <param name="playerId">the player name the state is stored under</param>
        [HttpGet]
        [Route("{playerId}/currencies")]
        public async Task<PlayerCurrencies> GetCurrencies(string playerId)
        {
            var extracted = (await service.GetStateObject(playerId))?.ExtractedInfo;
            return new PlayerCurrencies
            {
                Purse = extracted?.Purse ?? 0,
                Bits = extracted?.Bits ?? 0,
                Copper = extracted?.Copper ?? 0
            };
        }

        [HttpGet]
        [Route("{playerId}/profit/location")]
        public async Task<List<TrackedProfitService.Period>> GetLocationProfit(string playerId, [FromServices] TrackedProfitService service)
        {
            var data = await service.GetPeriodsForPlayer(playerId);
            if (data == null)
                throw new CoflnetException("no_location_profit", $"No location profit found for {playerId}. Make sure you use the CoflMod.");
            return data;
        }

        [HttpGet]
        [Route("{playerId}/profit/history")]
        public async Task<List<TrackedProfitService.Period>> GetHistoryProfit(string playerId, DateTime before, int count, [FromServices] TrackedProfitService service)
        {
            return await service.GetHistoryForPlayer(playerId, before, count);
        }

        /// <summary>
        /// Get aggregated item collection rates across all players at a location
        /// </summary>
        [HttpGet]
        [Route("aggregate/{location}")]
        [ResponseCache(Duration = 300)]
        public async Task<List<LocationItemAggregate>> GetLocationAggregates(string location, [FromServices] MethodAggregateService service, int days = 7)
        {
            return await service.GetLocationAggregates(location, days);
        }

        /// <summary>
        /// Get average item rates at a location for specific items
        /// </summary>
        [HttpGet]
        [Route("aggregate/{location}/rates")]
        [ResponseCache(Duration = 300)]
        public async Task<Dictionary<string, double>> GetAverageRates(string location, [FromQuery] string[] items, [FromServices] MethodAggregateService service, int days = 7)
        {
            return await service.GetAverageRates(location, items, days);
        }
        [HttpGet]
        [Route("{playerId}/storage")]
        public async Task<List<ChestView>> GetStorage(Guid playerId, Guid profileId, [FromServices] StorageService service)
        {
            var items = await service.GetStorageItems(playerId, profileId);
            if (items == null || items.Count == 0)
                throw new CoflnetException("no_storage", $"No storage found for player {playerId} with profile {profileId}.");

            return items.Select(item => new ChestView
            {
                Name = item.ChestName,
                Position = item.Position,
                Items = item.Items,
                OpenedAt = item.OpenedAt
            }).ToList();
        }

        /// <summary>
        /// Gets the accessories seen in the player's accessory bag, an empty bag if none were stored
        /// </summary>
        /// <param name="playerId">minecraft uuid</param>
        /// <param name="profileId">optional profile, defaults to the most recently opened bag</param>
        [HttpGet]
        [Route("{playerId}/accessories")]
        public async Task<AccessoryBag> GetAccessories(Guid playerId, [FromServices] AccessoryBagService service, Guid? profileId = null)
        {
            return await service.GetBag(playerId, profileId);
        }

        [HttpGet]
        [Route("rng-meter")]
        public async Task<object> GetAllRngMeters([FromServices] RngMeterService rngService)
        {
            var all = await rngService.GetAll();
            // group by chest name, the pages of one meter ("(2/2) Catacombs (M7) RNG Meter") are one meter
            return RngMeterPages.Merge(all);
        }
    }
}
