using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Discrete modifiers (enchant levels, drill and rod parts, applied items, reforges, tool, armor, equipment and pet swaps) valued
/// with the hourly within-player effects measured over all players (<see cref="GearModifierEffects"/>, through
/// <see cref="IMeasuredGearEffects"/>): an effect applies when the player's current gear for the task has exactly its "from"
/// values (or its "to" values, then the inverse direction with the inverted ratio), and is worth
/// <c>personalRate × (ratio − 1)</c>. Only improvements (ratio &gt; 1) and only additions or swaps, never removing a part on its
/// own (parts of a swapped piece go with it; shared modifiers are not part of the change). Gem replacements use the
/// observed slot. A gem in an otherwise empty slot is only suggested when that exact target piece is part of the swap.
/// Cost from <see cref="ModifierCost"/>. At most
/// <see cref="MaxPerTask"/> options per task, best payback first. Basis <see cref="Basis"/>.
/// </summary>
public class ModifierInvestmentSource(IMeasuredGearEffects effects, IPricesApi? pricesApi = null) : IInvestmentSource
{
    public const int MaxPerTask = 3;
    private const int MaxPetQuotes = 6;
    public const string Basis = "measured-effect";
    /// <summary>Effects measured over at least this many players are high confidence (below 5 they are rounded and low).</summary>
    internal const int HighConfidencePlayers = 10;

    public async Task<IReadOnlyList<InvestmentOption>> Find(RecommendationContext ctx, CancellationToken ct)
    {
        var targets = await UpgradeTargets.Of(ctx);
        if (targets.Count == 0)
            return [];
        var pricing = await InvestmentPricing.For(ctx);
        var candidates = targets.SelectMany(target => ForTarget(target, ctx)).ToList();
        var pets = candidates.OrderByDescending(c => c.Gain).SelectMany(c => c.Steps)
            .Where(s => s.Component == "pet").Select(s => PetVariant.Parse(s.To)).OfType<PetVariant>()
            .Distinct().Where(p => p.SingleLevel && !p.IsOwned(ctx)).Take(MaxPetQuotes);
        var quotes = await PetQuotes(pets, ct);
        return candidates.GroupBy(c => c.Target.TaskName)
            .SelectMany(group => InvestmentRanking.TakeVisible(group.Select(c => Option(c, pricing, ctx, quotes)), ModifierUpgradeProvider.Kind, ctx, MaxPerTask))
            .ToList();
    }

    private IEnumerable<Candidate> ForTarget(UpgradeTarget target, RecommendationContext ctx)
    {
        var measured = effects.For(target.TaskName);
        if (measured.Count == 0 || PlayerGearParts.Of(ctx, target.TaskName) is not { } gear)
            yield break;
        foreach (var effect in measured)
        {
            if (Upgrade(effect, gear) is not { } upgrade)
                continue;
            var gain = target.Rate * (upgrade.Ratio - 1);
            if (double.IsFinite(gain) && gain >= GearSetupInvestmentSource.MinGain)
                yield return new Candidate(target, gear, effect, upgrade.Steps, upgrade.Ratio, gain);
        }
    }

    private sealed record Candidate(UpgradeTarget Target, PlayerGearParts Gear, GearModifierEffect Effect,
        List<ModifierStep> Steps, double Ratio, double Gain);

    private async Task<Dictionary<PetVariant, PetQuote?>> PetQuotes(IEnumerable<PetVariant> pets, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (pricesApi == null)
            return new();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        var quotes = await Task.WhenAll(pets.Select(async pet =>
            (Pet: pet, Price: await pet.BuyPrice(pricesApi, timeout.Token))));
        ct.ThrowIfCancellationRequested();
        return quotes.ToDictionary(q => q.Pet, q => q.Price);
    }

