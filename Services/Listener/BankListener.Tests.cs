#nullable disable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tests;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class BankListenerTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly DateTime At = new(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);

    private static MockedUpdateArgs Args(string title, List<Item> items, DateTime? receivedAt = null, StateObject state = null, Guid? profile = null)
    {
        state ??= new StateObject { PlayerId = "Ekwav", McInfo = new McInfo { Uuid = Guid.NewGuid(), Name = "Ekwav" }, ExtractedInfo = new ExtractedInfo() };
        state.ExtractedInfo.CurrentProfileId = profile ?? Profile;
        return new MockedUpdateArgs
        {
            currentState = state,
            msg = new UpdateMessage
            {
                Kind = UpdateMessage.UpdateKind.INVENTORY, UserId = "synthetic", ReceivedAt = receivedAt ?? At,
                Chest = new ChestView { Name = title, Items = items }
            }
        };
    }

    [Test]
    public async Task AccountMenu_WritesTheReadingOfTheProfileWithTheUpdateTime()
    {
        var args = Args("Co-op Bank Account", ComposterParserTests.Sample("bankCoopAccount", 2));

        await new BankListener().Process(args);

        var coop = args.currentState.ExtractedInfo.Bank[Profile].CoOp;
        (coop.Balance, coop.BalanceSeenAt, coop.NextInterestAt).Should().Be((7_225_817.3, At, At.AddHours(11)));
    }

    [Test]
    public async Task MenusOfOneVisit_AreMergedIntoOneReading()
    {
        var bank = Args("Bank", ComposterParserTests.Sample("bankMenu", 1));
        await new BankListener().Process(bank);
        var personal = Args("Personal Bank Account", ComposterParserTests.Sample("bankPersonalAccount", 1), At.AddMinutes(1), bank.currentState);
        await new BankListener().Process(personal);

        var reading = bank.currentState.ExtractedInfo.Bank[Profile];

        (reading.Tier, reading.CoOp.Balance, reading.Personal.Tranches.Count).Should().Be(("Premier", 371_000_414.8, 5));
    }

    [Test]
    public async Task OtherProfile_GetsItsOwnReading()
    {
        var first = Args("Co-op Bank Account", ComposterParserTests.Sample("bankCoopAccount", 2));
        await new BankListener().Process(first);
        var second = Args("Co-op Bank Account", ComposterParserTests.Sample("bankCoopAccount", 1), At, first.currentState, Guid.NewGuid());
        await new BankListener().Process(second);

        first.currentState.ExtractedInfo.Bank.Should().HaveCount(2);
        first.currentState.ExtractedInfo.Bank[Profile].CoOp.Balance.Should().Be(7_225_817.3);
    }

    [Test]
    public async Task OlderView_DoesNotReplaceTheNewerReading()
    {
        var newer = Args("Co-op Bank Account", ComposterParserTests.Sample("bankCoopAccount", 2), At);
        await new BankListener().Process(newer);
        var older = Args("Co-op Bank Account", ComposterParserTests.Sample("bankCoopAccount", 1), At.AddMinutes(-5), newer.currentState);
        await new BankListener().Process(older);

        newer.currentState.ExtractedInfo.Bank[Profile].CoOp.Balance.Should().Be(7_225_817.3);
    }

    [Test]
    public async Task OtherMenusUnknownProfileAlphaNetworkAndOtherKinds_AreSkipped()
    {
        var other = Args("Auction View", ComposterParserTests.Sample("bankMenu", 0));
        var noProfile = Args("Bank", ComposterParserTests.Sample("bankMenu", 0), profile: Guid.Empty);
        var alpha = Args("Bank", ComposterParserTests.Sample("bankMenu", 0));
        alpha.currentState.ExtractedInfo.OnAlphaNetwork = true;
        var tab = Args("Bank", ComposterParserTests.Sample("bankMenu", 0));
        tab.msg.Kind = UpdateMessage.UpdateKind.Tab;

        foreach (var args in new[] { other, noProfile, alpha, tab })
            await new BankListener().Process(args);

        new[] { other, noProfile, alpha, tab }.Should().OnlyContain(a => a.currentState.ExtractedInfo.Bank.Count == 0);
    }

    [Test]
    public void CopyConstructor_AndMessagePack_KeepTheReading()
    {
        var info = new ExtractedInfo();
        BankParser.ApplyAccount(info.Bank[Profile] = new BankReading(), false, ComposterParserTests.Sample("bankCoopAccount", 0), At);
        info.Bank[Profile].Tier = "Premier";
        info.Bank[Profile].TierSeenAt = At;
        info.Bank[Profile].CoOp.InterestShare = 0.2;
        info.Bank[Profile].CoOp.DepositViewAt = At.AddMinutes(1);

        var copy = new ExtractedInfo(info);
        var packed = MessagePack.MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePack.MessagePackSerializer.Serialize(info));

        copy.Bank[Profile].Should().BeEquivalentTo(info.Bank[Profile]);
        copy.Bank[Profile].CoOp.Should().NotBeSameAs(info.Bank[Profile].CoOp);
        packed.Bank[Profile].Should().BeEquivalentTo(info.Bank[Profile]);
        packed.Bank[Profile].CoOp.InterestShare.Should().Be(0.2);
    }
}
