using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.Core;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>One part of a setup the player would change: <paramref name="From"/> is what they have (null = absent), <paramref name="To"/> the target.</summary>
public sealed record ModifierStep(string Component, string? From, string To);

/// <summary>What one modifier step costs and which items it buys; <see cref="Cost"/> null when it cannot be priced.</summary>
public sealed record ModifierPurchase(double? Cost, List<(string Tag, double? Price)> Items, string Text);

/// <summary>
/// Prices a measured modifier change (component names of <see cref="Services.Gear.GearChangeKeys"/>) from current acquisition
/// prices: an enchant level is the book of the target level (<c>ENCHANTMENT_&lt;NAME&gt;_&lt;level&gt;</c>), a drill or rod part the
/// part's tag, an applied count the item times the added count, a tool, armor or equipment swap the pieces the player does not
/// own. Reforge totals use known stone and rarity fees. Gem item prices exclude removal and unlocking fees, which are
/// unavailable in the observation. Pet totals require a single measured level and rarity.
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

    private static readonly PropertyMapper Reforges = new();

    // Pickaxe, farming tool, rod and axe entries from NotEnoughUpdates-REPO 2fa8cefc2 (2026-12-08),
    // constants/reforgestones.json. These fees are identical across the seven listed rarities.
    private static readonly Dictionary<string, (string Stone, int Fee)> ToolReforges = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ambered"] = ("AMBER_MATERIAL", 250_000),
        ["auspicious"] = ("ROCK_GEMSTONE", 250_000),
        ["blessed"] = ("BLESSED_FRUIT", 100_000),
        ["bountiful"] = ("GOLDEN_BALL", 500_000),
        ["chomp"] = ("KUUDRA_MANDIBLE", 500_000),
        ["deep_fried"] = ("HASHBROWN", 250_000),
        ["dirty"] = ("DIRT_BOTTLE", 25_000),
        ["earthy"] = ("LARGE_WALNUT", 25_000),
        ["fleet"] = ("DIAMONITE", 250_000),
        ["fruitful"] = ("ONYX", 5_000),
        ["glacial"] = ("FRIGID_HUSK", 500_000),
        ["heated"] = ("HOT_STUFF", 250_000),
        ["lucky"] = ("LUCKY_DICE", 250_000),
        ["lustrous"] = ("GLEAMING_CRYSTAL", 250_000),
        ["magnetic"] = ("LAPIS_CRYSTAL", 25_000),
        ["mithraic"] = ("PURE_MITHRIL", 250_000),
        ["moil"] = ("MOIL_LOG", 25_000),
        ["moonglade"] = ("MOONGLADE_JEWEL", 100_000),
        ["overpriced"] = ("OVERPRICED_DRINK", 250_000),
        ["pitchin"] = ("PITCHIN_KOI", 100_000),
        ["refined"] = ("REFINED_AMBER", 100_000),
        ["salty"] = ("SALT_CUBE", 25_000),
        ["scraped"] = ("POCKET_ICEBERG", 100_000),
        ["stellar"] = ("PETRIFIED_STARFALL", 250_000),
        ["stiff"] = ("HARDENED_WOOD", 25_000),
        ["toil"] = ("TOIL_LOG", 100_000),
        ["trashy"] = ("OVERFLOWING_TRASH_CAN", 25_000),
        ["treacherous"] = ("RUSTY_ANCHOR", 100_000),
    };

    public static ModifierPurchase Of(ModifierStep step, InvestmentPricing pricing, string? toolRarity = null)
    {
        var parts = step.Component.Split('.');
        if (parts.Length == 3 && parts[1] == "enchants")
            return Enchant(step, parts[0], parts[2], pricing);
        if (parts.Length == 3 && parts[1] == "parts")
            return Single(step.To, pricing, $"Add {pricing.Name(step.To)} to your {parts[0]}");
        if (parts.Length == 3 && parts[1] == "gems")
            return Gem(step, parts[0], parts[2], pricing);
        if (parts.Length == 3 && parts[1] == "applied")
            return Applied(step, parts[2], pricing);
        return step.Component switch
        {
            "tool" => Single(step.To, pricing, $"Switch to {pricing.Name(step.To)}"),
            "armor" or "equipment" => Pieces(step, pricing),
            "tool.reforge" => Reforge(step.To, toolRarity, pricing),
            "pet" when PetVariant.Parse(step.To) is { } pet => Pet(pet, false, null),
            _ => new ModifierPurchase(null, [], $"Change {step.Component} to {step.To}")
        };
    }

    private static ModifierPurchase Gem(ModifierStep step, string slot, string gemSlot, InvestmentPricing pricing)
    {
        List<(string, double?)> item = pricing.Owns(step.To) ? [] : [(step.To, pricing.BazaarBuyPrice(step.To))];
        return new ModifierPurchase(null, item,
            $"Fit {pricing.Name(step.To)} on your {slot} ({MinionCollectText.ItemName(gemSlot)} slot; check Gemstone Grinder fees)");
    }

    private static ModifierPurchase Reforge(string name, string? rarity, InvestmentPricing pricing)
    {
        // Basic Reforging unlocks at Mining V in SkyBlock 0.28. Individual stones may have further requirements.
        var text = $"Reforge your tool to {MinionCollectText.ItemName(name)} (Mining V; check stone requirements)";
        var tier = Enum.TryParse<Tier>(rarity, true, out var parsed) ? parsed : Tier.UNKNOWN;
        string? stone;
        int? fee = null;
        if (ToolReforges.TryGetValue(name, out var toolReforge))
        {
            stone = toolReforge.Stone;
            if (tier is Tier.COMMON or Tier.UNCOMMON or Tier.RARE or Tier.EPIC or Tier.LEGENDARY or Tier.MYTHIC or Tier.DIVINE)
                fee = toolReforge.Fee;
        }
        else if (Enum.TryParse<ItemReferences.Reforge>(name, true, out var reforge))
        {
            stone = Reforges.GetReforgeCost(reforge).Item1;
            // Legacy mapper fees are estimates. Use only its verified flat-fee entries.
            if (tier != Tier.UNKNOWN && Reforges.NeuReforgeLookup.TryGetValue(reforge, out var exact) && exact.Item1.TryGetValue(tier, out var coins))
                fee = coins;
        }
        else
            stone = null;
        if (string.IsNullOrEmpty(stone))
            return new ModifierPurchase(null, [], text);
        var owned = pricing.Owns(stone);
        var market = owned ? 0 : pricing.BuyPrice(stone);
        return new ModifierPurchase(market + fee, owned ? [] : [(stone, market)], text);
    }

    internal static ModifierPurchase Pet(PetVariant pet, bool owned, double? price) => pet.SingleLevel
        ? new(owned ? 0 : price, owned ? [] : [(pet.Tag, price)], $"Use a {pet.Name}")
        : new(null, [], $"Compare a {pet.Name}");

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
        var price = pricing.BuyPrice(tag);
        return new ModifierPurchase(price, [(tag, price)], text);
    }

    private static ModifierPurchase Applied(ModifierStep step, string key, InvestmentPricing pricing)
    {
        var added = Count(step.To) - Count(step.From);
        var known = AppliedItems.TryGetValue(key, out var tag);
        var text = $"Apply {added} more {(known ? pricing.Name(tag!) : MinionCollectText.ItemName(key))}";
        if (!known || added <= 0)
            return new ModifierPurchase(null, [], text);
        var price = pricing.BuyPrice(tag);
        return new ModifierPurchase(price * added, Enumerable.Repeat((tag!, price), added).ToList(), text);
    }

    /// <summary>An armor or equipment swap: "A,B,C,D" per slot, "-" for an empty slot; only pieces that change and are not owned cost.</summary>
    private static ModifierPurchase Pieces(ModifierStep step, InvestmentPricing pricing)
    {
        var from = (step.From ?? "").Split(',');
        var bought = step.To.Split(',')
            .Where((tag, i) => tag != "-" && tag != from.ElementAtOrDefault(i) && !pricing.Owns(tag))
            .Select(tag => (tag, pricing.BuyPrice(tag)))
            .ToList();
        var names = step.To.Split(',').Where(t => t != "-").Select(t => pricing.Name(t)).Distinct();
        return new ModifierPurchase(InvestmentPricing.Total(bought.Select(b => b.Item2)), bought, $"Switch to {string.Join(", ", names)}");
    }

    private static int Count(string? value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : 0;
}