    private static InvestmentOption Option(Candidate candidate, InvestmentPricing pricing, RecommendationContext ctx,
        Dictionary<PetVariant, PetQuote?> quotes)
    {
        var (target, gear, effect, steps, ratio, gain) = candidate;
        var rarity = steps.Any(s => s.Component == "tool") ? null : gear.ToolRarity;
        var pet = steps.Where(s => s.Component == "pet").Select(s => PetVariant.Parse(s.To)).FirstOrDefault();
        var mixedPetLevels = pet is { SingleLevel: false };
        var quote = pet == null ? null : quotes.GetValueOrDefault(pet);
        var purchases = steps.Select(s => s.Component == "pet" && pet != null
            ? ModifierCost.Pet(pet, pet.IsOwned(ctx), quote?.Price)
            : ModifierCost.Of(s, pricing, rarity)).ToList();
        var items = purchases.SelectMany(p => p.Items).Select(i => pricing.Item(i.Tag, "Measured upgrade", i.Price)).ToList();
        if (pet != null && items.FirstOrDefault(i => i.ItemTag == pet.Tag) is { } petItem)
            petItem.Source = new ItemSource
            {
                Text = quote == null ? $"Search for {pet.Name}" : $"View a matching level 100 listing (~{PassiveBudget.Coins(quote.Price)})",
                Click = quote == null ? $"/ahs {petItem.Name}" : $"/viewauction {quote.AuctionId}"
            };
        return new InvestmentOption
        {
            Id = InvestmentIds.Bounded($"{ModifierUpgradeProvider.Kind}:{target.TaskName}:", StepsId(steps)),
            TaskName = target.TaskName,
            Title = string.Join(" + ", purchases.Select(p => p.Text)),
            Summary = mixedPetLevels
                ? $"The measurements for {target.TaskName} group different pet levels, so payback for a specific pet is unknown."
                : Summary(effect, ratio, target.TaskName),
            Items = items,
            Cost = InvestmentPricing.Total(purchases.Select(p => p.Cost)),
            DeltaCoinsPerHour = mixedPetLevels ? null : gain,
            ActiveHoursPerWeek = ActiveHours.PerWeek(target.Estimate),
            Confidence = mixedPetLevels ? "low" : Confidence(effect, target, pricing),
            Basis = Basis,
            DataSeenAt = gear.SeenAt
        };
    }

    /// <summary>
    /// The effect as steps from the player's current values, with the ratio in that direction; null when it does not apply,
    /// is no improvement, or removes a part on its own. Removing a part of a piece that the same change swaps (an enchant
    /// the new armor lacks) goes with the old piece and needs no step.
    /// </summary>
    internal static (List<ModifierStep> Steps, double Ratio)? Upgrade(GearModifierEffect effect, PlayerGearParts gear)
    {
        var changes = effect.Changes ?? [];
        if (changes.Count == 0 || !double.IsFinite(effect.Ratio) || effect.Ratio <= 0 || Direction(changes, gear) is not { } forward)
            return null;
        var ratio = forward ? effect.Ratio : 1 / effect.Ratio;
        var moves = changes.Select(c => forward ? new Move(c.Component, c.From, c.To) : new Move(c.Component, c.To, c.From)).ToList();
        if (ratio <= 1 || moves.Any(m => (m.To == null || m.From == null && m.Component.Contains(".gems.", StringComparison.Ordinal))
            && !IsPieceSwapped(m.Component, moves)))
            return null;
        if (moves.Any(m => IsNumericDecrease(m) && !IsPieceSwapped(m.Component, moves)))
            return null;
        var steps = moves.Where(m => m.To != null && !IsDroppedDecrease(m)).Select(m => new ModifierStep(m.Component, m.From, m.To!)).ToList();
        return steps.Count == 0 ? null : (steps, ratio);
    }

    /// <summary>A lowered applied count on a swapped piece needs no purchase; a lowered enchant still has to be applied to the new piece.</summary>
    private static bool IsDroppedDecrease(Move move) => IsNumericDecrease(move) && move.Component.Contains(".applied.", StringComparison.Ordinal);

    /// <summary>An enchant level or applied count that goes down; a noisy measured ratio can orient a move that way.</summary>
    private static bool IsNumericDecrease(Move move)
        => (move.Component.Contains(".enchants.", StringComparison.Ordinal) || move.Component.Contains(".applied.", StringComparison.Ordinal))
            && int.TryParse(move.From, out var from) && int.TryParse(move.To, out var to) && to < from;

    private sealed record Move(string Component, string? From, string? To);

    /// <summary>True when the player has the effect's "from" values, false when its "to" values, null when neither.</summary>
    private static bool? Direction(List<GearKeyChange> changes, PlayerGearParts gear)
    {
        if (changes.All(c => gear.Has(c.Component, c.From)))
            return true;
        if (changes.All(c => gear.Has(c.Component, c.To)))
            return false;
        return null;
    }

    private static bool IsPieceSwapped(string component, List<Move> moves)
    {
        var swap = SwapOf(component);
        var move = moves.FirstOrDefault(m => m.Component == swap && m.To != null);
        if (move == null || swap == "tool")
            return move != null;
        var slots = swap == "armor" ? GearSnapshot.ArmorSlots : GearSnapshot.EquipmentSlots;
        var index = Array.IndexOf(slots, component.Split('.')[0]);
        return move.From?.Split(',').ElementAtOrDefault(index) != move.To!.Split(',').ElementAtOrDefault(index);
    }

