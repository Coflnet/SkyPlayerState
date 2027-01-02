using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tasks.Gear;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>A task whose stat model needs stats the state does not have (see <see cref="CurrentStatResolver"/>).</summary>
public sealed record MissingStats(string TaskName, IReadOnlyList<string> Stats);

/// <summary>What <see cref="GearSetupInvestmentSource.Evaluate"/> found: options, and the tasks it could not value.</summary>
public sealed class StatUpgradeResult
{
    public List<InvestmentOption> Options { get; } = [];
    public List<MissingStats> MissingStats { get; } = [];
}

/// <summary>
/// Stat upgrades valued with the task's mechanistic rate model (<see cref="StatUpgradeModel"/>) at the player's current stats
/// (<see cref="CurrentStatResolver"/>) and own rate and revenue shares (<see cref="PlayerRevenueShares"/>):
/// <list type="bullet">
/// <item>each upgrade setup of the task's gear profile the player does not fully own: its stat totals replace the player's for
/// the stats the player's reading has (assumption: the setup's researched totals are what the player would reach), the cost is
/// the purchase price of the missing items, with an estimated resale value when all pieces have matching market quotes.
/// A setup with a missing untradeable piece is skipped;</item>
/// <item>mining only: the next mining speed breakpoint, "+N speed is worth X/h" (no item, no cost). Mining speed is a step
/// function, so a setup that adds speed between breakpoints gets exactly nothing for it, never a positive delta.</item>
/// </list>
/// At most <see cref="MaxPerTask"/> setups per task, best payback first, plus the breakpoint. Basis <c>model:&lt;kind&gt;</c>.
/// </summary>
public class GearSetupInvestmentSource : IInvestmentSource
{
    public const int MaxPerTask = 3;
    /// <summary>Gains below this (coins per hour) are rounding noise of the model, not an upgrade.</summary>
    internal const double MinGain = 1;
    private readonly GearProfileCatalog catalog;
    private readonly GearResalePricing? resalePricing;

    public GearSetupInvestmentSource() : this(GearProfileCatalog.Embedded)
    {
    }

    public GearSetupInvestmentSource(GearResalePricing resalePricing) : this(GearProfileCatalog.Embedded, resalePricing)
    {
    }

    internal GearSetupInvestmentSource(GearProfileCatalog catalog, GearResalePricing? resalePricing = null)
    {
        this.catalog = catalog;
        this.resalePricing = resalePricing;
    }

    public async Task<IReadOnlyList<InvestmentOption>> Find(RecommendationContext ctx, CancellationToken ct)
        => (await Evaluate(ctx, ct)).Options;

