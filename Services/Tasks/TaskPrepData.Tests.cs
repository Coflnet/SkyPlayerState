using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// The step texts and the gear the advisor's prep steps are built from: sentence splitting, no internal notes shown to the
/// player, one sell step, the tools of the hunting tasks and the Lunar Moth trapping setup.
/// </summary>
public class TaskPrepDataTests
{
    private static readonly TaskRegistry Registry = new();

    private static string[] StepTexts(ProfitTask task) => task.StepsForTest.Select(s => s.Text).ToArray();

    [Test]
    public void Sentences_AreNotSplitInsideParentheses_NumbersOrEllipses()
    {
        var text = "Mine it (Treasurite, Wishing Compass, Pickonimbus, ...). Mining Speed matters, 1.5x is fine... Pristine does not. Done";

        MethodTask.SplitIntoSentences(text).Should().Equal(
            "Mine it (Treasurite, Wishing Compass, Pickonimbus, ...).",
            "Mining Speed matters, 1.5x is fine... Pristine does not.",
            "Done.");
    }

    [Test]
    public void Sentences_OfAnEmptyHowTo_AreNone()
    {
        MethodTask.SplitIntoSentences(null).Should().BeEmpty();
        MethodTask.SplitIntoSentences("  ").Should().BeEmpty();
    }

    [Test]
    public void CrystalHollowsPowderMining_KeepsItsLootListInOneStep()
    {
        var steps = StepTexts(new CrystalHollowsPowderMiningTask());

        steps.Should().NotContain(s => s.StartsWith(")") || s.EndsWith(",."));
        steps.Should().Contain(s => s.Contains("(Treasurite, Wishing Compass, Pickonimbus, ...)."));
    }

    [Test]
    public void NoPublicTask_HasAStepThatStartsWithPunctuation_OrEndsInACommaAndFullStop()
    {
        var broken = Registry.PublicTasks
            .SelectMany(t => StepTexts(t).Select(s => (t.Name, s)))
            .Where(x => Regex.IsMatch(x.s, @"^[\s\)\],;:.]") || x.s.EndsWith(",."))
            .Select(x => $"{x.Name}: {x.s}");

        broken.Should().BeEmpty();
    }

    private static readonly string[] InternalNotes =
        ["Formula-based", "tracked here", "shows up here", "are tracked", "counted at that tier", "more specific task", "book-only rewards may be missed"];

    [Test]
    public void NoPublicTask_ShowsAnInternalNoteAsAStep()
    {
        var leaked = Registry.PublicTasks
            .SelectMany(t => StepTexts(t).Select(s => (t.Name, s)))
            .Where(x => InternalNotes.Any(note => x.s.Contains(note)))
            .Select(x => $"{x.Name}: {x.s}");

        leaked.Should().BeEmpty("notes about how the estimate works are not steps a player can follow");
    }

    [TestCase(typeof(ZealotsFdTask))]
    [TestCase(typeof(EnderDragonTask))]
    [TestCase(typeof(CrimsonIsleMobsTask))]
    public void FormerlyLeakingTasks_HaveNoNoteStep(System.Type type)
    {
        var task = (ProfitTask)System.Activator.CreateInstance(type);

        StepTexts(task).Should().NotContain(s => InternalNotes.Any(note => s.Contains(note)));
    }

    [Test]
    public void NoPublicTask_HasTwoSellSteps()
    {
        var doubled = Registry.PublicTasks
            .Where(t => StepTexts(t).Count(s => Regex.IsMatch(s, @"^Sell\b")) > 1)
            .Select(t => t.Name);

        doubled.Should().BeEmpty();
    }

