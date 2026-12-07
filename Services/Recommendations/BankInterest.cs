using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>The interest arithmetic of the bank, over the tranches the bank menu printed for the player.</summary>
public static class BankInterest
{
    /// <summary>Interest is paid every 31 hours ("The banker rewards you every 31 hours", all account menus): three SkyBlock months.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(31);

    /// <summary>
    /// The interest one payout gives for <paramref name="balance"/>: each tranche pays its rate for the coins between the
    /// previous tranche's end and its own. Coins above the last tranche earn nothing.
    /// </summary>
    public static double Of(IReadOnlyList<BankTranche> tranches, double balance)
    {
        var lower = 0.0;
        var sum = 0.0;
        foreach (var tranche in tranches.OrderBy(t => t.UpTo))
        {
            var coins = Math.Min(balance, tranche.UpTo) - lower;
            if (coins <= 0)
                break;
            sum += coins * tranche.Rate;
            lower = tranche.UpTo;
        }
        return sum;
    }

    /// <summary>The balance above which no more interest is earned (the end of the last tranche).</summary>
    public static double InterestCap(IReadOnlyList<BankTranche> tranches) => tranches.Max(t => t.UpTo);

    /// <summary>
    /// The coins of <paramref name="purse"/> worth depositing: as much as the account may still hold and as the tranches
    /// still pay for; 0 when there is none.
    /// </summary>
    public static double Deposit(IReadOnlyList<BankTranche> tranches, double balance, double? limit, double purse)
    {
        var room = Math.Min(limit ?? double.MaxValue, InterestCap(tranches)) - balance;
        return Math.Max(0, Math.Min(purse, room));
    }

    /// <summary>
    /// The next payout after <paramref name="now"/>. Interest is paid when a SkyBlock season starts (Early Spring, Early
    /// Summer, Early Autumn and Early Winter 1, every 31 hours), not a fixed time after the last visit; the menu's
    /// "Interest in" countdown is rounded down to whole hours and is no source for it. A profile offline at that moment
    /// seems to be paid at its next login (UNVERIFIED), the advice is for a player who is online.
    /// </summary>
    public static DateTime NextPayout(DateTime now)
    {
        var after = now.AddTicks(1); // a start exactly now has just been paid
        return SeasonStartDays.Select(d => SkyblockCalendar.NextStartOf(d, after)).Min();
    }

    private static readonly int[] SeasonStartDays = Enumerable.Range(0, 4).Select(q => q * 3 * SkyblockCalendar.DaysPerMonth).ToArray();
}
