#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>Against the real samples of the production MenuSample store (Mock/greenhouse*.json, no player names in them).</summary>
public class GreenhouseParserTests
{
    private static readonly DateTime Seen = new(2026, 12, 7, 16, 0, 0, DateTimeKind.Utc);
    private static readonly GreenhouseCatalog Catalog = GreenhouseCatalog.Embedded;

    [TestCase(0, 8457)] // age 2m 18s + next stage 2h 18m 39s at stage 1
    [TestCase(2, 7334.1)] // Thunderling: 20h 01m 23s + 20m 58s over 10 stages (a stage 0 start would give 6667 s)
    public void Diagnostics_DerivesTheGrowthCycle_OfAGrowingPlant(int sample, double seconds)
    {
        var reading = new GreenhouseReading();

        GreenhouseParser.ApplyDiagnostics(reading, ComposterParserTests.Sample("greenhouseCropDiagnostics", sample), Seen).Should().BeTrue();

        reading.CycleSeconds.Should().BeApproximately(seconds, 0.01);
        (reading.SeenAt, reading.CycleSeenAt).Should().Be((Seen, Seen));
    }

    [Test]
    public void Diagnostics_ThirstyPlant_ProvesTheGreenhouseButGivesNoCycle()
    {
        var reading = new GreenhouseReading();

        GreenhouseParser.ApplyDiagnostics(reading, ComposterParserTests.Sample("greenhouseCropDiagnostics", 1), Seen).Should().BeTrue();

        reading.CycleSeconds.Should().BeNull("the Soggybud sample says Status: Thirsty, so it grows slower");
        reading.SeenAt.Should().Be(Seen);
    }

    [Test]
    public void Diagnostics_OlderViewDoesNotReplaceTheCycle()
    {
        var reading = new GreenhouseReading();
        GreenhouseParser.ApplyDiagnostics(reading, ComposterParserTests.Sample("greenhouseCropDiagnostics", 0), Seen);

        GreenhouseParser.ApplyDiagnostics(reading, ComposterParserTests.Sample("greenhouseCropDiagnostics", 2), Seen.AddMinutes(-5));

        reading.CycleSeconds.Should().BeApproximately(8457, 0.01);
    }

    [TestCase("Age: 1m 0s\nStage: 1/6\nNext Stage: 5m 0s", false, Description = "a 6 minute cycle is a misread")]
    [TestCase("Age: 1h 0m 0s\nStage: 0/6\nNext Stage: 3h 0m 0s", false, Description = "no stage to divide by")]
    [TestCase("Age: 1h 0m 0s\nStage: 1/6\nNext Stage: 9h 0m 0s", false, Description = "above the 4 h baseline")]
    [TestCase("Age: 1h 0m 0s\nStage: 1/6\nNext Stage: 3h 0m 0s", true)]
    [TestCase("Stage: 1/6", false)]
    public void Cycle_OnlyAcceptsAPlausibleValue(string lore, bool accepted)
        => (GreenhouseParser.Cycle(lore) != null).Should().Be(accepted);

    [Test]
    public void Diagnostics_WithoutAGrowthStageItem_ProvesNothing()
    {
        var reading = new GreenhouseReading();

        GreenhouseParser.ApplyDiagnostics(reading, new List<Item> { new() { ItemName = "Close" } }, Seen).Should().BeFalse();
        GreenhouseParser.ApplyDiagnostics(reading, null, Seen).Should().BeFalse();

        reading.SeenAt.Should().Be(default);
    }

    [TestCase("greenhouseAllMutations1", 0, 28)]
    [TestCase("greenhouseAllMutations1", 1, 2)] // 26 UNKNOWN ones are not counted
    [TestCase("greenhouseAllMutations1", 2, 28)]
    [TestCase("greenhouseAllMutations2", 0, 12)]
    [TestCase("greenhouseAllMutations2", 1, 3)] // Puffercloud is DISCOVERED, not analyzed
    public void AllMutations_CountsDiscoveredAndAnalyzed(string file, int sample, int known)
    {
        var reading = new GreenhouseReading();

        GreenhouseParser.ApplyMutations(reading, ComposterParserTests.Sample(file, sample), Seen, Catalog).Should().BeTrue();

        reading.KnownMutations.Should().HaveCount(known);
        reading.MutationsSeenAt.Should().Be(Seen);
    }

