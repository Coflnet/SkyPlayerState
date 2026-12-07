using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.InvestmentFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>Measured effects as the hourly derivation hands them out.</summary>
internal sealed class FakeMeasuredEffects(params GearModifierEffect[] effects) : IMeasuredGearEffects
{
    public IReadOnlyList<GearModifierEffect> For(string taskName) => taskName == CoalMining ? effects : [];
}

public class ModifierInvestmentSourceTests
{
    private const double Rate = 1_000_000;
    private static readonly string Old = string.Join(",", OldArmor);
    private static readonly string New = string.Join(",", NewArmor);

    private static readonly Dictionary<string, long> Prices = new[] { "H1", "C1", "L1", "B1", "H2", "C2", "L2", "B2" }
        .ToDictionary(t => t, _ => 1_000_000L);

    private static GearModifierEffect ArmorSwap(string from, string to, double ratio, int players = 12, bool rounded = false) => new()
    {
        Changes = [new GearKeyChange { Component = "armor", From = from, To = to }],
        Ratio = ratio, Players = players, Rounded = rounded
    };

    private static RecommendationContext Wearing(string[] armor, FakeTaskSource? tasks = null)
    {
        var state = Doing();
        state.ExtractedInfo.CurrentGear = Armor(armor);
        return Context(state, tasks ?? TaskSource(Estimate(Rate)), Prices);
    }

    private static Task<IReadOnlyList<InvestmentOption>> Find(RecommendationContext ctx, params GearModifierEffect[] effects)
        => new ModifierInvestmentSource(new FakeMeasuredEffects(effects)).Find(ctx, default);

    [Test]
    public async Task Gain_IsThePersonalRateTimesTheMeasuredRatioMinusOne()
    {
        var option = (await Find(Wearing(OldArmor), ArmorSwap(Old, New, 1.25))).Should().ContainSingle().Which;

        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 0.25, 1e-6);
        option.Cost.Should().Be(4_000_000, "four pieces at 1M, none owned");
        option.Basis.Should().Be(ModifierInvestmentSource.Basis);
        option.Confidence.Should().Be("high", "12 players and a personal rate");
        option.Id.Should().Be($"upgrade_modifier:{CoalMining}:armor:{Old}>{New}");
        option.DataSeenAt.Should().Be(Now.AddHours(-1));
    }

    [Test]
    public async Task AnEffectMeasuredTheOtherWay_IsInverted()
    {
        // players who went from the new to the old armor earned 20% less, so going back up is worth 1/0.8 = 1.25
        var option = (await Find(Wearing(OldArmor), ArmorSwap(New, Old, 0.8))).Should().ContainSingle().Which;

        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 0.25, 1e-6);
        option.Id.Should().EndWith($"armor:{Old}>{New}");
    }

    [Test]
    public async Task AnEffectThatDoesNotMatchTheCurrentGear_DoesNotApply()
        => (await Find(Wearing(["X1", "X2", "X3", "X4"]), ArmorSwap(Old, New, 1.25))).Should().BeEmpty();

    [Test]
    public async Task ADowngrade_IsNoOption()
        => (await Find(Wearing(OldArmor), ArmorSwap(Old, New, 0.9))).Should().BeEmpty();

    [Test]
    public async Task UnknownGear_GetsNoModifierAdvice()
        => (await Find(Context(Doing(), TaskSource(Estimate(Rate)), Prices), ArmorSwap(Old, New, 1.25))).Should().BeEmpty();

    [Test]
    public async Task RoundedEffects_AreLowConfidence_AndGlobalRatesAtMostMedium()
    {
        (await Find(Wearing(OldArmor), ArmorSwap(Old, New, 1.25, players: 3, rounded: true)))[0].Confidence.Should().Be("low");
        (await Find(Wearing(OldArmor, TaskSource(Estimate(Rate, source: "global"))), ArmorSwap(Old, New, 1.25)))[0].Confidence
            .Should().Be("medium");
    }

    [Test]
    public async Task IncompleteOwnership_IsLowConfidence()
    {
        var tasks = TaskSource(Estimate(Rate));
        tasks.Params.OwnedItemsIncomplete = true;

        (await Find(Wearing(OldArmor, tasks), ArmorSwap(Old, New, 1.25)))[0].Confidence.Should().Be("low", "a piece may be in storage");
    }

    [Test]
    public async Task OnlyTheBestFewPerTask_AreKept()
    {
        var effects = Enumerable.Range(0, 5).Select(i => new GearModifierEffect
        {
            Changes = [new GearKeyChange { Component = $"helmet.enchants.e{i}", From = null, To = "1" }],
            Ratio = 1.1 + i / 10.0, Players = 12
        }).ToArray();

        var options = await Find(Wearing(OldArmor), effects);

        options.Select(o => o.DeltaCoinsPerHour).Should().BeInDescendingOrder("none is priced, so the biggest gains are kept");
        options.Select(o => o.Id.Split(':')[2]).Should().Equal("helmet.enchants.e4", "helmet.enchants.e3", "helmet.enchants.e2");
    }

    [Test]
    public async Task AnEnchantTheOldPieceHad_GoesWithTheSwap()
    {
        // a measured swap lists the enchants the new armor lacks as removed; that is no reason to drop the swap
        var ctx = Wearing(OldArmor);
        ctx.Info.CurrentGear!.Slots[GearSnapshot.Helmet].Enchants["efficiency"] = 5;
        var effect = ArmorSwap(Old, New, 1.25);
        effect.Changes.Add(new GearKeyChange { Component = "helmet.enchants.efficiency", From = "5", To = null });

        var option = (await Find(ctx, effect)).Should().ContainSingle().Which;

        option.Cost.Should().Be(4_000_000);
        option.Title.Should().StartWith("Switch to");
    }

    [Test]
    public void Upgrade_NeverRemovesAPart()
    {
        var ctx = Wearing(OldArmor);
        var gear = PlayerGearParts.Of(ctx, CoalMining)!;
        var removal = new GearModifierEffect { Changes = [new GearKeyChange { Component = "armor", From = Old, To = null }], Ratio = 1.5 };

        ModifierInvestmentSource.Upgrade(removal, gear).Should().BeNull("taking the armor off needs no purchase");
    }
}

