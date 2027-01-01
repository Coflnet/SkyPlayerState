using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cassandra;
using Cassandra.Data.Linq;
using Cassandra.Mapping;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Merged in-memory view of one (task, statBucket) aggregate, rebuilt from the
/// instance-owned cassandra rows with a 7 day half life decay applied at read.
/// </summary>
public class BucketAggregate
{
    public string TaskName;
    public byte Bucket;
    public double WSeconds;
    public double ResidualCoins;
    public double RareCoins;
    public double WPeriods;
    /// <summary>
    /// Coin value of each period's items at fold time, rare drops and later trimmed items included. The price drift
    /// reference while <see cref="TaskRateOptions.FullValueRates"/> is off.
    /// </summary>
    public double RefItemValue;
    /// <summary>Market value at fold time of exactly the stored item counts, the drift reference of the new mode.</summary>
    public double ItemRefValue;
    /// <summary>
    /// True when a merged row has no complete per item fold values (written before they existed, or by the
    /// backfill), so <see cref="ItemRefValue"/> does not describe the counts and the new mode applies no drift.
    /// </summary>
    public bool LegacyRefValue;
    public Dictionary<string, double> ItemCounts = new();
    public HashSet<string> Contributors = new();
    /// <summary>
    /// Distinct players whose folded periods added to <see cref="RareCoins"/>. Rows written before this was stored
    /// add none, so it can only undercount (see <see cref="TaskEstimator.RareEvidenceScale"/>).
    /// </summary>
    public HashSet<string> RareContributors = new();
    /// <summary>
    /// <see cref="RareCoins"/> per item tag. Rows written before it was stored add none, so its sum can be below
    /// <see cref="RareCoins"/>; the difference is the untraced legacy pool.
    /// </summary>
    public Dictionary<string, double> RareItemCoins = new();
    /// <summary>
    /// Units behind the counted part of <see cref="RareItemCoins"/> (<see cref="RareItemCountedCoins"/>), decayed like
    /// them; the rate re-prices them live (see <see cref="RareRepricing"/>). Rows written before they were stored add none.
    /// </summary>
    public Dictionary<string, double> RareItemCounts = new();
    /// <summary>The part of <see cref="RareItemCoins"/> per tag that came with <see cref="RareItemCounts"/>; the rest counts at face value.</summary>
    public Dictionary<string, double> RareItemCountedCoins = new();
    /// <summary>
    /// The rare pool candidates the task does not declare (see <see cref="TaskPeriodFolder.UndeclaredExpensive"/>): coins
    /// per tag and player, ramp weighted and decayed like <see cref="RareItemCoins"/> but not part of
    /// <see cref="RareCoins"/>. Only the <see cref="PromotedUndeclaredItemCoins"/> count in the rate.
    /// </summary>
    public Dictionary<string, Dictionary<string, double>> UndeclaredPlayerCoins = new();
    /// <summary>Undeclared coins cut off by the per row bounds (see <see cref="UndeclaredPool.Trim"/>): kept, never counted.</summary>
    public double UndeclaredTrimmedCoins;
    /// <summary>
    /// The undeclared tags with independent evidence over all buckets of the task (<see cref="UndeclaredPool.PromoteAll"/>):
    /// they count like declared rare drops, in the rate and in the drops.
    /// </summary>
    public HashSet<string> PromotedUndeclared = new();
    /// <summary>The counted (per player capped, see <see cref="UndeclaredPool"/>) coins of this bucket's promoted tags.</summary>
    public Dictionary<string, double> PromotedUndeclaredItemCoins = new();
    /// <summary>
    /// Weighted, decayed seconds per player uuid, like <see cref="WSeconds"/>. Rows written before it was stored add
    /// none, so it covers only part of <see cref="WSeconds"/> (see <see cref="TopPlayersRate"/>).
    /// </summary>
    public Dictionary<string, double> PlayerSeconds = new();
    /// <summary>
    /// Observed fold time coin value per player uuid, decayed like <see cref="PlayerSeconds"/>: the common items at fold
    /// prices (observed costs included) plus the residual and rare coins of the player's folded periods, without formula
    /// costs and promoted undeclared coins (see <see cref="PlayerTotals"/>).
    /// </summary>
    public Dictionary<string, double> PlayerCoins = new();
    /// <summary>
    /// The event pools per event key (<see cref="EventLootSet.Key"/>): drops of events the task does not own and the seconds
    /// folded while they ran, kept out of the rate above (see <see cref="EventOnlyLoot"/>, <see cref="EventBonuses"/>). Rows
    /// written before the pools existed add none.
    /// </summary>
    public Dictionary<string, EventAggregate> Events = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Distinct players that contributed data to this task+bucket.</summary>
    public int ContributorCount => Contributors.Count;

    /// <summary>The whole undeclared pool per tag, promoted or not, uncapped.</summary>
    public Dictionary<string, double> UndeclaredItemCoins()
        => UndeclaredPlayerCoins.ToDictionary(e => e.Key, e => e.Value.Values.Sum());

    /// <summary>The counted coins of the promoted undeclared tags.</summary>
    public double PromotedUndeclaredCoins => PromotedUndeclaredItemCoins.Values.Sum();

    /// <summary>The rare pool the rate counts: <see cref="RareCoins"/> plus the promoted undeclared coins.</summary>
    public double EffectiveRareCoins => RareCoins + PromotedUndeclaredCoins;

    /// <summary><see cref="EffectiveRareCoins"/> per tag: <see cref="RareItemCoins"/> plus the promoted undeclared tags.</summary>
    public Dictionary<string, double> EffectiveRareItemCoins()
    {
        var result = new Dictionary<string, double>(RareItemCoins);
        foreach (var (tag, coins) in PromotedUndeclaredItemCoins)
            result[tag] = result.GetValueOrDefault(tag) + coins;
        return result;
    }

    /// <summary>
    /// Players behind <see cref="EffectiveRareCoins"/>: <see cref="RareContributors"/> plus those with counted coins of a
    /// promoted tag. Read only: without promoted tags it is <see cref="RareContributors"/> itself.
    /// </summary>
    public HashSet<string> EffectiveRareContributors()
    {
        if (PromotedUndeclaredItemCoins.Count == 0)
            return RareContributors;
        var result = new HashSet<string>(RareContributors);
        foreach (var tag in PromotedUndeclaredItemCoins.Keys)
            result.UnionWith((UndeclaredPlayerCoins.GetValueOrDefault(tag) ?? new()).Where(p => p.Value > 0).Select(p => p.Key));
        return result;
    }
}

