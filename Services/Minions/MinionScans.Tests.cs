#nullable disable
using System;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class MinionScansTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private ExtractedInfo info;

    [SetUp]
    public void Setup() => info = new ExtractedInfo { CurrentProfileId = Profile };

    private static PlacedMinion Minion(int x, DateTime at, bool chest = false) => new()
    {
        GeneratorTag = chest ? MinionChest.Tag : "LILY_PAD_GENERATOR_7", Position = new MinionPosition(x, 70, 0), SeenAt = at
    };

    /// <summary>Opens a minion like the listener does: previous seen time first, then the seen marker.</summary>
    private void Open(int x, DateTime at, bool chest = false)
    {
        MinionScans.Opened(info, Minion(x, at, chest));
        info.MinionsSeenAt[Profile] = at;
    }

    private void Placed(int placed, DateTime at) => info.MinionCounts[Profile] = new MinionCountReading { Placed = placed, Max = 31, SeenAt = at };

    [Test]
    public void FirstMenu_StartsAPass_CountingDistinctMinions()
    {
        Placed(5, T0);
        Open(1, T0);
        Open(2, T0.AddMinutes(1));
        Open(2, T0.AddMinutes(2));

        MinionScans.Active(info, Profile, T0.AddMinutes(3)).Should().Be(new ActiveMinionScan(2, 5, false));
    }

    [Test]
    public void UnknownPlacedCount_HasNoTotal()
    {
        Open(1, T0);

        MinionScans.Active(info, Profile, T0).Should().Be(new ActiveMinionScan(1, null, false));
    }

    [Test]
    public void StalePlacedCount_IsNotUsed()
    {
        Placed(5, T0 - TimeSpan.FromDays(8));
        Open(1, T0);

        MinionScans.Active(info, Profile, T0).Total.Should().BeNull();
    }

    [Test]
    public void OpeningEveryPlacedMinion_FinishesThePass_AndAGrownCountDoesNotBringItBack()
    {
        Placed(2, T0);
        Open(1, T0);
        Open(2, T0.AddMinutes(1));
        MinionScans.Active(info, Profile, T0.AddMinutes(1)).Should().BeNull();

        Placed(3, T0.AddMinutes(2));
        MinionScans.FinishIfComplete(info, Profile);
        MinionScans.Active(info, Profile, T0.AddMinutes(2)).Should().BeNull("the pass was complete when the count grew");
    }

    [Test]
    public void ShrinkingPlacedCount_FinishesThePassByTheTabReading()
    {
        Placed(5, T0);
        Open(1, T0);
        Open(2, T0);

        Placed(2, T0.AddMinutes(1));
        MinionScans.FinishIfComplete(info, Profile);

        info.MinionScans[Profile].Finished.Should().BeTrue();
    }

    [Test]
    public void NoMinionOpenedForTheIdleTimeout_EndsThePass()
    {
        Placed(5, T0);
        Open(1, T0);

        MinionScans.Active(info, Profile, T0 + MinionScans.IdleTimeout).Should().NotBeNull();
        MinionScans.Active(info, Profile, T0 + MinionScans.IdleTimeout + TimeSpan.FromSeconds(1)).Should().BeNull();
    }

    [Test]
    public void FreshRows_DoNotStartAPass()
    {
        info.MinionsSeenAt[Profile] = T0 - TimeSpan.FromDays(1);

        Open(1, T0);

        info.MinionScans.Should().BeEmpty();
    }

    [Test]
    public void RowsOlderThanAWeek_StartARefreshPass()
    {
        info.MinionsSeenAt[Profile] = T0 - TimeSpan.FromDays(9);

        Open(1, T0);

        MinionScans.Active(info, Profile, T0).Refresh.Should().BeTrue();
    }

    [Test]
    public void RowsBeyondTheTtl_StartAFirstScanPass()
    {
        info.MinionsSeenAt[Profile] = T0 - CassandraPlacedMinionStore.Ttl - TimeSpan.FromDays(1);

        Open(1, T0);

        MinionScans.Active(info, Profile, T0).Refresh.Should().BeFalse();
    }

    [Test]
    public void MinionChestView_KeepsThePassButIsNoMinion()
    {
        Open(9, T0, chest: true);
        Open(1, T0.AddMinutes(1));

        MinionScans.Active(info, Profile, T0.AddMinutes(1)).Opened.Should().Be(1);
    }

    [Test]
    public void PassRemembersThePreviousSeenTime()
    {
        var previous = T0 - TimeSpan.FromDays(9);
        info.MinionsSeenAt[Profile] = previous;

        Open(1, T0);

        info.MinionScans[Profile].PreviousSeenAt.Should().Be(previous);
    }

    [Test]
    public void FirstScan_HasNoPreviousSeenTime()
    {
        Open(1, T0);

        info.MinionScans[Profile].PreviousSeenAt.Should().BeNull();
    }

    [Test]
    public void PassThatIdledOut_IsResumedByTheNextMinionWithItsKeys()
    {
        Placed(20, T0);
        Open(1, T0);
        Open(2, T0.AddMinutes(1));
        Open(3, T0.AddMinutes(2));
        MinionScans.Active(info, Profile, T0.AddMinutes(13)).Should().BeNull("idle");

        Open(4, T0.AddMinutes(13));

        MinionScans.Active(info, Profile, T0.AddMinutes(13)).Should().Be(new ActiveMinionScan(4, 20, false));
    }

    [Test]
    public void PassWithoutAKnownTotal_IsNotResumedAfterItIdledOut()
    {
        for (var i = 1; i <= 25; i++)
            Open(i, T0.AddSeconds(i));

        Open(26, T0.AddHours(1));

        MinionScans.Active(info, Profile, T0.AddHours(1)).Should().BeNull("a pass that cannot finish must not come back");
        info.MinionScans[Profile].Keys.Should().HaveCount(25);
    }

    [Test]
    public void PassWithATotal_IsNotResumedAfterTheResumeWindow()
    {
        Placed(20, T0);
        Open(1, T0);

        Open(2, T0 + MinionScans.ResumeWindow + TimeSpan.FromMinutes(1));

        info.MinionScans[Profile].Keys.Should().HaveCount(1);
        MinionScans.Active(info, Profile, T0 + MinionScans.ResumeWindow + TimeSpan.FromMinutes(1)).Should().BeNull();
    }

    [Test]
    public void PassThatIdledOutLongAgo_IsNotResumed()
    {
        Placed(20, T0);
        info.MinionsSeenAt[Profile] = T0 - TimeSpan.FromDays(9);
        Open(1, T0);

        info.MinionsSeenAt[Profile] = T0 + TimeSpan.FromDays(8);
        Open(2, T0 + TimeSpan.FromDays(8));

        info.MinionScans[Profile].Keys.Should().HaveCount(1, "the old pass ended; fresh rows start no new pass");
    }

    [Test]
    public void PlacedReadingOlderThanThePass_IsNotTheTotal_AndDoesNotFinishIt()
    {
        Placed(2, T0 - TimeSpan.FromDays(2));
        Open(1, T0);
        Open(2, T0.AddMinutes(1));
        Open(3, T0.AddMinutes(2));

        MinionScans.Active(info, Profile, T0.AddMinutes(2)).Should().Be(new ActiveMinionScan(3, null, false));
        info.MinionScans[Profile].Finished.Should().BeFalse();
    }

    [Test]
    public void PlacedReadingJustBeforeThePass_IsUsed()
    {
        Placed(5, T0 - TimeSpan.FromMinutes(4));
        Open(1, T0);

        MinionScans.Active(info, Profile, T0).Total.Should().Be(5);
    }

    [Test]
    public void FinishedPass_IsKept_AndAnotherProfileHasItsOwn()
    {
        Placed(1, T0);
        Open(1, T0);

        MinionScans.Active(info, Guid.NewGuid(), T0).Should().BeNull();
        info.MinionScans[Profile].Finished.Should().BeTrue();
    }

    [Test]
    public void CopyOfTheState_KeepsThePass()
    {
        Open(1, T0);

        var copy = new ExtractedInfo(info);
        copy.MinionScans[Profile].Keys.Add("x");

        copy.MinionScans[Profile].Keys.Should().HaveCount(2);
        info.MinionScans[Profile].Keys.Should().HaveCount(1);
    }

    [Test]
    public void Pass_SurvivesMessagePack()
    {
        Open(1, T0);

        var bytes = MessagePack.MessagePackSerializer.Serialize(info);
        var back = MessagePack.MessagePackSerializer.Deserialize<ExtractedInfo>(bytes);

        back.MinionScans[Profile].Keys.Should().Equal(info.MinionScans[Profile].Keys);
    }
}
