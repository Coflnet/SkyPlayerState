using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Removes everything stored about a single player, used when the account behind it is deleted.
/// The stores are split across two keys: the state blob and the coin counters are keyed by the
/// player name (that is what the mod reports as playerId), everything else by the minecraft uuid.
/// </summary>
public class PlayerDataDeletionService
{
    private readonly IPersistenceService persistenceService;
    private readonly StorageService storageService;
    private readonly AccessoryBagService accessoryBagService;
    private readonly IPlacedMinionStore placedMinions;
    private readonly SkillService skillService;
    private readonly TrackedProfitService trackedProfitService;
    private readonly IBazaarProfitTracker bazaarProfitTracker;
    private readonly Tasks.PeriodQueue periods;
    private readonly Tasks.TaskAggregateService taskAggregateService;
    private readonly ICoinCounterService coinCounterService;
    private readonly ITransactionService transactionService;
    private readonly PlayerStateBackgroundService backgroundService;
    private readonly Gear.IGearObservationSink gearObservations;
    private readonly Recommendations.IRecommendationPreferenceStore recommendationPreferences;
    private readonly Recommendations.IFocusSessionStore focusSessions;
    private readonly Recommendations.RecommendationPreferenceReader recommendationPreferenceReader;
    private readonly ILogger<PlayerDataDeletionService> logger;

    public PlayerDataDeletionService(
        IPersistenceService persistenceService,
        StorageService storageService,
        AccessoryBagService accessoryBagService,
        IPlacedMinionStore placedMinions,
        SkillService skillService,
        TrackedProfitService trackedProfitService,
        IBazaarProfitTracker bazaarProfitTracker,
        Tasks.TaskAggregateService taskAggregateService,
        Tasks.PeriodQueue periods,
        ICoinCounterService coinCounterService,
        ITransactionService transactionService,
        PlayerStateBackgroundService backgroundService,
        Gear.IGearObservationSink gearObservations,
        Recommendations.IRecommendationPreferenceStore recommendationPreferences,
        Recommendations.IFocusSessionStore focusSessions,
        Recommendations.RecommendationPreferenceReader recommendationPreferenceReader,
        ILogger<PlayerDataDeletionService> logger)
    {
        this.recommendationPreferenceReader = recommendationPreferenceReader;
        this.gearObservations = gearObservations;
        this.recommendationPreferences = recommendationPreferences;
        this.focusSessions = focusSessions;
        this.persistenceService = persistenceService;
        this.storageService = storageService;
        this.accessoryBagService = accessoryBagService;
        this.placedMinions = placedMinions;
        this.skillService = skillService;
        this.trackedProfitService = trackedProfitService;
        this.bazaarProfitTracker = bazaarProfitTracker;
        this.periods = periods;
        this.taskAggregateService = taskAggregateService;
        this.coinCounterService = coinCounterService;
        this.transactionService = transactionService;
        this.backgroundService = backgroundService;
        this.logger = logger;
    }