/// <summary>Merged, decayed view of how much time and coin value one task accumulated in one zone.</summary>
public class ZoneAggregate
{
    public string Zone;
    public double WSeconds;
    public double Value;
    public HashSet<string> Contributors = new();
}

/// <summary>
/// Per (task, bucket) additive aggregate of coin-equivalent collection data,
/// shared across instances through cassandra. Each instance writes only its own
/// rows (one writer per (day, task, bucket, instance) so no read-modify-write race)
/// and every instance merge-reads all rows to build its estimate view.
/// </summary>
public class TaskAggregateService
{
    private Table<TaskBucketAggregateRow> table;
    private Table<TaskPlayerStatRow> playerTable;
    private Table<TaskZoneAggregateRow> zoneTable;
    private Table<TaskRealizedDailyRow> realizedTable;
    private Table<TaskAchievementProgress> achievementTable;
    private readonly ISession session;
    private readonly ILogger<TaskAggregateService> logger;
    private readonly string instanceId = Environment.MachineName;
    private const int TTL_SECONDS = 1209600; // 14 days
    private const int RealizedTtlSeconds = 2 * 24 * 3600; // the realized ledger only serves "last day" sums
    private const double DecayHalfLifeDays = 7;
    // with a stable instanceId a day partition holds ~tasks*buckets*instances rows (~1.8k);
    // page generously so the merge is one round trip per day even after some instanceId churn.
    private const int MergePageSize = 5000;

    // pending deltas accumulated in memory, flushed to cassandra periodically
    // instance null is this instance; the backfill writes under its own
    private readonly ConcurrentDictionary<(string task, byte bucket, string instance), PendingDelta> pending = new();
    private readonly ConcurrentDictionary<(string task, string zone), PendingZoneDelta> pendingZones = new();
    private readonly SemaphoreSlim flushLock = new(1, 1);

    // merged read snapshot, rebuilt only in the background (never on the request path)
    private Dictionary<(string task, byte bucket), BucketAggregate> snapshot = new();
    private Dictionary<string, Dictionary<string, ZoneAggregate>> zoneSnapshot = new();
    private DateTime snapshotAt = DateTime.MinValue;
    private readonly SemaphoreSlim mergeLock = new(1, 1);
    private int warmupKicked;

    private readonly TaskRegistry registry;
    /// <summary>Instance id of the rows the backfill writes, so it never mixes into a live instance's rows.</summary>
    internal const string BackfillInstanceId = "backfill";

    public TaskAggregateService(ISession session, ILogger<TaskAggregateService> logger, TaskRegistry registry = null)
    {
        this.session = session;
        this.logger = logger;
        this.registry = registry;
    }

    private class PendingDelta
    {
        public double WSeconds, ResidualCoins, RareCoins, WPeriods, RefItemValue;
        /// <summary>set when a contribution came without per item fold values (backfill)</summary>
        public bool RefUnknown;
        public readonly ConcurrentDictionary<string, double> ItemCounts = new();
        public readonly ConcurrentDictionary<string, double> ItemRefValues = new();
        public readonly Dictionary<string, double> RareItemCoins = new();
        /// <summary>units per tag behind <see cref="RareItemCoins"/>, see <see cref="RareTags"/></summary>
        public readonly Dictionary<string, double> RareItemCounts = new();
        /// <summary>the coins of <see cref="RareItemCoins"/> that came with <see cref="RareItemCounts"/></summary>
        public readonly Dictionary<string, double> RareItemCountedCoins = new();
        /// <summary>coins per <see cref="UndeclaredPool.PlayerEntry"/></summary>
        public readonly Dictionary<string, double> UndeclaredPlayerCoins = new();
        public readonly HashSet<string> Players = new();
        public readonly HashSet<string> RarePlayers = new();
        public readonly Dictionary<string, double> PlayerSeconds = new();
        public readonly Dictionary<string, double> PlayerCoins = new();
        /// <summary>see <see cref="EventPool"/></summary>
        public readonly Dictionary<string, double> EventPlayerSeconds = new();
        public readonly Dictionary<string, double> EventItemCounts = new();
        public readonly List<string> TraceIds = new();
        public readonly object gate = new();
    }

    private class PendingZoneDelta
    {
        public double WSeconds, Value, Periods;
        public readonly HashSet<string> Players = new();
        public readonly object gate = new();
    }

    /// <summary>
    /// Add one folded period's share in one zone to the "best spot" aggregate. Only called for periods
    /// the estimate itself folded, with the same ramp weight applied to <paramref name="wSeconds"/>/<paramref name="value"/>.
    /// </summary>
    public void AddZoneContribution(string task, string zone, string playerUuid, double wSeconds, double value)
    {
        if (task == null || string.IsNullOrEmpty(zone))
            return;
        var delta = pendingZones.GetOrAdd((task, zone), _ => new PendingZoneDelta());
        lock (delta.gate)
        {
            delta.WSeconds += wSeconds;
            delta.Value += value;
            delta.Periods += 1;
            if (playerUuid != null)
                delta.Players.Add(playerUuid);
        }
    }

    /// <summary>The not yet flushed (seconds, value, players) of one task and zone, for tests.</summary>
    internal (double wSeconds, double value, int players) PendingZoneForTest(string task, string zone)
    {
        if (!pendingZones.TryGetValue((task, zone), out var delta))
            return (0, 0, 0);
        lock (delta.gate)
            return (delta.WSeconds, delta.Value, delta.Players.Count);
    }

