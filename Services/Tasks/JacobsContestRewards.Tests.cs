using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Jacob's contest claims at the Hub Farmhouse merged into Oak Foraging sessions, and the public Oak Foraging page
/// listed Jacob's Ticket as a drop (user report 2026-12-07). Shapes are production periods of 2026-12-06/07.
/// </summary>
public class JacobsContestRewardsTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskSessionService Sessions = new(new TaskClassifier(Registry));
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private const string Player = "00000000000000000000000000000001";

    private static readonly Dictionary<string, int> Claim = new()
    {
        ["JACOBS_TICKET"] = 12, ["ENCHANTMENT_TURBO_WHEAT_1"] = 1, ["CARNIVAL_TICKET"] = 1
    };

    private static MethodTask Task(string name) => (MethodTask)Registry.GetByName(name);

    private static Period Fragment(string location, Dictionary<string, int> items, double from, double to) => new()
    {
        PlayerUuid = Player,
        Location = location,
        Server = "test",
        StartTime = T0.AddMinutes(from),
        EndTime = T0.AddMinutes(to),
        ItemsCollected = new(items)
    };

    [Test]
    public void ClaimAtTheFarmhouse_IsNotOakForagingLoot()
    {
        var info = new ExtractedInfo();
        var fragments = new[]
        {
            Fragment("Forest", new() { ["LOG"] = 600, ["ENCHANTED_OAK_LOG"] = 2 }, 0, 4),
            Fragment("Farmhouse", Claim, 4, 5),
            Fragment("Forest", new() { ["LOG"] = 500 }, 5, 9),
            Fragment("Forest", new(), 9, 20)
        };

        var flushed = fragments.Select(f => Sessions.Accumulate(info, Player, f, null, null, f.EndTime)).Where(p => p != null).ToList();

        var oak = flushed.Should().ContainSingle(p => p.ItemsCollected.ContainsKey("LOG")).Which;
        oak.ItemsCollected.Should().ContainKey("JACOBS_TICKET", "the claim fragment classifies as no task and merges");
        var folded = TaskPeriodFolder.FilterOwnedItems(oak.ItemsCollected, Task("Oak Foraging"));
        folded.Should().ContainKey("LOG").And.ContainKey("ENCHANTED_OAK_LOG");
        folded.Keys.Should().NotContain(Claim.Keys);
    }

    [TestCase("Garden Visitors")]
    [TestCase("Carrot Farming")]
    public void GardenTasks_KeepTheirTickets(string taskName)
    {
        var folded = TaskPeriodFolder.FilterOwnedItems(new() { ["JACOBS_TICKET"] = 3, ["CARROT_ITEM"] = 500 }, Task(taskName));

        folded.Should().Contain("JACOBS_TICKET", 3);
    }

    [TestCase("Farm and Barn Crops")]
    [TestCase("Diana")]
    public void OtherHubTasks_DropTheClaim(string taskName)
    {
        var items = new Dictionary<string, int>(Claim) { ["WHEAT"] = 300 };

        TaskPeriodFolder.FilterOwnedItems(items, Task(taskName)).Keys.Should().NotContain(Claim.Keys);
    }

    // bucket 1 of the live Oak Foraging aggregate, 2026-12-07 (3.75 weighted hours)
    private static readonly Dictionary<string, double> LiveOakCounts =
        new() { ["LOG"] = 58_592, ["ENCHANTED_OAK_LOG"] = 455.5, ["JACOBS_TICKET"] = 0.52 };
    private static readonly Dictionary<string, double> OakPrices =
        new() { ["LOG"] = 3.6, ["ENCHANTED_OAK_LOG"] = 1_717, ["JACOBS_TICKET"] = 28_107 };

    [Test]
    public void PublishedOakDrops_SkipTicketsAlreadyStored()
    {
        var drops = TaskEstimator.BuildDrops(Task("Oak Foraging"), LiveOakCounts, 13_484, OakPrices);

        drops.Select(d => d.ItemTag).Should().BeEquivalentTo(["ENCHANTED_OAK_LOG", "LOG"]);
    }

    [Test]
    public void OakRate_AddsUpToItsPublishedDrops()
    {
        var agg = new BucketAggregate { WSeconds = 13_484, ItemCounts = new(LiveOakCounts) };
        var row = new TaskPlayerStatRow { WSeconds = 13_484, ItemCounts = new(LiveOakCounts) };
        var task = Task("Oak Foraging");
        var listed = TaskEstimator.BuildDrops(task, LiveOakCounts, 13_484, OakPrices).Sum(d => d.ContributionPerHour);

        TaskEstimator.RateFromAggregate(task, agg, OakPrices).Should().BeApproximately(listed, 1e-6);
        TaskEstimator.RateFromPlayerStat(task, row, OakPrices, 1).Should().BeApproximately(listed, 1e-6);
    }

    [Test]
    public void GardenVisitorRate_StillCountsTickets()
    {
        var agg = new BucketAggregate { WSeconds = 3_600, ItemCounts = new() { ["JACOBS_TICKET"] = 5 } };

        TaskEstimator.RateFromAggregate(Task("Garden Visitors"), agg, OakPrices).Should().BeApproximately(5 * 28_107, 1e-6);
    }

    [Test]
    public void PublishedGardenVisitorDrops_StillListTickets()
    {
        var drops = TaskEstimator.BuildDrops(Task("Garden Visitors"), new() { ["JACOBS_TICKET"] = 5 }, 3_600,
            new Dictionary<string, double> { ["JACOBS_TICKET"] = 28_107 });

        drops.Select(d => d.ItemTag).Should().Equal("JACOBS_TICKET");
    }
}
