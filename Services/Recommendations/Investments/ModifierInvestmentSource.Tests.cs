using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Api.Client.Api;
using Moq;
using BinResponse = Coflnet.Sky.Api.Client.Model.BinResponse;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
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

        var ctx = Wearing(OldArmor);
        var options = await Find(ctx, effects);

        options.Select(o => o.DeltaCoinsPerHour).Should().BeInDescendingOrder("none is priced, so the biggest gains are kept");
        options.Select(o => o.Id.Split(':')[2]).Should().Equal("helmet.enchants.e4", "helmet.enchants.e3", "helmet.enchants.e2");

        ctx.Preferences.Entries.Add(new() { Kind = ModifierUpgradeProvider.Kind, ItemId = options[0].Id, SnoozedUntil = Now.AddHours(1) });
        var withSnooze = await Find(ctx, effects);

        withSnooze.Select(o => o.Id.Split(':')[2]).Should().Equal("helmet.enchants.e4", "helmet.enchants.e3", "helmet.enchants.e2", "helmet.enchants.e1");
    }

    private static RecommendationContext WearingTool(Action<GearPiece> configure)
    {
        var state = Doing();
        var gear = state.ExtractedInfo.CurrentGear = Armor(OldArmor);
        var tool = new GearPiece { Tag = "TEST_DRILL", ItemType = "DRILL", Stats = new() { ["Mining Speed"] = 600 } };
        configure(tool);
        gear.ToolCandidates = [tool];
        gear.Slots[GearSnapshot.Necklace] = new GearPiece { Tag = "TEST_NECKLACE" };
        gear.ToolAt = gear.EquipmentAt = Now.AddHours(-1);
        return Context(state, TaskSource(Estimate(Rate)), Prices);
    }

    private static GearModifierEffect Change(string component, string from, string to, double ratio) => new()
    {
        Changes = [new GearKeyChange { Component = component, From = from, To = to }],
        Ratio = ratio, Players = 2
    };

    [TestCase("tool.enchants.efficiency", "5", "6", "6", 0.8, TestName = "NumericDowngrade_IsNeverRecommended_Enchant")]
    [TestCase("tool.applied.mithril_infusion", "3", "5", "5", 0.8, TestName = "NumericDowngrade_IsNeverRecommended_Applied")]
    public async Task NumericDowngrade_IsNeverRecommended(string component, string low, string high, string worn, double noisyRatio)
    {
        var ctx = WearingTool(t =>
        {
            if (component.Contains(".enchants.")) t.Enchants["efficiency"] = int.Parse(worn);
            else t.Applied["mithril_infusion"] = int.Parse(worn);
        });

        // measured as low -> high with a noisy ratio below 1: the inverse move would take the player from high down to low
        (await Find(ctx, Change(component, low, high, noisyRatio))).Should().BeEmpty();
    }

    [Test]
    public async Task NumericUpgrade_StillRecommended_InBothMeasuredDirections()
    {
        var up = WearingTool(t => t.Enchants["efficiency"] = 5);
        (await Find(up, Change("tool.enchants.efficiency", "5", "6", 1.25))).Should().ContainSingle();

        // measured 6 -> 5 at ratio 0.8: a player on 5 gains by going to 6 (the inverse, 1.25)
        var inverse = WearingTool(t => t.Enchants["efficiency"] = 5);
        (await Find(inverse, Change("tool.enchants.efficiency", "6", "5", 0.8))).Should().ContainSingle();
    }

    [Test]
    public async Task ALoweredEnchant_OnASwappedPiece_IsStillBought()
    {
        // the new helmet is measured with efficiency 5 where the old one had 6; the new piece still needs the 5 applied
        var ctx = Wearing(OldArmor);
        ctx.Info.CurrentGear!.Slots[GearSnapshot.Helmet].Enchants["efficiency"] = 6;
        var effect = ArmorSwap(Old, New, 1.25);
        effect.Changes.Add(new GearKeyChange { Component = "helmet.enchants.efficiency", From = "6", To = "5" });

        var option = (await Find(ctx, effect)).Should().ContainSingle().Which;

        option.Title.Should().Contain("Efficiency 5 on your helmet");
        option.Id.Should().Contain("helmet.enchants.efficiency");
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
    public async Task GemReplacement_MatchesTheActualGemAndPricesItWithoutInventingFees()
    {
        var state = Doing();
        var gear = state.ExtractedInfo.CurrentGear = Armor(OldArmor);
        gear.Slots[GearSnapshot.Helmet].Gems["JADE_0"] = "FINE_JADE_GEM";
        var ctx = new RecommendationContext(RecommendationFixtures.Player, state, Now, new(), Prices, TaskSource(Estimate(Rate)),
            new Dictionary<string, long> { ["PERFECT_JADE_GEM"] = 4_000_000 });
        var effect = new GearModifierEffect
        {
            Changes = [new GearKeyChange { Component = "helmet.gems.JADE_0", From = "FINE_JADE_GEM", To = "PERFECT_JADE_GEM" }],
            Ratio = 1.25, Players = 12
        };

        var option = (await Find(ctx, effect)).Should().ContainSingle().Which;
        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 0.25, 1e-6);
        option.Cost.Should().BeNull("observations do not record the Gemstone Grinder fee");
        var gem = option.Items.Should().ContainSingle().Which;
        gem.ItemTag.Should().Be("PERFECT_JADE_GEM");
        gem.EstimatedPrice.Should().Be(4_000_000);

        gear.Slots[GearSnapshot.Helmet].Gems.Clear();
        (await Find(ctx, effect)).Should().BeEmpty();
        effect.Changes[0].From = null;
        (await Find(ctx, effect)).Should().BeEmpty("an empty gemstone slot might be locked or missing");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PetVariantRequiresAReadingOnTheCurrentProfile(bool live)
    {
        var ctx = Context(Doing(), null);
        ctx.Info.CurrentProfileId = Guid.NewGuid();
        ctx.State.DataReceivedAt[ReceivedAtGuard.ProfileSwitch] = Now.AddSeconds(-1);
        var key = live ? ReceivedAtGuard.LivePet : ReceivedAtGuard.ProfilePets;
        if (live)
        {
            ctx.Info.LivePet = new GearPet { Type = "ELEPHANT", Tier = "MYTHIC", Level = 100 };
            ctx.Info.CurrentGear = new GearSnapshot { PetAt = Now };
        }
        else
            ctx.Info.Pets = [new() { Type = "ELEPHANT", Tier = "MYTHIC", Level = 100, LastUpdated = Now }];

        var variant = PetVariant.Parse("ELEPHANT:MYTHIC:100+")!;
        variant.IsOwned(ctx).Should().BeFalse("a legacy reading has no profile evidence");

        ctx.State.DataReceivedAt[key] = Now.AddSeconds(-2);
        variant.IsOwned(ctx).Should().BeFalse("the pet reading predates the switch");

        ctx.State.DataReceivedAt[key] = Now;
        variant.IsOwned(ctx).Should().BeTrue();
    }

    [TestCase("SCATHA:LEGENDARY:100+", true)]
    [TestCase("SCATHA:LEGENDARY", false)]
    [TestCase("GOLDEN_DRAGON:LEGENDARY:100+", false)]
    public async Task PetPrice_RequiresASingleMeasuredLevel(string variant, bool priced)
    {
        var state = Doing();
        var gear = state.ExtractedInfo.CurrentGear = Armor(OldArmor);
        gear.Pet = new GearPet { Type = "BAT", Tier = "RARE", Level = 50 };
        gear.PetAt = Now;
        var task = TaskSource(Estimate(Rate));
        task.Params.OwnedItemTags.Add("PET_SCATHA");
        var ctx = Context(state, task, Prices);
        var effect = new GearModifierEffect
        {
            Changes = [new GearKeyChange { Component = "pet", From = "BAT:RARE", To = variant }],
            Ratio = 1.25, Players = 12
        };
        var api = new Mock<IPricesApi>(MockBehavior.Strict);
        const string auction = "0123456789abcdef0123456789abcdef";
        if (priced)
            api.Setup(a => a.ApiItemPriceItemTagBinGetAsync("PET_SCATHA",
                It.Is<Dictionary<string, string>>(f => f.Count == 2 && f["PetLevel"] == ">99" && f["Rarity"] == "LEGENDARY"),
                0, It.IsAny<CancellationToken>())).ReturnsAsync(new BinResponse(90_000_000, auction));
        var source = new ModifierInvestmentSource(new FakeMeasuredEffects(effect), api.Object);

        var option = (await source.Find(ctx, default)).Should().ContainSingle().Which;
        if (!priced)
        {
            option.Cost.Should().BeNull();
            option.DeltaCoinsPerHour.Should().BeNull();
            option.Items.Should().BeEmpty();
            option.Summary.Should().Contain("different pet levels").And.NotContain("%");
            PaybackCalculator.Of(option).Hours.Should().BeNull();
            api.VerifyNoOtherCalls();
            return;
        }
        option.DeltaCoinsPerHour.Should().BeApproximately(Rate * 0.25, 1e-6);
        option.Cost.Should().Be(90_000_000, "base-tag ownership does not prove a qualifying pet variant");
        option.Items.Should().ContainSingle().Which.Source!.Click.Should().Be($"/viewauction {auction}");
        api.VerifyAll();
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

    [TestCase("tool.enchants.efficiency", "5", "10", "ENCHANTMENT_EFFICIENCY_10", 1)]
    [TestCase("tool.parts.engine", "OLD_ENGINE", "NEW_ENGINE", "NEW_ENGINE", 1)]
    [TestCase("tool.applied.mithril_infusion", "1", "3", "MITHRIL_INFUSION", 2)]
    [TestCase("tool", "OLD_DRILL", "DIVAN_DRILL", "DIVAN_DRILL", 1)]
    [TestCase("equipment", "N1,-,-,-", "N2,-,-,-", "N2", 1)]
    public void ModifierCosts_UseTheBuyOffer(string component, string from, string to, string tag, int count)
    {
        var step = new ModifierStep(component, from, to);
        var clean = new Dictionary<string, long> { [tag] = 100 };
        var offers = new Dictionary<string, long> { [tag] = 200 };
        var pricing = new InvestmentPricing(clean, null, [], buyPrices: offers);

        var purchase = ModifierCost.Of(step, pricing);
        purchase.Cost.Should().Be(200 * count);
        purchase.Items.Should().Equal(Enumerable.Repeat((tag, (double?)200), count));

        offers[tag] = 0;
        purchase = ModifierCost.Of(step, pricing);
        purchase.Cost.Should().BeNull();
        purchase.Items.Should().Equal(Enumerable.Repeat((tag, (double?)null), count));
    }

    [Test]
    public void AnUnknownAppliedItem_OrAReforge_HasNoCost()
    {
        ModifierCost.Of(new ModifierStep("tool.applied.tuned_transmission", "0", "2"), Pricing).Cost.Should().BeNull();
        ModifierCost.Of(new ModifierStep("tool.reforge", "fleet", "auspicious"), Pricing).Cost.Should().BeNull();
    }

    [Test]
    public void AReforgeWithAVerifiedFee_CostsTheStoneAndApplication()
    {
        var pricing = new InvestmentPricing(new Dictionary<string, long> { ["LIVING_ALLOY"] = 100_000 }, null, []);
        var purchase = ModifierCost.Of(new ModifierStep("tool.reforge", "fleet", "lively"), pricing, "EPIC");

        purchase.Cost.Should().Be(125_000);
        purchase.Items.Should().Equal(("LIVING_ALLOY", (double?)100_000));
        ModifierCost.Of(new ModifierStep("tool.reforge", "fleet", "lively"), pricing).Cost.Should().BeNull();
        ModifierCost.Of(new ModifierStep("tool.reforge", "lively", "fleet"), pricing, "EPIC").Cost.Should().BeNull();
    }

    [TestCase("heated", "HOT_STUFF", "EPIC", 250_000)]
    [TestCase("fleet", "DIAMONITE", "LEGENDARY", 250_000)]
    [TestCase("bountiful", "GOLDEN_BALL", "RARE", 500_000)]
    public void AToolReforge_UsesTheCurrentNeuApplicationFee(string reforge, string stone, string rarity, int fee)
    {
        var step = new ModifierStep("tool.reforge", "other", reforge);
        var market = new InvestmentPricing(new Dictionary<string, long> { [stone] = 100_000 }, null, []);
        var owned = new InvestmentPricing(null, null, [stone]);

        ModifierCost.Of(step, market, rarity).Cost.Should().Be(100_000 + fee);
        ModifierCost.Of(step, owned, rarity).Cost.Should().Be(fee);
        ModifierCost.Of(step, market, "SPECIAL").Cost.Should().BeNull();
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
