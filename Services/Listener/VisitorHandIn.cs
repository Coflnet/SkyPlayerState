using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Charges what an accepted Garden visitor offer takes: when "OFFER ACCEPTED with Duncan (RARE)" arrives, the requested items of
/// Duncan's offer (read from his menu, see <see cref="VisitorParser"/>) are booked as consumed (negative counts) in the current
/// period, so the fold values them at the task price like any consumed item (Garden Visitors: <c>ConsumedItemsAreCosts</c>).
/// This charges the market value of every hand-in, whether the items came from the inventory, the sacks or a purchase.
/// CollectionListener calls <see cref="Charge"/> at the acceptance's place in the chat batch, so a sack line after it in the
/// same batch already finds the credits. Nothing is charged twice:
/// <list type="bullet">
/// <item>Bought items: the purchase coins (<see cref="PseudoItems.BAZAAR_PURCHASE"/>) never reach a non purchase task, and the
/// bought items were taken off the gains (<see cref="PurchaseDiscount"/>).</item>
/// <item>The inventory part, assumed to be what the visitor's menu view held up to the requested count (the game is assumed
/// to take the inventory before the sacks, UNVERIFIED; the split only matters when a decrease is not seen). When the view
/// after the menu is still to come, its diff adds that part back (<see cref="InventoryPart"/>), so a stack that also grew
/// in between is booked right. When that view was diffed before the chat line arrived, the part its diff booked is not
/// charged again.</item>
/// <item>The sack part (the rest): a "Removed items" line within <see cref="SackCreditWindow"/> takes it off
/// <see cref="VisitorsReading.HandInCredits"/> instead of being booked (<see cref="AbsorbSackDecrease"/>). Without a menu
/// view the credits cover the whole offer and also absorb the next view's decrease (<see cref="AbsorbInventoryDecrease"/>).</item>
/// </list>
/// An item name that resolves to no tag is not charged (the inventory or sack decrease, if seen, still counts as before).
/// Only from <see cref="ScheduledChanges.VisitorHandInChargeFrom"/>.
/// </summary>
public static class VisitorHandIn
{
    /// <summary>A sack removal line this long after the acceptance still belongs to it (the sack summary covers the last 30 seconds).</summary>
    public static readonly TimeSpan SackCreditWindow = TimeSpan.FromSeconds(90);

    /// <summary>True for the "OFFER ACCEPTED with Duncan (RARE)" chat line (not the refuse line <see cref="VisitorParser.AcceptedVisitor"/> also reads).</summary>
    public static bool IsAcceptLine(string? line)
        => Plain(line).StartsWith("OFFER ACCEPTED with ", StringComparison.Ordinal);

    /// <summary>The offer of <paramref name="visitor"/> that was read before <paramref name="at"/> and is still fresh; null when none.</summary>
    public static VisitorOffer? AcceptedOffer(VisitorsReading reading, string visitor, DateTime at)
        => reading.Offers
            .Where(o => string.Equals(o.Name, visitor, StringComparison.OrdinalIgnoreCase) && o.SeenAt <= at
                && at - o.SeenAt <= VisitorParser.OfferLifetime)
            .OrderByDescending(o => o.SeenAt)
            .FirstOrDefault();

    /// <summary>
    /// Books the requested items of <paramref name="offer"/> as consumed in <paramref name="state"/>'s current period and
    /// remembers the parts a later decrease of the same hand-in will show. <paramref name="tagOfName"/> resolves a menu name the
    /// inventory does not show. Returns the charged count per tag.
    /// </summary>
    public static Dictionary<string, int> Charge(StateObject state, VisitorsReading reading, VisitorOffer offer,
        Func<string, string?> tagOfName, DateTime at)
    {
        var views = state.RecentViews.ToList();
        var menuIndex = views.FindLastIndex(v => IsMenuOf(v, offer.Name));
        var nextViewPending = menuIndex == -1 || menuIndex == views.Count - 1;
        ExpireCredits(reading, at);
        var charged = new Dictionary<string, int>();
        foreach (var item in offer.Required)
        {
            var tag = TagInMenu(views, menuIndex, item.Name) ?? tagOfName(item.Name);
            if (tag != null && item.Count > 0)
                Book(state, reading, tag, Split(views, menuIndex, tag, item.Count), charged);
        }
        reading.HandInAt = at;
        reading.HandInViewPending |= nextViewPending;
        return charged;
    }

    /// <summary>
    /// The inventory part of the pending hand-in for <paramref name="tag"/>: the next view's diff adds it, because the
    /// acceptance charged it already. 0 when no view is pending.
    /// </summary>
    public static int InventoryPart(VisitorsReading? reading, string tag)
        => reading is { HandInViewPending: true } ? reading.HandInInventory.GetValueOrDefault(tag) : 0;

    /// <summary>
    /// The part of an inventory decrease (<paramref name="count"/> &lt; 0) of the first view after an acceptance that was not
    /// charged yet; the rest is taken off the credits. Any other count comes back unchanged.
    /// </summary>
    public static int AbsorbInventoryDecrease(VisitorsReading? reading, string tag, int count)
    {
        if (reading == null || !reading.HandInViewPending)
            return count;
        return Absorb(reading, tag, count);
    }

