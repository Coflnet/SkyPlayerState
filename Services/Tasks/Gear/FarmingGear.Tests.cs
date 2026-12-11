using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks.Gear;

public class FarmingGearTests
{
    [Test]
    public void Endgame_UsesOneCropAccessoryAndTheSameFortuneAcrossAllCrops()
    {
        var profile = GearProfileCatalog.Embedded.Profiles.Single(p => p.Id == "farming");

        foreach (var binding in profile.Bindings)
        {
            var endgame = GearBindingResolver.Resolve(profile, binding).Setups.Single(s => s.Id == "endgame");

            endgame.Items.Where(i => i.Slot == "accessory").Select(i => i.ItemTag)
                .Should().Equal("HELIANTHUS_RELIC");
            endgame.Items.Should().NotContain(i => i.ItemTag == "FERMENTO_ARTIFACT");
            endgame.Stats["Farming Fortune"].Should().Be(1238);
        }
    }
}
