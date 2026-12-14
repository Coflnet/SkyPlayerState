using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Services.Gear;
using Coflnet.Sky.PlayerState.Tasks.Gear;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>The smallest increase of the speed stat that lowers the ticks per block (mining is a step function).</summary>
public readonly record struct SpeedBreakpoint(string Stat, double Current, double Target, int TicksNow, int TicksThen)
{
    public double Increase => Target - Current;
}

/// <summary>
/// One task's mechanistic rate model evaluated at arbitrary stats (plan "Stage 2 model", decision 4: no gear score curve). The
/// player's own rate is assumed to be earned at their current stats, so a stat change is worth
/// <c>personalRate × (RawMultiplier(shares, Factors(after), Factors(current)) − 1)</c> with the profile's stat caps applied to
/// both sides (<see cref="GearSetupEstimator.RawMultiplier"/>, the models in <see cref="GearRateModels"/>). Only the stat driven
/// kinds (fortune, mining, fishing) are modelled: runTime, tierUnlock and fixed do not depend on stats.
/// </summary>
public sealed class StatUpgradeModel
{
    private static readonly GearSetup NoSetup = new();
    private readonly IGearRateModel model;

    private StatUpgradeModel(ResolvedGearProfile profile, IGearRateModel model, RevenueShares shares)
    {
        Profile = profile;
        this.model = model;
        Shares = shares;
    }

    public ResolvedGearProfile Profile { get; }
    public RevenueShares Shares { get; }
    public string Kind => model.Kind;

    /// <summary>Null for model kinds that do not depend on stats.</summary>
    public static StatUpgradeModel? For(ResolvedGearProfile profile, RevenueShares shares)
    {
        var kind = GearModelKinds.Normalize(profile.Model.Kind);
        if (kind is not (GearModelKinds.Fortune or GearModelKinds.Mining or GearModelKinds.Fishing))
            return null;
        return new StatUpgradeModel(profile, GearRateModels.Create(profile.Model), shares);
    }

    /// <summary>Stats without which the model says nothing (the speed of mining, the fortune of farming, both fishing stats).</summary>
    public IReadOnlyList<string> PrimaryStats => Kind switch
    {
        GearModelKinds.Mining => Names("speedStat"),
        GearModelKinds.Fortune => Names("fortuneStat"),
        _ => Names("fishingSpeedStat", "seaCreatureChanceStat")
    };

    /// <summary>Every stat the model reads.</summary>
    public IReadOnlyList<string> ModelStats
    {
        get
        {
            var names = PrimaryStats.Concat(Names("fortuneStat", "spreadStat", "pristineStat", "chanceStat", "rareChanceStat", "rareStat"));
            if (Kind == GearModelKinds.Mining)
                names = names.Concat(MiningRateModel.FortuneStats(Profile.Model));
            if (CropStat is { } crop)
                names = names.Append(crop);
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    private List<string> Names(params string[] parameters)
        => parameters.Select(p => Profile.Model.GetString(p)).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).ToList();

    /// <summary>The share weighted rate ratio of <paramref name="after"/> over <paramref name="current"/>, both stat capped.</summary>
    public double Multiplier(IReadOnlyDictionary<string, double> current, IReadOnlyDictionary<string, double> after)
        => GearSetupEstimator.RawMultiplier(Shares, Factors(after), Factors(current));

    /// <summary>Coins per active hour gained (negative: lost) by going from <paramref name="current"/> to <paramref name="after"/>.</summary>
    public double Gain(double personalRate, IReadOnlyDictionary<string, double> current, IReadOnlyDictionary<string, double> after)
        => personalRate * (Multiplier(current, after) - 1);

    internal string? CropStat => Kind == GearModelKinds.Fortune ? FarmingCrops.ForTask(Profile.Binding.Task)?.FortuneStat : null;

    private RateFactors Factors(IReadOnlyDictionary<string, double> stats)
    {
        var capped = GearSetupEstimator.CapStats(new(stats, StringComparer.OrdinalIgnoreCase), Profile.Profile.StatCaps);
        // The tab and menu expose separate stats (Services/Gear/GearListeners.Tests.cs:41,132-136).
        // Each point contributes equally to this crop's yield. https://hypixelskyblock.minecraft.wiki/w/Crop_Fortune#Mechanics
        if (CropStat is { } crop && capped.TryGetValue(crop, out var bonus) && Profile.Model.GetString("fortuneStat") is { } fortune)
            capped[fortune] = capped.GetValueOrDefault(fortune) + bonus;
        return model.Factors(capped, NoSetup);
    }

    /// <summary>
    /// Mining only: the next integer speed that breaks a block in fewer ticks (or instamines), null when there is none (already
    /// instamining, or at the tick floor without an instamine threshold) or for other kinds. Any increase below it is worth
    /// exactly nothing.
    /// </summary>
    public SpeedBreakpoint? NextSpeedBreakpoint(IReadOnlyDictionary<string, double> current)
    {
        if (model is not MiningRateModel mining || Names("speedStat").FirstOrDefault() is not { } stat)
            return null;
        if (!current.TryGetValue(stat, out var speed) || !double.IsFinite(speed) || speed < 0)
            return null;
        var cap = CapOf(stat);
        var capped = Math.Min(speed, cap);
        var ticks = mining.TicksPerBlock(capped);
        var target = LowestSpeedBelow(mining, ticks, Math.Floor(capped) + 1);
        if (target == null || target > cap)
            return null;
        return new SpeedBreakpoint(stat, speed, target.Value, ticks, mining.TicksPerBlock(target.Value));
    }

    /// <summary>The profile's cap of one stat (case-insensitive like <see cref="GearSetupEstimator.CapStats"/>), infinite without one.</summary>
    private double CapOf(string stat)
    {
        var caps = Profile.Profile.StatCaps;
        if (caps == null)
            return double.PositiveInfinity;
        foreach (var (name, value) in caps)
            if (string.Equals(name, stat, StringComparison.OrdinalIgnoreCase))
                return value;
        return double.PositiveInfinity;
    }

    /// <summary>Binary search for the lowest integer speed from <paramref name="from"/> with fewer ticks than <paramref name="ticks"/>.</summary>
    private double? LowestSpeedBelow(MiningRateModel mining, int ticks, double from)
    {
        var high = SearchCeiling(from);
        if (ticks <= 1 || mining.TicksPerBlock(high) >= ticks)
            return null;
        var low = from;
        while (low < high)
        {
            var middle = Math.Floor((low + high) / 2);
            if (mining.TicksPerBlock(middle) < ticks)
                high = middle;
            else
                low = middle + 1;
        }
        return low;
    }

    /// <summary>A speed past the instamine threshold and past one tick at the block's strength: above it ticks cannot drop any more.</summary>
    private double SearchCeiling(double from)
    {
        var strength = Profile.Model.GetDouble("blockStrength", 0);
        var instamine = (Profile.Model.GetDouble("instamineFactor") ?? 0) * strength;
        var oneTick = Profile.Model.GetDouble("breakTickFactor", 30) * strength * 2;
        return Math.Floor(Math.Max(from, Math.Max(instamine, oneTick))) + 1;
    }
}
