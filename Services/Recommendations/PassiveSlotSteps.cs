using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// The concrete steps of the forge fill and Kat start slots, built from the task's picks (<see cref="SlotPlan"/>) and
/// the current state: which items to start in how many slots, which materials are missing, and the order of the
/// trip. With a Booster Cookie the Bazaar and the Auction House work from anywhere, so the hub detour is dropped;
/// without one (or unknown) the materials are bought in the Hub first. Materials count from the inventory only:
/// nothing confirms that the Forge or Kat take them from sacks, so a short count says to check the sacks with /gfs.
/// </summary>
public static class PassiveSlotSteps
{
    private const string SacksMarker = "\nAlready in your sacks? ";

    /// <summary>
    /// Rebuilds title, steps, click and summary of a <c>forge:fill</c> or <c>kat:start</c> item that has a plan, against
    /// the CURRENT purse and risky_picks preference. False when the plan no longer fits (nothing affordable, Kat pick
    /// too expensive or risky): the item then carries nothing of the plan and the caller drops it. True for an item
    /// without a plan (nothing to check).
    /// </summary>
    public static bool Apply(Recommendation item, RecommendationContext ctx)
    {
        if (item?.Plan == null || ctx == null)
            return true;
        if (item.Id == "forge:fill" && item.Plan.Forge?.Count > 0)
            return ApplyForge(item, ctx);
        if (item.Id == "kat:start" && item.Plan.Kat != null)
            return ApplyKat(item, ctx);
        return true;
    }

    /// <summary>The item without the plan's value, summary and click, for a plan that no longer fits.</summary>
    internal static void ClearPlan(Recommendation item)
    {
        item.Plan = null;
        item.Value = null;
        item.Summary = null;
        item.OnClick = null;
        item.Steps = null;
    }

    // ── forge ──

    /// <summary>One item, the number of slots it takes and what buying its missing inputs costs.</summary>
    public sealed record SlotShare(ForgePick Pick, int Slots, double BuyCost = 0);

    /// <summary>
    /// Fills <paramref name="freeSlots"/> best item first. An item takes at most as many slots as its market absorbs
    /// during one craft (daily volume times the craft duration in days, at least 1), the rest goes to the next best.
    /// With a <paramref name="budget"/> an item takes only as many slots as the coins for its missing inputs allow
    /// (<paramref name="have"/> are the inventory counts); an item that does not fit one craft is skipped for the next one.
    /// Slots no pick can take stay empty.
    /// </summary>
    public static List<SlotShare> Assign(IEnumerable<ForgePick> picks, int freeSlots, long? budget = null, IReadOnlyDictionary<string, int> have = null)
    {
        var result = new List<SlotShare>();
        var left = freeSlots;
        var remaining = budget;
        var stock = new Dictionary<string, int>(have ?? new Dictionary<string, int>());
        foreach (var pick in picks)
        {
            if (left <= 0)
                break;
            var slots = AffordableSlots(pick, Math.Min(left, MarketCap(pick)), remaining, stock);
            if (slots <= 0)
                continue;
            var cost = BuyCost(pick, slots, stock);
            remaining -= double.IsInfinity(cost) ? 0 : (long)Math.Ceiling(cost);
            Consume(pick, slots, stock);
            // an unknown cost only gets here without a budget (callers always pass one): it is not shown as a number
            result.Add(new SlotShare(pick, slots, double.IsInfinity(cost) ? 0 : cost));
            left -= slots;
        }
        return result;
    }

    private static int AffordableSlots(ForgePick pick, int wanted, long? remaining, Dictionary<string, int> stock)
    {
        if (remaining == null)
            return wanted;
        var slots = wanted;
        while (slots > 0 && BuyCost(pick, slots, stock) > remaining)
            slots--;
        return slots;
    }

