using System;
using AwesomeAssertions;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class RecommendationPreferencesTests
{
    private static RecommendationPreference Entry(string itemId, bool disabled = false, DateTime? until = null)
        => new() { Kind = "forge", ItemId = itemId, Disabled = disabled, SnoozedUntil = until, UpdatedAt = Now };

    [Test]
    public void ExpiredSnooze_NoLongerHides()
    {
        var prefs = new RecommendationPreferences { Entries = [Entry("", until: Now.AddMinutes(-1)), Entry("forge:fill", until: Now.AddMinutes(-1))] };

        prefs.IsKindHidden(Kind("forge"), Now).Should().BeFalse();
        prefs.ItemSuppression("forge", "forge:fill", Now).Should().BeNull();
    }

    [Test]
    public void ItemEntry_DoesNotHideTheKind()
    {
        var prefs = new RecommendationPreferences { Entries = [Entry("forge:fill", disabled: true)] };

        prefs.IsKindHidden(Kind("forge"), Now).Should().BeFalse();
        prefs.ItemSuppression("forge", "forge:fill", Now).Reason.Should().Be(SuppressionReasons.Disabled);
        prefs.ItemSuppression("forge", "forge:collect", Now).Should().BeNull();
    }

    [Test]
    public void Fingerprint_ChangesWithAnyEntry()
    {
        var prefs = new RecommendationPreferences { Entries = [Entry("forge:fill", until: Now.AddHours(1))] };
        var before = prefs.Fingerprint(Now);
        prefs.Fingerprint(Now.AddHours(1)).Should().NotBe(before, "the snooze expired without another write");

        prefs.Entries[0].SnoozedUntil = Now.AddHours(2);

        prefs.Fingerprint(Now).Should().NotBe(before);
        new RecommendationPreferences().Fingerprint(Now).Should().BeEmpty();
    }

    [Test]
    public void SnoozeRows_ExpireAfterTheSnooze_DisabledRowsStay()
    {
        var now = new DateTimeOffset(Now, TimeSpan.Zero);

        CassandraRecommendationPreferenceStore.RowTtl(true, Now.AddDays(1), now).Should().Be(0);
        CassandraRecommendationPreferenceStore.RowTtl(false, null, now).Should().Be(0);
        CassandraRecommendationPreferenceStore.RowTtl(false, Now.AddHours(1), now).Should().Be((int)TimeSpan.FromHours(25).TotalSeconds);
    }
}
