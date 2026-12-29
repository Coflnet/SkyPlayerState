using System;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class TaskAchievementProgressTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public void ExplorerCountsDistinctMethodsAndCapsProgress()
    {
        var progress = new TaskAchievementProgress();
        var nine = Enumerable.Range(1, 9).Select(i => "Method " + i).ToArray();
        progress.Record(Start, Start.AddMinutes(10), nine);
        progress.Record(Start.AddMinutes(10), Start.AddMinutes(20), nine);
        Assert.That(progress.Unlocked(), Does.Not.Contain(Achievement.Explorer));
        progress.Record(Start.AddMinutes(20), Start.AddMinutes(30), new[] { "Method 10", "Method 11" });
        Assert.That(progress.Methods.Count, Is.EqualTo(10));
        Assert.That(progress.Unlocked(), Does.Contain(Achievement.Explorer));
    }

    [Test]
    public void ResearcherCountsRealIntervalsOnceAndCapsProgress()
    {
        var progress = new TaskAchievementProgress();
        progress.Record(Start, Start.AddHours(5), new[] { "A", "B" });
        progress.Record(Start, Start.AddHours(5), new[] { "A" });
        progress.Record(Start.AddHours(4), Start.AddHours(9), new[] { "C" });
        Assert.That(progress.Seconds, Is.EqualTo(9 * 3600));
        Assert.That(progress.Unlocked(), Does.Not.Contain(Achievement.Researcher));
        progress.Record(Start.AddHours(12), Start.AddHours(13), new[] { "A" });
        Assert.That(progress.Unlocked(), Does.Contain(Achievement.Researcher));
        progress.Record(Start.AddHours(13), Start.AddHours(20), new[] { "A" });
        Assert.That(progress.Seconds, Is.EqualTo(36_000));
    }
}
