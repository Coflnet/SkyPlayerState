using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class MinionMechanicsTests
{
    [Test]
    public void InfernoFuelBlock_IsACraftingIngredient_NotAnOutputFuel()
    {
        MinionMechanics.OutputMult("INFERNO_FUEL_BLOCK").Should().Be(1);
    }

    [Test]
    public void CheeseFuel_UsesTheGameTag()
    {
        MinionMechanics.OutputMult("CHEESE_FUEL").Should().Be(2);
        MinionMechanics.OutputMult("TASTY_CHEESE").Should().Be(1);
    }

    [Test]
    public void EverburningFlame_IsThirtyFivePercent()
    {
        MinionMechanics.SpeedBoost("EVERBURNING_FLAME").Should().BeApproximately(0.35, 1e-9);
    }

    [Test]
    public void ABlockOnlyExistsForRealCompactorForms()
    {
        MinionMechanics.CompactRatio(["COMPACTOR"], "NETHER_STALK").Should().Be(1);
        MinionMechanics.CompactRatio(["COMPACTOR"], "BONE").Should().Be(1);
        // unverified compaction would delay the collect reminders, so ICE stays out of the live fill model (SkyApi lists it as UNVERIFIED)
        MinionMechanics.CompactRatio(["COMPACTOR"], "ICE").Should().Be(1);
        MinionMechanics.CompactRatio(["COMPACTOR"], "COAL").Should().Be(9);
    }
}