public class ModifierCostTests
{
    private static readonly InvestmentPricing Pricing = new(
        new Dictionary<string, long>
        {
            ["ENCHANTMENT_EFFICIENCY_10"] = 5_000_000, ["MITHRIL_INFUSION"] = 1_000_000, ["DIVAN_DRILL"] = 50_000_000,
            ["H2"] = 2_000_000, ["C2"] = 3_000_000, ["L2"] = 4_000_000
        },
        new Dictionary<string, string> { ["DIVAN_DRILL"] = "Divan's Drill" },
        ["L2", "ENCHANTMENT_OWNED_5"]);

    [Test]
    public void EnchantLevel_CostsTheBookOfTheTargetLevel()
    {
        var purchase = ModifierCost.Of(new ModifierStep("tool.enchants.efficiency", "5", "10"), Pricing);

        purchase.Cost.Should().Be(5_000_000);
        purchase.Items.Should().Equal(("ENCHANTMENT_EFFICIENCY_10", (double?)5_000_000));
    }

    [Test]
    public void AnOwnedItem_CostsNothing() => ModifierCost.Of(new ModifierStep("tool.enchants.owned", null, "5"), Pricing).Cost.Should().Be(0);

    [Test]
    public void AppliedCount_CostsTheItemTimesTheAddedCount()
    {
        var purchase = ModifierCost.Of(new ModifierStep("tool.applied.mithril_infusion", "1", "3"), Pricing);

        purchase.Cost.Should().Be(2_000_000);
        purchase.Items.Should().HaveCount(2);
    }

    [Test]
    public void AnUnknownAppliedItem_OrAReforge_HasNoCost()
    {
        ModifierCost.Of(new ModifierStep("tool.applied.tuned_transmission", "0", "2"), Pricing).Cost.Should().BeNull();
        ModifierCost.Of(new ModifierStep("tool.reforge", "fleet", "auspicious"), Pricing).Cost.Should().BeNull();
    }

    [Test]
    public void ArmorSwap_CostsOnlyTheChangedPiecesThePlayerDoesNotOwn()
    {
        var purchase = ModifierCost.Of(new ModifierStep("armor", "H1,C1,L1,B1", "H2,C2,L2,B1"), Pricing);

        purchase.Cost.Should().Be(5_000_000, "the leggings are owned and the boots stay");
        purchase.Items.Select(i => i.Tag).Should().Equal("H2", "C2");
    }

    [Test]
    public void AnUnpricedPiece_LeavesTheCostUnknown()
        => ModifierCost.Of(new ModifierStep("armor", "H1,C1,L1,B1", "H3,C1,L1,B1"), Pricing).Cost.Should().BeNull();

    [Test]
    public void ToolSwap_UsesTheItemName()
        => ModifierCost.Of(new ModifierStep("tool", "OLD_DRILL", "DIVAN_DRILL"), Pricing).Text.Should().Be("Switch to Divan's Drill");

    [Test]
    public void LongIds_AreBoundedAndStable()
    {
        var key = new string('x', 300);

        var id = InvestmentIds.Bounded("upgrade_modifier:Coal Mining:", key);

        id.Length.Should().BeLessThanOrEqualTo(InvestmentIds.MaxLength);
        id.Should().StartWith("upgrade_modifier:Coal Mining:");
        InvestmentIds.Bounded("upgrade_modifier:Coal Mining:", key).Should().Be(id);
    }
}
