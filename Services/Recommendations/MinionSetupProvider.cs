using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Setup advice for the placed minions (kind <c>minion_setup</c>): a better fuel, an upgrade (compactor, diamond spreading, ...),
/// a hopper, or a more profitable minion type at the same tier. The figures come from the SkyApi batch evaluation
/// (<see cref="IMinionSetupEvaluator"/>), cached per profile by <see cref="IMinionSetupCache"/>; the rows from
/// <see cref="IPlacedMinionCache"/>. Nothing is read or called while the kind is hidden, snoozed or disabled, or when the profile's minions
/// were not seen in the last <see cref="MinionRowFilter.RowMaxAge"/> (the minion_collect kind asks to open them again).
/// Each minion contributes its single best change; equal changes (the same compactor on 8 minions) are one item with the summed cost
/// and gain. A change is advised when it gains at least <see cref="MinDeltaCoinsPerHour"/> and pays back within
/// <see cref="MaxPaybackHours"/> (recurring fuel: no one-off cost, only the gain counts). At most <see cref="MaxItems"/> items, best net gain (coins/h) first (the payback cap above filters, it does not rank; the plan builder hides snoozed or disabled ones and lists them as suppressed).
/// </summary>
public class MinionSetupProvider(IPlacedMinionCache cache, IMinionSetupCache setups) : IRecommendationProvider
{
    public const string Kind = "minion_setup";
    public const string ReplaceKind = "replace";
    /// <summary>
    /// The smallest gain per hour worth a trip to the island: about what one active minute of an average task earns
    /// (a change is a few clicks). UNVERIFIED as a tuning value.
    /// </summary>
    public const double MinDeltaCoinsPerHour = 500;
    /// <summary>Changes that take longer than two weeks to pay back are left out. UNVERIFIED as a tuning value.</summary>
    public const double MaxPaybackHours = 14 * 24;
    /// <summary>Maximum visible suggestions, excluding snoozed changes.</summary>
    public const int MaxItems = 5;
    /// <summary>The evaluation takes at most this many minions per request (SkyApi cap 64); the highest tiers are sent first.</summary>
    public const int MaxSetups = 64;

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Minion setup", Group = "Minions", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 3 },
    ];

    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
        => (await EvaluateWithRefresh(ctx)).Items;

    internal async Task<(IReadOnlyList<Recommendation> Items, bool Pending)> EvaluateWithRefresh(RecommendationContext ctx)
    {
        if (ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now) || ctx.PreferencesDegraded || ctx.ProfileId == Guid.Empty)
            return ([], false);
        if (ctx.Info?.MinionsSeenAt?.TryGetValue(ctx.ProfileId, out var seenAt) != true || ctx.Now - seenAt > MinionRowFilter.RowMaxAge)
            return ([], false);
        var rows = await cache.Get(ctx.ProfileId, seenAt);
        var usable = MinionRowFilter.Usable(rows.Rows, ctx.Now, p => ctx.Preferences.ItemSuppression(MinionCollectProvider.Kind, MinionRowFilter.ForgetId(p), ctx.Now) != null);
        var minions = Candidates(usable.Rows);
        var estimates = setups.Get(ctx.ProfileId, minions.Select(m => m.Query).ToList(), out var pending);
        return (estimates.Count == 0 ? [] : Build(ctx, minions, estimates, seenAt), pending);
    }

    private sealed record Candidate(string Key, PlacedMinion Minion, MinionSetupQuery Query);

    /// <summary>The minions to evaluate, highest tiers first when there are more than the request takes.</summary>
    private static List<Candidate> Candidates(IReadOnlyList<PlacedMinion> rows)
        => rows.Where(r => r.Tier > 0 && !string.IsNullOrEmpty(r.GeneratorTag))
            .OrderByDescending(r => r.Tier).ThenBy(r => r.GeneratorTag, StringComparer.Ordinal).Take(MaxSetups)
            .Select((m, i) => new Candidate(KeyOf(m, i), m, new MinionSetupQuery(KeyOf(m, i), m.GeneratorTag, m.Tier, m.Fuel, m.Upgrades, m.Shipping)))
            .ToList();

    /// <summary>The position, or tag and number for a minion without one (only unique within the evaluation).</summary>
    private static string KeyOf(PlacedMinion minion, int index)
        => minion.Position == null ? $"{minion.GeneratorTag}#{index}" : $"{minion.Position.X},{minion.Position.Y},{minion.Position.Z}";

    // advice

    /// <summary>One change of one minion.</summary>
    private sealed record Advice(Candidate Minion, string Kind, string Tag, string Name, string? Replaces, double Cost, bool CostIsFloor, double Delta, bool Recurring);

    private IReadOnlyList<Recommendation> Build(RecommendationContext ctx, List<Candidate> minions, IReadOnlyList<MinionSetupEstimate> estimates, DateTime seenAt)
    {
        var byId = estimates.Where(e => e.Known).GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        var advice = minions.Where(m => byId.ContainsKey(m.Key)).SelectMany(m => BestChange(ctx, m, byId[m.Key])).ToList();
        var items = advice.Where(a => a.Kind != ReplaceKind).GroupBy(a => (a.Kind, a.Tag))
            .Select(g => Group(ctx, g.ToList(), seenAt))
            .Concat(advice.Where(a => a.Kind == ReplaceKind).Select(a => Group(ctx, [a], seenAt)))
            .ToList();
        var ranked = items.OrderByDescending(i => i.Value?.CoinsPerHour ?? 0).ThenBy(i => i.Value?.PaybackHours ?? 0);
        return ctx.TakeVisible(ranked, Kind, i => i.Id, MaxItems).ToList();
    }

    /// <summary>The best visible change and any higher-ranked changes to list as suppressed.</summary>
    private static IEnumerable<Advice> BestChange(RecommendationContext ctx, Candidate minion, MinionSetupEstimate estimate)
    {
        var changes = estimate.Changes.Select(c => new Advice(minion, c.Kind, c.Tag, c.Name, c.Replaces, c.ItemCost, false, c.DeltaCoinsPerHour, c.Recurring))
            .Where(a => Passes(a.Delta, a.Recurring ? null : PaybackOf(a.Cost, a.Delta)));
        var replacements = estimate.Replacements.Where(Passes)
            .Select(r => new Advice(minion, ReplaceKind, r.Name, r.Name, null, r.Cost, r.CostIsFloor, r.DeltaCoinsPerHour, false));
        return ctx.TakeVisible(changes.Concat(replacements).OrderByDescending(a => a.Delta), Kind, IdOf, 1);
    }

    internal static double PaybackOf(double cost, double delta) => cost / delta;

    /// <summary>
    /// Keep one fallback change for snoozes. All replacements for a minion share one preference id.
    /// </summary>
    internal static MinionSetupEstimate TrimToBest(MinionSetupEstimate estimate)
    {
        var change = estimate.Changes.Where(c => Passes(c.DeltaCoinsPerHour, c.Recurring ? null : PaybackOf(c.ItemCost, c.DeltaCoinsPerHour)))
            .OrderByDescending(c => c.DeltaCoinsPerHour).DistinctBy(c => (c.Kind, c.Tag)).Take(2).ToList();
        var replacement = estimate.Replacements.Where(Passes)
            .OrderByDescending(r => r.DeltaCoinsPerHour).Take(1).ToList();
        return estimate with { Changes = change, Replacements = replacement };
    }

    internal static bool Passes(double delta, double? paybackHours)
        => delta >= MinDeltaCoinsPerHour && (paybackHours == null || paybackHours <= MaxPaybackHours);

    private static bool Passes(MinionReplacementChange replacement)
        => (!replacement.CostIsFloor || replacement.Cost > 0) && Passes(replacement.DeltaCoinsPerHour,
            PaybackOf(replacement.Cost, replacement.DeltaCoinsPerHour));

    private Recommendation Group(RecommendationContext ctx, List<Advice> group, DateTime seenAt)
    {
        var first = group[0];
        var delta = group.Sum(a => a.Delta);
        var cost = first.Recurring ? (double?)null : group.Sum(a => a.Cost);
        var costIsFloor = group.Any(a => a.CostIsFloor);
        var affordable = InvestmentRecommendations.Affordable(cost, ctx.Purse);
        var item = new Recommendation
        {
            Kind = Kind, Id = IdOf(first), Type = RecommendationTypes.Investment, OnClick = TravelStep.PrivateIsland.WarpCommand,
            DataState = ctx.DataStateOf(seenAt), DataSeenAt = seenAt, Title = TitleOf(first, group.Count),
            Value = ValueOf(delta, cost, costIsFloor),
            Affordable = costIsFloor && affordable == true ? null : affordable,
        };
        item.Summary = SummaryOf(first, delta, cost, costIsFloor);
        item.Steps = group.Select(StepOf).Prepend(TravelStep.Step(TravelStep.PrivateIsland, ctx)).ToList();
        return item;
    }

    /// <summary>The same change on many minions shares one id; a replacement is per minion.</summary>
    private static string IdOf(Advice advice)
        => advice.Kind == ReplaceKind ? $"{Kind}:{ReplaceKind}:{advice.Minion.Key}" : $"{Kind}:{advice.Kind}:{advice.Tag}";

    private static ValueEstimate ValueOf(double delta, double? cost, bool costIsFloor) => new()
    {
        // a recurring fuel has no one-off cost (0, its upkeep is already netted in the gain), so the investment order treats it
        // as free with a gain; it still has no payback (null, never 0)
        CoinsPerHour = Math.Round(delta, 1), RateBasis = "wall_hour", UpfrontCost = cost ?? 0,
        PaybackHours = cost == null || costIsFloor ? null : Math.Round(cost.Value / delta, 1),
        // the recipe cost of a replacement misses unpriced ingredients, the item prices of the rest are current market prices
        Confidence = costIsFloor ? "low" : "medium", Basis = "formula"
    };

    private static string TitleOf(Advice advice, int count)
    {
        // one item per (kind, tag): the item it replaces differs per minion, the steps say which
        var replaces = count == 1 ? advice.Replaces : null;
        var minions = count == 1 ? MinionLabel.Of(advice.Minion.Minion) : $"{count} minions";
        return advice.Kind switch
        {
            ReplaceKind => $"Replace {minions} with a {advice.Name}",
            "tier" => $"Upgrade {minions} to {advice.Name}",
            "fuel" => $"Use {advice.Name} on {minions}",
            "shipping" => $"Add a {advice.Name} to {minions}",
            _ => replaces == null ? $"Add {advice.Name} to {minions}" : $"Use {advice.Name} on {minions} instead of {MinionCollectText.ItemName(replaces)}"
        };
    }

    private static string SummaryOf(Advice advice, double delta, double? cost, bool costIsFloor)
    {
        var gain = $"+{MinionCollectText.Coins((long)delta)} coins/h";
        if (cost == null)
            return $"{gain} with the running cost of the fuel already deducted. Assumes you collect about every {MinionSetupCache.AwayHours:0} h.";
        var pays = $"{(costIsFloor ? "at least " : "")}{MinionCollectText.Coins((long)cost.Value)} one-off, pays back in {(costIsFloor ? "at least " : "")}{MinionCollectText.Duration(TimeSpan.FromHours(cost.Value / delta))}";
        return $"{gain} for {pays}. Assumes you collect about every {MinionSetupCache.AwayHours:0} h.";
    }

    private static GuideStep StepOf(Advice advice) => new()
    {
        Text = advice.Kind == ReplaceKind
            ? $"{MinionLabel.Of(advice.Minion.Minion)}: replace with a {advice.Name}"
            : $"{MinionLabel.Of(advice.Minion.Minion)}: {Verb(advice)}",
        Status = GuideStepStatus.Todo
    };

    private static string Verb(Advice advice)
        => advice switch
        {
            { Kind: "tier", Tag: "SUNFLOWER_GENERATOR_12" } => "upgrade to tier 12 at SkyMart",
            { Kind: "tier", Tag: "COPPER_GENERATOR_12" } => "trade for tier 12 with Bulvar",
            { Kind: "tier" } when advice.Tag.EndsWith("_12") => "check the tier 12 upgrade requirements in Minion Recipes",
            { Kind: "tier" } => $"use Quick-Upgrade Minion to reach {advice.Name}",
            { Replaces: null } => $"add {advice.Name}",
            _ => $"swap {MinionCollectText.ItemName(advice.Replaces)} for {advice.Name}"
        };
}
