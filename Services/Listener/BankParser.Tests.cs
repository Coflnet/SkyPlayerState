#nullable disable
using System;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>Against the real samples of the production MenuSample store (Mock/bank*.json, names anonymised).</summary>
public class BankParserTests
{
    private static readonly DateTime Seen = new(2026, 12, 7, 1, 0, 0, DateTimeKind.Utc);

    [TestCase(0, 1_722_053d, null, null)]
    [TestCase(1, 371_000_414.8, "Premier", 1_000_000_000d)]
    [TestCase(2, 7_225_817.3, null, null)]
    public void BankMenu_ReadsBothBalancesTierAndCoOpLimit(int sample, double coop, string tier, double? limit)
    {
        var bank = new BankReading();

        BankParser.ApplyMenu(bank, ComposterParserTests.Sample("bankMenu", sample), Seen).Should().BeTrue();

        bank.CoOp.Balance.Should().Be(coop);
        bank.Personal.Balance.Should().Be(0, "the personal balance 0 is a reading, not unknown");
        bank.Tier.Should().Be(tier);
        bank.CoOp.Limit.Should().Be(limit);
        bank.CoOp.BalanceSeenAt.Should().Be(Seen);
        bank.CoOp.NextInterestAt.Should().BeNull("the bank menu shows no countdown");
        bank.Personal.InterestShare.Should().Be(0.2, "\"you will only earn 20% of it on your personal account\"");
        bank.CoOp.InterestShare.Should().Be(1);
    }

    [Test]
    public void PersonalAccount_FirstSample_ReadsBalanceLimitCountdownAndBaseTranches()
    {
        var bank = new BankReading();

        BankParser.ApplyAccount(bank, true, ComposterParserTests.Sample("bankPersonalAccount", 0), Seen).Should().BeTrue();

        var account = bank.Personal;
        (account.Balance, account.Limit, account.LastInterest).Should().Be((216_960.6, 50_000_000d, null));
        account.NextInterestAt.Should().Be(Seen.AddHours(11));
        account.InterestSeenAt.Should().Be(Seen);
        account.Tranches.Select(t => (t.UpTo, t.Rate)).Should().Equal((10_000_000d, 0.02), (15_000_000d, 0.01));
        bank.CoOp.Should().BeNull();
        account.InterestShare.Should().Be(1, "reached from the SkyBlock menu: a solo player's only account earns all of it");
    }

    [Test]
    public void PersonalAccount_AfterJoiningACoOp_IsInferredAgain_AsAFifth()
    {
        var bank = new BankReading();
        BankParser.ApplyAccount(bank, true, ComposterParserTests.Sample("bankPersonalAccount", 0), Seen);
        bank.Personal.InterestShare.Should().Be(1);

        BankParser.ApplyAccount(bank, true, ComposterParserTests.Sample("bankPersonalAccount", 1), Seen.AddDays(1));

        bank.Personal.InterestShare.Should().Be(0.2);
    }

    [Test]
    public void PersonalAccount_UnreadableCountdown_KeepsTheStoredCountdown()
    {
        var bank = new BankReading();
        BankParser.ApplyAccount(bank, true, ComposterParserTests.Sample("bankPersonalAccount", 0), Seen);
        var later = ComposterParserTests.Sample("bankPersonalAccount", 0);
        foreach (var item in later.Where(i => i?.Description != null))
            item.Description = item.Description.Replace("Interest in:", "Interest soon:");

        BankParser.ApplyAccount(bank, true, later, Seen.AddHours(2));

        bank.Personal.NextInterestAt.Should().Be(Seen.AddHours(11), "the line was not readable: keep the old value");
        bank.Personal.Tranches.Should().HaveCount(2);
    }

    [Test]
    public void PersonalAccount_ReachedFromTheBankMenu_EarnsAFifthOfTheInterest()
    {
        var bank = new BankReading();

        BankParser.ApplyAccount(bank, true, ComposterParserTests.Sample("bankPersonalAccount", 1), Seen);

        bank.Personal.InterestShare.Should().Be(0.2, "\"Go Back: To Bank\", Last interest 116,000 is 20% of the 580,000 its balance earned");
    }

    [Test]
    public void ShareTheBankMenuStated_IsNotOverwrittenByAnOlderAccountView()
    {
        var bank = new BankReading();
        BankParser.ApplyMenu(bank, ComposterParserTests.Sample("bankMenu", 1), Seen);

        BankParser.ApplyAccount(bank, true, ComposterParserTests.Sample("bankPersonalAccount", 0), Seen.AddMinutes(-1));

        bank.Personal.InterestShare.Should().Be(0.2, "the Bank menu reading is newer than this account view");
    }