    /// <summary>The swap component of the piece a part belongs to ("helmet.enchants.x" → "armor"), null for a whole piece.</summary>
    internal static string? SwapOf(string component)
    {
        var slot = component.Split('.')[0];
        if (slot == component)
            return null;
        if (slot == GearSnapshot.Tool)
            return "tool";
        if (GearSnapshot.ArmorSlots.Contains(slot))
            return "armor";
        return GearSnapshot.EquipmentSlots.Contains(slot) ? "equipment" : null;
    }

    private static string StepsId(IEnumerable<ModifierStep> steps)
        => string.Join("|", steps.Select(s => $"{s.Component}:{s.From ?? "-"}>{s.To}"));

    private static string Summary(GearModifierEffect effect, double ratio, string task)
    {
        var percent = ((ratio - 1) * 100).ToString("0.#", CultureInfo.InvariantCulture);
        var players = effect.Rounded ? $"{effect.Players}+" : effect.Players.ToString(CultureInfo.InvariantCulture);
        return $"Measured: players earned {percent}% more on {task} after this change ({players} players, each compared with themselves).";
    }

    private static string Confidence(GearModifierEffect effect, UpgradeTarget target, InvestmentPricing pricing)
    {
        if (effect.Rounded || pricing.Incomplete)
            return "low";
        var level = effect.Players >= HighConfidencePlayers ? "high" : "medium";
        return level == "high" && !target.IsPersonal ? "medium" : level;
    }
}

/// <summary>The player's current gear for a task as change key parts (<see cref="GearChangeKeys.PartsOf"/>).</summary>
public sealed class PlayerGearParts
{
    private readonly ObservedGear gear;
    private readonly SortedDictionary<string, string> parts;

    private PlayerGearParts(ObservedGear gear, SortedDictionary<string, string> parts, DateTime? seenAt)
    {
        this.gear = gear;
        this.parts = parts;
        SeenAt = seenAt;
    }

    /// <summary>The oldest read time of the gear groups (armor, equipment, tool, pet) that are known.</summary>
    public DateTime? SeenAt { get; }

    internal string? ToolRarity => gear.Slots.GetValueOrDefault(GearSnapshot.Tool)?.Rarity;

    /// <summary>
    /// The task's current gear (<see cref="TaskGear"/>) narrowed to the task's category like an observation, null when nothing
    /// of it is known.
    /// </summary>
    public static PlayerGearParts? Of(RecommendationContext ctx, string task)
    {
        var gear = TaskGear.Current(ctx, task);
        if (gear == null)
            return null;
        var category = CurrentStatResolver.CategoryOf(task);
        var narrowed = new GearSnapshot(gear)
        {
            Slots = gear.Slots.ToDictionary(s => s.Key, s => GearNormalizer.Filter(s.Value, category, task)),
            Pet = gear.Pet == null ? null : GearNormalizer.FilterPet(gear.Pet, category, task)
        };
        var observed = GearFingerprint.Observed(narrowed);
        if (observed.Slots.Count == 0 && observed.Pet == null)
            return null;
        return new PlayerGearParts(observed, GearChangeKeys.PartsOf(observed, category), OldestSeen(narrowed));
    }

    /// <summary>The component's slot is known and its value is <paramref name="value"/> (null: the part is absent).</summary>
    public bool Has(string component, string? value)
        => GearChangeKeys.IsKnown(gear, component) && parts.GetValueOrDefault(component) == value;

    private static DateTime? OldestSeen(GearSnapshot gear)
    {
        var times = new List<DateTime>();
        if (GearSnapshot.ArmorSlots.Any(gear.Slots.ContainsKey))
            times.Add(gear.ArmorAt);
        if (GearSnapshot.EquipmentSlots.Any(gear.Slots.ContainsKey))
            times.Add(gear.EquipmentAt);
        if (gear.Slots.ContainsKey(GearSnapshot.Tool))
            times.Add(gear.ToolAt);
        if (gear.Pet != null)
            times.Add(gear.PetAt);
        return times.Count == 0 ? null : times.Min();
    }
}

/// <summary>Recommendation ids within the 128 characters a preference item id may have.</summary>
public static class InvestmentIds
{
    public const int MaxLength = 128;

    /// <summary><paramref name="prefix"/> + <paramref name="key"/>, or the prefix plus a short hash of the key when that is too long.</summary>
    public static string Bounded(string prefix, string key)
    {
        var id = prefix + key;
        if (id.Length <= MaxLength)
            return id;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
        var shortPrefix = prefix.Length + hash.Length <= MaxLength ? prefix : prefix[..(MaxLength - hash.Length)];
        return shortPrefix + hash;
    }
}