    /// <summary>
    /// Fold one classified, filtered period contribution into the shared aggregate. Amounts are already weighted
    /// by the ramp. <paramref name="refItemValue"/> is the period's whole item value at fold time (see
    /// <see cref="BucketAggregate.RefItemValue"/>), <paramref name="weightedItemRefValues"/> the fold time market value
    /// of each of <paramref name="weightedItemCounts"/>, null when unknown. <paramref name="instance"/> overrides this
    /// instance's row (the backfill). <paramref name="rareItemCoins"/> splits <paramref name="rareCoins"/> by item tag,
    /// <paramref name="rareItemCounts"/> are their weighted units (a tag without one counts at face value),
    /// <paramref name="undeclaredItemCoins"/> are the period's weighted undeclared pool coins (see <see cref="UndeclaredPool"/>).
    /// <paramref name="commonCoins"/> is the fold time value of <paramref name="weightedItemCounts"/> (costs included); with it
    /// the period also adds to the player's totals (see <see cref="PlayerTotals"/>), without it (the backfill) it does not.
    /// </summary>
    public void AddContribution(string task, byte bucket, string playerUuid, double wSeconds,
        Dictionary<string, double> weightedItemCounts, double residualCoins, double rareCoins,
        double refItemValue, Dictionary<string, double> weightedItemRefValues, string traceId, string instance = null,
        Dictionary<string, double> rareItemCoins = null, Dictionary<string, double> undeclaredItemCoins = null,
        Dictionary<string, double> rareItemCounts = null, double? commonCoins = null)
    {
        var delta = pending.GetOrAdd((task, bucket, instance), _ => new PendingDelta());
        lock (delta.gate)
        {
            delta.WSeconds += wSeconds;
            delta.ResidualCoins += residualCoins;
            delta.RareCoins += rareCoins;
            delta.RefItemValue += refItemValue;
            delta.WPeriods += 1;
            if (playerUuid != null)
                delta.Players.Add(playerUuid);
            if (playerUuid != null && rareCoins > 0)
                delta.RarePlayers.Add(playerUuid);
            foreach (var (tag, count) in weightedItemCounts)
                delta.ItemCounts.AddOrUpdate(tag, count, (_, prev) => prev + count);
            AddRefValues(delta, weightedItemRefValues);
            RareRepricing.AddFresh(new RareTags(delta.RareItemCoins, delta.RareItemCounts, delta.RareItemCountedCoins),
                rareItemCoins, rareItemCounts);
            UndeclaredPool.Add(delta.UndeclaredPlayerCoins, undeclaredItemCoins, playerUuid);
            if (playerUuid != null && commonCoins is { } common)
                PlayerTotals.Add(delta.PlayerSeconds, delta.PlayerCoins, playerUuid, wSeconds, common + residualCoins + rareCoins);
            if (traceId != null && delta.TraceIds.Count < 5)
                delta.TraceIds.Add(traceId);
        }
    }

    /// <summary>
    /// Adds only to the undeclared pool (see <see cref="UndeclaredPool"/>): a period whose rate data is not folded (an
    /// AFK or leftover period), but whose weighted <paramref name="undeclaredItemCoins"/> must not be lost. No seconds,
    /// periods or players are added.
    /// </summary>
    public void AddUndeclared(string task, byte bucket, string playerUuid, Dictionary<string, double> undeclaredItemCoins)
    {
        var delta = pending.GetOrAdd((task, bucket, null), _ => new PendingDelta());
        lock (delta.gate)
            UndeclaredPool.Add(delta.UndeclaredPlayerCoins, undeclaredItemCoins, playerUuid);
    }

    /// <summary>
    /// Adds a folded period's event shares (see <see cref="EventCapture"/>) times the ramp <paramref name="weight"/> to the
    /// event pools of the task and bucket. Called with the same weight as the period's <see cref="AddContribution"/>.
    /// </summary>
    public void AddEventContribution(string task, byte bucket, string playerUuid, IReadOnlyCollection<EventShare> shares,
        double weight)
    {
        if (task == null || shares == null || shares.Count == 0 || weight <= 0)
            return;
        var delta = pending.GetOrAdd((task, bucket, null), _ => new PendingDelta());
        lock (delta.gate)
            EventPool.Add(delta.EventPlayerSeconds, delta.EventItemCounts, playerUuid, shares, weight);
    }

    /// <summary>Adds per item fold values to the delta, or marks its reference unknown when there are none. Under its gate.</summary>
    private static void AddRefValues(PendingDelta delta, Dictionary<string, double> weightedItemRefValues)
    {
        if (weightedItemRefValues == null)
        {
            delta.RefUnknown = true;
            return;
        }
        foreach (var (tag, value) in weightedItemRefValues)
            delta.ItemRefValues.AddOrUpdate(tag, value, (_, prev) => prev + value);
    }

    /// <summary>The not yet flushed contribution of one task over all buckets (wSeconds, item counts), for tests.</summary>
    internal (double wSeconds, Dictionary<string, double> itemCounts) PendingForTest(string task)
    {
        var seconds = 0.0;
        var items = new Dictionary<string, double>();
        foreach (var (_, delta) in pending.Where(p => p.Key.task == task))
            lock (delta.gate)
            {
                seconds += delta.WSeconds;
                foreach (var (tag, count) in delta.ItemCounts)
                    items[tag] = items.GetValueOrDefault(tag) + count;
            }
        return (seconds, items);
    }

    /// <summary>
    /// Flush accumulated in-memory deltas to this instance's cassandra rows.
    /// Called on a timer (every ~60s).
    /// </summary>
    public async Task Flush()
    {
        if (pending.IsEmpty && pendingZones.IsEmpty)
            return;
        await flushLock.WaitAsync();
        try
        {
            if (!pending.IsEmpty)
                await FlushBuckets();
            if (!pendingZones.IsEmpty)
                await FlushZones();
        }
        finally
        {
            flushLock.Release();
        }
    }

    private async Task FlushBuckets()
    {
        if (table == null)
            await Setup();
        var dayBucket = DateTime.UtcNow.Date;
        foreach (var key in pending.Keys.ToList())
        {
            if (!pending.TryRemove(key, out var delta))
                continue;
            var row = ToRow(key, delta, dayBucket);
            try
            {
                // read existing own row for today and add to it (single writer, no race)
                var bucketInt = (int)key.bucket;
                var rowInstance = row.InstanceId;
                var existing = (await table!.Where(r =>
                    r.DayBucket == dayBucket && r.TaskName == key.task && r.Bucket == bucketInt && r.InstanceId == rowInstance)
                    .ExecuteAsync()).FirstOrDefault();
                MergeIntoRow(row, existing, RowItemLimit, TrimRules.For(registry?.GetByName(key.task) as MethodTask));
                await InsertCommand(table!, row).ExecuteAsync();
            }
            catch (Exception e)
            {
                logger.LogError(e, "failed to flush aggregate {task}/{bucket}", key.task, key.bucket);
            }
        }
    }

    /// <summary>The write of one day row, with the row TTL.</summary>
    internal static CqlCommand InsertCommand(Table<TaskBucketAggregateRow> table, TaskBucketAggregateRow row)
        => table.Insert(row).SetTTL(TTL_SECONDS);

    /// <summary>Items kept per day row besides the costs, bounds the row size.</summary>
    internal const int RowItemLimit = 20;

