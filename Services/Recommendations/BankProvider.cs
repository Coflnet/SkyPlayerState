using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Services;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>
/// Bank interest, from the bank menus (<see cref="ExtractedInfo.Bank"/>, state only, no store read): shortly before the
/// next payout (a SkyBlock season start, see <see cref="BankInterest.NextPayout"/>), depositing purse coins pays when
/// the extra interest is at least <see cref="MinExtraInterest"/>. Without a reading of the current profile that is newer
/// than the first login and at most <see cref="MaxReadingAge"/> old (balance and tranches of at least one account) it is
/// a scan. An unknown purse gives no advice, and neither does an account whose balance may be out of date because its
/// deposit menu was the last view. There is no upgrade advice: the upgrade menu shows costs as coins plus gold blocks
/// and museum milestones, and even the best step (Luxurious, +0.01% above 160M) pays back in years.
/// </summary>
public class BankProvider : IRecommendationProvider
{
    public const string Kind = "bank";
    public const string ScanId = Kind + ":scan", TopUpId = Kind + ":topup";
    /// <summary>
    /// How long a reading is trusted: more than one payout interval, so a reading survives the payout it was read
    /// before. A balance changed elsewhere (a co-op member's deposit) is not seen before then, the advice states the
    /// balance it is based on.
    /// </summary>
    public static readonly TimeSpan MaxReadingAge = TimeSpan.FromHours(36);
    /// <summary>The reminder is due this long before the payout: time to run /bank (or walk to a Banker) and deposit.</summary>
    public static readonly TimeSpan Lead = TimeSpan.FromMinutes(15);
    /// <summary>
    /// The extra interest below which no advice is given: about what two active minutes of an average task earn
    /// (a deposit is /bank and two clicks, 1 to 3 minutes). UNVERIFIED as a tuning value.
    /// </summary>
    public const double MinExtraInterest = 50_000;
    /// <summary>The command of the SkyBlock menu's "Personal Bank" item ("Contact your Banker from anywhere"); needs that item, so a Banker is the fallback.</summary>
    public const string BankCommand = "/bank";

    private static readonly DestinationMenu[] BankMenus =
        [new(BankParser.MenuTitle), new(BankParser.PersonalTitle), new(BankParser.CoOpTitle)];

    public IReadOnlyList<RecommendationKindInfo> Kinds { get; } =
    [
        new() { Kind = Kind, DisplayName = "Bank interest", Group = "Coins", DefaultActiveMinutesMin = 1, DefaultActiveMinutesMax = 3 },
    ];

