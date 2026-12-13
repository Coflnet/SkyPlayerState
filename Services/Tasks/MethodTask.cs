using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Coflnet.Sky.Commands.MC;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Represents an expected item drop for formula-based profit estimation
/// </summary>
public record MethodDrop(string ItemTag, double RatePerHour);

/// <summary>
/// Base class for method-specific profit tasks that detect which activity
/// the player is doing based on items collected and location.
/// Falls back to formula-based estimation when no player data exists.
/// </summary>
public abstract class MethodTask : ProfitTask
{
    protected abstract string MethodName { get; }
    /// <summary>
    /// When true, this task still fully takes part in <see cref="TaskClassifier"/> and the
    /// aggregation/fold pipeline (that is the whole point - it absorbs periods that would otherwise
    /// be misattributed or left unclassified) but is excluded from everything user-facing: the
    /// <c>/Task/methods</c> list, <see cref="TaskEstimator.EstimateAll"/>, and
    /// <see cref="TaskExecutionService.ExecuteAll(string,System.Threading.CancellationToken)"/> (which
    /// feeds <c>/Task/{player}/results</c>, i.e. <c>/cofl task</c>). See <see cref="TaskRegistry.PublicTasks"/>/
    /// <see cref="TaskRegistry.PublicMethodTasks"/>. <see cref="TaskExecutionService.ExecuteOne(string,string,System.Threading.CancellationToken)"/>
    /// (by name) deliberately still returns hidden tasks - useful for debugging - and
    /// <see cref="TaskActivityService"/>/the <c>/Task/metrics</c> endpoint deliberately still include
    /// them too (their doer counts/tracked hours are legitimate operational signal, just not surfaced
    /// as a "thing you should do" in the task list).
    /// </summary>
    protected virtual bool Hidden => false;
    /// <summary>Public accessor for the registry/tests - see <see cref="Hidden"/>.</summary>
    public bool IsHidden => Hidden;
    /// <summary>
    /// False keeps a formula-only rate (<see cref="FormulaDrops"/> priced without any tracked hours) out of the published
    /// rates: <see cref="TaskEstimator.EstimateAll"/> drops an estimate whose <c>Source</c> is <c>"formula"</c>, gives the
    /// formula no prior weight against tracked hours, and <see cref="Execute"/> reports "no data tracked yet" instead of the
    /// formula breakdown. The task itself stays listed (<c>/Task/methods</c>). For tasks whose formula is too uncertain to
    /// recommend before real sessions exist; once players track hours the measured rate is published.
    /// </summary>
    protected virtual bool PublishFormulaOnly => true;
    /// <summary>Public accessor for the estimator/tests - see <see cref="PublishFormulaOnly"/>.</summary>
    public bool PublishesFormulaOnly => PublishFormulaOnly;
    protected virtual HashSet<string> Locations => [];
    /// <summary>Zones never matched even though <see cref="Locations"/> covers them (e.g. via their island).</summary>
    protected virtual HashSet<string> ExcludedZones => [];
    /// <summary>
    /// Items that must be present to attribute a period to this method.
    /// If empty, matching is location-only (plus shard flags).
    /// </summary>
    protected virtual HashSet<string> DetectionItems => [];
    /// <summary>
    /// Zone-specific replacement of <see cref="DetectionItems"/>, keyed like <see cref="Locations"/> (a zone
    /// or island name): in a matching zone the period needs one of THESE items instead, so a shared
    /// task can demand a stricter signal in one zone only (e.g. only a Null Sphere proves a Voidgloom
    /// fight at the Zealot Bruiser Hideout, where Summoning Eyes also drop from plain Zealots).
    /// </summary>
    protected virtual Dictionary<string, HashSet<string>> ZoneDetectionItems => [];
    /// <summary>
    /// Zone-specific veto, keyed like <see cref="Locations"/>: in a matching zone a period with a
    /// positive count of any of these items is never this task's, however much its other items are
    /// worth (value tie-breaks cannot be trusted when the vetoed item belongs to a more specific task).
    /// </summary>
    protected virtual Dictionary<string, HashSet<string>> ZoneExcludedItems => [];
    /// <summary>
    /// Optional supporting items that strengthen a location match without being required: a period
    /// holding a non-zero count (positive or negative) of one counts as item-matched for the
    /// classifier, but their absence never rules this task out (unlike <see cref="DetectionItems"/>,
    /// which are mandatory - e.g. DUNGEON_RUN in DetectionItems broke every run without one).
    /// Classification only, <see cref="FindMatchingPeriods"/> does not use it.
    /// </summary>
    protected virtual HashSet<string> EvidenceItems => [];
    /// <summary>
    /// Real item tags whose NEGATIVE count (the item was consumed) is a real cost of this task when
    /// observed, although there is no formula rate for them (e.g. KISMET_FEATHER on a Catacombs floor:
    /// rerolling the end chest is the player's choice). Kept by <see cref="TaskPeriodFolder.FilterOwnedItems"/>
    /// and shown in the personal view's costs like <see cref="FormulaCosts"/> tags, but never part of
    /// <see cref="ScaledFormulaCost"/> or the formula baseline, since they have no rate.
    /// </summary>
    protected virtual HashSet<string> ObservedCostItems => [];
    /// <summary>
    /// Like <see cref="ObservedCostItems"/>, but only kept with <see cref="TaskRateOptions.FullValueRates"/>: those costs
    /// have no formula rate, so they only belong in a rate that nets the costs it observed (the switch-off rate values
    /// costs at 0). Never a classification signal (not part of <see cref="KeepableCostTags"/>).
    /// </summary>
    protected virtual HashSet<string> FullValueCostItems => [];
    /// <summary>
    /// When true, EVERY consumed item (negative count) of this task's periods is a cost, not just the declared
    /// <see cref="ObservedCostItems"/>/<see cref="FormulaCosts"/>: for tasks whose inputs are not a fixed set,
    /// e.g. Garden Visitors, where any crop or item a visitor asks for is handed in. Only with
    /// <see cref="TaskRateOptions.FullValueRates"/>, see <see cref="FullValueCostItems"/>.
    /// </summary>
    protected virtual bool ConsumedItemsAreCosts => false;
    /// <summary>
    /// Items this task can drop besides its <see cref="FormulaDrops"/>, for drops without a usable rate (rare corpse
    /// loot). See <see cref="ProducesItem"/>.
    /// </summary>
    protected virtual HashSet<string> RareDrops => [];
    /// <summary>
    /// When true, periods with any SHARD_ item are excluded.
    /// Used for non-hunting fishing variants.
    /// </summary>
    protected virtual bool ExcludeShardItems => false;
    /// <summary>
    /// When true, periods must contain at least one SHARD_ item.
    /// Used for hunting fishing variants where specific shard is unknown.
    /// </summary>
    protected virtual bool RequireShardItems => false;
    /// <summary>
    /// Expected item drops per hour for formula-based estimation
    /// when the player has no tracked data.
    /// </summary>
    protected virtual List<MethodDrop> FormulaDrops => [];
    /// <summary>
    /// Items consumed per hour by the method (e.g. gemstones fed into a Forge recipe), subtracted
    /// from <see cref="FormulaDrops"/> revenue in the formula-based estimate. Kept separate from
    /// <see cref="FormulaDrops"/> (rather than a negative rate on a drop) so drops always represent
    /// what the player gains and the plausibility tests can keep requiring positive drop rates.
    /// </summary>
    protected virtual List<MethodDrop> FormulaCosts => [];
    /// <summary>
    /// Name of another task whose detection this task shares/derives from (e.g. "Sludge Mining
    /// (Gem Mixture)" derives from "Sludge Mining": Gemstone Mixture is a Forge recipe, not a
    /// Jungle drop, so requiring its own DetectionItems to show up there would never fire - see
    /// TaskClassifier and TaskPeriodFolder). When set, this task is excluded from the classifier's
    /// own candidate list (it never wins a tie against its primary) but is still marked as "being
    /// done" whenever the primary is classified, and receives its own community/personal estimate
    /// converted from the primary's observed rate via <see cref="ConvertDerivedCounts"/>.
    /// Null (default) means this task detects independently.
    /// </summary>
    protected virtual string DerivedFrom => null;
    /// <summary>
    /// Public accessor for tests/classifier to read <see cref="DerivedFrom"/>.
    /// </summary>
    public string DerivedFromForTest => DerivedFrom;
    /// <summary>
    /// Converts item counts observed on the primary task (<see cref="DerivedFrom"/>) over
    /// <paramref name="hours"/> into this derived task's own item counts, so its community
    /// aggregate/personal stats can be folded without ever needing its own DetectionItems to be
    /// observed directly. Only invoked when <see cref="DerivedFrom"/> is set. Returning null/empty
    /// means no derived contribution is folded for this period.
    /// </summary>
    protected virtual Dictionary<string, double> ConvertDerivedCounts(Dictionary<string, double> primaryItemCounts, double hours) => null;
    /// <summary>
    /// Public accessor for tests/TaskPeriodFolder to call <see cref="ConvertDerivedCounts"/>.
    /// </summary>
    public Dictionary<string, double> ConvertDerivedCountsForTest(Dictionary<string, double> primaryItemCounts, double hours)
        => ConvertDerivedCounts(primaryItemCounts, hours);

