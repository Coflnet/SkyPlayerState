#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;
using NUnit.Framework;
using static Coflnet.Sky.PlayerState.Recommendations.RecommendationFixtures;

namespace Coflnet.Sky.PlayerState.Recommendations;

public class BankProviderTests
{
    private static readonly Guid Profile = Guid.NewGuid();

    /// <summary>The Starter tranches: 2% of the first 10M, 1% up to 15M.</summary>
    private static List<BankTranche> Starter() =>
        [new() { UpTo = 10_000_000, Rate = 0.02 }, new() { UpTo = 15_000_000, Rate = 0.01 }];

    /// <summary>The payout after <see cref="Now"/>: 2026-12-06 04:55 UTC, a season start.</summary>
    private static readonly DateTime Payout = BankInterest.NextPayout(Now);

    private static BankAccountReading Account(double balance, double? limit = 50_000_000, TimeSpan? age = null, double? share = null) => new()
    {
        Balance = balance, Limit = limit, Tranches = Starter(), InterestShare = share,
        BalanceSeenAt = Now - (age ?? TimeSpan.FromHours(1)), InterestSeenAt = Now - (age ?? TimeSpan.FromHours(1))
    };

    private static async Task<IReadOnlyList<Recommendation>> Evaluate(BankReading reading, long purse = 20_000_000,
        RecommendationPreferences prefs = null, Action<StateObject> adjust = null, DateTime? now = null)
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.Purse = purse;
        if (reading != null)
            state.ExtractedInfo.Bank[Profile] = reading;
        adjust?.Invoke(state);
        return await new BankProvider().Evaluate(Context(state, prefs: prefs, now: now), default);
    }

    private static Task<IReadOnlyList<Recommendation>> EvaluateCoOp(BankAccountReading coop, long purse = 20_000_000, Action<StateObject> adjust = null, DateTime? now = null)
        => Evaluate(new BankReading { CoOp = coop }, purse, adjust: adjust, now: now);

    [Test]
    public async Task WaitingTopUp_HasTheSameFocusHash_MinutesApart()
    {
        var first = (await EvaluateCoOp(Account(1_000_000), purse: 20_000_123)).Single();
        var later = (await EvaluateCoOp(Account(1_000_000), purse: 20_000_456, now: Now.AddMinutes(7))).Single();

        FocusHashOf(later).Should().Be(FocusHashOf(first), "no countdown or exact purse in the title or summary");
        first.Title.Should().Be("Deposit 14M coins in your co-op bank account");
    }

    private static string FocusHashOf(Recommendation item)
        => RecommendationFocusService.FocusHash(new FocusSnapshot { Focus = item, Status = FocusStatuses.Ok });

    [Test]
    public async Task NoReading_IsAScanToTheBankerWithoutACommand()
    {
        var item = (await Evaluate(null)).Should().ContainSingle().Subject;

        (item.Kind, item.Id, item.Type, item.DataState).Should().Be(("bank", "bank:scan", RecommendationTypes.Scan, DataStates.Missing));
        item.Summary.Should().Contain("/bank").And.Contain("Banker");
        item.OnClick.Should().Be("/bank");
        item.DataSeenAt.Should().BeNull();
    }

    [Test]
    public async Task ReadingOlderThanTheMaxAge_IsAStaleScan()
    {
        var item = (await EvaluateCoOp(Account(1_000_000, age: TimeSpan.FromHours(40)))).Should().ContainSingle().Subject;

        (item.Id, item.DataState).Should().Be(("bank:scan", DataStates.Stale));
        item.DataSeenAt.Should().Be(Now - TimeSpan.FromHours(40));
    }

    [Test]
    public async Task ReadingFromBeforeTheFirstLogin_IsAStaleScan()
    {
        var item = (await EvaluateCoOp(Account(1_000_000), adjust: s => s.AuthenticatedSince = Now - TimeSpan.FromMinutes(30))).Should().ContainSingle().Subject;

        (item.Id, item.DataState).Should().Be(("bank:scan", DataStates.Stale));
    }

    [Test]
    public async Task BalanceWithoutTranches_IsAScanForMissingDataNotStaleData()
    {
        // only the "Bank" menu was opened an hour ago: balances but no tranches
        var account = new BankAccountReading { Balance = 1_000_000, BalanceSeenAt = Now - TimeSpan.FromHours(1) };

        var item = (await EvaluateCoOp(account)).Should().ContainSingle().Subject;

        (item.Id, item.DataState).Should().Be(("bank:scan", DataStates.Missing));
    }

    [Test]
    public async Task FreshReading_BeforeThePayout_RecommendsTheTopUpWithTheExtraInterest()
    {
        // 1M banked, 20M purse: the deposit fills the 2% tranche (9M) and 1% up to 15M cap (5M): 9M*2% + 5M*1%
        var item = (await EvaluateCoOp(Account(1_000_000))).Should().ContainSingle().Subject;

        item.Id.Should().Be("bank:topup");
        item.Type.Should().Be(RecommendationTypes.Housekeeping);
        item.Value.OneOffProfit.Should().BeApproximately(9_000_000 * 0.02 + 5_000_000 * 0.01, 0.001);
        item.Title.Should().Be("Deposit 14M coins in your co-op bank account");
        item.Summary.Should().Contain("+230k").And.NotContain("in 16h", "a countdown would change the focus hash");
        item.DueAt.Should().Be(Payout - BankProvider.Lead);
        item.ExpiresAt.Should().Be(Payout);
        (item.DataState, item.DataSeenAt).Should().Be((DataStates.Fresh, Now - TimeSpan.FromHours(1)));
        item.Steps.Select(s => s.OnClick).First().Should().Be("/bank");
        item.OnClick.Should().Be("/bank");
    }

    [Test]
    public async Task DepositIsLimitedByThePurse()
    {
        var item = (await EvaluateCoOp(Account(1_000_000), purse: 4_000_000)).Should().ContainSingle().Subject;

        item.Value.OneOffProfit.Should().BeApproximately(80_000, 0.001);
        item.Title.Should().Contain("4M coins");
    }

    [Test]
    public async Task DepositIsLimitedByTheAccountLimit()
    {
        var item = (await EvaluateCoOp(Account(1_000_000, limit: 4_000_000))).Should().ContainSingle().Subject;

        item.Value.OneOffProfit.Should().BeApproximately(60_000, 0.001, "only 3M fit");
    }

    [Test]
    public async Task ExtraBelowTheThreshold_RecommendsNothing()
    {
        // 1M of purse is 20k of interest, below the 50k minimum
        (await EvaluateCoOp(Account(1_000_000), purse: 1_000_000)).Should().BeEmpty();
        // everything the tranches pay for is already banked
        (await EvaluateCoOp(Account(15_000_000))).Should().BeEmpty();
        (await EvaluateCoOp(Account(30_000_000))).Should().BeEmpty();
    }

    [Test]
    public async Task UnknownPurse_GivesNoAdviceAndNoCrash()
    {
        (await EvaluateCoOp(Account(1_000_000), purse: 0)).Should().BeEmpty("the purse was never seen");
        (await EvaluateCoOp(Account(1_000_000), purse: -1)).Should().BeEmpty("-1 is outside SkyBlock");
    }

    [Test]
    public async Task CoOpMembersPersonalAccount_EarnsAFifthOfTheInterest()
    {
        // 0 banked, 10M purse: 200k at the full rate, 40k at 20%: below the threshold
        var reading = new BankReading { Personal = Account(0, share: 0.2) };

        (await Evaluate(reading, purse: 10_000_000)).Should().BeEmpty();
        var item = (await Evaluate(new BankReading { Personal = Account(0, share: 0.2) }, purse: 15_000_000)).Should().ContainSingle().Subject;
        item.Value.OneOffProfit.Should().BeApproximately(0.2 * 250_000, 0.001);
        item.Summary.Should().Contain("20% of the interest");
    }

    [Test]
    public async Task SolosOnlyAccount_EarnsTheFullInterest()
    {
        var item = (await Evaluate(new BankReading { Personal = Account(0, share: 1) }, purse: 10_000_000)).Should().ContainSingle().Subject;

        item.Value.OneOffProfit.Should().BeApproximately(200_000, 0.001);
        item.Title.Should().Contain("personal");
    }

    [Test]
    public async Task CoOpAndPersonal_TheAccountWithTheMoreExtraInterestIsChosen_ByShare()
    {
        // personal is empty: 250k raw but only 50k at 20%; the co-op account at 5M gains 150k from 10M of the purse
        var reading = new BankReading { CoOp = Account(5_000_000, share: 1), Personal = Account(0, share: 0.2) };

        var item = (await Evaluate(reading, purse: 20_000_000)).Should().ContainSingle().Subject;

        item.Title.Should().Contain("co-op");
        item.Value.OneOffProfit.Should().BeApproximately(150_000, 0.001);
        // with the co-op account full, the personal one is what is left
        (await Evaluate(new BankReading { CoOp = Account(15_000_000, share: 1), Personal = Account(0, share: 0.4) }, purse: 20_000_000))
            .Single().Title.Should().Contain("personal");
    }

    [Test]
    public async Task OnlyTheFreshAccountIsAdvised()
    {
        var reading = new BankReading { CoOp = Account(1_000_000), Personal = Account(0, age: TimeSpan.FromHours(50)) };

        (await Evaluate(reading)).Single().Title.Should().Contain("co-op");
    }

    [Test]
    public async Task ReadingFromBeforeThePayout_StillAdvisesTheNextSeasonStart()
    {
        // read 20h ago, a season start has passed since: the schedule is the calendar's, not the reading's
        var item = (await EvaluateCoOp(Account(1_000_000, age: TimeSpan.FromHours(20)))).Should().ContainSingle().Subject;

        item.ExpiresAt.Should().Be(Payout);
    }

    [Test]
    public async Task ReadingFromAheadOfThisClock_StillWorks()
    {
        // another pod's clock runs a minute ahead: the reading is "from the future"
        var account = Account(1_000_000, age: TimeSpan.FromMinutes(-1));

        var item = (await EvaluateCoOp(account)).Should().ContainSingle().Subject;

        item.Id.Should().Be("bank:topup");
    }

    [Test]
    public async Task LessThanTheLeadBeforeThePayout_IsDueNow()
    {
        var now = Payout - TimeSpan.FromMinutes(10);

        var item = (await EvaluateCoOp(Account(1_000_000, age: TimeSpan.FromMinutes(30)), now: now)).Should().ContainSingle().Subject;

        item.IsDue(now).Should().BeTrue();
        item.Summary.Should().NotContain("in 10m", "a countdown would change the focus hash");
    }

    [Test]
    public async Task HiddenKindAndUnknownProfile_RecommendNothing()
    {
        var prefs = new RecommendationPreferences();
        prefs.Entries.Add(new RecommendationPreference { Kind = "bank", ItemId = "", Disabled = true });

        (await Evaluate(null, prefs: prefs)).Should().BeEmpty();
        (await Evaluate(null, adjust: s => s.ExtractedInfo.CurrentProfileId = Guid.Empty)).Should().BeEmpty();
    }

    [Test]
    public void KindIsInTheCoinsGroup()
    {
        var kind = new BankProvider().Kinds.Should().ContainSingle().Subject;

        (kind.Kind, kind.Group, kind.DefaultEnabled, kind.NeedsTaskList).Should().Be(("bank", "Coins", true, false));
    }

    [Test]
    public async Task DepositMenuWasTheLastView_AdvisesNothingUntilAnAccountMenuIsRead()
    {
        // 1M banked, the player opened the deposit menu 5 minutes ago and deposited 14M: the stored balance is still 1M
        // and the purse (6M) would advise "+120k" that no longer exists
        var account = Account(1_000_000);
        account.BalanceSeenAt = Now.AddMinutes(-5);
        account.DepositViewAt = Now.AddMinutes(-5);

        (await EvaluateCoOp(account, purse: 6_000_000)).Should().BeEmpty();

        account.BalanceSeenAt = Now.AddMinutes(-1); // an account menu was read afterwards
        (await EvaluateCoOp(account, purse: 6_000_000)).Should().ContainSingle().Which.Id.Should().Be("bank:topup");
    }

    [Test]
    public async Task OneAccountWithOutdatedBalance_DoesNotHideTheOther()
    {
        var personal = Account(0, share: 1);
        personal.DepositViewAt = personal.BalanceSeenAt;
        var reading = new BankReading { CoOp = Account(1_000_000, share: 1), Personal = personal };

        (await Evaluate(reading)).Single().Title.Should().Contain("co-op");
    }

    [Test]
    public async Task SoloPlayersAccountMenu_CountsAsOpeningTheBank()
    {
        var state = State();
        state.ExtractedInfo.CurrentProfileId = Profile;
        state.ExtractedInfo.Purse = 20_000_000;
        state.ExtractedInfo.Bank[Profile] = new BankReading { Personal = Account(0, share: 1) };
        state.RecentViews.Enqueue(new ChestView { Name = "Personal Bank Account", OpenedAt = Now.AddMinutes(-1) });

        var item = (await new BankProvider().Evaluate(Context(state), default)).Single();

        item.Steps[0].Status.Should().Be(GuideStepStatus.Done);
    }
}

