using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks.Gear;
using Microsoft.Extensions.Caching.Memory;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Only the highest tier in inventory or the bag is active. https://hypixelskyblock.minecraft.wiki/w/Accessories</summary>
internal sealed class CropAccessoryUpgrades(Func<Guid, Guid?, Task<AccessoryBag>>? getBag)
{
    private enum Tier { None, Cropie, Squash, Fermento, Helianthus }
    private readonly record struct Snapshot(Tier Highest, bool Complete);
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 4096 });

    private static Tier TierOf(string? tag) => tag switch
    {
        "CROPIE_TALISMAN" => Tier.Cropie,
        "SQUASH_RING" => Tier.Squash,
        "FERMENTO_ARTIFACT" => Tier.Fermento,
        "HELIANTHUS_RELIC" => Tier.Helianthus,
        _ => Tier.None
    };

    // https://hypixelskyblock.minecraft.wiki/w/Cropie_Talisman and https://hypixelskyblock.minecraft.wiki/w/Squash_Ring
    // https://hypixelskyblock.minecraft.wiki/w/Fermento_Artifact and https://hypixelskyblock.minecraft.wiki/w/Helianthus_Relic
    private static readonly string[] Cropie = ["Wheat Fortune", "Carrot Fortune", "Potato Fortune"];
    private static readonly string[] Squash = [.. Cropie, "Pumpkin Fortune", "Melon Slice Fortune", "Cocoa Beans Fortune"];
    private static readonly string[] Fermento = [.. Squash, "Sugar Cane Fortune", "Cactus Fortune", "Mushroom Fortune", "Nether Wart Fortune"];

    private static int Bonus(Tier tier, string crop) => tier switch
    {
        Tier.Cropie when Cropie.Contains(crop) => 10,
        Tier.Squash when Squash.Contains(crop) => 20,
        Tier.Fermento when Fermento.Contains(crop) => 30,
        _ => 0 // The relic's +40 is universal and already included in the setup.
    };

    /// <summary>Remove a covered purchase or calculate the net crop fortune of replacing the active tier.</summary>
    public async Task<(int Delta, string? Assumed)> Apply(RecommendationContext ctx, string? crop, List<GearItem> missing, CancellationToken ct)
    {
        if (crop == null || missing.FirstOrDefault(i => TierOf(i.ItemTag) is Tier.Squash or Tier.Helianthus) is not { } item)
            return default;

        var purchase = TierOf(item.ItemTag);
        var bag = await ReadBag(ctx, ct);
        var inventoryAt = ctx.State.DataReceivedAt?.GetValueOrDefault(ReceivedAtGuard.Inventory) ?? default;
        var active = bag.Highest;
        if (ReceivedAtGuard.IsAtOrAfterProfileSwitch(ctx.State, inventoryAt) && !ctx.IsStale(inventoryAt))
            active = (ctx.State.Inventory ?? []).Select(i => TierOf(i?.Tag)).Append(active).Max();
        if (active >= purchase)
        {
            missing.Remove(item);
            return default;
        }
        if (bag.Complete)
            return (Bonus(purchase, crop) - Bonus(active, crop), null);

        // A missing page could hide the recipe predecessor. Never assume an empty bag.
        var predecessor = purchase == Tier.Squash ? Tier.Cropie : Tier.Fermento;
        return (Bonus(purchase, crop) - Bonus(predecessor, crop), predecessor == Tier.Cropie ? "Cropie Talisman" : "Fermento Artifact");
    }

    private async Task<Snapshot> ReadBag(RecommendationContext ctx, CancellationToken ct)
    {
        if (getBag == null || ctx.PlayerUuid == Guid.Empty || ctx.ProfileId == Guid.Empty)
            return default;
        var seen = (ctx.State.DataReceivedAt ?? []).Where(p => p.Key.StartsWith(ReceivedAtGuard.AccessoryBagPrefix, StringComparison.Ordinal))
            .Select(p => p.Value).DefaultIfEmpty().Max();
        if (seen == default || ctx.IsStale(seen))
            return default;

        // A newly opened page invalidates the cached tier. Never cache the inventory with it.
        return await cache.GetOrCreateAsync((ctx.PlayerUuid, ctx.ProfileId, seen), async entry =>
        {
            entry.SetSize(1).SetAbsoluteExpiration(TimeSpan.FromMinutes(5));
            try
            {
                var bag = await getBag(ctx.PlayerUuid, ctx.ProfileId).WaitAsync(ct);
                if (bag.ProfileId != ctx.ProfileId || ctx.IsStale(bag.UpdatedAt))
                    return default(Snapshot);
                var highest = bag.Accessories.Select(a => TierOf(a.Tag)).DefaultIfEmpty().Max();
                return new Snapshot(highest, bag.PageCount > 0 && bag.SeenPages.Count == bag.PageCount);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                entry.SetAbsoluteExpiration(TimeSpan.FromSeconds(30));
                return default;
            }
        });
    }
}
