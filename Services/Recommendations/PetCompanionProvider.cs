using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Model;
using Coflnet.Sky.PlayerState.Models;
using GearPet = Coflnet.Sky.PlayerState.Models.GearPet;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Attaches the pet that is the best pet-leveling flip for the exp type of a task (see <see cref="PetExpTypes"/>) to the
/// active task it accompanies. One companion per visible active task candidate, as the plan keeps only the one that
/// accompanies the chosen task. The flips come from the cached <see cref="IPetLevelingSource"/> (global, not per player).
/// No task publishes skill exp per hour, so there is never a coins per hour value: buying the pet gets the flip profit
/// after the auction fee (one off, low confidence); for a pet the player has, the remaining gain is unknown and no value is given.
/// </summary>
public class PetCompanionProvider(IPetLevelingSource pets) : IRecommendationProvider
{
    public const string Kind = "pet_companion";

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Pet to level", Group = "Tasks", NeedsTaskList = true },
    ];

    public async Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
    {
        // without a visible active task there is nothing to attach to, so do not pay for running every task
        if (!ctx.HasTasks || ctx.Preferences.KindSuppression(ActiveTaskProvider.Kind, ctx.Now) != null)
            return [];
        var tasks = (await ctx.AllTasks()).Where(ActiveTaskProvider.IsCandidate).OrderByDescending(t => t.ProfitPerHour);
        var result = new List<Recommendation>();
        foreach (var task in ActiveTaskProvider.TakeVisible(tasks, ctx))
        {
            ct.ThrowIfCancellationRequested();
            var item = await CompanionOf(task, ctx);
            if (item != null)
                result.Add(item);
        }
        return result;
    }

    private async Task<Recommendation?> CompanionOf(TaskResult task, RecommendationContext ctx)
    {
        var expType = PetExpTypes.For(task.Name, task.Breakdown?.Category);
        if (expType == null)
            return null;
        var flip = await pets.ForExpType(expType);
        if (flip == null || string.IsNullOrEmpty(flip.Tag))
            return null;
        var state = PetHolding.Of(flip, ctx);
        // the best pet is on and maxed (or no copy is below the target level and none is worn): nothing to level
        if (state.HeldMaxed)
            return null;
        return Build(task, expType, flip, state, ctx);
    }

    private static Recommendation Build(TaskResult task, string expType, PetLevelingFlip flip, PetHolding state, RecommendationContext ctx)
    {
        var name = PetName(flip);
        return new Recommendation
        {
            Kind = Kind, Id = $"{Kind}:{task.Name}", Type = RecommendationTypes.Companion, AttachTo = ActiveTaskProvider.IdOf(task),
            Title = Title(name, state),
            Summary = Summary(name, Capitalize(expType), flip, state),
            OnClick = state.CanBuy ? BuyClick(flip) : null,
            TaskName = task.Name,
            Value = state.CanBuy ? ValueOf(flip) : null,
            Steps = [Step(name, flip, state)],
            DataState = state.SeenAt == null ? DataStates.Fresh : ctx.DataStateOf(state.SeenAt.Value),
            DataSeenAt = state.SeenAt
        };
    }

    private static string Title(string name, PetHolding state) => state switch
    {
        { Held: true } => $"Keep your {name} active",
        { Ownership: PetOwnership.Yes } => $"Hold your {name}",
        _ => $"Level {Article(name)} {name}"
    };

    private static string Summary(string name, string skill, PetLevelingFlip flip, PetHolding state)
    {
        var text = $"This task gives {skill} exp and {Article(name)} {name} levels it from 1 to {flip.TargetLevel}";
        switch (state.Ownership)
        {
            case PetOwnership.No:
                return text + $", a flip of ~{PassiveBudget.Coins(NetProfit(flip))} after the auction fee. Buy one for ~{PassiveBudget.Coins(flip.BuyPrice)}.";
            case PetOwnership.Unknown when !state.Held:
                return text + $". If you don't have one, buy {Article(name)} {name} for ~{PassiveBudget.Coins(flip.BuyPrice)}.";
            default:
                return text + (state.Held ? " (already active)." : ".");
        }
    }

    private static GuideStep Step(string name, PetLevelingFlip flip, PetHolding state) => new()
    {
        Text = state switch
        {
            { Held: true } => $"{name} is active",
            { Ownership: PetOwnership.Yes } => $"Hold your {name}",
            _ => $"Buy {Article(name)} {name} (~{PassiveBudget.Coins(flip.BuyPrice)}) if you don't have one and hold it"
        },
        OnClick = state.CanBuy ? BuyClick(flip) : null,
        Status = state.Held ? GuideStepStatus.Done : GuideStepStatus.Todo
    };

    /// <summary>The advisor's buy command of the pet (opens the flip's auction), null when its rarity is unknown or the line is unusable.</summary>
    private static string? BuyClick(PetLevelingFlip flip)
        => KatTask.BuyPetCommand(flip.Tag, flip.Tier.ToString().ToUpperInvariant(), flip.AuctionUuid);

    /// <summary>The flip's profit is before the auction house fee of the sale.</summary>
    private static double NetProfit(PetLevelingFlip flip) => flip.SellPrice * (1 - PassiveBudget.AuctionFee) - flip.BuyPrice;

    /// <summary>One-off profit of the whole flip when the pet is bought; no exp per hour is known to turn it into coins per hour.</summary>
    private static ValueEstimate? ValueOf(PetLevelingFlip flip)
    {
        var profit = NetProfit(flip);
        if (profit <= 0)
            return null;
        return new ValueEstimate { OneOffProfit = profit, UpfrontCost = flip.BuyPrice > 0 ? flip.BuyPrice : null, Confidence = "low", Basis = "formula" };
    }

    /// <summary>"Legendary Rock": the rarity is part of the name as the flip prices one rarity.</summary>
    private static string PetName(PetLevelingFlip flip)
        => $"{MinionCollectText.ItemName(flip.Tier.ToString())} {MinionCollectText.ItemName(flip.Tag.Replace("PET_", ""))}";

    private static string Article(string word) => "AEIOU".Contains(char.ToUpperInvariant(word[0])) ? "an" : "a";

    private static string Capitalize(string upper) => upper.Length == 0 ? upper : upper[..1] + upper[1..].ToLowerInvariant();
}

