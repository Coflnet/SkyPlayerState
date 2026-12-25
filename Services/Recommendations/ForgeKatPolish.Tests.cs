#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Crafts.Client.Api;
using Coflnet.Sky.Crafts.Client.Model;
using Moq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Bazaar;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using Coflnet.Sky.PlayerState.Tasks;
using Coflnet.Sky.PlayerState.Tests;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>WP12: Kat and forge due times, the forge slot count and the Heart of the Mountain requirement of forge picks.</summary>
public class ForgeKatPolishTests
{
    private static readonly PassiveSlotProvider Provider = new();
    private static readonly Guid Profile = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    /// <summary>A real menu sample (Mock/*.json, three samples each) as the items of a chest view.</summary>
    private static List<Item> Sample(string file, int index)
    {
        var sample = JArray.Parse(File.ReadAllText($"Mock/{file}.json"))[index];
        var items = Enumerable.Repeat<Item>(null, sample["totalSlots"].Value<int>()).ToList();
        foreach (var entry in sample["items"])
            items[entry["slot"].Value<int>()] = new Item
            {
                Tag = entry["tag"].Type == JTokenType.Null ? null : entry["tag"].Value<string>(),
                ItemName = entry["name"].Value<string>(),
                Description = entry["description"].Value<string>()
            };
        return items;
    }

