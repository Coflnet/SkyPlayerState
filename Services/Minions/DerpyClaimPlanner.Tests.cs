using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class DerpyClaimPlannerTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>A redstone minion that fills <paramref name="perHour"/> slots an hour (no fuel, so the lore delay is the delay).</summary>
    private static PlacedMinion Minion(double heldSlots, double perHour = 1, int unlocked = 10, int x = 0, MinionStack[]? storage = null,
        string? shipping = null, DateTime? seen = null) => new()
    {
        GeneratorTag = "REDSTONE_GENERATOR_9", Type = "REDSTONE", Tier = 9, SecondsBetweenActions = 4.5 * 3600 / (128 * perHour),
        UnlockedSlots = unlocked, Position = new MinionPosition(x, 70, 0), SeenAt = seen ?? Now, Shipping = shipping,
        Storage = storage ?? HeldAsStacks(heldSlots)
    };

    private static MinionStack[] HeldAsStacks(double slots)
    {
        var items = (int)Math.Round(slots * 64);
        var stacks = Enumerable.Repeat(new MinionStack("REDSTONE", 64), items / 64).ToList();
        if (items % 64 > 0)
            stacks.Add(new MinionStack("REDSTONE", items % 64));
        return stacks.ToArray();
    }

    private static DerpyOutlook Scheduled(double hoursAway)
    {
        var start = Now.AddHours(hoursAway);
        return new DerpyOutlook(DerpyStatus.Scheduled, 536, start, start + TimeSpan.FromHours(124));
    }

    private static DerpyClaimPlan Plan(DerpyOutlook outlook, ClaimOptions? options = null, params PlacedMinion[] minions)
        => DerpyClaimPlanner.PlanBeforeTerm(minions, outlook, Now, options);

    private static MinionClaim Single(DerpyClaimPlan plan) => plan.Trips.Single().Claims.Single();

    [Test]
    public void NoOverflowBeforeTheTerm_NeedsNoClaim()
    {
        var plan = Plan(Scheduled(10), null, Minion(0));

        plan.Trips.Should().BeEmpty("10 slots in 10 hours just fill 10 slots: E = 0");
        plan.HeldSlots.Should().Be(0);
        plan.NextEventAt.Should().BeNull();
    }

    [Test]
    public void FarTerm_ButAlreadyUnderCapacity_HoldsTheSlotsForDerpy()
    {
        var plan = Plan(Scheduled(3), null, Minion(5));

        plan.Trips.Should().BeEmpty();
        plan.HeldSlots.Should().BeApproximately(5, 1e-6);
    }

    [Test]
    public void OverflowOfTwoPointThreeSlots_ClaimsThree()
    {
        var plan = Plan(Scheduled(10), null, Minion(0, storage: [new("REDSTONE", 64), new("REDSTONE", 64), new("REDSTONE", 19)]));

        var claim = Single(plan);
        claim.OverflowSlots.Should().BeApproximately(2.297, 0.001);
        claim.Slots.Should().Be(3);
        claim.CollectAll.Should().BeFalse();
        claim.Stacks.Should().HaveCount(3);
        plan.HeldSlots.Should().BeApproximately(0, 1e-6, "the whole 2.3 occupied slots are claimed");
    }

    [Test]
    public void OverflowOfTheWholeCapacity_CollectsAll()
    {
        var claim = Single(Plan(Scheduled(10), null, Minion(10)));

        claim.CollectAll.Should().BeTrue();
        claim.Stacks.Should().HaveCount(10);
    }

    [Test]
    public void AlreadyFullMinion_IsDueNow()
    {
        var claim = Single(Plan(Scheduled(10), null, Minion(10)));

        claim.WindowStart.Should().Be(Now);
        claim.FullAt.Should().Be(Now);
        claim.DueAt.Should().Be(Now);
    }

    [Test]
    public void ClaimWindow_RunsFromWhenKSlotsAreFilledUntilFull_AndTheReminderLeadsFullness()
    {
        // 2 slots held, 12 h to go: O at T = 14, E = 4; 4 slots are held after 2 h, full after 8 h
        var claim = Single(Plan(Scheduled(12), null, Minion(2)));

        claim.Slots.Should().Be(4);
        claim.WindowStart.Should().BeCloseTo(Now.AddHours(2), TimeSpan.FromSeconds(1));
        claim.FullAt.Should().BeCloseTo(Now.AddHours(8), TimeSpan.FromSeconds(1));
        claim.DueAt.Should().BeCloseTo(Now.AddHours(8) - MinionMechanics.ReminderLead, TimeSpan.FromSeconds(1));
    }

    [Test]
    public void CollectAllReminder_IsALeadBeforeFull_ButNeverBeforeNow()
    {
        // 9.9 slots held: E = 9.9, k = 10 = collect all, only 6 minutes until full: the lead would be before now
        var claim = Single(Plan(Scheduled(10), null, Minion(9.9)));

        claim.DueAt.Should().Be(Now);
        claim.WindowStart.Should().Be(Now);
    }

    [Test]
    public void CollectAllReminder_LeadsFullnessByTheReminderLead()
    {
        // 1.5 slots an hour: full after 6.7 h, the term in 14 h overflows the whole capacity
        var claim = Single(Plan(Scheduled(14), null, Minion(0, perHour: 1.5)));

        claim.CollectAll.Should().BeTrue();
        claim.FullAt.Should().BeCloseTo(Now.AddHours(10 / 1.5), TimeSpan.FromSeconds(1));
        claim.DueAt.Should().Be(claim.FullAt - MinionMechanics.ReminderLead);
        claim.WindowStart.Should().Be(claim.DueAt);
    }

    [Test]
    public void ClaimsWithOpenWindowsShareTheFirstTrip_LaterWindowsGetTheirOwn()
    {
        var early = Minion(4, x: 1);
        var second = Minion(3, x: 2);
        var late = Minion(0, perHour: 1.5, x: 3);   // E = 21 - 10 = 11 >= capacity: collect all once full, after 6.7 h

        var plan = Plan(Scheduled(14), null, early, second, late);

        plan.Trips.Should().HaveCount(2);
        plan.Trips[0].Claims.Select(c => c.Minion.Position!.X).Should().BeEquivalentTo([1, 2]);
        plan.Trips[0].At.Should().Be(plan.Trips[0].Claims.Min(c => c.DueAt));
        plan.Trips[1].Claims.Single().Minion.Position!.X.Should().Be(3);
        plan.Trips[1].At.Should().BeAfter(plan.Trips[0].At);
        plan.NextEventAt.Should().Be(plan.Trips[0].At);
    }

    [Test]
    public void FirstTrip_TakesAMinionWhoseReminderIsLater_WhenItsWindowIsOpen()
    {
        var soon = Minion(4, x: 1);
        var roomy = Minion(8, unlocked: 20, x: 2);   // E = 8 + 14 - 20 = 2, due much later than the first

        var plan = Plan(Scheduled(14), null, soon, roomy);

        plan.Trips.Should().ContainSingle();
        plan.Trips[0].Claims.Should().HaveCount(2);
        plan.Trips[0].At.Should().Be(plan.Trips[0].Claims.Min(c => c.DueAt));
        plan.Trips[0].Claims.Max(c => c.DueAt).Should().BeAfter(plan.Trips[0].At);
    }

    [Test]
    public void Stacks_RawBeforeEnchanted_ThenFullestFirst()
    {
        var minion = Minion(0, unlocked: 10, storage:
        [
            new("ENCHANTED_REDSTONE", 64), new("REDSTONE", 40), new("REDSTONE", 64), new("REDSTONE", 10), new("REDSTONE", 64), new("REDSTONE", 64), new("REDSTONE", 64), new("REDSTONE", 64), new("REDSTONE", 64), new("REDSTONE", 64),
        ]);
        // 8.8 slots held, the term in 4 h: E = 8.8 + 4 - 10 = 2.8, three full raw stacks cover it
        var claim = Single(Plan(Scheduled(4), null, minion));

        claim.Stacks.Select(s => s.Tag).Should().NotContain("ENCHANTED_REDSTONE", "enchanted items are kept for Derpy's exp until the raw ones cover it");
        claim.Stacks.Take(3).Should().OnlyContain(s => s.Count == 64, "fullest first among the raw ones");
    }

    [Test]
    public void Stacks_LowestSkillExpFirstWhenKnown()
    {
        var minion = Minion(0, storage: [new("REDSTONE", 64), new("DIAMOND", 64), new("ENCHANTED_REDSTONE", 64), ..HeldAsStacks(7)]);
        var xp = new Dictionary<string, double> { ["DIAMOND"] = 1, ["REDSTONE"] = 3, ["ENCHANTED_REDSTONE"] = 480 };
        var options = new ClaimOptions { ItemXp = tag => xp.GetValueOrDefault(tag) };

        var claim = Single(Plan(Scheduled(4), options, minion));

        claim.Stacks[0].Tag.Should().Be("DIAMOND");
        claim.Stacks.Select(s => s.Tag).Should().NotContain("ENCHANTED_REDSTONE");
    }

    [Test]
    public void Stacks_NotYetCoveringTheOverflow_AreDescribedByCountOnly()
    {
        // 2 slots held, the claim needs 4 once they are filled: the text cannot name stacks that do not exist yet
        var claim = Single(Plan(Scheduled(12), null, Minion(2)));

        claim.CollectAll.Should().BeFalse();
        claim.Describe(t => t).Should().EndWith("take 4 stacks");
    }

    [Test]
    public void HopperMinion_NeedsNoClaim_AndIsCounted()
    {
        var plan = Plan(Scheduled(10), null, Minion(10, shipping: "ENCHANTED_HOPPER"));

        plan.Trips.Should().BeEmpty("a full minion with a hopper keeps selling instead of losing its items");
        plan.HopperSkipped.Should().Be(1);
    }

    [Test]
    public void MinionWithoutARate_IsCounted()
    {
        var unknown = Minion(1) with { Type = "LILY_PAD", GeneratorTag = "LILY_PAD_GENERATOR_7", SecondsBetweenActions = null };

        Plan(Scheduled(10), null, unknown).WithoutRate.Should().Be(1);
    }

    [TestCase(DerpyStatus.Unknown)]
    [TestCase(DerpyStatus.InOffice)]
    public void NoScheduledTerm_PlansNothing(DerpyStatus status)
        => Plan(new DerpyOutlook(status, 536, Now.AddHours(10), Now.AddHours(134)), null, Minion(10)).Trips.Should().BeEmpty();

    [Test]
    public void AfterTheTermStart_PlansNothing()
        => Plan(Scheduled(-1), null, Minion(10)).Trips.Should().BeEmpty();

    [Test]
    public void ViewAfterTheClaim_NeedsNoMoreClaim()
    {
        // the mod re-uploads the menu when its contents change: a fresh row showing the stacks taken plans no claim
        var before = Plan(Scheduled(10), null, Minion(4, x: 5));
        var after = Plan(Scheduled(10), null, Minion(0, x: 5, seen: Now.AddMinutes(1)));

        before.Trips.Should().NotBeEmpty();
        after.Trips.Should().BeEmpty();
    }

    [Test]
    public void ClaimText_NamesMinionPositionAndStacks()
    {
        var minion = Minion(0, x: 12, storage: [new("REDSTONE", 64), new("REDSTONE", 64), new("REDSTONE", 64), new("DIAMOND", 64), ..HeldAsStacks(6)])
            with { Position = new MinionPosition(12, 70, -3) };
        var claim = Single(Plan(Scheduled(4), new ClaimOptions { ItemXp = t => t == "DIAMOND" ? 1 : 3 }, minion));

        var text = claim.Describe(tag => tag == "REDSTONE" ? "Redstone Dust" : "Diamond");

        text.Should().StartWith("Redstone IX (12, 70, -3): take ");
        text.Should().Contain("1 stack of Diamond").And.Contain("stacks of Redstone Dust");
    }

    [Test]
    public void CollectAllText()
        => Single(Plan(Scheduled(10), null, Minion(10))).Describe(t => t).Should().Be("Redstone IX (0, 70, 0): collect all");

    // mode C: Derpy is mayor

    private static DerpyOutlook InOffice(double startedHoursAgo)
    {
        var start = Now.AddHours(-startedHoursAgo);
        return new DerpyOutlook(DerpyStatus.InOffice, 536, start, start + TimeSpan.FromHours(124));
    }

    [Test]
    public void DuringTheTerm_AllIsCollectedNow_ThenRefillAndFinal()
    {
        var plan = DerpyTermPlanner.PlanDuringTerm([Minion(5, x: 1), Minion(2, x: 2, perHour: 0.1)], InOffice(1), Now);

        plan.Trips.Select(t => t.Kind).Should().Equal(ClaimTripKind.Start, ClaimTripKind.Refill, ClaimTripKind.Refill, ClaimTripKind.Final);
        plan.Trips[0].At.Should().Be(Now);
        plan.Trips[0].Claims.Should().OnlyContain(c => c.CollectAll).And.HaveCount(2);
        // empty at 2x: 10 slots / 2 per hour = 5 h, reminder a lead earlier; the slow minion refills after 50 h, still within the term
        plan.Trips[1].At.Should().BeCloseTo(Now.AddHours(5) - MinionMechanics.ReminderLead, TimeSpan.FromSeconds(1));
        plan.Trips[1].Claims.Should().HaveCount(1);
        plan.Trips[2].At.Should().BeCloseTo(Now.AddHours(50) - MinionMechanics.ReminderLead, TimeSpan.FromSeconds(1));
        plan.Trips[3].At.Should().Be(InOffice(1).TermEnd - MinionMechanics.EndLead);
        plan.Trips[3].Claims.Should().HaveCount(2);
    }

    [Test]
    public void DuringTheTerm_RefillsWithinTheBatchHorizonShareATrip()
    {
        var plan = DerpyTermPlanner.PlanDuringTerm([Minion(0, perHour: 1, x: 1), Minion(0, perHour: 0.98, x: 2)], InOffice(1), Now);

        plan.Trips.Single(t => t.Kind == ClaimTripKind.Refill).Claims.Should().HaveCount(2);
    }

    [Test]
    public void MinionRefillingAfterTheTermEnds_GetsNoSecondCollect()
    {
        var plan = DerpyTermPlanner.PlanDuringTerm([Minion(3, perHour: 0.02)], InOffice(1), Now);

        plan.Trips.Select(t => t.Kind).Should().Equal(ClaimTripKind.Start, ClaimTripKind.Final);
    }

    [Test]
    public void TermRunningForHalfAnHour_CollectsNow()
        => DerpyTermPlanner.PlanDuringTerm([Minion(3)], InOffice(0.5), Now).Trips[0].At.Should().Be(Now);

    [Test]
    public void AfterTheFinalCollect_OnlyTheStartRemains()
    {
        var outlook = InOffice(123.9);

        var plan = DerpyTermPlanner.PlanDuringTerm([Minion(3)], outlook, Now);

        plan.Trips.Select(t => t.Kind).Should().Equal(ClaimTripKind.Start);
    }

    [TestCase(DerpyStatus.Scheduled)]
    [TestCase(DerpyStatus.Unknown)]
    public void NotInOffice_PlansNothingForTheTerm(DerpyStatus status)
        => DerpyTermPlanner.PlanDuringTerm([Minion(1)], new DerpyOutlook(status, 536, Now.AddHours(5), Now.AddHours(129)), Now).Trips.Should().BeEmpty();

    [Test]
    public void ExpiredTerm_PlansNothing()
        => DerpyTermPlanner.PlanDuringTerm([Minion(1)], InOffice(125), Now).Trips.Should().BeEmpty();

    [Test]
    public void MinionViewedEmptyInTheTerm_NeedsNoStartCollect_AndRefillsFromItsView()
    {
        var outlook = InOffice(1);
        var emptied = Minion(0, x: 1, seen: Now.AddMinutes(-10));

        var plan = DerpyTermPlanner.PlanDuringTerm([emptied, Minion(5, x: 2)], outlook, Now);

        plan.Trips.First(t => t.Kind == ClaimTripKind.Start).Claims.Select(c => c.Minion.Position!.X).Should().Equal(2);
        plan.Trips.First(t => t.Kind == ClaimTripKind.Refill).Claims.Select(c => c.Minion.Position!.X).Should().Contain(1);
    }

    [Test]
    public void MinionViewedBeforeTheTermStart_IsCollectedAtTheStart()
    {
        var outlook = InOffice(1);
        var old = Minion(0, x: 1, seen: Now.AddHours(-5));

        DerpyTermPlanner.PlanDuringTerm([old], outlook, Now).Trips[0].Kind.Should().Be(ClaimTripKind.Start);
    }
}
