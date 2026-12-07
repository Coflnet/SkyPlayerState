#nullable disable
using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class MinionPlaceProviderTests
{
    private static readonly Guid Profile = Guid.NewGuid();

    private static async Task<System.Collections.Generic.IReadOnlyList<Recommendation>> Evaluate(int placed, int max, TimeSpan? age = null, Guid? profile = null)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.MinionCounts[profile ?? Profile] = new MinionCountReading { Placed = placed, Max = max, SeenAt = Now - (age ?? TimeSpan.FromMinutes(5)) };
        return await new MinionPlaceProvider().Evaluate(Context(state), default);
    }

    [Test]
    public async Task TwoFreeSlots_EmitsTheHousekeepingItem()
    {
        var item = (await Evaluate(24, 26)).Should().ContainSingle().Subject;

        item.Kind.Should().Be("minion_place");
        item.Id.Should().Be("minion_place:free_slots");
        item.Type.Should().Be(RecommendationTypes.Housekeeping);
        item.Title.Should().Be("2 free minion slots");
        item.OnClick.Should().Be("/cofl minion");
        item.Value.Should().BeNull();
        item.Steps.Single().Text.Should().Be("Place a minion on your island");
    }

    [Test]
    public async Task AllSlotsUsed_EmitsNothing() => (await Evaluate(26, 26)).Should().BeEmpty();

    [Test]
    public async Task StaleReading_EmitsNothing() => (await Evaluate(24, 26, TimeSpan.FromDays(8))).Should().BeEmpty();

    [Test]
    public async Task ReadingOfAnotherProfile_EmitsNothing() => (await Evaluate(24, 26, profile: Guid.NewGuid())).Should().BeEmpty();

    [Test]
    public async Task NoReading_EmitsNothing()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;

        (await new MinionPlaceProvider().Evaluate(Context(state), default)).Should().BeEmpty();
    }
}