public enum PetOwnership { Unknown, No, Yes }

/// <summary>
/// What the player state says about the flip's pet (tag and rarity): whether a copy below the target level is owned and
/// whether it is the active pet. Stale data (seen before the first login) and a tab-only pet without rarity count as unknown.
/// </summary>
public readonly record struct PetHolding(PetOwnership Ownership, bool Held, bool HeldMaxed, DateTime? SeenAt)
{
    /// <summary>The player may have to buy it: not held and no known copy to level (unknown ownership still says "if you don't have one").</summary>
    public bool CanBuy => !Held && Ownership != PetOwnership.Yes;

    public static PetHolding Of(PetLevelingFlip flip, RecommendationContext ctx)
    {
        var fresh = ctx.Info?.Pets?.Where(p => !ctx.IsStale(p.LastUpdated)).ToList() ?? [];
        var active = fresh.FirstOrDefault(p => p.IsActive && SameTag(p.Tag, flip) && SameTier(p.Tier, flip));
        var live = LiveMatch(flip, ctx);
        var held = active != null || live != null;
        var level = active?.Level ?? live?.Level ?? 0;
        var seenAt = fresh.Count > 0 ? fresh.Max(p => p.LastUpdated) : (DateTime?)null;
        return new PetHolding(OwnershipOf(flip, fresh, held), held, held && level >= flip.TargetLevel, seenAt);
    }

    /// <summary>The tab-list pet when it is recent, not from before the first login and of the flip's rarity (unknown rarity is no match).</summary>
    private static GearPet? LiveMatch(PetLevelingFlip flip, RecommendationContext ctx)
    {
        var live = ctx.Info?.LivePet;
        var at = ctx.Info?.CurrentGear?.PetAt;
        if (live == null || at == null || ctx.IsStale(at.Value) || ctx.Now - at.Value > Services.Gear.GearObservationBuilder.PetMaxAge)
            return null;
        return SameTag("PET_" + live.Type, flip) && SameTier(live.Tier, flip) ? live : null;
    }

    /// <summary>Unknown without fresh Pets menu data or when a copy of unknown rarity could be it; a maxed copy does not count as owned.</summary>
    private static PetOwnership OwnershipOf(PetLevelingFlip flip, List<Models.ExtractedInfo.PetState> fresh, bool held)
    {
        if (held)
            return PetOwnership.Yes;
        if (fresh.Count == 0)
            return PetOwnership.Unknown;
        var copies = fresh.Where(p => SameTag(p.Tag, flip) && p.Level < flip.TargetLevel).ToList();
        if (copies.Any(p => SameTier(p.Tier, flip)))
            return PetOwnership.Yes;
        return copies.Any(p => p.Tier == null) ? PetOwnership.Unknown : PetOwnership.No;
    }

    private static bool SameTag(string? tag, PetLevelingFlip flip) => string.Equals(tag, flip.Tag, StringComparison.OrdinalIgnoreCase);

    private static bool SameTier(string? tier, PetLevelingFlip flip) => string.Equals(tier, flip.Tier.ToString(), StringComparison.OrdinalIgnoreCase);
}
