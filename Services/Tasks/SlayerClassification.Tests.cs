using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>"Slayer" means Maddox slayer quests only, and one activity must not show up twice in the results.</summary>
public class SlayerClassificationTests
{
    [Test]
    public void BarbarianDukeXAndAshfang_AreCombat_NotSlayer()
    {
        new BarbarianDukeXTask().GetDetectionSignature().Category.Should().Be("Combat");
        new AshfangTask().GetDetectionSignature().Category.Should().Be("Combat");
    }

    [Test]
    public void RegisteredSlayerCategory_IsOnlyMaddoxSlayerQuests()
    {
        var slayerNames = new TaskRegistry().MethodTasks
            .Where(t => t.GetDetectionSignature().Category == "Slayer")
            .Select(t => t.GetType().Name);

        slayerNames.Should().NotContain(["BarbarianDukeXTask", "AshfangTask"]);
        slayerNames.Should().Contain(["BlazeSlayerTask", "TarantulaSlayerTask", "RevenantSlayerTask"]);
    }

    /// <summary>
    /// Regression: the profit-level tier trackers counted every period in their zones, so a Blaze or Tarantula
    /// slayer session was listed twice in /Task/{player}/results (once here, once as the MethodTask).
    /// </summary>
    [Test]
    public void SupersededProfitLevelSlayerTasks_AreNotRegistered()
    {
        var registered = new TaskRegistry().Tasks.Select(t => t.GetType()).ToHashSet();

        registered.Should().NotContain(
            [typeof(T3InfernoDemonlordTask), typeof(T4InfernoDemonlordTask), typeof(T4TarantulaTask), typeof(T5TarantulaTask)]);
        TaskCatalog.IntentionallyUnregistered.Should().Contain(
            [typeof(T3InfernoDemonlordTask), typeof(T4InfernoDemonlordTask), typeof(T4TarantulaTask), typeof(T5TarantulaTask)]);
    }

    [Test]
    public void NoRegisteredIndividualSlayerTask_OverlapsAMethodTaskLocation()
    {
        var registry = new TaskRegistry();
        var methodZones = registry.MethodTasks.Where(t => !t.IsHidden).ToList();

        foreach (var slayer in registry.Tasks.OfType<IndividualSlayerTask>())
            foreach (var zone in slayer.LocationNamesForTest)
                methodZones.Where(m => m.GetDetectionSignature().Category == "Slayer" && SkyblockZones.Matches(m.GetDetectionSignature().Locations, zone))
                    .Should().BeEmpty($"{slayer.GetType().Name} would duplicate a slayer MethodTask in {zone}");
    }
}