    [Test]
    public void PersonalAccount_WithBonus_ReadsTheEffectiveRatesNotTheStruckBaseRates()
    {
        var bank = new BankReading();

        BankParser.ApplyAccount(bank, true, ComposterParserTests.Sample("bankPersonalAccount", 1), Seen);

        // "From 10M to 20M coins yields 1%1.16% interest": 1% is struck through, 1.16% is what the player gets
        bank.Personal.Tranches.Select(t => (t.UpTo, t.Rate)).Should().Equal(
            (10_000_000d, 0.0232), (20_000_000d, 0.0116), (30_000_000d, 0.0058), (50_000_000d, 0.00232), (160_000_000d, 0.00116));
        (bank.Personal.Balance, bank.Personal.Limit, bank.Personal.LastInterest).Should().Be((0.9, 200_000_000d, 116_000d));
    }

    [Test]
    public void PersonalAccount_ThirdSample_ReadsTierFromTheUpgradeButtonAndMatchesTheProjectedInterest()
    {
        var bank = new BankReading();

        BankParser.ApplyAccount(bank, true, ComposterParserTests.Sample("bankPersonalAccount", 2), Seen);

        bank.Tier.Should().Be("Super Deluxe");
        bank.Personal.Limit.Should().Be(500_000_000);
        // the menu's own "Projected: 50,173.9 coins (2.52%)"
        BankInterest.Of(bank.Personal.Tranches, bank.Personal.Balance.Value).Should().BeApproximately(50_173.9, 0.1);
    }

    [TestCase(0, 1_483_241_213.2, 6_000_000_000d, 887_012.5, 885_253.8)]
    [TestCase(1, 1_722_053d, 50_000_000d, 172_989d, 34_441.1)]
    [TestCase(2, 7_225_817.3, 50_000_000d, 123_849.9, 144_516.3)]
    public void CoOpAccount_ReadsTheAccountAndItsInterestMatchesTheProjectedOne(int sample, double balance, double limit, double last, double projected)
    {
        var bank = new BankReading();

        BankParser.ApplyAccount(bank, false, ComposterParserTests.Sample("bankCoopAccount", sample), Seen).Should().BeTrue();

        (bank.CoOp.Balance, bank.CoOp.Limit, bank.CoOp.LastInterest).Should().Be((balance, limit, last));
        BankInterest.Of(bank.CoOp.Tranches, balance).Should().BeApproximately(projected, 0.1);
        bank.Personal.Should().BeNull();
    }

    [Test]
    public void CoOpAccount_FirstSample_ReadsSixTranchesUpToFivePointTwoBillion()
    {
        var bank = new BankReading();

        BankParser.ApplyAccount(bank, false, ComposterParserTests.Sample("bankCoopAccount", 0), Seen);

        bank.CoOp.Tranches.Should().HaveCount(6);
        bank.CoOp.Tranches[^1].Should().BeEquivalentTo(new BankTranche { UpTo = 5_200_000_000, Rate = 0.00014 });
    }

    [TestCase(0, true, 133_269.2)]
    [TestCase(1, true, 73_744_452.4)]
    [TestCase(2, false, 7_225_817.3)]
    public void DepositMenu_ReadsTheBalanceOfTheAccountItsGoBackNames(int sample, bool personal, double balance)
    {
        var bank = new BankReading();

        BankParser.ApplyDeposit(bank, ComposterParserTests.Sample("bankDeposit", sample), Seen).Should().BeTrue();

        (personal ? bank.Personal : bank.CoOp).Balance.Should().Be(balance);
        (personal ? bank.CoOp : bank.Personal).Should().BeNull();
    }

    [Test]
    public void DepositMenu_KeepsTheInterestFieldsOfAnEarlierAccountView()
    {
        var bank = new BankReading();
        BankParser.ApplyAccount(bank, false, ComposterParserTests.Sample("bankCoopAccount", 2), Seen);

        BankParser.ApplyDeposit(bank, ComposterParserTests.Sample("bankDeposit", 2), Seen.AddMinutes(5));

        (bank.CoOp.NextInterestAt, bank.CoOp.InterestSeenAt, bank.CoOp.BalanceSeenAt).Should().Be((Seen.AddHours(11), Seen, Seen.AddMinutes(5)));
        bank.CoOp.DepositViewAt.Should().Be(Seen.AddMinutes(5), "a deposit made there is not visible in the menu");
    }

    [Test]
    public void AccountViewOlderThanTheBalance_StillUpdatesNewerInterestFields()
    {
        var bank = new BankReading();
        BankParser.ApplyAccount(bank, false, ComposterParserTests.Sample("bankCoopAccount", 2), Seen);
        BankParser.ApplyDeposit(bank, ComposterParserTests.Sample("bankDeposit", 2), Seen.AddMinutes(10));

        BankParser.ApplyAccount(bank, false, ComposterParserTests.Sample("bankCoopAccount", 1), Seen.AddMinutes(5)).Should().BeTrue();

        (bank.CoOp.Balance, bank.CoOp.BalanceSeenAt).Should().Be((7_225_817.3, Seen.AddMinutes(10)));
        (bank.CoOp.LastInterest, bank.CoOp.InterestSeenAt).Should().Be((172_989d, Seen.AddMinutes(5)));
    }