    private TaskBucketAggregateRow ToRow((string task, byte bucket, string instance) key, PendingDelta delta, DateTime dayBucket)
    {
        lock (delta.gate)
        {
            return new TaskBucketAggregateRow
            {
                DayBucket = dayBucket,
                TaskName = key.task,
                Bucket = key.bucket,
                InstanceId = key.instance ?? instanceId,
                WSeconds = delta.WSeconds,
                ResidualCoins = delta.ResidualCoins,
                RareCoins = delta.RareCoins,
                WPeriods = delta.WPeriods,
                RefItemValue = delta.RefItemValue,
                ItemCounts = new Dictionary<string, double>(delta.ItemCounts),
                ItemRefValues = delta.RefUnknown ? null : new Dictionary<string, double>(delta.ItemRefValues),
                Players = new HashSet<string>(delta.Players),
                RarePlayers = new HashSet<string>(delta.RarePlayers),
                RareItemCoins = new Dictionary<string, double>(delta.RareItemCoins),
                RareItemCounts = new Dictionary<string, double>(delta.RareItemCounts),
                RareItemCountedCoins = new Dictionary<string, double>(delta.RareItemCountedCoins),
                UndeclaredPlayerCoins = new Dictionary<string, double>(delta.UndeclaredPlayerCoins),
                PlayerSeconds = new Dictionary<string, double>(delta.PlayerSeconds),
                PlayerCoins = new Dictionary<string, double>(delta.PlayerCoins),
                EventPlayerSeconds = new Dictionary<string, double>(delta.EventPlayerSeconds),
                EventItemCounts = new Dictionary<string, double>(delta.EventItemCounts),
                LastFoldTraceIds = delta.TraceIds.ToList()
            };
        }
    }

    /// <summary>The not yet flushed row of one task and bucket, as <see cref="FlushBuckets"/> would build it, for tests.</summary>
    internal TaskBucketAggregateRow PendingRowForTest(string task, byte bucket, string instance = null)
        => pending.TryGetValue((task, bucket, instance), out var delta)
            ? ToRow((task, bucket, instance), delta, DateTime.UtcNow.Date)
            : null;

    /// <summary>
    /// Adds this instance's <paramref name="existing"/> row of the day to the flushed <paramref name="row"/> and
    /// trims it. A row with per item fold values keeps the costs plus the <paramref name="limit"/> most valuable
    /// items and their values. A row without them (written before they existed, or by the backfill) stays without
    /// them and is trimmed by count. <see cref="TaskBucketAggregateRow.RefItemValue"/> is only summed, as before.
    /// </summary>
    internal static void MergeIntoRow(TaskBucketAggregateRow row, TaskBucketAggregateRow existing, int limit,
        TrimRules rules = null)
    {
        rules ??= TrimRules.None;
        var refKnown = row.ItemRefValues != null
            && (existing == null || !IsLegacyRef(existing.ItemCounts, existing.ItemRefValues));
        if (existing != null)
            AddExisting(row, existing);
        TrimRareItems(row);
        UndeclaredPool.Trim(row);
        if (!refKnown)
        {
            TrimLegacyRow(row, limit, rules);
            return;
        }
        if (existing?.ItemRefValues != null)
            AddInto(row.ItemRefValues, existing.ItemRefValues);
        TrimRow(row, limit, rules);
    }

    private static void TrimLegacyRow(TaskBucketAggregateRow row, int limit, TrimRules rules)
    {
        row.ItemRefValues = null;
        if (row.ItemCounts.Count > limit)
            // trimmed by count as before, except that a run counter is always kept
            row.ItemCounts = KeepCostsAndTop(row.ItemCounts, limit, tag => PseudoItems.IsRunCounter(tag) ? 1 : 0,
                rules.KeepTagOf(row.ItemCounts));
    }

    private static void AddExisting(TaskBucketAggregateRow row, TaskBucketAggregateRow existing)
    {
        row.WSeconds += existing.WSeconds;
        row.ResidualCoins += existing.ResidualCoins;
        row.RareCoins += existing.RareCoins;
        row.WPeriods += existing.WPeriods;
        row.RefItemValue += existing.RefItemValue;
        if (existing.ItemCounts != null)
            AddInto(row.ItemCounts, existing.ItemCounts);
        if (existing.Players != null)
            row.Players.UnionWith(existing.Players);
        if (existing.RarePlayers != null)
            (row.RarePlayers ??= new()).UnionWith(existing.RarePlayers);
        RareRepricing.AddStored(RareTags.Of(row), RareTags.Of(existing), 1);
        UndeclaredPool.AddExisting(row, existing);
        row.PlayerSeconds = PlayerTotals.Sum(row.PlayerSeconds, existing.PlayerSeconds);
        row.PlayerCoins = PlayerTotals.Sum(row.PlayerCoins, existing.PlayerCoins);
        row.EventPlayerSeconds = PlayerTotals.Sum(row.EventPlayerSeconds, existing.EventPlayerSeconds);
        row.EventItemCounts = PlayerTotals.Sum(row.EventItemCounts, existing.EventItemCounts);
    }

    /// <summary>
    /// Rare tags kept per day row (and player row). A rare pool rarely holds more; the coins of a trimmed tag stay in the
    /// pool, untraced, and its count goes with the tag.
    /// </summary>
    internal const int RareItemLimit = 40;

    private static void TrimRareItems(TaskBucketAggregateRow row)
        => RareRepricing.Trimmed(RareTags.Of(row), RareItemLimit).WriteTo(row);

    private static void TrimRow(TaskBucketAggregateRow row, int limit, TrimRules rules)
    {
        if (row.ItemCounts.Count > limit)
            row.ItemCounts = KeepCostsAndTop(row.ItemCounts, limit,
                rules.RankValue(row.ItemCounts, row.ItemRefValues), rules.KeepTagOf(row.ItemCounts));
        row.ItemRefValues = row.ItemCounts.Keys.ToDictionary(tag => tag, tag => row.ItemRefValues.GetValueOrDefault(tag));
    }

    internal static void AddInto(Dictionary<string, double> target, Dictionary<string, double> source)
    {
        foreach (var (tag, value) in source)
            target[tag] = target.GetValueOrDefault(tag) + value;
    }

    /// <summary>
    /// True for a row without complete per item fold values: written before they existed or by the backfill, or a
    /// count without a value. Such values do not describe the counts, so they can not be a drift reference.
    /// </summary>
    internal static bool IsLegacyRef(Dictionary<string, double> itemCounts, Dictionary<string, double> itemRefValues)
    {
        if (itemCounts == null || itemCounts.Count == 0)
            return false;
        if (itemRefValues == null || itemRefValues.Count == 0)
            return itemCounts.Values.Any(c => c != 0);
        return itemCounts.Keys.Any(tag => !itemRefValues.ContainsKey(tag));
    }