    /// <summary>
    /// This task's <see cref="FormulaCosts"/> ingredient cost, scaled to how much conversion
    /// activity <paramref name="itemCounts"/> (absolute counts observed/assumed over
    /// <paramref name="hours"/>) actually represents relative to this task's own design-time
    /// <see cref="FormulaDrops"/> rate for the same item - so cost is charged proportional to what
    /// was actually produced instead of always the full per-hour formula cost. The reference item is
    /// the first <see cref="FormulaDrops"/> entry also present in <paramref name="itemCounts"/> (for
    /// <see cref="SludgeMiningGemMixtureTask"/> that is GEMSTONE_MIXTURE - FormulaCosts was written
    /// against its MixtureRate). <paramref name="priceOf"/> lets each caller use its own price
    /// lookup (<see cref="CoinValueRegistry"/>'s drift-corrected value for folds, the raw live price
    /// dict for the formula tiers) so this stays a pure rate/scale calculation.
    /// <para>
    /// Shared by <see cref="TaskPeriodFolder.FoldDerivedTasks"/> (a derived task's real, per-window
    /// <see cref="ConvertDerivedCounts"/> output) and <see cref="TaskEstimator"/>'s formula baseline
    /// (itemCounts = FormulaDrops themselves, hours = 1, so scale is always 1) - <see
    /// cref="ComputeFromFormula"/> already nets its own itemized cost breakdown inline and is left
    /// as is, but is mathematically the scale-1 case of this same idea.
    /// </para>
    /// </summary>
    public virtual double ScaledFormulaCost(Dictionary<string, double> itemCounts, double hours, Func<string, double> priceOf)
    {
        if (FormulaCosts.Count == 0 || hours <= 0 || itemCounts == null || itemCounts.Count == 0)
            return 0;
        if (!ScaleCostsByOutput)
            return FormulaCosts.Sum(c => UnobservedCount(c, itemCounts, hours) * priceOf(c.ItemTag));
        var reference = CostReferenceDrop(itemCounts);
        if (reference == null)
            return 0;
        var observedScale = (itemCounts[reference.ItemTag] / hours) / reference.RatePerHour;
        var scaledHours = CostScale(observedScale) * hours;
        // a cost tag observed with a negative count is already inside the caller's item value: only the part of the
        // formula estimate above it is charged, else the same cost would be subtracted twice
        var topUp = FormulaCosts.Sum(c => UnobservedCount(c, itemCounts, scaledHours) * priceOf(c.ItemTag));
        if (!ScheduledChanges.IsOn(ScheduledChanges.FormulaCostTopUpFrom))
            return topUp + LegacyWithheldReferenceValue(itemCounts, hours, reference, observedScale, priceOf);
        return topUp + WithheldReferenceValue(itemCounts, hours, reference, priceOf);
    }

    /// <summary>Conversion costs scale with output. Timed consumables such as fishing bait scale with activity time.</summary>
    protected virtual bool ScaleCostsByOutput => true;

    /// <summary>
    /// Observed substitutes of an estimated consumable cost (another bait, another pot size): their spend counts toward the
    /// cost's observed quantity, so only the rest of the estimate is charged.
    /// </summary>
    protected virtual IEnumerable<string> AlternativesTo(string itemTag) => [];

    /// <summary>One item the formula cost charges: <paramref name="Count"/> of <paramref name="Tag"/> worth <paramref name="Value"/> coins in all.</summary>
    internal record CostLine(string Tag, double Count, double Value);

    /// <summary>
    /// The cost <see cref="ScaledFormulaCost"/> charges beyond the spend already in <paramref name="itemCounts"/>, per tag,
    /// valued with <paramref name="priceOf"/>: the unobserved part of each <see cref="FormulaCosts"/> entry. A task that
    /// overrides <see cref="ScaledFormulaCost"/> overrides this too, so the lines are what its cost consists of. The part of
    /// the cost that withholds reference drop value (<see cref="WithheldReferenceValue"/>) is a withheld gain, not a line.
    /// </summary>
    internal virtual List<CostLine> FormulaCostLines(Dictionary<string, double> itemCounts, double hours, Func<string, double> priceOf)
    {
        if (FormulaCosts.Count == 0 || hours <= 0 || itemCounts == null || itemCounts.Count == 0)
            return [];
        var scaledHours = CostHours(itemCounts, hours);
        if (scaledHours == null)
            return [];
        return FormulaCosts.Select(c => UnobservedLine(c, itemCounts, scaledHours.Value, priceOf)).ToList();
    }

    /// <summary>
    /// The design-time hours of cost <paramref name="itemCounts"/> stand for, as <see cref="ScaledFormulaCost"/> charges them:
    /// the activity time for <see cref="ScaleCostsByOutput"/> false, else the hours scaled by the reference drop's output;
    /// null without a reference drop.
    /// </summary>
    private double? CostHours(Dictionary<string, double> itemCounts, double hours)
    {
        if (!ScaleCostsByOutput)
            return hours;
        var reference = CostReferenceDrop(itemCounts);
        if (reference == null)
            return null;
        return CostScale(itemCounts[reference.ItemTag] / hours / reference.RatePerHour) * hours;
    }

    private CostLine UnobservedLine(MethodDrop cost, Dictionary<string, double> counts, double scaledHours, Func<string, double> priceOf)
    {
        var count = UnobservedCount(cost, counts, scaledHours);
        return new CostLine(cost.ItemTag, count, count * priceOf(cost.ItemTag));
    }

    /// <summary>
    /// When false, an observed spend of a formula cost tag replaces its whole formula estimate instead of being topped up to
    /// it: for costs a listener books completely as they happen, where the observed count already is the real cost.
    /// </summary>
    protected virtual bool TopsUpObservedCosts => true;

    /// <summary>
    /// How many of <paramref name="cost"/>'s items the formula expects over <paramref name="scaledHours"/> (design-time
    /// hours times the cost scale) beyond those observed as spent (<see cref="ObservedSpend"/>) in <paramref name="counts"/>.
    /// Before, any observed spend skipped the whole estimate, so a little spent bait undercharged the task many times over.
    /// Without <see cref="TopsUpObservedCosts"/> (or before <see cref="ScheduledChanges.FormulaCostTopUpFrom"/>) any observed
    /// spend leaves nothing to estimate.
    /// </summary>
    protected virtual double UnobservedCount(MethodDrop cost, Dictionary<string, double> counts, double scaledHours)
    {
        var observed = ObservedSpend(cost, counts);
        if (observed > 0 && !(TopsUpObservedCosts && ScheduledChanges.IsOn(ScheduledChanges.FormulaCostTopUpFrom)))
            return 0;
        return Math.Max(0, cost.RatePerHour * scaledHours - observed);
    }

    /// <summary>How many of <paramref name="cost"/>'s items, or of their <see cref="AlternativesTo"/>, <paramref name="counts"/> shows as spent.</summary>
    protected virtual double ObservedSpend(MethodDrop cost, Dictionary<string, double> counts)
        => AlternativesTo(cost.ItemTag).Append(cost.ItemTag).Distinct().Sum(tag => SpentCount(tag, counts));

    /// <summary>The spent count of <paramref name="tag"/>: its negative count, 0 for a gain.</summary>
    protected static double SpentCount(string tag, Dictionary<string, double> counts) => Math.Max(0, -counts.GetValueOrDefault(tag));

    /// <summary>
    /// Value of the reference drop above what the cost paid for, charged next to the cost: capping only the cost while the
    /// reference drop counts in full would turn an implausible observation (7x the seed) into a profit. The drop is allowed up
    /// to <see cref="MaxCostScale"/> times its seed, or further as far as an observed spend bought it (75 Sunset I books an
    /// hour need about 214 Moondew observed), at up to <see cref="ObservedSpendYieldBound"/> times the seed's yield per cost
    /// unit; continuous in the observed counts, which are decayed doubles.
    /// </summary>
    private double WithheldReferenceValue(Dictionary<string, double> itemCounts, double hours, MethodDrop reference,
        Func<string, double> priceOf)
    {
        var allowedScale = Math.Max(MaxCostScale, ObservedCostScale(itemCounts, hours) * ObservedSpendYieldBound);
        var allowedCount = allowedScale * reference.RatePerHour * hours;
        return Math.Max(0, itemCounts[reference.ItemTag] - allowedCount) * priceOf(reference.ItemTag);
    }

    /// <summary>
    /// <see cref="WithheldReferenceValue"/> before <see cref="ScheduledChanges.FormulaCostTopUpFrom"/>: only while some cost is
    /// still estimated (not observed) and the observed scale is above <see cref="MaxCostScale"/>, then everything above it.
    /// </summary>
    private double LegacyWithheldReferenceValue(Dictionary<string, double> itemCounts, double hours, MethodDrop reference,
        double observedScale, Func<string, double> priceOf)
    {
        var costIsEstimated = FormulaCosts.Any(c => itemCounts.GetValueOrDefault(c.ItemTag) >= 0);
        if (!costIsEstimated || observedScale <= MaxCostScale)
            return 0;
        var allowedCount = MaxCostScale * reference.RatePerHour * hours;
        return (itemCounts[reference.ItemTag] - allowedCount) * priceOf(reference.ItemTag);
    }

    /// <summary>How many design-time hours of cost the observed spend covers: the largest over the <see cref="FormulaCosts"/>.</summary>
    private double ObservedCostScale(Dictionary<string, double> counts, double hours)
        => FormulaCosts.Where(c => c.RatePerHour > 0)
            .Select(c => ObservedSpend(c, counts) / (c.RatePerHour * hours))
            .DefaultIfEmpty(0).Max();

    /// <summary>
    /// The drop <see cref="ScaledFormulaCost"/> scales the costs by in <paramref name="itemCounts"/>, null for a task
    /// without <see cref="FormulaCosts"/>. Row trimming must never drop it, or the cost would vanish.
    /// </summary>
    internal string CostReferenceTag(Dictionary<string, double> itemCounts)
        => !ScaleCostsByOutput || FormulaCosts.Count == 0 || itemCounts == null ? null : CostReferenceDrop(itemCounts)?.ItemTag;

    /// <summary>
    /// Upper bound for the factor <see cref="ScaledFormulaCost"/> multiplies the design-time cost by, infinity for no
    /// bound. A task whose reference drop is credited without passing the inventory (chat summaries) can be observed at
    /// several times its seed rate while the cost it is scaled for is only ever seen through that same figure. The reference
    /// drop above the bound is withheld from the revenue as well, see <see cref="WithheldReferenceValue"/>.
    /// </summary>
    protected virtual double MaxCostScale => double.PositiveInfinity;