    [Test]
    public void ATaskWhoseHowToSells_GetsNoGenericSellStep()
    {
        var steps = StepTexts(new TreasureHoarderHuntingTask());

        steps.Count(s => s.Contains("sell the shards", System.StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        steps.Should().NotContain(s => s.StartsWith("Sell ") && s.Contains("Bazaar or Auction House"));
    }

    [Test]
    public void ATaskWhoseHowToDoesNotSell_StillGetsTheGenericSellStep()
    {
        StepTexts(new HideonsunHuntingTask()).Should().Contain(s => s.StartsWith("Sell ") && s.Contains("Bazaar or Auction House"));
    }

    [Test]
    public void TheStaticGetLines_AreMarkedAsRequiredItemSteps()
    {
        var steps = new HellwispHuntingTask().StepsForTest;

        var gear = steps.Where(s => s.Text.StartsWith("Get ")).ToList();
        gear.Should().HaveCount(2).And.OnlyContain(s => s.FromRequiredItem);
        gear.Select(s => s.Text).Should().Contain("Get Worn Huntaxe - Genesis first (Huntaxe to weaken the mob).");
        steps.Where(s => !s.Text.StartsWith("Get ")).Should().OnlyContain(s => !s.FromRequiredItem);
    }

    [Test]
    public void BaseHuntingGear_UsesTheInGameNames()
    {
        var names = new HellwispHuntingTask().RequiredItemsForTest.ToDictionary(r => r.ItemTag, r => r.Name);

        names.Should().Contain("VENATOR_GENESIS", "Worn Huntaxe - Genesis").And.Contain("SMALL_POCKET_BLACK_HOLE", "Small Pocket Black Hole");
    }

    private static string[] GearTags(MethodTask task) => task.RequiredItemsForTest.Select(r => r.ItemTag).ToArray();

    [TestCase(typeof(PestHuntingTask), "ABYSMAL_LASSO", "SKYMART_VACUUM")]
    [TestCase(typeof(XyzHuntingTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(InvisibugHuntingTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(TorrhusCanyonHuntingTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(ThystHuntingTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(DiveGhastHuntingTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(CinderbatHuntingTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(MangroveHoneyLatheringTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(FigHoneyLatheringTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(HelixHoneyLatheringTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(HoneybuzzHuntingTask), "ABYSMAL_LASSO")]
    [TestCase(typeof(LotusLilyPadCrittersTask), "MEDIUM_FISHING_NET")]
    [TestCase(typeof(GalateaFishingHuntingTask), "BASIC_FISHING_NET")]
    [TestCase(typeof(DungBeetleHuntingTask), "RETIA_BASICA")]
    [TestCase(typeof(MudwormHuntingTask), "RETIA_BASICA")]
    [TestCase(typeof(TikiHuntingTask), "SMALL_POCKET_BLACK_HOLE")]
    [TestCase(typeof(HideonsunHuntingTask))]
    public void HuntingTasks_RequireTheirTool(System.Type type, params string[] tags)
    {
        var task = (MethodTask)System.Activator.CreateInstance(type);

        GearTags(task).Should().Equal(tags);
        task.RequiredItemsForTest.Should().OnlyContain(r => !string.IsNullOrEmpty(r.Name) && r.Name != r.ItemTag && !r.Name.Contains('_'));
    }

    [TestCase(typeof(DungBeetleHuntingTask))]
    [TestCase(typeof(MudwormHuntingTask))]
    public void Huntraps_ArePlaceable(System.Type type)
    {
        ((MethodTask)System.Activator.CreateInstance(type)).RequiredItemsForTest.Single().Placeable.Should().BeTrue();
    }

    [TestCase("ABYSMAL_LASSO", "EVERSTRETCH_LASSO", true)]
    [TestCase("ABYSMAL_LASSO", "VINERIP_LASSO", true)]
    [TestCase("EVERSTRETCH_LASSO", "ABYSMAL_LASSO", false)]
    [TestCase("BASIC_FISHING_NET", "GIGANTIC_FISHING_NET", true)]
    [TestCase("MEDIUM_FISHING_NET", "BASIC_FISHING_NET", false)]
    [TestCase("RETIA_BASICA", "RETIA_SUPREMA", true)]
    [TestCase("RETIA_SUPREMA", "RETIA_BASICA", false)]
    [TestCase("SMALL_POCKET_BLACK_HOLE", "LARGE_POCKET_BLACK_HOLE", true)]
    [TestCase("LARGE_POCKET_BLACK_HOLE", "SMALL_POCKET_BLACK_HOLE", false)]
    [TestCase("PEST_TRAP", "VERMIN_PEST_TRAP", true)]
    [TestCase("MOUSE_PEST_TRAP", "PEST_TRAP", true)]
    [TestCase("ABYSMAL_LASSO", "BASIC_FISHING_NET", false)]
    [TestCase("SKYMART_VACUUM", "SKYMART_TURBO_VACUUM", true)]
    [TestCase("SKYMART_VACUUM", "INFINI_VACUUM_HOOVERIUS", true)]
    [TestCase("INFINI_VACUUM", "SKYMART_HYPER_VACUUM", false)]
    [TestCase("VENATOR_GENESIS", "SILVA_DOMINUS", true)]
    [TestCase("VENATOR_GENESIS", "NEX_TITANUM", true)]
    [TestCase("CURSUS_FERAE", "VENATOR_GENESIS", false)]
    public void ToolTiers_BetterOnesSatisfyTheRequirement(string required, string owned, bool expected)
    {
        GearOwnership.IsOwned(new RequiredItem { ItemTag = required }, new HashSet<string> { owned }).Should().Be(expected);
    }

    [Test]
    public void NoToolReason_NestsAParenthesisInTheStepText()
    {
        var reasons = Registry.PublicTasks.OfType<MethodTask>().SelectMany(t => t.RequiredItemsForTest).Select(r => r.Reason ?? "");

        reasons.Should().NotContain(r => r.Contains("(or a better"), "the step text already wraps the reason in parentheses");
        new HellwispHuntingTask().StepsForTest.Select(s => s.Text).Should().NotContain(t => t.Contains("(("));
        HuntingGear.Lasso().Reason.Should().Be("Catch the critter; a better lasso works too");
    }

    // ── Lunar Moth Trapping ──

    [Test]
    public void LunarMoth_RequiresATrapAndALasso_WithSources()
    {
        var items = new LunarMothTrappingTask().RequiredItemsForTest;

        items.Select(i => i.ItemTag).Should().Equal("PEST_TRAP", "ABYSMAL_LASSO");
        var trap = items[0];
        trap.Placeable.Should().BeTrue();
        trap.Source.Text.Should().Contain("Pesthunter Phillip").And.Contain("50 Pests").And.Contain("Auction House");
        items[1].Placeable.Should().BeFalse();
        items[1].Source.Text.Should().Contain("Vinesap");
    }

    [Test]
    public void LunarMoth_AnyOfTheThreeTraps_CountsAsOwned()
    {
        var trap = new LunarMothTrappingTask().RequiredItemsForTest[0];

        GearOwnership.IsOwned(trap, new HashSet<string> { "VERMIN_PEST_TRAP" }).Should().BeTrue();
        GearOwnership.IsOwned(trap, new HashSet<string> { "MOUSE_PEST_TRAP" }).Should().BeTrue();
        GearOwnership.IsOwned(trap, new HashSet<string> { "ABYSMAL_LASSO" }).Should().BeFalse();
    }

    [Test]
    public void LunarMoth_StepsExplainPlacingBaitingAndLassoing()
    {
        var steps = new LunarMothTrappingTask().StepsForTest;

        steps.Select(s => s.Number).Should().Equal(1, 2, 3, 4, 5);
        steps[0].Text.Should().Contain("Place the trap").And.Contain("up to 3");
        steps[1].Text.Should().Contain("Moondew").And.Contain("bait slot");
        steps[2].Text.Should().Contain("15 minutes").And.Contain("lasso").And.Contain("vacuuming gives no shard");
        steps.Count(s => s.OnClick != null).Should().Be(1, "the wiki link is on one step only");
        steps.Select(s => s.Text).Should().Contain(s => s.StartsWith("You're doing it right when you collect"));
        steps.Should().NotContain(s => s.Text.Contains("Place a Pest, Mouse or Vermin Trap"));
    }

    [Test]
    public void LunarMoth_StillCostsMoondew()
    {
        new LunarMothTrappingTask().FormulaCostsForTest.Single().ItemTag.Should().Be("MOONDEW");
    }
}
