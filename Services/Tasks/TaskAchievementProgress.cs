using System;
using System.Collections.Generic;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>Lifetime progress on tracking achievements, retained independently of the decaying task rates.</summary>
public class TaskAchievementProgress
{
    private const int MethodTarget = 10;
    private const int ResearchSeconds = 10 * 60 * 60;

    public string PlayerUuid { get; set; } = string.Empty;
    public HashSet<string> Methods { get; set; } = new();
    public double Seconds { get; set; }
    public DateTime LastEnd { get; set; }

    internal bool Record(DateTime start, DateTime end, IReadOnlyCollection<string> methods)
    {
        if (end <= start || methods.Count == 0)
            return false;
        Methods ??= new();
        var changed = false;
        foreach (var method in methods)
        {
            if (Methods.Count >= MethodTarget)
                break;
            changed |= Methods.Add(method);
        }
        if (Seconds >= ResearchSeconds || end <= LastEnd)
            return changed;
        // Do not add a replayed or overlapping interval a second time.
        Seconds = Math.Min(ResearchSeconds, Seconds + (end - (start > LastEnd ? start : LastEnd)).TotalSeconds);
        LastEnd = end;
        return true;
    }

    internal IReadOnlyCollection<Achievement> Unlocked()
    {
        var unlocked = new List<Achievement>();
        if (Methods?.Count >= MethodTarget)
            unlocked.Add(Achievement.Explorer);
        if (Seconds >= ResearchSeconds)
            unlocked.Add(Achievement.Researcher);
        return unlocked;
    }
}
