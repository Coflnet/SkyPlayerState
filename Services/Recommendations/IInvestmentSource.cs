using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Stage 2 plug-in point feeding the investment kinds (upgrades and unlocks). No implementation yet.</summary>
public interface IInvestmentSource
{
    Task<IReadOnlyList<InvestmentOption>> Find(RecommendationContext ctx, CancellationToken ct);
}

/// <summary>One upgrade or unlock with what it costs and what it adds.</summary>
public class InvestmentOption
{
    public string Id { get; set; }
    public string TaskName { get; set; }
    public List<RequiredItem> Items { get; set; }
    public Dictionary<string, double> StatDelta { get; set; }
    public double Cost { get; set; }
    public double? ResaleValue { get; set; }
    /// <summary>Per active hour of <see cref="TaskName"/>.</summary>
    public double? DeltaCoinsPerHour { get; set; }
    /// <summary>Turns active-hour payback into calendar time.</summary>
    public double? ActiveHoursPerWeek { get; set; }
    /// <summary>Grind time for unlocks.</summary>
    public double? HoursToAcquire { get; set; }
    public string Confidence { get; set; }
    public string Basis { get; set; }
}
