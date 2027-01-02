using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class RequirementDataTests
{
    private static TaskRequirement Evaluate(TaskRequirement requirement, PlayerProfileSnapshot snapshot,
        HashSet<string> owned = null, bool incomplete = false) =>
        RequirementEvaluator.Evaluate([requirement], new RequirementContext(snapshot, new ExtractedInfo(), owned, incomplete))[0];

    // ── Snapshot parsing ──

    private const string Member = """
    {
      "player_data": {
        "experience": { "SKILL_COMBAT": 1222425, "SKILL_FARMING": 9925.5, "SKILL_MINING": 50 },
        "unlocked_coll_tiers": ["WHEAT_1", "WHEAT_7", "WHEAT_3", "COBBLESTONE_4", "BROKEN", "_5"]
      },
      "collection": { "WHEAT": 12345, "COBBLESTONE": 90000 }
    }
    """;

    [Test]
    public void Snapshot_KeepsSkillXpOfEverySkill()
    {
        var snapshot = PlayerProfileSnapshot.FromMemberJson(Member);

        snapshot.SkillXp["combat"].Should().Be(1222425);
        snapshot.SkillXp["farming"].Should().Be(9925.5);
        snapshot.SkillLevels["combat"].Should().Be(22);
        snapshot.SkillLevels["farming"].Should().Be(10, "the gear setups need the farming level");
    }

    [Test]
    public void Snapshot_ReadsCollectionTiersAndAmounts()
    {
        var snapshot = PlayerProfileSnapshot.FromMemberJson(Member);

        snapshot.CollectionTiers["WHEAT"].Should().Be(7);
        snapshot.CollectionTiers["COBBLESTONE"].Should().Be(4);
        snapshot.CollectionTiers.Should().HaveCount(2);
        snapshot.CollectionAmounts["WHEAT"].Should().Be(12345);
    }

    [Test]
    public void Snapshot_WithoutCollectionSections_LeavesThemUnknown()
    {
        var snapshot = PlayerProfileSnapshot.FromMemberJson("""{ "player_data": { "experience": { "SKILL_COMBAT": 5 } } }""");

        snapshot.CollectionTiers.Should().BeNull();
        snapshot.CollectionAmounts.Should().BeNull();
    }

    [TestCase(0d, 1)]
    [TestCase(69d, 1)]
    [TestCase(70d, 2)]
    [TestCase(520d, 5)]
    [TestCase(60_120d, 15)]
    [TestCase(9_999_999d, 15)]
    public void GardenLevel_FromXp(double xp, int level) =>
        PlayerProfileSnapshot.GardenLevelFromXp(xp).Should().Be(level);

    // ── collection_tier ──

    private static PlayerProfileSnapshot WithCollections(int wheatTier, long wheatAmount) => new()
    {
        CollectionTiers = new(StringComparer.OrdinalIgnoreCase) { ["WHEAT"] = wheatTier },
        CollectionAmounts = new(StringComparer.OrdinalIgnoreCase) { ["WHEAT"] = wheatAmount }
    };

    [Test]
    public void CollectionTier_Reached_IsMet()
    {
        var result = Evaluate(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), WithCollections(6, 5_000));

        result.Met.Should().BeTrue();
        result.Deficit.Should().BeNull();
    }

    [Test]
    public void CollectionTier_NotReached_ReportsMissingItems()
    {
        var result = Evaluate(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), WithCollections(4, 1_500));

        result.Met.Should().BeFalse();
        result.Current.Should().Be(4);
        result.Deficit.Should().Be(500);
        result.DeficitUnit.Should().Be("items");
        result.Label.Should().Be("Wheat collection 5");
    }

    [Test]
    public void CollectionTier_NeverCollected_IsTierZero()
    {
        var snapshot = new PlayerProfileSnapshot { CollectionTiers = [], CollectionAmounts = [] };

        var result = Evaluate(TaskRequirement.CollectionTier("SAND", 2, 100), snapshot);

        result.Met.Should().BeFalse();
        result.Deficit.Should().Be(100);
    }

    [Test]
    public void CollectionTier_WithoutTierListButAmounts_ComparesAmount()
    {
        var snapshot = new PlayerProfileSnapshot { CollectionAmounts = new(StringComparer.OrdinalIgnoreCase) { ["WHEAT"] = 2_500 } };

        Evaluate(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), snapshot).Met.Should().BeTrue();
        Evaluate(TaskRequirement.CollectionTier("WHEAT", 5), snapshot).Met.Should().BeNull();
    }

    [Test]
    public void CollectionTier_NoData_IsUnknown()
    {
        Evaluate(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), new PlayerProfileSnapshot()).Met.Should().BeNull();
        Evaluate(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), null).Met.Should().BeNull();
    }

    // ── garden_level ──

    [Test]
    public void GardenLevel_Reached_IsMet()
    {
        var result = Evaluate(TaskRequirement.GardenLevel(5), new PlayerProfileSnapshot { GardenExperience = 600 });

        result.Met.Should().BeTrue();
        result.Current.Should().Be(5);
    }

    [Test]
    public void GardenLevel_NotReached_ReportsMissingXp()
    {
        var result = Evaluate(TaskRequirement.GardenLevel(5), new PlayerProfileSnapshot { GardenExperience = 400 });

        result.Met.Should().BeFalse();
        result.Current.Should().Be(4);
        result.Deficit.Should().Be(120);
        result.DeficitUnit.Should().Be("garden xp");
    }

    [Test]
    public void GardenLevel_NoExperience_IsUnknown()
    {
        Evaluate(TaskRequirement.GardenLevel(5), new PlayerProfileSnapshot()).Met.Should().BeNull();
        Evaluate(TaskRequirement.GardenLevel(5), null).Met.Should().BeNull();
    }

    // ── item_owned ──

    [Test]
    public void ItemOwned_InState_IsMet()
    {
        var result = Evaluate(TaskRequirement.ItemOwned("MAGMA_LORD_HELMET", "x"), null, ["MAGMA_LORD_HELMET"]);

        result.Met.Should().BeTrue();
    }

    [Test]
    public void ItemOwned_Absent_IsUnmetWithOneItemMissing()
    {
        var result = Evaluate(TaskRequirement.ItemOwned("SOULBOUND_KEY", "the key"), null, ["OTHER"]);

        result.Met.Should().BeFalse();
        result.Deficit.Should().Be(1);
        result.DeficitUnit.Should().Be("items");
        result.Label.Should().Be("Own the key");
    }

    [Test]
    public void ItemOwned_AbsentButStorageIncomplete_IsUnknown()
    {
        Evaluate(TaskRequirement.ItemOwned("SOULBOUND_KEY", "the key"), null, ["OTHER"], incomplete: true).Met.Should().BeNull();
    }

    [Test]
    public void ItemOwned_NoState_IsUnknown()
    {
        Evaluate(TaskRequirement.ItemOwned("SOULBOUND_KEY", "the key"), null, null).Met.Should().BeNull();
    }

    // ── skill deficit ──

    [Test]
    public void SkillLevel_Unmet_ReportsMissingXpWhenKnown()
    {
        var snapshot = new PlayerProfileSnapshot();
        snapshot.SkillLevels["mining"] = 3;
        snapshot.SkillXp["mining"] = 300;

        var result = Evaluate(TaskRequirement.Skill("mining", 5), snapshot);

        result.Met.Should().BeFalse();
        result.Deficit.Should().Be(1_175 - 300);
        result.DeficitUnit.Should().Be("skill xp");
    }

    [Test]
    public void SkillLevel_Unmet_WithoutXp_HasNoDeficit()
    {
        var snapshot = new PlayerProfileSnapshot();
        snapshot.SkillLevels["mining"] = 3;

        Evaluate(TaskRequirement.Skill("mining", 5), snapshot).Deficit.Should().BeNull();
    }

    // ── result integration ──

    [Test]
    public void Apply_UnmetGardenLevel_MakesTaskInaccessible()
    {
        var result = new TaskResult { IsAccessible = true, Breakdown = new MethodBreakdown() };
        var parameters = new TaskParams { ProfileSnapshot = new PlayerProfileSnapshot { GardenExperience = 100 } };

        RequirementEvaluator.Apply(result, [TaskRequirement.GardenLevel(5)], parameters);

        result.IsAccessible.Should().BeFalse();
        result.InaccessibleReason.Should().Be("Needs Garden level 5 (you: 2)");
        result.Breakdown.Requirements[0].Deficit.Should().Be(420);
    }

    [Test]
    public void Apply_ItemOwned_UsesOwnedTagsOfParams()
    {
        var result = new TaskResult { IsAccessible = true, Breakdown = new MethodBreakdown() };
        var parameters = new TaskParams { OwnedItemTags = ["SOULBOUND_KEY"] };

        RequirementEvaluator.Apply(result, [TaskRequirement.ItemOwned("SOULBOUND_KEY", "the key", hard: true)], parameters);

        result.IsAccessible.Should().BeTrue();
        result.Breakdown.RequirementsMet.Should().BeTrue();
    }

    [Test]
    public void Merge_KeepsHigherGardenLevel()
    {
        var merged = RequirementEvaluator.Merge([TaskRequirement.GardenLevel(5), TaskRequirement.GardenLevel(8)]);

        merged.Should().ContainSingle().Which.Target.Should().Be(8);
    }

    // ── garden source and caching in the snapshot service ──

    private sealed class CountingGarden(Func<double?> value) : IGardenDataSource
    {
        public int Calls;
        public Task<double?> GetExperience(string playerUuid, string profileId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(value());
        }
    }

    private const string Uuid = "11111111-1111-1111-1111-111111111111";
    private const string MemberJson = """{ "player_data": { "experience": { "SKILL_MINING": 50 } } }""";

    [Test]
    public async Task SnapshotService_AddsGardenExperience_AndCachesPerPlayer()
    {
        var downloads = 0;
        var garden = new CountingGarden(() => 600);
        var service = new ProfileSnapshotService((_, _) => { downloads++; return Task.FromResult(MemberJson); }, garden);

        var first = await service.Get(Uuid);
        var second = await service.Get(Uuid.ToUpperInvariant());

        first.GardenExperience.Should().Be(600);
        second.Should().BeSameAs(first);
        (downloads, garden.Calls).Should().Be((1, 1));
    }

    [Test]
    public async Task SnapshotService_FailingGardenSource_KeepsSnapshot()
    {
        var garden = new CountingGarden(() => throw new InvalidOperationException("down"));
        var service = new ProfileSnapshotService((_, _) => Task.FromResult(MemberJson), garden);

        var snapshot = await service.Get(Uuid);

        snapshot.Should().NotBeNull();
        snapshot.GardenExperience.Should().BeNull();
    }

    [Test]
    public async Task SnapshotService_UnreadableMember_YieldsNull()
    {
        var service = new ProfileSnapshotService((_, _) => Task.FromResult<string>(null), new CountingGarden(() => 1));

        (await service.Get(Uuid)).Should().BeNull();
    }

    [Test]
    public async Task GardenAndMemberRequestsFollowTheActiveProfileAndCacheSeparately()
    {
        var firstProfile = Guid.NewGuid();
        var secondProfile = Guid.NewGuid();
        var profiles = new List<string>();
        var garden = new Mock<IGardenDataSource>();
        garden.Setup(g => g.GetExperience(Guid.Parse(Uuid).ToString("N"), firstProfile.ToString("N"), It.IsAny<CancellationToken>())).ReturnsAsync(600);
        var service = new ProfileSnapshotService((uuid, profile) =>
        {
            profiles.Add(profile);
            return Task.FromResult(MemberJson);
        }, garden.Object);
        var first = await service.Get(Uuid, firstProfile);
        var second = await service.Get(Uuid, secondProfile);
        first.GardenExperience.Should().Be(600);
        second.GardenExperience.Should().BeNull();
        (await service.Get(Uuid, firstProfile)).Should().BeSameAs(first);
        profiles.Should().Equal(firstProfile.ToString("N"), secondProfile.ToString("N"));
    }

    // ── review fixes ──

    [Test]
    public void Snapshot_SkillLevelsAbove25_UseTheFullTable()
    {
        var snapshot = PlayerProfileSnapshot.FromMemberJson("""{ "player_data": { "experience": { "SKILL_FISHING": 20000000 } } }""");

        snapshot.SkillLevels["fishing"].Should().Be(37);
        Evaluate(TaskRequirement.Skill("fishing", 35), snapshot).Met.Should().BeTrue();
    }

    [Test]
    public void SkillDeficit_Above25_IsComputed()
    {
        var snapshot = new PlayerProfileSnapshot();
        snapshot.SkillLevels["fishing"] = 30;
        snapshot.SkillXp["fishing"] = 1_000_000;

        var result = Evaluate(TaskRequirement.Skill("fishing", 35), snapshot);

        result.Met.Should().BeFalse();
        result.Deficit.Should().Be(PlayerProfileSnapshot.SkillXpForLevel(35) - 1_000_000);
    }

    [Test]
    public void CollectionTier_CoopFallback_LowOwnAmountIsUnknownWithoutDeficit()
    {
        var snapshot = new PlayerProfileSnapshot { CollectionAmounts = new(StringComparer.OrdinalIgnoreCase) { ["WHEAT"] = 500 } };

        var result = Evaluate(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), snapshot);

        result.Met.Should().BeNull();
        result.Deficit.Should().BeNull();
        result.DeficitUnit.Should().BeNull();
    }

    [Test]
    public void CollectionTier_UnmetTier_DeficitIsUpperBoundFromOwnAmount()
    {
        var result = Evaluate(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), WithCollections(4, 500));

        result.Met.Should().BeFalse();
        result.Deficit.Should().Be(1_500);
    }

    [Test]
    public void CollectionTier_TierReachedByCoop_IsMetDespiteLowOwnAmount()
    {
        Evaluate(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), WithCollections(5, 10)).Met.Should().BeTrue();
    }

    [Test]
    public void CollectionTier_EmptyItem_DoesNotThrow()
    {
        TaskRequirement.CollectionTier("", 1).Label.Should().Be(" collection 1");
    }

    [Test]
    public void ItemOwned_IsRecommendedByDefault_UnlessHardGiven()
    {
        TaskRequirement.ItemOwned("X", "x").Hard.Should().BeFalse();
        TaskRequirement.ItemOwned("X", "x", hard: true).Hard.Should().BeTrue();
    }

    [Test]
    public void Evaluate_MetRequirement_HasNoDeficitUnit()
    {
        var result = Evaluate(TaskRequirement.GardenLevel(2), new PlayerProfileSnapshot { GardenExperience = 100 });

        result.Deficit.Should().BeNull();
        result.DeficitUnit.Should().BeNull();
    }

    private sealed class SlowGarden : IGardenDataSource
    {
        public Task<double?> GetExperience(string playerUuid, string profileId, CancellationToken cancellationToken = default) => new TaskCompletionSource<double?>().Task;
    }

    [Test]
    public async Task SnapshotService_SlowGardenSource_TimesOutAndKeepsSnapshot()
    {
        var service = new ProfileSnapshotService((_, _) => Task.FromResult(MemberJson), new SlowGarden(), TimeSpan.FromMilliseconds(50));

        var snapshot = await service.Get(Uuid);

        snapshot.Should().NotBeNull();
        snapshot.GardenExperience.Should().BeNull();
    }

    private sealed class RecordingGarden(Action onCall) : IGardenDataSource
    {
        public Task<double?> GetExperience(string playerUuid, string profileId, CancellationToken cancellationToken = default)
        {
            onCall();
            return Task.FromResult<double?>(1);
        }
    }

    [Test]
    public async Task SnapshotService_StartsGardenReadBeforeMemberDownloadFinishes()
    {
        var gardenStarted = false;
        var release = new TaskCompletionSource<string>();
        var service = new ProfileSnapshotService((_, _) => release.Task, new RecordingGarden(() => gardenStarted = true));

        var pending = service.Get(Uuid);

        gardenStarted.Should().BeTrue();
        release.SetResult(MemberJson);
        (await pending).GardenExperience.Should().Be(1);
    }

    [Test]
    public void AreaMerge_DropsTargetAmountWhenTierIsLowered()
    {
        var lowered = AreaRequirements.SameKindWithTarget(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), 3);

        lowered.Target.Should().Be(3);
        lowered.TargetAmount.Should().BeNull();
    }

    [Test]
    public void GardenTimeout_StaysBelowTheOptionalReadTimeout() =>
        ProfileSnapshotService.GardenTimeout.Should().BeLessThan(TaskExecutionService.OptionalReadTimeout);

    private sealed class TokenRecordingGarden : IGardenDataSource
    {
        public bool Cancellable;
        public Task<double?> GetExperience(string playerUuid, string profileId, CancellationToken cancellationToken = default)
        {
            Cancellable = cancellationToken.CanBeCanceled;
            return Task.FromResult<double?>(1);
        }
    }

    [Test]
    public async Task SnapshotService_PassesATimeoutTokenToTheGardenSource()
    {
        var garden = new TokenRecordingGarden();

        await new ProfileSnapshotService((_, _) => Task.FromResult(MemberJson), garden).Get(Uuid);

        garden.Cancellable.Should().BeTrue();
    }

    [Test]
    public void CollectionTier_TierListBehindButOwnAmountEnough_IsMetWithoutDeficit()
    {
        var result = Evaluate(TaskRequirement.CollectionTier("WHEAT", 5, 2_000), WithCollections(4, 2_500));

        result.Met.Should().BeTrue();
        result.Deficit.Should().BeNull();
    }
}
