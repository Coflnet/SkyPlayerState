using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.Commands.MC;
using Coflnet.Sky.Crafts.Client.Model;

namespace Coflnet.Sky.PlayerState.Tasks;

public class KatTask : ProfitTask
{
    protected override string Where => "Pet Care";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/Kat";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Type /warp hub to get close.", OnClick = "/warp hub" },
        new() { Number = 2, Text = "Find Kat at Pet Care in the Hub and click her.", OnClick = WikiUrl },
        new() { Number = 3, Text = "Pick the pet upgrade this task suggests and buy it from the Auction House (click the button below to jump straight to it)." },
        new() { Number = 4, Text = "Give the pet and the materials to Kat and pay to start the upgrade." },
        new() { Number = 5, Text = "Wait for the upgrade to finish, then sell the upgraded pet on the Auction House." },
        new() { Number = 6, Text = "Check /cofl task again to see your real coins/hour." },
    ];

    public record FlipData(KatUpgradeResult katData, PriceSumary sumary)
    {
    }
    private const int ShortlistUpgrades = 10;
    private const int ListingsPerUpgrade = 2;

    /// <summary>
    /// The first <see cref="ShortlistUpgrades"/> distinct upgrades (item tag and base rarity) of the ranked listings, each with its best
    /// <see cref="ListingsPerUpgrade"/> listings so the next one is at hand when the first was sold.
    /// </summary>
    internal static List<KatUpgradeResult> TopUpgrades(IEnumerable<KatUpgradeResult> ranked)
        => ranked.GroupBy(k => (k.CoreData.ItemTag, k.CoreData.BaseRarity))
            .Take(ShortlistUpgrades)
            .SelectMany(g => g.Take(ListingsPerUpgrade))
            .ToList();

    public override async Task<TaskResult> Execute(TaskParams parameters)
    {
        var katData = await GetOrUpdateCache(parameters, async () =>
        {
            var all = await parameters.GetService<Crafts.Client.Api.IKatApi>().GetProfitableKatAsync();
            var ranked = all.Where(k => k.CoreData.Hours != 0).OrderByDescending(k => k.Profit / (k.CoreData.Hours + 0.1)).Skip(1);
            var top10 = TopUpgrades(ranked);
            var result = top10.Select((async i =>
            {
                try
                {
                    var sumary = parameters.CleanPrices.GetValueOrDefault($"{i.CoreData.ItemTag}_{i.CoreData.BaseRarity}_0", 0);
                    return new FlipData(i, new() { Med = Math.Max(sumary, i.PurchaseCost), Volume = 2 });
                }
                catch (Exception e)
                {
                    dev.Logger.Instance.Error(e, "getting price summary for kat flips");
                }
                return null;
            }));
            return (await Task.WhenAll(result)).ToList();
        }, 1);
        var formatProvider = parameters.Formatter;
        var expireTime = parameters.ExtractedInfo.KatStatus?.KatEnd;
        if (expireTime == null)
        {
            return new TaskResult
            {
                ProfitPerHour = 0,
                Type = TaskType.Passive, MostlyPassive = true,
                Message = "Status of kat is unknown, please open the kat menu and try again",
                Details = "The status of kat can only be read if you\n"
                         + "click on the kat npc in the skyblock hub",
                OnClick = EffectiveWarpCommand,
                Breakdown = NewGuidanceBreakdown("Pets", "formula")
            };
        }
        if (expireTime > DateTime.UtcNow)
        {
            return new TaskResult
            {
                ProfitPerHour = 0,
                Type = TaskType.Passive, MostlyPassive = true,
                Message = $"Your kat is currently busy with {parameters.ExtractedInfo.KatStatus.ItemName} for another {formatProvider.FormatTime(parameters.ExtractedInfo.KatStatus.KatEnd - DateTime.UtcNow)}.",
                Details = "Please wait until kat is done with the current task.\nWould you like to get a push notification when kat is done?",
                OnClick = EffectiveWarpCommand,
                Breakdown = NewGuidanceBreakdown("Pets", "formula")
            };
        }
        // skip top one as its usually quickly bought, add 6 minutes for getting materials and setup
        var attributeLevel = parameters.ExtractedInfo.AttributeLevel?.GetValueOrDefault("Kat's Favorite") ?? 0;
        var attributeMultiplier = 1 - (attributeLevel * 0.01f);
        var best = katData.Where(k => k != null && k.katData.CoreData.Hours > 0)
            .OrderByDescending(k => Math.Min(k.katData.Profit, k.sumary?.Med ?? k.katData.Profit) / (k.katData.CoreData.Hours * attributeMultiplier + 0.1) * k.sumary?.Volume ?? 1)
            .FirstOrDefault();
        if (best == null)
            return new TaskResult
            {
                ProfitPerHour = 0, Type = TaskType.Passive, MostlyPassive = true,
                Message = "No profitable Kat upgrades found, please try again later.",
                OnClick = EffectiveWarpCommand,
                Breakdown = NewGuidanceBreakdown("Pets", "formula")
            };
        var coreData = best.katData.CoreData;
        var profit = Math.Min(best.katData.Profit, best.sumary.Med);
        var hours = coreData.Hours * attributeMultiplier;
        var explanation = $"{McColorCodes.YELLOW}Kat's Favorite {McColorCodes.GRAY}level {attributeLevel} reduces the time to {McColorCodes.AQUA}{attributeMultiplier * 100}%"
            + $"\n{McColorCodes.GRAY}Upgrading {coreData.Name} with kat starting with {coreData.BaseRarity}, you will need:";
        if (coreData.Material != null)
            explanation += $"\n{McColorCodes.YELLOW}{coreData.Material} {McColorCodes.GRAY}x{coreData.Amount}";
        else
            explanation += $"\nno extra materials";
        if (coreData.Material2 != null)
            explanation += $"\n{McColorCodes.YELLOW}{coreData.Material2} {McColorCodes.GRAY}x{coreData.Amount2}";
        if (coreData.Material3 != null)
            explanation += $"\n{McColorCodes.YELLOW}{coreData.Material3} {McColorCodes.GRAY}x{coreData.Amount3}";
        if (coreData.Material4 != null)
            explanation += $"\n{McColorCodes.YELLOW}{coreData.Material4} {McColorCodes.GRAY}x{coreData.Amount4}";
        explanation += $"\nYou will spend {formatProvider.FormatPrice(best.katData.PurchaseCost)} to buy the auction \n{formatProvider.FormatPrice((long)best.katData.MaterialCost)} on materials "
           + $"and {formatProvider.FormatPrice((long)best.katData.UpgradeCost)} on kat"
           + $"\n{McColorCodes.YELLOW}Total time {McColorCodes.GRAY}{formatProvider.FormatTime(TimeSpan.FromHours(hours))}"
           + $"\n{McColorCodes.YELLOW}Total profit {McColorCodes.GRAY}{formatProvider.FormatPrice((long)profit)}";
        var feeAndRiskFactor = 0.97;
        return new TaskResult
        {
            ProfitPerHour = (int)(profit * feeAndRiskFactor / (hours + 0.1)),
            Type = TaskType.Passive, MostlyPassive = true,
            Message = $"Upgrade {coreData.Name} with kat starting with {coreData.BaseRarity}, click to get cheapest purchase, if its already sold try again in a minute.",
            Details = explanation,
            OnClick = $"/viewauction {best.katData.OriginAuction}",
            BuyCommand = BuyPetCommand(coreData.ItemTag, coreData.BaseRarity.ToString(), best.katData.OriginAuction),
            KatPick = ToPick(best.katData, hours, parameters, profit * feeAndRiskFactor),
            Breakdown = NewGuidanceBreakdown("Pets", "formula")
        };
    }

    /// <summary>
    /// The advisor command opening the auction of the pet: <c>/cofl op buy TAG RARITY [auctionUuid]</c>. The mod opens the
    /// given auction first and falls back to the cheapest ones. Null when tag or rarity would make the line unusable;
    /// an auction that is not a uuid is left out.
    /// </summary>
    public static string BuyPetCommand(string itemTag, string rarity, string originAuction = null)
    {
        if (!IsToken(itemTag) || !IsToken(rarity))
            return null;
        var command = $"/cofl op buy {itemTag} {rarity}";
        var auction = AuctionToken(originAuction);
        if (auction != null)
            command += " " + auction;
        return command.Length <= MaxClickLength ? command : null;
    }

    /// <summary>The auction uuid without dashes in lower case, null when it is not a 32 digit hex uuid.</summary>
    private static string AuctionToken(string auction)
    {
        var plain = auction?.Replace("-", "");
        if (plain == null || plain.Length != 32 || !plain.All(Uri.IsHexDigit))
            return null;
        return plain.ToLowerInvariant();
    }

    /// <summary>
    /// <paramref name="profit"/> is the profit the task values the upgrade with (capped by the median price, after fee and
    /// risk factor), so hover and risk check are not more optimistic than the shown value; SkyCrafts' own when not given.
    /// Each material gets its own Bazaar price (the result only has the total).
    /// </summary>
    internal static KatPick ToPick(KatUpgradeResult result, double hours, TaskParams parameters, double? profit = null)
    {
        var core = result.CoreData;
        return new KatPick
        {
            ItemTag = core.ItemTag,
            Rarity = core.BaseRarity.ToString(),
            OriginAuction = result.OriginAuction,
            PurchaseCost = result.PurchaseCost,
            MaterialCost = result.MaterialCost,
            UpgradeCost = result.UpgradeCost,
            Profit = profit ?? result.Profit,
            Hours = hours,
            Materials = new[] { (core.Material, core.Amount), (core.Material2, core.Amount2), (core.Material3, core.Amount3), (core.Material4, core.Amount4) }
                .Where(m => !string.IsNullOrEmpty(m.Item1) && m.Item2 > 0)
                .Select(m => new MaterialNeed { ItemId = m.Item1, Count = (int)m.Item2, Cost = MaterialPrice(m.Item1, parameters) * (int)m.Item2, Name = ForgeTask.NameOf(m.Item1, parameters) }).ToList()
        };
    }

    /// <summary>One unit at the Bazaar buy price, else the clean price; 0 when unknown.</summary>
    private static double MaterialPrice(string tag, TaskParams parameters)
    {
        var bazaar = parameters?.BazaarPrices?.FirstOrDefault(p => p.ProductId == tag)?.BuyPrice ?? 0;
        if (bazaar > 0)
            return bazaar;
        return parameters?.CleanPrices != null && parameters.CleanPrices.TryGetValue(tag, out var clean) ? clean : 0;
    }

    private const int MaxClickLength = 256;

    private static bool IsToken(string value) => !string.IsNullOrEmpty(value) && value.All(c => char.IsLetterOrDigit(c) || c == '_');

    public override string Description => "Buy a cheap pet on the Auction House, have Kat at Pet Care in the Hub (/warp hub) upgrade it to the next rarity for coins and materials, then sell the upgraded pet. The upgrade takes hours or days, so it is mostly passive.";
}

/// <summary>
/// Minimal price summary, mirror of the fields the mod side model exposes that kat flips use.
/// </summary>
public class PriceSumary
{
    public long Med { get; set; }
    public double Volume { get; set; }
}
