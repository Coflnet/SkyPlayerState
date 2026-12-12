using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Reads the bank menus (real samples: <c>Mock/bankMenu.json</c>, <c>bankPersonalAccount.json</c>, <c>bankCoopAccount.json</c>,
/// <c>bankDeposit.json</c>). "Bank" shows both balances and the tier; an account menu ("Personal Bank Account",
/// "Co-op Bank Account") shows its balance and, in the "Information" item, the limit, the countdown to the next interest,
/// the last payout and the interest tranches with the player's effective rates (a struck base rate is followed by the
/// real one: "1%1.16%"). "Bank Deposit" repeats the balance and names its account in the "Go Back" item. Every apply
/// changes its target only when its menu was readable and not older than what it already holds.
/// </summary>
public static class BankParser
{
    public const string MenuTitle = "Bank", PersonalTitle = "Personal Bank Account", CoOpTitle = "Co-op Bank Account", DepositTitle = "Bank Deposit";

    private static readonly Regex Balance = new(@"(?:Current balance|Balance):\s*([\d.,]+)", RegexOptions.Compiled);
    private static readonly Regex Tier = new(@"(?:Current account|Account):\s*([^\n]+)", RegexOptions.Compiled);
    private static readonly Regex CoOpLimit = new(@"Co-op bank limit:\s*([\d.,]+)", RegexOptions.Compiled);
    private static readonly Regex BalanceLimit = new(@"Balance limit:\s*([^\n]+)", RegexOptions.Compiled);
    private static readonly Regex InterestIn = new(@"Interest in:\s*([^\n]+)", RegexOptions.Compiled);
    private static readonly Regex LastInterest = new(@"Last interest:\s*([\d.,]+)\s*coins", RegexOptions.Compiled);
    private static readonly Regex TrancheLine = new(@"(?:First|From)\s+(?:([\d.,]+\s*[kKmMbB]?)\s+to\s+)?([\d.,]+\s*[kKmMbB]?)\s+coins yields\s+(\S+)", RegexOptions.Compiled);
    private static readonly Regex PersonalShare = new(@"only earn\s+(\d+(?:\.\d+)?)%", RegexOptions.Compiled);
    /// <summary>The share of a co-op member's personal account when the "Bank" menu was not read (it says 20%).</summary>
    public const double DefaultPersonalShare = 0.2;
    private static readonly Regex Percent = new(@"\d+(?:\.\d+)?(?=%)", RegexOptions.Compiled);
    private static readonly Regex Duration = new(@"(\d+)\s*(days?|hours?|minutes?|mins?|seconds?|secs?|d|h|m|s)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Words = new(@"^([\d.,]+)\s*(thousand|million|billion|trillion|[kmbt])?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>True for the personal account menu title, false for the co-op one.</summary>
    public static bool IsPersonal(string title) => title == PersonalTitle;

    /// <summary>
    /// The "Bank" menu: both balances, the tier, the co-op limit and the share the personal account earns. False when no
    /// balance was newer than the stored one. Tier and co-op limit only follow a co-op balance that was applied.
    /// </summary>
    public static bool ApplyMenu(BankReading target, IReadOnlyList<Item?>? items, DateTime seenAt)
    {
        var menu = MenuPart(items);
        var coop = Lore(Find(menu, CoOpTitle));
        var personal = Lore(Find(menu, PersonalTitle));
        var upgrades = Lore(Find(menu, "Bank Upgrades"));
        var coopRead = ApplyBalance(target.CoOp ??= new(), Balance.Match(coop), seenAt);
        var personalRead = ApplyBalance(target.Personal ??= new(), Balance.Match(personal), seenAt);
        if (personalRead && PersonalShare.Match(personal) is { Success: true } share)
        {
            target.Personal.InterestShare = double.Parse(share.Groups[1].Value, CultureInfo.InvariantCulture) / 100;
            target.Personal.ShareSeenAt = seenAt;
        }
        if (!coopRead)
            return personalRead;
        SetTier(target, Tier.Match(coop).Success ? Tier.Match(coop) : Tier.Match(upgrades), seenAt);
        target.CoOp.InterestShare = 1;
        if (CoOpLimit.Match(upgrades) is { Success: true } limit && ParseAmount(limit.Groups[1].Value) is { } value)
            target.CoOp.Limit = value;
        return true;
    }

    /// <summary>
    /// An account menu (<paramref name="personal"/> says which): balance and limit when newer than the stored ones, the
    /// interest fields (from "Information") when newer than the stored ones, each group on its own. False when nothing
    /// was applied.
    /// </summary>
    public static bool ApplyAccount(BankReading target, bool personal, IReadOnlyList<Item?>? items, DateTime seenAt)
    {
        var menu = MenuPart(items);
        var account = personal ? target.Personal ??= new() : target.CoOp ??= new();
        var information = Lore(Find(menu, "Information"));
        var balance = ApplyBalance(account, Balance.Match(Lore(Find(menu, "Deposit Coins"))), seenAt);
        var interest = ApplyInterest(account, information, seenAt);
        if (!balance && !interest)
            return false;
        if (balance && BalanceLimit.Match(information) is { Success: true } limit && ParseAmount(limit.Groups[1].Value) is { } value)
            account.Limit = value;
        if (balance)
            SetShare(account, personal, Lore(Find(menu, "Go Back")), seenAt);
        SetTier(target, Tier.Match(Lore(Find(menu, "Bank Upgrades"))), seenAt);
        return true;
    }

    /// <summary>
    /// The deposit menu: only the balance of the account its "Go Back" item names, and the time of the view (a deposit
    /// made there is not visible in the menu, see <see cref="BankAccountReading.DepositViewAt"/>).
    /// </summary>
    public static bool ApplyDeposit(BankReading target, IReadOnlyList<Item?>? items, DateTime seenAt)
    {
        var menu = MenuPart(items);
        var back = Lore(Find(menu, "Go Back"));
        var personal = back.Contains(PersonalTitle);
        if (!personal && !back.Contains(CoOpTitle))
            return false;
        var balance = menu.Select(i => Balance.Match(Lore(i))).FirstOrDefault(m => m.Success);
        var account = personal ? target.Personal ??= new() : target.CoOp ??= new();
        if (balance == null || !ApplyBalance(account, balance, seenAt))
            return false;
        account.DepositViewAt = seenAt;
        return true;
    }

    /// <summary>
    /// The personal account of a co-op member is reached from the "Bank" menu ("Go Back: To Bank") and earns a part of
    /// the interest, the only account of a solo player ("To SkyBlock Menu") and the co-op account earn all of it. A share
    /// the "Bank" menu stated is kept only while that reading is newer than the account view: joining or leaving a
    /// co-op changes the answer, so every account view infers it again.
    /// </summary>
    private static void SetShare(BankAccountReading account, bool personal, string goBack, DateTime seenAt)
    {
        if (account.ShareSeenAt > seenAt)
            return;
        account.InterestShare = personal && goBack.Contains("To Bank") ? DefaultPersonalShare : 1;
    }

    private static bool ApplyBalance(BankAccountReading account, Match match, DateTime seenAt)
    {
        if (!match.Success || ParseAmount(match.Groups[1].Value) is not { } balance || seenAt < account.BalanceSeenAt)
            return false;
        account.Balance = balance;
        account.BalanceSeenAt = seenAt;
        return true;
    }

    private static void SetTier(BankReading target, Match match, DateTime seenAt)
    {
        var tier = match.Success ? match.Groups[1].Value.Trim() : "";
        if (tier.Length == 0 || seenAt < target.TierSeenAt)
            return;
        target.Tier = tier;
        target.TierSeenAt = seenAt;
    }

    /// <summary>
    /// Each interest field only when its line is readable and the view is not older than the stored interest fields;
    /// the countdown is counted from <paramref name="seenAt"/> (it is rounded down to hours, the payout time itself comes
    /// from the calendar, see <see cref="Recommendations.BankInterest.NextPayout"/>).
    /// </summary>
    private static bool ApplyInterest(BankAccountReading account, string information, DateTime seenAt)
    {
        if (seenAt < account.InterestSeenAt)
            return false;
        var countdown = ParseDuration(InterestIn.Match(information).Groups[1].Value);
        var tranches = ReadTranches(information);
        if (countdown == null && tranches.Count == 0)
            return false;
        if (countdown != null)
            account.NextInterestAt = seenAt + countdown;
        if (LastInterest.Match(information) is { Success: true } last && ParseAmount(last.Groups[1].Value) is { } lastValue)
            account.LastInterest = lastValue;
        if (tranches.Count > 0)
            account.Tranches = tranches;
        account.InterestSeenAt = seenAt;
        return true;
    }

    /// <summary>
    /// The tranches of the "Information" lore, empty when one line is unreadable or they do not follow each other from
    /// 0 (a partial table would pay out too little or too much).
    /// </summary>
    private static List<BankTranche> ReadTranches(string information)
    {
        var lines = new List<(double Lower, BankTranche Tranche)>();
        foreach (Match line in TrancheLine.Matches(information))
        {
            var rates = Percent.Matches(line.Groups[3].Value);
            var lower = line.Groups[1].Success ? ParseAmount(line.Groups[1].Value) : 0;
            if (rates.Count == 0 || lower == null || ParseAmount(line.Groups[2].Value) is not { } upTo)
                return [];
            // a struck base rate comes first, the effective one last
            var rate = (double)(decimal.Parse(rates[^1].Value, CultureInfo.InvariantCulture) / 100m); // decimal: 0.014 / 100 stays 0.00014
            lines.Add((lower.Value, new BankTranche { UpTo = upTo, Rate = rate }));
        }
        var ordered = lines.OrderBy(l => l.Tranche.UpTo).ToList();
        return IsContiguous(ordered) ? ordered.Select(l => l.Tranche).ToList() : [];
    }

    private static bool IsContiguous(List<(double Lower, BankTranche Tranche)> ordered)
    {
        var expectedLower = 0.0;
        foreach (var (lower, tranche) in ordered)
        {
            if (lower != expectedLower || tranche.UpTo <= lower)
                return false;
            expectedLower = tranche.UpTo;
        }
        return true;
    }

    /// <summary>The longest countdown taken as real: the interest countdown is at most one season (31 h), so two days is generous.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromDays(2);

    /// <summary>"11h", "2h 30m", "45m" or "11 Hours" as a span; null when it holds no unit, a number is too large or the total exceeds <see cref="MaxDuration"/>.</summary>
    public static TimeSpan? ParseDuration(string? text)
    {
        var parts = Duration.Matches(text ?? "");
        if (parts.Count == 0)
            return null;
        var total = TimeSpan.Zero;
        foreach (Match part in parts)
        {
            if (!long.TryParse(part.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount > MaxDuration.TotalSeconds)
                return null;
            total += TimeSpan.FromSeconds(amount * UnitSeconds(part.Groups[2].Value.ToLowerInvariant()));
            if (total > MaxDuration)
                return null;
        }
        return total;
    }

    private static long UnitSeconds(string unit) => unit[0] switch { 'd' => 86400, 'h' => 3600, 'm' => 60, _ => 1 };

    /// <summary>"1,722,053", "10M", "5.2B", "50 Million" as a number; null when it is none.</summary>
    public static double? ParseAmount(string? text)
    {
        var match = Words.Match((text ?? "").Trim().TrimEnd('.', ','));
        if (!match.Success || !double.TryParse(match.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return null;
        return value * match.Groups[2].Value.ToLowerInvariant() switch
        {
            "k" or "thousand" => 1e3, "m" or "million" => 1e6, "b" or "billion" => 1e9, "t" or "trillion" => 1e12, _ => 1
        };
    }

    /// <summary>The menu's own slots: the player inventory below them is no part of it (its items could hold "Balance:" too).</summary>
    private static List<Item?> MenuPart(IReadOnlyList<Item?>? items)
        => items == null ? [] : items.Take(Math.Max(0, items.Count - InventoryLayout.PlayerSlots)).ToList();

    private static Item? Find(IReadOnlyList<Item?> items, string name)
        => items.FirstOrDefault(i => Strip(i?.ItemName) == name);

    private static string Lore(Item? item) => Strip(item?.Description);

    private static string Strip(string? text) => string.IsNullOrEmpty(text) ? "" : MenuTitleNormalizer.StripColors(text).Trim();
}
