using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.Crafts.Client.Model;

namespace Coflnet.Sky.PlayerState.Tasks;

public class ForgeTask : ProfitTask
{
    protected override string Where => "The Great Forge";
    protected override string WarpCommand => "/warp forge";
    protected override string WikiUrl => "https://hypixelskyblock.minecraft.wiki/w/The_Forge";
    protected override List<TaskStep> Steps =>
    [
        new() { Number = 1, Text = "Type /warp forge to get close.", OnClick = "/warp forge" },
        new() { Number = 2, Text = "Open the Forge and start crafting the item this task suggests." },
        new() { Number = 3, Text = "Wait for it to finish (some crafts take minutes, others take hours or days)." },
        new() { Number = 4, Text = "Come back and collect it, then sell it on the Bazaar or Auction House." },
        new() { Number = 5, Text = "Check /cofl task again to see your real coins/hour." },
    ];

    public override async Task<TaskResult> Execute(TaskParams parameters)
    {
        var forgeStatus = parameters.ExtractedInfo.ForgeItems;
        if (forgeStatus == null || forgeStatus.Count == 0)
        {
            return new TaskResult
            {
                ProfitPerHour = 0,
                Type = TaskType.Passive, MostlyPassive = true,
                Message = "The status of forge is unknown, if you have unlocked it, please open the forge menu and try again",
                OnClick = WarpCommand,
                Breakdown = NewGuidanceBreakdown("Forge", "formula")
            };
        }
        if (forgeStatus.All(f => f != null && f.Tag != null && f.ForgeEnd > DateTime.UtcNow))
        {
            var forgeEnd = forgeStatus.Min(f => f.ForgeEnd);
            return new TaskResult
            {
                ProfitPerHour = 0,
                Type = TaskType.Passive, MostlyPassive = true,
                Message = $"You have an active forge task, the next will be finished in {parameters.Formatter.FormatTime(forgeEnd - DateTime.UtcNow)}.",
                OnClick = WarpCommand,
                Breakdown = NewGuidanceBreakdown("Forge", "formula")
            };
        }

        var flips = await parameters.GetService<IForgeFlipService>().GetForgeFlips(parameters);
        var ranked = flips
            .Where(f => f.CraftData.CraftCost < 20_000_000_000 && f.ProfitPerHour > 0)
            .OrderByDescending(f => f.ProfitPerHour)
            .ToList();
        var best = ranked.FirstOrDefault();

        if (best == null)
        {
            return new TaskResult
            {
                ProfitPerHour = 0,
                Type = TaskType.Passive, MostlyPassive = true,
                Message = "No profitable forge flips found, please try again later.",
                OnClick = WarpCommand,
                Breakdown = NewGuidanceBreakdown("Forge", "formula")
            };
        }

        // the hourly profit includes forging the ingredients, so the shown time has to as well
        var duration = best.Duration + best.CraftData.Ingredients.Sum(i => i.ForgeDuration);
        return new TaskResult
        {
            ProfitPerHour = (int)best.ProfitPerHour,
            Type = TaskType.Passive, MostlyPassive = true,
            Message = $"Forge {best.CraftData.ItemName}, takes {parameters.Formatter.FormatTime(TimeSpan.FromSeconds(duration))}",
            Details = $"Ingredients required:\n" +
                      string.Join("\n", best.CraftData.Ingredients.Select(i => $"{LabelOf(i.ItemId, parameters)} x{i.Count} ({parameters.Formatter.FormatPrice(i.BuyOrderCost)})"))
                      + $"\nClick to warp to forge",
            OnClick = WarpCommand,
            ForgePicks = ranked.Take(MaxPicks).Select(f => ToPick(f, parameters)).ToList(),
            Breakdown = BreakdownWithIngredients(best, parameters)
        };
    }

