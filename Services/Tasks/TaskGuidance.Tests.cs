using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Guards the "helpful task list" data (WikiUrl/Where/WhereWikiUrl/Steps/Warp) that makes a task
/// actually followable: every task the default <c>/cofl task</c> list can show must have a real
/// (non-null, well-formed) wiki link, enough steps to actually be followed, and either a warp to
/// get close or a documented reason it doesn't. Covers every registered ProfitTask - not just
/// MethodTask - since IslandTask/IndividualSlayerTask/Kat/Forge/Composter/crafting tasks all
/// inherit the same guidance members from ProfitTask (see ProfitTask.cs).
/// </summary>
public class TaskGuidanceTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly Regex WikiUrlPattern = new(@"^https://hypixelskyblock\.minecraft\.wiki/w/\S+$");

    [Test]
    public void EveryDungeonFloor_LinksItsOwnFloorPage()
    {
        var numerals = new[] { "I", "II", "III", "IV", "V", "VI", "VII" };
        foreach (var mode in new[] { "F", "M" })
        for (var floor = 1; floor <= 7; floor++)
        {
            var task = Registry.PublicTasks.Single(t => t.Name == $"{mode}{floor}");
            task.WikiUrlForTest.Should().Be("https://hypixelskyblock.minecraft.wiki/w/The_Catacombs_-_Floor_" + numerals[floor - 1]);
        }
        string.Join(" ", new M5Task().StepsForTest.Select(s => s.Text)).Should().Contain("Livid").And.NotContain("Professor");
    }

    [Test]
    public void M7_HandleSeedUsesTheUnmodifiedChestChance()
    {
        var task = new M7Task();
        M7Task.HandlePerRun.Should().BeApproximately(0.001296, 1e-9);
        task.FormulaDropsForTest.Single(d => d.ItemTag == "NECRON_HANDLE").RatePerHour
            .Should().BeApproximately(M7Task.RunsPerHour * 0.001296, 1e-9);
        string.Join(" ", task.StepsForTest.Select(s => s.Text)).Should().Contain("1 in 772").And.NotContain("1/20");
        task.StepsForTest.Should().NotContain(s => s.Text.Contains("1 in 20"));
    }

    [TestCase("Oasis Fishing", "Mushroom_Desert")]
    [TestCase("Barn Animals", "The_Barn")]
    [TestCase("Red Mushroom", "Mushroom_Desert")]
    [TestCase("Brown Mushroom", "Mushroom_Desert")]
    [TestCase("Sand Mining", "Mushroom_Desert")]
    public void FarmingLocations_LinkTheActualIslandRatherThanDisambiguation(string task, string page)
    {
        Registry.GetByName(task).WhereWikiUrlForTest.Should()
            .Be("https://hypixelskyblock.minecraft.wiki/w/" + page);
    }

    [Test]
    public void EveryRegisteredTask_HasAWikiUrl()
    {
        // Strict: every task the default task list can show must have SOME wiki link, not just a
        // well-formed one if present - MethodTask/IslandTask/IndividualSlayerTask all fall back to
        // their island's wiki page when no method-specific page is curated (see SkyblockZones),
        // so this only fails for a task with neither a curated WikiUrl nor a resolvable Where/Island.
        // Hidden accounting tasks (MethodTask.Hidden - HiddenTasks.cs) never appear in /cofl task,
        // so they need no wiki link (e.g. BazaarPurchaseTask has no Locations at all).
        var violations = Registry.PublicTasks
            .Where(t => string.IsNullOrEmpty(t.WikiUrlForTest))
            .Select(t => t.Name)
            .ToList();
        violations.Should().BeEmpty("every task shown in /cofl task should have a wiki link - " +
            "give it a Where that resolves to a known island (SkyblockZones) or curate a WikiUrl directly");
    }

    [Test]
    public void WikiUrl_IsAlwaysAWellFormedCommunityWikiLink()
    {
        var violations = Registry.Tasks
            .Where(t => t.WikiUrlForTest != null && !WikiUrlPattern.IsMatch(t.WikiUrlForTest))
            .Select(t => $"{t.Name}: '{t.WikiUrlForTest}'")
            .ToList();
        violations.Should().BeEmpty("every emitted WikiUrl must be a well-formed hypixelskyblock.minecraft.wiki link");
    }

    [Test]
    public void WhereWikiUrl_WhenSet_IsWellFormedCommunityWikiLink()
    {
        var violations = Registry.Tasks
            .Where(t => t.WhereWikiUrlForTest != null && !WikiUrlPattern.IsMatch(t.WhereWikiUrlForTest))
            .Select(t => $"{t.Name}: '{t.WhereWikiUrlForTest}'")
            .ToList();
        violations.Should().BeEmpty("every emitted WhereWikiUrl must be a well-formed hypixelskyblock.minecraft.wiki link");
    }

    [Test]
    public void EveryTask_HasAtLeastThreeSteps()
    {
        var violations = Registry.Tasks
            .Where(t => t.StepsForTest.Count < 3)
            .Select(t => $"{t.Name}: {t.StepsForTest.Count} steps")
            .ToList();
        violations.Should().BeEmpty("every task should have at least 3 followable steps");
    }

    [Test]
    public void EveryStep_HasNonEmptyText()
    {
        var violations = Registry.Tasks
            .SelectMany(t => t.StepsForTest.Select(s => (task: t.Name, step: s)))
            .Where(x => string.IsNullOrWhiteSpace(x.step.Text))
            .Select(x => x.task)
            .ToList();
        violations.Should().BeEmpty("no step should render as blank text");
    }

    /// <summary>
    /// Tasks that intentionally have no warp: either they cover many far apart Locations (a single
    /// warp button would be misleading) or the activity is not tied to a place at all. Keep this
    /// list explicit and short - a task landing here unexpectedly should get its zone added to
    /// SkyblockZones instead of being added here.
    /// </summary>
    private static readonly string[] NoWarpIsExpected =
    [
        "HuntingTrap", // passive task: picks whichever of ~15 zones has the priciest shard right
                       // now (see HuntingTrapTask.Execute), so there is no single "Where"/warp
    ];

    [Test]
    public void EveryTask_HasAWarpOrIsExplicitlyExempt()
    {
        // Same hidden-task exclusion as EveryRegisteredTask_HasAWikiUrl above.
        var missing = Registry.PublicTasks
            .Where(t => t.EffectiveWarpCommandForTest == null)
            .Select(t => t.Name)
            .Where(name => !NoWarpIsExpected.Contains(name))
            .ToList();
        missing.Should().BeEmpty("every task should resolve a warp via its own WarpCommand or its island's - " +
            "if a task legitimately has none, add its zone to SkyblockZones or add it to NoWarpIsExpected with a reason");
    }

    /// <summary>
    /// Regression: Oasis is a Farming Islands zone, not Crimson Isle (see SkyblockZones), but
    /// OasisFishingTask's hand-written Steps used to send players to "/warp isle" (Crimson Isle).
    /// </summary>
    [Test]
    public void OasisFishingTask_WarpIsNotCrimsonIsle()
    {
        var task = new OasisFishingTask();
        task.EffectiveWarpCommandForTest.Should().NotBe("/warp isle",
            "Oasis is on The Farming Islands, not the Crimson Isle");
        task.StepsForTest.Should().NotContain(s => s.OnClick == "/warp isle" || (s.Text != null && s.Text.Contains("/warp isle")),
            "no OasisFishingTask step should send the player to the Crimson Isle warp");
    }

    private const int MinimumHandWrittenDescription = 60;

    private static string StepText(ProfitTask task) => string.Join(" ", task.StepsForTest.Select(step => step.Text));

    /// <summary>
    /// A player who never did the method must be able to do it from the page: the generic MethodTask fallback
    /// ("Go to the relevant location and perform ...") and the island trackers' one-line description tell them nothing.
    /// </summary>
    [Test]
    public void EveryPublicTask_HasItsOwnHowTo()
    {
        var generic = Registry.PublicTasks
            .Where(t => StepText(t).Contains("Go to the relevant location") || t.Description.StartsWith("Calculates profit"))
            .Select(t => t.Name);
        generic.Should().BeEmpty("the generic fallback text is not guidance, write a HowTo or a Description");
    }

    [Test]
    public void EveryPublicTask_NamesAZone_ExceptTheExemptOnes()
    {
        var missing = Registry.PublicTasks
            .Where(t => string.IsNullOrEmpty(t.WhereForTest) && !NoWarpIsExpected.Contains(t.Name))
            .Select(t => t.Name);
        missing.Should().BeEmpty("every task needs the zone to stand in; the exempt ones are listed with a reason");
    }

    /// <summary>Method tasks get a generated "what, where, requirements" line and explain the how in their steps; the others have no steps text of their own.</summary>
    [Test]
    public void NonMethodTasks_HaveAHandWrittenDescription()
    {
        var thin = Registry.PublicTasks
            .Where(t => t is not MethodTask && t.Description.Length < MinimumHandWrittenDescription)
            .Select(t => $"{t.Name}: {t.Description}");
        thin.Should().BeEmpty();
    }

    private static readonly Dictionary<string, long> BladesoulPrices = new()
    {
        ["COAL"] = 5, ["ENCHANTED_COAL"] = 800, ["HALLOWED_SKULL"] = 10_000, ["MAGMA_URCHIN"] = 10_000_000, ["RAGNAROCK_AXE"] = 500_000_000
    };

    private const string BladesoulByValue =
        "You're doing it right when you start collecting: Ragnarock Axe (rare), Magma Urchin (rare), Hallowed Skull. That's what we track for your coins/hour.";

    /// <summary>Regression: the step named the most frequent items (Coal), not the ones making the money.</summary>
    [Test]
    public async Task DoingItRightStep_OfAnExecutedTask_NamesTheMostValuableDrops()
    {
        var result = await new BladesoulTask().Execute(new TaskParams
        {
            TestTime = new DateTime(2025, 7, 24, 17, 0, 0), ExtractedInfo = new ExtractedInfo(),
            Formatter = new SimpleTaskFormatProvider(), Cache = new(), LocationProfit = [],
            CleanPrices = BladesoulPrices, BazaarPrices = [], Names = []
        });

        result.Breakdown.Steps.Select(s => s.Text).Should().Contain(BladesoulByValue);
    }

    [Test]
    public async Task DoingItRightStep_OfAPublicEstimate_NamesTheMostValuableDrops()
    {
        var registry = new TaskRegistry();
        var session = new Moq.Mock<global::Cassandra.ISession>().Object;
        var estimator = new TaskEstimator(registry, new TaskAggregateService(session, NullLogger<TaskAggregateService>.Instance),
            new StatScoreService(null, NullLogger<StatScoreService>.Instance),
            new TaskActivityService(new Moq.Mock<StackExchange.Redis.IConnectionMultiplexer>().Object, registry,
                NullLogger<TaskActivityService>.Instance),
            new CoinValueRegistry(session, NullLogger<CoinValueRegistry>.Instance), NullLogger<TaskEstimator>.Instance);

        var estimates = await estimator.EstimateCommunity(BladesoulPrices.ToDictionary(p => p.Key, p => (double)p.Value), default);

        estimates.Single(e => e.TaskName == "Bladesoul").Steps.Select(s => s.Text).Should().Contain(BladesoulByValue);
    }

    private static (string, double, double) Drop(string tag, double rate, double coins) => (tag, rate, coins);

    private static List<TaskStep> DoingItRightSteps() =>
    [
        new() { Number = 1, Text = "Go.", FromRequiredItem = true },
        new() { Number = 2, Text = "You're doing it right when you start collecting: Suspicious Scrap. That's what we track for your coins/hour.", OnClick = "/x" }
    ];

    [Test]
    public void TopDrops_AreByCoins_WithoutCostsOrCurrencies_AndLeaveTheOriginalAlone()
    {
        var steps = DoingItRightSteps();

        var result = TaskStepTexts.WithTopDrops(steps,
        [
            Drop("SUSPICIOUS_SCRAP", 900, 1_000), Drop("SHARD_LOTUM", 0.5, 9_000_000), Drop("UMBER_KEY", -3, -5_000_000),
            Drop("GLACITE_POWDER", 5_000, 99_000_000), Drop(PseudoItems.COPPER, 50, 99_000_000), Drop("SPELL_POWDER", 2, 2_000)
        ], _ => true);

        result[1].Text.Should().Be("You're doing it right when you start collecting: Lotum Shard (rare), Spell Powder, Suspicious Scrap. That's what we track for your coins/hour.");
        result[1].OnClick.Should().Be("/x");
        result[0].FromRequiredItem.Should().BeTrue();
        result.Select(s => s.Number).Should().Equal(1, 2);
        steps[1].Text.Should().Contain("collecting: Suspicious Scrap.");
    }

    /// <summary>Recorded 2027-01-01: players picked up a Vicious III book and another boss's shard during Bladesoul sessions.</summary>
    [Test]
    public void TopDrops_LeaveOutWhatTheTaskDoesNotDrop()
    {
        var result = TaskStepTexts.WithTopDrops(DoingItRightSteps(),
        [
            Drop("MAGMA_URCHIN", 0.7, 9_666_547), Drop("ENCHANTMENT_VICIOUS_3", 0.3, 2_479_313),
            Drop("SHARD_BARBARIAN_DUKE_X", 2, 531_382), Drop("HALLOWED_SKULL", 12, 391_335)
        ], new BladesoulTask().DeclaresDrop);

        result[1].Text.Should().Contain("collecting: Magma Urchin (rare), Hallowed Skull.");
    }

    [Test]
    public void TopDrops_WithoutADropWorthNaming_OrWithoutTheStep_ChangeNothing()
    {
        var texts = DoingItRightSteps().Select(s => s.Text);

        TaskStepTexts.WithTopDrops(DoingItRightSteps(), [], _ => true).Select(s => s.Text).Should().Equal(texts);
        TaskStepTexts.WithTopDrops(DoingItRightSteps(), [Drop("COAL", 10, 0)], _ => true).Select(s => s.Text).Should().Equal(texts);
        TaskStepTexts.WithTopDrops([new() { Number = 1, Text = "Go." }], [Drop("COAL", 10, 5)], _ => true).Single().Text.Should().Be("Go.");
    }

    [Test]
    public void TopDrops_KeepTheFollowingHint_AndSentencesWithOwnFigures()
    {
        var lunar = TaskStepTexts.WithTopDrops(new LunarMothTrappingTask().StepsForTest, [Drop("SHARD_LUNAR_MOTH", 12, 5)], _ => true);
        lunar[3].Text.Should().StartWith("You're doing it right when you collect: Lunar Moth Shard. That's what we track for your coins/hour: the traps fill");

        var m7 = TaskStepTexts.WithTopDrops(new M7Task().StepsForTest, [Drop("ESSENCE_WITHER", 100, 5)], _ => true);
        m7.Select(s => s.Text).Should().Equal(new M7Task().StepsForTest.Select(s => s.Text));
    }

    [Test]
    public void WarpNeedingATravelScroll_SaysSoOnce_AndKeepsTheClick()
    {
        var step = new LapisMiningTask().StepsForTest.Single(s => s.OnClick == "/warp deep");

        step.Text.Should().Be("Type /warp deep to get close. /warp deep needs its Travel Scroll.");
        TaskStepTexts.WithScrollHints([step]).Single().Text.Should().Be(step.Text);
        new ObsidianMiningTask().StepsForTest.Should().Contain(s => s.Text.Contains("/warp end needs its Travel Scroll."));
    }

    [Test]
    public void WarpAlreadyExplained_OrFree_GetsNoScrollHint()
    {
        string.Join(" ", new MithrilMiningTask().StepsForTest.Select(s => s.Text)).Should().Contain("/warp mines needs its Travel Scroll.");
        TaskStepTexts.WithScrollHints([new() { Text = "Type /warp hub to get close." }]).Single().Text.Should().Be("Type /warp hub to get close.");
        TaskStepTexts.WithScrollHints([new() { Text = "Type /warp basecamp to get close." }, new() { Text = "Use /warp basecamp once you have consumed the Travel Scroll." }])
            .Select(s => s.Text).Should().NotContain(t => t.Contains("needs its"));
    }

    [Test]
    public void Kuudra_WarpsToTheCrimsonIsle_AndMentionsTheShortcut()
    {
        var task = new KuudraT1Task();

        task.EffectiveWarpCommandForTest.Should().Be("/warp isle");
        task.StepsForTest.Select(s => s.OnClick).Should().Contain("/warp isle").And.NotContain("/warp kuudra");
        StepText(task).Should().Contain("Forgotten Skull").And.Contain("/warp kuudra is a shortcut");
        task.StepsForTest.Select(s => s.Number).Should().Equal(Enumerable.Range(1, task.StepsForTest.Count));
    }

    [Test]
    public void RedstoneMining_WarpsToTheDeepCaverns()
    {
        var task = new RedstoneMiningTask();

        task.WhereForTest.Should().Be("Redstone Caverns");
        task.EffectiveWarpCommandForTest.Should().Be("/warp deep");
    }

    [Test]
    public void Bladesoul_NeedsTheDamageTheWikiNames()
        => StepText(new BladesoulTask()).Should().Contain("250,000 damage").And.NotContain("1M+");

    [Test]
    public void HuntingTrap_NamesTheSmallHuntrapOnce()
    {
        var text = StepText(new HuntingTrapTask());

        text.Should().Contain("Small Huntrap").And.NotContain("Retia Basica").And.NotContain("Get a Huntrap");
    }
}
