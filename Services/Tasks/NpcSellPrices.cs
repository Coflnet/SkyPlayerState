using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Items.Client.Api;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// NPC sell prices of the <see cref="VanillaPriceOverrides"/> blacklist from SkyItems (<c>/items/npcSell</c>, the
/// generated client), refreshed in the background every <see cref="RefreshInterval"/>: NPC prices change with game
/// updates only. Until the first answer, and for tags SkyItems does not list, the blacklist's fallback prices apply.
/// </summary>
public class NpcSellPrices(IItemsApi itemsApi, ILogger<NpcSellPrices> logger)
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);
    private readonly PeriodicRefresh refresh = new(RefreshInterval);
    private volatile IReadOnlyDictionary<string, double> current = new Dictionary<string, double>();

    /// <summary>The last fetched NPC sell price per blacklisted tag; empty before the first answer.</summary>
    public IReadOnlyDictionary<string, double> Current => current;

    /// <summary>Starts a background refresh when due; never waits for it (the returned task is for tests).</summary>
    public Task RefreshIfDue(DateTime now) => refresh.RunIfDue(now, Fetch);

    private async Task Fetch()
    {
        try
        {
            using var cts = new CancellationTokenSource(FetchTimeout);
            var all = await itemsApi.ItemsNpcSellGetAsync(0, cts.Token);
            if (all == null || all.Count == 0)
                return;
            current = all.Where(e => VanillaPriceOverrides.IsBlacklisted(e.Key) && e.Value > 0)
                .ToDictionary(e => e.Key, e => (double)e.Value);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "npc sell prices unavailable, keeping {count} known", current.Count);
        }
    }
}
