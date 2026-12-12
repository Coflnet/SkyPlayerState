using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Reads the "Composter" and "Composter Upgrades" menus (real samples: <c>Mock/composter.json</c>, <c>Mock/composterUpgrades.json</c>).
/// Besides the stored amounts, their caps, the cost of one compost and the upgrade levels, the "Collect Compost" item
/// shows "Compost Available: 7" and, while the composter runs, "Next Compost: 00:10:00" (HH:MM:SS countdown, real sample
/// of the menu store 2026-12-07); the advisor derives the rest (see <c>ComposterOutlook</c>).
/// </summary>
public static class ComposterParser
{
    public const string MenuTitle = "Composter", UpgradesTitle = "Composter Upgrades";

    private static readonly Regex Meter = new(@"([\d.,]+[kKmMbB]?)\s*/\s*([\d.,]+[kKmMbB]?)", RegexOptions.Compiled);
    private static readonly Regex MustHave = new(@"must have\s+([\d,]+)", RegexOptions.Compiled);
    private static readonly Regex CompostAvailable = new(@"Compost Available:\s*([\d.,]+[kKmMbB]?)", RegexOptions.Compiled);
    private static readonly Regex NextCompost = new(@"Next Compost:\s*(\d{1,3}):(\d{2}):(\d{2})", RegexOptions.Compiled);
    private static readonly Regex SpeedLine = new(@"speed by\s+(\d+)%", RegexOptions.Compiled);
    private static readonly Regex MultiDropLine = new(@"(\d+)%\s+chance", RegexOptions.Compiled);
    private static readonly Regex FuelCapLine = new(@"hold to\s+([\d.,]+[kKmMbB]?)", RegexOptions.Compiled);
    private static readonly Regex MatterCapLine = new(@"stored to\s+([\d.,]+[kKmMbB]?)", RegexOptions.Compiled);
    private static readonly Regex CostReductionLine = new(@"compost by\s+(\d+)%", RegexOptions.Compiled);

    /// <summary>
    /// Applies the main menu to <paramref name="target"/>. False (nothing changed) when the amounts of both meters are
    /// not readable; the other lines are optional.
    /// </summary>
    public static bool ApplyMenu(Composter target, IReadOnlyList<Item> items, DateTime seenAt)
    {
        var matter = ReadMeter(Find(items, "Crop Meter"));
        var fuel = ReadMeter(Find(items, "Fuel Meter"));
        if (matter == null || fuel == null)
            return false;
        target.MatterStored = ToInt(matter.Value.Stored);
        if (target.UpgradesSeenAt == default)
            ApplyCaps(target, matter.Value.Cap, fuel.Value.Cap);
        target.FuelStored = ToInt(fuel.Value.Stored);
        target.MatterPerCompost = ReadCost(Find(items, "Crop Meter"), target.MatterPerCompost);
        target.FuelPerCompost = ReadCost(Find(items, "Fuel Meter"), target.FuelPerCompost);
        var collect = Find(items, "Collect Compost");
        target.LastCompostToClaim = ReadCompostWaiting(collect);
        target.NextCompostAt = ReadNextCompost(collect, seenAt);
        target.SeenAt = seenAt;
        return true;
    }

    /// <summary>
    /// The meters only fill the caps while the upgrades menu was never read: once it was, it is the only writer, so an
    /// older upgrades view can not revert caps a newer main view wrote.
    /// </summary>
    private static void ApplyCaps(Composter target, double matterCap, double fuelCap)
    {
        target.MatterCap = ToInt(matterCap);
        target.FuelCap = ToInt(fuelCap);
    }

    /// <summary>
    /// Applies the upgrade levels to <paramref name="target"/>, each only when its line is readable. False when none was.
    /// <see cref="Composter.UpgradesSeenAt"/> is only set when the speed line was read: the run time depends on it, and
    /// a missing speed must not count as speed 0.
    /// </summary>
    public static bool ApplyUpgrades(Composter target, IReadOnlyList<Item> items, DateTime seenAt)
    {
        var found = 0;
        var speedRead = Read(items, "Composter Speed", SpeedLine, v => target.SpeedPercentIncrease = ToInt(v));
        found += speedRead;
        found += Read(items, "Multi Drop", MultiDropLine, v => target.MultiDropChance = ToInt(v));
        found += Read(items, "Fuel Cap", FuelCapLine, v => target.FuelCap = ToInt(v));
        found += Read(items, "Organic Matter Cap", MatterCapLine, v => target.MatterCap = ToInt(v));
        found += Read(items, "Cost Reduction", CostReductionLine, v => target.CostReductionPercent = ToInt(v));
        if (found == 0)
            return false;
        if (speedRead > 0)
            target.UpgradesSeenAt = seenAt;
        return true;
    }

    /// <summary>"925.8", "154,600", "250k", "1.5M" as a number; null when it is none.</summary>
    public static double? ParseAmount(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var cleaned = text.Trim().Replace(",", "");
        if (cleaned.Length == 0)
            return null;
        var multiplier = cleaned[^1] switch { 'k' or 'K' => 1e3, 'm' or 'M' => 1e6, 'b' or 'B' => 1e9, _ => 1 };
        if (multiplier != 1)
            cleaned = cleaned[..^1];
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value * multiplier : null;
    }

    private static int Read(IReadOnlyList<Item> items, string namePrefix, Regex line, Action<double> apply)
    {
        var lore = Strip(items?.FirstOrDefault(i => Strip(i?.ItemName).StartsWith(namePrefix, StringComparison.Ordinal))?.Description);
        var match = line.Match(lore);
        if (!match.Success || ParseAmount(match.Groups[1].Value) is not { } value)
            return 0;
        apply(value);
        return 1;
    }

    private static Item Find(IReadOnlyList<Item> items, string name)
        => items?.FirstOrDefault(i => Strip(i?.ItemName) == name);

    private static (double Stored, double Cap)? ReadMeter(Item item)
    {
        var match = Meter.Match(Strip(item?.Description));
        if (!match.Success)
            return null;
        var stored = ParseAmount(match.Groups[1].Value);
        var cap = ParseAmount(match.Groups[2].Value);
        return stored == null || cap == null ? null : (stored.Value, cap.Value);
    }

    /// <summary>The "must have 3,920 organic matter stored" amount, <paramref name="previous"/> when the line is missing.</summary>
    private static int ReadCost(Item meter, int previous)
    {
        var match = MustHave.Match(Strip(meter?.Description));
        return match.Success && ParseAmount(match.Groups[1].Value) is { } cost ? ToInt(cost) : previous;
    }

    private static int ReadCompostWaiting(Item item)
    {
        var match = CompostAvailable.Match(Strip(item?.Description));
        return match.Success && ParseAmount(match.Groups[1].Value) is { } waiting ? ToInt(waiting) : 0;
    }

    /// <summary>
    /// When the next compost is done: the read time plus the countdown, so a clock that differs from the game's only
    /// shifts it with <paramref name="seenAt"/> (which is the capped base time). Default when the line is missing (not running).
    /// </summary>
    internal static DateTime ReadNextCompost(Item item, DateTime seenAt)
    {
        var match = NextCompost.Match(Strip(item?.Description));
        if (!match.Success)
            return default;
        var countdown = new TimeSpan(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
        return seenAt + countdown;
    }

    private static int ToInt(double value) => (int)Math.Clamp(Math.Floor(value), 0, int.MaxValue);

    private static string Strip(string text) => string.IsNullOrEmpty(text) ? "" : MenuTitleNormalizer.StripColors(text);
}
