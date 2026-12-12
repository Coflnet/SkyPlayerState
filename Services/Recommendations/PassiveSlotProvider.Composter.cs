using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

// The composter slot. `Composter` inside this class is the kind constant, the model is written `Models.Composter`.
public partial class PassiveSlotProvider
{
    /// <summary>
    /// Scan until the menu was read (after the first login); then a fill item: due when the composter has run dry (at
    /// <see cref="ComposterOutlook.DryAt"/>), "running" before that. Compost waiting in the menu is its own collect item
    /// (<see cref="ComposterCollect"/>). Reads nothing but the state.
    /// </summary>
    private static async Task<List<Recommendation>> EvaluateComposter(RecommendationContext ctx, CancellationToken ct)
    {
        var composter = ctx.Info?.Composter;
        if (composter == null || composter.SeenAt == default)
            return [ComposterScan(ctx, null)];
        if (ctx.IsStale(composter.SeenAt))
            return [ComposterScan(ctx, composter.SeenAt)];
        var main = await ComposterMain(ctx, composter, ct);
        return ComposterCollect(ctx, composter) is { } collect ? [collect, main] : [main];
    }

    private static async Task<Recommendation> ComposterMain(RecommendationContext ctx, Models.Composter composter, CancellationToken ct)
    {
        var upgradesKnown = composter.UpgradesSeenAt != default && !ctx.IsStale(composter.UpgradesSeenAt);
        var outlook = ComposterOutlook.Of(composter, upgradesKnown);
        if (outlook == null)
            return UpgradesScan(ctx, composter.UpgradesSeenAt);
        var task = await TaskOrNull(ctx, "Composter", ct);
        return outlook.Composts > 0 && outlook.DryAt > ctx.Now ? ComposterRunning(composter, outlook, task) : await ComposterFill(ctx, composter, outlook, task);
    }

    /// <summary>
    /// The compost "Compost Available" showed at the last read, as something to pick up; null when none or not known.
    /// Ranking is left to the checklist sort: with a price it leads by profit per active minute (picking up is quick and the
    /// player is at the composter anyway), without one it follows a due refill, which has a rate. The mod is not known to
    /// upload the chest again after the click, so the item is shown until another menu is opened (see <see cref="LeftComposterSince"/>) or the composter menu is read again.
    /// </summary>
    private static Recommendation ComposterCollect(RecommendationContext ctx, Models.Composter composter)
    {
        var waiting = composter.LastCompostToClaim;
        if (waiting <= 0 || LeftComposterSince(ctx, composter.SeenAt))
            return null;
        var count = waiting.ToString("N0", Invariant);
        var item = Slot(Composter, "composter:collect", RecommendationTypes.Collect, $"Collect {count} compost from your Composter", null, "/warp garden");
        item.Summary = $"{count} compost was waiting in the Composter when you last opened it.";
        item.Value = CompostValue(waiting, ctx);
        item.DataState = ctx.DataStateOf(composter.SeenAt);
        item.DataSeenAt = composter.SeenAt;
        item.Steps =
        [
            TravelStep.Step(TravelStep.Garden, ctx, RecentMenu.Composter),
            InPlaceStep("Open the Composter", RecentMenu.Composter, ctx),
            Step($"Click Collect Compost for the {count} compost", null, GuideStepStatus.Todo),
        ];
        return item;
    }

    /// <summary>
    /// True when a menu other than the Composter (or its upgrades) was opened after the reading: the click on Collect, if
    /// any, came before that, and the mod does not upload the Composter again after it, so the count is not trusted.
    /// </summary>
    private static bool LeftComposterSince(RecommendationContext ctx, DateTime seenAt)
    {
        var views = ctx.State?.RecentViews?.ToArray() ?? [];
        return views.Any(v => v != null && v.OpenedAt > seenAt
            && v.Name != RecentMenu.Composter.Title && v.Name != RecentMenu.ComposterUpgrades.Title);
    }

    /// <summary>Count times the Bazaar price of compost; null (unknown) without a price.</summary>
    private static ValueEstimate CompostValue(int count, RecommendationContext ctx)
    {
        if (!ctx.Prices.TryGetValue("COMPOST", out var price) || price <= 0)
            return null;
        return new ValueEstimate { OneOffProfit = price * (double)count, Confidence = "low", Basis = "formula" };
    }

    private static Recommendation ComposterScan(RecommendationContext ctx, DateTime? seenAt)
    {
        var item = Scan(ctx, Composter, "Open your Composter", "Open the Composter in your Garden once so its fill level and upgrades are known.",
            TravelStep.Garden, "Open the Composter", RecentMenu.Composter);
        if (seenAt == null)
            return item;
        item.DataState = DataStates.Stale;
        item.DataSeenAt = seenAt;
        return item;
    }