    /// <summary>
    /// Like <see cref="AbsorbInventoryDecrease"/> for a sack removal line received at <paramref name="now"/> (the same time base
    /// as the acceptance) within <see cref="SackCreditWindow"/> after it.
    /// </summary>
    public static int AbsorbSackDecrease(VisitorsReading? reading, string tag, int count, DateTime now)
    {
        if (reading == null || now < reading.HandInAt || now - reading.HandInAt > SackCreditWindow)
            return count;
        return Absorb(reading, tag, count);
    }

    /// <summary>An inventory view was diffed: the inventory part of the last hand-in is done, sack credits wait for their window.</summary>
    public static void ViewDiffed(VisitorsReading? reading)
    {
        if (reading == null)
            return;
        reading.HandInViewPending = false;
        reading.HandInInventory.Clear();
    }

    /// <summary>What to charge now, what the pending view's diff adds back and what a sack line may take off.</summary>
    private readonly record struct HandInSplit(int Charge, int Inventory, int Sacks);

    /// <summary>
    /// Splits <paramref name="required"/> items of <paramref name="tag"/> into the inventory part (what the menu view held, up
    /// to the requested count) and the sack part. Without a menu view all of it is a credit.
    /// </summary>
    private static HandInSplit Split(List<ChestView> views, int menuIndex, string tag, int required)
    {
        if (menuIndex < 0)
            return new(required, 0, required);
        var held = Stacks(views[menuIndex], tag).Sum(i => (long)(i.Count ?? 0));
        var inventory = (int)Math.Min(required, held);
        if (menuIndex == views.Count - 1)
            return new(required, inventory, required - inventory);
        // the view after the menu was diffed already: what it booked of the inventory part is not charged again
        var booked = NextDiffBooked(views, menuIndex, tag) ? inventory : 0;
        return new(required - booked, 0, required - inventory);
    }

    private static void Book(StateObject state, VisitorsReading reading, string tag, HandInSplit split, Dictionary<string, int> charged)
    {
        if (split.Charge > 0)
        {
            ItemCountMath.Add(state.ItemsCollectedRecently, tag, -split.Charge);
            charged[tag] = charged.GetValueOrDefault(tag) + split.Charge;
        }
        AddTo(reading.HandInInventory, tag, split.Inventory);
        AddTo(reading.HandInCredits, tag, split.Sacks);
    }

    private static void AddTo(Dictionary<string, int> counts, string tag, int count)
    {
        if (count > 0)
            counts[tag] = counts.GetValueOrDefault(tag) + count;
    }

    private static int Absorb(VisitorsReading reading, string tag, int count)
    {
        if (count >= 0 || !reading.HandInCredits.TryGetValue(tag, out var credit) || credit <= 0)
            return count;
        var absorbed = Math.Min(credit, -count);
        if (credit == absorbed)
            reading.HandInCredits.Remove(tag);
        else
            reading.HandInCredits[tag] = credit - absorbed;
        return count + absorbed;
    }

    /// <summary>Credits of an earlier hand-in whose view was diffed and whose sack window passed are dropped.</summary>
    private static void ExpireCredits(VisitorsReading reading, DateTime at)
    {
        if (!reading.HandInViewPending && at - reading.HandInAt > SackCreditWindow)
            reading.HandInCredits.Clear();
    }

    private static bool IsMenuOf(ChestView? view, string visitor)
        => view?.Items != null && string.Equals(Plain(view.Name), visitor, StringComparison.OrdinalIgnoreCase)
            && VisitorParser.IsOfferMenu(view.Items);

    /// <summary>The count tag of the inventory item in the visitor's menu view that carries <paramref name="name"/>; null when none does.</summary>
    private static string? TagInMenu(List<ChestView> views, int menuIndex, string name)
    {
        if (menuIndex < 0)
            return null;
        var item = InventoryLayout.PlayerInventory(views[menuIndex].Items)
            .FirstOrDefault(i => i?.Tag != null && string.Equals(Plain(i.ItemName), name, StringComparison.OrdinalIgnoreCase));
        return item == null ? null : CollectionListener.CountTag(item);
    }

    /// <summary>
    /// Whether the diff from the menu view to the next one booked the change of <paramref name="tag"/>: it only looks at tags the
    /// next view still holds (a stack handed in completely books nothing), and it skips decreases into a transfer view or the
    /// view's container.
    /// </summary>
    private static bool NextDiffBooked(List<ChestView> views, int menuIndex, string tag)
    {
        var next = views[menuIndex + 1];
        var left = Stacks(next, tag);
        if (left.Count == 0)
            return false;
        var decreased = left.Sum(i => (long)(i.Count ?? 0)) < Stacks(views[menuIndex], tag).Sum(i => (long)(i.Count ?? 0));
        return !decreased || !(CollectionListener.IsTransferView(next) || CollectionListener.GetCurrentContainerTags(next).Contains(tag));
    }

    /// <summary>The stacks of <paramref name="tag"/> in the player slots of <paramref name="view"/>, as the inventory diff counts them.</summary>
    private static List<Item> Stacks(ChestView view, string tag)
        => InventoryLayout.PlayerInventory(view.Items ?? [])
            .Where(i => i?.Tag != null && i.ItemName != null && CollectionListener.CountTag(i) == tag)
            .ToList();

    private static string Plain(string? text) => string.IsNullOrEmpty(text) ? "" : MenuTitleNormalizer.StripColors(text).Trim();
}