public class BankInterestTests
{
    private static readonly List<BankTranche> Premier =
    [
        new() { UpTo = 10_000_000, Rate = 0.02 }, new() { UpTo = 20_000_000, Rate = 0.01 }, new() { UpTo = 30_000_000, Rate = 0.005 },
        new() { UpTo = 50_000_000, Rate = 0.002 }, new() { UpTo = 160_000_000, Rate = 0.001 }
    ];

    [TestCase(0, 0)]
    [TestCase(5_000_000, 100_000)]
    [TestCase(10_000_000, 200_000)]
    [TestCase(25_000_000, 200_000 + 100_000 + 25_000)]
    [TestCase(160_000_000, 500_000)] // the upgrades menu's "Max interest: 600,000 (With 160,000,000 balance)" is this with a +20% bonus
    [TestCase(1_000_000_000, 500_000)]
    public void Of_PaysEachTrancheItsRate(double balance, double expected) => BankInterest.Of(Premier, balance).Should().BeApproximately(expected, 0.001);

    [Test]
    public void Deposit_StopsAtTheLimitTheInterestCapAndThePurse()
    {
        BankInterest.Deposit(Premier, 150_000_000, null, 100_000_000).Should().Be(10_000_000, "the tranches end at 160M");
        BankInterest.Deposit(Premier, 0, 5_000_000, 100_000_000).Should().Be(5_000_000);
        BankInterest.Deposit(Premier, 0, null, 3_000_000).Should().Be(3_000_000);
        BankInterest.Deposit(Premier, 200_000_000, null, 3_000_000).Should().Be(0);
    }