    /// <summary>The fill level is known but the speed upgrade is not, so the run time is not: open the upgrades once.</summary>
    private static Recommendation UpgradesScan(RecommendationContext ctx, DateTime upgradesSeenAt)
    {
        var item = Scan(ctx, Composter, "Check your Composter upgrades", "Open Composter Upgrades once so the advisor knows how long it runs.",
            TravelStep.Garden, "Open the Composter", RecentMenu.Composter);
        item.Steps.Add(InPlaceStep("Open Composter Upgrades", RecentMenu.ComposterUpgrades, ctx));
        if (upgradesSeenAt != default)
        {
            item.DataState = DataStates.Stale;
            item.DataSeenAt = upgradesSeenAt;
        }
        return WithSteps(item, item.Steps);
    }

    private static Recommendation ComposterRunning(Models.Composter composter, ComposterOutlook outlook, TaskResult task)
    {
        var item = ComposterBase(composter, outlook, task, "composter:running", "Your Composter is running");
        item.OnClick = null;
        item.Summary = $"Paid for {outlook.Composts.ToString("N0", Invariant)} more compost at {outlook.CycleSeconds?.ToString("0.#", Invariant)} s each, then it is out of {Limit(outlook)}.";
        item.Steps = [Step("Wait until it runs dry", null, GuideStepStatus.Doing)];
        return item;
    }

    private static async Task<Recommendation> ComposterFill(RecommendationContext ctx, Models.Composter composter, ComposterOutlook outlook, TaskResult task)
    {
        var item = ComposterBase(composter, outlook, task, "composter:fill", "Refill your Composter");
        item.DueAt = outlook.DryAt <= ctx.Now ? outlook.DryAt : ctx.Now; // a read time ahead of this clock must not postpone it
        item.Summary = FillSummary(composter, outlook);
        var tags = task == null ? ClickPurchases.TagsByName(null) : ClickPurchases.TagsByName(await ctx.TaskParams());
        WithSteps(item, ComposterSteps(ctx, composter, outlook, task, tags));
        OpenBuyOrders.Apply(item, ctx);
        return item;
    }

    private static Recommendation ComposterBase(Models.Composter composter, ComposterOutlook outlook, TaskResult task, string id, string title)
    {
        var item = Slot(Composter, id, RecommendationTypes.Slot, title, task, "/warp garden");
        item.DueAt = outlook.DryAt;
        item.DataState = DataStates.Fresh;
        item.DataSeenAt = composter.SeenAt;
        if (item.Value != null)
            item.Value.RunsAloneMinutes = outlook.FullRuntime?.TotalMinutes;
        return item;
    }

    private static string FillSummary(Models.Composter composter, ComposterOutlook outlook)
    {
        var text = $"Out of {Limit(outlook)}. Last seen with {Amount(composter.MatterStored)} organic matter and {Amount(composter.FuelStored)} fuel, "
            + $"one compost takes {Amount(ComposterOutlook.MatterCost(composter))} and {Amount(ComposterOutlook.FuelCost(composter))}.";
        return composter.LastCompostToClaim > 0 ? $"{text} {composter.LastCompostToClaim.ToString("N0", Invariant)} compost was waiting." : text;
    }

    /// <summary>What the stored amounts run out of first.</summary>
    private static string Limit(ComposterOutlook outlook) => (outlook.NeedsMatter, outlook.NeedsFuel) switch
    {
        (true, true) => "organic matter and fuel",
        (true, false) => "organic matter",
        _ => "fuel"
    };

    private static List<GuideStep> ComposterSteps(RecommendationContext ctx, Models.Composter composter, ComposterOutlook outlook, TaskResult task,
        IReadOnlyDictionary<string, string> tags)
    {
        var steps = new List<GuideStep>
        {
            TravelStep.Step(TravelStep.Garden, ctx, RecentMenu.Composter),
            InPlaceStep("Open the Composter", RecentMenu.Composter, ctx)
        };
        var purchases = BazaarClicks(task).ToList();
        if (purchases.Count != 2)
        {
            steps.AddRange(GenericFillSteps(composter, outlook));
            return steps;
        }
        // the task lists the crop first, then the fuel
        if (outlook.FillsMatter(composter))
            steps.Add(FillStep(purchases[0], tags));
        if (outlook.FillsFuel(composter))
            steps.Add(FillStep(purchases[1], tags));
        return steps;
    }

    private static IEnumerable<GuideStep> GenericFillSteps(Models.Composter composter, ComposterOutlook outlook)
    {
        if (outlook.FillsMatter(composter))
            yield return Step($"Add organic matter (up to {Amount(composter.MatterCap)})", null, GuideStepStatus.Todo);
        if (outlook.FillsFuel(composter))
            yield return Step($"Add fuel (up to {Amount(composter.FuelCap)})", null, GuideStepStatus.Todo);
    }

    private static GuideStep FillStep(string click, IReadOnlyDictionary<string, string> tags)
    {
        var step = Step($"Fill it with {click["/bz ".Length..]}", click, GuideStepStatus.Todo);
        step.Purchase = ClickPurchases.For(click, tags);
        return step;
    }

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>"3,920", "250k" or "1.2M".</summary>
    private static string Amount(long value) => value switch
    {
        >= 1_000_000 => (value / 1e6).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 100_000 => (value / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        _ => value.ToString("N0", CultureInfo.InvariantCulture)
    };
}