    /// <summary>
    /// Deletes all data of a player.
    /// </summary>
    /// <param name="playerId">the player name the state is stored under, may be null if unknown</param>
    /// <param name="playerUuid">the minecraft uuid, may be <see cref="Guid.Empty"/> if unknown</param>
    public async Task<DeletionSummary> DeletePlayer(string playerId, Guid playerUuid)
    {
        var summary = new DeletionSummary();
        var hasName = !StateObject.IsAnonymous(playerId);
        if (hasName)
        {
            // the profile ids are part of the storage partition key and only known from the state,
            // so the state has to be read before it is dropped
            var state = await persistenceService.GetStateObject(playerId);
            summary.ProfileIds = ProfileIdsOf(state);
            if (playerUuid == Guid.Empty && state.McInfo != null)
                playerUuid = state.McInfo.Uuid;
            else if (playerUuid != Guid.Empty && state.McInfo != null && state.McInfo.Uuid != Guid.Empty
                && state.McInfo.Uuid != playerUuid)
                throw new CoflnetException("uuid_mismatch",
                    $"The uuid {playerUuid} does not match the uuid {state.McInfo.Uuid} stored for player {playerId}, refusing to delete");
        }
        if (playerUuid != Guid.Empty)
            await periods.CancelPlayer(playerUuid);
        // Keep the profile IDs available until every partition is deleted, including on retry.
        if (playerUuid != Guid.Empty)
            await storageService.DeleteStorage(playerUuid, summary.ProfileIds.Append(Guid.Empty));
        if (hasName)
        {
            await TryDeletePlacedMinions(summary.ProfileIds);
            // evict the live copy first, otherwise the next update would just save it again
            backgroundService.States.TryRemove(playerId, out _);
            await persistenceService.DeleteStateObject(playerId);
            await coinCounterService.DeleteCounters(playerId);
            summary.StateDeleted = true;
        }
        if (playerUuid == Guid.Empty)
        {
            logger.LogWarning("Deleted player state of {playerId} without a uuid, uuid keyed data was kept", playerId);
            return summary;
        }
        summary.PlayerUuid = playerUuid;
        await accessoryBagService.DeleteBag(playerUuid);
        await skillService.DeleteSkills(playerUuid);
        await transactionService.DeletePlayerTransactions(playerUuid);
        await bazaarProfitTracker.DeletePlayer(playerUuid);
        // the profit and task tables store the uuid in its dashless form
        var dashless = playerUuid.ToString("N");
        await trackedProfitService.DeletePlayer(dashless);
        await taskAggregateService.DeletePlayerStats(dashless);
        // gear observations, keyed by the dashless uuid
        await gearObservations.DeletePlayer(playerUuid);
        await DeleteRecommendationData(focusSessions, recommendationPreferences, recommendationPreferenceReader, playerUuid, logger, playerId);
        summary.UuidDataDeleted = true;
        logger.LogInformation("Deleted all data of player {playerId} ({uuid})", playerId, playerUuid);
        return summary;
    }

    private async Task TryDeletePlacedMinions(List<Guid> profileIds)
    {
        try
        {
            await placedMinions.DeleteProfiles(profileIds);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not delete the placed minions of {profiles} profiles, continuing", profileIds.Count);
        }
    }

    /// <summary>The listed profiles plus the current one (a profile not yet listed can already hold data).</summary>
    internal static List<Guid> ProfileIdsOf(StateObject state)
    {
        var ids = state.Profiles?.Select(p => p.Uuid) ?? [];
        var current = state.ExtractedInfo?.CurrentProfileId ?? Guid.Empty;
        return ids.Append(current).Where(u => u != Guid.Empty).Distinct().ToList();
    }

    /// <summary>
    /// The focus session in redis (with its recfocus:name: pointer) and this pod's last-known preference copy first, then the snoozes/disables
    /// (recommendation_prefs), so a failing preference store does not leave the others behind.
    /// </summary>
    internal static async Task DeleteRecommendationData(Recommendations.IFocusSessionStore focusSessions,
        Recommendations.IRecommendationPreferenceStore preferences, Recommendations.RecommendationPreferenceReader reader, Guid playerUuid, ILogger logger,
        string playerName = null)
    {
        await DeleteFocusSessionBestEffort(focusSessions, playerUuid, playerName, logger);
        reader.Forget(playerUuid);
        await preferences.DeletePlayer(playerUuid);
        reader.Forget(playerUuid); // a read during the delete may have remembered the old copy again
    }

    /// <summary>The key expires after 6 h anyway, so a redis error must not fail the deletion (a retry would repeat everything).</summary>
    private static async Task DeleteFocusSessionBestEffort(Recommendations.IFocusSessionStore focusSessions, Guid playerUuid, string playerName, ILogger logger)
    {
        try
        {
            await focusSessions.Delete(playerUuid, StateObject.IsAnonymous(playerName) ? null : playerName);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not delete the focus session of {uuid}, it expires on its own", playerUuid);
        }
    }

    /// <summary>
    /// What a <see cref="DeletePlayer"/> call removed
    /// </summary>
    public class DeletionSummary
    {
        /// <summary>
        /// True when the state blob, its redis mirror and the coin counters were removed
        /// </summary>
        public bool StateDeleted { get; set; }
        /// <summary>
        /// True when the uuid keyed data (storage, accessory bag, skills, transactions, bazaar, profit, tasks, gear observations,
        /// recommendation preferences and focus) was removed
        /// </summary>
        public bool UuidDataDeleted { get; set; }
        /// <summary>
        /// The uuid the data was removed for, <see cref="Guid.Empty"/> if none was known
        /// </summary>
        public Guid PlayerUuid { get; set; }
        /// <summary>
        /// The profiles the stored chests were removed for
        /// </summary>
        public List<Guid> ProfileIds { get; set; } = new();
    }
}