    /// <summary>The guidance with a step per ingredient in front, most expensive first because the task list only shows the first steps.</summary>
    private MethodBreakdown BreakdownWithIngredients(ForgeFlip flip, TaskParams parameters)
    {
        var breakdown = NewGuidanceBreakdown("Forge", "formula");
        var ingredients = flip.CraftData.Ingredients.Where(i => i.ItemId != "SKYBLOCK_COIN").OrderByDescending(i => i.BuyOrderCost).ToList();
        // SkyModCommands makes a step clickable to buy the required item it names
        breakdown.RequiredItems = ingredients.Select(i => new RequiredItem
        {
            ItemTag = i.ItemId,
            Name = LabelOf(i.ItemId, parameters),
            Reason = $"{i.Count}x",
            EstimatedPrice = (long)i.BuyOrderCost
        }).ToList();
        breakdown.Steps = ingredients.Select(i => IngredientStep(i, parameters)).Concat(breakdown.Steps).ToList();
        for (var i = 0; i < breakdown.Steps.Count; i++)
            breakdown.Steps[i].Number = i + 1;
        return breakdown;
    }

    private static TaskStep IngredientStep(Ingredient ingredient, TaskParams parameters)
    {
        var item = $"{ingredient.Count}x {LabelOf(ingredient.ItemId, parameters)}";
        if (ingredient.Type != "craft")
            return new() { Text = $"Buy {item}" };
        var materials = $"{parameters.Formatter.FormatPrice(ingredient.Cost)} of materials";
        if (ingredient.ForgeDuration <= 0)
            return new() { Text = $"Craft {item} first ({materials}) or buy it" };
        var time = parameters.Formatter.FormatTime(TimeSpan.FromSeconds(ingredient.ForgeDuration));
        return new() { Text = $"Forge {item} first ({time}, {materials}) or buy it" };
    }

    /// <summary>Enough alternatives to fill every slot of a player (up to 7) with items of a limited market.</summary>
    private const int MaxPicks = 8;

    internal static ForgePick ToPick(ForgeFlip flip, TaskParams parameters) => new()
    {
        ItemId = flip.CraftData.ItemId,
        ItemName = flip.CraftData.ItemName,
        DurationSeconds = (int)flip.Duration,
        ProfitPerHour = flip.ProfitPerHour,
        RequiredHotMLevel = flip.RequiredHotMLevel,
        ProfitPerCraft = ForgeFlipProfit.PerCraft(flip),
        VolumePerDay = Convert.ToDouble(flip.CraftData.Volume),
        CraftCost = flip.CraftData.CraftCost,
        SellPrice = flip.CraftData.SellPrice,
        MedianPrice = flip.CraftData.Median,
        SellsOn = SoldOn(flip.CraftData.ItemId, parameters),
        Ingredients = (flip.CraftData.Ingredients ?? [])
            .Where(i => !string.IsNullOrEmpty(i.ItemId))
            .Select(i => new MaterialNeed { ItemId = i.ItemId, Count = (int)i.Count, Type = i.Type, Cost = i.Cost, Name = NameOf(i.ItemId, parameters) }).ToList()
    };

    private static string SoldOn(string itemId, TaskParams parameters)
        => parameters?.BazaarPrices?.Any(p => p.ProductId == itemId) == true ? "bazaar" : "auction";

    /// <summary>The items-names api name of a tag, null without one.</summary>
    internal static string NameOf(string tag, TaskParams parameters)
        => parameters?.Names != null && tag != null && parameters.Names.TryGetValue(tag, out var name) && !string.IsNullOrWhiteSpace(name) ? name : null;

    private static string LabelOf(string tag, TaskParams parameters) => NameOf(tag, parameters) ?? TaskItemNames.Readable(tag);

    public override string Description => "Forge the most profitable item in the Forge of the Dwarven Mines (/warp forge, needs Heart of the Mountain 2) and sell it on the Bazaar or Auction House. Crafts run for minutes to days, so it is mostly passive.";
}
