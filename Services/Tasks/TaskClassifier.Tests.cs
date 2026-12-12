using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using NUnit.Framework;
using Period = Coflnet.Sky.PlayerState.Services.TrackedProfitService.Period;

namespace Coflnet.Sky.PlayerState.Tasks;

public class TaskClassifierTests
{
    private static readonly TaskRegistry Registry = new();
    private static readonly TaskClassifier Classifier = new(Registry);

    // ── Parity with MethodTask.FindMatchingPeriods ──

    /// <summary>
    /// Whatever the classifier attributes a window to must be a task whose
    /// FindMatchingPeriods matches the same window, for every registered task's
    /// own fingerprint. This pins the classifier to the existing detection rules.
    /// </summary>
    [Test]
    public void ClassificationAgreesWithFindMatchingPeriods_ForEveryTaskFingerprint()
    {
        foreach (var task in Registry.MethodTasks)
        {
            var sig = task.GetDetectionSignature();
            if (sig.Locations.Count == 0)
                continue; // tasks without location can't build an unambiguous fixture
            var items = new Dictionary<string, int>();
            foreach (var tag in sig.DetectionItems.Take(2))
                items[tag] = 10;
            // These methods require corroborating positive loot. A single detection tag can be a purchase or another activity.
            switch (task)
            {
                case SpookyCandyTask: items["GREEN_CANDY"] = 20; break;
                case DefendJerrysWorkshopTask: items["WHITE_GIFT"] = 20; break;
                case KeyGuardianTask: items["FLAWED_AMETHYST_GEM"] = 32 * items["JUNGLE_KEY"]; break;
                case AshfangTask: items["BLAZE_ROD"] = 200; break;
                case NetherrackMiningTask: items["ENCHANTED_NETHERRACK"] = 500; break;
            }
            if (sig.RequireShardItems && !items.Keys.Any(k => k.StartsWith("SHARD_")))
                items["SHARD_TESTFIXTURE"] = 10;
            if (items.Count == 0)
                items["SOME_GENERIC_ITEM"] = 10; // location-only task, needs >=5 items
            var location = sig.Locations.First();

            var classification = Classifier.Classify(location, items, 10);

            classification.Should().NotBeNull($"the fingerprint of {sig.MethodName} should classify to something");
            // the attributed task must consider this window one of its own periods
            var attributed = Registry.MethodTasks.First(t => t.GetDetectionSignature().MethodName == classification.TaskName);
            var period = new Period
            {
                Location = location,
                ItemsCollected = items,
                StartTime = new DateTime(2025, 7, 24, 12, 0, 0),
                EndTime = new DateTime(2025, 7, 24, 12, 10, 0),
                PlayerUuid = "test"
            };
            var matched = attributed.FindMatchingPeriodsForAggregation(new TaskParams
            {
                TestTime = period.EndTime,
                LocationProfit = new() { { location, [period] } }
            });
            matched.Should().NotBeEmpty(
                $"{classification.TaskName} was attributed a window at {location} its own detection rules do not match");
        }
    }

    // ── Tie breaking ──

    [Test]
    public void SpookyBaitAtTheBayou_BeatsAMatchingLocationOnlyTask()
    {
        // Bayou Fishing is location-only: the spent Spooky Bait is item evidence, so Spooky Fishing wins over it
        var items = new Dictionary<string, int> { { "SPOOKY_BAIT", -8 }, { "RAW_FISH", 100 } };
        var result = Classifier.Classify("Backwater Bayou", items, 15);
        result.Should().NotBeNull();
        result.TaskName.Should().Be("Spooky Fishing (Backwater Bayou)");
        result.ItemMatched.Should().BeTrue();
    }

    [Test]
    public void ShardCatch_GoesToHuntingVariant()
    {
        var items = new Dictionary<string, int> { { "SHARD_STRIDER_SURFER", 12 }, { "RAW_FISH", 50 } };
        var result = Classifier.Classify("Backwater Bayou", items, 15);
        result.Should().NotBeNull();
        // ExcludeShardItems disqualifies the regular variants, the hunting variant requires shards
        result.TaskName.Should().Be("Bayou Fishing (Hunting)");
    }

    [Test]
    public void NoShard_GoesToRegularVariant()
    {
        var items = new Dictionary<string, int> { { "RAW_FISH", 80 } };
        var result = Classifier.Classify("Backwater Bayou", items, 15);
        result.Should().NotBeNull();
        result.TaskName.Should().Be("Bayou Fishing");
    }

    [Test]
    public void MostValuableMatchedItems_WinAmongItemMatches()
    {
        // both magma core and flaming worm tasks can match at the Precursor Remnants
        var items = new Dictionary<string, int> { { "MAGMA_CORE", 10 }, { "WORM_MEMBRANE", 10 } };
        var prices = new Dictionary<string, double> { { "MAGMA_CORE", 100_000 }, { "WORM_MEMBRANE", 1_000 } };
        var result = Classifier.Classify("Precursor Remnants", items, 15, prices: prices);
        result.Should().NotBeNull();
        result.TaskName.Should().Be("Magma Core Fishing");

        prices = new Dictionary<string, double> { { "MAGMA_CORE", 1_000 }, { "WORM_MEMBRANE", 100_000 } };
        result = Classifier.Classify("Precursor Remnants", items, 15, prices: prices);
        result.TaskName.Should().Be("Flaming Worm Fishing");
    }

    [Test]
    public void ClaimedTask_WinsAnyTieItMatches()
    {
        var items = new Dictionary<string, int> { { "HOTSPOT_CATCH", 8 }, { "RAW_FISH", 100 } };
        var result = Classifier.Classify("Backwater Bayou", items, 15, claimedTask: "Bayou Fishing");
        result.Should().NotBeNull();
        result.TaskName.Should().Be("Bayou Fishing", "the player explicitly claimed the plain variant");
    }

    [Test]
    public void ClaimedTaskThatDoesNotMatch_IsIgnored()
    {
        var items = new Dictionary<string, int> { { "RAW_FISH", 80 } };
        var result = Classifier.Classify("Backwater Bayou", items, 15, claimedTask: "Thyst Mining");
        result.Should().NotBeNull();
        result.TaskName.Should().Be("Bayou Fishing", "a claim only biases tasks whose rules actually match");
    }

    // ── Minimum signal ──

    [Test]
    public void TooShortWindow_ReturnsNull()
    {
        var items = new Dictionary<string, int> { { "RAW_FISH", 80 } };
        Classifier.Classify("Backwater Bayou", items, 2.5).Should().BeNull();
    }

    [Test]
    public void LocationOnlyMatchWithFewItems_ReturnsNull()
    {
        var items = new Dictionary<string, int> { { "RAW_FISH", 3 } };
        Classifier.Classify("Backwater Bayou", items, 15).Should().BeNull();
    }

    [Test]
    public void DetectionItemHitWithFewItems_StillClassifies()
    {
        var items = new Dictionary<string, int> { { "GRIFFIN_FEATHER", 2 } };
        var result = Classifier.Classify("Ruins", items, 15);
        result.Should().NotBeNull("a detection item hit is strong evidence even at low counts");
        result.TaskName.Should().Be("Diana");
    }

    [Test]
    public void NoItems_ReturnsNull()
    {
        Classifier.Classify("Backwater Bayou", new Dictionary<string, int>(), 15).Should().BeNull();
        Classifier.Classify("Backwater Bayou", null, 15).Should().BeNull();
    }

    [Test]
    public void UnknownLocationWithoutItemEvidence_ReturnsNull()
    {
        var items = new Dictionary<string, int> { { "COBBLESTONE", 100 } };
        Classifier.Classify("Private Island", items, 15).Should().BeNull();
    }

    // ── Registry integrity for classification keys ──

    [Test]
    public void MethodNamesAreUniqueAcrossRegistry()
    {
        var duplicates = Registry.MethodTasks
            .Select(t => t.GetDetectionSignature().MethodName)
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        duplicates.Should().BeEmpty("MethodName is the classification and aggregation key");
    }

    /// <summary>
    /// A real Lotus Atoll lily-pad session (Ekwav's reference sample) classifies to the
    /// new task rather than a region-only Galatea tracker.
    /// </summary>
    [Test]
    public void LotusAtoll_SampleClassifiesToLotusAtoll()
    {
        var items = new Dictionary<string, int> { { "LOTUS", 57 }, { "WATER_LILY", 64 }, { "SHARD_LOTUS_FISH", 22 } };
        var classification = Classifier.Classify("Lotus Atoll", items, 5);
        classification.Should().NotBeNull();
        classification!.TaskName.Should().Be("Lotus Atoll");
    }

    // ── Zone-to-island matching (SkyblockZones) ──
    // The scoreboard reports the sub-zone ("Jungle", "Goblin Holdout", "Dwarven Village", ...),
    // never the island name, for most islands - these pin the classifier to matching a task's
    // island-level Locations (e.g. ["Crystal Hollows"]) against that sub-zone.

    [Test]
    public void JungleZone_WithSludgeJuice_DetectsSludgeMining()
    {
        var items = new Dictionary<string, int> { { "SLUDGE_JUICE", 20 } };
        var result = Classifier.Classify("Jungle", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Sludge Mining",
            "Sludge Juice is mined in the Jungle sub-zone of the Crystal Hollows, not the Dwarven Mines");
    }

    [Test]
    public void GoblinHoldoutZone_MatchesTaskWithCrystalHollowsIslandLocation()
    {
        // ScathaMiningTask declares Locations = ["Crystal Hollows"] only (no sub-zones); the
        // classifier must still attribute a Goblin Holdout (a Crystal Hollows sub-zone) window
        // to it via the zone-to-island map instead of requiring an exact string match.
        var items = new Dictionary<string, int> { { "PET_SCATHA", 2 } };
        var result = Classifier.Classify("Goblin Holdout", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Scatha Mining");
    }

    [Test]
    public void DwarvenVillageZone_MatchesDwarvenMinesIslandLocation()
    {
        var items = new Dictionary<string, int> { { "COAL", 50 } };
        var result = Classifier.Classify("Dwarven Village", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Coal Mining");
    }

    // ── currentIsland (tab list) fallback: only for zones the static map can't resolve, and only
    // when fresh - received while the player was actually in the current zone: at/after
    // CurrentLocationSince (zone start) and confirmed by a scoreboard update at/after it, i.e.
    // at/before CurrentLocationSeenAt (see TaskClassifier.Classify). The tab list is sent far less
    // often than the scoreboard, so CurrentIsland can be stale (production logs, player Ekwav: zone
    // "Your Island" seen 9x while the last tab Area was still "Torrhus Canyon"/Galatea from before
    // the player left for their private island).

    [Test]
    public void StaleCurrentIsland_AmbiguousZone_DoesNotMatch()
    {
        // "Your Island" is deliberately ambiguous/unmapped (SkyblockZones.AmbiguousZones), so the
        // classifier would otherwise fall back to currentIsland. No MethodTask lists the literal
        // island name "Galatea" (all its mob tasks key off specific sub-zones instead), so
        // ScathaMiningTask (Locations = ["Crystal Hollows"]) + a stale "Crystal Hollows" tab
        // reading is the equivalent real fixture for the exact same bug.
        var items = new Dictionary<string, int> { { "PET_SCATHA", 2 } };
        var currentLocationSince = new DateTime(2025, 7, 24, 12, 10, 0);
        var currentLocationSeenAt = currentLocationSince.AddMinutes(10);
        var staleCurrentIslandAt = currentLocationSince.AddMinutes(-5); // tab reading predates the move to "Your Island"

        var result = Classifier.Classify("Your Island", items, 10,
            currentIsland: "Crystal Hollows", currentIslandAt: staleCurrentIslandAt,
            currentLocationSince: currentLocationSince, currentLocationSeenAt: currentLocationSeenAt);

        // "Your Island" now always falls back to the hidden "Private Island Activity" catch-all
        // (HiddenTasks.cs, section D) when nothing item-matches - if the stale tab reading had
        // wrongly been used, PET_SCATHA would have item-matched Scatha Mining instead.
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Private Island Activity",
            "a stale tab-reported island must not be used to match an ambiguous zone");
    }

    [Test]
    public void TabForNewZoneArrivingAfterLastConfirmationOfOldZone_DoesNotMatchOldFragment()
    {
        // The tab can arrive for the NEW island before the scoreboard even shows the new zone - a
        // fragment still being flushed for the OLD (ambiguous) zone must not pick up that new tab
        // reading just because it is "fresh" by naive at/after-start standards: it must also have
        // been confirmed by a scoreboard update of the OLD zone at/after it arrived.
        var items = new Dictionary<string, int> { { "PET_SCATHA", 2 } };
        var currentLocationSince = new DateTime(2025, 7, 24, 12, 10, 0);
        var currentLocationSeenAt = currentLocationSince.AddMinutes(5); // last scoreboard confirmation of the OLD zone
        var tabForNewIslandAt = currentLocationSeenAt.AddMinutes(1);    // tab arrived AFTER that last confirmation

        var result = Classifier.Classify("Your Island", items, 10,
            currentIsland: "Crystal Hollows", currentIslandAt: tabForNewIslandAt,
            currentLocationSince: currentLocationSince, currentLocationSeenAt: currentLocationSeenAt);

        // See StaleCurrentIsland_AmbiguousZone_DoesNotMatch - "Your Island" now falls back to the
        // hidden "Private Island Activity" catch-all instead of null.
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Private Island Activity",
            "a tab reading that arrived after the old zone's last confirmation belongs to the new zone, not this fragment");
    }

    [Test]
    public void FreshCurrentIsland_AmbiguousZone_StillMatches()
    {
        // Same fixture as above, but the tab reading arrived while the player was confirmed to be
        // in the current zone (at/after it started, at/before it was last confirmed) - the fallback
        // must still work in this (the normal, intended) case.
        var items = new Dictionary<string, int> { { "PET_SCATHA", 2 } };
        var currentLocationSince = new DateTime(2025, 7, 24, 12, 10, 0);
        var freshCurrentIslandAt = currentLocationSince.AddMinutes(1);
        var currentLocationSeenAt = currentLocationSince.AddMinutes(10);

        var result = Classifier.Classify("Your Island", items, 10,
            currentIsland: "Crystal Hollows", currentIslandAt: freshCurrentIslandAt,
            currentLocationSince: currentLocationSince, currentLocationSeenAt: currentLocationSeenAt);

        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Scatha Mining");
    }