    /// <summary>
    /// The most reference drops an observed cost unit can buy in the withheld bound, as a multiple of the seed's ratio (the
    /// formula's average yield, 1 by default). A task whose yield per unit depends on gear (Fossil Excavation: the chisel) sets
    /// the best gear's ratio, so a well geared player's real payout is not withheld. Only <see cref="WithheldReferenceValue"/>
    /// reads it; the cost scale and the formula keep the average.
    /// </summary>
    protected virtual double ObservedSpendYieldBound => 1;

    private double CostScale(double observedScale) => Math.Min(observedScale, MaxCostScale);

    private MethodDrop CostReferenceDrop(Dictionary<string, double> itemCounts)
        => FormulaDrops.FirstOrDefault(d => d.RatePerHour > 0 && itemCounts.ContainsKey(d.ItemTag));

    protected override string WarpCommand => null;
    /// <summary>
    /// Preferred time window in hours for averaging.
    /// Data is searched within this window first, then extended
    /// progressively up to 96h if too few samples exist.
    /// </summary>
    protected virtual double PreferredWindowHours => 3;

    // ── Extended method metadata ──

    /// <summary>
    /// Step-by-step explanation of how to do this method
    /// </summary>
    protected virtual string HowTo => $"Go to the relevant location and perform {MethodName}.";
    /// <summary>
    /// Items required to get started with this method (tag, name, reason)
    /// </summary>
    protected virtual List<RequiredItem> RequiredItems => [];
    /// <summary>
    /// Estimated actions per hour (kills, catches, mines, etc.)
    /// </summary>
    protected virtual double ActionsPerHour => 0;
    /// <summary>
    /// Name of the action unit (kills, catches, runs, mines)
    /// </summary>
    protected virtual string ActionUnit => "actions";
    /// <summary>
    /// Positive pseudo tag counted once per completed run (<see cref="PseudoItems.DUNGEON_RUN"/>), null for a task without
    /// one. The estimator publishes its measured rate as <see cref="TaskEstimate.RunsPerHour"/>.
    /// </summary>
    protected virtual string RunCounterTag => null;
    /// <summary>
    /// Negative pseudo tag counted once per reward chest opened for coins (<see cref="PseudoItems.DUNGEON_PAID_CHEST"/>),
    /// null for a task without one. Published as <see cref="TaskEstimate.PaidChestsPerHour"/>.
    /// </summary>
    protected virtual string PaidChestCounterTag => null;
    internal string RunCounterTagForEstimate => RunCounterTag;
    internal string PaidChestCounterTagForEstimate => PaidChestCounterTag;
    /// <summary>
    /// Equipment/effects that can improve drop rates or speed
    /// </summary>
    protected virtual List<DropEffect> Effects => [];
    /// <summary>
    /// Category for grouping in the API (Fishing, Mining, Slayer, etc.)
    /// </summary>
    protected virtual string Category => "Other";
    /// <summary>
    /// Task type: Active (default), Passive (setup+wait), Limited (daily/cooldown)
    /// </summary>
    protected virtual TaskType TaskType => TaskType.Active;
    /// <summary>Public accessor for the estimator/tests - see <see cref="TaskType"/>.</summary>
    public TaskType TaskTypeForTest => TaskType;
    /// <summary>
    /// Check whether this task is currently accessible. Return null if accessible,
    /// or a reason string if not (e.g. "Only available during Diana mayor", "Rain Slimes only spawn :00-:20")
    /// </summary>
    protected virtual string CheckAccessibility(TaskParams parameters)
    {
        var availability = EventAvailability(parameters);
        return availability.Available ? null : availability.Note;
    }
    /// <summary>All declared Locations (the task is doable in any of them), else the Where spot.</summary>
    protected override IEnumerable<string> AreaZones => Locations.Count > 0 ? Locations : base.AreaZones;
    protected virtual DateTime? GetNextAvailableAt(TaskParams parameters) => EventAvailability(parameters).NextAvailableAt;

    /// <summary>
    /// The SkyBlock event or mayor perk this task can only be done during (Spooky Festival, Jerry's Workshop,
    /// Mythological Ritual), null when it is always doable. Drives <see cref="AvailabilityAt"/>, the
    /// default <see cref="CheckAccessibility"/> and the public list hiding unavailable tasks.
    /// </summary>
    public virtual SkyblockEvent RequiredEvent => null;

    /// <summary>Whether the <see cref="RequiredEvent"/> runs at <paramref name="utcNow"/>; always available without one.</summary>
    public TaskAvailability AvailabilityAt(DateTime utcNow, MayorSnapshot mayor) =>
        RequiredEvent?.Check(utcNow, mayor) ?? TaskAvailability.Always;

    // an unset TestTime is no point in time: don't lock the task on it
    private TaskAvailability EventAvailability(TaskParams parameters) => parameters.TestTime == default
        ? TaskAvailability.Always
        : AvailabilityAt(parameters.TestTime, parameters.Mayor ?? MayorSnapshot.FromName(parameters.CurrentMayor));

    // ── "Where do I go / what do I click" metadata (helpful task list) ──
    // WikiUrl/Island/WhereWikiUrl/EffectiveWarpCommand/PopulateGuidanceFields are inherited as-is
    // from ProfitTask; only Where and Steps get MethodTask-specific (Locations/HowTo-aware) defaults.

    /// <summary>
    /// The exact zone to stand in to do this method. Defaults to the first declared Location; some
    /// tasks (mainly the top earners) override this with a more specific spot the default can't know
    /// (e.g. "at the Forge" for a crafting step).
    /// </summary>
    protected override string Where => Locations.FirstOrDefault();
    /// <summary>
    /// Falls back to the island's own wiki page (always resolvable once Where/Island do - see
    /// SkyblockZones.IslandInfo) so every task has *some* wiki link even without per-task curation;
    /// specific tasks (Sludge, gemstones, ...) override this with a page about the method/item itself.
    /// </summary>
    protected override string WikiUrl => WhereWikiUrl;

    /// <summary>
    /// Ordered, followable steps a total beginner ("could a 6 year old follow this?") can click
    /// through to actually do the method. Every task gets a reasonable default built from the
    /// structured data above (gear, warp, where, the HowTo text, what to collect, what to sell);
    /// override for the top earners and anything where the generic wording reads wrong.
    /// </summary>
    protected override List<TaskStep> Steps => BuildDefaultSteps();

    private List<TaskStep> BuildDefaultSteps()
    {
        var steps = new List<TaskStep>();
        void Add(string text, string onClick = null) => steps.Add(new TaskStep { Number = steps.Count + 1, Text = text, OnClick = onClick });

        if (RequiredItems.Count > 0)
        {
            // One step per item (not one combined sentence) so each item can carry its own
            // buy click and price - see SkyModCommands' TaskDetailsCommand.BuildStepByStep, which
            // matches a step's text against RequiredItems to attach a bazaar/AH click.
            foreach (var req in RequiredItems.Take(3))
            {
                var label = RequiredItemLabel(req);
                var reasonPart = string.IsNullOrEmpty(req.Reason) ? "" : $" ({req.Reason})";
                if (req.Source?.Click is { } sourceClick)
                    Add($"Get {label}: {req.Source.Text}", sourceClick);
                else
                    Add($"Get {label} first{reasonPart}.");
                steps[^1].FromRequiredItem = true;
            }
        }

        var warp = EffectiveWarpCommand;
        if (warp != null)
            Add($"Type {warp} to get close.", warp);

        if (Where != null)
        {
            var island = SkyblockZones.IslandDisplayName(Island);
            var islandLabel = island != null && island != Where && Island != Where ? $" in {island}" : "";
            Add($"Go to {Where}{islandLabel}.", WhereWikiUrl);
        }

        foreach (var sentence in SplitIntoSentences(HowTo))
            Add(sentence);

        var tracked = TrackedItemTags();
        if (tracked.Count > 0)
            Add($"You're doing it right when you start collecting: {TaskItemNames.ReadableList(tracked)}. That's what we track for your coins/hour.");

        if (FormulaDrops.Count > 0 && !HowToTellsToSell(HowTo))
        {
            var sellItems = TaskItemNames.ReadableList(FormulaDrops.OrderByDescending(d => d.RatePerHour).Take(3).Select(d => d.ItemTag));
            Add($"Sell {sellItems} on the Bazaar or Auction House.");
        }

        Add("Check /cofl task again to see your real coins/hour once you've done this a bit.");
        return steps;
    }

    /// <summary>The items to show as proof of doing it right: the formula drops by rate, else the detection items in name order, at most four.</summary>
    private List<string> TrackedItemTags()
    {
        var drops = FormulaDrops.OrderByDescending(d => d.RatePerHour).Select(d => d.ItemTag);
        var source = drops.Any() ? drops : DetectionItems.OrderBy(tag => tag, StringComparer.Ordinal);
        return source.Distinct().Take(4).ToList();
    }

    /// <summary>
    /// The how-to's sentences, one step each. A full stop ends a sentence only when whitespace or the end follows and
    /// no parenthesis is open, so "(Pickonimbus, ...)" or "1.5" stay in one piece.
    /// </summary>
    internal static IEnumerable<string> SplitIntoSentences(string howTo)
    {
        if (string.IsNullOrWhiteSpace(howTo))
            yield break;
        var depth = 0;
        var start = 0;
        for (var i = 0; i < howTo.Length; i++)
        {
            depth = Math.Max(0, depth + ParenthesisChange(howTo[i]));
            if (depth > 0 || !EndsSentence(howTo, i))
                continue;
            var sentence = howTo[start..(i + 1)].Trim();
            start = i + 1;
            if (sentence.Length > 1)
                yield return sentence;
        }
        var rest = howTo[start..].Trim();
        if (rest.Length > 0)
            yield return rest + ".";
    }

    private static int ParenthesisChange(char c) => c == '(' ? 1 : c == ')' ? -1 : 0;

    private static bool EndsSentence(string text, int index)
    {
        if (text[index] != '.' || (index > 0 && text[index - 1] == '.'))
            return false;
        return index + 1 == text.Length || char.IsWhiteSpace(text[index + 1]);
    }

