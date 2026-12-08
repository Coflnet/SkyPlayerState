using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Blaze Slayer's formula seed against what players collect since Hypixel 0.27.3 (2026-11-17), where Magic Find adds
/// whole extra sets of 100% drops: thousands of Derelict Ashe an hour, not the 60 of the 2026-09 seed.
/// </summary>
public class BlazeSlayerRateTests
{
    /// <summary>
    /// One five minute Smoldering Tomb period each of 12 players, from the production profit summaries of 2026-12-06..08
    /// (seconds between two summaries, then the Derelict Ashe, Blaze Rods and Blaze Ashes booked in the second).
    /// </summary>
    private static readonly (int Seconds, int Ashe, int Rods, int BlazeAshes)[] CapturedPeriods =
    [
        (301, 982, -136, 1), (308, 449, 32, 4), (331, 5, 56, 0), (277, 1180, 1104, 4),
        (250, 793, 16, 2), (326, 1033, -56, 9), (309, 1108, -112, 4), (282, 1272, 104, 4),
        (307, 1432, 2952, 10), (302, 244, 736, 3), (306, 691, -24, 11), (292, 288, 64, 0),
    ];

    private static readonly Dictionary<string, double> Prices = new()
    {
        ["DERELICT_ASHE"] = 1_659.1, ["BLAZE_ROD"] = 8.7, ["BLAZE_ASHES"] = 300,
    };

    [SetUp]
    public void FormulaPriorAgreementOn() => ScheduledChanges.SetNowForTest(ScheduledChanges.FormulaPriorAgreementFrom);

    [TearDown]
    public void RestoreClock() => ScheduledChanges.SetNowForTest(null);

    [Test]
    public void FormulaAsheRate_IsWithinTwiceTheCapturedRate()
    {
        var captured = CapturedPeriods.Sum(p => p.Ashe) / CapturedHours();

        var formula = new BlazeSlayerTask().FormulaDropsForTest.Single(d => d.ItemTag == "DERELICT_ASHE").RatePerHour;

        (formula / captured).Should().BeInRange(0.5, 2, "the seed is the cold start prior and the drop list without data");
    }

    [Test]
    public void AnHourOfCapturedPeriods_IsNotShrunkTowardAStaleSeed()
    {
        var task = new BlazeSlayerTask();
        var aggregate = CapturedAggregate();
        var hours = aggregate.WSeconds / 3600.0;
        var measured = TaskEstimator.RateFromAggregate(task, aggregate, Prices);

        var shrunk = TaskEstimator.ShrinkTowardFormula(hours, measured, TaskEstimator.FormulaRate(task, Prices), true);

        // the 60 Ashe/h seed halved it: 2 pseudo-hours fading over the first 2 hours of data, at ~1% of the measured rate
        shrunk.Should().BeGreaterThan(0.75 * measured);
    }

    private static double CapturedHours() => CapturedPeriods.Sum(p => p.Seconds) / 3600.0;

    private static BucketAggregate CapturedAggregate() => new()
    {
        TaskName = "Blaze Slayer",
        WSeconds = CapturedPeriods.Sum(p => p.Seconds),
        WPeriods = CapturedPeriods.Length,
        Contributors = Enumerable.Range(0, CapturedPeriods.Length).Select(i => $"player{i}").ToHashSet(),
        ItemCounts = new()
        {
            ["DERELICT_ASHE"] = CapturedPeriods.Sum(p => p.Ashe),
            ["BLAZE_ROD"] = CapturedPeriods.Sum(p => p.Rods),
            ["BLAZE_ASHES"] = CapturedPeriods.Sum(p => p.BlazeAshes),
        },
    };
}
