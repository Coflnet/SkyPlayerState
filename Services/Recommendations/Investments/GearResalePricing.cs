using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Api;
using GearResaleItem = Coflnet.Sky.Api.Client.Model.GearResaleItem;
using GearResaleQuote = Coflnet.Sky.Api.Client.Model.GearResaleQuote;
using Coflnet.Sky.PlayerState.Tasks.Gear;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Fetches a bounded batch of matching purchase and resale quotes from SkyApi.</summary>
public sealed class GearResalePricing(ITasksApiAsync api)
{
    private const int MaxItems = 64;

    internal static (string Tag, string Filters) ItemKey(GearItem item)
        => (item.ItemTag, JsonSerializer.Serialize((item.PriceFilters ?? []).OrderBy(f => f.Key, StringComparer.Ordinal)));

    internal async Task<Dictionary<(string Tag, string Filters), (double Buy, double? Resale)>> GetQuotes(
        IEnumerable<GearItem> items, CancellationToken ct)
    {
        var quotes = new Dictionary<(string Tag, string Filters), (double Buy, double? Resale)>();
        var batch = items.Select(item => (Key: ItemKey(item), Item: item)).DistinctBy(x => x.Key).Take(MaxItems).ToList();
        if (batch.Count == 0)
            return quotes;

        ct.ThrowIfCancellationRequested();
        var request = batch.Select(x => new GearResaleItem { Tag = x.Key.Tag, Filters = x.Item.PriceFilters ?? [] }).ToList();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        List<GearResaleQuote> response;
        try
        {
            response = await api.ApiTasksGearResalePostAsync(request, 0, timeout.Token).WaitAsync(timeout.Token);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return quotes;
        }
        ct.ThrowIfCancellationRequested();
        if (response?.Count != batch.Count)
            return quotes;

        for (var i = 0; i < batch.Count; i++)
            if (response[i] is { Buy: > 0 and < long.MaxValue } quote)
                quotes.Add(batch[i].Key, (quote.Buy!.Value, quote.Resale is > 0 and < long.MaxValue ? quote.Resale : null));
        return quotes;
    }
}
