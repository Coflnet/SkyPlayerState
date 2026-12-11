using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class UnlockInvestmentSourceTests
{
    private static TaskResult Locked()
    {
        var requirement = TaskRequirement.GardenLevel(5);
        requirement.Met = false;
        requirement.Deficit = 120;
        requirement.DeficitUnit = "garden xp";
        var vacuum = new PestTask().RequiredItemsForTest.Single();
        vacuum.Owned = false;
        vacuum.EstimatedPrice = vacuum.Source.ShopPrice.Value;
        return new TaskResult
        {
            Name = "Pests", ProfitPerHour = 3000, IsAccessible = false,
            Breakdown = new MethodBreakdown
            {
                RequirementsMet = false, Requirements = [requirement],
                RequiredItems = [vacuum], MissingItemsCost = vacuum.EstimatedPrice
            }
        };
    }

    private static async Task<IReadOnlyList<Recommendation>> Evaluate(TaskResult task, IConfiguration? config = null)
    {
        var source = new FakeTaskSource { All = [new TaskResult { Name = "Wheat", ProfitPerHour = 1000 }, task] };
        var ctx = RecommendationFixtures.Context(RecommendationFixtures.State(), source);
        config ??= new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Advisor:UnlockRates:garden_level"] = "60"
        }).Build();
        return await new UnlockInvestmentProvider(new UnlockInvestmentSource(config)).Evaluate(ctx, CancellationToken.None);
    }

    [Test]
    public async Task ComparesWithBestAvailableIncomeAndSeparatesTimeFromCash()
    {
        var item = (await Evaluate(Locked())).Single();
        item.Value.UpfrontCost.Should().Be(5000);
        item.Value.ActiveMinutes.Should().Be(120);
        item.Value.CoinsPerHour.Should().Be(2000);
        item.Value.PaybackHours.Should().Be(3.5); // (5000 + 2 * 1000) / (3000 - 1000)
        item.Steps.First().Text.Should().Contain("Garden level 5").And.Contain("120 garden xp");
        var gearStep = item.Steps.Last();
        gearStep.Text.Should().Contain("Pesthunter Phillip").And.Contain("5,000");
        gearStep.OnClick.Should().Be("/warp garden");
        gearStep.Purchase.Should().BeNull();
    }

    [Test]
    public async Task AGrindWithNoPurchaseStillHasPayback()
    {
        var task = Locked();
        task.Breakdown.RequiredItems.Clear();
        var item = (await Evaluate(task)).Single();
        item.Value.UpfrontCost.Should().Be(0);
        item.Value.PaybackHours.Should().Be(1);
        item.Summary.Should().NotContain("already have");
        var instant = new Recommendation { Value = new() { UpfrontCost = 0, CoinsPerHour = 1 } };
        RecommendationPlanBuilder.SortInvestments([item, instant]).First().Should().BeSameAs(instant);
    }

    [Test]
    public async Task SkillAndCollectionRatesUseTheirOwnKeysAndReloadOnTheNextPlan()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Advisor:UnlockRates:skill_level:combat"] = "500",
            ["Advisor:UnlockRates:collection_tier:WHEAT"] = "100"
        }).Build();
        var task = Locked();
        var skill = TaskRequirement.Skill("combat", 12);
        var collection = TaskRequirement.CollectionTier("WHEAT", 2, 200);
        skill.Met = collection.Met = false;
        skill.Deficit = 1000;
        skill.DeficitUnit = "skill xp";
        collection.Deficit = 100;
        collection.DeficitUnit = "items";
        task.Breakdown.Requirements = [skill, collection];
        (await Evaluate(task, config)).Single().Value.ActiveMinutes.Should().Be(180);
        config["Advisor:UnlockRates:collection_tier:WHEAT"] = "50";
        (await Evaluate(task, config)).Single().Value.ActiveMinutes.Should().Be(240);
    }

    [TestCase("unknown requirement"), TestCase("unknown rate"), TestCase("unknown ownership"), TestCase("unpriced gear")]
    [TestCase("unpriced source"), TestCase("other gate"), TestCase("no gain"), TestCase("passive")]
    public async Task OmitsAnUnlockThatCannotBeValued(string reason)
    {
        var task = Locked();
        switch (reason)
        {
            case "unknown requirement": task.Breakdown.Requirements.Add(TaskRequirement.Skill("combat", 12)); break;
            case "unknown rate": task.Breakdown.Requirements[0].Kind = RequirementKinds.CollectionTier; break;
            case "unknown ownership": task.Breakdown.RequiredItems[0].Owned = null; break;
            case "unpriced gear": task.Breakdown.RequiredItems[0].EstimatedPrice = 0; break;
            case "unpriced source": task.Breakdown.RequiredItems[0].Source.ShopPrice = null; break;
            case "other gate": task.BlockedBeforeRequirements = true; break;
            case "no gain": task.ProfitPerHour = 1000; break;
            case "passive": task.MostlyPassive = true; break;
        }
        (await Evaluate(task)).Should().BeEmpty();
    }
}