    public async Task<StatUpgradeResult> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        var result = new StatUpgradeResult();
        var targets = await UpgradeTargets.Of(ctx);
        if (targets.Count == 0)
            return result;
        var parameters = await ctx.TaskParams();
        var pricing = InvestmentPricing.For(ctx, parameters);
        var player = KnownProgress(parameters?.ProfileSnapshot, ctx.Info);
        var candidates = new List<TargetOptions>();
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            if (EvaluateTarget(result, target, ctx, pricing, player) is { } options)
                candidates.Add(options);
        }
        if (resalePricing != null)
        {
            var setups = candidates.SelectMany(c => c.Setups);
            var quotes = await resalePricing.GetQuotes(setups.SelectMany(s => s.Missing), ct);
            if (quotes.Count > 0)
                foreach (var setup in setups)
                    ApplyQuotes(setup, quotes);
        }
        foreach (var target in candidates)
        {
            result.Options.AddRange(InvestmentRanking.TakeVisible(target.Setups.Select(s => s.Option), StatUpgradeProvider.Kind, ctx, MaxPerTask));
            // The breakpoint has no cost and gets its own place.
            if (target.Breakpoint != null)
                result.Options.Add(target.Breakpoint);
        }
        return result;
    }

    /// <summary>
    /// Leaves out menu readings that prove nothing: one of another profile, or one that may be too low while the profile's own
    /// tier is unknown (see <see cref="HotmTiers.Known"/>).
    /// </summary>
    private static RequirementContext KnownProgress(PlayerProfileSnapshot? snapshot, ExtractedInfo? info)
    {
        var reliable = HotmTiers.OfProfile(info) is { } reading && (reading.Exact || snapshot?.HotmTier != null);
        return new RequirementContext(snapshot, reliable ? info : null);
    }

    private TargetOptions? EvaluateTarget(StatUpgradeResult result, UpgradeTarget target, RecommendationContext ctx, InvestmentPricing pricing,
        RequirementContext player)
    {
        var model = ModelOf(target);
        if (model == null)
            return null;
        var reading = CurrentStatResolver.Resolve(ctx, target.TaskName, model.PrimaryStats);
        var current = new Dictionary<string, double>(reading?.Stats ?? new Dictionary<string, double>(), StringComparer.OrdinalIgnoreCase);
        var missing = model.PrimaryStats.Where(s => !current.ContainsKey(s)).ToList();
        if (reading == null || missing.Count > 0)
        {
            result.MissingStats.Add(new MissingStats(target.TaskName, missing));
            return null;
        }
        var evaluation = new StatEvaluation(target, model, reading, current, pricing);
        // One observation per distinct farming target in a full plan build. Cache hits and focus refreshes
        // reuse the plan without running this task-list provider. A rebuild is a new evaluation.
        if (evaluation.Crop is { } crop)
            RecommendationTelemetry.ObserveFarmingReading(crop, current);
        var setups = new List<SetupInvestment>();
        foreach (var setup in model.Profile.Setups ?? [])
        {
            var investment = setup.MayBeUsedBy(player) ? SetupOption(evaluation, setup, ctx) : null;
            if (evaluation.Crop != null)
                RecommendationTelemetry.ObserveFarmingSetup(setup.Tier, investment?.Option, target.Rate);
            if (investment != null)
                setups.Add(investment);
        }
        return new TargetOptions(setups, BreakpointOption(evaluation));
    }

    private sealed record TargetOptions(List<SetupInvestment> Setups, InvestmentOption? Breakpoint);
    private sealed record SetupInvestment(InvestmentOption Option, List<GearItem> Missing);

    private static void ApplyQuotes(SetupInvestment setup,
        IReadOnlyDictionary<(string Tag, string Filters), (double Buy, double? Resale)> quotes)
    {
        var prices = setup.Missing.Select(item => quotes.GetValueOrDefault(GearResalePricing.ItemKey(item))).ToList();
        for (var i = 0; i < prices.Count; i++)
            if (prices[i].Buy > 0)
                setup.Option.Items[i].EstimatedPrice = (long)Math.Round(prices[i].Buy);
        setup.Option.Cost = InvestmentPricing.Total(setup.Option.Items.Select(i => i.EstimatedPrice > 0 ? (double?)i.EstimatedPrice : null));
        setup.Option.ResaleValue = InvestmentPricing.Total(prices.Select(p => p.Resale));
    }

    private StatUpgradeModel? ModelOf(UpgradeTarget target)
    {
        if (!catalog.TryGet(target.TaskName, out var bound))
            return null;
        var profile = GearBindingResolver.Resolve(bound.Profile, bound.Binding);
        return StatUpgradeModel.For(profile, PlayerRevenueShares.From(target.Estimate, bound.Binding.RareDropTags,
            bound.Binding.FixedDropTags));
    }

    /// <summary>The player's stats and their model for one task.</summary>
    private sealed record StatEvaluation(UpgradeTarget Target, StatUpgradeModel Model, StatReading Reading, Dictionary<string, double> Current,
        InvestmentPricing Pricing)
    {
        public FarmingCrops.Crop? Crop { get; } = Model.Profile.Profile.Id == "farming" ? FarmingCrops.ForTask(Target.TaskName) : null;
        public string Basis => "model:" + Model.Kind;
        public double? ActiveHoursPerWeek => ActiveHours.PerWeek(Target.Estimate);
    }

    // ── setups ──

    private static SetupInvestment? SetupOption(StatEvaluation e, GearSetup setup, RecommendationContext ctx)
    {
        var missing = (setup.Items ?? []).Where(i => !OwnsSetupItem(i, e.Pricing, ctx)).ToList();
        // nothing to buy is no investment; an untradeable piece (crafted, upgraded) cannot be bought, and leaving it out
        // while keeping the setup's stats would credit its stats to the pieces that can
        if (missing.Count == 0 || missing.Any(i => !i.Tradeable))
            return null;
        var after = WithSetupStats(e.Current, setup.Stats);
        var (gain, clamped) = SetupGain(e, after);
        if (!double.IsFinite(gain) || gain < MinGain)
            return null;
        // Keep the purchase gate above, but never fall back to the bound tool bonus for valuation.
        if (FarmingEstimate(e, setup, after) is { } farming)
            (gain, clamped) = farming;
        var known = gain >= MinGain;
        if (!known)
            after = [];
        var prices = missing.Select(i => ItemPrice(i, e.Pricing)).ToList();
        var unknownStats = (setup.Stats?.Keys ?? Enumerable.Empty<string>()).Where(s => e.Model.ModelStats.Contains(s, StringComparer.OrdinalIgnoreCase) && !e.Current.ContainsKey(s)).ToList();
        return new SetupInvestment(new InvestmentOption
        {
            Id = InvestmentIds.Bounded($"{StatUpgradeProvider.Kind}:{e.Target.TaskName}:", setup.Id),
            TaskName = e.Target.TaskName,
            Title = $"{setup.Name} for {e.Target.TaskName}",
            Summary = SetupSummary(e, after, missing, unknownStats),
            Items = missing.Select((item, i) => SetupItem(item, prices[i], e.Pricing)).ToList(),
            StatDelta = StatDelta(e.Current, after),
            Cost = InvestmentPricing.Total(prices),
            DeltaCoinsPerHour = known ? gain : null,
            ActiveHoursPerWeek = e.ActiveHoursPerWeek,
            Confidence = Confidence(e, !known || clamped || unknownStats.Count > 0 || e.Pricing.Incomplete),
            Basis = e.Basis,
            DataSeenAt = e.Reading.SeenAt
        }, missing);
    }

    private static (double Gain, bool Clamped)? FarmingEstimate(StatEvaluation e, GearSetup setup, Dictionary<string, double> after)
    {
        const string fortune = "Farming Fortune";
        var profile = e.Model.Profile.Profile;
        if (e.Crop is not { } crop)
            return null;
        if (!e.Current.TryGetValue(crop.FortuneStat, out var measured))
            return (0, false);

        // farming.json bindings include assumed levels of the untradeable tool already owned.
        // Keep the measured crop bonus on both sides and use the unbound universal total.
        // https://hypixelskyblock.minecraft.wiki/w/Crop_Fortune#Mechanics
        var universal = profile.Setups.Single(s => s.Id == setup.Id).Stats[fortune];
        // The active accessory tier is unknown, so credit no extra crop fortune for a Squash Ring.
        var current = new Dictionary<string, double>(e.Current, e.Current.Comparer) { [fortune] = e.Current[fortune] + measured };
        after[fortune] = universal + measured;
        var estimate = SetupGain(e with { Current = current }, after);
        after[fortune] = universal;
        return estimate;
    }

    private static bool OwnsSetupItem(GearItem item, InvestmentPricing pricing, RecommendationContext ctx)
    {
        if (item.PriceFilters is not { Count: > 0 } filters)
            return pricing.Owns(item.ItemTag);
        if (!item.ItemTag.StartsWith("PET_", StringComparison.Ordinal))
            return false;

        bool Matches(string? tier, int level) => filters.All(f => f.Key switch
        {
            "PetLevel" => int.TryParse(f.Value, out var minimum) && level >= minimum,
            "Rarity" => GearRarities.Rank(f.Value) is var rank && rank >= 0 && GearRarities.Rank(tier) >= rank,
            _ => false
        });
        return ctx.CurrentProfilePets?.Any(p =>
                (p.Tag == item.ItemTag || "PET_" + p.Type == item.ItemTag) && Matches(p.Tier, p.Level)) == true
            || (ctx.CurrentProfileLivePet is { } live && "PET_" + live.Type == item.ItemTag && Matches(live.Tier, live.Level));
    }

    private static RequiredItem SetupItem(GearItem item, double? price, InvestmentPricing pricing)
    {
        var required = pricing.Item(item.ItemTag, item.Reason, price, item.Name);
        if (item.PriceFilters is { Count: > 0 } filters)
        {
            // A plain tag in storage or an auction search cannot confirm a pet's level and rarity.
            var criteria = string.Join(", ", filters.Select(f => $"{(f.Key == "PetLevel" ? "Level" : f.Key)} {f.Value}"));
            required.Owned = null;
            required.Source = new ItemSource
            {
                Text = $"Check your gear and the listing for {criteria} before buying",
                Click = $"/ahs {MinionCollectText.ItemName(item.ItemTag.StartsWith("PET_") ? item.ItemTag[4..] : item.ItemTag)}"
            };
        }
        return required;
    }

    /// <summary>The gain of going to <paramref name="after"/>, the multiplier clamped to the profile's ceiling.</summary>
    private static (double Gain, bool Clamped) SetupGain(StatEvaluation e, Dictionary<string, double> after)
    {
        var multiplier = e.Model.Multiplier(e.Current, after);
        var upper = e.Model.Profile.Profile.MaxMultiplier ?? GearSetupEstimator.MaxMultiplier;
        return (e.Target.Rate * (Math.Min(multiplier, upper) - 1), multiplier > upper);
    }

    /// <summary>Items with auction filters (pet level, rarity) have no single price by tag.</summary>
    private static double? ItemPrice(GearItem item, InvestmentPricing pricing)
        => item.PriceFilters is { Count: > 0 } ? null : pricing.Price(item.ItemTag);

    /// <summary>The setup's totals for the stats the reading has; stats the reading lacks stay unknown on both sides.</summary>
    internal static Dictionary<string, double> WithSetupStats(IReadOnlyDictionary<string, double> current, IReadOnlyDictionary<string, double>? setup)
    {
        var after = new Dictionary<string, double>(current, StringComparer.OrdinalIgnoreCase);
        foreach (var (stat, value) in setup ?? new Dictionary<string, double>())
            if (after.ContainsKey(stat) && double.IsFinite(value))
                after[stat] = value;
        return after;
    }

    private static Dictionary<string, double> StatDelta(IReadOnlyDictionary<string, double> current, IReadOnlyDictionary<string, double> after)
        => after.Where(a => a.Value != current.GetValueOrDefault(a.Key)).ToDictionary(a => a.Key, a => a.Value - current.GetValueOrDefault(a.Key));

    private static string SetupSummary(StatEvaluation e, Dictionary<string, double> after, List<GearItem> missing, List<string> unknownStats)
    {
        var changes = after.Where(a => a.Value != e.Current.GetValueOrDefault(a.Key))
            .Select(a => $"{a.Key} {Number(e.Current[a.Key])} → {Number(a.Value)}");
        var text = after.Count == 0 ? "" : $"Stat model ({e.Model.Kind}) at your {SourceText(e.Reading)}: {string.Join(", ", changes)}. ";
        text += $"Gear needed: {string.Join(", ", missing.Select(i => i.Name))}.";
        if (e.Pricing.Incomplete)
            text += " Check unopened storage before buying. The estimate includes gear we haven’t seen.";
        if (missing.Any(i => i.PriceFilters is not { Count: > 0 }))
            text += " Estimated gear costs can include crafting costs or recent sales. Check current listings before buying.";
        if (unknownStats.Count > 0)
            text += $" Your {string.Join(", ", unknownStats)} is unknown and left out.";
        return text;
    }

    // ── mining speed breakpoint ──

    private static InvestmentOption? BreakpointOption(StatEvaluation e)
    {
        if (e.Model.NextSpeedBreakpoint(e.Current) is not { } breakpoint)
            return null;
        if (IsUnreachableInstamine(e.Model, breakpoint))
            return null;
        var after = new Dictionary<string, double>(e.Current, StringComparer.OrdinalIgnoreCase) { [breakpoint.Stat] = breakpoint.Target };
        var gain = e.Model.Gain(e.Target.Rate, e.Current, after);
        if (!double.IsFinite(gain) || gain < MinGain)
            return null;
        var increase = Number(breakpoint.Increase);
        return new InvestmentOption
        {
            Id = InvestmentIds.Bounded($"{StatUpgradeProvider.Kind}:{e.Target.TaskName}:", "breakpoint"),
            TaskName = e.Target.TaskName,
            Title = $"+{increase} {breakpoint.Stat} for {e.Target.TaskName}",
            Summary = $"The next {breakpoint.Stat} breakpoint is at {Number(breakpoint.Target)} (+{increase}): "
                + $"{breakpoint.TicksNow} → {breakpoint.TicksThen} ticks per block. Any smaller increase is worth nothing.",
            Items = [],
            StatDelta = new() { [breakpoint.Stat] = breakpoint.Increase },
            DeltaCoinsPerHour = gain,
            ActiveHoursPerWeek = e.ActiveHoursPerWeek,
            Confidence = Confidence(e, false),
            Basis = e.Basis,
            DataSeenAt = e.Reading.SeenAt
        };
    }

    /// <summary>The jump to instamining (one tick) above every speed the resolved setups reach: the tick floor's next breakpoint, out of reach.</summary>
    private static bool IsUnreachableInstamine(StatUpgradeModel model, SpeedBreakpoint breakpoint)
        => breakpoint.TicksThen == 1 && breakpoint.Target > HighestSetupValue(model, breakpoint.Stat);

    private static double HighestSetupValue(StatUpgradeModel model, string stat)
        => model.Profile.AllSetups()
            .SelectMany(s => s.Stats ?? [])
            .Where(kv => string.Equals(kv.Key, stat, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Value).DefaultIfEmpty(0).Max();

    // ── shared ──

    /// <summary>
    /// The model's confidence (high with a formula source, else medium, capped by the profile's modelConfidence), at most medium
    /// without a personal rate, low when the result was clamped, a changed stat is unknown or no drops tell the revenue split.
    /// </summary>
    private static string Confidence(StatEvaluation e, bool doubtful)
    {
        var profile = e.Model.Profile;
        var level = profile.Model.Has("formulaSource") ? GearConfidence.High : GearConfidence.Medium;
        if (GearSetupEstimator.ParseConfidence(profile.Profile.ModelConfidence) is { } cap && cap < level)
            level = cap;
        if (!e.Target.IsPersonal && level > GearConfidence.Medium)
            level = GearConfidence.Medium;
        if (doubtful || !e.Model.Shares.Itemized || !e.Model.Shares.NetPositive)
            level = GearConfidence.Low;
        return level.ToString().ToLowerInvariant();
    }

    private static string SourceText(StatReading reading)
        => reading.Source == CurrentStatResolver.Tab ? "tab list stats" : "stats (Stats & Equipment plus your gear)";

    internal static string Number(double value) => value.ToString("#,0.##", CultureInfo.InvariantCulture);
}
