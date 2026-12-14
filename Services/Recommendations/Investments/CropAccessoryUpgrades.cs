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
    internal const int TalismanFortune = 3; // https://hypixelskyblock.minecraft.wiki/w/Farming_Talisman
    internal readonly record struct Change(int Delta, int UniversalAdjustment, int ActiveBonus = 0, bool Uncertain = false,
        PendingPurchase? Pending = null);
    internal sealed record PendingPurchase(List<GearItem> Items, Change Change);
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

    // Canonical multiset: moving an accessory within the inventory or farming more crops
    // does not change ownership. Keep duplicates and counts, but no unrelated player data.
    internal static string Fingerprint(IEnumerable<Item> inventory)
        => "v1:" + string.Join(',', inventory.Where(i => TierOf(i?.Tag) != Tier.None || i?.Tag == "FARMING_TALISMAN")
            .Select(i => $"{i.Tag}:{i.Count ?? 1}").Order(StringComparer.Ordinal));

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
    public async Task<Change> Apply(RecommendationContext ctx, string crop, GearSetup setup,
        List<GearItem> missing, InvestmentPricing pricing, CancellationToken ct)
    {
        var inventoryAt = ReceivedAtGuard.CurrentProfileReadingAt(ctx.State, ReceivedAtGuard.Inventory);
        var inventory = inventoryAt is { } at && IsAuthenticated(ctx, at) ? ctx.State.Inventory : null;
        var bag = inventory?.Count == InventoryLayout.PlayerSlots ? await ReadBag(ctx, Fingerprint(inventory), ct) : default;
        var active = (inventory ?? []).Select(i => TierOf(i?.Tag)).Append(bag.Highest).Max();
        var activeBonus = Bonus(active, crop);
        if (bag.HasTalisman || inventory?.Any(i => i?.Tag == "FARMING_TALISMAN") == true)
            missing.RemoveAll(i => i.ItemTag == "FARMING_TALISMAN");

        var item = setup.Items.FirstOrDefault(i => TierOf(i.ItemTag) is Tier.Squash or Tier.Helianthus);
        var target = TierOf(item?.ItemTag);
        // The raw endgame setup includes the relic. Lower setups keep it if active.
        var adjustment = active == Tier.Helianthus && target != Tier.Helianthus ? RelicFortune : 0;
        var covered = active >= target || target == Tier.Squash && (pricing.Owns("FERMENTO_ARTIFACT") || pricing.Owns("HELIANTHUS_RELIC"));
        if (covered && item != null)
            missing.Remove(item);
        // Buying just the talisman does not equip a stored ring or relic.
        var delta = covered || missing.All(i => i.ItemTag == "FARMING_TALISMAN") ? 0 : Bonus(target, crop) - activeBonus;
        var change = new Change(delta, adjustment, activeBonus);
        if (bag.Complete)
            return change;

        // Rank the possible purchase privately. Only the other gear can be offered without a scan.
        var pending = missing.Any(i => i.Slot is "accessory" or "talisman") ? new PendingPurchase([.. missing], change) : null;
        if (target == Tier.Helianthus && active < target)
            adjustment -= RelicFortune;
        if (missing.Any(i => i.ItemTag == "FARMING_TALISMAN"))
            adjustment -= TalismanFortune;
        missing.RemoveAll(i => i.Slot is "accessory" or "talisman");
        return new(0, adjustment, activeBonus, Uncertain: true, Pending: pending);
    }

    // Cassandra truncates the claim's receipt time to milliseconds.
    private static long Milliseconds(DateTime time) => time.Ticks / TimeSpan.TicksPerMillisecond;

    private static bool IsAuthenticated(RecommendationContext ctx, DateTime at)
        => Milliseconds(at) >= Milliseconds(ctx.AuthenticatedSince ?? default);

    private async Task<Snapshot> ReadBag(RecommendationContext ctx, string inventory, CancellationToken ct)
    {
        if (getBag == null || ctx.PlayerUuid == Guid.Empty || ctx.ProfileId == Guid.Empty)
            return default;
        var pages = (ctx.State.DataReceivedAt ?? [])
            .Where(p => p.Key.StartsWith(ReceivedAtGuard.AccessoryBagPrefix, StringComparison.Ordinal)
                && ReceivedAtGuard.CurrentProfileReadingAt(ctx.State, p.Key) != null
                && IsAuthenticated(ctx, p.Value))
            .OrderBy(p => p.Key).ToDictionary();
        if (pages.Count == 0)
            return default;

        // A delayed page can change without advancing the newest timestamp. Include each claim and the accepted inventory.
        var version = string.Join(",", pages.Select(p => $"{p.Key}={p.Value.Ticks}"));
        return await cache.GetOrCreateAsync((ctx.PlayerUuid, ctx.ProfileId, version, inventory),
            entry => LoadBag(ctx, entry, pages, inventory, ct));
    }

    private async Task<Snapshot> LoadBag(RecommendationContext ctx, ICacheEntry entry, Dictionary<string, DateTime> pages,
        string inventory, CancellationToken ct)
    {
        entry.SetSize(1).SetAbsoluteExpiration(TimeSpan.FromSeconds(30));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            var bag = await getBag!(ctx.PlayerUuid, ctx.ProfileId).WaitAsync(timeout.Token);
            ct.ThrowIfCancellationRequested();
            if (bag.ProfileId != ctx.ProfileId)
                return default;

            var mismatch = Milliseconds(bag.UpdatedAt) != Milliseconds(pages.Values.Max());
            var current = new HashSet<int>();
            foreach (var (page, stored) in bag.Pages)
            {
                if (!pages.TryGetValue(ReceivedAtGuard.AccessoryBagPrefix + page, out var seen))
                    continue;
                if (Milliseconds(stored.UpdatedAt) != Milliseconds(seen))
                    mismatch = true;
                else if (stored.Inventory == inventory && page > 0 && page <= bag.PageCount)
                    current.Add(page);
            }
            var complete = !mismatch && bag.PageCount > 0 && current.Count == bag.PageCount;
            var items = bag.Accessories.Where(a => complete || current.Contains(a.Page));
            if (mismatch)
                entry.SetAbsoluteExpiration(DateTimeOffset.UtcNow);
            else if (complete)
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
