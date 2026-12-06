using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Recommendations;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class PlayerDataDeletionServiceTests
{
    [Test]
    public async Task RecommendationData_FocusSessionIsDeleted_EvenWhenThePreferenceStoreFails()
    {
        var uuid = Guid.NewGuid();
        var sessions = new InMemoryFocusSessionStore();
        await sessions.SetPin(uuid, new FocusPinState("forge", null));
        var prefs = new FlakyPreferenceStore(new InMemoryRecommendationPreferenceStore()) { Failing = true };
        var reader = new RecommendationPreferenceReader(prefs, TimeProvider.System, NullLogger<RecommendationPreferenceReader>.Instance);

        var act = () => PlayerDataDeletionService.DeleteRecommendationData(sessions, prefs, reader, uuid, NullLogger.Instance);

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await sessions.GetPin(uuid)).Should().BeNull("the focus session is deleted before the preferences");
    }

    [Test]
    public async Task RecommendationData_DropsTheLastKnownPreferenceCopy()
    {
        var uuid = Guid.NewGuid();
        var prefs = new FlakyPreferenceStore(new InMemoryRecommendationPreferenceStore());
        await prefs.Set(uuid, "forge", "", true, null);
        var reader = new RecommendationPreferenceReader(prefs, TimeProvider.System, NullLogger<RecommendationPreferenceReader>.Instance);
        await reader.Read(uuid, default); // remembered

        await PlayerDataDeletionService.DeleteRecommendationData(new InMemoryFocusSessionStore(), prefs, reader, uuid, NullLogger.Instance);
        prefs.Failing = true;
        var duringOutage = await reader.Read(uuid, default);

        duringOutage.Preferences.Entries.Should().BeEmpty("the deleted player's preferences must not be served from memory");
    }

    [Test]
    public async Task RecommendationData_AReadDuringTheDelete_DoesNotKeepTheOldCopy()
    {
        var uuid = Guid.NewGuid();
        var prefs = new FlakyPreferenceStore(new InMemoryRecommendationPreferenceStore());
        await prefs.Set(uuid, "forge", "", true, null);
        var reader = new RecommendationPreferenceReader(prefs, TimeProvider.System, NullLogger<RecommendationPreferenceReader>.Instance);
        prefs.BeforeDelete = () => reader.Read(uuid, default); // a request reads while the rows are being deleted

        await PlayerDataDeletionService.DeleteRecommendationData(new InMemoryFocusSessionStore(), prefs, reader, uuid, NullLogger.Instance);
        prefs.Failing = true;

        (await reader.Read(uuid, default)).Preferences.Entries.Should().BeEmpty();
    }

    [Test]
    public async Task RecommendationData_RedisFailure_IsSwallowed_AndPreferencesAreStillDeleted()
    {
        var uuid = Guid.NewGuid();
        var prefs = new InMemoryRecommendationPreferenceStore();
        await prefs.Set(uuid, "forge", "", true, null);
        var reader = new RecommendationPreferenceReader(prefs, TimeProvider.System, NullLogger<RecommendationPreferenceReader>.Instance);

        await PlayerDataDeletionService.DeleteRecommendationData(new ThrowingFocusStore(), prefs, reader, uuid, NullLogger.Instance);

        (await prefs.Get(uuid)).Entries.Should().BeEmpty();
    }

    private class ThrowingFocusStore : IFocusSessionStore
    {
        public Task<FocusPinState> GetPin(Guid playerUuid) => throw new InvalidOperationException("redis down");
        public Task SetPin(Guid playerUuid, FocusPinState pin) => throw new InvalidOperationException("redis down");
        public Task<FocusStampResult> Stamp(Guid playerUuid, FocusStampRequest request) => throw new InvalidOperationException("redis down");
        public Task<DateTime?> LastRead(Guid playerUuid) => throw new InvalidOperationException("redis down");
        public Task<string> GetSnapshot(Guid playerUuid) => throw new InvalidOperationException("redis down");
        public Task<FocusSessionView> GetSession(Guid playerUuid) => throw new InvalidOperationException("redis down");
        public Task ForgetSnapshot(Guid playerUuid) => throw new InvalidOperationException("redis down");
        public Task Delete(Guid playerUuid) => throw new InvalidOperationException("redis down");
    }
}