    private static async Task<StateObject> OpenForge(int sample, DateTime at, StateObject state = null)
    {
        state ??= State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = Player, ReceivedAt = at,
                Chest = new ChestView { Name = "The Forge", Items = Sample("theForge", sample), OpenedAt = at }
            }
        };
        await new ForgeListener().Process(args);
        return state;
    }

    private static async Task OpenHotm(StateObject state, int sample, DateTime at)
    {
        state.ExtractedInfo.CurrentProfileId = Profile;
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = Player, ReceivedAt = at,
                Chest = new ChestView { Name = "Heart of the Mountain", Items = Sample("heartOfTheMountain", sample), OpenedAt = at }
            }
        };
        await new HeartOfTheListener().Process(args);
    }

    private static async Task<List<Recommendation>> Forge(StateObject state, FakeTaskSource tasks = null, DateTime? now = null)
        => (await Provider.Evaluate(Context(state, tasks ?? new FakeTaskSource(), now: now), default)).Where(i => i.Kind == PassiveSlotProvider.Forge).ToList();

    // ── forge menu parser (real samples) ──

    [Test]
    public async Task ForgeMenu_SevenFinishedCrafts_AreSevenUsableSlotsAndNoneLocked()
    {
        var state = await OpenForge(0, Now.AddMinutes(-5));

        var reading = state.ExtractedInfo.ForgeSlots[Profile];
        reading.Items.Should().HaveCount(7).And.OnlyContain(i => i.Tag == "DRILL_ENGINE" && i.ForgeEnd <= Now.AddMinutes(-5));
        reading.Locked.Should().Be(0);
        reading.SeenAt.Should().Be(Now.AddMinutes(-5));
    }

    [Test]
    public async Task ForgeMenu_ThreeLockedSlots_AreCountedWithTheTierTheyNeed_AndNotAsSlots()
    {
        var state = await OpenForge(1, Now);

        var reading = state.ExtractedInfo.ForgeSlots[Profile];
        reading.Items.Should().HaveCount(4);
        reading.Locked.Should().Be(3);
        reading.NextLockedTier.Should().Be(5);
        reading.Items[0].ForgeEnd.Should().Be(Now.AddHours(5).AddMinutes(57).AddSeconds(45));
        state.ExtractedInfo.ForgeItems.Should().HaveCount(4, "the older field keeps its meaning");
    }

    [Test]
    public async Task ForgeMenu_EmptySlots_AreFreeAndCountedInTheTotal()
    {
        var state = await OpenForge(2, Now);

        ForgeSlotsView.Of(state.ExtractedInfo).Should().Match<ForgeSlotsView>(v => v.Slots.Count == 7 && v.Free == 2);
    }

    [Test]
    public async Task ForgeMenu_OnTheAlphaNetwork_StoresNoReading()
    {
        var state = State();
        state.ExtractedInfo.OnAlphaNetwork = true;
        await OpenForge(2, Now, state);

        state.ExtractedInfo.ForgeSlots.Should().BeEmpty();
        state.ExtractedInfo.ForgeItems.Should().HaveCount(7);
    }

    // ── slot count in the provider ──

    [Test]
    public async Task ForgeFill_UsesTheRealSlotCount_AndTheMenuReadingDatesTheItems()
    {
        var state = await OpenForge(2, Now.AddMinutes(-1));

        var forge = await Forge(state);

        var fill = forge.Single(i => i.Id == "forge:fill");
        fill.Title.Should().Be("Start 2 free forge slot(s)");
        fill.Steps.Last().Total.Should().Be(7);
        fill.Steps.Last().Done.Should().Be(5);
        fill.DataState.Should().Be(DataStates.Fresh);
        fill.RefreshAt.Should().Be(Now.AddMinutes(-1).AddHours(3).AddMinutes(45).AddSeconds(31), "the first craft to end is an event of its own");
    }

    [Test]
    public async Task ForgeSlots_UnlockedByTheHotmTierAfterTheMenuReading_AreFreeSlots()
    {
        // regression guard for "never assume 0 free": 4 busy slots read at tier 5, then the Heart of the Mountain shows tier 6
        var state = await OpenForge(1, Now.AddMinutes(-30));
        await OpenHotm(state, 1, Now.AddMinutes(-10));

        var view = ForgeSlotsView.Of(state.ExtractedInfo);

        view.Inferred.Should().Be(2, "tier 6 gives 6 slots and the menu showed 4");
        view.Free.Should().Be(2);
        view.Locked.Should().Be(1);
        (await Forge(state)).Single(i => i.Id == "forge:fill").Title.Should().Be("Start 2 free forge slot(s)");
    }

    [Test]
    public async Task ForgeSlots_HotmReadBeforeTheMenu_AddsNothing()
    {
        var state = State();
        await OpenHotm(state, 1, Now.AddMinutes(-30));
        await OpenForge(1, Now, state);

        ForgeSlotsView.Of(state.ExtractedInfo).Inferred.Should().Be(0);
    }

    [Test]
    public async Task Forge_AllSlotsBusy_IsBusyUntilTheFirstEnds_AndOpensNoFill()
    {
        var state = await OpenForge(1, Now);

        var forge = await Forge(state);

        forge.Should().ContainSingle();
        forge[0].Id.Should().Be("forge:busy");
        forge[0].DueAt.Should().Be(Now.AddMinutes(45).AddSeconds(46));
        forge[0].IsDue(Now).Should().BeFalse();
    }

    [Test]
    public async Task Forge_FinishedWhileOthersRun_IsOneCollectDueSinceTheFirstEnd_WithTheRunningCountInTheSummary()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.ForgeSlots[Profile] = new ForgeSlotsReading
        {
            SeenAt = Now.AddMinutes(-3),
            Items =
            [
                new ForgeItem { Tag = "A", ForgeEnd = Now.AddMinutes(-2) },
                new ForgeItem { Tag = "B", ForgeEnd = Now.AddMinutes(-1) },
                new ForgeItem { Tag = "C", ForgeEnd = Now.AddMinutes(20) },
            ]
        };

        var forge = await Forge(state);

        var collect = forge.Single();
        collect.Id.Should().Be("forge:collect");
        collect.Title.Should().Be("Collect 2 finished forge item(s)");
        collect.DueAt.Should().Be(Now.AddMinutes(-2));
        collect.Summary.Should().Be("1 more still running.", "no countdown: the summary is part of the focus hash");
        collect.RefreshAt.Should().Be(Now.AddMinutes(20));
    }

    [Test]
    public async Task Forge_ReadingOfAnotherProfile_AsksForAScan()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Guid.NewGuid();
        state.ExtractedInfo.ForgeSlots[Profile] = new ForgeSlotsReading { SeenAt = Now, Items = [new ForgeItem()] };
        state.ExtractedInfo.ForgeItems = [new ForgeItem()];

        (await Forge(state)).Should().ContainSingle(i => i.Id == "forge:scan");
    }

    [Test]
    public async Task Forge_ReadingFromBeforeTheLogin_IsStillShown_ButMarkedStale()
    {
        // the end times are absolute, so a reading of an earlier session stays usable
        var state = await OpenForge(2, Now.AddHours(-3));
        state.AuthenticatedSince = Now.AddHours(-1);

        var fill = (await Forge(state)).Single(i => i.Id == "forge:fill");

        fill.DataState.Should().Be(DataStates.Stale);
        fill.DataSeenAt.Should().Be(Now.AddHours(-3));
    }

    [Test]
    public async Task Forge_NoUsableSlotAndOneLocked_IsNotARecommendation()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.ForgeSlots[Profile] = new ForgeSlotsReading { SeenAt = Now, Locked = 7, NextLockedTier = 2 };

        (await Forge(state)).Should().BeEmpty();
    }

    [TestCase(1, 0)]
    [TestCase(2, 2)]
    [TestCase(5, 5)]
    [TestCase(7, 7)]
    [TestCase(9, 7)]
    public void ForgeSlotsAtTier_StartsWithTwoAtTierTwo_AndAddsOnePerTier(int tier, int slots)
        => HotmTiers.ForgeSlotsAtTier(tier).Should().Be(slots);

    // ── Heart of the Mountain menu (real samples) ──

    [Test]
    public void HotmMenu_UnlockedTiersWithoutALockedOneAbove_AreALowerBound()
    {
        var reading = HotmTiers.Read(Sample("heartOfTheMountain", 0), Now);

        reading.Should().BeEquivalentTo(new HotmTierReading { Tier = 6, Exact = false, SeenAt = Now });
    }

    [Test]
    public void HotmMenu_ALockedTierAboveTheUnlockedOnes_IsExact()
    {
        HotmTiers.Read(Sample("heartOfTheMountain", 1), Now).Should().BeEquivalentTo(new HotmTierReading { Tier = 6, Exact = true, SeenAt = Now });
    }

    /// <summary>Note: sample 1 (tier 7 locked, 6 unlocked) and sample 2 (tiers 1-5) are real samples of two different players, combined here only to exercise the merge.</summary>
    [Test]
    public async Task HotmMenu_ScrolledDownLater_DoesNotLowerTheStoredTier()
    {
        var state = State();
        await OpenHotm(state, 1, Now.AddMinutes(-2));
        await OpenHotm(state, 2, Now);

        var stored = state.ExtractedInfo.HotmTiers[Profile];
        stored.Tier.Should().Be(6);
        stored.Exact.Should().BeTrue();
        HotmTiers.Of(state.ExtractedInfo).Should().Be(new HotmTiers.Known(6, true));
    }

    [Test]
    public void HotmTier_PrefersTheProfileReading_ThenTheOlderField_ElseUnknown()
    {
        var info = new ExtractedInfo { CurrentProfileId = Profile };
        HotmTiers.Of(info).Should().BeNull("unknown is null, never 0");
        info.HeartOfTheMountain = new HeartOfThe { Tier = 3 };
        HotmTiers.Of(info).Should().Be(new HotmTiers.Known(3, false), "the older field is a lower bound");
        info.HotmTiers[Profile] = new HotmTierReading { Tier = 5, Exact = true };
        HotmTiers.Of(info).Should().Be(new HotmTiers.Known(5, true));
    }

    [Test]
    public void HotmTier_LegacyFieldWithAnotherProfilesReading_IsNotUsed()
    {
        // regression: the old field is not per profile, so it must not stand in for the profile that has no reading
        var info = new ExtractedInfo { CurrentProfileId = Guid.NewGuid(), HeartOfTheMountain = new HeartOfThe { Tier = 9 } };
        info.HotmTiers[Profile] = new HotmTierReading { Tier = 3 };

        HotmTiers.Of(info).Should().BeNull();
        HotmTiers.Best(info, 4).Should().Be(4);
    }

    [Test]
    public void HotmTier_BestIsTheHighestOfTheSources()
    {
        var info = new ExtractedInfo { CurrentProfileId = Profile };
        info.HotmTiers[Profile] = new HotmTierReading { Tier = 5 };

        HotmTiers.Best(info, 7).Should().Be(7, "a scrolled menu reading must not hide a higher tier the profile knows");
        HotmTiers.Best(info, 3).Should().Be(5);
        HotmTiers.Best(new ExtractedInfo(), null).Should().BeNull();
    }

    [Test]
    public void HotmMenu_HasTenTiers_AndOnlyTierTenIsAlwaysExact()
    {
        Item Tier(int n, bool unlocked) => new() { ItemName = $"§aTier {n}", Description = unlocked ? "You have unlocked this tier.\n\nUNLOCKED" : "LOCKED" };

        HotmTiers.Read([Tier(10, true), Tier(9, true), Tier(8, true)], Now).Should().BeEquivalentTo(new HotmTierReading { Tier = 10, Exact = true, SeenAt = Now });
        HotmTiers.Read([Tier(9, true), Tier(8, true), Tier(7, true)], Now).Should().BeEquivalentTo(new HotmTierReading { Tier = 9, Exact = false, SeenAt = Now });
        HotmTiers.Read([Tier(9, false), Tier(8, true)], Now).Exact.Should().BeTrue();
        HotmTiers.ForgeSlotsAtTier(10).Should().Be(7);
    }

    [Test]
    public void HotmStore_AlwaysKeepsTheHighestTier_AlsoAgainstALaterOlderReading()
    {
        var info = new ExtractedInfo();
        HotmTiers.Store(info, Profile, new HotmTierReading { Tier = 8, Exact = false, SeenAt = Now });
        HotmTiers.Store(info, Profile, new HotmTierReading { Tier = 6, Exact = true, SeenAt = Now.AddMinutes(1) });
        info.HotmTiers[Profile].Tier.Should().Be(8, "tiers never go down, an exact lower reading is a delayed old update");

        HotmTiers.Store(info, Profile, new HotmTierReading { Tier = 8, Exact = true, SeenAt = Now.AddMinutes(2) });
        info.HotmTiers[Profile].Should().BeEquivalentTo(new HotmTierReading { Tier = 8, Exact = true, SeenAt = Now.AddMinutes(2) });
    }

    [Test]
    public async Task UnknownProfile_StoresNoPerProfileReading_ButTheOlderFieldsStillWork()
    {
        // regression: right after a profile switch CurrentProfileId is Guid.Empty on purpose, a reading under it would never be found again
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Guid.Empty;
        var forge = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = Player, ReceivedAt = Now, Chest = new ChestView { Name = "The Forge", Items = Sample("theForge", 2) } }
        };
        await new ForgeListener().Process(forge);
        await OpenHotmUnknownProfile(state);

        state.ExtractedInfo.ForgeSlots.Should().BeEmpty();
        state.ExtractedInfo.HotmTiers.Should().BeEmpty();
        state.ExtractedInfo.ForgeItems.Should().HaveCount(7);
        state.ExtractedInfo.HeartOfTheMountain.Tier.Should().Be(6);
        ForgeSlotsView.Of(state.ExtractedInfo).Free.Should().Be(2, "the older field counts while the profile is unknown");
    }

    private static async Task OpenHotmUnknownProfile(StateObject state)
    {
        await new HeartOfTheListener().Process(new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = Player, ReceivedAt = Now, Chest = new ChestView { Name = "Heart of the Mountain", Items = Sample("heartOfTheMountain", 1) } }
        });
    }

    [Test]
    public void ForgeSlotsReading_WithoutItems_CopiesAsEmpty()
        => new ForgeSlotsReading(new ForgeSlotsReading { Items = null }).Items.Should().BeEmpty();

    [Test]
    public void NewKeys_SurviveTheCopyConstructorAndMessagePack()
    {
        var info = new ExtractedInfo();
        info.ForgeSlots[Profile] = new ForgeSlotsReading { SeenAt = Now, Locked = 2, NextLockedTier = 6, Items = [new ForgeItem { Tag = "A", ForgeEnd = Now }] };
        info.HotmTiers[Profile] = new HotmTierReading { Tier = 5, Exact = true, SeenAt = Now };

        var copy = new ExtractedInfo(info);
        var roundTrip = MessagePack.MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePack.MessagePackSerializer.Serialize(info));

        foreach (var other in new[] { copy, roundTrip })
        {
            other.ForgeSlots[Profile].Should().BeEquivalentTo(info.ForgeSlots[Profile]);
            other.HotmTiers[Profile].Should().BeEquivalentTo(info.HotmTiers[Profile]);
        }
        copy.ForgeSlots[Profile].Should().NotBeSameAs(info.ForgeSlots[Profile]);
    }

    // ── HotM as a requirement of forge picks ──

    private static ForgePick Pick(string name, int hotm) => new()
    {
        ItemId = name.ToUpperInvariant(), ItemName = name, DurationSeconds = 3600, VolumePerDay = 1_000_000, RequiredHotMLevel = hotm,
        Ingredients = [new MaterialNeed { ItemId = "MAT", Count = 1, Cost = 1 }]
    };

    private static async Task<Recommendation> Fill(int? tier, params ForgePick[] picks) => await Fill(tier, true, picks);

    private static async Task<Recommendation> Fill(int? tier, bool exact, params ForgePick[] picks)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.ForgeItems = [new ForgeItem()];
        if (tier != null)
            state.ExtractedInfo.HotmTiers[Profile] = new HotmTierReading { Tier = tier.Value, Exact = exact, SeenAt = Now };
        var tasks = new FakeTaskSource();
        tasks.Results["Forge"] = new TaskResult { Name = "Forge", ProfitPerHour = 1, ForgePicks = picks.ToList(), Message = "Forge it" };
        return (await Provider.Evaluate(Context(state, tasks), default)).SingleOrDefault(i => i.Id == "forge:fill");
    }

    [Test]
    public async Task ForgePick_NeedingAHigherTierThanTheKnownOne_IsNotRecommended()
    {
        var fill = await Fill(4, Pick("Plate", 6), Pick("Mithril", 3));

        fill.Plan.Forge.Select(p => p.ItemName).Should().Equal("Mithril");
        fill.Title.Should().Contain("Mithril").And.NotContain("Plate");
        fill.Requirements.Should().ContainSingle().Which.Should().Match<TaskRequirement>(r => r.Kind == "hotm_tier" && r.Target == 3 && r.Met == true);
    }

    [Test]
    public async Task ForgePicks_AllAboveTheKnownTier_GiveNoFillItem()
    {
        (await Fill(2, Pick("Plate", 6))).Should().BeNull();
    }

    [Test]
    public async Task ForgePick_WithAnUnknownTier_IsKept_AndTheRequirementIsMarkedUnknown()
    {
        var fill = await Fill(null, Pick("Plate", 6));

        fill.Plan.Forge.Should().ContainSingle();
        fill.Requirements.Should().ContainSingle().Which.Should().Match<TaskRequirement>(r => r.Target == 6 && r.Met == null);
    }

    [Test]
    public async Task ForgePick_AboveAnInexactReading_IsKept_AndTheRequirementStaysUnknown()
    {
        // regression: a scrolled menu showing tiers up to 4 does not prove the player lacks tier 6
        var fill = await Fill(4, false, Pick("Plate", 6), Pick("Mithril", 3));

        fill.Plan.Forge.Select(p => p.ItemName).Should().BeEquivalentTo("Plate", "Mithril");
        fill.Requirements.Single().Met.Should().BeNull();
    }

    [Test]
    public async Task ForgePick_AtOrBelowAnInexactReading_IsMet()
    {
        (await Fill(6, false, Pick("Plate", 6))).Requirements.Single().Met.Should().BeTrue();
    }

    [Test]
    public async Task Forge_FreeSlotsButNoAllowedPick_SaysSoInsteadOfAllBusy()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.ForgeSlots[Profile] = new ForgeSlotsReading { SeenAt = Now, Items = [new ForgeItem { Tag = "A", ForgeEnd = Now.AddHours(1) }, new ForgeItem()] };
        state.ExtractedInfo.HotmTiers[Profile] = new HotmTierReading { Tier = 2, Exact = true, SeenAt = Now };
        var tasks = new FakeTaskSource();
        tasks.Results["Forge"] = new TaskResult { Name = "Forge", ProfitPerHour = 1, ForgePicks = [Pick("Plate", 6)] };

        var busy = (await Forge(state, tasks)).Single();

        busy.Id.Should().Be("forge:busy");
        busy.Title.Should().Be("1 forge slot(s) busy, 1 free with no forge pick worth starting");
    }

    [Test]
    public async Task ForgePick_WithoutATierNeed_HasNoRequirement()
    {
        (await Fill(null, Pick("Plain", 0))).Requirements.Should().BeNull();
    }

    [Test]
    public void ForgeTask_PickCarriesTheRecipesTier()
    {
        var flip = new Coflnet.Sky.Crafts.Client.Model.ForgeFlip
        {
            CraftData = new Coflnet.Sky.Crafts.Client.Model.ProfitableCraft { ItemId = "X", SellPrice = 2, CraftCost = 1, Volume = 1 },
            Duration = 3600, RequiredHotMLevel = 5, ProfitPerHour = 10
        };

        ForgeTask.ToPick(flip, null).RequiredHotMLevel.Should().Be(5);
    }

    [Test]
    public async Task ForgeTask_NamesTheDrillToBuy_AndCountsTheForgeTimeOfTheIngredients()
    {
        var flip = new ForgeFlip
        {
            CraftData = new ProfitableCraft
            {
                ItemId = "MITHRIL_DRILL_2", ItemName = "Mithril Drill SX-R326", SellPrice = 13_296_057, CraftCost = 11_942_803, Volume = 11.5,
                Ingredients =
                [
                    new() { ItemId = "SKYBLOCK_COIN", Count = 25_000, Cost = 25_000, BuyOrderCost = 25_000 },
                    new() { ItemId = "ENCHANTED_MITHRIL", Count = 3, Cost = 6_593, BuyOrderCost = 6_593 },
                    new() { ItemId = "ENCHANTED_TUNGSTEN", Count = 192, Cost = 2_905_139, BuyOrderCost = 3_134_008, Type = "craft" },
                    new() { ItemId = "MITHRIL_DRILL_1", Count = 1, Cost = 4_887_362, BuyOrderCost = 10_500_000, ForgeDuration = 273_600, Type = "craft" }
                ]
            },
            Duration = 30, ProfitPerHour = 38_060
        };
        var service = new Mock<IForgeFlipService>();
        service.Setup(s => s.GetForgeFlips(It.IsAny<TaskParams>())).ReturnsAsync([flip]);
        var services = new Mock<IServiceProvider>();
        services.Setup(s => s.GetService(typeof(IForgeFlipService))).Returns(service.Object);

        var result = await new ForgeTask().Execute(new TaskParams
        {
            ExtractedInfo = new ExtractedInfo { ForgeItems = [new ForgeItem()] },
            Formatter = new SimpleTaskFormatProvider(),
            Names = new Dictionary<string, string> { ["MITHRIL_DRILL_1"] = "Mithril Drill SX-R226" },
            ServiceProvider = services.Object
        });

        result.ProfitPerHour.Should().Be(38_060);
        result.Message.Should().Be("Forge Mithril Drill SX-R326, takes 3.2d");
        result.Breakdown.Steps.Take(4).Select(s => s.Text).Should().Equal(
            "Forge 1x Mithril Drill SX-R226 first (3.2d, 4.88M of materials) or buy it",
            "Craft 192x Enchanted Tungsten first (2.9M of materials) or buy it",
            "Buy 3x Enchanted Mithril",
            "Type /warp forge to get close.");
        result.Breakdown.Steps.Select(s => s.Number).Should().Equal(1, 2, 3, 4, 5, 6, 7, 8);
        result.Breakdown.RequiredItems.Select(i => (i.ItemTag, i.Name, i.EstimatedPrice)).Should().Equal(
            ("MITHRIL_DRILL_1", "Mithril Drill SX-R226", 10_500_000), ("ENCHANTED_TUNGSTEN", "Enchanted Tungsten", 3_134_008), ("ENCHANTED_MITHRIL", "Enchanted Mithril", 6_593));
        result.Details.Should().Contain("Mithril Drill SX-R226 x1 (10.5M)").And.NotContain("MITHRIL_DRILL_1");
    }

    private sealed class CachedProfile(int tier) : ProfileForgeClient(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), Microsoft.Extensions.Logging.Abstractions.NullLogger<ProfileForgeClient>.Instance)
    {
        public override ForgeData GetForgeDataIfCached(string playerId, string profile, Guid profileId = default) => new() { HotMLevel = tier };
    }

    private static async Task<List<string>> Served(int profileTier, ExtractedInfo info)
    {
        var api = new Mock<IForgeApi>();
        api.Setup(a => a.GetAllForgeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => new List<int> { 4, 6, 8 }.Select(t => new ForgeFlip
        {
            CraftData = new ProfitableCraft { ItemId = $"T{t}", SellPrice = 2_000, CraftCost = 1_000, Volume = 1 },
            Duration = 3600, RequiredHotMLevel = t, ProfitPerHour = 1_000
        }).ToList());
        var flips = await new ForgeFlipService(api.Object, new CachedProfile(profileTier)).GetForgeFlips("uuid", info);
        return flips.Select(f => f.CraftData.ItemId).OrderBy(i => i).ToList();
    }

    [Test]
    public async Task ForgeFlips_UseTheHigherOfProfileDataAndMenuReading()
    {
        var info = new ExtractedInfo { CurrentProfileId = Profile };
        info.HotmTiers[Profile] = new HotmTierReading { Tier = 6 };

        (await Served(5, info)).Should().Equal("T4", "T6");
        (await Served(8, info)).Should().Equal("T4", "T6", "T8");
        (await Served(5, new ExtractedInfo())).Should().Equal("T4");
    }

    [Test]
    public async Task ForgeFlips_TheOlderFieldNeverRaisesTheProfileTier_ButStandsInWithoutOne()
    {
        var info = new ExtractedInfo { CurrentProfileId = Profile, HeartOfTheMountain = new HeartOfThe { Tier = 8 } };

        (await Served(5, info)).Should().Equal("T4");
        (await Served(0, info)).Should().Equal("T4", "T6", "T8");
    }

    [Test]
    public void HotmRequirement_ReadsTheProfilesMenuTier()
    {
        var info = new ExtractedInfo { CurrentProfileId = Profile };
        info.HotmTiers[Profile] = new HotmTierReading { Tier = 4 };

        var evaluated = RequirementEvaluator.Evaluate([TaskRequirement.HeartOfTheMountain(5), TaskRequirement.HeartOfTheMountain(4)], new RequirementContext(null, info));

        evaluated.Select(r => r.Met).Should().Equal(false, true);
    }

    // ── Kat ──

    [Test]
    public async Task Kat_RunningUpgrade_IsNotDueUntilItEnds_ThenACollectDueSinceThen()
    {
        var state = State();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = true, KatEnd = Now.AddHours(1), ItemName = "Bee" };

        var running = (await Provider.Evaluate(Context(state), default)).Single(i => i.Kind == PassiveSlotProvider.Kat);
        var ended = (await Provider.Evaluate(Context(state, now: Now.AddHours(1).AddSeconds(1)), default)).Single(i => i.Kind == PassiveSlotProvider.Kat);

        running.Id.Should().Be("kat:busy");
        running.IsDue(Now).Should().BeFalse();
        running.DueAt.Should().Be(Now.AddHours(1));
        ended.Id.Should().Be("kat:collect");
        ended.Type.Should().Be(RecommendationTypes.Collect);
        ended.IsDue(Now.AddHours(1).AddSeconds(1)).Should().BeTrue();
    }

    [Test]
    public async Task Kat_RunningUpgrade_SetsThePlansNextEventToItsEnd_AndStaysOutOfTheDueChecklist()
    {
        var (engine, contexts, _, _) = Engine(Provider);
        contexts.States[Player].ExtractedInfo.KatStatus = new KatStatus { IsKatActive = true, KatEnd = Now.AddMinutes(30), ItemName = "Bee" };

        var plan = await engine.GetPlan(Player, default);

        plan.NextEventAt.Should().Be(Now.AddMinutes(30));
        plan.Checklist.Where(i => i.Kind == PassiveSlotProvider.Kat).Should().OnlyContain(i => !i.IsDue(Now));
    }

    [Test]
    public async Task KatChat_CountsFromTheMessageTime_NotFromNow()
    {
        var received = DateTime.UtcNow.AddMinutes(-20);
        var args = new UpdateArgs
        {
            currentState = new StateObject(),
            msg = new UpdateMessage { ReceivedAt = received, ChatBatch = ["[NPC] Kat: You can pick it up in 59 minutes 22 seconds"] }
        };

        await new KatChatListener().Process(args);

        args.currentState.ExtractedInfo.KatStatus.KatEnd.Should().Be(received.AddMinutes(59).AddSeconds(22));
    }

    [Test]
    public async Task KatChat_ComeBackLineAlone_DoesNotThrow_AndMarksKatBusy()
    {
        var args = new UpdateArgs
        {
            currentState = new StateObject(),
            msg = new UpdateMessage { ChatBatch = ["[NPC] Kat: Come back in 1 hour to pick it up!"] }
        };

        await new KatChatListener().Process(args);

        args.currentState.ExtractedInfo.KatStatus.IsKatActive.Should().BeTrue();
        args.currentState.ExtractedInfo.KatStatus.KatEnd.Should().BeCloseTo(DateTime.UtcNow.AddHours(1), TimeSpan.FromSeconds(2));
    }

    [Test]
    public async Task KatChat_TimerOfANewUpgradeWithoutTheStartLine_DoesNotKeepTheOldPetName()
    {
        var state = new StateObject();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = false, ItemName = "Bee" };
        var args = new UpdateArgs { currentState = state, msg = new UpdateMessage { ChatBatch = ["[NPC] Kat: You can pick it up in 59 minutes 22 seconds"] } };

        await new KatChatListener().Process(args);

        state.ExtractedInfo.KatStatus.IsKatActive.Should().BeTrue();
        state.ExtractedInfo.KatStatus.ItemName.Should().BeEmpty();
        var kat = (await Provider.Evaluate(Context(state), default)).Single(i => i.Kind == PassiveSlotProvider.Kat);
        kat.Title.Should().Be("Kat is upgrading your pet");
    }

    [Test]
    public async Task KatChat_TimerWhileKatWasAlreadyBusy_KeepsThePetName()
    {
        var state = new StateObject();
        state.ExtractedInfo.KatStatus = new KatStatus { IsKatActive = true, ItemName = "Bee" };
        var args = new UpdateArgs { currentState = state, msg = new UpdateMessage { ChatBatch = ["[NPC] Kat: You can pick it up in 10 minutes"] } };

        await new KatChatListener().Process(args);

        state.ExtractedInfo.KatStatus.ItemName.Should().Be("Bee");
    }

    [Test]
    public async Task PetSitterMenu_WithNoItemsList_IsReadAsIdle()
    {
        var state = State();
        var args = new MockedUpdateArgs { currentState = state, msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = Player, Chest = new ChestView { Name = "Pet Sitter", Items = null } } };
        args.AddService<Microsoft.Extensions.Logging.ILogger<KatInventoryListener>>(Microsoft.Extensions.Logging.Abstractions.NullLogger<KatInventoryListener>.Instance);

        await new KatInventoryListener().Process(args);

        state.ExtractedInfo.KatStatus.IsKatActive.Should().BeFalse();
    }

    [Test]
    public async Task PetSitterMenu_WithoutAPet_MeansKatIsIdle_AndAStartIsRecommended()
    {
        var state = State();
        var args = new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage { Kind = UpdateMessage.UpdateKind.INVENTORY, PlayerId = Player, Chest = new ChestView { Name = "Pet Sitter", Items = Sample("petSitter", 0) } }
        };
        args.AddService<Microsoft.Extensions.Logging.ILogger<KatInventoryListener>>(Microsoft.Extensions.Logging.Abstractions.NullLogger<KatInventoryListener>.Instance);
        await new KatInventoryListener().Process(args);

        var kat = (await Provider.Evaluate(Context(state), default)).Single(i => i.Kind == PassiveSlotProvider.Kat);

        state.ExtractedInfo.KatStatus.IsKatActive.Should().BeFalse();
        kat.Id.Should().Be("kat:start");
    }
}
