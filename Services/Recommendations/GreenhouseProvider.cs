using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Which Greenhouse mutations to set up, for players with a Greenhouse signal (<see cref="ExtractedInfo.Greenhouse"/>, state
/// only, no store read, no scan). The grid is world state and unknown, so every item is an investment per plant slot: the
/// <see cref="TopCount"/> best mutations, each with the cost of its recipe parents and the payback.
/// <list type="bullet">
/// <item>Candidates: advisable mutations whose parents are known (base crops, or mutations the "All Mutations" menu showed as
/// discovered or analyzed); every advisable one when that menu was never read.</item>
/// <item>Harvest value: the mutation item (<see cref="ItemValue"/>) plus its drops at <see cref="CropValue"/>.</item>
/// <item>Rate per plant slot and hour: harvest value / ((stages to harvest + 1 / spawn chance) × growth cycle) / size². The
/// cycle is the one measured from "Crop Diagnostics", else <see cref="BaselineCycle"/>.</item>
/// <item>Cost: the mutation parents (plants × instant-buy price) and bought ingredients like Fermento; grown base crops, Fire and
/// Dead Plant are free, and surfaces are ignored. One ring of parents can feed several slots, so the cost is per setup, the rate per slot.</item>
/// <item>Left out: a rate under <see cref="MinCoinsPerDay"/> per slot and day, and everything while the bazaar buy prices are missing.
/// The payback is unknown (null) at cost 0. A costly item carries no rate basis, so the mod shows its payback; a free one is a passive slot (wall_hour).</item>
/// </list>
/// Low confidence: spawn chance, water, decay, effects, Farming Fortune and the NPC prices are UNVERIFIED. A mutation with an
/// unpriced item or parent is left out, never valued 0.
/// </summary>
public class GreenhouseProvider : IRecommendationProvider
{
    public const string Kind = "greenhouse";
    public const string GrowIdPrefix = Kind + ":grow:";
    public const int TopCount = 3;
    /// <summary>Below this rate per plant slot and day nothing is advised (UNVERIFIED tuning value): not worth the replanting.</summary>
    public const double MinCoinsPerDay = 1000;
    /// <summary>The cycle at no growth bonus (14400 s / (1 + bonuses)); used until a "Crop Diagnostics" view measured the real one.</summary>
    public static readonly TimeSpan BaselineCycle = TimeSpan.FromHours(4);
    /// <summary>The Crop Analyzer charges this many coins per copper (wiki mirror, 2026-12-07; UNVERIFIED).</summary>
    public const double AnalysisFeePerCopper = 2000;
    /// <summary>Above this ratio of instant-buy to instant-sell price a sell offer would not fill near the buy price: the market is too thin.</summary>
    public const double MaxSpread = 3;
    private const string GardenCommand = "/warp garden";

    private readonly GreenhouseCatalog catalog;

    /// <summary>A null catalog is the embedded one (tests build the provider with no arguments).</summary>
    public GreenhouseProvider(GreenhouseCatalog? catalog = null) => this.catalog = catalog ?? GreenhouseCatalog.Embedded;

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        // a harvest and replant round of one plot: 5 to 15 minutes (UNVERIFIED tuning value)
        new() { Kind = Kind, DisplayName = "Greenhouse mutations", Group = "Garden", DefaultActiveMinutesMin = 5, DefaultActiveMinutesMax = 15 },
    ];

    public Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Recommendation>>(Build(ctx));

    private IReadOnlyList<Recommendation> Build(RecommendationContext ctx)
    {
        if (ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now) || ctx.ProfileId == Guid.Empty)
            return [];
        if (ctx.Info?.Greenhouse?.TryGetValue(ctx.ProfileId, out var reading) != true || reading == null || ctx.IsStale(reading.SeenAt))
            return [];
        if (ctx.BuyPrices.Count == 0)
            return [];
        var (cycle, measured) = CycleOf(reading, ctx);
        var ranked = Rank(Candidates(reading), ctx, cycle).Select(r => GrowItem(ctx, reading, r, cycle, measured));
        return ctx.TakeVisible(ranked, Kind, i => i.Id, TopCount).ToList();
    }

    /// <summary>One mutation with what a harvest is worth, its rate per plant slot and hour and the cost of its parents.</summary>
    internal sealed record Ranked(GreenhouseMutation Mutation, Valued Item, double PerHarvest, double PerHour, double Cost);

    /// <summary>A value with the way it was reached, for the text.</summary>
    internal sealed record Valued(double Coins, string How);

    private IEnumerable<GreenhouseMutation> Candidates(GreenhouseReading reading)
    {
        var advisable = catalog.Mutations.Where(m => m.Advise && m.SpawnChance != null);
        if (reading.MutationsSeenAt == default)
            return advisable;
        return advisable.Where(m => m.Recipe.All(i => IsKnownParent(i.Item, reading)));
    }

    /// <summary>A base crop (or Fire, Dead Plant, Fermento) is always at hand; a mutation parent must have been discovered.</summary>
    private bool IsKnownParent(string item, GreenhouseReading reading)
        => catalog.Crop(item) != null || reading.KnownMutations.Contains(item);

    /// <summary>The measured cycle when it is plausible and not from before the first login, else the baseline; the flag tells which.</summary>
    internal static (TimeSpan Cycle, bool Measured) CycleOf(GreenhouseReading reading, RecommendationContext ctx)
    {
        if (reading.CycleSeconds is not { } seconds || ctx.IsStale(reading.CycleSeenAt))
            return (BaselineCycle, false);
        var cycle = TimeSpan.FromSeconds(seconds);
        var plausible = cycle >= GreenhouseParser.MinCycle && cycle <= GreenhouseParser.MaxCycle;
        return plausible ? (cycle, true) : (BaselineCycle, false);
    }

    internal List<Ranked> Rank(IEnumerable<GreenhouseMutation> candidates, RecommendationContext ctx, TimeSpan cycle)
        => candidates.Select(m => Evaluate(m, ctx, cycle)).Where(r => r != null && r.PerHour * 24 >= MinCoinsPerDay).Select(r => r!)
            .OrderByDescending(r => r.PerHour).ThenBy(r => r.Mutation.Tag, StringComparer.Ordinal).ToList();

    private Ranked? Evaluate(GreenhouseMutation mutation, RecommendationContext ctx, TimeSpan cycle)
    {
        var item = ItemValue(mutation, ctx);
        var drops = DropsValue(mutation, ctx.Prices);
        var cost = ParentsCost(mutation, ctx.BuyPrices);
        if (item == null || drops == null || cost == null)
            return null;
        var perHarvest = item.Coins + drops.Value;
        return new Ranked(mutation, item, perHarvest, PerHour(perHarvest, mutation, cycle), cost.Value);
    }

    /// <summary>
    /// Coins one plant slot earns per hour: a harvest every (stages to harvest + the cycles an empty slot waits for the spawn)
    /// growth cycles, spread over the slots the mutation covers.
    /// </summary>
    internal static double PerHour(double perHarvest, GreenhouseMutation mutation, TimeSpan cycle)
    {
        var cycles = mutation.StagesToHarvest + 1 / mutation.SpawnChance!.Value;
        return perHarvest / (cycles * cycle.TotalHours) / (mutation.Size * mutation.Size);
    }

    /// <summary>
    /// What the mutation item is worth: the better of selling it and analyzing it for copper (only while copper has a derived
    /// value). Selling is a sell offer at the instant-buy price minus the bazaar tax when the spread is at most
    /// <see cref="MaxSpread"/> (a thin market's instant-sell price is far below what an offer fills at), else the instant-sell price.
    /// Null when it has no price and copper does not give a positive value.
    /// </summary>
    internal static Valued? ItemValue(GreenhouseMutation mutation, RecommendationContext ctx)
    {
        var sale = SaleValue(mutation.Tag, ctx);
        double? copper = CopperValue.Info.IsFallback ? null : CopperGain(mutation, CopperValue.Info.CoinsPerCopper);
        if (copper > 0 && (sale == null || copper > sale.Coins))
            return new Valued(copper.Value, "analyzed for copper");
        return sale;
    }

    private static Valued? SaleValue(string tag, RecommendationContext ctx)
    {
        var sell = PriceOf(tag, ctx.Prices);
        var buy = PriceOf(tag, ctx.BuyPrices);
        if (sell != null && buy != null && buy / sell <= MaxSpread)
            return new Valued(buy.Value * (1 - PassiveBudget.BazaarSellTax), "if sold via sell offer");
        return sell == null ? null : new Valued(sell.Value, "at insta-sell");
    }

    /// <summary>Coins one analysis earns after the fee per copper (the mutation itself is used up).</summary>
    internal static double CopperGain(GreenhouseMutation mutation, double coinsPerCopper)
        => mutation.CopperPerAnalysis * (coinsPerCopper - AnalysisFeePerCopper);

    private double? DropsValue(GreenhouseMutation mutation, IReadOnlyDictionary<string, long> prices)
    {
        double total = 0;
        foreach (var drop in mutation.Drops)
        {
            var unit = CropValue(catalog.Crop(drop.Item), prices);
            if (unit == null)
                return null;
            total += unit.Value * drop.Amount;
        }
        return total;
    }

    /// <summary>
    /// Coins one raw crop piece is worth: the better of the NPC price and the enchanted item's price / 160 (raw crops have no
    /// real bazaar market and the price lists are whole coins, so a raw price would round to 0). Null when neither is known.
    /// </summary>
    internal static double? CropValue(GreenhouseCrop? crop, IReadOnlyDictionary<string, long> prices)
    {
        if (crop == null)
            return null;
        var enchanted = PriceOf(crop.EnchantedTag, prices) / GreenhouseCrop.CompactionRatio;
        var best = new[] { crop.NpcPrice, enchanted }.Where(v => v > 0).Select(v => v!.Value).DefaultIfEmpty(-1).Max();
        return best > 0 ? best : null;
    }

    /// <summary>The tag an ingredient is bought under: a mutation parent or a bought item (Fermento); null for what is grown or free.</summary>
    private string? BoughtTag(string item)
        => catalog.ByTag(item) != null ? item : catalog.Crop(item) is { IsBought: true } crop ? crop.BazaarTag : null;

    /// <summary>The cost of the bought parents at their instant-buy price; null when one has none.</summary>
    private double? ParentsCost(GreenhouseMutation mutation, IReadOnlyDictionary<string, long> buyPrices)
    {
        double total = 0;
        foreach (var parent in mutation.Recipe)
        {
            var tag = BoughtTag(parent.Item);
            if (tag == null)
                continue;
            var price = PriceOf(tag, buyPrices);
            if (price == null)
                return null;
            total += price.Value * parent.PlantCount;
        }
        return total;
    }

    private static double? PriceOf(string? tag, IReadOnlyDictionary<string, long> prices)
        => tag != null && prices.TryGetValue(tag, out var price) && price > 0 ? price : null;

    private Recommendation GrowItem(RecommendationContext ctx, GreenhouseReading reading, Ranked best, TimeSpan cycle, bool measured)
    {
        var perDay = Rounded(best.PerHour * 24);
        var cost = Rounded(best.Cost);
        return new Recommendation
        {
            Kind = Kind, Id = GrowIdPrefix + best.Mutation.Tag, Type = RecommendationTypes.Investment,
            Title = $"Grow {best.Mutation.Name} in your Greenhouse",
            Summary = $"{Scope(reading)} {best.Mutation.Name} pays about {BankProvider.Coins(perDay)} coins per day per plant slot " +
                      $"({BankProvider.Coins(Rounded(best.PerHarvest))} per harvest, the mutation {best.Item.How}; {best.Mutation.StagesToHarvest} growth stages of {CycleText(cycle, measured)}; " +
                      $"it sprouts in about {Math.Round(1 / best.Mutation.SpawnChance!.Value)} cycles). {CostText(cost)}{Note(best.Mutation)}",
            OnClick = GardenCommand,
            Value = new ValueEstimate
            {
                CoinsPerHour = perDay / 24, RateBasis = cost > 0 ? null : "wall_hour", UpfrontCost = cost, PaybackHours = PaybackHours(cost, perDay / 24),
                Basis = "formula", Confidence = "low"
            },
            Affordable = ctx.Purse == null ? null : cost <= ctx.Purse,
            DataState = ctx.DataStateOf(reading.SeenAt), DataSeenAt = reading.SeenAt
        };
    }

    private static string CostText(double cost)
        => cost > 0
            ? $"At today's prices its parents cost about {BankProvider.Coins(cost)} coins (one ring of parents can feed several slots)."
            : "Its parents are base crops you grow yourself.";

    /// <summary>Hours to earn the cost back; unknown at cost 0 (nothing to pay back), never 0.</summary>
    private static double? PaybackHours(double cost, double perHour) => cost > 0 && perHour > 0 ? cost / perHour : null;

    private static string Scope(GreenhouseReading reading)
        => reading.MutationsSeenAt == default ? "Of all mutations (your discovered ones are not known yet)," : "Of the mutations you can grow,";

    /// <summary>"2h 0m", with ", the default" when it is the baseline and not the player's measured cycle.</summary>
    private static string CycleText(TimeSpan cycle, bool measured)
    {
        var text = $"{(int)cycle.TotalHours}h {cycle.Minutes}m";
        return measured ? text : $"{text}, the default";
    }

    private static string Note(GreenhouseMutation mutation) => string.IsNullOrEmpty(mutation.Note) ? "" : " " + mutation.Note;

    /// <summary>Two significant digits, so prices that move a little do not change the text.</summary>
    private static double Rounded(double value)
    {
        if (value < 100)
            return Math.Round(value, 0);
        var scale = Math.Pow(10, Math.Floor(Math.Log10(value)) - 1);
        return Math.Round(value / scale, 0) * scale;
    }
}