    /// <summary>
    /// Coins for the inputs of <paramref name="slots"/> crafts that the inventory does not cover: every ingredient that
    /// costs coins (Bazaar, crafted, NPC; not bits, copper or motes). Ingredients without a price make the known sum a
    /// lower bound only, so the craft cost scaled by the share still to buy is used when it is higher; with neither
    /// the cost is unknown (<see cref="double.PositiveInfinity"/>) and the pick does not fit any budget.
    /// </summary>
    private static double BuyCost(ForgePick pick, int slots, Dictionary<string, int> stock)
    {
        var known = 0.0;
        double needed = 0, missing = 0;
        var unknownMissing = false;
        foreach (var ingredient in pick.Ingredients.Where(i => i.CostsCoins()))
        {
            var lacking = LackingCount(ingredient, slots, stock);
            needed += ingredient.Count * slots;
            missing += lacking;
            unknownMissing |= lacking > 0 && ingredient.UnitCost <= 0;
            known += lacking * ingredient.UnitCost;
        }
        if (!unknownMissing)
            return known;
        if (pick.CraftCost <= 0 || needed <= 0)
            return double.PositiveInfinity;
        return Math.Max(known, pick.CraftCost * slots * missing / needed);
    }

    /// <summary>Units still to pay for: coins are never in the inventory, items are covered by what the player holds.</summary>
    private static int LackingCount(MaterialNeed ingredient, int slots, Dictionary<string, int> stock)
        => ingredient.IsCoins() ? ingredient.Count * slots : Math.Max(0, ingredient.Count * slots - stock.GetValueOrDefault(ingredient.ItemId));

    private static void Consume(ForgePick pick, int slots, Dictionary<string, int> stock)
    {
        foreach (var ingredient in pick.Ingredients.Where(i => i.CostsCoins() && !i.IsCoins()))
            stock[ingredient.ItemId] = Math.Max(0, stock.GetValueOrDefault(ingredient.ItemId) - ingredient.Count * slots);
    }

    /// <summary>
    /// What the player gets for the free slots now: risky picks only when the player turned them on, then
    /// <see cref="Assign"/> with half of the purse (<see cref="PassiveBudget"/>, an assumed one when it is unknown) and the
    /// current stock (<see cref="StockCounts"/>: inventory, sacks and incoming buy orders).
    /// </summary>
    public static List<SlotShare> Plan(IEnumerable<ForgePick> picks, RecommendationContext ctx, int freeSlots)
    {
        var allowed = RiskyAllowed(ctx);
        var candidates = picks.Where(p => allowed || PickRisk.Reasons(p).Count == 0);
        var list = candidates.ToList();
        return Assign(list, freeSlots, PassiveBudget.Limit(ctx), StockCounts(ctx, ForgeRequirement(list, freeSlots)));
    }

    /// <summary>The player enabled the <see cref="PassiveSlotProvider.RiskyPicks"/> kind.</summary>
    public static bool RiskyAllowed(RecommendationContext ctx)
        => !ctx.Preferences.IsKindHidden(PassiveSlotProvider.RiskyPicksKind, ctx.Now);

    /// <summary>
    /// A Kat plan the player may be shown: not risky (unless enabled) and its pet, missing materials and fee fit
    /// the budget. A pet already in the inventory costs nothing.
    /// </summary>
    public static bool KatAllowed(KatPick kat, RecommendationContext ctx)
    {
        if (kat == null)
            return false;
        if (!RiskyAllowed(ctx) && PickRisk.Reasons(kat).Count > 0)
            return false;
        return KatSpend(kat, ctx) <= PassiveBudget.Limit(ctx);
    }

    private static double KatSpend(KatPick kat, RecommendationContext ctx)
    {
        var have = StockCounts(ctx, KatRequirement(kat));
        var pet = PetOwned(kat, ctx.State) ? 0 : kat.PurchaseCost;
        return pet + kat.UpgradeCost + MissingMaterialCost(kat, have);
    }

