using System;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using System.Collections.Generic;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Listens for chat messages that indicate coin transactions and updates counters
/// </summary>
public class CoinCounterListener : UpdateListener
{
    private readonly ICoinCounterService coinCounterService;
    private readonly CoinCounterParser parser;

    public CoinCounterListener(ICoinCounterService coinCounterService)
    {
        this.coinCounterService = coinCounterService;
        this.parser = new CoinCounterParser();
    }

    public override async Task Process(UpdateArgs args)
    {
        if (args.msg.ChatBatch is not { } lines)
            return;
        // A single chat upload can contain many sales for the same counter.
        Dictionary<CoinCounterType, long>? totals = null;
        foreach (var line in lines)
        {
            if (!parser.TryParse(line, out var type, out var amount) || !type.HasValue)
                continue;
            totals ??= new();
            totals[type.Value] = unchecked(totals.GetValueOrDefault(type.Value) + amount);
        }
        if (totals == null)
            return;
        foreach (var (type, amount) in totals)
            await coinCounterService.IncrementCounter(args.msg.PlayerId, args.msg.ReceivedAt, type, amount);
    }
}
