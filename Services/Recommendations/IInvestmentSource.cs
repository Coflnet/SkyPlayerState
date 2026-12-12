using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Stage 2 plug-in point feeding the investment kinds (upgrades and unlocks). Implementations: <see cref="GearSetupInvestmentSource"/>
/// (stat model, <c>upgrade_stat</c>) and <see cref="ModifierInvestmentSource"/> (measured effects, <c>upgrade_modifier</c>); their
/// providers turn options into recommendations with <see cref="InvestmentRecommendations"/> and <see cref="PaybackCalculator"/>.
/// </summary>
public interface IInvestmentSource
{
    Task<IReadOnlyList<InvestmentOption>> Find(RecommendationContext ctx, CancellationToken ct);
}

/// <summary>One upgrade or unlock with what it costs and what it adds.</summary>
public class InvestmentOption
{
    /// <summary>Stable and prefixed with the kind that shows it, like <see cref="Recommendation.Id"/>.</summary>
    public string Id { get; set; }
    public string TaskName { get; set; }
    /// <summary>Plain text, no colour codes.</summary>
    public string Title { get; set; }
    /// <summary>What the gain is based on; the payback sentence is added by <see cref="InvestmentRecommendations"/>.</summary>
    public string Summary { get; set; }
    /// <summary>What to buy (the items the player does not have); empty for advice without a purchase (a speed breakpoint).</summary>
    public List<RequiredItem> Items { get; set; }
    public Dictionary<string, double> StatDelta { get; set; }
    /// <summary>Coins for <see cref="Items"/> at current prices; null when unknown (an unpriced item); null with no <see cref="Items"/> is nothing to buy, shown as upfront cost 0.</summary>
    public double? Cost { get; set; }
    public double? ResaleValue { get; set; }
    /// <summary>Per active hour of <see cref="TaskName"/>.</summary>
    public double? DeltaCoinsPerHour { get; set; }
    /// <summary>Turns active-hour payback into calendar time.</summary>
    public double? ActiveHoursPerWeek { get; set; }
    /// <summary>Grind time for unlocks.</summary>
    public double? HoursToAcquire { get; set; }
    /// <summary>Income foregone while meeting the unlock requirements. Separate from coins the player must spend.</summary>
    public double OpportunityCost { get; set; }
    public List<GuideStep>? UnlockSteps { get; set; }
    public string Confidence { get; set; }
    public string Basis { get; set; }
    /// <summary>When the player data the option is based on was read (stats, gear); null when undated.</summary>
    public DateTime? DataSeenAt { get; set; }
}