    [Test]
    public void BankMenuOlderThanTheCoOpData_KeepsTierAndLimit()
    {
        var bank = new BankReading();
        BankParser.ApplyMenu(bank, ComposterParserTests.Sample("bankMenu", 1), Seen);
        var older = ComposterParserTests.Sample("bankMenu", 1);
        older.First(i => i?.ItemName == "Bank Upgrades").Description = older.First(i => i?.ItemName == "Bank Upgrades").Description
            .Replace("Premier", "Gold").Replace("1,000,000,000", "100,000,000");
        older.First(i => i?.ItemName == "Co-op Bank Account").Description = older.First(i => i?.ItemName == "Co-op Bank Account").Description.Replace("Premier", "Gold");

        BankParser.ApplyMenu(bank, older, Seen.AddMinutes(-1)).Should().BeFalse();

        (bank.Tier, bank.CoOp.Limit).Should().Be(("Premier", 1_000_000_000d));
    }

    [Test]
    public void TranchesThatDoNotStartAtZeroOrHaveAGap_AreDropped()
    {
        var gap = ComposterParserTests.Sample("bankPersonalAccount", 1);
        var info = gap.First(i => i?.ItemName == "Information");
        info.Description = System.Text.RegularExpressions.Regex.Replace(info.Description, @"\n §eFrom §610M §eto §620M[^\n]*", "");
        var noFirst = ComposterParserTests.Sample("bankPersonalAccount", 1);
        var info2 = noFirst.First(i => i?.ItemName == "Information");
        info2.Description = System.Text.RegularExpressions.Regex.Replace(info2.Description, @"\n §eFirst §610M[^\n]*", "");

        var withGap = new BankReading();
        var withoutFirst = new BankReading();
        BankParser.ApplyAccount(withGap, true, gap, Seen);
        BankParser.ApplyAccount(withoutFirst, true, noFirst, Seen);

        withGap.Personal.Tranches.Should().BeNull("a missing tranche would pay out too much");
        withoutFirst.Personal.Tranches.Should().BeNull();
        withGap.Personal.Balance.Should().Be(0.9, "the balance is still read");
    }

    [Test]
    public void DepositMenu_IgnoresBalanceLinesOfThePlayerInventory()
    {
        var items = Enumerable.Repeat<Item>(null, 72).ToList();
        items[31] = new Item { ItemName = "Go Back", Description = "To Co-op Bank Account" };
        items[50] = new Item { ItemName = "Some Item", Description = "§7Balance: §65,000" };

        BankParser.ApplyDeposit(new BankReading(), items, Seen).Should().BeFalse();
    }

    [Test]
    public void OlderView_DoesNotReplaceANewerBalance()
    {
        var bank = new BankReading();
        BankParser.ApplyAccount(bank, false, ComposterParserTests.Sample("bankCoopAccount", 2), Seen);

        BankParser.ApplyAccount(bank, false, ComposterParserTests.Sample("bankCoopAccount", 1), Seen.AddMinutes(-1)).Should().BeFalse();
        BankParser.ApplyDeposit(bank, ComposterParserTests.Sample("bankDeposit", 2), Seen.AddMinutes(-1)).Should().BeFalse();

        bank.CoOp.Balance.Should().Be(7_225_817.3);
    }

    [Test]
    public void UnreadableMenus_ChangeNothing()
    {
        var bank = new BankReading();
        var empty = Enumerable.Repeat<Item>(null, 72).ToList();

        BankParser.ApplyMenu(bank, empty, Seen).Should().BeFalse();
        BankParser.ApplyAccount(bank, true, empty, Seen).Should().BeFalse();
        BankParser.ApplyDeposit(bank, empty, Seen).Should().BeFalse();
        BankParser.ApplyMenu(bank, null, Seen).Should().BeFalse();
    }

    [TestCase("11h", 11 * 3600)]
    [TestCase("2h 30m", 9000)]
    [TestCase("45m", 2700)]
    [TestCase("11 Hours", 11 * 3600)]
    [TestCase("1d 1h", 90000)]
    public void ParseDuration_ReadsEveryUnit(string text, int seconds) => BankParser.ParseDuration(text).Should().Be(TimeSpan.FromSeconds(seconds));

    [Test]
    public void ParseDuration_WithoutUnit_IsNull() => BankParser.ParseDuration("soon").Should().BeNull();

    [TestCase("1,722,053", 1_722_053d)]
    [TestCase("50 Million", 50e6)]
    [TestCase("5.2B", 5.2e9)]
    [TestCase("6 Billion", 6e9)]
    [TestCase("10M", 10e6)]
    public void ParseAmount_ReadsWordsAndSuffixes(string text, double expected) => BankParser.ParseAmount(text).Should().Be(expected);

    [Test]
    public void ParseAmount_OfText_IsNull() => BankParser.ParseAmount("lots").Should().BeNull();
}