    [TestCase("2026-12-07T00:04:09Z", "2026-12-07T11:55:00Z", "11h")]
    [TestCase("2026-12-07T14:27:21Z", "2026-12-08T18:55:00Z", "28 Hours")]
    public void NextPayout_IsTheSeasonStart_ThatTheCapturedCountdownRoundedDown(string seen, string payout, string shown)
    {
        // real captures: the bank menu said "Interest in: 11h" at 00:04 UTC, the SkyBlock menu "28 Hours" at 14:27 UTC
        var seenAt = DateTime.Parse(seen, null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var next = BankInterest.NextPayout(seenAt);

        next.Should().Be(DateTime.Parse(payout, null, System.Globalization.DateTimeStyles.AdjustToUniversal));
        Math.Floor((next - seenAt).TotalHours).Should().Be(BankParser.ParseDuration(shown).Value.TotalHours);
    }

    [Test]
    public void NextPayout_IsEvery31Hours_AndAStartExactlyNowHasBeenPaid()
    {
        var start = BankInterest.NextPayout(new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc));

        BankInterest.NextPayout(start).Should().Be(start + BankInterest.Interval);
        BankInterest.NextPayout(start.AddMinutes(-1)).Should().Be(start);
        BankInterest.NextPayout(start + BankInterest.Interval * 3).Should().Be(start + BankInterest.Interval * 4);
    }

    [TestCase(999_950, "1M")]
    [TestCase(999_940, "999.9k")]
    [TestCase(999_996_000, "1B")]
    [TestCase(14_000_000, "14M")]
    [TestCase(980, "980")]
    public void Coins_NeverWritesAThousandOfAUnit(double value, string expected) => BankProvider.Coins(value).Should().Be(expected);
}