internal sealed record PetQuote(long Price, string AuctionId);

/// <summary>Preserves the rarity and level band used in the measured change key.</summary>
internal sealed record PetVariant(string Tag, Tier Rarity, bool Level100)
{
    public string Name => $"{MinionCollectText.ItemName(Rarity.ToString())} {MinionCollectText.ItemName(Tag[4..])} pet ({(Level100 ? "level 100+" : "level 1–99")})";

    // Change keys group levels 1–99 and 100+. The latter is a single level except for
    // these level-200 pets (NEU constants/pets.json, custom_pet_leveling, 2fa8cefc2).
    public bool SingleLevel => Level100 && Tag is not ("PET_GOLDEN_DRAGON" or "PET_JADE_DRAGON" or "PET_ROSE_DRAGON");

    public static PetVariant? Parse(string value)
    {
        var parts = value.Split(':');
        if (parts.Length is < 2 or > 3 || parts.Length == 3 && parts[2] != "100+" || string.IsNullOrEmpty(parts[0])
            || !Enum.TryParse<Tier>(parts[1], out var tier) || tier == Tier.UNKNOWN || !Enum.IsDefined(tier))
            return null;
        return new PetVariant("PET_" + parts[0], tier, parts.Length == 3);
    }

    public bool IsOwned(RecommendationContext ctx)
    {
        bool Matches(string? tier, int level) => string.Equals(tier, Rarity.ToString(), StringComparison.OrdinalIgnoreCase)
            && level > 0 && (level >= 100) == Level100;
        return ctx.CurrentProfilePets?.Any(p => (p.Tag == Tag || "PET_" + p.Type == Tag) && Matches(p.Tier, p.Level)) == true
            || (ctx.CurrentProfileLivePet is { } live && "PET_" + live.Type == Tag && Matches(live.Tier, live.Level));
    }

    public async Task<PetQuote?> BuyPrice(IPricesApi api, CancellationToken ct)
    {
        var filters = new Dictionary<string, string> { ["Rarity"] = Rarity.ToString(), ["PetLevel"] = ">99" };
        try
        {
            var quote = await api.ApiItemPriceItemTagBinGetAsync(Tag, filters, 0, ct).WaitAsync(ct);
            return quote is { Lowest: > 0 and < long.MaxValue } && Guid.TryParse(quote.Uuid, out var uuid) && uuid != Guid.Empty
                ? new PetQuote(quote.Lowest, uuid.ToString("N")) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
