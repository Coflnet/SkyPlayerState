using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// <see cref="MethodTask.Execute"/> with under 5 minutes of the player's own data: the rate is
/// weight x player rate + (1 - weight) x community rate, weight = tracked time / 5 minutes.
/// </summary>
public class ShortPlayerDataBlendTests
{
    private const int CommunityPerHour = 5_000_000;

    private static Period MakePeriod(string location, long profit, TimeSpan duration, Dictionary<string, int> items)
    {
        var start = new DateTime(2025, 7, 24, 12, 0, 0);
        return new Period
        {
            PlayerUuid = "test", Server = "m1", Location = location, Profit = profit,
            StartTime = start, EndTime = start + duration, ItemsCollected = items
        };
    }

    private static TaskParams MakeParams(bool withCommunity, params Period[] periods) => new()
    {
        TestTime = new DateTime(2025, 7, 24, 12, 30, 0),
        ExtractedInfo = new ExtractedInfo(),
        Formatter = new SimpleTaskFormatProvider(),
        Cache = new ConcurrentDictionary<Type, TaskParams.CalculationCache>(),
        MaxAvailableCoins = 1_000_000_000,
        LocationProfit = periods.GroupBy(l => l.Location).ToDictionary(l => l.Key, l => l.ToArray()),
        CleanPrices = new Dictionary<string, long>(),
        BazaarPrices = [],
        Names = new Dictionary<string, string>(),
        ServerEstimates = withCommunity
            ? new() { ["Zealots (FD)"] = new TaskEstimate { CoinsPerHour = CommunityPerHour, Source = "global", Drops = [] } }
            : null
    };

    private static Period Zealots(long profit, TimeSpan duration)
        => MakePeriod("The End", profit, duration, new() { { "SUMMONING_EYE", 1 } });

    [Test]
    public async Task FortySecondsWithOneEye_StaysCloseToTheCommunityRate()
    {
        // one 600k eye in 40s is 54M/h on its own
        var result = await new ZealotsFdTask().Execute(MakeParams(true, Zealots(600_000, TimeSpan.FromSeconds(40))));

        var weight = 40.0 / 300;
        weight.Should().BeApproximately(0.13, 0.01);
        var expected = weight * 54_000_000 + (1 - weight) * CommunityPerHour;
        result.ProfitPerHour.Should().BeCloseTo((int)expected, 1);
        result.ProfitPerHour.Should().BeLessThan(54_000_000 / 4, "40 seconds and one lucky eye are no rate");
        result.Breakdown.Source.Should().Be("community_estimate", "the shown breakdown is the community one, not the player's");
        result.Message.Should().Contain("blended");
        result.Details.Should().Contain("Your tracked time");
    }

    [Test]
    public async Task TwoAndAHalfMinutes_IsTheMidpoint()
    {
        // 1M in 150s is 24M/h
        var result = await new ZealotsFdTask().Execute(MakeParams(true, Zealots(1_000_000, TimeSpan.FromSeconds(150))));

        result.ProfitPerHour.Should().BeCloseTo((24_000_000 + CommunityPerHour) / 2, 1);
    }

    [Test]
    public async Task FiveMinutesOrMore_IsThePlayerDataAlone()
    {
        foreach (var minutes in new[] { 5, 20 })
        {
            var period = Zealots(1_000_000, TimeSpan.FromMinutes(minutes));
            var withCommunity = await new ZealotsFdTask().Execute(MakeParams(true, period));
            var playerOnly = await new ZealotsFdTask().Execute(MakeParams(false, period));

            withCommunity.ProfitPerHour.Should().Be(60 / minutes * 1_000_000);
            withCommunity.ProfitPerHour.Should().Be(playerOnly.ProfitPerHour);
            withCommunity.Message.Should().Be(playerOnly.Message);
            withCommunity.Breakdown.Source.Should().Be("player_data");
            withCommunity.Breakdown.TrackedHours.Should().BeApproximately(minutes / 60.0, 1e-9);
        }
    }

    [Test]
    public async Task UnderFiveMinutesWithoutACommunityNumber_IsThePlayerDataAlone()
    {
        // no estimate and no prices: the formula has nothing to price, so there is no community number
        var result = await new ZealotsFdTask().Execute(MakeParams(false, Zealots(600_000, TimeSpan.FromSeconds(40))));

        result.ProfitPerHour.Should().Be(54_000_000);
        result.Breakdown.Source.Should().Be("player_data");
        result.Breakdown.TrackedHours.Should().BeApproximately(40.0 / 3600, 1e-9);
    }

    [Test]
    public async Task UnderFiveMinutesOfATaskWithoutAnyEstimate_IsThePlayerDataAlone()
    {
        // no FormulaDrops, no server estimate, no global average: the "No ... data tracked yet" case
        var period = MakePeriod("Crimson Isle", 100_000, TimeSpan.FromMinutes(1), new() { { "ROTTEN_FLESH", 10 } });

        var result = await new CrimsonIsleMobsTask().Execute(MakeParams(false, period));

        result.ProfitPerHour.Should().Be(6_000_000);
        result.Breakdown.Source.Should().Be("player_data");
    }
}
