using System;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Tasks;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class PaybackCalculatorTests
{
    [Test]
    public void FullPayback_IsCostOverGain_AndCalendarDaysFollowTheWeeklyHours()
    {
        var payback = PaybackCalculator.Of(1_000_000, null, 100_000, 5);

        payback.Hours.Should().Be(10);
        payback.HoursFull.Should().Be(10);
        payback.CalendarDays.Should().Be(14, "10 active hours at 5 hours a week are two weeks");
    }

    [Test]
    public void ResaleValue_ShortensOnlyTheNetPayback()
    {
        var payback = PaybackCalculator.Of(1_000_000, 400_000, 100_000, null);

        payback.Hours.Should().Be(6);
        payback.HoursFull.Should().Be(10);
        payback.CalendarDays.Should().BeNull("the weekly hours are unknown");
    }

    [Test]
    public void ResaleAboveTheCost_PaysBackAtOnce_NeverNegative()
        => PaybackCalculator.Of(1_000_000, 2_000_000, 100_000, 7).Hours.Should().Be(0);

    [TestCase(0d)]
    [TestCase(-50_000d)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void ZeroNegativeOrUnusableGain_NeverPaysBack(double gain)
        => PaybackCalculator.Of(1_000_000, null, gain, 7).Should().Be(Payback.None);

    [Test]
    public void UnknownGain_NeverPaysBack() => PaybackCalculator.Of(1_000_000, null, null, 7).Should().Be(Payback.None);

    [Test]
    public void UnknownOrNegativeCost_HasNoPayback()
    {
        PaybackCalculator.Of(null, null, 100_000, 7).Should().Be(Payback.None);
        PaybackCalculator.Of(-1, null, 100_000, 7).Should().Be(Payback.None);
    }

    [Test]
    public void FreeUpgrade_PaysBackAtOnce() => PaybackCalculator.Of(0, null, 100_000, 7).Hours.Should().Be(0);

    [Test]
    public void ActiveHoursPerWeek_IsTheSteadyStateOfTheDecayedTrackedMinutes()
    {
        // 10 h a week for many weeks with a 7 day half-life settle at 10/7 per day × 7/ln 2 days = 10/ln 2 hours of decayed time
        var minutes = 10 / Math.Log(2) * 60;

        ActiveHours.PerWeek(new TaskEstimate { PersonalTrackedMinutes = minutes }).Should().BeApproximately(10, 1e-9);
    }

    [Test]
    public void ActiveHoursPerWeek_IsUnknownWithoutTrackedTime()
    {
        ActiveHours.PerWeek(new TaskEstimate()).Should().BeNull();
        ActiveHours.PerWeek(null).Should().BeNull();
    }
}