    [Test]
    public void AllMutations_UnknownOnesAreLeftOut_DiscoveredOnesAreIn()
    {
        var reading = new GreenhouseReading();

        GreenhouseParser.ApplyMutations(reading, ComposterParserTests.Sample("greenhouseAllMutations2", 1), Seen, Catalog);

        reading.KnownMutations.Should().Equal("PUFFERCLOUD", "THUNDERLING", "ZOMBUD");
    }

    [Test]
    public void AllMutations_TwoPagesAddUp_AndNeverShrink()
    {
        var reading = new GreenhouseReading();
        GreenhouseParser.ApplyMutations(reading, ComposterParserTests.Sample("greenhouseAllMutations1", 0), Seen, Catalog);
        GreenhouseParser.ApplyMutations(reading, ComposterParserTests.Sample("greenhouseAllMutations2", 0), Seen.AddSeconds(1), Catalog);

        reading.KnownMutations.Should().HaveCount(40);

        GreenhouseParser.ApplyMutations(reading, ComposterParserTests.Sample("greenhouseAllMutations1", 1), Seen.AddMinutes(1), Catalog);

        reading.KnownMutations.Should().HaveCount(40, "a page that shows fewer discovered mutations does not forget the others");
    }

    [Test]
    public void AllMutations_EmptyViewOrNoKnownMutation_ProvesNothing()
    {
        var reading = new GreenhouseReading();

        GreenhouseParser.ApplyMutations(reading, ComposterParserTests.Sample("greenhouseAllMutations2", 2), Seen, Catalog).Should().BeFalse();
        GreenhouseParser.ApplyMutations(reading, new List<Item>(), Seen, Catalog).Should().BeFalse();

        reading.SeenAt.Should().Be(default, "a menu without a known mutation does not prove a Greenhouse");
        reading.KnownMutations.Should().BeEmpty();
    }

    [TestCase("All Mutations", GreenhouseParser.MenuKind.AllMutations)]
    [TestCase("(1/2) All Mutations", GreenhouseParser.MenuKind.AllMutations)]
    [TestCase("(2/#) All Mutations", GreenhouseParser.MenuKind.AllMutations)]
    [TestCase("Crop Diagnostics", GreenhouseParser.MenuKind.Diagnostics)]
    [TestCase("All Mutations ➜ Preview", GreenhouseParser.MenuKind.None)]
    [TestCase("Mutation Layout Preview", GreenhouseParser.MenuKind.None)]
    public void Titles_AreClassifiedExactly(string title, GreenhouseParser.MenuKind expected)
        => GreenhouseParser.Classify(title).Should().Be(expected);

    [Test]
    public void AllMutations_MatchesByTagBeforeName()
    {
        var items = new List<Item>
        {
            new() { Tag = "DUSTGRAIN", ItemName = "§aRenamed by a resource pack", Description = "Mutation Crop\n\nANALYZED" },
            new() { Tag = null, ItemName = "Scourroot", Description = "Mutation Crop\n\nDISCOVERED" },
            new() { Tag = null, ItemName = "Choconut", Description = "Mutation Crop\n\nUNKNOWN" },
        };
        items.AddRange(Enumerable.Repeat<Item>(null, 36));
        var reading = new GreenhouseReading();

        GreenhouseParser.ApplyMutations(reading, items, Seen, Catalog).Should().BeTrue();

        reading.KnownMutations.Should().Equal("DUSTGRAIN", "SCOURROOT");
    }

    [Test]
    public void Cycle_IgnoresAnAbsurdlyLongNumber()
        => GreenhouseParser.Cycle("Age: 99999999999999999999h\nStage: 1/6\nNext Stage: 1h").Should().BeNull();
}