    [Test]
    public void CurrentIsland_NeverOverridesAZoneTheMapAlreadyResolves()
    {
        // "Village" resolves unambiguously to "Hub" via the static map (not ambiguous/unmapped),
        // so a currentIsland fallback - fresh or not - must never be consulted for it, even though
        // it doesn't match any Hub-only task's Locations here.
        var items = new Dictionary<string, int> { { "PET_SCATHA", 2 } };
        var currentLocationSince = new DateTime(2025, 7, 24, 12, 10, 0);
        var freshCurrentIslandAt = currentLocationSince.AddMinutes(1);
        var currentLocationSeenAt = currentLocationSince.AddMinutes(10);

        var result = Classifier.Classify("Village", items, 10,
            currentIsland: "Crystal Hollows", currentIslandAt: freshCurrentIslandAt,
            currentLocationSince: currentLocationSince, currentLocationSeenAt: currentLocationSeenAt);

        // "Village" is now a literal zone the hidden "Hub Trading" catch-all matches directly
        // (HiddenTasks.cs, section D) - what this regression actually pins is that the fresh
        // currentIsland fallback is never consulted for it, so PET_SCATHA never item-matches
        // Scatha Mining (which would only happen if Village had wrongly resolved to Crystal Hollows).
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Hub Trading",
            "Village already resolves to Hub via the static map, so Crystal Hollows tasks must not match it");
    }

    // ── Same fixtures phrased against "Dragon's Lair" (Crystal Hollows AND Galatea - the exact
    // ambiguous zone named in the finding this pins down), covering all three CollectionListener
    // scenarios that feed CurrentLocationSince/CurrentLocationSeenAt into Classify. ──

    [Test]
    public void DragonsLair_TabReceivedMidStay_ThenFlushWithoutNewTab_StillResolvedViaIsland()
    {
        // (a) the tab island was read once, mid-stay in the ambiguous zone; a later 5-minute
        // same-zone flush (CollectionListener.StoreLocationProfit) bumps CurrentLocationSeenAt to
        // the flush time WITHOUT a new tab arriving - the earlier tab reading must still apply
        // since it falls within [CurrentLocationSince, CurrentLocationSeenAt].
        var items = new Dictionary<string, int> { { "PET_SCATHA", 2 } };
        var currentLocationSince = new DateTime(2025, 7, 24, 12, 0, 0);
        var tabReceivedMidStayAt = currentLocationSince.AddMinutes(2);
        var currentLocationSeenAt = currentLocationSince.AddMinutes(5); // the 5-min flush, no new tab since

        var result = Classifier.Classify("Dragon's Lair", items, 10,
            currentIsland: "Crystal Hollows", currentIslandAt: tabReceivedMidStayAt,
            currentLocationSince: currentLocationSince, currentLocationSeenAt: currentLocationSeenAt);

        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Scatha Mining");
    }

    [Test]
    public void DragonsLair_TabForNewIslandArrivesAfterOldZonesLastScoreboard_DoesNotApplyToOldFragment()
    {
        // (b) the tab for a NEW island can arrive before the scoreboard even shows the new zone -
        // if that tab reading is AFTER the old (ambiguous) zone's last scoreboard confirmation, the
        // old zone's fragment must not be classified using it.
        var items = new Dictionary<string, int> { { "PET_SCATHA", 2 } };
        var currentLocationSince = new DateTime(2025, 7, 24, 12, 0, 0);
        var currentLocationSeenAt = currentLocationSince.AddMinutes(5); // last scoreboard update of the OLD zone
        var tabForNewIslandAt = currentLocationSeenAt.AddMinutes(1);

        var result = Classifier.Classify("Dragon's Lair", items, 10,
            currentIsland: "Crystal Hollows", currentIslandAt: tabForNewIslandAt,
            currentLocationSince: currentLocationSince, currentLocationSeenAt: currentLocationSeenAt);

        result.Should().BeNull(
            "a tab reading that arrived after this zone's last scoreboard confirmation belongs to the next zone, not this fragment");
    }

    [Test]
    public void DragonsLair_TabFromBeforeEnteringZone_IsIgnored()
    {
        // (c) a tab reading from before the player even arrived at the current zone must not apply.
        var items = new Dictionary<string, int> { { "PET_SCATHA", 2 } };
        var currentLocationSince = new DateTime(2025, 7, 24, 12, 0, 0);
        var currentLocationSeenAt = currentLocationSince.AddMinutes(5);
        var tabFromBeforeArrivalAt = currentLocationSince.AddMinutes(-1);

        var result = Classifier.Classify("Dragon's Lair", items, 10,
            currentIsland: "Crystal Hollows", currentIslandAt: tabFromBeforeArrivalAt,
            currentLocationSince: currentLocationSince, currentLocationSeenAt: currentLocationSeenAt);

        result.Should().BeNull("a tab reading from before the player entered this zone must not classify it");
    }

    // ── Derived tasks (shared detection, no classification tie) ──
    // Regression for: "Sludge Mining" and "Sludge Mining (Gem Mixture)" both matched on
    // SLUDGE_JUICE in the Jungle; the alphabetical tie-break meant "Sludge Mining" always won and
    // the Gem Mixture variant never got its own doers/community data. DerivedFrom takes it out of
    // the tie entirely instead of hoping it wins.

    [Test]
    public void SludgeMiningGemMixture_NeverCompetesForClassification()
    {
        // Even with BOTH tasks' detection items present, the derived task must never be returned -
        // only its primary "Sludge Mining" is a valid classification target.
        var items = new Dictionary<string, int> { { "SLUDGE_JUICE", 40 }, { "GEMSTONE_MIXTURE", 5 } };
        var result = Classifier.Classify("Jungle", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Sludge Mining");
        result.TaskName.Should().NotBe("Sludge Mining (Gem Mixture)");
    }

    [Test]
    public void GetDerivedTaskNames_ReturnsGemMixtureVariant_ForSludgeMining()
    {
        var derived = Classifier.GetDerivedTaskNames("Sludge Mining");
        derived.Should().Contain("Sludge Mining (Gem Mixture)",
            "players mining Sludge Juice should count as doing the Gem Mixture variant too");
    }

    [Test]
    public void GetDerivedTaskNames_EmptyForTaskWithNoDerivedVariants()
    {
        Classifier.GetDerivedTaskNames("Bayou Fishing").Should().BeEmpty();
        Classifier.GetDerivedTaskNames(null).Should().BeEmpty();
        Classifier.GetDerivedTaskNames("Not A Real Task").Should().BeEmpty();
    }

    // ── Floor/tier specific dungeon and Kuudra locations (2026-09 "80% of coin value went
    // unclassified" investigation): a bare island-level Location used to make every floor/tier task
    // match every floor/tier's periods, with the alphabetical tie-break always picking M4/whichever
    // sorts first - see DungeonTasks.cs/KuudraTasks.cs. ──

    [Test]
    public void CatacombsM7Zone_WithGenericItems_ClassifiesToM7Only()
    {
        var items = new Dictionary<string, int> { { "ESSENCE_WITHER", 10 } };
        var result = Classifier.Classify("The Catacombs (M7)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("M7");
    }

    [Test]
    public void CatacombsM5Zone_WithGenericItems_ClassifiesToM5Only()
    {
        var items = new Dictionary<string, int> { { "ESSENCE_WITHER", 10 } };
        var result = Classifier.Classify("The Catacombs (M5)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("M5");
    }

    [Test]
    public void KuudraT4Zone_WithGenericItems_ClassifiesToKuudraT4Only()
    {
        var items = new Dictionary<string, int> { { "ATTRIBUTE_SHARD", 5 } };
        var result = Classifier.Classify("Kuudra's Hollow (T4)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Kuudra T4");
    }

    [Test]
    public void CatacombsFloor7NormalMode_ClassifiesToF7()
    {
        // Normal-mode Floor 7 now has its own task (F1Task..F7Task, DungeonTasks.cs) distinct from
        // Master Mode M7 - previously this zone had no matching task at all.
        var items = new Dictionary<string, int> { { "ESSENCE_WITHER", 10 } };
        var result = Classifier.Classify("The Catacombs (F7)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("F7");
    }

    [Test]
    public void CatacombsF6Zone_WithRewardChestDrops_ClassifiesToF6()
    {
        // F6 is location-only (no DetectionItems), so it needs the classifier's generic >=5 items
        // signal, same as any other location-only task.
        var items = new Dictionary<string, int> { { "ENCHANTED_BOOK", 3 }, { "RECOMBOBULATOR_3000", 2 } };
        var result = Classifier.Classify("The Catacombs (F6)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("F6");
    }

    [Test]
    public void DungeonHubClaimResolvedToM3_ClassifiesToM3()
    {
        // Simulates CollectionListener.StoreLocationProfit already having resolved a "Dungeon Hub"
        // reward-claim period back to "The Catacombs (M3)" via Tasks.DungeonRewardAttribution -
        // the classifier itself only ever sees the resolved location.
        var items = new Dictionary<string, int> { { "ESSENCE_WITHER", 40 } };
        var result = Classifier.Classify("The Catacombs (M3)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("M3");
    }

    [Test]
    public void M7ZoneWithKismetFeatherConsumed_ClassifiesToM7()
    {
        var items = new Dictionary<string, int> { { "ESSENCE_WITHER", 40 }, { "KISMET_FEATHER", -2 } };
        var result = Classifier.Classify("The Catacombs (M7)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("M7");
    }

    /// <summary>
    /// A purchase made in a dungeon floor zone never displaces the floor: the floor is real activity
    /// and the purchase is only accounting (production 2026-10: M7 runs with a Bazaar purchase in the
    /// window were classified "Bazaar Purchases").
    /// </summary>
    [Test]
    public void AuctionPurchaseInDungeonZone_StaysOnTheFloorTask()
    {
        var items = new Dictionary<string, int> { { "HYPERION", 1 }, { PseudoItems.AUCTION_PURCHASE, 970_000_000 } };
        var prices = new Dictionary<string, double> { { "HYPERION", 970_000_000 } };
        var result = Classifier.Classify("The Catacombs (M7)", items, 10, prices: prices);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("M7");
    }

    [Test]
    public void BazaarPurchase_DoesNotStealKuudraRun()
    {
        var items = new Dictionary<string, int> { { "BAZAAR_PURCHASE", 73_947_046 }, { "KUUDRA_TEETH", 1 }, { "TERROR_CHESTPLATE", 1 } };
        Classifier.Classify("Kuudra's Hollow (T2)", items, 5)!.TaskName.Should().Be("Kuudra T2");
    }

    [Test]
    public void BazaarPurchase_DoesNotStealM7ChestClaimWithKismet()
    {
        var items = new Dictionary<string, int>
        {
            { "BAZAAR_PURCHASE", 8_588_970 }, { "DUNGEON_CHEST_COST", -500_000 }, { "ENCHANTED_BOOK", 10 },
            { "ESSENCE_UNDEAD", 90 }, { "ESSENCE_WITHER", 70 }, { "KISMET_FEATHER", -5 }
        };
        Classifier.Classify("The Catacombs (M7)", items, 5, prices: new() { { "KISMET_FEATHER", 2_000_000 } })!.TaskName.Should().Be("M7");
    }

    [Test]
    public void M7ZoneWithOnlyAConsumedKismetAndChestCost_ClassifiesToM7()
    {
        var items = new Dictionary<string, int> { { "KISMET_FEATHER", -1 }, { "DUNGEON_CHEST_COST", -2_000_000 } };
        Classifier.Classify("The Catacombs (M7)", items, 5)!.TaskName.Should().Be("M7");
        Classifier.Classify("The Catacombs (M7)", new Dictionary<string, int> { { "KISMET_FEATHER", -1 } }, 5)!.TaskName.Should().Be("M7");
    }

    [Test]
    public void KismetFeatherOnOtherFloors_ClassifiesToThatFloor()
    {
        var items = new Dictionary<string, int> { { "KISMET_FEATHER", -1 }, { "ESSENCE_WITHER", 80 } };
        Classifier.Classify("The Catacombs (M5)", items, 5)!.TaskName.Should().Be("M5");
        Classifier.Classify("The Catacombs (F7)", items, 5)!.TaskName.Should().Be("F7");
    }

    [Test]
    public void ShortChestClaimWindow_ClassifiesToFloorOnlyWhenInstanceWindowsAreAllowed()
    {
        var items = new Dictionary<string, int> { { "DUNGEON_CHEST_COST", -2_000_000 }, { "ENCHANTED_BOOK", 4 }, { "ESSENCE_WITHER", 106 } };
        Classifier.Classify("The Catacombs (M7)", items, 36.0 / 60).Should().BeNull();
        Classifier.Classify("The Catacombs (M7)", items, 36.0 / 60, allowShortInstanceWindow: true)!.TaskName.Should().Be("M7");
        // a short window in an open world zone stays unclassified
        Classifier.Classify("Gold Mine", new() { { "GOLD_INGOT", 50 } }, 0.5, allowShortInstanceWindow: true).Should().BeNull();
    }

    [Test]
    public void ZeroCountEntries_DecideNothing()
    {
        Classifier.Classify("Kuudra's Hollow (T2)", new() { { "FISH_BAIT", 0 } }, 5).Should().BeNull();
    }

    [Test]
    public void PurchaseCoins_DoNotCountAsLocationOnlyActivity()
    {
        // 1000 coins spent must not satisfy a location-only task's "5 items collected" threshold
        Classifier.Classify("Gold Mine", new() { { "BAZAAR_PURCHASE", 1000 } }, 10)!.TaskName.Should().Be("Bazaar Purchases");
    }

    // ── New tasks discovered from unclassified production revenue (2026-09) ──

    [Test]
    public void TorrhusCanyonWithHelixLog_ClassifiesToHelixForaging()
    {
        var items = new Dictionary<string, int> { { "HELIX_LOG", 200 } };
        var result = Classifier.Classify("Torrhus Canyon", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Helix Foraging");
    }

    [Test]
    public void TangleburgWithFigLog_ClassifiesToFigForaging()
    {
        var items = new Dictionary<string, int> { { "FIG_LOG", 300 } };
        var result = Classifier.Classify("Tangleburg", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Fig Foraging");
    }

    [Test]
    public void TheMistWithVolta_ClassifiesToGhostTheMist()
    {
        var items = new Dictionary<string, int> { { "VOLTA", 20 } };
        var result = Classifier.Classify("The Mist", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Ghost (The Mist)");
    }

    [Test]
    public void TheMistWithShardGhost_ClassifiesToGhostHunting()
    {
        var items = new Dictionary<string, int> { { "SHARD_GHOST", 20 } };
        var result = Classifier.Classify("The Mist", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Ghost (Hunting)");
    }

    [Test]
    public void SmolderingTombWithBurningsoulShard_StillClassifiesToInfernoDemonlord()
    {
        // BlazeFarmingTask must not steal BurningsoulTask's classification.
        var items = new Dictionary<string, int> { { "SHARD_BURNINGSOUL", 5 } };
        var result = Classifier.Classify("Smoldering Tomb", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Inferno Demonlord");
    }

    [Test]
    public void SmolderingTombWithDerelictAshe_ClassifiesToBlazeSlayer()
    {
        var items = new Dictionary<string, int> { { "DERELICT_ASHE", 100 } };
        var result = Classifier.Classify("Smoldering Tomb", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Blaze Slayer");
    }

    // production 2026-10: Blaze Slayer periods of 189 s and longer got the task, every one under 180 s (and 33M profit among
    // them) got none, whatever it held - the classifier's 3 minute minimum
    [TestCase(173)]
    [TestCase(99)]
    [TestCase(60)]
    public void ShortSmolderingTombPeriodWithDerelictAshe_IsBlazeSlayer_ForThePeriodColumn(int seconds)
    {
        var items = new Dictionary<string, int> { { "BLAZE_ROD", 20 }, { "BLAZE_ASHES", 5 }, { "DERELICT_ASHE", 330 } };

        Classifier.Classify("Smoldering Tomb", items, seconds / 60.0, allowShortInstanceWindow: true).Should().BeNull("the live/session path keeps its minimum");
        Classifier.Classify("Smoldering Tomb", items, seconds / 60.0, allowShortInstanceWindow: true, allowShortItemMatch: true)!
            .TaskName.Should().Be("Blaze Slayer");
    }

    [Test]
    public void ShortPeriods_WithoutADetectionItemOrWithTooFewItems_StayUnclassified()
    {
        // zone alone is no evidence in a short window
        Classifier.Classify("Smoldering Tomb", new() { { "BLAZE_ROD", 40 } }, 2, allowShortInstanceWindow: true, allowShortItemMatch: true)
            .Should().BeNull();
        // a lone drop is not an activity either
        Classifier.Classify("Smoldering Tomb", new() { { "DERELICT_ASHE", 1 } }, 2, allowShortInstanceWindow: true, allowShortItemMatch: true)
            .Should().BeNull();
        // and a zone transit is too short whatever it holds
        Classifier.Classify("Smoldering Tomb", new() { { "DERELICT_ASHE", 50 } }, 10 / 60.0, allowShortInstanceWindow: true, allowShortItemMatch: true)
            .Should().BeNull();
    }

    [Test]
    public void GardenWithPestCountAndWheat_ClassifiesToWheatFarming()
    {
        var items = new Dictionary<string, int> { { "ENCHANTED_WHEAT", 50 } };
        var result = Classifier.Classify("The Garden  x3", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Wheat Farming");
    }

    [Test]
    public void RenamedPlotWithCarrot_ClassifiesToCarrotFarming()
    {
        var items = new Dictionary<string, int> { { "CARROT_ITEM", 40 } };
        var result = Classifier.Classify("Plot - Left Farm 2", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Carrot Farming");
    }

    [Test]
    public void GardenWithEnchantedPotato_ClassifiesToPotatoFarming()
    {
        var items = new Dictionary<string, int> { { "ENCHANTED_POTATO", 40 } };
        var result = Classifier.Classify("The Garden", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Potato Farming");
    }

    [Test]
    public void GardenMixedCrops_MoreCoinValueInMelons_ClassifiesToMelonFarming()
    {
        var items = new Dictionary<string, int> { { "ENCHANTED_WHEAT", 50 }, { "ENCHANTED_MELON", 50 } };
        var prices = new Dictionary<string, double> { { "ENCHANTED_WHEAT", 100 }, { "ENCHANTED_MELON", 10_000 } };
        var result = Classifier.Classify("The Garden", items, 10, prices: prices);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Melon Farming", "the matched-value tie-break picks the more valuable matched crop");
    }

    [Test]
    public void GardenWithBuilderCactus_ClassifiesToCactusFarming()
    {
        // Production tags the raw cactus drop as BUILDER_CACTUS, not the vanilla CACTUS item id.
        var items = new Dictionary<string, int> { { "BUILDER_CACTUS", 60 } };
        var result = Classifier.Classify("The Garden", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Cactus Farming");
    }

    [Test]
    public void GardenWithPestVinyl_StillClassifiesToPest()
    {
        // PEST_KILL/PESTERMINATOR were fabricated tags that never occur in production - PestTask now
        // detects on real pest drops (Pest Vinyls + rarer pest items, see PestEvidence in GardenTasks.cs).
        var items = new Dictionary<string, int> { { "VINYL_SLOW_AND_GROOVY", 1 }, { "LOCUST_LARVA", 2 } };
        var result = Classifier.Classify("The Garden", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Pest", "PestTask's own detection items must still win over the per-crop farming tasks");
    }

    // ── New tasks discovered from unclassified production revenue (2026-09-27) ──

    [Test]
    public void RampartsQuarryWithMithrilOre_ClassifiesToMithrilMining()
    {
        var items = new Dictionary<string, int> { { "MITHRIL_ORE", 400 }, { "TITANIUM_ORE", 40 } };
        var result = Classifier.Classify("Rampart's Quarry", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Mithril Mining");
    }

    [Test]
    public void GlaciteTunnelsWithGlacite_ClassifiesToGlaciteMining()
    {
        var items = new Dictionary<string, int> { { "GLACITE", 500 } };
        var result = Classifier.Classify("Glacite Tunnels", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Glacite Mining");
    }

    [Test]
    public void GlaciteTunnelsWithTungsten_StillClassifiesToTungstenMining()
    {
        var items = new Dictionary<string, int> { { "TUNGSTEN", 300 } };
        var result = Classifier.Classify("Glacite Tunnels", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Tungsten Mining");
    }

    [Test]
    public void GravelMinesWithFlint_ClassifiesToFlintMining()
    {
        var items = new Dictionary<string, int> { { "FLINT", 300 } };
        var result = Classifier.Classify("Gravel Mines", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Flint Mining");
    }

    [Test]
    public void MurkwaterLochWithMangroveLog_ClassifiesToMangroveForaging()
    {
        var items = new Dictionary<string, int> { { "MANGROVE_LOG", 300 } };
        var result = Classifier.Classify("Murkwater Loch", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Mangrove Foraging");
    }

    [Test]
    public void MurkwaterLochWithFigLog_StillClassifiesToFigForaging()
    {
        var items = new Dictionary<string, int> { { "FIG_LOG", 300 } };
        var result = Classifier.Classify("Murkwater Loch", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Fig Foraging");
    }

    [Test]
    public void StrongholdWithMagmaFish_ClassifiesToCrimsonFishing()
    {
        var items = new Dictionary<string, int> { { "MAGMA_FISH", 150 } };
        var result = Classifier.Classify("Stronghold", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Crimson Fishing");
    }

    [Test]
    public void TangleburgWithInvisibugShard_ClassifiesToInvisibugHunting()
    {
        var items = new Dictionary<string, int> { { "SHARD_INVISIBUG", 200 } };
        var result = Classifier.Classify("Tangleburg", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Invisibug (Hunting)");
    }

    // ── Hidden accounting tasks (HiddenTasks.cs / PseudoItems.cs) ──

    [Test]
    public void YourIsland_WithMinionProductAndEnchantedForm_ClassifiesToMinionCollection()
    {
        // "Your Island" is deliberately ambiguous/unmapped in SkyblockZones (AmbiguousZones), but
        // SkyblockZones.Matches checks a task's Locations against the exact zone string first, so
        // MinionCollectionTask's literal ["Your Island"] Locations still matches directly.
        var items = new Dictionary<string, int> { { "SLIME_BALL", 300 }, { "ENCHANTED_SLIME_BALL", 5 } };
        var result = Classifier.Classify("Your Island", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Minion Collection");
    }

    [Test]
    public void YourIsland_WithNonMinionItem_ClassifiesToPrivateIslandActivity()
    {
        // MinionCollectionTask always needs its own DetectionItems (never matches HYPERION), so a
        // non-minion item on the private island now falls back to the hidden "Private Island
        // Activity" catch-all (HiddenTasks.cs, section D) instead of going unclassified.
        var items = new Dictionary<string, int> { { "HYPERION", 1 } };
        var result = Classifier.Classify("Your Island", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Private Island Activity");
    }

    [Test]
    public void BazaarPurchase_DominatingWindow_ClassifiesToBazaarPurchases()
    {
        var items = new Dictionary<string, int> { { "BAZAAR_PURCHASE", 50_000_000 }, { "ENCHANTED_WHEAT", 2000 } };
        var prices = new Dictionary<string, double> { { "ENCHANTED_WHEAT", 200 } };
        var result = Classifier.Classify("Bazaar Alley", items, 10, prices: prices);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Bazaar Purchases", "50,000,000 coins spent beats the 400,000 matched grind value");
    }

    [Test]
    public void GardenGrindValue_BeatsSmallerBazaarPurchase_ClassifiesToWheatFarming()
    {
        var items = new Dictionary<string, int> { { "WHEAT", 3000 }, { "BAZAAR_PURCHASE", 20_000 } };
        var prices = new Dictionary<string, double> { { "WHEAT", 10 } };
        var result = Classifier.Classify("Plot - 3", items, 10, prices: prices);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Wheat Farming", "30,000 coins of grind value beats the 20,000 spent buying");
    }

    [Test]
    public void AuctionPurchase_DominatingWindow_ClassifiesToAuctionPurchases()
    {
        var items = new Dictionary<string, int> { { "AUCTION_PURCHASE", 973_000_000 }, { "HYPERION", 2 } };
        var result = Classifier.Classify("Village", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Auction Purchases");
    }

    // ── section B: DetectionSignature.MinLocationOnlyItems (2026-09-28 production log analysis) ──

    [Test]
    public void CatacombsF6Zone_WithOnlyTwoRewardChestItems_StillClassifiesToF6()
    {
        // A Catacombs floor zone is a dedicated instance that can only mean that one floor - unlike
        // a shared open-world zone, 2 items is already unambiguous evidence (BaseDungeonTask sets
        // MinLocationOnlyItems = 1).
        var items = new Dictionary<string, int> { { "SUPERBOOM_TNT", 2 } };
        var result = Classifier.Classify("The Catacombs (F6)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("F6");
    }

    [Test]
    public void SharedOpenWorldLocationOnlyTask_StillNeedsDefaultFiveItems()
    {
        // Contrast with CatacombsF6Zone_WithOnlyTwoRewardChestItems_StillClassifiesToF6 above -
        // BayouFishingTask keeps the default MinLocationOnlyItems (5).
        var items = new Dictionary<string, int> { { "COCONUT", 3 } };
        Classifier.Classify("Backwater Bayou", items, 10).Should().BeNull();
    }

    // ── section C: new/corrected tasks (2026-09-28 production log analysis) ──

    [Test]
    public void CryptsWithRevenantFlesh_ClassifiesToRevenantSlayer()
    {
        var items = new Dictionary<string, int> { { "ROTTEN_FLESH", 43 }, { "REVENANT_FLESH", 126 }, { "GOLD_INGOT", 89 } };
        var result = Classifier.Classify("Crypts", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Revenant Slayer",
            "GoldenGhoulTask also matches via GOLD_INGOT, but Revenant Slayer's higher Priority breaks the tie");
    }

    [Test]
    public void SoulCaveWithWolfToothAndHamsterWheel_ClassifiesToSvenSlayer()
    {
        var items = new Dictionary<string, int> { { "WOLF_TOOTH", 257 }, { "BONE", 36 }, { "HAMSTER_WHEEL", 12 }, { "LOG", 11 } };
        var result = Classifier.Classify("Soul Cave", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Sven Slayer");
    }

    [Test]
    public void BurningDesertWithTarantulaWeb_ClassifiesToTarantulaSlayerCrimsonIsle()
    {
        var items = new Dictionary<string, int> { { "STRING", 18 }, { "TARANTULA_WEB", 71 }, { "BURNING_EYE", 4 }, { "TOXIC_ARROW_POISON", 64 } };
        var result = Classifier.Classify("Burning Desert", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Tarantula Slayer (Crimson Isle)");
    }

    [Test]
    public void CourtyardWithGlowstoneDust_ClassifiesToMageOutlaw()
    {
        var items = new Dictionary<string, int> { { "GLOWSTONE_DUST", 30 }, { "ENCHANTED_GLOWSTONE_DUST", 1 }, { "SPELL_POWDER", 1 } };
        var result = Classifier.Classify("Courtyard", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Mage Outlaw");
    }

    [Test]
    public void TorrhusCanyonWithHoneycomb_ClassifiesToHoneycombGathering()
    {
        var items = new Dictionary<string, int> { { "HONEYCOMB", 81 }, { "ENCHANTED_HONEYCOMB", 3 }, { "SHARD_HONEYBUZZ", 2 } };
        var result = Classifier.Classify("Torrhus Canyon", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Honeycomb Gathering");
    }

    [Test]
    public void TorrhusHeightsWithTikiShards_ClassifiesToTikiHunting()
    {
        var items = new Dictionary<string, int> { { "SHARD_SHRIEKY_TIKI", 3 }, { "SHARD_SNEAKY_TIKI", 3 }, { "SHARD_CHEEKY_TIKI", 3 } };
        var result = Classifier.Classify("Torrhus Heights", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Tiki (Hunting)");
    }

    [Test]
    public void WestReachesWithMudwormShard_ClassifiesToMudwormHunting()
    {
        var items = new Dictionary<string, int> { { "SHARD_MUDWORM", 3 } };
        var result = Classifier.Classify("West Reaches", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Mudworm (Hunting)");
    }

    [Test]
    public void NorthReachesWithBirriesShardAndLushlilac_ClassifiesToBirriesHunting()
    {
        var items = new Dictionary<string, int> { { "SHARD_BIRRIES", 3 }, { "LUSHLILAC", 12 } };
        var result = Classifier.Classify("North Reaches", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Birries (Hunting)");
    }

    [Test]
    public void MurkwaterLochWithVinesapAndDeepRoot_ClassifiesToMangroveForaging()
    {
        var items = new Dictionary<string, int> { { "VINESAP", 6 }, { "DEEP_ROOT", 1 } };
        var result = Classifier.Classify("Murkwater Loch", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Mangrove Foraging");
    }

    [Test]
    public void UpperMinesWithTreasureHoarderShard_ClassifiesToTreasureHoarderHunting()
    {
        var items = new Dictionary<string, int> { { "SHARD_TREASURE_HOARDER", 4 }, { "STARFALL", 2 } };
        var result = Classifier.Classify("Upper Mines", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Treasure Hoarder (Hunting)");
    }

    [Test]
    public void GoblinBurrowsWithGoblinEgg_ClassifiesToGoblinFarming()
    {
        var items = new Dictionary<string, int> { { "GOBLIN_EGG", 3 }, { "GOBLIN_LEGGINGS", 1 } };
        var result = Classifier.Classify("Goblin Burrows", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Goblin Farming");
    }

    [Test]
    public void GreatIceWallWithGlaciteWalkerShard_ClassifiesToGlaciteWalkerHunting()
    {
        var items = new Dictionary<string, int> { { "SHARD_GLACITE_WALKER", 26 } };
        var result = Classifier.Classify("Great Ice Wall", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Glacite Walker (Hunting)");
    }

    [Test]
    public void DwarvenBaseCampWithTungsten_ClassifiesToTungstenMining()
    {
        var items = new Dictionary<string, int> { { "TUNGSTEN", 443 }, { "ENCHANTED_TUNGSTEN", 3 } };
        var result = Classifier.Classify("Dwarven Base Camp", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Tungsten Mining");
    }

    [Test]
    public void MinesOfDivanWithChestLoot_ClassifiesToCrystalHollowsPowderMining()
    {
        var items = new Dictionary<string, int> { { "HARD_STONE", 263 }, { "ENCHANTED_HARD_STONE", 5 }, { "TREASURITE", 2 }, { "PICKONIMBUS", 1 } };
        var result = Classifier.Classify("Mines of Divan", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Crystal Hollows Powder Mining");
    }

    [Test]
    public void MithrilDepositsWithChestLoot_ClassifiesToMithrilDepositsPowderMining()
    {
        var items = new Dictionary<string, int> { { "HARD_STONE", 200 }, { "WISHING_COMPASS", 3 } };
        var result = Classifier.Classify("Mithril Deposits", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Mithril Deposits Powder Mining",
            "the zone-specific task has higher Priority than the island-wide Crystal Hollows Powder Mining fallback");
    }

    [Test]
    public void MithrilDepositsGemstonesDominate_StillClassifiesToJadeMining_WithPrices()
    {
        var items = new Dictionary<string, int> { { "ROUGH_JADE_GEM", 900 }, { "FLAWED_JADE_GEM", 40 }, { "HARD_STONE", 100 } };
        var prices = new Dictionary<string, double> { { "ROUGH_JADE_GEM", 50 }, { "FLAWED_JADE_GEM", 400 }, { "HARD_STONE", 5 } };
        var result = Classifier.Classify("Mithril Deposits", items, 10, prices: prices);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Jade Mining", "900*50 + 40*400 = 61,000 matched value beats 100*5 = 500 for the powder mining task");
    }

    /// <summary>
    /// Documents current behavior only (not a guaranteed design invariant): without prices every
    /// matched candidate's matchedValue is 0 (PseudoItems.ClassifierWeight falls back to 0 with no
    /// price dict), so the tie-break falls through Priority (both default 0, equal) to alphabetical
    /// MethodName order - "Jade Mining" sorts before "Mithril Deposits Powder Mining" and happens to
    /// still win, but that is a naming coincidence, not something callers should rely on.
    /// </summary>
    [Test]
    public void MithrilDepositsGemstonesDominate_WithoutPrices_StillPicksJadeMiningAlphabetically()
    {
        var items = new Dictionary<string, int> { { "ROUGH_JADE_GEM", 900 }, { "FLAWED_JADE_GEM", 40 }, { "HARD_STONE", 100 } };
        var result = Classifier.Classify("Mithril Deposits", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Jade Mining");
    }

    [Test]
    public void TheGardenWithPestVinyl_ClassifiesToPest()
    {
        var items = new Dictionary<string, int> { { "VINYL_SLOW_AND_GROOVY", 1 }, { "LOCUST_LARVA", 2 } };
        var result = Classifier.Classify("The Garden", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Pest");
    }

    [Test]
    public void ObsidianSanctuaryWithMinerZombieShard_ClassifiesToMinerZombieHunting()
    {
        var items = new Dictionary<string, int> { { "SHARD_MINER_ZOMBIE", 81 }, { "ROTTEN_FLESH", 34 } };
        var result = Classifier.Classify("Obsidian Sanctuary", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Miner Zombie (Hunting)");
    }

    [Test]
    public void ObsidianSanctuaryWithObsidianAndNoShard_StillClassifiesToObsidianMining()
    {
        // Miner Zombie (Hunting) must only win when its own shard is present, not steal every
        // Obsidian Sanctuary period from Obsidian Mining.
        var items = new Dictionary<string, int> { { "OBSIDIAN", 120 }, { "ENCHANTED_OBSIDIAN", 3 } };
        var result = Classifier.Classify("Obsidian Sanctuary", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Obsidian Mining");
    }

    [Test]
    public void CritterSafariWithShard_ClassifiesToItsBiome_AndOtherPeriodsToCritterSafari()
    {
        // Foxtrot is a Forest biome critter; the broad "Critter Safari" only keeps what no biome claims
        var items = new Dictionary<string, int> { { "SHARD_FOXTROT", 3 } };
        var result = Classifier.Classify("Critter Safari", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Critter Safari: Forest");
        Classifier.Classify("Critter Safari", new Dictionary<string, int> { { "ESSENCE_SAFARI", 4 } }, 10)!.TaskName.Should().Be("Critter Safari");
    }

    /// <summary>
    /// Production 2026-10-03 (nameeagleismy): a Safari run period that also held 100 Helix Logs was
    /// classified as Helix Foraging, which matched the whole Torrhus island.
    /// </summary>
    [Test]
    public void CritterSafariWithHelixLogs_StaysInTheSafari()
    {
        var items = new Dictionary<string, int> { { "SHARD_BLOODBAT", 5 }, { "SHARD_HIDEONWALL", 3 }, { "HELIX_LOG", 100 } };
        // Bloodbat and Hideonwall are Haunted biome critters: the shards decide the biome, the logs never matter
        Classifier.Classify("Critter Safari", items, 10)!.TaskName.Should().Be("Critter Safari: Haunted");
        Classifier.Classify("Torrhus Heights", new() { { "HELIX_LOG", 100 } }, 10)!.TaskName.Should().Be("Helix Foraging");
        Classifier.Classify("Spring Path", new() { { "HELIX_LOG", 100 } }, 10)!.TaskName.Should().Be("Helix Foraging");
    }

    // ── section D: hidden accounting tasks for zones with no money making method (HiddenTasks.cs) ──

    [Test]
    public void VillageWithRawFish_PublicFishingTask_StillWinsOverHubTrading()
    {
        var items = new Dictionary<string, int> { { "RAW_FISH", 40 }, { "CLAY_BALL", 9 } };
        var result = Classifier.Classify("Village", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Water Fishing");
    }

    [Test]
    public void VillageWithUnrelatedItem_ClassifiesToHubTrading()
    {
        var items = new Dictionary<string, int> { { "GREEN_CANDY", 3 } };
        var result = Classifier.Classify("Village", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Hub Trading");
    }

    [Test]
    public void YourIslandWithNonMinionShard_ClassifiesToPrivateIslandActivity()
    {
        var items = new Dictionary<string, int> { { "SHARD_COCOALEECH", 256 } };
        var result = Classifier.Classify("Your Island", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Private Island Activity");
    }

    [Test]
    public void TheForgeWithSkeletonKey_ClassifiesToForgeClaims()
    {
        var items = new Dictionary<string, int> { { "SKELETON_KEY", 6 } };
        var result = Classifier.Classify("The Forge", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Forge Claims");
    }

    [Test]
    public void YourIslandWithMinionProduct_StillClassifiesToMinionCollection()
    {
        var items = new Dictionary<string, int> { { "CRUDE_GABAGOOL", 628 } };
        var result = Classifier.Classify("Your Island", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Minion Collection");
    }

    [Test]
    public void CommunityCenterAndWizardTower_LiteralMatch_ClassifyToHubTrading()
    {
        // "Community Center"/"Wizard Tower" stay in SkyblockZones.AmbiguousZones (shared with other
        // islands - see SkyblockZonesTests.AmbiguousZone_WithFormatCodeNoise_StillResolvesNull), but
        // Matches() checks a task's Locations against the exact zone string first, so the literal
        // entries on HubTradingTask still match directly (same trick as MinionCollectionTask/"Your Island").
        Classifier.Classify("Community Center", new() { { "GREEN_CANDY", 2 } }, 10)?.TaskName.Should().Be("Hub Trading");
        Classifier.Classify("Wizard Tower", new() { { "GREEN_CANDY", 2 } }, 10)?.TaskName.Should().Be("Hub Trading");
    }

    [Test]
    public void PlayerMuseumZone_CanonicalizesAndClassifiesToHubTrading()
    {
        var items = new Dictionary<string, int> { { "GREEN_CANDY", 2 } };
        var result = Classifier.Classify("LXMini's Museum", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Hub Trading");
    }

    [Test]
    public void Classify_TwoPseudoTagsNearIntMax_DoesNotOverflow()
    {
        var items = new Dictionary<string, int>
        {
            { PseudoItems.BAZAAR_PURCHASE, int.MaxValue - 1 },
            { PseudoItems.AUCTION_PURCHASE, int.MaxValue - 1 },
            { PseudoItems.DUNGEON_CHEST_COST, int.MinValue },
        };
        Assert.DoesNotThrow(() => Classifier.Classify("Catacombs", items, 30));
    }

    [Test]
    public void Diana_UnincorporatedWithAncientClaw_IsDiana()
        => Classifier.Classify("Unincorporated", new() { { "ANCIENT_CLAW", 500 } }, 10).Should().NotBeNull().And.Subject.As<Classification>().TaskName.Should().Be("Diana");

    [Test]
    public void Diana_BurrowChainPeriods_AllClassifyToTheSingleDianaTask()
    {
        // claws only, treasure only (gold + feathers) and a lone Harpy shard are the same activity
        Classifier.Classify("Hub", new() { { "ANCIENT_CLAW", 300 } }, 10)?.TaskName.Should().Be("Diana");
        Classifier.Classify("Hub", new() { { "ENCHANTED_GOLD", 12 }, { "GRIFFIN_FEATHER", 6 } }, 10)?.TaskName.Should().Be("Diana");
        Classifier.Classify("Ruins", new() { { "SHARD_HARPY", 3 } }, 10)?.TaskName.Should().Be("Diana");
        Classifier.Classify("Graveyard", new() { { "SHARD_SPHINX", 2 } }, 10)?.TaskName.Should().Be("Diana");
        // mixed period, claws far more valuable than gold: still the one task
        Classifier.Classify("Hub", new() { { "ANCIENT_CLAW", 300 }, { "ENCHANTED_GOLD", 4 } }, 10,
            prices: new() { { "ANCIENT_CLAW", 5000 }, { "ENCHANTED_GOLD", 100 } })?.TaskName.Should().Be("Diana");
    }

    [Test]
    public void Diana_HuntingVariantIsGone()
    {
        var registry = new TaskRegistry();
        registry.GetByName("Diana (Hunting)").Should().BeNull();
        registry.MethodTasks.Count(t => t.GetDetectionSignature().MethodName.StartsWith("Diana")).Should().Be(1);
    }

    [TestCase("MANTI_CORE")]
    [TestCase("FATEFUL_STINGER")]
    [TestCase("BRAIN_FOOD")]
    [TestCase("SHIMMERING_WOOL")]
    [TestCase("BRAIDED_GRIFFIN_FEATHER")]
    [TestCase("CROWN_OF_GREED")]
    public void Diana_RuinsSingleRareDrop_IsDiana(string tag)
        => Classifier.Classify("Ruins", new() { { tag, 1 } }, 10).Should().NotBeNull().And.Subject.As<Classification>().TaskName.Should().Be("Diana");

    [Test]
    public void Diana_ForestEnchantedGoldOnly_IsNotDiana()
        // gold is farmed and minion collected all over the Hub; production 2026-11 booked 29.8 h of it to Diana (8 Ancient Claws/h)
        => Classifier.Classify("Forest", new() { { "ENCHANTED_GOLD", 8 } }, 10)?.TaskName.Should().NotBe("Diana");

    [Test]
    public void Diana_TradeCenterGriffinFeather_IsADianaTask()
    {
        var result = Classifier.Classify("Trade Center", new() { { "GRIFFIN_FEATHER", 5 } }, 10);
        result.Should().NotBeNull();
        result.TaskName.Should().StartWith("Diana");
    }

    [Test]
    public void GoldMineEnchantedGold_IsNotDiana()
    {
        var result = Classifier.Classify("Gold Mine", new() { { "ENCHANTED_GOLD", 8 } }, 10);
        (result?.TaskName ?? "").Should().NotStartWith("Diana");
    }

    // ── Dungeon/Kuudra periods with only cost/consumables (production 2026-10-01) ──

    [Test]
    public void FloorPeriodWithOnlyChestCost_ClassifiesToThatFloor()
    {
        var result = Classifier.Classify("The Catacombs (F7)", new() { { "DUNGEON_CHEST_COST", -6_000_000 } }, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("F7");
    }

    [Test]
    public void KuudraTierPeriodWithOnlyConsumedItems_ClassifiesToKuudraTier()
    {
        var result = Classifier.Classify("Kuudra's Hollow (T4)", new() { { "TOXIC_ARROW_POISON", -120 }, { "ENDER_PEARL", -6 } }, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Kuudra T4");
    }

    [Test]
    public void NonInstanceZoneWithOnlyNegativeItems_StaysUnclassified()
    {
        Classifier.Classify("Gold Mine", new() { { "TOXIC_ARROW_POISON", -120 }, { "ENDER_PEARL", -6 } }, 10).Should().BeNull();
    }

    [Test]
    public void ResolvedFloorPeriod_BiggerChestCostThanBazaarPurchase_ClassifiesToFloor()
    {
        var items = new Dictionary<string, int> { { "BAZAAR_PURCHASE", 4_134_672 }, { "DUNGEON_CHEST_COST", -7_100_000 } };
        var result = Classifier.Classify("The Catacombs (F7)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("F7");
    }

    [Test]
    public void ResolvedFloorPeriod_SmallerChestCostThanBazaarPurchase_StillClassifiesToFloor()
    {
        var items = new Dictionary<string, int> { { "BAZAAR_PURCHASE", 4_088_598 }, { "DUNGEON_CHEST_COST", -1_000_000 } };
        var result = Classifier.Classify("The Catacombs (F7)", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("F7");
    }

    [Test]
    public void GardenPlotWithOnlyCommonPestDrops_ClassifiesToPest()
    {
        var items = new Dictionary<string, int>
        {
            { "DUNG", 4 }, { "PLANT_MATTER", 4 }, { "COMPOST", 4 }, { "JELLY", 4 }, { "CHEESE_FUEL", 3 }
        };
        var result = Classifier.Classify("Plot - 3", items, 10);
        result.Should().NotBeNull();
        result!.TaskName.Should().Be("Pest");
    }

    private static string? NameAt(string location, Dictionary<string, int> items) => Classifier.Classify(location, items, 10)?.TaskName;

    private static bool IsHidden(string taskName) =>
        Registry.MethodTasks.First(t => t.GetDetectionSignature().MethodName == taskName).IsHidden;

    // ── 2026-10-01 coverage pass ──

    // batch 4 audit (2026-12-08): the Hub Ruins serve low tier wolf quests and are no Sven Slayer zone any more
    [Test]
    public void RuinsWithWolfTooth_IsNotSvenSlayer()
        => NameAt("Ruins", new() { { "WOLF_TOOTH", 711 }, { "BONE", 221 }, { "FURBALL", 2 } }).Should().NotBe("Sven Slayer");

    [Test]
    public void RuinsLowTierWolfQuest_IsNotSvenSlayer()
        => NameAt("Ruins", new() { { "WOLF_TOOTH", 22 }, { "BONE", 21 } }).Should().NotBe("Sven Slayer");

    [Test]
    public void HowlingCaveWithWolfTooth_StillClassifiesToSvenSlayer()
        => NameAt("Howling Cave", new() { { "WOLF_TOOTH", 22 }, { "BONE", 21 } }).Should().Be("Sven Slayer");

    [Test]
    public void RuinsWithOnlyBone_IsNotSvenSlayer()
        => NameAt("Ruins", new() { { "BONE", 30 } }).Should().NotBe("Sven Slayer");

    [Test]
    public void SpidersDenFishing_ClassifiesToWaterFishing()
        => NameAt("Spider's Den", new() { { "RAW_FISH", 310 }, { "WATER_LILY", 210 }, { "INK_SACK", 89 } }).Should().Be("Water Fishing");

    [Test]
    public void JungleFishing_ClassifiesToTheCrystalHollowsFishingTask()
        => NameAt("Jungle", new() { { "RAW_FISH", 310 }, { "WATER_LILY", 210 }, { "INK_SACK", 89 } }).Should().Be("Crystal Hollows Fishing (Hunting)");

    [Test]
    public void GoblinHoldoutFishWithWormMembrane_StillWaterWormFishing()
        => NameAt("Goblin Holdout", new() { { "RAW_FISH", 100 }, { "WORM_MEMBRANE", 5 } }).Should().Be("Water Worm Fishing");

    [Test]
    public void SpidersDenSpiderDropsOnly_IsNotWaterFishing()
    {
        var items = new Dictionary<string, int> { { "STRING", 200 }, { "SPIDER_EYE", 150 } };
        NameAt("Spider's Den", items).Should().NotBe("Water Fishing").And.NotBe("Spooky Fishing");
    }

    [Test]
    public void SpidersDenSpookyFishing_ClassifiesToSpookyFishing()
        => NameAt("Spider's Den", new() { { "PUMPKIN", 410 }, { "GREEN_CANDY", 256 }, { "RAW_FISH", 205 }, { "WATER_LILY", 149 }, { "WEREWOLF_SKIN", 3 } })
            .Should().Be("Spooky Fishing");

    [Test]
    public void JungleSpookyFishing_ClassifiesToSpookyFishing()
        => NameAt("Jungle", new() { { "PUMPKIN", 410 }, { "GREEN_CANDY", 256 }, { "RAW_FISH", 205 }, { "WATER_LILY", 149 }, { "WEREWOLF_SKIN", 3 } })
            .Should().Be("Spooky Fishing");

    [Test]
    public void GraveyardMobCandy_IsNotSpookyFishing()
        => NameAt("Graveyard", new() { { "GREEN_CANDY", 25 }, { "PURPLE_CANDY", 17 } }).Should().NotBe("Spooky Fishing");

    [Test]
    public void BayouFishWithWerewolfSkin_IsSpookyFishing()
        => NameAt("Backwater Bayou", new() { { "RAW_FISH", 100 }, { "WEREWOLF_SKIN", 2 } }).Should().Be("Spooky Fishing (Backwater Bayou)");

    [Test]
    public void BellyOfTheBeastHeavyPearls_ClassifiesToHeavyPearls()
        => NameAt("Belly of the Beast", new() { { "HEAVY_PEARL", 5 } }).Should().Be("Heavy Pearls");

    [Test]
    public void DungeonHubKuudraLoot_ClassifiesToKuudraChestClaims()
        => NameAt("Dungeon Hub", new()
        {
            { "KUUDRA_TEETH", 124 }, { "ENCHANTED_BOOK", 5 }, { "KISMET_FEATHER", 2 }, { "CRIMSON_BOOTS", 2 },
            { "AURORA_CHESTPLATE", 2 }, { "WHEEL_OF_FATE", 1 }
        }).Should().Be("Kuudra Chest Claims");

    [Test]
    public void DungeonHubDungeonLootOnly_IsNotKuudraChestClaims()
        => NameAt("Dungeon Hub", new() { { "ENCHANTED_BONE", 7 }, { "HOLY_FRAGMENT", 6 }, { "CONJURING_SWORD", 3 } })
            .Should().NotBe("Kuudra Chest Claims");

    [Test]
    public void KuudraT5ZoneWithTeeth_StillKuudraT5()
        => NameAt("Kuudra's Hollow (T5)", new() { { "KUUDRA_TEETH", 50 }, { "ESSENCE_CRIMSON", 500 } }).Should().Be("Kuudra T5");

    [Test]
    public void GardenVisitorRewards_ClassifiesToGardenVisitors()
        => NameAt("The Garden", new() { { "CARNIVAL_TICKET", 15 }, { "FEAST_FLASK", 4 } }).Should().Be("Garden Visitors");

    [Test]
    public void GardenVisitorCopperWithHandedOverCrops_ClassifiesToGardenVisitors()
        => NameAt("The Garden", new() { { PseudoItems.COPPER, 120 }, { "ENCHANTED_HAY_BALE", -256 } }).Should().Be("Garden Visitors");

    [TestCase("DUSKBLOOM", -1)]
    [TestCase("CHOCONUT", -7)]
    public void UndergroundLabMutationsWithCopper_ClassifiesToHiddenCropAnalyzer(string mutation, int count)
    {
        var items = new Dictionary<string, int> { { mutation, count } };
        if (count == -1)
            items[PseudoItems.COPPER] = 5;
        var name = NameAt("Underground Lab", items);
        name.Should().Be("Crop Analyzer");
        IsHidden(name!).Should().BeTrue();
    }

    [Test]
    public void GardenCropFarmingWithPricedCopper_StaysWheatFarming()
        => NameAtPriced("The Garden", new() { { "ENCHANTED_WHEAT", 300 }, { PseudoItems.COPPER, 120 } },
            new() { { "ENCHANTED_WHEAT", 200 }, { PseudoItems.COPPER, 1300 } }).Should().Be("Wheat Farming");

    [Test]
    public void GardenCropFarmingWithSmallCopperGain_StaysWheatFarming()
        => NameAt("The Garden", new() { { "ENCHANTED_WHEAT", 300 }, { PseudoItems.COPPER, 5 } }).Should().Be("Wheat Farming");

    [Test]
    public void GardenCarrotsWithJacobsTicket_StaysCarrotFarming()
    {
        // null prices, like the other crop tests here
        NameAt("Plot - 4", new() { { "CARROT_ITEM", 5000 }, { "ENCHANTED_CARROT", 40 }, { "JACOBS_TICKET", 1 } }).Should().Be("Carrot Farming");
    }

    [Test]
    public void GardenPestDropsWithSqueakyToy_StaysPest()
        => NameAt("The Garden", new() { { "DUNG", 4 }, { "PLANT_MATTER", 4 }, { "COMPOST", 4 }, { "JELLY", 4 }, { "SQUEAKY_TOY", 1 } }).Should().Be("Pest");

    [Test]
    public void WyldWoodsRiftItems_ClassifiesToHiddenRiftActivity()
    {
        var name = NameAt("Wyld Woods", new() { { "HEMOVIBE", 64 }, { "VAMPIRIC_MELON", 20 } });
        name.Should().Be("Rift Activity");
        IsHidden(name!).Should().BeTrue();
    }

    [Test]
    public void RiftBazaarPurchase_ItemMatchedTaskStillWinsOverRiftActivity()
        => NameAt("Wyld Woods", new() { { "BAZAAR_PURCHASE", 100_000 }, { "HEMOVIBE", 64 } }).Should().Be("Bazaar Purchases");

    [Test]
    public void UnknownLocation_ClassifiesToHiddenUnknownLocation()
    {
        var name = NameAt("Unknown", new() { { "HYPERION", 1 }, { "ENCHANTED_BOOK", 4 } });
        name.Should().Be("Unknown Location");
        IsHidden(name!).Should().BeTrue();
    }

    // ── 2026-10-03 production method tasks ──

    private static string? NameAtPriced(string location, Dictionary<string, int> items, Dictionary<string, double> prices)
        => Classifier.Classify(location, items, 10, prices: prices)?.TaskName;

    [Test]
    [TestCase("Forest", "LOG", "ENCHANTED_OAK_LOG", "Oak Foraging")]
    [TestCase("Birch Park", "LOG:2", "ENCHANTED_BIRCH_LOG", "Birch Foraging")]
    [TestCase("Spruce Woods", "LOG:1", "ENCHANTED_SPRUCE_LOG", "Spruce Foraging")]
    [TestCase("Dark Thicket", "LOG_2:1", "ENCHANTED_DARK_OAK_LOG", "Dark Oak Foraging")]
    [TestCase("Savanna Woodland", "LOG_2", "ENCHANTED_ACACIA_LOG", "Acacia Foraging")]
    [TestCase("Jungle Island", "LOG:3", "ENCHANTED_JUNGLE_LOG", "Jungle Foraging")]
    public void WoodZones_ClassifyToTheirForagingTask(string zone, string log, string enchanted, string expected)
    {
        NameAt(zone, new() { { log, 250 } }).Should().Be(expected);
        NameAt(zone, new() { { enchanted, 3 } }).Should().Be(expected);
    }

    [Test]
    public void ForestDianaPeriodWithAFewLogs_StaysDiana()
        => NameAtPriced("Forest", new() { { "ENCHANTED_GOLD", 40 }, { "ANCIENT_CLAW", 20 }, { "GRIFFIN_FEATHER", 2 }, { "LOG", 12 } },
            new() { { "ENCHANTED_GOLD", 15_000 }, { "ANCIENT_CLAW", 400_000 }, { "GRIFFIN_FEATHER", 20_000 }, { "LOG", 5 } }).Should().Be("Diana");

    /// <summary>
    /// Regression: any Crystal Hollows session holding a Divan Fragment became Crystal Nucleus (selected by its outcome,
    /// 46M/h). The fragment is no evidence of a nucleus run, not even at the nucleus: only the run marker the run
    /// attribution adds (NucleusRunRouter) is.
    /// </summary>
    [TestCase("Mines of Divan")]
    [TestCase("Jungle")]
    [TestCase("Precursor Remnants")]
    [TestCase("Goblin Holdout")]
    public void DivanFragmentOutsideTheNucleus_IsNotCrystalNucleus(string zone)
    {
        NameAt(zone, new() { { "DIVAN_FRAGMENT", 1 }, { "HARD_STONE", 400 }, { "TREASURITE", 2 } }).Should().NotBe("Crystal Nucleus");
        NameAt(zone, new() { { "DIVAN_FRAGMENT", 1 } }).Should().NotBe("Crystal Nucleus");
    }

    [Test]
    public void DivanFragmentAtTheNucleus_IsNotCrystalNucleus()
        => NameAt("Crystal Nucleus", new() { { "DIVAN_FRAGMENT", 1 }, { "HARD_STONE", 40 } }).Should().NotBe("Crystal Nucleus");

    [TestCase("Crystal Nucleus")]
    [TestCase("Jungle Temple")]
    public void RunMarker_IsCrystalNucleus(string zone)
        => NameAt(zone, new() { { PseudoItems.NUCLEUS_RUN, 1 }, { "DIVAN_FRAGMENT", 1 }, { "HARD_STONE", 40 } }).Should().Be("Crystal Nucleus");

    [Test]
    [TestCase("Crystal Hollows", "RUBY", "Ruby Mining")]
    [TestCase("Mines of Divan", "RUBY", "Ruby Mining")]
    [TestCase("Crystal Nucleus", "RUBY", "Ruby Mining")]
    [TestCase("Khazad-dûm", "TOPAZ", "Topaz Mining")]
    [TestCase("Magma Fields", "TOPAZ", "Topaz Mining")]
    [TestCase("Glacite Tunnels", "AQUAMARINE", "Aquamarine Mining")]
    [TestCase("Great Glacite Lake", "CITRINE", "Citrine Mining")]
    [TestCase("Dwarven Base Camp", "ONYX", "Onyx Mining")]
    public void NewGemstoneZones_ClassifyToTheirGemTask(string zone, string gem, string expected)
        => NameAt(zone, new() { { $"FLAWED_{gem}_GEM", 90 }, { $"FINE_{gem}_GEM", 30 } }).Should().Be(expected);

    [Test]
    public void GlaciteRoughRubyIsRuby_ButAquamarineNeedsItsOwnGems()
    {
        NameAt("Glacite Tunnels", new() { { "FINE_ONYX_GEM", 40 } }).Should().Be("Onyx Mining");
        NameAt("Glacite Tunnels", new() { { "FINE_AQUAMARINE_GEM", 40 }, { "FLAWED_AQUAMARINE_GEM", 100 } }).Should().Be("Aquamarine Mining");
    }

    [Test]
    [TestCase("Fossil Research Center", "CLAW_FOSSIL")]
    [TestCase("Fossil Research Center", "FOSSIL_THE_FISH")]
    public void FossilItems_ClassifyToFossilExcavation(string zone, string item)
        => NameAt(zone, new() { { item, 6 } }).Should().Be("Fossil Excavation");

    /// <summary>The excavator's flawed gems prove it in the research center only; tunnel gem mining keeps its gems.</summary>
    [TestCase("Fossil Research Center", "FLAWED_PERIDOT_GEM", "Fossil Excavation")]
    [TestCase("Fossil Research Center", "FLAWED_ONYX_GEM", "Fossil Excavation")]
    [TestCase("Glacite Tunnels", "FLAWED_PERIDOT_GEM", "Peridot Mining")]
    [TestCase("Glacite Tunnels", "FLAWED_ONYX_GEM", "Onyx Mining")]
    public void ExcavatedFlawedGems_StayWithGemMiningOutsideTheResearchCenter(string zone, string item, string expected)
        => NameAt(zone, new() { { item, 40 } }).Should().Be(expected);

    [Test]
    public void GlaciteMiningWithExpensiveScrap_StaysMining()
        => NameAtPriced("Glacite Tunnels", new() { { "UMBER", 900 }, { "ENCHANTED_UMBER", 4 }, { "SUSPICIOUS_SCRAP", 2 } },
            new() { { "ENCHANTED_UMBER", 2_000 }, { "SUSPICIOUS_SCRAP", 500_000 } }).Should().Be("Umber Mining");

    [Test]
    [TestCase("Torrhus Canyon", "SHARD_DUNG_BEETLE", "Dung Beetle (Hunting)")]
    [TestCase("Torrhus Springs", "SHARD_DUNG_BEETLE", "Dung Beetle (Hunting)")]
    [TestCase("Torrhus Heights", "SHARD_HIDEONSUN", "Hideonsun (Hunting)")]
    [TestCase("Spring Path", "SHARD_HIDEONSUN", "Hideonsun (Hunting)")]
    public void TorrhusShards_ClassifyToTheirHuntingTask(string zone, string shard, string expected)
        => NameAt(zone, new() { { shard, 3 } }).Should().Be(expected);

    [Test]
    [TestCase("South Reaches")]
    [TestCase("Stride-Ember Fissure")]
    public void StriderSurferShards_ClassifyToStridersurfer(string zone)
        => NameAt(zone, new() { { "SHARD_STRIDER_SURFER", 40 } }).Should().Be("Stridersurfer");

    [Test]
    [TestCase("Gold Mine", "GOLD_INGOT", "Gold Mining")]
    [TestCase("Royal Mines", "ENCHANTED_GOLD", "Gold Mining")]
    [TestCase("Gunpowder Mines", "IRON_INGOT", "Iron Mining")]
    [TestCase("Gold Mine", "ENCHANTED_IRON", "Iron Mining")]
    [TestCase("Lapis Quarry", "INK_SACK:4", "Lapis Mining")]
    [TestCase("Slimehill", "EMERALD", "Emerald Mining")]
    public void PureOreZones_ClassifyToTheirOreTask(string zone, string item, string expected)
        => NameAt(zone, new() { { item, 600 } }).Should().Be(expected);

    // ── Tarantula Slayer in the Spider's Den (was Voracious Spider) ──

    private static readonly Dictionary<string, double> SpiderPrices =
        new() { { "TARANTULA_WEB", 50 }, { "TOXIC_ARROW_POISON", 20 }, { "STRING", 100 }, { "SPIDER_EYE", 100 } };

    [Test]
    [TestCase("Arachne's Burrow")]
    [TestCase("Arachne's Sanctuary")]
    [TestCase("Spider's Den")]
    [TestCase("Spider Mound")]
    public void SpidersDenPeriodWithTarantulaWeb_IsTarantulaSlayer_EvenWithPricierString(string zone)
    {
        NameAtPriced(zone, new() { { "TARANTULA_WEB", 450 }, { "TOXIC_ARROW_POISON", 120 }, { "STRING", 300 } }, SpiderPrices).Should().Be("Tarantula Slayer");
        NameAt(zone, new() { { "TOXIC_ARROW_POISON", 120 }, { "TARANTULA_SILK", 2 } }).Should().Be("Tarantula Slayer");
    }

    [Test]
    [TestCase("Arachne's Burrow")]
    [TestCase("Arachne's Sanctuary")]
    public void SpidersDenPeriodWithOnlyStringAndSpiderEye_StaysVoraciousSpider(string zone)
        => NameAtPriced(zone, new() { { "STRING", 600 }, { "SPIDER_EYE", 150 } }, SpiderPrices).Should().Be("Voracious Spider");

    // ── Voidgloom slayer at the Zealot Bruiser Hideout (was Zealots (FD)) ──

    private static readonly Dictionary<string, double> EndPrices =
        new() { { "NULL_SPHERE", 100_000 }, { "SUMMONING_EYE", 800_000 }, { "ENDER_PEARL", 500 }, { "ENCHANTED_ENDER_PEARL", 90_000 } };

    [Test]
    public void ZealotBruiserHideoutWithNullSphere_IsT4Voidglooms_EvenWithPricierPearls()
    {
        NameAtPriced("Zealot Bruiser Hideout", new() { { "NULL_SPHERE", 4 }, { "ENDER_PEARL", 300 }, { "ENCHANTED_ENDER_PEARL", 20 } }, EndPrices)
            .Should().Be("T4 Voidglooms");
        NameAtPriced("Zealot Bruiser Hideout", new() { { "NULL_SPHERE", 4 }, { "SUMMONING_EYE", 1 } }, EndPrices).Should().Be("T4 Voidglooms");
    }

    [Test]
    public void ZealotBruiserHideoutWithoutNullSphere_StaysZealotsFd()
    {
        NameAtPriced("Zealot Bruiser Hideout", new() { { "ENDER_PEARL", 300 }, { "ENCHANTED_ENDER_PEARL", 20 }, { "SUMMONING_EYE", 1 } }, EndPrices)
            .Should().Be("Zealots (FD)");
    }

    [Test]
    public void DragonsNestSummoningEyeOnly_ProvesNeitherSlayerNorHunting()
        => NameAtPriced("Dragon's Nest", new() { { "SUMMONING_EYE", 2 } }, EndPrices).Should().Be("Zealots (FD)");


    [Test]
    public void T4VoidgloomsPersonalView_DropsHideoutPeriodsWithoutNullSphere()
    {
        Period Make(string tag) => new()
        {
            Location = "Zealot Bruiser Hideout",
            ItemsCollected = new() { { tag, 3 } },
            StartTime = new DateTime(2026, 10, 3, 12, 0, 0),
            EndTime = new DateTime(2026, 10, 3, 12, 10, 0),
            PlayerUuid = "test"
        };
        var task = Registry.MethodTasks.First(t => t.GetDetectionSignature().MethodName == "T4 Voidglooms");
        var matched = task.FindMatchingPeriodsForAggregation(new TaskParams
        {
            TestTime = new DateTime(2026, 10, 3, 12, 10, 0),
            LocationProfit = new() { { "Zealot Bruiser Hideout", [Make("SUMMONING_EYE"), Make("NULL_SPHERE")] } }
        });
        matched.Should().ContainSingle().Which.ItemsCollected.Should().ContainKey("NULL_SPHERE");
    }

    // ── 2026-10-10 production round ──

    private static readonly string[] EndEnemyDrops =
        ["ENDER_PEARL", "ENCHANTED_ENDER_PEARL", "SUMMONING_EYE", "CRYSTAL_FRAGMENT", "MITE_GEL", "NULL_SPHERE", "ENDER_GAUNTLET", "ENDER_BELT", "ENDER_NECKLACE", "ENDER_CLOAK"];

    [Test]
    public void MagmaFieldsLavaFishing_WithoutMagmaCore_IsMagmaCoreFishing()
    {
        NameAt("Magma Fields", new() { { "BLAZE_ROD", 400 }, { "CHUM", 23 }, { "NETHERRACK", 25 } }).Should().Be("Magma Core Fishing");
        // coal is lava fishing junk here, not coal mining
        NameAt("Magma Fields", new() { { "COAL", 40 }, { "BLAZE_ROD", 310 }, { "NETHERRACK", 91 }, { "CHUM", 12 } }).Should().Be("Magma Core Fishing");
    }

    [Test]
    public void CoalAtCrystalHollows_IsNotCoalMining()
    {
        NameAt("Jungle", new() { { "COAL", 30 }, { "ENCHANTED_HARD_STONE", 5 }, { "HARD_STONE", 200 } }).Should().Be("Jungle Powder Mining");
        NameAt("Coal Mine", new() { { "COAL", 300 } }).Should().Be("Coal Mining");
    }

    [Test]
    public void WormMembraneWithHardStoneAtMagmaFields_IsScathaMining()
        => NameAt("Magma Fields", new() { { "WORM_MEMBRANE", 3 }, { "HARD_STONE", 400 }, { "IRON_INGOT", 20 }, { "MITHRIL_ORE", 80 } }).Should().Be("Scatha Mining");

    [Test]
    public void WormMembraneWithChumAtPrecursorRemnants_IsFlamingWormFishing()
    {
        NameAt("Precursor Remnants", new() { { "WORM_MEMBRANE", 3 }, { "CHUM", 10 } }).Should().Be("Flaming Worm Fishing");
        NameAt("Khazad-dûm", new() { { "WORM_MEMBRANE", 3 }, { "SULPHUR_ORE", 10 } }).Should().Be("Flaming Worm Fishing");
    }

    [Test]
    public void WormMembraneWithFishAtGoblinHoldout_StaysWaterWormFishing()
        => NameAt("Goblin Holdout", new() { { "WORM_MEMBRANE", 3 }, { "RAW_FISH", 80 } }).Should().Be("Water Worm Fishing");

    [Test]
    [TestCase("Dragon's Nest")]
    [TestCase("Zealot Bruiser Hideout")]
    [TestCase("The End")]
    [TestCase("Void Slate")]
    public void ObsidianWithEnderPearlsAtTheEnd_IsNotObsidianMining(string zone)
        => NameAt(zone, new() { { "OBSIDIAN", 12 }, { "ENDER_PEARL", 40 }, { "ENDER_STONE", 5 } }).Should().NotBe("Obsidian Mining");

    [Test]
    public void ObsidianWithEnderPearlsAtDragonsNest_IsZealotsFd()
        => NameAt("Dragon's Nest", new() { { "OBSIDIAN", 12 }, { "ENDER_PEARL", 40 }, { "ENDER_STONE", 5 } }).Should().Be("Zealots (FD)");

    [Test]
    public void ObsidianOnlyAtDragonsNest_StaysObsidianMining()
        => NameAt("Dragon's Nest", new() { { "OBSIDIAN", 64 } }).Should().Be("Obsidian Mining");

    [Test]
    public void EnchantedEnderPearlsOnly_IsZealotsFd()
        => NameAt("Void Sepulture", new() { { "ENCHANTED_ENDER_PEARL", 6 } }).Should().Be("Zealots (FD)");

    [Test]
    public void EveryEndEnemyDrop_VetoesObsidianMining()
    {
        foreach (var drop in EndEnemyDrops)
            NameAt("Dragon's Nest", new() { { "OBSIDIAN", 64 }, { drop, 1 } }).Should().NotBe("Obsidian Mining", $"{drop} proves enemy grinding");
    }

    [Test]
    public void GreatGlaciteLake_IsGlaciteMining()
        => NameAt("Great Glacite Lake", new() { { "GLACITE", 300 }, { "ENCHANTED_GLACITE", 2 } }).Should().Be("Glacite Mining");

    [Test]
    public void MineshaftCorpseLootOnly_IsGlaciteMineshafts()
        => NameAt("Glacite Mineshafts", new() { { "GLACITE_JEWEL", 2 }, { "GOBLIN_EGG_BLUE", 1 }, { "SUSPICIOUS_SCRAP", 4 } }).Should().Be("Glacite Mineshafts");

    [Test]
    public void DragonLootAtDragonsNest_IsEnderDragon()
    {
        NameAt("Dragon's Nest", new() { { "UNSTABLE_FRAGMENT", 6 }, { "SHARD_DRACONIC", 1 } }).Should().Be("Ender Dragon");
        NameAt("The End", new() { { "OLD_DRAGON_HELMET", 1 } }).Should().Be("Ender Dragon");
    }

    [Test]
    public void DragonFragmentsInDungeons_StayDungeonFloor()
        => NameAt("The Catacombs (F7)", new() { { "WISE_FRAGMENT", 3 }, { "ESSENCE_WITHER", 90 } }).Should().Be("F7");

    [Test]
    public void PlacedEyesWithDragonLoot_AreEnderDragon_AndTheEyesStayAsCost()
    {
        var items = new Dictionary<string, int> { { "STRONG_FRAGMENT", 8 }, { "SUMMONING_EYE", -2 } };
        NameAt("Dragon's Nest", items).Should().Be("Ender Dragon");

        TaskPeriodFolder.FilterOwnedItems(items, new EnderDragonTask()).Should().Contain("SUMMONING_EYE", -2);
    }

    [Test]
    public void PlacedEyesOnly_AreEnderDragon()
        => NameAt("Dragon's Nest", new() { { "SUMMONING_EYE", -2 } }).Should().Be("Ender Dragon");

    [Test]
    public void ZealotLootWithEyesAtDragonsNest_StaysZealotsFd()
    {
        // priced like production: without prices the pearls and the single eye tie and T4 Voidglooms wins by name
        var prices = new Dictionary<string, double> { { "ENDER_PEARL", 100 }, { "SUMMONING_EYE", 1_000_000 } };
        NameAtPriced("Dragon's Nest", new() { { "ENDER_PEARL", 40 }, { "SUMMONING_EYE", 1 } }, prices).Should().Be("Zealots (FD)");
        NameAtPriced("Dragon's Nest", new() { { "ENDER_PEARL", 40 }, { "SUMMONING_EYE", 1 }, { "ENDER_STONE", 3 } }, prices).Should().Be("Zealots (FD)");
    }

    [Test]
    public void ObsidianWithDragonFragmentsAtDragonsNest_IsNotObsidianMining()
        => NameAt("Dragon's Nest", new() { { "OBSIDIAN", 12 }, { "YOUNG_FRAGMENT", 5 } }).Should().Be("Ender Dragon");

    [Test]
    public void MineshaftOre_IsGlaciteMineshafts_NotTunnelMining()
    {
        NameAt("Glacite Mineshafts", new() { { "UMBER", 900 }, { "SUSPICIOUS_SCRAP", 2 } }).Should().Be("Glacite Mineshafts");
        NameAt("Glacite Mineshafts", new() { { "GLACITE", 900 } }).Should().Be("Glacite Mineshafts");
        NameAt("Glacite Mineshafts", new() { { "FLAWLESS_ONYX_GEM", 1 } }).Should().Be("Glacite Mineshafts");
    }

    [Test]
    public void MineshaftWithOnlyTitanium_IsGlaciteMineshafts_NotMithrilMining()
        => NameAt("Glacite Mineshafts", new() { { "TITANIUM_ORE", 300 } }).Should().Be("Glacite Mineshafts");

    [Test]
    public void MineshaftKeysAndRefinedLoot_StayWithMineshafts_NotForgeClaims()
    {
        NameAt("Glacite Mineshafts", new() { { "UMBER_KEY", -1 }, { "REFINED_UMBER", 1 }, { "SUSPICIOUS_SCRAP", 2 } }).Should().Be("Glacite Mineshafts");
        NameAt("Glacite Mineshafts", new() { { "SKELETON_KEY", 1 }, { "PERFECT_PLATE", 1 } }).Should().NotBe("Forge Claims");
    }

    [Test]
    public void BaseCampCorpseLoot_IsGlaciteMineshafts()
    {
        NameAt("Dwarven Base Camp", new() { { "GLACITE_JEWEL", 3 }, { "SUSPICIOUS_SCRAP", 6 } }).Should().Be("Glacite Mineshafts");
        // forged at the camp as well, so no proof of a shaft run
        NameAt("Dwarven Base Camp", new() { { "UMBER_KEY", 2 } }).Should().NotBe("Glacite Mineshafts");
    }

    [Test]
    public void BaseCampOre_StaysTunnelMining()
    {
        NameAt("Dwarven Base Camp", new() { { "TUNGSTEN", 800 }, { "SUSPICIOUS_SCRAP", 3 } }).Should().Be("Tungsten Mining");
        NameAt("Dwarven Base Camp", new() { { "UMBER", 800 }, { "GLACITE_JEWEL", 3 } }).Should().Be("Umber Mining");
    }

    [Test]
    public void GlaciteTunnelsOreWithScrap_IsTungstenMining()
        => NameAt("Glacite Tunnels", new() { { "TUNGSTEN", 800 }, { "SUSPICIOUS_SCRAP", 3 } }).Should().Be("Tungsten Mining");

    [Test]
    public void ForgeOutputsAnywhereInDwarvenMines_AreForgeClaims()
    {
        NameAt("Dwarven Mines", new() { { "PERFECT_PLATE", 1 } }).Should().Be("Forge Claims");
        NameAt("Rampart's Quarry", new() { { "SKELETON_KEY", 1 } }).Should().Be("Forge Claims");
        NameAt("The Lift", new() { { "REFINED_DIAMOND", 2 } }).Should().Be("Forge Claims");
    }

    [Test]
    public void ForgeClaimsAtTheForge_StaysLocationOnly()
        => NameAt("The Forge", new() { { "SOME_GENERIC_ITEM", 1 } }).Should().Be("Forge Claims");

    [Test]
    public void MithrilWithRefinedMithril_StaysMithrilMining_EvenWithPricierRefined()
    {
        NameAt("Rampart's Quarry", new() { { "MITHRIL_ORE", 500 }, { "REFINED_MITHRIL", 1 } }).Should().Be("Mithril Mining");
        NameAtPriced("Rampart's Quarry", new() { { "MITHRIL_ORE", 500 }, { "REFINED_MITHRIL", 1 } },
            new() { { "MITHRIL_ORE", 2 }, { "REFINED_MITHRIL", 5000 } }).Should().Be("Mithril Mining");
    }

    private static readonly Dictionary<string, int> TunnelSession =
        new() { { "MITHRIL_ORE", 3000 }, { "TITANIUM_ORE", 120 }, { "GLACITE", 2000 } };
    private static readonly Dictionary<string, double> TunnelPrices =
        new() { { "MITHRIL_ORE", 10 }, { "TITANIUM_ORE", 400 }, { "GLACITE", 5 } };

    /// <summary>
    /// Regression: Mithril Mining listed the whole Dwarven Mines island, which includes the Glacite Tunnels. Mithril and
    /// Titanium out-valued the Glacite in tunnel sessions, so their Glacite and corpse loot was folded into Mithril Mining.
    /// </summary>
    [TestCase("Glacite Tunnels")]
    [TestCase("Great Glacite Lake")]
    [TestCase("Dwarven Base Camp")]
    public void MithrilAndTitaniumInTheGlaciteTunnels_AreNotMithrilMining(string zone)
        => NameAtPriced(zone, TunnelSession, TunnelPrices).Should().NotBe("Mithril Mining").And.Be("Glacite Mining");

    [TestCase("Glacite Mineshafts")]
    [TestCase("Fossil Research Center")]
    [TestCase("The Forge")]
    public void MithrilInOtherGlaciteAndForgeZones_IsNotMithrilMining(string zone)
        => NameAtPriced(zone, TunnelSession, TunnelPrices).Should().NotBe("Mithril Mining");

    [TestCase("Rampart's Quarry")]
    [TestCase("Upper Mines")]
    [TestCase("Far Reserve")]
    [TestCase("Great Ice Wall")]
    [TestCase("Dwarven Mines")]
    public void MithrilInTheDwarvenMinesProper_StaysMithrilMining(string zone)
        => NameAtPriced(zone, TunnelSession, TunnelPrices).Should().Be("Mithril Mining");

    /// <summary>An unmapped Dwarven Mines zone still reaches Mithril Mining through the fresh tab-list island.</summary>
    [Test]
    public void MithrilInAnUnmappedDwarvenMinesZone_MatchesThroughTheTabIsland()
    {
        var at = new DateTime(2026, 11, 10, 12, 0, 0);
        Classifier.Classify("Brand New Dwarven Cave", TunnelSession, 10, prices: TunnelPrices, currentIsland: "Dwarven Mines",
            currentIslandAt: at, currentLocationSince: at.AddMinutes(-1), currentLocationSeenAt: at.AddMinutes(1))
            ?.TaskName.Should().Be("Mithril Mining");
    }

    [Test]
    public void ExcludedZones_NeverMatch_ThoughTheIslandIsListed()
    {
        SkyblockZones.Matches(["Dwarven Mines"], "Glacite Tunnels", SkyblockZones.GlaciteAndForgeZones).Should().BeFalse();
        SkyblockZones.Matches(["Dwarven Mines"], "Rampart's Quarry", SkyblockZones.GlaciteAndForgeZones).Should().BeTrue();
        SkyblockZones.Matches(["Dwarven Mines"], "Dwarven Mines", SkyblockZones.GlaciteAndForgeZones).Should().BeTrue();
        SkyblockZones.IslandOf("Glacite Tunnels").Should().Be("Dwarven Mines");
    }

    private static readonly Dictionary<string, double> CoalTunnelPrices =
        new() { { "COAL", 20 }, { "ENCHANTED_COAL", 3000 }, { "GLACITE", 5 }, { "HARD_STONE", 1 } };

    /// <summary>
    /// Coal ore in the Glacite Tunnels is mined along with the tunnel ores: the session is tunnel mining, not Coal Mining.
    /// </summary>
    [TestCase("Glacite Tunnels")]
    [TestCase("Great Glacite Lake")]
    public void CoalHeavySessionInTheGlaciteTunnels_IsGlaciteMining(string zone)
        => NameAtPriced(zone, new() { { "COAL", 3000 }, { "ENCHANTED_COAL", 20 }, { "GLACITE", 800 } }, CoalTunnelPrices)
            .Should().NotBe("Coal Mining").And.Be("Glacite Mining");

    [Test]
    public void CoalAndHardStoneInTheGlaciteTunnels_IsTheMineshaftHunt()
        => NameAtPriced("Glacite Tunnels", new() { { "COAL", 3000 }, { "HARD_STONE", 900 } }, CoalTunnelPrices)
            .Should().Be("Glacite Mineshafts");

    [Test]
    public void CoalInTheDwarvenMinesProper_StaysCoalMining()
        => NameAtPriced("Rampart's Quarry", new() { { "COAL", 3000 }, { "ENCHANTED_COAL", 20 } }, CoalTunnelPrices)
            .Should().Be("Coal Mining");

    [Test]
    public void CoalOnlyInTheGlaciteTunnels_IsNotCoalMining()
        => NameAtPriced("Glacite Tunnels", new() { { "COAL", 3000 } }, CoalTunnelPrices).Should().NotBe("Coal Mining");

    /// <summary>
    /// Regression: Mithril and Titanium vetoed the shaft hunt in the tunnels while Mithril Mining no longer matches
    /// there, so a session of them with hard stone and no glacite had no task at all.
    /// </summary>
    [Test]
    public void MithrilTitaniumAndHardStoneInTheTunnels_IsTheMineshaftHunt()
        => NameAtPriced("Glacite Tunnels", new() { { "MITHRIL_ORE", 2000 }, { "TITANIUM_ORE", 60 }, { "HARD_STONE", 900 } },
            TunnelPrices).Should().Be("Glacite Mineshafts");

    [TestCase("Glacite Tunnels")]
    [TestCase("Great Glacite Lake")]
    public void MithrilOnlyInTheTunnels_IsTheMineshaftHunt(string zone)
        => NameAtPriced(zone, new() { { "MITHRIL_ORE", 3000 }, { "TITANIUM_ORE", 100 } }, TunnelPrices).Should().Be("Glacite Mineshafts");

    [TestCase("FINE_JASPER_GEM")]
    [TestCase("FLAWED_JADE_GEM")]
    [TestCase("ROUGH_OPAL_GEM")]
    [TestCase("SHARD_LITTLEFOOT")]
    [TestCase("LITTLEFOOT_FLUFF")]
    [TestCase("GLACITE_SHARD")]
    [TestCase("DYE_FROSTBITTEN")]
    public void LootSpecificToMineshafts_IsDetectedWithoutOtherShaftLoot(string tag)
    {
        var items = new Dictionary<string, int> { [tag] = 1 };

        NameAt("Glacite Mineshafts", items).Should().Be("Glacite Mineshafts");
        NameAt("Dwarven Base Camp", items).Should().NotBe("Glacite Mineshafts");
    }

    [TestCase("REFINED_UMBER", "Forge Claims")]
    [TestCase(PseudoItems.AUCTION_PURCHASE, "Auction Purchases")]
    public void TunnelMiningEvidence_TakesPrecedenceOverAnAccountingRecord(string tag, string accountingTask)
    {
        var items = new Dictionary<string, int> { [tag] = 1 };
        var prices = new Dictionary<string, double> { [tag] = 3_000_000, ["ENCHANTED_MITHRIL"] = 500 };

        NameAtPriced("Glacite Tunnels", items, prices).Should().Be(accountingTask);
        items["ENCHANTED_MITHRIL"] = 67;
        NameAtPriced("Glacite Tunnels", items, prices).Should().Be("Glacite Mineshafts");
    }

    [Test]
    public void TopazInAMineshaft_TakesPrecedenceOverIncidentalRedstone()
        => NameAtPriced("Glacite Mineshafts", new() { ["FLAWED_TOPAZ_GEM"] = 2751, ["REDSTONE"] = 680 },
            new() { ["FLAWED_TOPAZ_GEM"] = 200, ["REDSTONE"] = 5 }).Should().Be("Glacite Mineshafts");

    [Test]
    public void CompactedQuartz_IsMiningEvidenceOnlyInAbandonedQuarry()
    {
        var items = new Dictionary<string, int> { ["ENCHANTED_QUARTZ_BLOCK"] = 3 };

        NameAt("Abandoned Quarry", items).Should().Be("Quartz Mining");
        NameAt("Royal Mines", items).Should().NotBe("Quartz Mining");
    }

    [Test]
    public void MithrilWithCorpseLootAtTheBaseCamp_IsTheMineshaftHunt()
        => NameAtPriced("Dwarven Base Camp", new() { { "MITHRIL_ORE", 500 }, { "GLACITE_JEWEL", 2 } }, TunnelPrices)
            .Should().Be("Glacite Mineshafts");

    /// <summary>Raw scoreboard zones carry the area glyph or colour codes; the exclusion compares the canonical name.</summary>
    [TestCase("\uE067 Glacite Tunnels")]
    [TestCase("§bGlacite Tunnels")]
    [TestCase("§7\uE067 §bGreat Glacite Lake")]
    public void ExcludedZones_MatchTheCanonicalZone(string zone)
    {
        zone.Should().NotBe(SkyblockZones.Canonical(zone));
        SkyblockZones.IsExcluded(SkyblockZones.GlaciteAndForgeZones, zone).Should().BeTrue();
        SkyblockZones.Matches(["Dwarven Mines"], zone, SkyblockZones.GlaciteAndForgeZones).Should().BeFalse();
        NameAtPriced(zone, TunnelSession, TunnelPrices).Should().NotBe("Mithril Mining");
    }

    [Test]
    public void FindMatchingPeriods_SkipsExcludedZones()
    {
        Period At(string zone) => new() { Location = zone, ItemsCollected = new() { { "MITHRIL_ORE", 100 } } };
        var tunnels = At("Glacite Tunnels");
        var quarry = At("Rampart's Quarry");
        var island = At("Dwarven Mines");
        var parameters = new TaskParams
        {
            LocationProfit = new()
            {
                ["Glacite Tunnels"] = [tunnels], ["Rampart's Quarry"] = [quarry], ["Dwarven Mines"] = [island]
            }
        };

        var matched = new MithrilMiningTask().FindMatchingPeriodsForAggregation(parameters);

        matched.Should().BeEquivalentTo(new[] { quarry, island });
    }

    [Test]
    public void ArbitraryItemsInDwarvenMines_AreNotForgeClaims()
        => NameAt("Rampart's Quarry", new() { { "A_ITEM", 3 }, { "B_ITEM", 3 }, { "C_ITEM", 3 } }).Should().NotBe("Forge Claims");

    [Test]
    public void GardenPestShardsOnly_IsPestHunting()
    {
        NameAt("The Garden", new() { { "SHARD_LOCUST", 2 }, { "SHARD_MITE", 1 } }).Should().Be("Pest (Hunting)");
        NameAt("The Garden", new() { { "SHARD_FIREFLY", 1 } }).Should().Be("Pest (Hunting)");
    }

    [Test]
    public void GardenPestRareDrops_ArePest()
    {
        NameAt("The Garden", new() { { "ENCHANTMENT_PESTERMINATOR_1", 1 } }).Should().Be("Pest");
        NameAt("The Garden", new() { { "PET_SLUG", 1 } }).Should().Be("Pest");
        NameAt("The Garden", new() { { "SQUEAKY_MOUSEMAT", 1 } }).Should().Be("Pest");
    }

    [Test]
    public void GardenCarrotsWithAFewPestShards_StaysCarrotFarming()
    {
        // production prices 2026-10-10: three Cricket shards (130k) are worth more than the period's
        // carrots (58k), which moved 1,450 crop periods to Pest (Hunting) in the replay
        var prices = new Dictionary<string, double> { { "ENCHANTED_CARROT", 459 }, { "ENCHANTED_WHEAT", 922 }, { "SHARD_CRICKET", 43419 }, { "SHARD_FLY", 42527 } };
        NameAtPriced("The Garden \ue07f x6", new() { { "ENCHANTED_CARROT", 126 }, { "SHARD_CRICKET", 3 } }, prices).Should().Be("Carrot Farming");
        NameAtPriced("The Garden \ue07f x1", new() { { "ENCHANTED_WHEAT", 33 }, { "SHARD_FLY", 3 } }, prices).Should().Be("Wheat Farming");
        NameAtPriced("The Garden \ue07f x2", new() { { "SHARD_CRICKET", 3 } }, prices).Should().Be("Pest (Hunting)");
    }

    [Test]
    public void BlazeSlayerRngDropsOnly_AreBlazeSlayer()
    {
        NameAt("Smoldering Tomb", new() { { "HIGH_CLASS_ARCHFIEND_DICE", 1 } }).Should().Be("Blaze Slayer");
        NameAt("Smoldering Tomb", new() { { "KELVIN_INVERTER", 1 }, { "MANA_DISINTEGRATOR", 1 } }).Should().Be("Blaze Slayer");
    }

    [Test]
    [TestCase("Lotus Atoll")]
    [TestCase("Lotus Highlands")]
    [TestCase("Lotus Eater's Cave")]
    [TestCase("Tewtil Tunnel")]
    public void LotusTrophyFrogs_AreLotusAtoll(string zone)
        => NameAt(zone, new() { { "COMMON_FROG_GOLD", 1 }, { "CAVE_FROG_SILVER", 1 } }).Should().Be("Lotus Atoll");

    // ── 2026-10-11 production round ──

    private static readonly Dictionary<string, double> Round2Prices = new()
    {
        { "HARD_STONE", 0.1 }, { "ENCHANTED_HARD_STONE", 505 }, { "GLOSSY_GEMSTONE", 2044000 }, { "UMBER", 80 }, { "TUNGSTEN", 76 },
        { "GLACITE", 8 }, { "ENCHANTED_UMBER", 13300 }, { "ENCHANTED_TUNGSTEN", 12700 }, { "ENCHANTED_GLACITE", 1740 },
        { "SUSPICIOUS_SCRAP", 121400 }, { "FINE_PERIDOT_GEM", 25000 }, { "ENCHANTED_ENDSTONE", 254 }, { "ENDER_STONE", 0.1 },
        { "ENDER_PEARL", 7 }, { "ENCHANTED_ENDER_PEARL", 271 }, { "OBSIDIAN", 10 }, { "ENCHANTED_WHEAT", 938 },
        { "ENCHANTED_NETHER_STALK", 620 }, { "MUTANT_NETHER_STALK", 101000 }, { "COMPACTED_MOONFLOWER", 102000 },
        { "COMPACTED_WILD_ROSE", 100600 }, { "POLISHED_PUMPKIN", 246000 }, { "ENCHANTED_COOKIE", 75000 },
        { "ENCHANTED_HUGE_MUSHROOM_1", 252000 }, { "ENCHANTED_HUGE_MUSHROOM_2", 252000 }, { "ENCHANTED_HAY_BALE", 150000 },
        { "BOX_OF_SEEDS", 75000 }, { "ENCHANTED_PUMPKIN", 1100 }, { "SHARD_CRICKET", 43419 }, { "ENCHANTMENT_SMOLDERING_1", 4950000 },
        { "SHARD_DRACONIC", 61000 }, { "SUMMONING_EYE", 1294000 },
        { "COAL", 3.8 }, { "ENCHANTED_COAL", 1297 }, { "WORM_MEMBRANE", 40083 }, { "BLAZE_ROD", 6 }, { "NETHERRACK", 1 },
        { "MAGMA_CORE", 16500 }, { "IRON_INGOT", 2 }, { "REDSTONE", 2 }, { "ESSENCE_FOSSIL", 2177 }, { "MOONDEW", 603700 },
        { "ENCHANTMENT_ULTIMATE_SUNSET_1", 654957 }, { "SHARD_LUNAR_MOTH", 123532 }, { "ENCHANTED_MOONFLOWER", 637 },
        { "HYPERCHARGE_GARDEN_CHIP", 23759 }, { "SHARD_BLUE_JAY", 26854 }, { "SHARD_PANGOLIN", 39927 }, { "SHARD_BUNBUN", 11511 },
        { "SHARD_MOUNTAIN_GOAT", 21835 }, { "SHARD_TIMIL", 1533 }, { "SHARD_GROUNDHOG", 10393 }, { "SHARD_FIREFOX", 3357 },
        { "SHARD_PUCK", 6249 }, { "SHARD_DRYBARK", 6212 }, { "SHARD_POLLENDART", 4111 }, { "SHARD_DUSTYBIT", 3262 },
        { "SHARD_SEPIALOT", 30004 }, { "SHARD_TORRID", 164184 }, { "HELIX_LOG", 14 }, { "ENCHANTED_HELIX_LOG", 2200 },
        { "HONEYCOMB", 300 }, { "BOTTLED_MISCHIEF", 2086165 }, { "MAGMA_URCHIN", 13000000 }, { "ROUGH_RUBY_GEM", 3 }
    };

    [Test]
    public void FossilResearchCenter_SpentScrapWithByProducts_IsFossilExcavation()
        => NameAtPriced("Fossil Research Center",
            new() { { "SUSPICIOUS_SCRAP", -12 }, { "ENCHANTED_UMBER", 13 }, { "ENCHANTED_TUNGSTEN", 12 }, { "ENCHANTED_GLACITE", 12 } },
            Round2Prices).Should().Be("Fossil Excavation");

    [Test]
    public void FossilResearchCenter_ByProductsWithoutScrap_IsFossilExcavation()
        => NameAtPriced("Fossil Research Center", new() { { "ENCHANTED_UMBER", 20 }, { "FINE_PERIDOT_GEM", 3 } }, Round2Prices)
            .Should().Be("Fossil Excavation");

    [Test]
    public void DwarvenBaseCamp_OnlySpentScrap_IsFossilExcavation_ButGainedScrapStaysMineshaft()
    {
        NameAtPriced("Dwarven Base Camp", new() { { "SUSPICIOUS_SCRAP", -1 } }, Round2Prices).Should().Be("Fossil Excavation");
        NameAtPriced("Dwarven Base Camp", new() { { "SUSPICIOUS_SCRAP", 1 }, { "GLACITE_JEWEL", 2 } }, Round2Prices).Should().Be("Glacite Mineshafts");
    }

    [Test]
    public void GlaciteTunnels_UmberWithScrap_StaysUmberMining()
        => NameAtPriced("Glacite Tunnels", new() { { "UMBER", 1500 }, { "SUSPICIOUS_SCRAP", 1 } }, Round2Prices).Should().Be("Umber Mining");

    [Test]
    public void FossilExcavation_SpentScrapSurvivesFolding()
    {
        var items = new Dictionary<string, int> { { "SUSPICIOUS_SCRAP", -12 }, { "ENCHANTED_UMBER", 13 } };
        TaskPeriodFolder.FilterOwnedItems(items, new FossilExcavationTask()).Should().Contain("SUSPICIOUS_SCRAP", -12);
    }

    [Test]
    public void GlaciteTunnels_HardStoneOnly_IsGlaciteMineshafts()
    {
        NameAtPriced("Glacite Tunnels", new() { { "HARD_STONE", 546 } }, Round2Prices).Should().Be("Glacite Mineshafts");
        NameAtPriced("Great Glacite Lake", new() { { "HARD_STONE", 434 }, { "GLOSSY_GEMSTONE", 1 } }, Round2Prices).Should().Be("Glacite Mineshafts");
    }

    [Test]
    public void GlaciteTunnels_OrePeriodsStayWithTheirOreTask()
    {
        NameAtPriced("Glacite Tunnels", new() { { "UMBER", 1649 }, { "HARD_STONE", 500 }, { "GLOSSY_GEMSTONE", 1 } }, Round2Prices).Should().Be("Umber Mining");
        NameAtPriced("Great Glacite Lake", new() { { "HARD_STONE", 403 }, { "GLACITE", 2113 }, { "ENCHANTED_GLACITE", 1 } }, Round2Prices).Should().Be("Glacite Mining");
        NameAtPriced("Glacite Tunnels", new() { { "TUNGSTEN", 1848 }, { "HARD_STONE", 1118 } }, Round2Prices).Should().Be("Tungsten Mining");
    }

    [Test]
    public void GlossyGemstone_DoesNotTurnAGemPeriodIntoPowderMining()
    {
        var gems = new Dictionary<string, int> { { "FLAWED_RUBY_GEM", 90 }, { "FINE_RUBY_GEM", 30 } };
        NameAtPriced("Crystal Hollows", new(gems), Round2Prices).Should().Be("Ruby Mining");
        NameAtPriced("Crystal Hollows", new(gems) { { "GLOSSY_GEMSTONE", 1 } }, Round2Prices).Should().Be("Ruby Mining");
    }

    [Test]
    public void MagmaFields_CoalRoute_IsCoalMining()
        => NameAtPriced("Magma Fields", new()
        {
            { "HARD_STONE", 372809 }, { "ENCHANTED_HARD_STONE", 1481 }, { "ENCHANTED_COAL", 5297 }, { "COAL", 464807 },
            { "IRON_INGOT", 5580 }, { "REDSTONE", 29803 }
        }, Round2Prices).Should().Be("Coal Mining");

    [Test]
    public void MagmaFields_HardStoneWithAFewCoal_StaysPowderMining()
        => NameAtPriced("Magma Fields", new() { { "HARD_STONE", 5000 }, { "ENCHANTED_HARD_STONE", 20 }, { "COAL", 40 } }, Round2Prices)
            .Should().Be("Crystal Hollows Powder Mining");

    [Test]
    public void MagmaFields_LavaCatchesWithCoal_StayMagmaCoreFishing()
    {
        NameAtPriced("Magma Fields", new() { { "BLAZE_ROD", 310 }, { "NETHERRACK", 31 }, { "COAL", 20 }, { "MAGMA_CORE", 11 } }, Round2Prices)
            .Should().Be("Magma Core Fishing");
        NameAtPriced("Magma Fields", new() { { "COAL", 52 }, { "NETHERRACK", 141 } }, Round2Prices).Should().Be("Magma Core Fishing");
    }

    [Test]
    public void MagmaFields_WormMembraneKeepsScathaMining()
        => NameAtPriced("Magma Fields", new() { { "WORM_MEMBRANE", 2 }, { "HARD_STONE", 250000 }, { "ENCHANTED_COAL", 300 } }, Round2Prices)
            .Should().Be("Scatha Mining");

    [Test]
    public void FossilResearchCenter_FossilEssence_IsFossilExcavation()
    {
        NameAtPriced("Fossil Research Center", new() { { "ESSENCE_FOSSIL", 60 }, { "SUSPICIOUS_SCRAP", -1 } }, Round2Prices).Should().Be("Fossil Excavation");
        NameAtPriced("Fossil Research Center", new() { { "ESSENCE_FOSSIL", 60 } }, Round2Prices).Should().Be("Fossil Excavation");
    }

    [Test]
    public void LunarMoth_SunsetBookOrSpentMoondew_IsLunarMothTrapping()
    {
        NameAt("The Garden", new() { { "ENCHANTMENT_ULTIMATE_SUNSET_1", 4 } }).Should().Be("Lunar Moth Trapping");
        NameAt("The Garden", new() { { "MOONDEW", -48 }, { "SHARD_LUNAR_MOTH", 3 } }).Should().Be("Lunar Moth Trapping");
        NameAtPriced("The Garden", new() { { "MOONDEW", -48 }, { "INK_SACK:3", 2000 } }, Round2Prices.Concat(new Dictionary<string, double> { { "INK_SACK:3", 1 } }).ToDictionary(k => k.Key, k => k.Value))
            .Should().Be("Lunar Moth Trapping");
    }

    [Test]
    public void LunarMoth_SpentMoondewSurvivesFolding()
    {
        var items = new Dictionary<string, int> { { "MOONDEW", -48 }, { "SHARD_LUNAR_MOTH", 3 } };
        TaskPeriodFolder.FilterOwnedItems(items, new LunarMothTrappingTask()).Should().Contain("MOONDEW", -48);
    }

    [Test]
    public void LunarMoth_CraftedMoondewAlone_IsNotLunarMothTrapping()
        => NameAt("Plot - 4", new() { { "MOONDEW", 64 } }).Should().NotBe("Lunar Moth Trapping");

    [Test]
    public void LunarMoth_PricedAgainstMoonflowerFarming()
    {
        NameAtPriced("The Garden", new() { { "ENCHANTED_MOONFLOWER", 3000 }, { "ENCHANTMENT_ULTIMATE_SUNSET_1", 1 } }, Round2Prices).Should().Be("Moonflower Farming");
        NameAtPriced("The Garden", new() { { "ENCHANTED_MOONFLOWER", 200 }, { "ENCHANTMENT_ULTIMATE_SUNSET_1", 3 }, { "SHARD_LUNAR_MOTH", 3 } }, Round2Prices)
            .Should().Be("Lunar Moth Trapping");
    }

    [Test]
    public void HyperchargeChip_IsNotVisitorLoot()
        // visitors do hand it out, but at the Garden it is mostly bought on the Bazaar to level chips: listed, it turned
        // 13 pure purchase periods into Garden Visitors (2026-10-11)
        => NameAt("The Garden", new() { { "HYPERCHARGE_GARDEN_CHIP", 1 } }).Should().NotBe("Garden Visitors");

    [Test]
    [TestCase("SHARD_GROUNDHOG")]
    [TestCase("SHARD_FIREFOX")]
    [TestCase("SHARD_PUCK")]
    [TestCase("SHARD_DRYBARK")]
    public void TreeGiftCritterShards_AreHelixForaging(string shard)
        => NameAt("Torrhus Canyon", new() { { shard, 3 } }).Should().Be("Helix Foraging");

    [Test]
    public void Pollendart_IsHelixHoneyLathering_AndHoneycombOutvaluesGroundhogs()
    {
        NameAt("Torrhus Canyon", new() { { "SHARD_POLLENDART", 4 } }).Should().Be("Helix Honey Lathering");
        NameAtPriced("Torrhus Canyon", new() { { "HONEYCOMB", 400 }, { "SHARD_GROUNDHOG", 2 } }, Round2Prices).Should().Be("Honeycomb Gathering");
    }

    [Test]
    [TestCase("Torrhus Heights", "SHARD_BLUE_JAY", 3)]
    [TestCase("Pangolin Hideaway", "SHARD_PANGOLIN", 3)]
    [TestCase("Critter Safari Entrance", "SHARD_BUNBUN", 4)]
    [TestCase("Spring Path", "SHARD_MOUNTAIN_GOAT", 3)]
    [TestCase("Spring Path", "SHARD_TIMIL", 15)]
    public void TorrhusCritterShards_AreTorrhusCanyonHunting(string zone, string shard, int count)
        => NameAt(zone, new() { { shard, count } }).Should().Be("Torrhus Canyon (Hunting)");

    [Test]
    public void TorrhusCanyonHunting_LogsOutvalueShards_AndTheSafariIsNotIncluded()
    {
        NameAtPriced("Torrhus Canyon", new() { { "ENCHANTED_HELIX_LOG", 150 }, { "SHARD_PANGOLIN", 3 } }, Round2Prices).Should().Be("Helix Foraging");
        NameAt("Critter Safari", new() { { "SHARD_BUNBUN", 4 } }).Should().NotBe("Torrhus Canyon (Hunting)");
        // a forager's few critter shards outvalue the raw logs or honeycomb of a short period: the hunt is only the fallback
        NameAtPriced("Torrhus Canyon", new() { { "HELIX_LOG", 1000 }, { "SHARD_PANGOLIN", 3 } }, Round2Prices).Should().Be("Helix Foraging");
        NameAtPriced("Torrhus Canyon", new() { { "HONEYCOMB", 40 }, { "SHARD_BUNBUN", 4 } }, Round2Prices).Should().Be("Honeycomb Gathering");
    }

    [Test]
    public void TorrhusSprings_OtherSpringCreaturesAndVeilshroom()
    {
        NameAt("Torrhus Springs", new() { { "SHARD_DUSTYBIT", 3 }, { "RUBY_VEILSHROOM", 20 } }).Should().Be("Spring Critters (Hunting)");
        NameAt("Spring Depths", new() { { "RUBY_VEILSHROOM", 25 } }).Should().Be("Spring Critters (Hunting)");
    }

    [Test]
    public void MagmaUrchin_AtTheStronghold_IsBladesoul()
        => NameAt("Stronghold", new() { { "MAGMA_URCHIN", 1 } }).Should().Be("Bladesoul");

    [Test]
    [TestCase("COMPACTED_MOONFLOWER", "Moonflower Farming")]
    [TestCase("COMPACTED_WILD_ROSE", "Wild Rose Farming")]
    [TestCase("MUTANT_NETHER_STALK", "Nether Wart Farming")]
    [TestCase("POLISHED_PUMPKIN", "Pumpkin Farming")]
    [TestCase("ENCHANTED_COOKIE", "Cocoa Beans Farming")]
    [TestCase("ENCHANTED_HUGE_MUSHROOM_1", "Mushroom Farming")]
    [TestCase("ENCHANTED_HUGE_MUSHROOM_2", "Mushroom Farming")]
    [TestCase("ENCHANTED_HAY_BALE", "Wheat Farming")]
    [TestCase("TIGHTLY_TIED_HAY_BALE", "Wheat Farming")]
    public void CompactedCropForms_AreTheirCropTask(string tag, string expected)
    {
        NameAt("Plot - 3", new() { { tag, 3 } }).Should().Be(expected);
        PestEvidenceCrops().Should().Contain(tag);
    }

    private static HashSet<string> PestEvidenceCrops() => PestEvidence.Crops;

    [Test]
    public void BurnedBoxOfSeeds_IsNotWheatFarming()
    {
        // composter fuel: -130 boxes next to a garden chip were booked as Wheat Farming once the box detected it
        NameAtPriced("The Garden", new() { { "BOX_OF_SEEDS", -130 }, { "HYPERCHARGE_GARDEN_CHIP", 1 } }, Round2Prices).Should().NotBe("Wheat Farming");
        NameAt("Plot - 3", new() { { "BOX_OF_SEEDS", 3 } }).Should().NotBe("Wheat Farming");
        PestEvidence.Crops.Should().NotContain("BOX_OF_SEEDS");
    }

    [Test]
    public void CompactedCropWithOtherCropOrPestShard_KeepsTheCompactedCrop()
    {
        NameAtPriced("The Garden", new() { { "MUTANT_NETHER_STALK", 2 }, { "ENCHANTED_PUMPKIN", 30 } }, Round2Prices).Should().Be("Nether Wart Farming");
        NameAtPriced("Plot - 2", new() { { "COMPACTED_MOONFLOWER", 2 }, { "SHARD_CRICKET", 1 } }, Round2Prices).Should().Be("Moonflower Farming");
    }

    [Test]
    public void DragonsNestEndStone_IsEndStoneMining()
    {
        NameAt("Dragon's Nest", new() { { "ENCHANTED_ENDSTONE", 3444 } }).Should().Be("End Stone Mining");
        NameAt("Dragon's Nest", new() { { "ENCHANTED_ENDSTONE", 6232 }, { "ENDER_STONE", 40320 } }).Should().Be("End Stone Mining");
        NameAtPriced("Dragon's Nest", new() { { "ENCHANTED_ENDSTONE", 2900 }, { "OBSIDIAN", 40 } }, Round2Prices).Should().Be("End Stone Mining");
    }

    [Test]
    public void EndStoneNextToOtherEndActivity_KeepsTheOtherTask()
    {
        NameAtPriced("Zealot Bruiser Hideout", new() { { "ENDER_PEARL", 150 }, { "ENCHANTED_ENDER_PEARL", 12 }, { "ENCHANTED_ENDSTONE", 2 } }, Round2Prices)
            .Should().Be("Zealots (FD)");
        NameAtPriced("Dragon's Nest", new() { { "SHARD_DRACONIC", 2 }, { "SUMMONING_EYE", -4 }, { "ENCHANTED_ENDSTONE", 20 } }, Round2Prices)
            .Should().Be("Ender Dragon");
    }

    [Test]
    public void FewEnchantedEndStoneNextToEnemyDrops_StaysZealots()
    {
        // production 2026-10-11: one Enchanted End Stone (254 coins) outvalued 33 pearls and took the period
        NameAtPriced("Void Sepulture", new() { { "ENDER_PEARL", 33 }, { "ENCHANTED_ENDSTONE", 1 } }, Round2Prices).Should().Be("Zealots (FD)");
        // (a Mite Gel period like "29 Mite Gel, 36 Enchanted End Stone" is node mining, see EnderNodesTaskTests)
        NameAtPriced("Dragon's Nest", new() { { "ENCHANTED_ENDSTONE", 10 }, { "CRYSTAL_FRAGMENT", 2 }, { "ENCHANTED_ENDER_PEARL", 3 } }, Round2Prices)
            .Should().Be("Zealots (FD)");
    }

    [Test]
    public void BlazeSlayerRareBossDrops_AreBlazeSlayer()
    {
        NameAtPriced("Crimson Isle", new() { { "ENCHANTMENT_SMOLDERING_1", 1 }, { "BLAZE_ROD", 3 } }, Round2Prices).Should().NotBe("Blaze Slayer");
        NameAt("Crimson Isle", new() { { "ENCHANTMENT_ULTIMATE_REITERATE_1", 1 } }).Should().Be("Blaze Slayer");
        NameAt("Crimson Isle", new() { { "CRUDE_GABAGOOL_DISTILLATE", 1 } }).Should().Be("Blaze Slayer");
        NameAt("Crimson Isle", new() { { "POTION_wisp_ice", 1 } }).Should().Be("Blaze Slayer");
    }

    // ── 2026-10-20 production round ──

    [Test]
    public void JudgementCoreAtTheHideoutIsAVoidgloomFightNotZealots()
        => NameAt("Zealot Bruiser Hideout", new() { { "JUDGEMENT_CORE", 1 }, { "ENDER_PEARL", 94 }, { "ROUGH_AMETHYST_GEM", 1216 } })
            .Should().StartWith("T4 Voidglooms");

    [TestCase("NULL_ATOM")]
    [TestCase("TRANSMISSION_TUNER")]
    [TestCase("ETHERWARP_MERGER")]
    public void VoidgloomBossDropNextToPearlsIsTheSlayer(string drop)
        => NameAt("Void Sepulture", new() { { drop, 1 }, { "ENDER_PEARL", 30 } }).Should().StartWith("T4 Voidglooms");

    // ── A consumed/sold item only detects the task it is a cost of ──

    [Test]
    public void FearMongererCandySpend_IsNotSpookyFishing()
        => NameAt("Village", new() { { "PURPLE_CANDY", -64 }, { "GREEN_CANDY", -128 } }).Should().NotBe("Spooky Fishing");

    [Test]
    public void GoldenToothCraftFlip_IsNotDiana()
        => NameAt("Bazaar Alley", new() { { "GOLDEN_TOOTH", 4 }, { "WOLF_TOOTH", -768 }, { "ENCHANTED_GOLD", -256 }, { "BAZAAR_PURCHASE", -3_000_000 } })
            .Should().NotStartWith("Diana");

    [Test]
    public void DrinkingExpBottles_IsNotExperimentationTable()
        => NameAt("Village", new() { { "GRAND_EXP_BOTTLE", -32 } }).Should().NotBe("Experimentation Table");

    [Test]
    public void DungeonFloorWithOnlyChestCostAndEssence_StillClassifiesToFloor()
        => NameAt("The Catacombs (M7)", new() { { "DUNGEON_CHEST_COST", -2_000_000 }, { "ESSENCE_WITHER", 40 } }).Should().Be("M7");

    [Test]
    public void PlacedSummoningEyesOnly_StillClassifiesToEnderDragon()
        => NameAt("Dragon's Nest", new() { { "SUMMONING_EYE", -2 } }).Should().Be("Ender Dragon");

    [Test]
    public void BayouFestivalPeriod_IsSpookyFishing()
        => NameAt("Backwater Bayou", new()
        {
            { "PURPLE_CANDY", 51 }, { "GREEN_CANDY", 395 }, { "WEREWOLF_SKIN", 3 }, { "PUMPKIN", 878 },
            { "ENCHANTED_PUMPKIN", 26 }, { "PRISMARINE_CRYSTALS", 63 }, { "SPOOKY_BAIT", -59 }
        }).Should().Be("Spooky Fishing (Backwater Bayou)");

    [Test]
    public void PlainBayouPeriod_StaysBayouFishing()
        => NameAt("Backwater Bayou", new() { { "RAW_FISH", 100 }, { "WATER_LILY", 40 }, { "PRISMARINE_CRYSTALS", 20 } }).Should().Be("Bayou Fishing");

    [Test]
    public void SpookyBaitOnlyAtFishingZone_IsSpookyFishing()
        => NameAt("Spider's Den", new() { { "SPOOKY_BAIT", -40 } }).Should().Be("Spooky Fishing");

    [TestCase("LUCKY_HOOF")]
    [TestCase("PHANTOM_HOOK")]
    [TestCase("PHANTOM_ROD")]
    [TestCase("PET_ITEM_VAMPIRE_FANG")]
    public void NewSpookyExclusiveDrops_ClassifyToSpookyFishing(string drop)
        => NameAt("Backwater Bayou", new() { { drop, 1 }, { "RAW_FISH", 100 } }).Should().Be("Spooky Fishing (Backwater Bayou)");
}
