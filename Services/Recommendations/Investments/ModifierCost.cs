using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>One part of a setup the player would change: <paramref name="From"/> is what they have (null = absent), <paramref name="To"/> the target.</summary>
public sealed record ModifierStep(string Component, string? From, string To);

/// <summary>What one modifier step costs and which items it buys; <see cref="Cost"/> null when it cannot be priced.</summary>
public sealed record ModifierPurchase(double? Cost, List<(string Tag, double? Price)> Items, string Text);

/// <summary>
/// Prices a measured modifier change (component names of <see cref="Services.Gear.GearChangeKeys"/>) from the current clean
/// prices: an enchant level is the book of the target level (<c>ENCHANTMENT_&lt;NAME&gt;_&lt;level&gt;</c>), a drill or rod part the
/// part's tag, an applied count the item times the added count, a tool, armor or equipment swap the pieces the player does not
/// own. Reforges (no stone table here) and pets (priced by level and rarity) have no price, so their options carry no cost.
/// </summary>
public static class ModifierCost
{
    /// <summary>
    /// Item applied per count of a <c>tool.applied.*</c> key. UNVERIFIED tags (not cross-checked against the item list); an
    /// unknown tag only leaves the cost unknown. levelable_overclocks and tuned_transmission have no entry.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> AppliedItems = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["farming_for_dummies_count"] = "FARMING_FOR_DUMMIES",
        ["mithril_infusion"] = "MITHRIL_INFUSION",
        ["polarvoid"] = "POLARVOID_BOOK",
        ["divan_powder_coating"] = "DIVAN_POWDER_COATING",
    };

    public static ModifierPurchase Of(ModifierStep step, InvestmentPricing pricing)
    {
        var parts = step.Component.Split('.');
        if (parts.Length == 3 && parts[1] == "enchants")
            return Enchant(step, parts[0], parts[2], pricing);
        if (parts.Length == 3 && parts[1] == "parts")
            return Single(step.To, pricing, $"Add {pricing.Name(step.To)} to your {parts[0]}");
        if (parts.Length == 3 && parts[1] == "applied")
            return Applied(step, parts[2], pricing);
        return step.Component switch
        {
            "tool" => Single(step.To, pricing, $"Switch to {pricing.Name(step.To)}"),
            "armor" or "equipment" => Pieces(step, pricing),
            // SkyBlock 0.28: every reforge needs Mining V ("+Basic Reforging", skills API 2026-12-08)
            "tool.reforge" => new ModifierPurchase(null, [], $"Reforge your tool to {Capitalize(step.To)} (reforging needs Mining V)"),
            "pet" => new ModifierPurchase(null, [], $"Use a {PetText(step.To)} pet"),
            _ => new ModifierPurchase(null, [], $"Change {step.Component} to {step.To}")
        };
    }

    private static ModifierPurchase Enchant(ModifierStep step, string slot, string name, InvestmentPricing pricing)
    {
        var tag = $"ENCHANTMENT_{name.ToUpperInvariant()}_{step.To}";
        var label = $"{MinionCollectText.ItemName(name)} {step.To}";
        return Single(tag, pricing, $"{label} on your {slot}");
    }

    private static ModifierPurchase Single(string tag, InvestmentPricing pricing, string text)
    {
        if (pricing.Owns(tag))
            return new ModifierPurchase(0, [], text);
        var price = pricing.Price(tag);
        return new ModifierPurchase(price, [(tag, price)], text);
    }

    private static ModifierPurchase Applied(ModifierStep step, string key, InvestmentPricing pricing)
    {
        var added = Count(step.To) - Count(step.From);
        var known = AppliedItems.TryGetValue(key, out var tag);
        var text = $"Apply {added} more {(known ? pricing.Name(tag!) : MinionCollectText.ItemName(key))}";
        if (!known || added <= 0)
            return new ModifierPurchase(null, [], text);
        var price = pricing.Price(tag);
        return new ModifierPurchase(price * added, Enumerable.Repeat((tag!, price), added).ToList(), text);
    }

    /// <summary>An armor or equipment swap: "A,B,C,D" per slot, "-" for an empty slot; only pieces that change and are not owned cost.</summary>
    private static ModifierPurchase Pieces(ModifierStep step, InvestmentPricing pricing)
    {
        var from = (step.From ?? "").Split(',');
        var bought = step.To.Split(',')
            .Where((tag, i) => tag != "-" && tag != from.ElementAtOrDefault(i) && !pricing.Owns(tag))
            .Select(tag => (tag, pricing.Price(tag)))
            .ToList();
        var names = step.To.Split(',').Where(t => t != "-").Select(t => pricing.Name(t)).Distinct();
        return new ModifierPurchase(InvestmentPricing.Total(bought.Select(b => b.Item2)), bought, $"Switch to {string.Join(", ", names)}");
    }

    private static int Count(string? value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : 0;

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>"ELEPHANT:LEGENDARY:100+" as "Legendary Elephant (level 100)".</summary>
    private static string PetText(string part)
    {
        var pieces = part.Split(':');
        var name = MinionCollectText.ItemName(pieces[0]);
        var tier = pieces.Length > 1 ? MinionCollectText.ItemName(pieces[1]) + " " : "";
        return tier + name + (pieces.Length > 2 ? " (level 100)" : "");
    }
}
