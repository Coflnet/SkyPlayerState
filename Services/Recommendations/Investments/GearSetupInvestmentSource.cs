using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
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
    internal string? BagScanTask { get; set; }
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
    private readonly CropAccessoryUpgrades accessories;

    public GearSetupInvestmentSource() : this(GearProfileCatalog.Embedded)
    {
    }

    public GearSetupInvestmentSource(GearResalePricing resalePricing, AccessoryBagService? bags = null)
        : this(GearProfileCatalog.Embedded, resalePricing, bags == null ? null : bags.GetBag)
    {
    }

    internal GearSetupInvestmentSource(GearProfileCatalog catalog, GearResalePricing? resalePricing = null,
        Func<Guid, Guid?, Task<AccessoryBag>>? getBag = null)
    {
        this.catalog = catalog;
        this.resalePricing = resalePricing;
        accessories = new(getBag);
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
        var levels = parameters?.ProfileSnapshot?.SkillLevels;
        var candidates = new List<TargetOptions>();
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            if (await EvaluateTarget(result, target, ctx, pricing, levels, ct) is { } options)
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
        var pending = new List<InvestmentOption>();
        foreach (var target in candidates)
        {
            pending.AddRange(target.Setups.Where(s => s.NeedsBag).Select(s => s.Option));
            var confirmed = target.Setups.Where(s => !s.NeedsBag).Select(s => s.Option);
            result.Options.AddRange(InvestmentRanking.TakeVisible(confirmed, StatUpgradeProvider.Kind, ctx, MaxPerTask));
            // The breakpoint has no cost and gets its own place.
            if (target.Breakpoint != null)
                result.Options.Add(target.Breakpoint);
        }
        if (pending.Count > 0)
        {
            var top = InvestmentRanking.Order(result.Options.Concat(pending))
                .FirstOrDefault(o => ctx.Preferences.ItemSuppression(StatUpgradeProvider.Kind, o.Id, ctx.Now) == null);
            if (top != null && pending.Contains(top))
                result.BagScanTask = top.TaskName;
        }
        return result;
    }

    private async Task<TargetOptions?> EvaluateTarget(StatUpgradeResult result, UpgradeTarget target, RecommendationContext ctx, InvestmentPricing pricing,
        IReadOnlyDictionary<string, int>? levels, CancellationToken ct)
    {
        var model = ModelOf(target);
        if (model == null)
            return null;
        var primary = model.PrimaryStats;
        var crop = model.CropStat;
        var reading = CurrentStatResolver.Resolve(ctx, target.TaskName, primary, crop == null ? null : [crop],
            useLowerFortuneOnConflict: crop != null);
        var current = new Dictionary<string, double>(reading?.Stats ?? new Dictionary<string, double>(), StringComparer.OrdinalIgnoreCase);
        var missing = primary.Where(s => !current.ContainsKey(s)).ToList();
        var evaluation = reading != null && missing.Count == 0 ? new StatEvaluation(target, model, reading, current, pricing) : null;
        if (evaluation == null && crop == null)
        {
            result.MissingStats.Add(new MissingStats(target.TaskName, missing));
            return null;
        }
        var setups = new List<SetupInvestment>();
        foreach (var setup in model.Profile.Setups.Where(s => s.MeetsKnownSkillLevels(levels)))
        {
            var items = (setup.Items ?? []).Where(i => !OwnsSetupItem(i, pricing, ctx)).ToList();
            if (items.Count == 0 || items.Any(i => !i.Tradeable))
                continue;
            var change = crop == null ? default : await accessories.Apply(ctx, crop, setup, items, pricing, ct);
            if (items.Count == 0 && change.Pending == null)
                continue;
            if (evaluation == null)
                return RequestFarmingStats(ctx, result, target.TaskName, missing);
            if (change.Pending is { } pending && !TryValueSetup(evaluation, setup, pending.Items, pending.Change, setups, needsBag: true))
                return RequestFarmingStats(ctx, result, target.TaskName, [crop!]);
            if (!TryValueSetup(evaluation, setup, items, change, setups))
                return RequestFarmingStats(ctx, result, target.TaskName, [crop!]);
        }
        return evaluation == null ? null : new TargetOptions(setups, BreakpointOption(evaluation));
    }

    // Only a missing crop reading prevents valuation. Unprofitable setups produce no option.
    private static bool TryValueSetup(StatEvaluation evaluation, GearSetup setup, List<GearItem> items,
        CropAccessoryUpgrades.Change change, List<SetupInvestment> setups, bool needsBag = false)
    {
        if (items.Count == 0 || StatsAfter(evaluation, setup, items, change) is not { } after)
            return true;
        // Even universal-only upgrades depend on a complete, consistent yield denominator.
        // https://hypixelskyblock.minecraft.wiki/w/Crop_Fortune#Mechanics
        if (evaluation.Model.CropStat is { } crop && !after.ContainsKey(crop))
            return false;
        if (SetupOption(evaluation, setup, items, after, change.Uncertain, needsBag) is { } option)
            setups.Add(option);
        return true;
    }

    private static TargetOptions? RequestFarmingStats(RecommendationContext ctx, StatUpgradeResult result, string task, IReadOnlyList<string> missing)
    {
        // A fresh menu read may omit the crop or disagree with the live tab. Reopening it won't help.
        var menu = ctx.Info?.BaseStats;
        if (menu?.ProfileId != ctx.ProfileId || !CurrentStatResolver.IsUsable(ctx, menu.At, CurrentStatResolver.TabMaxAge))
            result.MissingStats.Add(new MissingStats(task, missing));
        return null;
    }

    private sealed record TargetOptions(List<SetupInvestment> Setups, InvestmentOption? Breakpoint);
    private sealed record SetupInvestment(InvestmentOption Option, List<GearItem> Missing, bool NeedsBag);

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
        return StatUpgradeModel.For(profile, PlayerRevenueShares.From(target.Estimate, bound.Binding.RareDropTags));
    }

    /// <summary>The player's stats and their model for one task.</summary>
    private sealed record StatEvaluation(UpgradeTarget Target, StatUpgradeModel Model, StatReading Reading, Dictionary<string, double> Current,
        InvestmentPricing Pricing)
    {
        public string Basis => "model:" + Model.Kind;
        public double? ActiveHoursPerWeek => ActiveHours.PerWeek(Target.Estimate);
    }

    // ── setups ──

    private static SetupInvestment? SetupOption(StatEvaluation e, GearSetup setup, List<GearItem> missing, Dictionary<string, double> after, bool uncertain, bool needsBag)
    {
        var (gain, clamped) = SetupGain(e, after);
        if (!double.IsFinite(gain) || gain < MinGain)
            return null;
        var prices = missing.Select(i => ItemPrice(i, e.Pricing)).ToList();
        var modelStats = e.Model.ModelStats;
        var unknownStats = setup.Stats.Keys.Where(s => modelStats.Contains(s, StringComparer.OrdinalIgnoreCase) && !e.Current.ContainsKey(s)).ToList();
        return new SetupInvestment(new InvestmentOption
        {
            Id = InvestmentIds.Bounded($"{StatUpgradeProvider.Kind}:{e.Target.TaskName}:", setup.Id),
            TaskName = e.Target.TaskName,
            Title = $"{setup.Name} for {e.Target.TaskName}",
            Summary = SetupSummary(e, after, missing, unknownStats, uncertain),
            Items = missing.Select((item, i) => SetupItem(item, prices[i], e.Pricing)).ToList(),
            StatDelta = StatDelta(e.Current, after),
            Cost = InvestmentPricing.Total(prices),
            DeltaCoinsPerHour = gain,
            ActiveHoursPerWeek = e.ActiveHoursPerWeek,
            Confidence = Confidence(e, clamped || unknownStats.Count > 0 || uncertain || e.Pricing.Incomplete),
            Basis = e.Basis,
            DataSeenAt = e.Reading.SeenAt
        }, missing, needsBag);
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

    private static Dictionary<string, double>? StatsAfter(StatEvaluation e, GearSetup setup, List<GearItem> missing, CropAccessoryUpgrades.Change change)
    {
        var after = new Dictionary<string, double>(e.Current, StringComparer.OrdinalIgnoreCase);
        var accessoriesOnly = e.Model.CropStat != null && missing.All(i => i.Slot is "accessory" or "talisman");
        if (!accessoriesOnly)
        {
            foreach (var (stat, value) in setup.Stats)
                if (after.ContainsKey(stat) && double.IsFinite(value))
                    after[stat] = value;
        }

        if (e.Model.CropStat is not { } crop || e.Model.Profile.Model.GetString("fortuneStat") is not { } fortune)
            return after;

        // Farming bindings combine the two fortunes (profiles/farming.json). The raw endgame total already
        // includes the relic's universal +40. https://hypixelskyblock.minecraft.wiki/w/Helianthus_Relic#Usage
        var raw = e.Model.Profile.Profile.Setups.FirstOrDefault(s => s.Id == setup.Id);
        if (raw?.Stats?.TryGetValue(fortune, out var universal) != true)
            return null;
        // An accessory alone cannot grant the rest of the researched setup's stats.
        // https://hypixelskyblock.minecraft.wiki/w/Farming_Talisman
        after[fortune] = accessoriesOnly
            ? e.Current[fortune] + missing.Sum(i => i.ItemTag switch
            {
                "HELIANTHUS_RELIC" => CropAccessoryUpgrades.RelicFortune,
                "FARMING_TALISMAN" => CropAccessoryUpgrades.TalismanFortune,
                _ => 0
            })
            : universal + change.UniversalAdjustment;

        // Keep the observed tool levels and Garden upgrades. https://hypixelskyblock.minecraft.wiki/w/Farming_Tools
        // https://hypixelskyblock.minecraft.wiki/w/Garden#Crop_Upgrades
        if (!e.Current.TryGetValue(crop, out var total) || total < change.ActiveBonus)
        {
            if (after[fortune] + change.Delta <= e.Current[fortune])
                return null; // No crop total could make this purchase increase yield.
            after.Remove(crop);
            return after;
        }
        after[crop] = total + change.Delta;
        return after;
    }

    private static Dictionary<string, double> StatDelta(IReadOnlyDictionary<string, double> current, IReadOnlyDictionary<string, double> after)
        => after.Where(a => a.Value != current.GetValueOrDefault(a.Key)).ToDictionary(a => a.Key, a => a.Value - current.GetValueOrDefault(a.Key));

    private static string SetupSummary(StatEvaluation e, Dictionary<string, double> after, List<GearItem> missing, List<string> unknownStats, bool uncertainTier)
    {
        var changes = after.Where(a => a.Value != e.Current.GetValueOrDefault(a.Key))
            .Select(a => $"{a.Key} {Number(e.Current[a.Key])} → {Number(a.Value)}");
        var text = $"Stat model ({e.Model.Kind}) at your {SourceText(e.Reading)}: {string.Join(", ", changes)}. "
            + $"Gear needed: {string.Join(", ", missing.Select(i => i.Name))}.";
        if (e.Pricing.Incomplete)
            text += " Check unopened storage before buying. The estimate includes gear we haven’t seen.";
        if (missing.Any(i => i.PriceFilters is not { Count: > 0 }))
            text += " Estimated gear costs can include crafting costs or recent sales. Check current listings before buying.";
        if (unknownStats.Count > 0)
            text += $" Your {string.Join(", ", unknownStats)} is unknown and left out.";
        if (uncertainTier)
            text += " Your active crop accessory tier is unknown. This estimate excludes accessory upgrades.";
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
        => reading.Source switch
        {
            CurrentStatResolver.Tab => "tab list stats",
            CurrentStatResolver.Combined => "tab and gear stats",
            _ => "stats (Stats & Equipment plus your gear)"
        };

    internal static string Number(double value) => value.ToString("#,0.##", CultureInfo.InvariantCulture);
}
