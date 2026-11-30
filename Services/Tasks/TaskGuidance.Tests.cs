using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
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
}
