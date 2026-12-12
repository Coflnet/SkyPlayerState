using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// When to collect the player's minions, with Derpy's terms in mind. Three modes, decided from the Derpy outlook and the
/// "until Derpy" marker preference:
/// A (normal): collect everything that is full or fills soon. B (waiting for Derpy, marker set): only the stacks that would
/// overflow before the term, the rest stays for Derpy's exp bonus. C (Derpy in office): collect everything, hold the best pet.
/// The rows come from <see cref="IPlacedMinionCache"/>, which is only asked when the profile's minions were seen recently.
/// </summary>
public class MinionCollectProvider(IPlacedMinionCache cache, IDerpySchedule schedule, IMinionExperience experience, IPetLevelingSource pets)
    : IRecommendationProvider
{
    public const string Kind = "minion_collect";
    public const string CollectId = Kind + ":collect", ClaimId = Kind + ":derpy_claim", TermId = Kind + ":derpy_term", RefreshId = Kind + ":refresh";
    /// <summary>
    /// The marker item preference of "skip until Derpy": it hides nothing (no recommendation carries this id) and its snooze end
    /// is the Derpy term start, so it expires by itself.
    /// </summary>
    public const string UntilDerpyId = Kind + ":until_derpy";
    /// <summary>A marker whose end differs from the outlook's term start by more is from another term and ignored.</summary>
    public static readonly TimeSpan MarkerTolerance = TimeSpan.FromHours(1);

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Minion collect", Group = "Minions", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 3 },
    ];

    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        if (ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now) || ctx.PreferencesDegraded || ctx.ProfileId == Guid.Empty)
            return [];
        if (MinionScans.Active(ctx.Info, ctx.ProfileId, ctx.Now) is { } scan)
            return scan.Refresh ? [await RefreshPassScan(ctx, scan)] : [];
        if (ctx.Info?.MinionsSeenAt?.TryGetValue(ctx.ProfileId, out var seenAt) != true || ctx.Now - seenAt > CassandraPlacedMinionStore.Ttl)
            return [];
        if (ctx.Now - seenAt > MinionRowFilter.RowMaxAge)
            return [RefreshScanItem($"Open your minions again, last seen {(int)(ctx.Now - seenAt).TotalDays} d ago", seenAt, null)];
        var outlook = await schedule.GetOutlook();
        var cached = await cache.Get(ctx.ProfileId, seenAt);
        var usable = MinionRowFilter.Usable(cached.Rows, ctx.Now, p => IsForgotten(ctx, p));
        var items = await Build(ctx, outlook, usable, seenAt);
        return Delayed(items, cached.ThrottledUntil);
    }

    /// <summary>The refresh scan while a pass is open: progress on the step, the minions still to open for the highlight.</summary>
    private async Task<Recommendation> RefreshPassScan(RecommendationContext ctx, ActiveMinionScan scan)
    {
        var item = RefreshScanItem("Your minion rows are older than a week, open each minion to refresh them", null, scan);
        item.Positions = await MinionScanPositions.StillToOpen(cache, ctx);
        return item;
    }

    private static bool IsForgotten(RecommendationContext ctx, MinionPosition position)
        => ctx.Preferences.ItemSuppression(Kind, MinionRowFilter.ForgetId(position), ctx.Now) != null;

    private async Task<IReadOnlyList<Recommendation>> Build(RecommendationContext ctx, DerpyOutlook outlook, UsableMinions usable, DateTime seenAt)
    {
        var options = new ClaimOptions { ItemXp = tag => experience.Of(tag)?.Xp };
        Recommendation? item;
        if (outlook.Status == DerpyStatus.InOffice)
            item = await InTerm(ctx, outlook, usable, seenAt);
        else if (IsWaitingForDerpy(ctx, outlook))
            item = BeforeTerm(ctx, outlook, usable, seenAt, options);
        else
            item = Normal(ctx, outlook, usable, seenAt, options);
        return item == null ? [] : [item];
    }

    /// <summary>The marker is active and belongs to the term the outlook is about.</summary>
    private static bool IsWaitingForDerpy(RecommendationContext ctx, DerpyOutlook outlook)
    {
        if (!outlook.IsScheduled)
            return false;
        var marker = ctx.Preferences.ItemSuppression(Kind, UntilDerpyId, ctx.Now);
        return marker?.SnoozedUntil != null && (marker.SnoozedUntil.Value - outlook.TermStart).Duration() <= MarkerTolerance;
    }

    /// <summary>Cached rows keep their due time while re-reads are throttled; the plan is only asked to refresh when the next read is allowed.</summary>
    private static IReadOnlyList<Recommendation> Delayed(IReadOnlyList<Recommendation> items, DateTime? throttledUntil)
    {
        if (throttledUntil == null)
            return items;
        foreach (var item in items.Where(i => i.Type != RecommendationTypes.Scan))
            item.RefreshAt = throttledUntil;
        return items;
    }

    // mode A

    private Recommendation? Normal(RecommendationContext ctx, DerpyOutlook outlook, UsableMinions usable, DateTime seenAt, ClaimOptions options)
    {
        var fills = DerpyClaimPlanner.FillsOf(usable.Rows).Fills.Where(f => !f.SellsWhenFull).ToList();
        if (fills.Count == 0)
            return null;
        var earliest = fills.Min(f => MinionFillModel.FullAt(f));
        var due = Max(earliest - MinionMechanics.ReminderLead, ctx.Now);
        var members = fills.Where(f => MinionFillModel.FullAt(f) <= due + MinionMechanics.BatchHorizon).ToList();
        var item = Base(ctx, CollectId, seenAt, due);
        item.Title = NormalTitle(members, ctx.Now);
        item.Summary = NormalSummary(members, usable);
        item.Steps = Steps(ctx, members.Select(f => CollectAllStep(f.Minion)));
        item.Value = ValueOf(members.Select(f => f.Minion), ctx);
        item.Actions = NormalActions(ctx, outlook, usable, options);
        return item;
    }

    /// <summary>"full" only for minions that are full now; the others are named as filling soon.</summary>
    internal static string NormalTitle(IReadOnlyCollection<MinionFill> members, DateTime now)
    {
        var full = members.Count(f => MinionFillModel.FullAt(f) <= now);
        if (full == members.Count)
            return $"Collect {members.Count} full {Plural(members.Count)}";
        return full == 0 ? $"Collect {members.Count} {Plural(members.Count)} (full soon)" : $"Collect {members.Count} {Plural(members.Count)} ({full} full)";
    }

    private static string NormalSummary(List<MinionFill> members, UsableMinions usable)
    {
        var parts = new List<string> { "Collect everything from these minions before they stop producing." };
        var unknown = usable.Rows.Count - DerpyClaimPlanner.FillsOf(usable.Rows).Fills.Count;
        if (unknown > 0)
            parts.Add($"{unknown} without a rate are not tracked.");
        if (usable.TooOld > 0)
            parts.Add($"{usable.TooOld} not seen for over {(int)MinionRowFilter.RowMaxAge.TotalDays} days are ignored, open them again.");
        return string.Join(' ', parts);
    }

    /// <summary>"Until Derpy" is offered when keeping the items for Derpy would save at least one slot of collecting now.</summary>
    private static List<RecommendationAction>? NormalActions(RecommendationContext ctx, DerpyOutlook outlook, UsableMinions usable, ClaimOptions options)
    {
        if (!outlook.IsScheduled)
            return null;
        var plan = DerpyClaimPlanner.PlanBeforeTerm(usable.Rows, outlook, ctx.Now, options);
        return plan.HeldSlots >= 1 ? [UntilDerpyAction(outlook)] : null;
    }

    private static RecommendationAction UntilDerpyAction(DerpyOutlook outlook) => new()
    {
        Id = RecommendationActions.UntilDerpy, Label = "Until Derpy",
        Hover = $"Keep minion items for Derpy (+50% skill exp), {MinionCollectText.TakesOffice(outlook.TermStart)}. "
            + "Until then only minions that would overflow are shown, with how much to take."
    };

    // mode B

    private static Recommendation? BeforeTerm(RecommendationContext ctx, DerpyOutlook outlook, UsableMinions usable, DateTime seenAt, ClaimOptions options)
    {
        var trip = DerpyClaimPlanner.PlanBeforeTerm(usable.Rows, outlook, ctx.Now, options).Trips.FirstOrDefault();
        if (trip == null)
            return null;
        var item = Base(ctx, ClaimId, seenAt, trip.At);
        item.Title = $"Make room before Derpy: {trip.Claims.Count} {Plural(trip.Claims.Count)}";
        item.Summary = $"{MinionCollectText.TakesOffice(outlook.TermStart)}"
            + (outlook.Status == DerpyStatus.Trailing ? " (Derpy is behind in the vote)" : "")
            + ". Take only what would overflow, the rest keeps for Derpy's exp bonus.";
        item.Steps = Steps(ctx, trip.Claims.Select(c => new GuideStep { Text = c.Describe(MinionCollectText.ItemName), Status = GuideStepStatus.Todo }));
        item.Value = ValueOf(trip.Claims.Select(ClaimedPart), ctx);
        item.Actions = [new RecommendationAction { Id = RecommendationActions.ResumeCollect, Label = "Collect all", Hover = "Stop waiting for Derpy and collect everything now." }];
        return item;
    }

    // mode C

    private async Task<Recommendation?> InTerm(RecommendationContext ctx, DerpyOutlook outlook, UsableMinions usable, DateTime seenAt)
    {
        var trip = DerpyTermPlanner.PlanDuringTerm(usable.Rows, outlook, ctx.Now).Trips.FirstOrDefault();
        if (trip == null)
            return null;
        var item = Base(ctx, TermId, seenAt, trip.At);
        item.Title = "Derpy is mayor: collect all minions";
        item.Summary = $"+50% skill exp, term ends in {MinionCollectText.Duration(outlook.TermEnd - ctx.Now)}. Pet exp from collecting is lower than from gathering yourself.";
        var steps = trip.Claims.Select(c => CollectAllStep(c.Minion)).ToList();
        item.Steps = Steps(ctx, steps);
        var pet = await PetStep(ctx, trip.Claims);
        if (pet != null)
            item.Steps.Insert(0, pet);
        item.Value = ValueOf(trip.Claims.Select(c => c.Minion), ctx);
        return item;
    }

    /// <summary>The pet worth holding while collecting: the one that levels the skill the collected items give most exp in.</summary>
    private async Task<GuideStep?> PetStep(RecommendationContext ctx, IReadOnlyList<MinionClaim> claims)
    {
        var skill = MinionCollectText.TopSkill(claims, experience);
        if (skill == null)
            return null;
        var flip = await pets.ForExpType(skill);
        var label = Capitalize(skill);
        if (flip == null || string.IsNullOrEmpty(flip.Tag))
            return new GuideStep { Text = $"Hold a {label} pet", Status = GuideStepStatus.Todo };
        var name = MinionCollectText.ItemName(flip.Tag.Replace("PET_", ""));
        var owned = ctx.Info.Pets?.Any(p => string.Equals(p.Tag, flip.Tag, StringComparison.OrdinalIgnoreCase)) == true;
        var held = string.Equals("PET_" + ctx.Info.LivePet?.Type, flip.Tag, StringComparison.OrdinalIgnoreCase);
        var text = owned ? $"Hold your {name}: it levels most from {label} exp" : $"{name} levels most from {label} exp (buy ~{MinionCollectText.Coins(flip.BuyPrice)})";
        text += PetExpText(claims, skill);
        return new GuideStep { Text = text, Status = held ? GuideStepStatus.Done : GuideStepStatus.Todo };
    }

    /// <summary>"; ~+9.4k pet exp (another pet gets a third)" as an estimate for the exp of the collected items, empty when it is not known.</summary>
    private string PetExpText(IReadOnlyList<MinionClaim> claims, string skill)
    {
        var exp = MinionCollectText.ExpectedPetExperience(claims, experience, skill, true);
        return exp == null ? "" : $"; ~+{MinionCollectText.Coins((long)exp.Value)} pet exp (another pet gets a third)";
    }

    // shared

    private static Recommendation Base(RecommendationContext ctx, string id, DateTime seenAt, DateTime dueAt) => new()
    {
        Kind = Kind, Id = id, Type = RecommendationTypes.Collect, OnClick = TravelStep.PrivateIsland.WarpCommand,
        DueAt = dueAt, DataState = ctx.DataStateOf(seenAt), DataSeenAt = seenAt
    };

    private static List<GuideStep> Steps(RecommendationContext ctx, IEnumerable<GuideStep> minions)
        => minions.Prepend(TravelStep.Step(TravelStep.PrivateIsland, ctx)).ToList();

    private static GuideStep CollectAllStep(PlacedMinion minion)
        => new() { Text = $"{MinionLabel.Of(minion)}: collect all", Status = GuideStepStatus.Todo };

    /// <summary>The minion as far as the claim takes it: only the picked stacks of a partial claim.</summary>
    private static PlacedMinion ClaimedPart(MinionClaim claim)
        => claim.CollectAll ? claim.Minion : claim.Minion with { Chest = null, Storage = claim.Stacks.Select(s => new MinionStack(s.Tag, s.Count)).ToList() };

    private static ValueEstimate? ValueOf(IEnumerable<PlacedMinion> minions, RecommendationContext ctx)
    {
        var value = MinionCollectText.StoredValue(minions, ctx.Prices);
        return value == null ? null : new ValueEstimate { OneOffProfit = value, Confidence = "low", Basis = "formula" };
    }

    /// <summary>The scan asking for a fresh look; <paramref name="scan"/> is the open pass, whose count the step shows.</summary>
    private static Recommendation RefreshScanItem(string summary, DateTime? seenAt, ActiveMinionScan? scan) => new()
    {
        Kind = Kind, Id = RefreshId, Type = RecommendationTypes.Scan, Title = "Open your minions again", Summary = summary,
        OnClick = TravelStep.PrivateIsland.WarpCommand, DataState = DataStates.Stale, DataSeenAt = seenAt,
        Steps = [MinionProvider.ProgressStep("Open each of your minions", scan)]
    };

    private static string Plural(int count) => count == 1 ? "minion" : "minions";

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static string Capitalize(string upper) => upper.Length == 0 ? upper : upper[..1] + upper[1..].ToLowerInvariant();
}
