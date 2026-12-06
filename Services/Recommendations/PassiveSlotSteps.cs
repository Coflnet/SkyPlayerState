using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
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

    /// <summary>Rebuilds title, steps, click and summary of a <c>forge:fill</c> or <c>kat:start</c> item that has a plan.</summary>
    public static void Apply(Recommendation item, RecommendationContext ctx)
    {
        if (item?.Plan == null || ctx == null)
            return;
        if (item.Id == "forge:fill" && item.Plan.Forge?.Count > 0)
            ApplyForge(item, ctx);
        else if (item.Id == "kat:start" && item.Plan.Kat != null)
            ApplyKat(item, ctx);
    }

    // ── forge ──

    /// <summary>One item and the number of slots it takes.</summary>
    public sealed record SlotShare(ForgePick Pick, int Slots);

    /// <summary>
    /// Fills <paramref name="freeSlots"/> best item first. An item takes at most as many slots as its market absorbs
    /// during one craft (daily volume times the craft duration in days, at least 1), the rest goes to the next best.
    /// Slots no pick can take stay empty.
    /// </summary>
    public static List<SlotShare> Assign(IEnumerable<ForgePick> picks, int freeSlots)
    {
        var result = new List<SlotShare>();
        var left = freeSlots;
        foreach (var pick in picks)
        {
            if (left <= 0)
                break;
            var slots = Math.Min(left, MarketCap(pick));
            result.Add(new SlotShare(pick, slots));
            left -= slots;
        }
        return result;
    }

    internal static int MarketCap(ForgePick pick)
    {
        var perCraft = pick.VolumePerDay * pick.DurationSeconds / TimeSpan.SecondsPerDay;
        return (int)Math.Clamp(Math.Floor(perCraft), 1, int.MaxValue);
    }

    private static void ApplyForge(Recommendation item, RecommendationContext ctx)
    {
        var slots = ctx.Info?.ForgeItems?.Where(s => s != null).ToList() ?? [];
        var free = slots.Count(s => string.IsNullOrEmpty(s.Tag));
        var shares = Assign(item.Plan.Forge, free);
        if (shares.Count == 0)
            return;
        var needs = shares.SelectMany(s => s.Pick.Ingredients.Select(i => new MaterialNeed { ItemId = i.ItemId, Count = i.Count * s.Slots, Type = i.Type }));
        var materials = Materials(needs, ctx);
        var steps = ForgeSteps(ctx, materials, shares);
        item.Title = "Forge " + string.Join(", ", shares.Select(s => $"{s.Slots}× {s.Pick.ItemName}"));
        item.Summary = WithSacksHint(item.Summary, materials);
        item.Steps = steps;
        item.OnClick = NextClickOrNone(steps);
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

    private static void ApplyKat(Recommendation item, RecommendationContext ctx)
    {
        var kat = item.Plan.Kat;
        var inHub = !CookieActive(ctx);
        var materials = Materials(kat.Materials, ctx);
        var buys = materials.Select(m => BuyStep(m, inHub)).ToList();
        var give = Step("Give it to Kat at Pet Care", null, GuideStepStatus.Todo);
        var hub = TravelStep.Step(TravelStep.Hub, ctx, RecentMenu.Kat);
        var pet = PetStep(kat, ctx, inHub);
        item.Steps = inHub ? [hub, pet, .. buys, give] : [pet, .. buys, hub, give];
        item.Summary = WithSacksHint(item.Summary, materials);
        item.OnClick = NextClickOrNone(item.Steps);
    }

    /// <summary>
    /// Done once the inventory holds the pet (by tag: the inventory item carries no rarity). The buy command opens the
    /// auction through /viewauction, which works anywhere, so it stays the click even without a cookie.
    /// </summary>
    private static GuideStep PetStep(KatPick kat, RecommendationContext ctx, bool inHub)
    {
        var owned = InventoryCounts(ctx.State).ContainsKey(kat.ItemTag ?? "");
        var status = owned ? GuideStepStatus.Done : GuideStepStatus.Todo;
        if (!inHub)
            return Step("Buy the pet for the upgrade", PetClick(kat), status);
        var name = TaskItemNames.Readable(kat.ItemTag?.StartsWith("PET_") == true ? kat.ItemTag[4..] : kat.ItemTag);
        return Step($"Buy the {name} ({kat.Rarity?.ToLowerInvariant()}) at the Auction House in the Hub", PetClick(kat), status);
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
            .Select(g => ToMaterial(g.Key, g.Sum(n => n.Count), have.GetValueOrDefault(g.Key)))
            .ToList();
    }

    private static Material ToMaterial(string tag, int required, int have)
        => new(tag, TaskItemNames.Readable(tag), required, Math.Max(0, required - have));

    private static Dictionary<string, int> InventoryCounts(StateObject state)
        => (state?.Inventory ?? []).Where(i => !string.IsNullOrEmpty(i?.Tag))
            .GroupBy(i => i.Tag).ToDictionary(g => g.Key, g => g.Sum(i => i.Count ?? 1));

    /// <summary>
    /// With a cookie /bz opens the item from anywhere; without one the Bazaar is only in the Hub, where the command
    /// does not work, so the step names the place and has no click.
    /// </summary>
    private static GuideStep BuyStep(Material m, bool inHub)
    {
        var status = m.Missing > 0 ? GuideStepStatus.Todo : GuideStepStatus.Done;
        var text = $"Buy {(m.Missing > 0 ? m.Missing : m.Required)}× {m.Name}";
        return inHub ? Step($"{text} at the Bazaar in the Hub", null, status) : Step(text, $"/bz {m.Name}", status);
    }

    /// <summary>The summary without an earlier hint, plus "already in your sacks? /gfs ..." for what is missing.</summary>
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