    /// <summary>Same single writer day-row pattern as the bucket rows, for the per (task, zone) "best spot" data.</summary>
    private async Task FlushZones()
    {
        try
        {
            if (zoneTable == null)
                await SetupZones();
        }
        catch (Exception e)
        {
            logger.LogError(e, "failed to set up the task zone aggregate table");
            return; // keep the pending deltas, retried next flush
        }
        var dayBucket = DateTime.UtcNow.Date;
        foreach (var key in pendingZones.Keys.ToList())
        {
            if (!pendingZones.TryRemove(key, out var delta))
                continue;
            TaskZoneAggregateRow row;
            lock (delta.gate)
            {
                row = new TaskZoneAggregateRow
                {
                    DayBucket = dayBucket,
                    TaskName = key.task,
                    Zone = key.zone,
                    InstanceId = instanceId,
                    WSeconds = delta.WSeconds,
                    Value = delta.Value,
                    Periods = delta.Periods,
                    Players = new HashSet<string>(delta.Players)
                };
            }
            try
            {
                var existing = (await zoneTable!.Where(r =>
                    r.DayBucket == dayBucket && r.TaskName == key.task && r.Zone == key.zone && r.InstanceId == instanceId)
                    .ExecuteAsync()).FirstOrDefault();
                if (existing != null)
                {
                    row.WSeconds += existing.WSeconds;
                    row.Value += existing.Value;
                    row.Periods += existing.Periods;
                    if (existing.Players != null)
                        row.Players.UnionWith(existing.Players);
                }
                await zoneTable!.Insert(row).SetTTL(TTL_SECONDS).ExecuteAsync();
            }
            catch (Exception e)
            {
                logger.LogError(e, "failed to flush zone aggregate {task}/{zone}", key.task, key.zone);
            }
        }
    }

    /// <summary>Replaces the zone read snapshot, for tests.</summary>
    internal void SetZoneSnapshotForTest(Dictionary<string, Dictionary<string, ZoneAggregate>> s) => zoneSnapshot = s;

    /// <summary>Last merged per task, per zone view; never touches cassandra (see <see cref="GetSnapshot"/>).</summary>
    public Dictionary<string, Dictionary<string, ZoneAggregate>> GetZoneSnapshot() => zoneSnapshot;

    /// <summary>
    /// Keeps every negative entry (costs, bounded by the declared cost tags) plus <paramref name="limit"/> positive
    /// entries: <paramref name="keepTag"/> first, then the highest <paramref name="valueOf"/>, ties by count.
    /// Ranking by count alone let cheap bulk blocks (cobblestone, hard stone) push out the valuable low count drops.
    /// </summary>
    internal static Dictionary<string, double> KeepCostsAndTop(Dictionary<string, double> counts, int limit,
        Func<string, double> valueOf = null, string keepTag = null)
        => counts.Where(e => e.Value < 0)
            .Concat(counts.Where(e => e.Value >= 0)
                .OrderByDescending(e => e.Key == keepTag)
                .ThenByDescending(e => valueOf?.Invoke(e.Key) ?? 0)
                .ThenByDescending(e => e.Value)
                .Take(limit))
            .ToDictionary(e => e.Key, e => e.Value);

    /// <summary>False until the first merge finished: before that <see cref="GetSnapshot"/> is empty and estimates are formula-only.</summary>
    public bool IsSnapshotWarm => snapshotAt != DateTime.MinValue;