    public Task<IReadOnlyList<Recommendation>> Evaluate(RecommendationContext ctx, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Recommendation>>(Build(ctx));

    private IReadOnlyList<Recommendation> Build(RecommendationContext ctx)
    {
        if (ctx.Preferences.IsKindHidden(Kinds[0], ctx.Now) || ctx.ProfileId == Guid.Empty)
            return [];
        if (ctx.Info?.Bank?.TryGetValue(ctx.ProfileId, out var reading) != true || reading == null)
            return [Scan(ctx, null)];
        var usable = Usable(reading, ctx);
        if (usable.Count == 0)
            return [Scan(ctx, reading)];
        if (ctx.Purse is not { } purse)
            return [];
        return TopUp(ctx, usable, purse);
    }

    private sealed record NamedAccount(string Name, BankAccountReading Account);

    private sealed record Candidate(NamedAccount Named, double Deposit, double Extra, double Share);

    /// <summary>The accounts with a fresh balance and fresh tranches.</summary>
    private static List<NamedAccount> Usable(BankReading reading, RecommendationContext ctx)
        => new[] { new NamedAccount("co-op", reading.CoOp), new NamedAccount("personal", reading.Personal) }
            .Where(a => IsUsable(a.Account, ctx)).ToList();

    private static bool IsUsable(BankAccountReading? account, RecommendationContext ctx)
    {
        if (account?.Balance == null || account.Tranches is not { Count: > 0 })
            return false;
        return IsFresh(account.BalanceSeenAt, ctx) && IsFresh(account.InterestSeenAt, ctx);
    }

    private static bool IsFresh(DateTime seenAt, RecommendationContext ctx)
        => seenAt != default && !ctx.IsStale(seenAt) && ctx.Now - seenAt <= MaxReadingAge;

    /// <summary>
    /// The deposit menu does not show a deposit made in it, so a balance whose latest view was that menu may be out of
    /// date; such an account advises nothing until an account or the "Bank" menu is read again (no scan: the player is
    /// at the bank right now).
    /// </summary>
    private static bool BalanceMayBeOutdated(BankAccountReading account) => account.DepositViewAt >= account.BalanceSeenAt;

    private static IReadOnlyList<Recommendation> TopUp(RecommendationContext ctx, List<NamedAccount> accounts, long purse)
    {
        var best = accounts.Where(a => !BalanceMayBeOutdated(a.Account)).Select(a => Score(a, purse))
            .OrderByDescending(c => c.Extra).FirstOrDefault();
        if (best == null || best.Extra < MinExtraInterest)
            return [];
        return [TopUpItem(ctx, best)];
    }

    private static Candidate Score(NamedAccount named, long purse)
    {
        var account = named.Account;
        var tranches = account.Tranches!;
        var balance = account.Balance!.Value;
        var share = account.InterestShare ?? 1;
        var deposit = BankInterest.Deposit(tranches, balance, account.Limit, purse);
        var extra = share * (BankInterest.Of(tranches, balance + deposit) - BankInterest.Of(tranches, balance));
        return new Candidate(named, deposit, extra, share);
    }

    private static Recommendation TopUpItem(RecommendationContext ctx, Candidate c)
    {
        var account = c.Named.Account;
        var payout = BankInterest.NextPayout(ctx.Now);
        var balance = account.Balance!.Value;
        var now = c.Share * BankInterest.Of(account.Tranches!, balance);
        return new Recommendation
        {
            Kind = Kind, Id = TopUpId, Type = RecommendationTypes.Housekeeping,
            Title = $"Deposit {Coins(Rounded(c.Deposit))} coins in your {c.Named.Name} bank account",
            Summary = $"Your {c.Named.Name} balance of {Coins(balance)} earns {Coins(now)} then" +
                      $"{ShareNote(c.Share)}, with {Coins(c.Deposit)} more it earns {Coins(now + c.Extra)} (+{Coins(c.Extra)}).",
            OnClick = BankCommand,
            Value = new ValueEstimate { OneOffProfit = c.Extra, Basis = "formula", Confidence = "medium" },
            DueAt = payout - Lead, ExpiresAt = payout,
            DataState = ctx.DataStateOf(account.BalanceSeenAt), DataSeenAt = account.BalanceSeenAt,
            Steps = Steps(ctx, c)
        };
    }

    private static string ShareNote(double share) => share >= 1 ? "" : $" ({Math.Round(share * 100)}% of the interest)";

    private static List<GuideStep> Steps(RecommendationContext ctx, Candidate c) =>
    [
        OpenBankStep(ctx),
        new GuideStep { Text = $"Deposit {Coins(c.Deposit)} coins in the {c.Named.Name} account", Status = GuideStepStatus.Todo },
    ];

    /// <summary>
    /// Done when a bank menu was seen recently; a solo player never sees the "Bank" menu, his account menu counts as well.
    /// </summary>
    private static GuideStep OpenBankStep(RecommendationContext ctx) => new()
    {
        Text = "Open the bank with /bank (without the Personal Bank item: at a Banker in the Hub)", OnClick = BankCommand,
        Status = BankMenus.Any(m => RecentMenu.SeenRecently(m, ctx)) ? GuideStepStatus.Done : GuideStepStatus.Todo
    };

    /// <summary>
    /// A reading that is old or from before the first login is stale; one that is recent but has no balance with
    /// tranches (only the "Bank" menu was opened) is missing its account menu.
    /// </summary>
    private static Recommendation Scan(RecommendationContext ctx, BankReading? reading)
    {
        var seenAt = reading == null ? null : Newest(reading);
        var incomplete = seenAt != null && IsFresh(seenAt.Value, ctx);
        return new Recommendation
        {
            Kind = Kind, Id = ScanId, Type = RecommendationTypes.Scan, Title = "Check your bank",
            Summary = "Open your bank with /bank (it needs the Personal Bank item of the SkyBlock menu, otherwise talk to a Banker in the Hub) " +
                      "and click the Personal or Co-op Bank Account, so the advisor sees your balance and interest tranches.",
            OnClick = BankCommand,
            DataState = seenAt == null || incomplete ? DataStates.Missing : DataStates.Stale, DataSeenAt = seenAt,
            Steps =
            [
                OpenBankStep(ctx),
                new GuideStep { Text = "Click the Personal or Co-op Bank Account", Status = GuideStepStatus.Todo },
            ]
        };
    }

    private static DateTime? Newest(BankReading reading)
    {
        var seen = new[] { reading.CoOp, reading.Personal }.Where(a => a != null)
            .SelectMany(a => new[] { a!.BalanceSeenAt, a.InterestSeenAt }).Where(t => t > default(DateTime)).ToList();
        return seen.Count == 0 ? null : seen.Max();
    }

    /// <summary>"7.2M", "1.4B", "52k", "980"; a value that rounds up to the next unit is written in it ("1M", not "1000k").</summary>
    internal static string Coins(double value)
    {
        if (value >= 1e9 || value >= 1e6 && Math.Round(value / 1e6, 2) >= 1000)
            return Scaled(value / 1e9, "0.##", "B");
        if (value >= 1e6 || value >= 1e3 && Math.Round(value / 1e3, 1) >= 1000)
            return Scaled(value / 1e6, "0.##", "M");
        if (value >= 1e3)
            return Scaled(value / 1e3, "0.#", "k");
        return Math.Floor(value).ToString(CultureInfo.InvariantCulture);
    }

    private static string Scaled(double value, string format, string unit) => value.ToString(format, CultureInfo.InvariantCulture) + unit;

    /// <summary>Two significant digits, so a purse that moves by a few coins does not change the title.</summary>
    internal static double Rounded(double value)
    {
        if (value < 100)
            return value;
        var scale = Math.Pow(10, Math.Floor(Math.Log10(value)) - 1);
        return Math.Floor(value / scale) * scale;
    }
}
