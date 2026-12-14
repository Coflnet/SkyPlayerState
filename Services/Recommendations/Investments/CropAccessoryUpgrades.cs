using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks.Gear;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Recommendations;

// https://hypixelskyblock.minecraft.wiki/w/Accessories documents inventory and bag buffs and the
// October 2021 fix for stacking within an upgrade tree. We model the highest observed tier.
internal sealed class CropAccessoryUpgrades(Func<Guid, Guid?, Task<AccessoryBag>>? getBag)
{
    private enum Tier { None, Cropie, Squash, Fermento, Helianthus }
    internal const int RelicFortune = 40;
    internal readonly record struct Change(int Delta, int RetainedFortune, string? Assumption);
    private readonly record struct Snapshot(Tier Highest, bool Complete, bool HasTalisman);
    private long nextWarning;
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

    // A stored accessory saves the purchase but still replaces the active tier when equipped.
    public async Task<Change> Apply(RecommendationContext ctx, string crop, bool cropKnown, GearSetup setup,
        List<GearItem> missing, InvestmentPricing pricing, CancellationToken ct)
    {
        var bag = cropKnown ? await ReadBag(ctx, ct) : default;
        var inventory = ReceivedAtGuard.CurrentProfileReadingAt(ctx.State, ReceivedAtGuard.Inventory) is { } at && !ctx.IsStale(at)
            ? ctx.State.Inventory : null;
        var active = (inventory ?? []).Select(i => TierOf(i?.Tag)).Append(bag.Highest).Max();
        if (bag.HasTalisman || inventory?.Any(i => i?.Tag == "FARMING_TALISMAN") == true)
            missing.RemoveAll(i => i.ItemTag == "FARMING_TALISMAN");

        if (missing.All(i => i.ItemTag == "FARMING_TALISMAN"))
            return default; // Buying just the talisman does not equip a stored ring or relic.

        var item = setup.Items.FirstOrDefault(i => TierOf(i.ItemTag) is Tier.Squash or Tier.Helianthus);
        var target = TierOf(item?.ItemTag);
        if (active >= target)
        {
            if (item != null)
                missing.Remove(item);
            // The raw endgame setup already includes the relic. Lower setups keep it if active.
            return new(0, active == Tier.Helianthus && target != Tier.Helianthus ? RelicFortune : 0, null);
        }
        if (target == Tier.Squash && (pricing.Owns("FERMENTO_ARTIFACT") || pricing.Owns("HELIANTHUS_RELIC")))
        {
            missing.Remove(item!);
            return default;
        }
        if (bag.Complete && inventory != null)
            return new(Bonus(target, crop) - Bonus(active, crop), 0, null);

        // A hidden tier could already cover a ring, or cost the full Fermento bonus on a relic upgrade.
        return target == Tier.Squash
            ? new(0, 0, "The estimate counts no extra crop fortune from the Squash Ring.")
            : new(-Bonus(Tier.Fermento, crop), 0, "The estimate assumes you replace the Fermento Artifact.");
    }

    private async Task<Snapshot> ReadBag(RecommendationContext ctx, CancellationToken ct)
    {
        if (getBag == null || ctx.PlayerUuid == Guid.Empty || ctx.ProfileId == Guid.Empty)
            return default;
        var pages = (ctx.State.DataReceivedAt ?? [])
            .Where(p => p.Key.StartsWith(ReceivedAtGuard.AccessoryBagPrefix, StringComparison.Ordinal)
                && ReceivedAtGuard.CurrentProfileReadingAt(ctx.State, p.Key) != null && !ctx.IsStale(p.Value))
            .OrderBy(p => p.Key).ToDictionary();
        if (pages.Count == 0)
            return default;

        // A delayed page can change without advancing the newest timestamp. Inventory is never cached.
        var version = string.Join(",", pages.Select(p => $"{p.Key}={p.Value.Ticks}"));
        return await cache.GetOrCreateAsync((ctx.PlayerUuid, ctx.ProfileId, version, ctx.AuthenticatedSince),
            entry => LoadBag(ctx, entry, pages, ct));
    }

    private async Task<Snapshot> LoadBag(RecommendationContext ctx, ICacheEntry entry, Dictionary<string, DateTime> pages, CancellationToken ct)
    {
        entry.SetSize(1).SetAbsoluteExpiration(TimeSpan.FromSeconds(30));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            var bag = await getBag!(ctx.PlayerUuid, ctx.ProfileId).WaitAsync(timeout.Token);
            ct.ThrowIfCancellationRequested();
            if (bag.ProfileId != ctx.ProfileId || bag.UpdatedAt < pages.Values.Max() - ReceivedAtGuard.MaxClockSkew)
                return default;

            // The listener claims the page before saving. An older stored row may still be visible.
            var current = bag.SeenPages.Where(page =>
            {
                var stored = bag.SeenPages.Count == 1 ? bag.UpdatedAt : bag.PageUpdatedAt.GetValueOrDefault(page);
                return !ctx.IsStale(stored) && pages.TryGetValue(ReceivedAtGuard.AccessoryBagPrefix + page, out var seen)
                    && stored >= seen - ReceivedAtGuard.MaxClockSkew;
            }).ToHashSet();
            var complete = bag.PageCount > 0 && current.Count == bag.PageCount;
            var items = bag.Accessories.Where(a => complete || current.Contains(a.Page));
            if (complete)
                entry.SetAbsoluteExpiration(TimeSpan.FromMinutes(5));
            return new(items.Select(a => TierOf(a.Tag)).DefaultIfEmpty().Max(), complete, items.Any(a => a.Tag == "FARMING_TALISMAN"));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            var next = Interlocked.Read(ref nextWarning);
            if (now.Ticks >= next && Interlocked.CompareExchange(ref nextWarning, now.AddMinutes(1).Ticks, next) == next)
                dev.Logger.Factory.CreateLogger<CropAccessoryUpgrades>().LogWarning(ex, "Accessory bag read failed or timed out");
            return default;
        }
    }
}
