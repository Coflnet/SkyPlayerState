using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Recommendations;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class PlayerDataDeletionServiceTests
{
    [Test]
    public void ProfileIds_ContainTheListedAndTheCurrentProfile()
    {
        var listed = Guid.NewGuid();
        var current = Guid.NewGuid();
        var state = new Coflnet.Sky.PlayerState.Models.StateObject
        {
            Profiles = [new() { Uuid = listed }, new() { Uuid = Guid.Empty }, new() { Uuid = current }],
            ExtractedInfo = new() { CurrentProfileId = current }
        };

        PlayerDataDeletionService.ProfileIdsOf(state).Should().Equal(listed, current);
        PlayerDataDeletionService.ProfileIdsOf(new() { ExtractedInfo = new() { CurrentProfileId = current } }).Should().Equal(current);
    }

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

    [Test]
    public async Task RecommendationData_TheNamePointerOfTheFocusSessionIsDeleted()
    {
        var uuid = Guid.NewGuid();
        var sessions = new InMemoryFocusSessionStore();
        await sessions.Stamp(uuid, new FocusStampRequest("hash", 1, "{}", DateTime.UtcNow, true, "Ekwav"));
        var prefs = new InMemoryRecommendationPreferenceStore();
        var reader = new RecommendationPreferenceReader(prefs, TimeProvider.System, NullLogger<RecommendationPreferenceReader>.Instance);
        sessions.HasNamePointer("ekwav").Should().BeTrue();

        await PlayerDataDeletionService.DeleteRecommendationData(sessions, prefs, reader, uuid, NullLogger.Instance, "Ekwav");

        sessions.HasNamePointer("Ekwav").Should().BeFalse();
        (await sessions.FindPlayer("Ekwav")).Should().BeNull();
    }

    [Test]
    public async Task RedisFocusStore_Delete_RemovesTheSessionKeyAndTheNameKey()
    {
        var uuid = Guid.NewGuid();
        var db = new Mock<StackExchange.Redis.IDatabase>();
        db.Setup(d => d.KeyDeleteAsync(It.IsAny<StackExchange.Redis.RedisKey>(), It.IsAny<StackExchange.Redis.CommandFlags>())).ReturnsAsync(true);
        var redis = new Mock<StackExchange.Redis.IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(db.Object);

        await new RedisFocusSessionStore(redis.Object).Delete(uuid, "EkWav");

        db.Verify(d => d.KeyDeleteAsync((StackExchange.Redis.RedisKey)RedisFocusSessionStore.Key(uuid), It.IsAny<StackExchange.Redis.CommandFlags>()), Times.Once);
        db.Verify(d => d.KeyDeleteAsync((StackExchange.Redis.RedisKey)"recfocus:name:ekwav", It.IsAny<StackExchange.Redis.CommandFlags>()), Times.Once);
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
        public Task Delete(Guid playerUuid, string playerName = null) => throw new InvalidOperationException("redis down");
        public Task<Guid?> FindPlayer(string playerName) => throw new InvalidOperationException("redis down");
        public Task<StoredFocus> GetStored(Guid playerUuid) => throw new InvalidOperationException("redis down");
    }
}