    /// <summary>Replaces the read snapshot, for tests.</summary>
    internal void SetSnapshotForTest(Dictionary<(string task, byte bucket), BucketAggregate> s)
    {
        UndeclaredPool.PromoteAll(s);
        snapshot = s;
        snapshotAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Returns the last snapshot built by the background <see cref="RefreshSnapshot"/>.
    /// This is a non-blocking, allocation-free read: it never touches cassandra, so the
    /// request path (and the fold path) can never stall behind a slow merge. The snapshot
    /// is at most one refresh interval (~60s) stale, which is well within the estimate's
    /// tolerance. Empty until the first background refresh completes, in which case the
    /// estimator simply degrades to the formula tier. The first call kicks a one-off warm
    /// up so a fresh pod does not have to wait for the flusher's initial delay.
    /// </summary>
    public Dictionary<(string task, byte bucket), BucketAggregate> GetSnapshot()
    {
        if (snapshotAt == DateTime.MinValue && System.Threading.Interlocked.Exchange(ref warmupKicked, 1) == 0)
            _ = Task.Run(RefreshSnapshot);
        return snapshot;
    }

    /// <summary>
    /// Merge-read all instances' rows over the last 8 days, applying read time decay,
    /// into the in-memory snapshot. Called only from the background flusher (and once at
    /// warm up) so no caller ever awaits the merge. Concurrent invocations are coalesced.
    /// </summary>
    public async Task RefreshSnapshot()
    {
        if (!await mergeLock.WaitAsync(0))
            return; // a refresh is already running; skip this tick
        try
        {
            if (table == null)
                await Setup();
            var startedAt = DateTime.UtcNow;
            var merged = new Dictionary<(string, byte), BucketAggregate>();
            var now = DateTime.UtcNow.Date;
            for (int dayOffset = 0; dayOffset < 8; dayOffset++)
            {
                var day = now.AddDays(-dayOffset);
                var weight = Math.Pow(0.5, dayOffset / DecayHalfLifeDays);
                var rows = (await table!.Where(r => r.DayBucket == day).SetPageSize(MergePageSize).ExecuteAsync()).ToList();
                foreach (var row in rows)
                    MergeDayRow(merged, row, weight);
            }
            UndeclaredPool.PromoteAll(merged);
            snapshot = merged;
            snapshotAt = DateTime.UtcNow;
            await RefreshZoneSnapshot();
            var elapsed = DateTime.UtcNow - startedAt;
            if (elapsed > TimeSpan.FromSeconds(10))
                logger.LogWarning("task aggregate merge took {seconds:0.0}s for {keys} task/bucket keys - check task_bucket_aggregates partition size (instanceId churn)", elapsed.TotalSeconds, merged.Count);
        }
        catch (Exception e)
        {
            logger.LogError(e, "failed to merge task aggregates");
        }
        finally
        {
            mergeLock.Release();
        }
    }

    /// <summary>
    /// Adds one day row to the aggregate of its task and bucket in <paramref name="merged"/>. A retired task's row counts
    /// for its successor (see <see cref="RetiredTasks"/>); rows from before a task's reset are skipped.
    /// </summary>
    internal static void MergeDayRow(Dictionary<(string, byte), BucketAggregate> merged, TaskBucketAggregateRow row, double weight)
    {
        var taskName = RetiredTasks.Current(row.TaskName);
        if (TaskDataResets.IsBeforeReset(taskName, row.DayBucket))
            return;
        var bucket = RetiredTasks.BucketOf(row.TaskName, row.Bucket);
        var key = (taskName, bucket);
        if (!merged.TryGetValue(key, out var agg))
            merged[key] = agg = new BucketAggregate { TaskName = taskName, Bucket = bucket };
        AddRow(agg, row, weight);
    }

    /// <summary>Adds one day row, scaled by its decay <paramref name="weight"/>, to the merged aggregate.</summary>
    internal static void AddRow(BucketAggregate agg, TaskBucketAggregateRow row, double weight)
    {
        agg.WSeconds += row.WSeconds * weight;
        agg.ResidualCoins += row.ResidualCoins * weight;
        agg.RareCoins += row.RareCoins * weight;
        agg.WPeriods += row.WPeriods * weight;
        agg.RefItemValue += row.RefItemValue * weight;
        agg.ItemRefValue += (row.ItemRefValues?.Values.Sum() ?? 0) * weight;
        agg.LegacyRefValue |= IsLegacyRef(row.ItemCounts, row.ItemRefValues);
        if (row.ItemCounts != null)
            foreach (var (tag, count) in row.ItemCounts)
                agg.ItemCounts[tag] = agg.ItemCounts.GetValueOrDefault(tag) + count * weight;
        if (row.Players != null)
            agg.Contributors.UnionWith(row.Players);
        if (row.RarePlayers != null)
            agg.RareContributors.UnionWith(row.RarePlayers);
        RareRepricing.AddStored(RareTags.Of(agg), RareTags.Of(row), weight);
        UndeclaredPool.AddRow(agg, row, weight);
        PlayerTotals.AddInto(agg.PlayerSeconds, row.PlayerSeconds, weight);
        PlayerTotals.AddInto(agg.PlayerCoins, row.PlayerCoins, weight);
        EventPool.AddRow(agg, row, weight);
    }

    /// <summary>
    /// Adds one zone row, scaled by its decay <paramref name="weight"/>, to the aggregate of its task and zone in
    /// <paramref name="merged"/>. Same rules as <see cref="MergeDayRow"/>: retired task names count for their successor,
    /// rows from before a task's reset are skipped.
    /// </summary>
    internal static void MergeZoneRow(Dictionary<string, Dictionary<string, ZoneAggregate>> merged, TaskZoneAggregateRow row, double weight)
    {
        var taskName = RetiredTasks.Current(row.TaskName);
        if (TaskDataResets.IsBeforeReset(taskName, row.DayBucket))
            return;
        if (!merged.TryGetValue(taskName, out var zones))
            merged[taskName] = zones = new();
        if (!zones.TryGetValue(row.Zone, out var agg))
            zones[row.Zone] = agg = new ZoneAggregate { Zone = row.Zone };
        agg.WSeconds += row.WSeconds * weight;
        agg.Value += row.Value * weight;
        if (row.Players != null)
            agg.Contributors.UnionWith(row.Players);
    }

    /// <summary>Merge-reads the zone rows of the last 8 days with the same 7 day half life decay. A failure keeps the previous zone snapshot.</summary>
    private async Task RefreshZoneSnapshot()
    {
        try
        {
            if (zoneTable == null)
                await SetupZones();
            var merged = new Dictionary<string, Dictionary<string, ZoneAggregate>>();
            var now = DateTime.UtcNow.Date;
            for (int dayOffset = 0; dayOffset < 8; dayOffset++)
            {
                var day = now.AddDays(-dayOffset);
                var weight = Math.Pow(0.5, dayOffset / DecayHalfLifeDays);
                var rows = (await zoneTable!.Where(r => r.DayBucket == day).SetPageSize(MergePageSize).ExecuteAsync()).ToList();
                foreach (var row in rows)
                    MergeZoneRow(merged, row, weight);
            }
            zoneSnapshot = merged;
        }
        catch (Exception e)
        {
            logger.LogError(e, "failed to merge task zone aggregates");
        }
    }

    // ── Per player rolled up stats ──

    public virtual async Task UpsertPlayerStat(TaskPlayerStatRow row)
    {
        if (playerTable == null)
            await Setup();
        await playerTable!.Insert(row).SetTTL(TTL_SECONDS).ExecuteAsync();
    }

    public virtual async Task<TaskPlayerStatRow> GetPlayerStat(string playerUuid, string task)
    {
        if (playerTable == null)
            await Setup();
        return (await playerTable!.Where(r => r.PlayerUuid == playerUuid && r.TaskName == task).ExecuteAsync()).FirstOrDefault();
    }

    public async Task<List<TaskPlayerStatRow>> GetPlayerStats(string playerUuid)
    {
        if (playerTable == null)
            await Setup();
        return (await playerTable!.Where(r => r.PlayerUuid == playerUuid).ExecuteAsync()).ToList();
    }

    private async Task<Table<TaskAchievementProgress>> AchievementTable()
    {
        if (achievementTable != null)
            return achievementTable;
        var mapping = new MappingConfiguration().Define(new Map<TaskAchievementProgress>()
            .TableName("task_achievement_progress").PartitionKey(r => r.PlayerUuid));
        var created = new Table<TaskAchievementProgress>(session, mapping);
        await created.CreateIfNotExistsAsync();
        return achievementTable = created;
    }

    internal virtual async Task RecordAchievementProgress(string playerUuid, DateTime start, DateTime end, IReadOnlyCollection<string> methods)
    {
        if (methods.Count == 0 || !Guid.TryParse(playerUuid, out var uuid) || uuid == Guid.Empty)
            return;
        var key = uuid.ToString("N");
        var table = await AchievementTable();
        var progress = (await table.Where(r => r.PlayerUuid == key).SetConsistencyLevel(ConsistencyLevel.LocalQuorum).ExecuteAsync()).FirstOrDefault()
            ?? new TaskAchievementProgress { PlayerUuid = key };
        // PeriodQueue serializes folds per player. Read and write at quorum so the next fold sees the previous total.
        if (progress.Record(start, end, methods))
            await table.Insert(progress).SetConsistencyLevel(ConsistencyLevel.LocalQuorum).ExecuteAsync();
    }

    public async Task<IReadOnlyCollection<Models.Achievement>> GetTaskAchievements(Guid uuid)
    {
        var table = await AchievementTable();
        var key = uuid.ToString("N");
        var progress = (await table.Where(r => r.PlayerUuid == key).SetConsistencyLevel(ConsistencyLevel.LocalQuorum).ExecuteAsync()).FirstOrDefault();
        return progress?.Unlocked() ?? Array.Empty<Models.Achievement>();
    }

    /// <summary>
    /// Drops the per player task stats. The day bucket aggregates the player was folded into still
    /// list the uuid in their Players set and hold their seconds and coins in the PlayerSeconds/PlayerCoins maps, but those
    /// rows are written with a 14 day TTL and no further deltas arrive for a deleted player, so the last trace expires on its own.
    /// </summary>
    public async Task DeletePlayerStats(string playerUuid)
    {
        if (playerTable == null)
            await Setup();
        await playerTable!.Where(r => r.PlayerUuid == playerUuid).Delete().ExecuteAsync();
        var achievements = await AchievementTable();
        await achievements.Where(r => r.PlayerUuid == playerUuid).Delete().SetConsistencyLevel(ConsistencyLevel.LocalQuorum).ExecuteAsync();
    }

    // ── Realized value ledger (what folded periods actually earned, for per user profit stats) ──

    /// <summary>Appends one realized fold value to the player's short lived ledger.</summary>
    public virtual async Task AddRealized(string playerUuid, string task, DateTime foldTime, long value)
    {
        if (realizedTable == null)
            await SetupRealized();
        var row = new TaskRealizedDailyRow { PlayerUuid = playerUuid, FoldTime = foldTime, Task = task, Value = value };
        await realizedTable!.Insert(row).SetTTL(RealizedTtlSeconds).ExecuteAsync();
    }

    /// <summary>Ledger rows of a player with <c>from &lt;= fold_time &lt;= to</c>.</summary>
    public virtual async Task<List<TaskRealizedDailyRow>> GetRealized(string playerUuid, DateTime from, DateTime to)
    {
        if (realizedTable == null)
            await SetupRealized();
        return (await realizedTable!
            .Where(r => r.PlayerUuid == playerUuid && r.FoldTime >= from && r.FoldTime <= to)
            .ExecuteAsync()).ToList();
    }

    private async Task SetupRealized()
    {
        var mapping = new MappingConfiguration().Define(new Map<TaskRealizedDailyRow>()
            .TableName("task_realized_daily")
            .PartitionKey(r => r.PlayerUuid)
            .ClusteringKey(r => r.FoldTime, SortOrder.Descending)
            .ClusteringKey(r => r.Task));
        var created = new Table<TaskRealizedDailyRow>(session, mapping);
        await created.CreateIfNotExistsAsync();
        realizedTable = created;
    }

    private async Task SetupZones()
    {
        var zoneMapping = new MappingConfiguration().Define(new Map<TaskZoneAggregateRow>()
            .TableName("task_zone_aggregates")
            .PartitionKey(r => r.DayBucket)
            .ClusteringKey(r => r.TaskName)
            .ClusteringKey(r => r.Zone)
            .ClusteringKey(r => r.InstanceId));
        var created = new Table<TaskZoneAggregateRow>(session, zoneMapping);
        await created.CreateIfNotExistsAsync();
        zoneTable = created;
    }

    /// <summary>
    /// Mapping of the day rows. The per player maps and the event pools are frozen: every flush rewrites them whole, and a
    /// frozen map is one cell instead of a collection tombstone plus one cell per player in the day partition.
    /// </summary>
    internal static MappingConfiguration BucketMapping() => new MappingConfiguration().Define(BucketMap());

    /// <summary>The day row map of <see cref="BucketMapping"/>.</summary>
    internal static Map<TaskBucketAggregateRow> BucketMap()
        => new Map<TaskBucketAggregateRow>()
            .TableName("task_bucket_aggregates")
            .PartitionKey(r => r.DayBucket)
            .ClusteringKey(r => r.TaskName)
            .ClusteringKey(r => r.Bucket)
            .ClusteringKey(r => r.InstanceId)
            .Column(r => r.PlayerSeconds, c => c.AsFrozen())
            .Column(r => r.PlayerCoins, c => c.AsFrozen())
            .Column(r => r.EventPlayerSeconds, c => c.AsFrozen())
            .Column(r => r.EventItemCounts, c => c.AsFrozen());

    /// <summary>CQL type of the frozen per player maps (see <see cref="BucketMapping"/>).</summary>
    internal const string FrozenPlayerMapType = "frozen<map<text, double>>";

    private async Task Setup()
    {
        var created = new Table<TaskBucketAggregateRow>(session, BucketMapping());
        await created.CreateIfNotExistsAsync();
        await AddColumnIfMissing("task_bucket_aggregates", "itemrefvalues", "map<text, double>");
        await AddColumnIfMissing("task_bucket_aggregates", "rareplayers", "set<text>");
        await AddColumnIfMissing("task_bucket_aggregates", "rareitemcoins", "map<text, double>");
        await AddColumnIfMissing("task_bucket_aggregates", "rareitemcounts", "map<text, double>");
        await AddColumnIfMissing("task_bucket_aggregates", "rareitemcountedcoins", "map<text, double>");
        await AddColumnIfMissing("task_bucket_aggregates", "undeclaredplayercoins", "map<text, double>");
        await AddColumnIfMissing("task_bucket_aggregates", "undeclaredtrimmedcoins", "double");
        await AddColumnIfMissing("task_bucket_aggregates", "playerseconds", FrozenPlayerMapType);
        await AddColumnIfMissing("task_bucket_aggregates", "playercoins", FrozenPlayerMapType);
        await AddColumnIfMissing("task_bucket_aggregates", "eventplayerseconds", FrozenPlayerMapType);
        await AddColumnIfMissing("task_bucket_aggregates", "eventitemcounts", FrozenPlayerMapType);

        var playerMapping = new MappingConfiguration().Define(new Map<TaskPlayerStatRow>()
            .TableName("task_player_stats")
            .PartitionKey(r => r.PlayerUuid)
            .ClusteringKey(r => r.TaskName));
        var createdPlayers = new Table<TaskPlayerStatRow>(session, playerMapping);
        await createdPlayers.CreateIfNotExistsAsync();
        await AddColumnIfMissing("task_player_stats", "itemrefvalues", "map<text, double>");
        await AddColumnIfMissing("task_player_stats", "rareitemcoins", "map<text, double>");
        await AddColumnIfMissing("task_player_stats", "rareitemcounts", "map<text, double>");
        await AddColumnIfMissing("task_player_stats", "rareitemcountedcoins", "map<text, double>");
        table = created;
        playerTable = createdPlayers;
    }

    /// <summary>
    /// Adds a column that tables created before it existed lack. Pods start at the same time, so a
    /// concurrent add of the same column by another pod is not an error.
    /// </summary>
    private async Task AddColumnIfMissing(string tableName, string column, string type)
    {
        if (await HasColumn(tableName, column))
            return;
        try
        {
            await session.ExecuteAsync(new SimpleStatement($"ALTER TABLE {tableName} ADD {column} {type};"));
        }
        catch (InvalidQueryException)
        {
            if (!await HasColumn(tableName, column))
                throw;
        }
    }

    private async Task<bool> HasColumn(string tableName, string column)
    {
        var rows = await session.ExecuteAsync(new SimpleStatement(
            "SELECT column_name FROM system_schema.columns WHERE keyspace_name = ? AND table_name = ? AND column_name = ?;",
            session.Keyspace, tableName, column));
        return rows.FirstOrDefault() != null;
    }
}

public class TaskBucketAggregateRow
{
    public DateTime DayBucket { get; set; }
    public string TaskName { get; set; }
    // stored as cassandra int; the driver has no CLR byte mapping
    public int Bucket { get; set; }
    public string InstanceId { get; set; }
    public double WSeconds { get; set; }
    public double ResidualCoins { get; set; }
    public double RareCoins { get; set; }
    public double WPeriods { get; set; }
    public double RefItemValue { get; set; }
    public Dictionary<string, double> ItemCounts { get; set; } = new();
    /// <summary>fold time coin value of each stored item count; null on rows written before it existed</summary>
    public Dictionary<string, double> ItemRefValues { get; set; } = new();
    public HashSet<string> Players { get; set; } = new();
    /// <summary>players whose periods added rare coins; null on rows written before it existed</summary>
    public HashSet<string> RarePlayers { get; set; } = new();
    /// <summary>rare pool coins per item tag; null on rows written before it existed</summary>
    public Dictionary<string, double> RareItemCoins { get; set; } = new();
    /// <summary>
    /// units per tag behind <see cref="RareItemCoins"/>, re-priced live at read; a tag without one counts at face value
    /// (see <see cref="RareRepricing"/>). Null on rows written before it existed
    /// </summary>
    public Dictionary<string, double> RareItemCounts { get; set; } = new();
    /// <summary>
    /// the coins of <see cref="RareItemCoins"/> per tag that came with <see cref="RareItemCounts"/>; coins beyond them (added
    /// by code without counts) count at face value. Null on rows written before it existed
    /// </summary>
    public Dictionary<string, double> RareItemCountedCoins { get; set; } = new();
    /// <summary>undeclared pool coins per "TAG|player" (<see cref="UndeclaredPool.PlayerEntry"/>); null on rows written before it existed</summary>
    public Dictionary<string, double> UndeclaredPlayerCoins { get; set; } = new();
    /// <summary>undeclared coins cut off by <see cref="UndeclaredPool.Trim"/>, never counted; null on rows written before it existed</summary>
    public double? UndeclaredTrimmedCoins { get; set; }
    /// <summary>weighted seconds per player uuid (see <see cref="PlayerTotals"/>); null on rows written before it existed</summary>
    public Dictionary<string, double> PlayerSeconds { get; set; } = new();
    /// <summary>fold time coin value per player uuid (see <see cref="PlayerTotals"/>); null on rows written before it existed</summary>
    public Dictionary<string, double> PlayerCoins { get; set; } = new();
    /// <summary>
    /// weighted seconds folded while an event ran, per "eventKey|player" (see <see cref="EventPool"/>); null on rows written
    /// before it existed
    /// </summary>
    public Dictionary<string, double> EventPlayerSeconds { get; set; } = new();
    /// <summary>weighted counts of event drops kept out of the rate, per "eventKey|TAG"; null on rows written before it existed</summary>
    public Dictionary<string, double> EventItemCounts { get; set; } = new();
    public List<string> LastFoldTraceIds { get; set; } = new();
}

/// <summary>One instance's contribution to a (day, task, zone) of the "best spot" data.</summary>
public class TaskZoneAggregateRow
{
    public DateTime DayBucket { get; set; }
    public string TaskName { get; set; }
    public string Zone { get; set; }
    public string InstanceId { get; set; }
    public double WSeconds { get; set; }
    public double Value { get; set; }
    public double Periods { get; set; }
    public HashSet<string> Players { get; set; } = new();
}

/// <summary>One realized fold value (coins, net of costs) of a player's task period.</summary>
public class TaskRealizedDailyRow
{
    public string PlayerUuid { get; set; }
    public DateTime FoldTime { get; set; }
    public string Task { get; set; }
    public long Value { get; set; }
}

public class TaskPlayerStatRow
{
    public string PlayerUuid { get; set; }
    public string TaskName { get; set; }
    public double WSeconds { get; set; }
    public double ResidualCoins { get; set; }
    public double RareCoins { get; set; }
    public double RefItemValue { get; set; }
    public Dictionary<string, double> ItemCounts { get; set; } = new();
    /// <summary>decayed fold time coin value of each stored item count; null on rows written before it existed</summary>
    public Dictionary<string, double> ItemRefValues { get; set; }
    /// <summary>decayed <see cref="RareCoins"/> per rare tag; null on rows written before it existed (all untraced)</summary>
    public Dictionary<string, double> RareItemCoins { get; set; }
    /// <summary>decayed units behind <see cref="RareItemCoins"/> (see <see cref="RareRepricing"/>); null on rows written before it existed</summary>
    public Dictionary<string, double> RareItemCounts { get; set; }
    /// <summary>decayed coins of <see cref="RareItemCoins"/> that came with <see cref="RareItemCounts"/>; null on rows written before it existed</summary>
    public Dictionary<string, double> RareItemCountedCoins { get; set; }
    /// <summary>decayed cumulative minutes on the task, drives the personal blend ramp</summary>
    public double CumulativeMinutes { get; set; }
    public DateTime LastFold { get; set; }
}

/// <summary>
/// What trimming a row needs besides the row: the value of non market tags (powder, pseudo tags, see
/// <see cref="CoinValueRegistry.TryGetNonMarketValue"/>), which the market priced reference values at 0, and the
/// task's <see cref="MethodTask.CostReferenceTag"/>, which is never dropped.
/// </summary>
internal record TrimRules(Func<string, double?> NonMarketUnitValue, Func<Dictionary<string, double>, string> KeepTagOf)
{
    public static readonly TrimRules None = new(CoinValueRegistry.NonMarketValueOrNull, _ => null);

    public static TrimRules For(MethodTask task)
        => task == null ? None : new(CoinValueRegistry.NonMarketValueOrNull, task.CostReferenceTag);

    /// <summary>
    /// Rank of each stored item: first a run counter (<see cref="PseudoItems.IsRunCounter"/>, worth 0 coins but the basis
    /// of the published runs per hour), then its non market value when it has one, else its fold value.
    /// </summary>
    public Func<string, double> RankValue(Dictionary<string, double> counts, Dictionary<string, double> refValues)
        => tag => PseudoItems.IsRunCounter(tag) ? double.MaxValue
            : NonMarketUnitValue?.Invoke(tag) is { } unit
                ? unit * counts.GetValueOrDefault(tag)
                : refValues?.GetValueOrDefault(tag) ?? 0;
}