    /// <summary>
    /// The inventory holds the pet: its tag and its rarity (petInfo tier, else the item footer) match the pick's. A pet
    /// whose rarity is unknown does not count, so its cost stays in the plan (the conservative side).
    /// </summary>
    internal static bool PetOwned(KatPick kat, StateObject state)
    {
        if (string.IsNullOrEmpty(kat.ItemTag) || string.IsNullOrEmpty(kat.Rarity))
            return false;
        return (state?.Inventory ?? []).Any(i => i?.Tag == kat.ItemTag
            && string.Equals(GearNormalizer.NormalizePet(i)?.Tier, kat.Rarity, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// What the materials still missing cost, each at its own price (a stack of an expensive and a cheap material is
    /// not one average). A material without a price takes its share of the total that the priced ones leave over.
    /// </summary>
    private static double MissingMaterialCost(KatPick kat, Dictionary<string, int> have)
    {
        var priced = kat.Materials.Where(m => m.UnitCost > 0).ToList();
        var pricedTotal = priced.Sum(m => m.Cost);
        var cost = priced.Sum(m => Missing(m, have) * m.UnitCost);
        var unpriced = kat.Materials.Where(m => m.UnitCost <= 0).ToList();
        var required = unpriced.Sum(m => m.Count);
        if (required <= 0)
            return cost;
        var leftOver = Math.Max(0, kat.MaterialCost - pricedTotal);
        return cost + leftOver * unpriced.Sum(m => Missing(m, have)) / required;
    }

    private static int Missing(MaterialNeed material, Dictionary<string, int> have)
        => Math.Max(0, material.Count - have.GetValueOrDefault(material.ItemId));

    internal static int MarketCap(ForgePick pick)
    {
        var perCraft = pick.VolumePerDay * pick.DurationSeconds / TimeSpan.SecondsPerDay;
        return (int)Math.Clamp(Math.Floor(perCraft), 1, int.MaxValue);
    }

    /// <summary>
    /// The picks the player's Heart of the Mountain tier allows: a pick whose recipe needs a higher tier than the known one
    /// is dropped, but only when the tier is exact (a lower bound proves nothing: the real tier may allow the recipe). An
    /// unknown or inexact tier keeps every pick (the requirement is then listed as unknown, see <see cref="HotmRequirements"/>).
    /// </summary>
    internal static List<ForgePick> AllowedByHotm(IEnumerable<ForgePick> picks, RecommendationContext ctx)
    {
        if (HotmTiers.Of(ctx.Info) is not { Exact: true } known)
            return picks?.ToList();
        return picks?.Where(p => p.RequiredHotMLevel <= known.Tier).ToList();
    }

    /// <summary>
    /// The Heart of the Mountain requirement of the picks (the highest tier among them), evaluated against the known tier
    /// (<see cref="TaskRequirement.Met"/> null while it is unknown); null when no pick needs one.
    /// </summary>
    internal static List<TaskRequirement> HotmRequirements(IEnumerable<ForgePick> picks, RecommendationContext ctx)
    {
        var needed = picks?.Select(p => p.RequiredHotMLevel).DefaultIfEmpty(0).Max() ?? 0;
        if (needed <= 0)
            return null;
        var evaluated = RequirementEvaluator.Evaluate([TaskRequirement.HeartOfTheMountain(needed)], new RequirementContext(null, ctx.Info));
        if (HotmTiers.Of(ctx.Info) is not { Exact: true })
            evaluated.ForEach(r => r.Met = r.Met == true ? true : null); // a lower bound cannot prove it is missing
        return evaluated;
    }

    private static bool ApplyForge(Recommendation item, RecommendationContext ctx)
    {
        var free = ForgeSlotsView.Of(ctx.Info)?.Free ?? 0;
        var allowed = AllowedByHotm(item.Plan.Forge, ctx);
        var shares = Plan(allowed, ctx, free);
        if (shares.Count == 0)
        {
            ClearPlan(item);
            return false;
        }
        var needs = shares.SelectMany(s => s.Pick.Ingredients.Select(i => new MaterialNeed { ItemId = i.ItemId, Count = i.Count * s.Slots, Type = i.Type, Name = i.Name }));
        var materials = Materials(needs, ctx);
        var steps = ForgeSteps(ctx, materials, shares);
        item.Title = "Forge " + string.Join(", ", shares.Select(s => $"{s.Slots}× {s.Pick.ItemName}"));
        item.Summary = WithSacksHint(PassiveSummary.Forge(shares, ctx, RiskyAllowed(ctx), SacksHintLines(materials)), materials);
        item.Steps = steps;
        item.Requirements = HotmRequirements(shares.Select(s => s.Pick), ctx);
        OpenBuyOrders.Apply(item, ctx);
        item.OnClick = NextClickOrNone(item.Steps);
        AlignValue(item, shares[0].Pick);
        SetCycleValue(item, ForgeCycleProfit(shares), shares.Max(s => s.Pick.DurationSeconds) / 60.0,
            CycleMinutes(TravelStep.IsThere(TravelStep.Forge, ctx, RecentMenu.Forge) ? ForgeVisitHere : ForgeCollectVisit, ForgeCollectVisit));
        return true;
    }

    /// <summary>Attention minutes (min, max) of one visit to the slot, travel included.</summary>
    private static readonly (double Min, double Max) ForgeVisitHere = (1, 2), ForgeCollectVisit = (2, 3), KatVisitHere = (1, 3), KatCollectVisit = (2, 4);

    /// <summary>
    /// The player's minutes for one cycle: the visit that starts it and the one that collects it (two visits, the second
    /// always with the trip back), so profit per hour of the player's time counts both.
    /// </summary>
    private static (double Min, double Max) CycleMinutes((double Min, double Max) start, (double Min, double Max) collect)
        => (start.Min + collect.Min, start.Max + collect.Max);

    /// <summary>
    /// What the cycle earns after sell fees: per craft the profit SkyCrafts counts (see <see cref="ForgePick.ProfitPerCraft"/>)
    /// minus the fee on the sell price, as <see cref="PassiveBudget.NetSellPrice(ForgePick)"/> counts it for the budget
    /// (the Bazaar tax or the auction fee of the venue the output sells on, where Kat's flat 0.97 factor does not know the
    /// venue), times the slots. Null when any pick lacks the figure (rate replaced by the volume fallback), so no
    /// cycle profit is claimed.
    /// </summary>
    internal static double? ForgeCycleProfit(List<SlotShare> shares)
    {
        if (shares.Any(s => s.Pick.ProfitPerCraft == null))
            return null;
        return shares.Sum(s => s.Slots * (s.Pick.ProfitPerCraft.Value - SellFee(s.Pick)));
    }

    private static double SellFee(ForgePick pick) => pick.SellPrice - PassiveBudget.NetSellPrice(pick);

    /// <summary>
    /// What one start of a slot is worth: the profit of the cycle, the attention it costs (travel included, see
    /// <paramref name="minutes"/>) and how long it then runs alone. The rate stays the one of the pick (wall hour), so
    /// ranking by profit per active minute and by rate never count the same coins twice.
    /// </summary>
    private static void SetCycleValue(Recommendation item, double? profit, double runsAloneMinutes, (double Min, double Max) minutes)
    {
        if (item.Value == null || profit is not > 0 || !double.IsFinite(profit.Value))
            return;
        item.Value.OneOffProfit = profit;
        item.Value.RunsAloneMinutes = runsAloneMinutes > 0 ? runsAloneMinutes : null;
        item.Value.ActiveMinutesMin = minutes.Min;
        item.Value.ActiveMinutesMax = minutes.Max;
        item.Value.ActiveMinutes = (minutes.Min + minutes.Max) / 2;
    }

    /// <summary>The slot's value is the rate of the pick it now recommends (the task's best one or not).</summary>
    private static void AlignValue(Recommendation item, ForgePick chosen)
    {
        if (item.Value?.CoinsPerHour == null)
            return;
        item.Value.CoinsPerHour = chosen.ProfitPerHour;
    }

    /// <summary>The first open step's command, null when it has none: a plan item never falls back to the task's warp, which would undo a trip.</summary>
    private static string NextClickOrNone(List<GuideStep> steps) => steps.FirstOrDefault(s => s.Status != GuideStepStatus.Done)?.OnClick;

    private static List<GuideStep> ForgeSteps(RecommendationContext ctx, List<Material> materials, List<SlotShare> shares)
    {
        var inHub = !CookieActive(ctx);
        var buys = materials.Select(m => BuyStep(m, inHub)).ToList();
        var forge = TravelStep.Step(TravelStep.Forge, ctx, RecentMenu.Forge);
        var open = Step("Open the Forge", null, RecentMenu.SeenRecently(RecentMenu.Forge, ctx) ? GuideStepStatus.Done : GuideStepStatus.Todo);
        var start = shares.Select(s => new GuideStep
        {
            Text = $"Start {s.Pick.ItemName} in {s.Slots} slot(s)", Status = GuideStepStatus.Todo, Done = 0, Total = s.Slots
        });
        // Started crafts use up materials before the forge menu is uploaded, so at the Forge a short count is no reason to leave it.
        var detour = inHub && materials.Any(m => m.Missing > 0) && !TravelStep.IsThere(TravelStep.Forge, ctx, RecentMenu.Forge);
        List<GuideStep> trip = detour ? [TravelStep.Step(TravelStep.Hub, ctx), .. buys, forge] : [forge, .. buys];
        return [.. trip, open, .. start];
    }

    // ── kat ──

    private static bool ApplyKat(Recommendation item, RecommendationContext ctx)
    {
        var kat = item.Plan.Kat;
        if (!KatAllowed(kat, ctx))
        {
            ClearPlan(item);
            return false;
        }
        var inHub = !CookieActive(ctx);
        var materials = Materials(kat.Materials, ctx);
        var buys = materials.Select(m => BuyStep(m, inHub)).ToList();
        var give = Step("Give it to Kat at Pet Care", null, GuideStepStatus.Todo);
        var hub = TravelStep.Step(TravelStep.Hub, ctx, RecentMenu.Kat);
        var pet = PetStep(kat, ctx, inHub);
        item.Steps = inHub ? [hub, pet, .. buys, give] : [pet, .. buys, hub, give];
        item.Summary = WithSacksHint(PassiveSummary.Kat(kat, KatSpend(kat, ctx), PetOwned(kat, ctx.State), ctx, RiskyAllowed(ctx)), materials);
        OpenBuyOrders.Apply(item, ctx);
        item.OnClick = NextClickOrNone(item.Steps);
        SetCycleValue(item, kat.Profit, kat.Hours * 60,
            CycleMinutes(TravelStep.IsThere(TravelStep.Hub, ctx, RecentMenu.Kat) ? KatVisitHere : KatCollectVisit, KatCollectVisit));
        return true;
    }

    /// <summary>
    /// Done once the inventory holds the pet of the pick's rarity (<see cref="PetOwned"/>). The buy command opens the
    /// auction through /viewauction, which works anywhere, so it stays the click even without a cookie.
    /// </summary>
    private static GuideStep PetStep(KatPick kat, RecommendationContext ctx, bool inHub)
    {
        var status = PetOwned(kat, ctx.State) ? GuideStepStatus.Done : GuideStepStatus.Todo;
        var name = TaskItemNames.Readable(kat.ItemTag?.StartsWith("PET_") == true ? kat.ItemTag[4..] : kat.ItemTag);
        var text = inHub ? $"Buy the {name} ({kat.Rarity?.ToLowerInvariant()}) at the Auction House in the Hub" : "Buy the pet for the upgrade";
        var step = Step(text, PetClick(kat), status);
        if (kat.ItemTag == null)
            return step;
        step.Purchase = new StepPurchase { Tag = kat.ItemTag, Name = name, Amount = 1, Market = PurchaseMarkets.AuctionHouse };
        return step;
    }

    /// <summary>The buy command with the origin auction, else the origin auction itself, else the auction house.</summary>
    private static string PetClick(KatPick kat)
    {
        var command = KatTask.BuyPetCommand(kat.ItemTag, kat.Rarity, kat.OriginAuction);
        if (command != null)
            return command;
        return string.IsNullOrEmpty(kat.OriginAuction) ? "/ah" : $"/viewauction {kat.OriginAuction}";
    }

    // ── materials ──

    private sealed record Material(string ItemId, string Name, int Required, int Missing);

    private static List<Material> Materials(IEnumerable<MaterialNeed> needs, RecommendationContext ctx)
    {
        var have = InventoryCounts(ctx.State);
        return needs.Where(n => n.Count > 0 && n.IsBazaarItem())
            .GroupBy(n => n.ItemId)
            .Select(g => ToMaterial(g.Key, g.Select(n => n.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n)), g.Sum(n => n.Count), have.GetValueOrDefault(g.Key)))
            .ToList();
    }

    private static Material ToMaterial(string tag, string name, int required, int have)
        => new(tag, name ?? TaskItemNames.Readable(tag), required, Math.Max(0, required - have));

    /// <summary>
    /// What the player already has: inventory plus the sack ledger of the current profile (a lower bound, see
    /// <see cref="ExtractedInfo.SackCounts"/>); after a profile switch the old profile's ledger does not count.
    /// </summary>
    internal static Dictionary<string, int> InventoryCounts(StateObject state)
    {
        var counts = (state?.Inventory ?? []).Where(i => !string.IsNullOrEmpty(i?.Tag))
            .GroupBy(i => i.Tag).ToDictionary(g => g.Key, g => g.Sum(i => i.Count ?? 1));
        AddAll(counts, CurrentSackCounts(state?.ExtractedInfo));
        return counts;
    }

    /// <summary>
    /// <see cref="InventoryCounts"/> plus what the Bazaar buy orders bring in (unfilled and unclaimed, at most the
    /// <paramref name="required"/> count per tag, see <see cref="BuyOrderTotals.IncomingByTag"/>): the stock the budget
    /// counts, so placing the orders a plan asks for (coins locked, purse lower) does not drop or switch the plan, while
    /// a flip order bigger than the plan needs does not make it look free.
    /// </summary>
    internal static Dictionary<string, int> StockCounts(RecommendationContext ctx, IReadOnlyDictionary<string, int> required)
    {
        var counts = InventoryCounts(ctx.State);
        AddAll(counts, BuyOrderTotals.IncomingByTag(ctx.State, ctx.Now, required).Select(p => (p.Key, (long)p.Value)));
        return counts;
    }

    /// <summary>Per ingredient tag, the most one pick needs to fill every free slot.</summary>
    private static Dictionary<string, int> ForgeRequirement(IEnumerable<ForgePick> picks, int freeSlots)
        => picks.SelectMany(p => p.Ingredients.Where(i => !string.IsNullOrEmpty(i.ItemId) && !i.IsCoins()))
            .GroupBy(i => i.ItemId)
            .ToDictionary(g => g.Key, g => (int)Math.Min(int.MaxValue, g.Max(i => (long)i.Count * freeSlots)));

    private static Dictionary<string, int> KatRequirement(KatPick kat)
        => kat.Materials.Where(m => !string.IsNullOrEmpty(m.ItemId))
            .GroupBy(m => m.ItemId).ToDictionary(g => g.Key, g => g.Sum(m => m.Count));

    private static IEnumerable<(string Tag, long Count)> CurrentSackCounts(ExtractedInfo info)
    {
        if (info?.SackCounts == null || info.SackProfileId != info.CurrentProfileId)
            return [];
        return info.SackCounts.Select(p => (p.Key, p.Value));
    }

    private static void AddAll(Dictionary<string, int> counts, IEnumerable<(string Tag, long Count)> more)
    {
        foreach (var (tag, count) in more)
            counts[tag] = (int)Math.Min(int.MaxValue, counts.GetValueOrDefault(tag) + count);
    }

    /// <summary>
    /// With a cookie /bz opens the item from anywhere; without one the Bazaar is only in the Hub, where the command
    /// does not work, so the step names the place and has no click.
    /// </summary>
    private static GuideStep BuyStep(Material m, bool inHub)
    {
        var amount = m.Missing > 0 ? m.Missing : m.Required;
        var status = m.Missing > 0 ? GuideStepStatus.Todo : GuideStepStatus.Done;
        var text = $"Buy {amount}× {m.Name}";
        var step = inHub ? Step($"{text} at the Bazaar in the Hub", null, status) : Step(text, $"/bz {m.Name}", status);
        step.Purchase = new StepPurchase { Tag = m.ItemId, Name = m.Name, Amount = amount, Market = PurchaseMarkets.Bazaar };
        return step;
    }

    /// <summary>The summary without an earlier hint, plus "already in your sacks? /gfs ..." for what is missing.</summary>
    private static int SacksHintLines(List<Material> materials) => materials.Any(m => m.Missing > 0) ? 1 : 0;

    private static string WithSacksHint(string summary, List<Material> materials)
    {
        var basis = summary;
        var at = basis?.IndexOf(SacksMarker, StringComparison.Ordinal) ?? -1;
        if (at >= 0)
            basis = basis[..at];
        var missing = materials.Where(m => m.Missing > 0).ToList();
        if (missing.Count == 0)
            return basis;
        return basis + SacksMarker + string.Join(", ", missing.Select(m => $"/gfs {m.ItemId} {m.Missing}"));
    }

    public static bool CookieActive(RecommendationContext ctx) => ctx.Info?.BoosterCookieExpires > ctx.Now;

    private static GuideStep Step(string text, string onClick, string status) => new() { Text = text, OnClick = onClick, Status = status };
}