    private static readonly Regex SellWord = new(@"\bsell", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>True when the how-to already tells the player to sell, so the generic sell step would say it twice.</summary>
    private static bool HowToTellsToSell(string howTo) => !string.IsNullOrEmpty(howTo) && SellWord.IsMatch(howTo);

    /// <summary>
    /// Public accessor for tests to check if this task has formula drops
    /// </summary>
    public List<MethodDrop> FormulaDropsForTest => FormulaDrops;
    /// <summary>
    /// The formula drops the estimate prices at <paramref name="prices"/>: <see cref="FormulaDrops"/>, unless the task picks
    /// its drops by price (a Hunting Trap is placed where the best paying shard is). <paramref name="prices"/> may be null.
    /// Estimator only (formula rate, priced-drop check, cold start drops): Execute, the cost scaling and the fold paths read
    /// <see cref="FormulaDrops"/> directly.
    /// </summary>
    public virtual List<MethodDrop> FormulaDropsAt(IReadOnlyDictionary<string, double> prices) => FormulaDrops;
    public HashSet<string> LocationsForTest => Locations;
    /// <summary>
    /// Public accessor for tests to check if this task has formula costs
    /// </summary>
    public List<MethodDrop> FormulaCostsForTest => FormulaCosts;
    public HashSet<string> ObservedCostItemsForTest => ObservedCostItems;
    public List<RequiredItem> RequiredItemsForTest => RequiredItems;

    /// <summary>
    /// Real item tags whose negative count is a cost of this task: the <see cref="FormulaCosts"/> tags
    /// (with a rate) plus the <see cref="ObservedCostItems"/> (without one).
    /// </summary>
    internal HashSet<string> KeepableCostTags()
        => new(FormulaCosts.Select(c => c.ItemTag).Concat(ObservedCostItems), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Unit price of a cost line in the result breakdowns, the market price by default. A task whose cost has no market
    /// price (a Kuudra key) prices it here, so the cost line shows and nets like the rate does.
    /// </summary>
    protected virtual double CostPriceOf(string tag, Dictionary<string, float> prices) => prices.GetValueOrDefault(tag, 0);

    /// <summary>
    /// True when this task pays the cost pseudo tag <paramref name="tag"/>: every task pays chest costs, only slayer tasks pay
    /// <see cref="PseudoItems.SLAYER_QUEST_COST"/> (a quest started at Maddox lands in the Tavern period).
    /// </summary>
    internal bool CarriesCost(string tag)
        => !string.Equals(tag, PseudoItems.SLAYER_QUEST_COST, StringComparison.OrdinalIgnoreCase) || Category == "Slayer";

    /// <summary>
    /// True when <paramref name="count"/> of <paramref name="tag"/> is a consumed item this task pays for: a negative count
    /// of a <see cref="KeepableCostTags"/> tag, or, with <see cref="TaskRateOptions.FullValueRates"/>, of a
    /// <see cref="FullValueCostItems"/> tag or of any item when <see cref="ConsumedItemsAreCosts"/>.
    /// <paramref name="costTags"/> is <see cref="KeepableCostTags"/>, passed in so a caller looping over items builds it once.
    /// </summary>
    internal bool IsConsumedCost(string tag, long count, HashSet<string> costTags)
    {
        if (count >= 0)
            return false;
        if (costTags.Contains(tag))
            return true;
        return TaskRateOptions.FullValueRates && (ConsumedItemsAreCosts || FullValueCostItems.Contains(tag));
    }

    /// <summary>
    /// True when <paramref name="tag"/> is one of this task's <see cref="FormulaDrops"/> or <see cref="RareDrops"/>: an item
    /// the task yields. Detection and evidence items are not enough, they also list what a task consumes or what only
    /// marks its zone (placed Summoning Eyes at the dragon).
    /// </summary>
    internal bool ProducesItem(string tag)
        => RareDrops.Contains(tag) || DropsByFormula(tag);

    /// <summary>True when <paramref name="tag"/> is one of this task's <see cref="FormulaDrops"/>, a regular drop.</summary>
    internal bool DropsByFormula(string tag)
        => FormulaDrops.Any(d => string.Equals(d.ItemTag, tag, StringComparison.OrdinalIgnoreCase));

    private HashSet<string> declaredDrops;

    /// <summary>
    /// Every item this task declares it can yield: <see cref="FormulaDrops"/>, <see cref="RareDrops"/>, the detection and
    /// evidence items (also per zone) and the late reward tags. An item worth more than the rare threshold only counts for
    /// the task when it is listed here (see <see cref="TaskPeriodFolder.UndeclaredExpensive"/>): the declarations are the
    /// drop data an estimate must be backed by. Pseudo tags are no drops; a listed supply is still dropped by
    /// <see cref="IsSupplyTag"/> first.
    /// </summary>
    internal HashSet<string> DeclaredDrops()
        => declaredDrops ??= BuildDeclaredDrops();

    private HashSet<string> BuildDeclaredDrops()
    {
        var tags = FormulaDrops.Select(d => d.ItemTag)
            .Concat(RareDrops)
            .Concat(DetectionItems)
            .Concat(ZoneDetectionItems.Values.SelectMany(v => v))
            .Concat(EvidenceItems)
            .Concat(LateRewardDeclaration?.Tags ?? new HashSet<string>());
        return new(tags.Where(t => !PseudoItems.IsPseudo(t)), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether a gain of <paramref name="tag"/> folded into this task's period can be its loot (before the folder's shared
    /// supply, Forge and Nucleus checks). A task whose sessions absorb unrelated gains overrides it to keep only its own drops.
    /// </summary>
    internal virtual bool OwnsGain(string tag) => true;

    /// <summary>True when <paramref name="tag"/> is declared as a drop of this task, see <see cref="DeclaredDrops"/>.</summary>
    internal bool DeclaresDrop(string tag) => DeclaredDrops().Contains(tag) || DeclaresDropFamily(tag);

    /// <summary>
    /// A whole family of tags this task can drop when a list would never be complete (a Kuudra chest's shard can be any
    /// SHARD_*). Default: every shard for a task that requires shard items (<see cref="RequireShardItems"/>, the fishing
    /// "(Hunting)" variants whose shard is whatever sea creature was caught, Thunder and Jawbus included), else none.
    /// </summary>
    protected virtual bool DeclaresDropFamily(string tag)
        => RequireShardItems && tag.StartsWith("SHARD_", StringComparison.Ordinal);

    /// <summary>
    /// True when <paramref name="tag"/> is a supply of this task (<see cref="KeepableCostTags"/>, e.g. a Pot of Honeycomb)
    /// that it does not also yield (<see cref="ProducesItem"/>): a positive count of it was bought or moved into the
    /// inventory, not looted. A supply the task also drops (keys from mineshaft corpses, Automaton parts) stays loot unless
    /// it was bought in the same period (see TaskPeriodFolder.IsBoughtInput).
    /// </summary>
    internal bool IsSupplyTag(string tag, HashSet<string> costTags)
        => costTags.Contains(tag) && !ProducesItem(tag);

    /// <summary>
    /// Tie break priority when multiple tasks match the same location and items,
    /// higher wins. Only relevant for classification.
    /// </summary>
    protected virtual int Priority => 0;

    /// <summary>
    /// Minimum total item count a location-only match (no DetectionItems hit, or this task has no
    /// DetectionItems at all) needs before the classifier considers this task's signature - see
    /// TaskClassifier.Classify/DetectionSignature.MinLocationOnlyItems. Default 5. Override to 1 for
    /// a zone that is a dedicated instance which can only mean this one activity (a specific
    /// Catacombs floor, a specific Kuudra tier, a hidden accounting zone) - the zone itself is
    /// already unambiguous evidence there, so requiring 5 generic items would drop real short
    /// sessions for no reason.
    /// </summary>
    protected virtual int MinLocationOnlyItems => 5;

    /// <summary>
    /// Marks a catch-all task that only ever classifies a period no regular task matched at all
    /// (neither on items nor on location): the classifier ranks every candidate of a fallback task
    /// below every candidate of a regular task, whatever the item values (it orders by value first,
    /// so without this a catch-all with a pricey tag like a contest coupon or a shard could take a
    /// period away from the task the player was really doing). Adding a fallback task can therefore
    /// only ever turn an unclassified period into a classified one. See <see cref="DetectionSignature.Fallback"/>.
    /// </summary>
    protected virtual bool Fallback => false;

    /// <summary>
    /// Each tracked period of this task stands for at least this much time. For claim-type tasks the
    /// reward took that long to earn although claiming it only takes seconds, so the raw period
    /// duration would give an absurd coins/hour. A shorter period counts as this floor, a longer one
    /// is unchanged; see <see cref="EffectiveDuration(TimeSpan, TimeSpan)"/>. Default zero = no floor.
    /// </summary>
    protected virtual TimeSpan MinimumPeriodDuration => TimeSpan.Zero;

    private bool MatchesOwnDetection(Period period)
    {
        var detection = GetDetectionSignature().DetectionItemsAt(period.Location);
        return detection.Count > 0 && period.ItemsCollected != null && period.ItemsCollected.Keys.Any(detection.Contains);
    }

    /// <summary>
    /// A reward-only period the listener credited to this task because it followed this task's work
    /// (DetectedTask set, see <see cref="LateRewardAttribution"/>) and that this task would not detect
    /// on its own. It adds value but no time.
    /// </summary>
    public override bool IsAttributedLateReward(Period period)
        => base.IsAttributedLateReward(period) && !MatchesOwnDetection(period);

    /// <summary>The registry key of a method task is its method name.</summary>
    public override string RegistryName => MethodName;

    /// <summary>The larger of the real duration and the floor (one place for the arithmetic).</summary>
    internal static TimeSpan EffectiveDuration(TimeSpan actual, TimeSpan minimum)
        => actual < minimum ? minimum : actual;

    /// <summary>Duration a period counts for on this task, applying <see cref="MinimumPeriodDuration"/>.</summary>
    public TimeSpan EffectiveDuration(Period period)
        => EffectiveDuration(period.EndTime - period.StartTime, FloorOf(period));

    /// <summary>Duration floor for a specific period. Batch-based methods can derive it from the items earned.</summary>
    protected virtual TimeSpan MinimumPeriodDurationFor(Period period) => MinimumPeriodDuration;

    /// <summary>The duration floor of one period, raised to the earn duration for a reward-only period.</summary>
    private TimeSpan FloorOf(Period period)
    {
        var minimum = MinimumPeriodDurationFor(period);
        return LateReward != null && IsLateRewardOnly(period) && MatchesOwnDetection(period)
            ? EffectiveDuration(minimum, LateReward.EarnDuration)
            : minimum;
    }

    /// <summary>
    /// Hours the player's periods count for on this task (see <see cref="EffectiveHours(IEnumerable{Period},TimeSpan)"/>):
    /// attributed late rewards add no time, a reward-only period this task detects itself counts for at
    /// least the earn duration. When nothing but attributed rewards is left (their work fell out of the
    /// window) each counts for the earn duration instead of zero.
    /// </summary>
    internal virtual double WorkHours(IEnumerable<Period> periods)
    {
        var all = periods.ToList();
        var work = all.Where(p => !IsAttributedLateReward(p)).ToList();
        if (work.Count == 0 && all.Count > 0)
            return all.Count * LateReward.EarnDuration.TotalHours;
        return EffectiveHours(work, FloorOf);
    }

    /// <summary>
    /// Hours a player's periods count for on this task. The floor stretches a short period backwards
    /// (the reward accrued before it was claimed) but never across the previous period's end: three
    /// claims within five minutes stand for one interval plus the time between them, not three
    /// intervals. A period never counts for less than its real duration.
    /// </summary>
    internal static double EffectiveHours(IEnumerable<Period> periods, TimeSpan minimum)
        => EffectiveHours(periods, _ => minimum);

    internal static double EffectiveHours(IEnumerable<Period> periods, Func<Period, TimeSpan> minimumOf)
    {
        var hours = 0d;
        DateTime? previousEnd = null;
        foreach (var period in periods.OrderBy(p => p.EndTime))
        {
            var actual = period.EndTime - period.StartTime;
            var counted = EffectiveDuration(actual, minimumOf(period));
            if (previousEnd.HasValue && period.EndTime - counted < previousEnd.Value)
                counted = EffectiveDuration(actual, period.EndTime - previousEnd.Value);
            hours += counted.TotalHours;
            previousEnd = period.EndTime;
        }
        return hours;
    }

    /// <summary>
    /// Which player stats affect the rates of this task. Used to group data from
    /// players with similar stats. Empty means rates are not stat conditioned and
    /// all data lands in the unknown bucket.
    /// </summary>
    public virtual List<StatFactor> StatFactors => [];

    /// <summary>
    /// Detection signature used by the classifier to attribute periods to this task.
    /// Exposes the same rules <see cref="FindMatchingPeriods"/> applies.
    /// </summary>
    public DetectionSignature GetDetectionSignature() => new(
        MethodName, Locations, DetectionItems, RequireShardItems, ExcludeShardItems, Priority, Category, DerivedFrom,
        MinLocationOnlyItems, EvidenceItems, Fallback, ZoneDetectionItems, ZoneExcludedItems, Hidden, KeepableCostTags(),
        ExcludedZones, BulkClaim, BulkYield, IsForeignPeriod);

    /// <summary>
    /// A rule a fixed veto list cannot express (a ratio of two items): true when the
    /// period's items show another activity, so it is never this task's unless <see cref="BulkClaim"/> calls it bulk.
    /// Applies to classification and to <see cref="FindMatchingPeriods"/>. Default: no period is foreign.
    /// </summary>
    protected virtual bool IsForeignPeriod(IReadOnlyDictionary<string, int> items) => false;

    /// <summary>
    /// Periods this rule calls bulk belong to this task: they count as an item match and lift the <see cref="ZoneExcludedItems"/>
    /// veto, so stray mob drops in a mining period do not push it to a grinding task. Classification only.
    /// </summary>
    protected virtual BulkItemRule BulkClaim => null;

    /// <summary>The counterpart of <see cref="BulkClaim"/>: periods this rule calls bulk are never attributed to this task. Classification only.</summary>
    protected virtual BulkItemRule BulkYield => null;

    /// <summary>
    /// Estimated multipliers from the declared effects, used to seed the
    /// per stat-bucket prior in the estimator.
    /// </summary>
    public List<double> EffectMultipliersForEstimate =>
        Effects?.Select(e => e.EstimatedMultiplier).Where(m => m > 0).ToList() ?? [];

    /// <summary>Generated from the task's name, place and requirements, see <see cref="TaskDescriptionBuilder"/>. Tasks override this for hand written text.</summary>
    public override string Description => TaskDescriptionBuilder.Build(
        MethodName, Where, SkyblockZones.IslandDisplayName(Island), AllRequirements, Category);

    public override async Task<TaskResult> Execute(TaskParams parameters)
    {
        var accessibilityIssue = CheckAccessibility(parameters);

        var matchedPeriods = FindMatchingPeriodsWindowed(parameters);

        // Looked up once (MethodName, falling back to the class-derived Name - see
        // InfernoDemonlordUsesLegacyBurningsoulServerEstimate) so both the server-estimate branch
        // and the formula fallback below can see it: TaskEstimator.EstimateAll returns an estimate
        // for every task (except a formula-only one of a task that opted out, see PublishFormulaOnly),
        // including Source == "formula" ones whenever their FormulaDrops have
        // prices, so a plain CoinsPerHour > 0 check used to route those into
        // ComputeFromServerEstimate too - which has no per-drop/per-cost breakdown and mislabels a
        // pure formula number as "community_estimate"/"(estimated)". A formula-sourced estimate must
        // fall through to ComputeFromFormula instead, which renders the full drops+costs breakdown -
        // see the stat-aware rescale in ComputeFromFormula for how its own per-player accuracy is
        // still preserved.
        TaskEstimate serverEstimate = null;
        parameters.ServerEstimates?.TryGetValue(MethodName, out serverEstimate);
        if (serverEstimate == null)
            parameters.ServerEstimates?.TryGetValue(Name, out serverEstimate);

        TaskResult result;
        if (matchedPeriods.Count == 0)
            result = await ComputeFromCommunity(parameters, serverEstimate) ?? new TaskResult
            {
                ProfitPerHour = 0,
                Message = $"No {MethodName} data tracked yet.",
                Details = $"Do some {MethodName} so we can calculate profit.",
                Name = MethodName
            };
        else
        {
            var trackedHours = WorkHours(matchedPeriods);
            var community = trackedHours < MinPlayerDataHours ? await ComputeFromCommunity(parameters, serverEstimate) : null;
            // a community result without a breakdown is the "price data unavailable" placeholder of the formula or
            // global average, not a rate: the player's own number stays, as it does when there is no estimate at all
            result = community?.Breakdown != null
                ? BlendWithCommunity(parameters, community, matchedPeriods, trackedHours)
                : await ComputeFromPlayerData(parameters, matchedPeriods);
        }

        result.Type = TaskType;
        result.MostlyPassive = TaskType == TaskType.Passive;
        result.NextAvailableAt ??= GetNextAvailableAt(parameters);
        if (accessibilityIssue != null)
        {
            result.IsAccessible = false;
            result.InaccessibleReason = accessibilityIssue;
        }
        return result;
    }

    /// <summary>Own tracked time from which the player's data alone is used; below it <see cref="BlendWithCommunity"/>.</summary>
    private const double MinPlayerDataHours = 5.0 / 60;

    /// <summary>The estimate without the player's own data: server estimate, global average, then formula; null when none applies.</summary>
    private async Task<TaskResult> ComputeFromCommunity(TaskParams parameters, TaskEstimate serverEstimate)
    {
        if (serverEstimate != null && (serverEstimate.CoinsPerHour > 0 || serverEstimate.Lines?.Any(l => l.ExplainsLoss) == true) && serverEstimate.Source != "formula")
            return await ComputeFromServerEstimate(parameters, serverEstimate);
        if (parameters.GlobalAverageDrops != null
            && (parameters.GlobalAverageDrops.TryGetValue(MethodName, out var avgDrops)
                || parameters.GlobalAverageDrops.TryGetValue(Name, out avgDrops))
            && avgDrops.Count > 0)
            return await ComputeFromGlobalAverage(parameters, avgDrops);
        if (FormulaDrops.Count > 0 && PublishFormulaOnly)
            return await ComputeFromFormula(parameters, serverEstimate?.Source == "formula" ? serverEstimate : null);
        return null;
    }

    /// <summary>
    /// Under <see cref="MinPlayerDataHours"/> of own data a few lucky (or unlucky) minutes are no rate: the headline moves from the
    /// community rate towards the player's own by weight = tracked time / <see cref="MinPlayerDataHours"/>. The community result
    /// keeps its breakdown (drops, costs, Source, TrackedHours), so nothing presents the number as pure player data.
    /// </summary>
    private TaskResult BlendWithCommunity(TaskParams parameters, TaskResult community, List<Period> periods, double trackedHours)
    {
        if (trackedHours <= 0)
            return community;
        var weight = trackedHours / MinPlayerDataHours;
        var playerPerHour = periods.Sum(p => (double)p.Profit) / trackedHours;
        var communityPerHour = community.ProfitPerHour;
        var blended = weight * playerPerHour + (1 - weight) * communityPerHour;
        var fmt = parameters.Formatter;
        var tracked = fmt.FormatTime(TimeSpan.FromHours(trackedHours));
        community.ProfitPerHour = (int)blended;
        community.Message = $"{MethodName} ~{McColorCodes.AQUA}{fmt.FormatPrice(blended)}/h {McColorCodes.GRAY}(estimate blended with your {tracked} of data)";
        community.Details = $"Your tracked time: {tracked} at {fmt.FormatPrice(playerPerHour)}/h, weighted {weight * 100:0}% "
            + $"until {fmt.FormatTime(TimeSpan.FromHours(MinPlayerDataHours))} of data.\n"
            + $"Estimate without your data: {fmt.FormatPrice(communityPerHour)}/h\n"
            + community.Details;
        return community;
    }

    /// <summary>
    /// Find matching periods using progressive time windows.
    /// Starts at PreferredWindowHours and extends to 96h if insufficient data.
    /// </summary>
    protected List<Period> FindMatchingPeriodsWindowed(TaskParams parameters)
    {
        var allMatched = FindMatchingPeriods(parameters);
        if (allMatched.Count == 0)
            return allMatched;

        var now = parameters.TestTime;
        double[] windows = [PreferredWindowHours, 12, 24, 48, 96];

        foreach (var windowHours in windows)
        {
            var cutoff = now.AddHours(-windowHours);
            var inWindow = allMatched.Where(p => p.EndTime >= cutoff).ToList();
            var totalHours = WorkHours(inWindow);
            // Need at least 1 period and 5 minutes of data
            if (inWindow.Count >= 1 && totalHours >= MinPlayerDataHours)
                return inWindow;
        }

        // Fall back to all available data
        return allMatched;
    }

    /// <summary>
    /// Public accessor for aggregation — returns all matching periods without windowing.
    /// </summary>
    public List<Period> FindMatchingPeriodsForAggregation(TaskParams parameters)
        => FindMatchingPeriods(parameters);

    protected List<Period> FindMatchingPeriods(TaskParams parameters)
    {
        var signature = GetDetectionSignature();
        IEnumerable<KeyValuePair<string, Period[]>> zones = Locations.Count > 0
            ? parameters.LocationProfit.Where(lp => SkyblockZones.Matches(Locations, lp.Key, ExcludedZones))
            : parameters.LocationProfit;
        IEnumerable<Period> candidates = zones.SelectMany(lp => lp.Value
            .Where(p => !signature.IsExcludedAt(lp.Key, p.ItemsCollected?.Where(i => i.Value > 0).Select(i => i.Key) ?? []))
            .Where(p => !signature.IsForeignPeriod(p.ItemsCollected, (p.EndTime - p.StartTime).TotalMinutes))
            .Where(p =>
            {
                var detection = signature.DetectionItemsAt(lp.Key);
                return detection.Count == 0
                    || (p.ItemsCollected != null && p.ItemsCollected.Any(kv => detection.Contains(kv.Key) && signature.CountsAsSignal(kv.Key, kv.Value)));
            }));

        if (RequireShardItems)
            candidates = candidates.Where(p =>
                p.ItemsCollected != null &&
                p.ItemsCollected.Keys.Any(k => k.StartsWith("SHARD_")));

        if (ExcludeShardItems)
            candidates = candidates.Where(p =>
                p.ItemsCollected == null ||
                !p.ItemsCollected.Keys.Any(k => k.StartsWith("SHARD_")));

        var matched = candidates.ToList();
        if (LateReward != null)
        {
            // reward-only periods the listener credited to this task, wherever on the island they happened
            var known = new HashSet<Period>(matched, ReferenceEqualityComparer.Instance);
            matched.AddRange(parameters.LocationProfit.Values.SelectMany(v => v)
                .Where(p => IsAttributedLateReward(p) && known.Add(p)));
        }
        return OwnParts(matched, parameters);
    }

    /// <summary>
    /// The periods one flushed, classified period folds as, each with its own DetectedTask: the period itself by default.
    /// A task whose periods belong to several tasks at once splits them here (a Critter Safari loot share run is split by
    /// the biome each shard comes from, see <see cref="CritterSafariLootShare"/>); <see cref="OwnParts"/> must agree, so
    /// the personal view counts the same part. <paramref name="unitValue"/> values an item, for the parts' value shares.
    /// </summary>
    internal virtual IReadOnlyList<Period> FoldParts(Period period, Func<string, double> unitValue) => [period];

    /// <summary>The part of each matched period this task's personal view counts, see <see cref="FoldParts"/>: all of it by default.</summary>
    protected virtual List<Period> OwnParts(List<Period> matched, TaskParams parameters) => matched;

    protected Task<TaskResult> ComputeFromPlayerData(TaskParams parameters, List<Period> periods)
    {
        var totalProfit = periods.Sum(p => (double)p.Profit);
        var totalHours = WorkHours(periods);

        if (totalHours <= 0)
            return Task.FromResult(new TaskResult
            {
                ProfitPerHour = 0,
                Message = $"{MethodName} sessions too short to estimate.",
                Name = MethodName
            });

        var perHour = totalProfit / totalHours;
        var allItems = periods
            .Where(p => p.ItemsCollected != null)
            .SelectMany(p => p.ItemsCollected)
            .GroupBy(i => i.Key)
            .ToDictionary(g => g.Key, g => (long)g.Sum(v => v.Value));

        // Pseudo tags are accounting signal, never real drops - see PseudoItems. EVIDENCE tags
        // (bazaar/auction purchases) are excluded from the breakdown entirely; COST tags (e.g.
        // DUNGEON_CHEST_COST) are real economic activity, shown as a cost line below instead of a
        // drop. This applies even to a real task's own period (e.g. a farmer who also bought seeds),
        // not just the hidden accounting tasks that key off these tags themselves. A negative count
        // of a REAL item tag this task declares in its own FormulaCosts or ObservedCostItems (e.g.
        // KISMET_FEATHER on a Catacombs floor - see TaskPeriodFolder.SubtractExternalItems, which is
        // what lets such a negative count reach here at all) is the same kind of cost and must render the same way,
        // never as a negative-rate "drop".
        var formulaCostTags = KeepableCostTags();
        var items = allItems.Where(i => !PseudoItems.IsPseudo(i.Key) && i.Value > 0).OrderByDescending(i => i.Value);
        var costItems = allItems.Where(i => PseudoItems.IsCost(i.Key)
            || (!PseudoItems.IsEvidence(i.Key) && IsConsumedCost(i.Key, i.Value, formulaCostTags))).ToList();

        var fmt = parameters.Formatter;
        var formattedDuration = fmt.FormatTime(TimeSpan.FromHours(totalHours));
        var itemCount = items.Where(i => i.Value > 0 && i.Key != PseudoItems.COPPER).Sum(i => i.Value);
        var itemBreakDown = items.Take(20)
            .Select(i => $"{McColorCodes.YELLOW}{i.Key} {McColorCodes.GRAY}x{i.Value}")
            .DefaultIfEmpty("No items tracked")
            .Aggregate((a, b) => a + "\n" + b);

        var prices = parameters.GetPrices();
        // a late reward is always listed, however few of it there are among the logs/mobs of the work
        var shownItems = items.Take(20).Concat(items.Skip(20).Where(i => LateReward?.Tags.Contains(i.Key) == true)).ToList();
        var drops = shownItems.Select(i => new DropInfo
        {
            ItemTag = i.Key,
            Name = parameters.Names.GetValueOrDefault(i.Key, i.Key),
            RatePerHour = totalHours > 0 ? i.Value / totalHours : 0,
            PriceEach = prices.GetValueOrDefault(i.Key, 0),
            ContributionPerHour = totalHours > 0 ? i.Value / totalHours * prices.GetValueOrDefault(i.Key, 0) : 0
        }).ToList();

        // COST pseudo tags (count already negative coins, coin value 1/unit - see PseudoItems) render
        // as a cost line, matching the FormulaCosts display convention elsewhere. A negative count of
        // a REAL item this task declares in FormulaCosts/ObservedCostItems (e.g. KISMET_FEATHER) is a count of items,
        // not coins, so its contribution needs the real market price instead of the pseudo-tag's
        // fixed 1/unit (ContributionPerHour ends up negative either way - no separate "-" prefix
        // needed by consumers).
        var costs = costItems.Select(i =>
        {
            var priceEach = PseudoItems.IsCost(i.Key) ? 1 : CostPriceOf(i.Key, prices);
            var rate = totalHours > 0 ? i.Value / totalHours : 0;
            return new DropInfo
            {
                ItemTag = i.Key,
                Name = parameters.Names.GetValueOrDefault(i.Key, i.Key),
                RatePerHour = rate,
                PriceEach = priceEach,
                ContributionPerHour = rate * priceEach
            };
        }).ToList();

        var reqItems = BuildRequiredItems(parameters);

        var result = new TaskResult
        {
            ProfitPerHour = (int)perHour,
            Message = $"{MethodName} with {McColorCodes.AQUA}{fmt.FormatPrice(totalProfit)} {McColorCodes.GRAY}({McColorCodes.GREEN}{itemCount} items{McColorCodes.GRAY}) over {formattedDuration}.",
            Details = $"Time tracked: {formattedDuration}\nItems collected:\n{itemBreakDown}",
            Name = MethodName,
            OnClick = WarpCommand,
            Breakdown = new MethodBreakdown
            {
                HowTo = HowTo,
                RequiredItems = reqItems,
                Drops = drops,
                Costs = costs,
                ActionsPerHour = ActionsPerHour > 0 ? ActionsPerHour : (totalHours > 0 ? itemCount / totalHours : 0),
                ActionUnit = ActionUnit,
                Effects = Effects,
                Source = "player_data",
                TrackedHours = totalHours,
                Category = Category,
                Type = TaskType
            }
        };
        ApplyLateReward(result.Breakdown);
        if (result.Breakdown.LateRewardPerHour is > 0 and var lateShare)
            result.Details += $"\n{result.Breakdown.LateRewardLabel}: {fmt.FormatPrice((long)lateShare)}/h (included)";
        PopulateGuidanceFields(result.Breakdown);
        return Task.FromResult(result);
    }

    /// <summary>
    /// Cold-start estimate from this task's own declared <see cref="FormulaDrops"/>/<see
    /// cref="FormulaCosts"/> at current prices, with the full itemized drops+costs breakdown.
    /// <paramref name="statAdjustedEstimate"/> is the matching <see cref="TaskEstimate"/> when
    /// <see cref="TaskEstimator"/> also priced this task's formula tier (<c>Source == "formula"</c> -
    /// see <see cref="Execute"/>): that figure applies a stat-bucket prior seeded from this task's
    /// own <see cref="Effects"/> (mining speed/fortune, gauntlet, hotm tier, ...) plus live
    /// saturation - real per-player adjustments this flat recipe math has no way to know about on
    /// its own - so whenever it is available, drops/costs/totals are rescaled together (keeping the
    /// recipe's cost:output ratio intact) to match it instead of the flat design-time numbers.
    /// </summary>
    protected Task<TaskResult> ComputeFromFormula(TaskParams parameters, TaskEstimate statAdjustedEstimate = null)
    {
        var prices = parameters.GetPrices();
        var fmt = parameters.Formatter;
        var totalPerHour = 0.0;
        var drops = new List<DropInfo>();

        foreach (var drop in FormulaDrops)
        {
            var price = prices.GetValueOrDefault(drop.ItemTag, 0);
            if (price <= 0) continue;
            var contribution = drop.RatePerHour * price;
            totalPerHour += contribution;
            drops.Add(new DropInfo
            {
                ItemTag = drop.ItemTag,
                Name = parameters.Names.GetValueOrDefault(drop.ItemTag, drop.ItemTag),
                RatePerHour = drop.RatePerHour,
                PriceEach = price,
                ContributionPerHour = contribution
            });
        }

        if (totalPerHour <= 0)
            return Task.FromResult(new TaskResult
            {
                ProfitPerHour = 0,
                Message = $"{MethodName} - price data unavailable.",
                Name = MethodName
            });

        var costs = new List<DropInfo>();
        var totalCostPerHour = 0.0;
        foreach (var cost in FormulaCosts)
        {
            var price = CostPriceOf(cost.ItemTag, prices);
            if (price <= 0) continue;
            var contribution = cost.RatePerHour * price;
            totalCostPerHour += contribution;
            costs.Add(new DropInfo
            {
                ItemTag = cost.ItemTag,
                Name = parameters.Names.GetValueOrDefault(cost.ItemTag, cost.ItemTag),
                RatePerHour = cost.RatePerHour,
                PriceEach = price,
                ContributionPerHour = -contribution
            });
        }
        var netPerHour = totalPerHour - totalCostPerHour;

        if (statAdjustedEstimate != null && statAdjustedEstimate.CoinsPerHour > 0 && netPerHour > 0)
        {
            var scale = statAdjustedEstimate.CoinsPerHour / netPerHour;
            foreach (var drop in drops) { drop.RatePerHour *= scale; drop.ContributionPerHour *= scale; }
            foreach (var cost in costs) { cost.RatePerHour *= scale; cost.ContributionPerHour *= scale; }
            netPerHour = statAdjustedEstimate.CoinsPerHour;
        }

        var breakdown = drops.Select(d =>
            $"{McColorCodes.YELLOW}{d.Name} {McColorCodes.GRAY}x{d.RatePerHour:F0}/h = {McColorCodes.AQUA}{fmt.FormatPrice((long)d.ContributionPerHour)}");
        var costBreakdown = costs.Select(c =>
            // c.ContributionPerHour is already negative (see the doc comment on MethodBreakdown.Costs) -
            // FormatPrice adds its own "-" for a negative value, so no separate "-" prefix here.
            $"{McColorCodes.YELLOW}{c.Name} {McColorCodes.GRAY}x{c.RatePerHour:F1}/h = {McColorCodes.RED}{fmt.FormatPrice((long)c.ContributionPerHour)}").ToList();

        var reqItems = BuildRequiredItems(parameters);
        var costSection = costBreakdown.Count > 0
            ? $"\nEstimated ingredient costs per hour:\n{string.Join("\n", costBreakdown)}"
            : "";

        var formulaResult = new TaskResult
        {
            ProfitPerHour = (int)netPerHour,
            Message = $"{MethodName} ~{McColorCodes.AQUA}{fmt.FormatPrice((long)netPerHour)}/h {McColorCodes.GRAY}(estimated)",
            Details = $"Estimated drops per hour:\n{string.Join("\n", breakdown)}{costSection}\n{McColorCodes.DARK_GRAY}(Do this method for personalized tracking)",
            Name = MethodName,
            OnClick = WarpCommand,
            Breakdown = new MethodBreakdown
            {
                HowTo = HowTo,
                RequiredItems = reqItems,
                Drops = drops,
                Costs = costs,
                ActionsPerHour = ActionsPerHour,
                ActionUnit = ActionUnit,
                Effects = Effects,
                Source = "formula",
                TrackedHours = 0,
                Category = Category,
                Type = TaskType
            }
        };
        ApplyLateReward(formulaResult.Breakdown);
        PopulateGuidanceFields(formulaResult.Breakdown);
        return Task.FromResult(formulaResult);
    }

    protected Task<TaskResult> ComputeFromGlobalAverage(TaskParams parameters, List<AverageDrop> avgDrops)
    {
        var prices = parameters.GetPrices();
        var totalPerHour = 0.0;
        var breakdown = new List<string>();
        var drops = new List<DropInfo>();
        var fmt = parameters.Formatter;
        var totalSamples = avgDrops.Max(d => d.SampleCount);

        foreach (var drop in avgDrops.Where(d => !PseudoItems.IsPseudo(d.ItemTag)))
        {
            var price = prices.GetValueOrDefault(drop.ItemTag, 0);
            if (price <= 0) continue;
            var contribution = drop.RatePerHour * price;
            totalPerHour += contribution;
            var name = parameters.Names.GetValueOrDefault(drop.ItemTag, drop.ItemTag);
            breakdown.Add($"{McColorCodes.YELLOW}{name} {McColorCodes.GRAY}x{drop.RatePerHour:F0}/h = {McColorCodes.AQUA}{fmt.FormatPrice((long)contribution)}");
            drops.Add(new DropInfo
            {
                ItemTag = drop.ItemTag,
                Name = name,
                RatePerHour = drop.RatePerHour,
                PriceEach = price,
                ContributionPerHour = contribution
            });
        }

        if (totalPerHour <= 0)
            return Task.FromResult(new TaskResult
            {
                ProfitPerHour = 0,
                Message = $"{MethodName} - price data unavailable.",
                Name = MethodName
            });

        var reqItems = BuildRequiredItems(parameters);

        var avgResult = new TaskResult
        {
            ProfitPerHour = (int)totalPerHour,
            Message = $"{MethodName} ~{McColorCodes.AQUA}{fmt.FormatPrice((long)totalPerHour)}/h {McColorCodes.GRAY}(avg of {totalSamples} players)",
            Details = $"Average drops per hour (community data):\n{string.Join("\n", breakdown)}\n{McColorCodes.DARK_GRAY}(Do this method for personalized tracking)",
            Name = MethodName,
            OnClick = WarpCommand,
            Breakdown = new MethodBreakdown
            {
                HowTo = HowTo,
                RequiredItems = reqItems,
                Drops = drops,
                ActionsPerHour = ActionsPerHour,
                ActionUnit = ActionUnit,
                Effects = Effects,
                Source = "global_average",
                TrackedHours = 0,
                Category = Category,
                Type = TaskType
            }
        };
        ApplyLateReward(avgResult.Breakdown);
        PopulateGuidanceFields(avgResult.Breakdown);
        return Task.FromResult(avgResult);
    }

    /// <summary>
    /// Build a result from the SkyUserState stat aware estimate. The heavy lifting (personal
    /// blending, stat buckets, saturation, price drift, AND ingredient cost netting for recipe
    /// tasks like Sludge Mining (Gem Mixture) - see TaskEstimator.RateFromAggregate/
    /// RateFromPlayerStat/FormulaRate) already happened server side, so estimate.CoinsPerHour
    /// arrives here already net; render it as-is. Never called for a Source == "formula" estimate -
    /// see Execute(), which falls through to ComputeFromFormula for those instead.
    /// </summary>
    /// <summary>
    /// One breakdown line for the estimate's entries of one tag. The estimator lists every tag once, but a duplicate (the
    /// same tag as regular and rare drop) is summed here rather than breaking the per tag dictionaries below.
    /// </summary>
    private static DropInfo ToDropInfo(List<TaskDropRate> entries, TaskParams parameters)
    {
        var first = entries[0];
        return new DropInfo
        {
            ItemTag = first.ItemTag,
            Name = parameters.Names.GetValueOrDefault(first.ItemTag, first.ItemTag),
            RatePerHour = entries.Sum(d => d.RatePerHour),
            PriceEach = first.PriceEach,
            ContributionPerHour = entries.Sum(d => d.ContributionPerHour),
            Kind = entries.Count == 1 ? first.Kind : null,
            Label = entries.Count == 1 ? KindLabel(first.Kind) : null
        };
    }

    private static string KindLabel(string kind) => kind switch
    {
        TaskDropRate.RareKind => TaskDropRate.RareLabel,
        TaskDropRate.EventKind => TaskDropRate.EventLabel,
        _ => null
    };

    /// <summary>
    /// The estimate's published cost rows (negative rate) as display costs (positive rate, negative contribution like
    /// <see cref="BuildScaledCosts"/>). When the estimate publishes any cost row they are its whole cost: the server lists every
    /// formula cost it charges, so a locally scaled cost it left out is one it does not charge (a bait whose alternative was
    /// spent). Only an estimate without cost rows (published before them) falls back to the locally scaled cost.
    /// </summary>
    private static List<DropInfo> MergePublishedCosts(List<TaskDropRate> published, List<DropInfo> scaled, TaskParams parameters)
    {
        var rows = published.Select(c => new DropInfo
        {
            ItemTag = c.ItemTag,
            Name = parameters.Names.GetValueOrDefault(c.ItemTag, c.ItemTag),
            RatePerHour = -c.RatePerHour,
            PriceEach = c.PriceEach,
            ContributionPerHour = c.ContributionPerHour
        }).ToList();
        return rows.Count > 0 ? rows : scaled;
    }

    protected Task<TaskResult> ComputeFromServerEstimate(TaskParams parameters, TaskEstimate estimate)
    {
        var fmt = parameters.Formatter;
        var publishedCosts = (estimate.Drops ?? []).Where(d => d.RatePerHour < 0 && !PseudoItems.IsPseudo(d.ItemTag)).ToList();
        var drops = (estimate.Drops ?? []).Where(d => d.RatePerHour >= 0 && !PseudoItems.IsPseudo(d.ItemTag))
            .GroupBy(d => d.ItemTag, StringComparer.OrdinalIgnoreCase)
            .Select(g => ToDropInfo(g.ToList(), parameters)).ToList();

        // estimate.CoinsPerHour is already net of ingredient cost (netted once, upstream, in
        // TaskEstimator - see the doc comment above). Build a Costs list purely for display, scaled
        // to THIS estimate's own observed drop rates (not the design-time FormulaDrops rate) so a
        // player/community producing more or less than the formula assumes sees a proportional
        // figure - but do NOT subtract it again: gross drops (above) minus these display costs is
        // already what CoinsPerHour represents.
        var (scaledCosts, _) = BuildScaledCosts(
            drops.ToDictionary(d => d.ItemTag, d => d.RatePerHour, StringComparer.OrdinalIgnoreCase), parameters);
        var costs = MergePublishedCosts(publishedCosts, scaledCosts, parameters);
        var netCoinsPerHour = estimate.CoinsPerHour;

        var sourceLabel = estimate.Source switch
        {
            "personal" => "your tracked data",
            "stat_bucket" => "players with similar stats",
            "global" => "community data",
            _ => "estimated"
        };
        var saturationNote = estimate.CurrentDoers > 1
            ? $" {McColorCodes.GRAY}({estimate.CurrentDoers} doing this now)"
            : "";
        var costNote = costs.Count > 0
            ? $"\nEstimated ingredient costs per hour:\n{string.Join("\n", costs.Select(c =>
                $"{McColorCodes.YELLOW}{c.Name} {McColorCodes.GRAY}x{c.RatePerHour:F1}/h = {McColorCodes.RED}{fmt.FormatPrice((long)c.ContributionPerHour)}"))}\n"
            : "";

        var lines = estimate.Lines?.Count > 0 ? estimate.Lines
            : LinesOf(estimate, parameters.Mayor ?? MayorSnapshot.FromName(parameters.CurrentMayor));
        var serverResult = new TaskResult
        {
            ProfitPerHour = (int)netCoinsPerHour,
            Message = $"{MethodName} ~{McColorCodes.AQUA}{fmt.FormatPrice(netCoinsPerHour)}/h {McColorCodes.GRAY}({sourceLabel}){saturationNote}",
            Details = $"Based on {sourceLabel}.\n"
                + (estimate.PersonalTrackedMinutes > 0 ? $"Your tracked time: {fmt.FormatTime(TimeSpan.FromMinutes(estimate.PersonalTrackedMinutes))}\n" : "")
                + (estimate.Contributors > 0 ? $"{McColorCodes.DARK_GRAY}{estimate.Contributors} players contributed data\n" : "")
                + costNote
                + EventNotes(estimate)
                + LineNotes(lines)
                + (estimate.MarketNote != null ? $"{McColorCodes.GRAY}{estimate.MarketNote}\n" : "")
                + ResetNote()
                + (estimate.TraceId != null ? $"{McColorCodes.DARK_GRAY}ref {estimate.TraceId}" : ""),
            Name = MethodName,
            OnClick = WarpCommand,
            Breakdown = new MethodBreakdown
            {
                HowTo = HowTo,
                RequiredItems = BuildRequiredItems(parameters),
                Drops = drops,
                Costs = costs,
                ActionsPerHour = ActionsPerHour,
                ActionUnit = ActionUnit,
                Effects = Effects,
                Source = estimate.Source == "personal" ? "player_data" : "community_estimate",
                TrackedHours = estimate.CommunityTrackedHours,
                TopPlayersCoinsPerHour = estimate.TopPlayersCoinsPerHour,
                TopPlayersSampleSize = estimate.TopPlayersSampleSize,
                EventBonuses = estimate.EventBonuses ?? [],
                EventBonusPerHour = estimate.EventBonuses?.Count > 0 ? estimate.EventBonusCoinsPerHour : null,
                Lines = lines,
                Category = Category,
                Type = TaskType
            }
        };
        ApplyLateReward(serverResult.Breakdown);
        PopulateGuidanceFields(serverResult.Breakdown);
        return Task.FromResult(serverResult);
    }

    /// <summary>The details line of a data reset for a game update (see <see cref="TaskDataResets.NoteFor"/>), empty without one.</summary>
    private string ResetNote()
        => TaskDataResets.NoteFor(MethodName, ScheduledChanges.Now) is { } note ? $"{McColorCodes.GRAY}{note}\n" : "";

    /// <summary>One details line per event bonus of the estimate (see <see cref="TaskEstimate.EventBonuses"/>), empty without any.</summary>
    private static string EventNotes(TaskEstimate estimate)
        => string.Concat((estimate.EventBonuses ?? []).Select(b => $"{McColorCodes.GOLD}{b.Note}\n"));

    /// <summary>
    /// Extra breakdown lines of this task (pest loot, keys, per fight loss, ...) from its published estimate; null entries are
    /// skipped. Informative only, they never change the rate. None by default.
    /// </summary>
    protected virtual IEnumerable<TaskBreakdownLine> BreakdownLinesFor(TaskEstimate estimate, MayorSnapshot mayor) => [];

    /// <summary>
    /// Last per task adjustment of a published estimate, before the sell analysis is derived from it (so the instant-sell
    /// rate and sell time follow). Used for community data whose per hour rates changed meaning. Identity by default.
    /// </summary>
    internal virtual TaskEstimate NormalizeEstimate(TaskEstimate estimate) => estimate;

    /// <summary>The non null <see cref="BreakdownLinesFor"/> of <paramref name="estimate"/> (used by the estimator and for hand built estimates).</summary>
    internal List<TaskBreakdownLine> LinesOf(TaskEstimate estimate, MayorSnapshot mayor)
        => BreakdownLinesFor(estimate, mayor).Where(l => l != null).ToList();

    /// <summary>One details line per <see cref="TaskBreakdownLine"/>.</summary>
    private static string LineNotes(IEnumerable<TaskBreakdownLine> lines)
        => string.Concat(lines.Select(l => $"{McColorCodes.GOLD}{l.Note}\n"));

    /// <summary>
    /// This task's <see cref="FormulaCosts"/> scaled to <paramref name="itemRatesPerHour"/> - the
    /// task's own observed/estimated per-hour output (e.g. a server estimate's drops) rather than
    /// the design-time <see cref="FormulaDrops"/> rate, so a player/community producing more or less
    /// than the formula assumes sees a proportional figure (same idea as <see
    /// cref="ScaledFormulaCost"/>, which this reuses - hours = 1 since <paramref
    /// name="itemRatesPerHour"/> are already per-hour rates, not absolute counts). Used by <see
    /// cref="ComputeFromServerEstimate"/> for DISPLAY ONLY: the estimate's CoinsPerHour is already
    /// net of this cost (see TaskEstimator), so the returned <c>TotalPerHour</c> must not be
    /// subtracted from it again there. Returns an empty list/0 when this task has no <see
    /// cref="FormulaCosts"/> or no priced reference drop.
    /// </summary>
    private (List<DropInfo> Costs, double TotalPerHour) BuildScaledCosts(Dictionary<string, double> itemRatesPerHour, TaskParams parameters)
    {
        var costs = new List<DropInfo>();
        if (FormulaCosts.Count == 0 || itemRatesPerHour == null || itemRatesPerHour.Count == 0)
            return (costs, 0);
        var prices = parameters.GetPrices();
        double PriceOf(string tag) => prices.GetValueOrDefault(tag, 0);
        var totalPerHour = ScaledFormulaCost(itemRatesPerHour, 1.0, PriceOf);
        if (totalPerHour <= 0)
            return (costs, 0);
        var scale = CostHours(itemRatesPerHour, 1.0) ?? 0;
        foreach (var cost in FormulaCosts)
        {
            // the observed negative drop already shows the spent part of this cost
            var rate = UnobservedCount(cost, itemRatesPerHour, scale);
            var price = CostPriceOf(cost.ItemTag, prices);
            if (price <= 0 || rate <= 0) continue;
            costs.Add(new DropInfo
            {
                ItemTag = cost.ItemTag,
                Name = parameters.Names.GetValueOrDefault(cost.ItemTag, cost.ItemTag),
                RatePerHour = rate,
                PriceEach = price,
                ContributionPerHour = -(rate * price)
            });
        }
        return (costs, totalPerHour);
    }

    /// <summary>
    /// Marks the drops that are this task's <see cref="LateReward"/> (Kind/Label) and fills the breakdown's
    /// late reward share, so a client can show it as its own labelled part of the total.
    /// </summary>
    private void ApplyLateReward(MethodBreakdown breakdown)
    {
        var spec = LateReward;
        if (spec == null || breakdown?.Drops == null)
            return;
        var late = breakdown.Drops.Where(d => spec.Tags.Contains(d.ItemTag)).ToList();
        if (late.Count == 0)
            return;
        foreach (var drop in late)
        {
            drop.Kind = LateRewardSpec.DropKind;
            drop.Label = spec.Label;
        }
        breakdown.LateRewardPerHour = late.Sum(d => d.ContributionPerHour);
        breakdown.LateRewardLabel = spec.Label;
    }

    /// <summary>The declared name, else a readable name from the tag; never the raw tag.</summary>
    internal static string RequiredItemLabel(RequiredItem item)
        => string.IsNullOrEmpty(item.Name) ? TaskItemNames.Readable(item.ItemTag) : item.Name;

    private List<RequiredItem> BuildRequiredItems(TaskParams parameters)
    {
        var prices = parameters.GetPrices();
        return RequiredItems.Select(r => new RequiredItem
        {
            ItemTag = r.ItemTag,
            // the step text uses the same label, so SkyModCommands' FindNamedRequiredItem still matches it by name
            Name = RequiredItemLabel(r),
            Reason = r.Reason,
            Category = r.Category,
            Source = r.Source,
            Placeable = r.Placeable,
            EstimatedPrice = r.Source?.ShopPrice ?? (long)prices.GetValueOrDefault(r.ItemTag, 0)
        }).ToList();
    }
}
