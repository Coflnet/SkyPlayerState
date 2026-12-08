using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Reads the Garden visitor menus (real samples: <c>Mock/visitorOffers.json</c>, <c>Mock/visitorLogbook.json</c>).
/// A visitor's menu is titled with the visitor's name and holds the "Accept Offer" item (lore: "Items Required:", "Rewards:"
/// with "+20 Copper", "+8 Bits", experience lines and item lines, then "Click to give!" or "Missing items to accept!")
/// and a "Refuse Offer" item. The Visitor's Logbook shows "Next Visitor: 2m 59s" and "New Visitors come every 8m 11s" in
/// its first item. Not confirmed by any sample (UNVERIFIED): how long a visitor waits before leaving, whether reward
/// lines of other currencies exist, and the layout of an offer that asks for no item.
/// </summary>
public static class VisitorParser
{
    public const string LogbookTitle = "Visitor's Logbook";
    public const string AcceptItem = "Accept Offer", RefuseItem = "Refuse Offer";
    /// <summary>
    /// How long a read offer is trusted. A visitor leaves unseen when it is accepted or refused (no menu update; the chat
    /// line, see <see cref="AcceptedVisitor"/>, drops it earlier when it arrives), so an offer must age out. A guess,
    /// shorter than the arrival interval (8 to 15 minutes). UNVERIFIED: the real wait before a visitor leaves.
    /// </summary>
    public static readonly TimeSpan OfferLifetime = TimeSpan.FromMinutes(8);
    /// <summary>More simultaneous visitors than the Garden queue holds are not kept.</summary>
    public const int MaxOffers = 10;

    private const int MaxNameLength = 64;
    /// <summary>More item lines than this are no real offer (the sampled ones have 1 to 2 requested and up to 3 rewards).</summary>
    public const int MaxItemLines = 10;
    /// <summary>Copper and bits of one offer are clamped to this (sampled: up to 101 copper, 11 bits).</summary>
    public const int MaxReward = 100_000;
    private static readonly Regex OfferChat = new(@"^(?:OFFER ACCEPTED|OFFER REFUSED) with (.{1,64}?) \((?:COMMON|UNCOMMON|RARE|LEGENDARY|MYTHIC|SPECIAL)\)", RegexOptions.Compiled);
    private static readonly Regex NextVisitor = new(@"Next Visitor:\s*([^\n]+)", RegexOptions.Compiled);
    private static readonly Regex EveryInterval = new(@"New Visitors come every\s*([^\n]+)", RegexOptions.Compiled);
    private static readonly Regex Plus = new(@"^\+\s*([\d.,]+\s*[kKmMbB]?)\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex ItemLine = new(@"^(.+?)(?:\s+x([\d,]+))?$", RegexOptions.Compiled);
    private static readonly string[] Rarities = ["COMMON", "UNCOMMON", "RARE", "LEGENDARY", "MYTHIC", "SPECIAL"];

    /// <summary>True for a visitor's menu: it has both an "Accept Offer" and a "Refuse Offer" item.</summary>
    public static bool IsOfferMenu(IReadOnlyList<Item?>? items)
    {
        var menu = MenuPart(items);
        return Find(menu, AcceptItem) != null && Find(menu, RefuseItem) != null;
    }

    private static bool IsOfferMenu(List<Item?> menu) => Find(menu, AcceptItem) != null && Find(menu, RefuseItem) != null;

    /// <summary>
    /// The offer of a visitor's menu; null when the menu is no offer or unreadable: no "Rewards:" list, no requested item
    /// (UNVERIFIED: a visitor that asks for nothing may look different), too many lines or an overlong name.
    /// </summary>
    public static VisitorOffer? ReadOffer(string visitor, IReadOnlyList<Item?>? items, DateTime seenAt)
    {
        var name = Strip(visitor);
        var menu = MenuPart(items);
        if (name.Length == 0 || name.Length > MaxNameLength || !IsOfferMenu(menu))
            return null;
        var lore = Strip(Find(menu, AcceptItem)?.Description);
        var sections = Sections(lore);
        var required = ReadItems(sections.GetValueOrDefault("Items Required:"));
        if (!sections.ContainsKey("Rewards:") || required == null || required.Count == 0)
            return null;
        var offer = new VisitorOffer { Name = name, SeenAt = seenAt, Rarity = RarityOf(menu, name), CanAccept = CanAccept(lore), Required = required };
        ApplyRewards(offer, sections["Rewards:"]);
        return offer;
    }

    /// <summary>The visitor named by an "OFFER ACCEPTED with Duncan (RARE)" chat line; null for any other line. "OFFER REFUSED" is UNVERIFIED.</summary>
    public static string? AcceptedVisitor(string? line)
    {
        var match = OfferChat.Match(Strip(line));
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    /// <summary>Drops the visitor's offer when it was read before <paramref name="at"/>; false when there was none.</summary>
    public static bool Forget(VisitorsReading target, string visitor, DateTime at)
        => target.Offers.RemoveAll(o => string.Equals(o.Name, visitor, StringComparison.OrdinalIgnoreCase) && o.SeenAt <= at) > 0;

    /// <summary>The logbook's countdown and interval; false when the first item shows neither.</summary>
    public static bool ApplyLogbook(VisitorsReading target, IReadOnlyList<Item?>? items, DateTime seenAt)
    {
        if (seenAt < target.LogbookSeenAt)
            return false;
        var lore = Strip(Find(MenuPart(items), LogbookTitle)?.Description);
        var next = BankParser.ParseDuration(NextVisitor.Match(lore).Groups[1].Value);
        var interval = BankParser.ParseDuration(EveryInterval.Match(lore).Groups[1].Value);
        if (lore.Length == 0 || next == null && interval == null)
            return false;
        target.LogbookSeenAt = seenAt;
        target.NextVisitorAt = next == null ? null : seenAt + next;
        target.VisitorIntervalSeconds = interval == null ? target.VisitorIntervalSeconds : (int)interval.Value.TotalSeconds;
        return true;
    }

    /// <summary>
    /// Stores the offer in place of the visitor's previous one (unless that is newer) and drops what is older than
    /// <see cref="OfferLifetime"/> at the offer's time. False when nothing changed.
    /// </summary>
    public static bool Store(VisitorsReading target, VisitorOffer offer)
    {
        var previous = target.Offers.FirstOrDefault(o => string.Equals(o.Name, offer.Name, StringComparison.OrdinalIgnoreCase));
        if (previous != null && previous.SeenAt > offer.SeenAt)
            return false;
        target.Offers.RemoveAll(o => o == previous || offer.SeenAt - o.SeenAt > OfferLifetime);
        target.Offers.Add(offer);
        if (target.Offers.Count > MaxOffers)
            target.Offers = target.Offers.OrderByDescending(o => o.SeenAt).Take(MaxOffers).ToList();
        return true;
    }

    private static bool? CanAccept(string lore)
    {
        if (lore.Contains("Missing items to accept"))
            return false;
        return lore.Contains("Click to give") ? true : null;
    }

    /// <summary>The lore's lines grouped under their "Items Required:" / "Rewards:" headers, a blank line ends a group.</summary>
    private static Dictionary<string, List<string>> Sections(string lore)
    {
        var result = new Dictionary<string, List<string>>();
        List<string>? current = null;
        foreach (var raw in lore.Split('\n'))
        {
            var line = raw.Trim();
            if (line is "Items Required:" or "Rewards:")
                current = result[line] = [];
            else if (line.Length == 0)
                current = null;
            else
                current?.Add(line);
        }
        return result;
    }

    /// <summary>The item lines of a section; null when the section is missing, a line is unreadable or there are more than <see cref="MaxItemLines"/>.</summary>
    private static List<VisitorItemAmount>? ReadItems(List<string>? lines)
    {
        if (lines == null || lines.Count > MaxItemLines)
            return null;
        var items = lines.Select(ItemOf).ToList();
        return items.Contains(null) ? null : items.OfType<VisitorItemAmount>().ToList();
    }

    private static VisitorItemAmount? ItemOf(string line)
    {
        var match = ItemLine.Match(line);
        if (!match.Success || match.Groups[1].Value.Trim().Length > MaxNameLength)
            return null;
        var count = 1;
        if (match.Groups[2].Success && !int.TryParse(match.Groups[2].Value.Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out count))
            return null;
        return new VisitorItemAmount { Name = match.Groups[1].Value.Trim(), Count = Math.Clamp(count, 1, MaxReward) };
    }

    /// <summary>Item rewards (at most <see cref="MaxItemLines"/>, the rest is ignored: the value is a lower bound anyway), copper and bits.</summary>
    private static void ApplyRewards(VisitorOffer offer, List<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.StartsWith('+'))
                ApplyPlusLine(offer, line);
            else if (offer.RewardItems.Count < MaxItemLines && ItemOf(line) is { } item)
                offer.RewardItems.Add(item);
        }
    }

    /// <summary>"+20 Copper" and "+8 Bits" are kept (clamped to <see cref="MaxReward"/>), experience lines and unknown "+" lines are not valued.</summary>
    private static void ApplyPlusLine(VisitorOffer offer, string line)
    {
        var match = Plus.Match(line);
        if (!match.Success || BankParser.ParseAmount(match.Groups[1].Value) is not { } amount)
            return;
        var value = (int)Math.Clamp(amount, 0, MaxReward);
        var kind = match.Groups[2].Value.Trim();
        if (kind is "Copper" or "Brass") // 0.28 renamed the Garden currency to Brass
            offer.Copper = value;
        else if (kind == "Bits")
            offer.Bits = value;
    }

    /// <summary>The first lore line of the visitor's head item ("RARE"), the item that carries the visitor's name.</summary>
    private static string? RarityOf(IReadOnlyList<Item?> menu, string name)
    {
        var head = menu.FirstOrDefault(i => Strip(i?.ItemName) == name && Strip(i?.Description).Contains("Times Visited"));
        var first = Strip(head?.Description).Split('\n')[0].Trim();
        return Rarities.Contains(first) ? first : null;
    }

    private static List<Item?> MenuPart(IReadOnlyList<Item?>? items)
        => items == null ? [] : items.Take(Math.Max(0, items.Count - InventoryLayout.PlayerSlots)).ToList();

    private static Item? Find(IReadOnlyList<Item?> items, string name)
        => items.FirstOrDefault(i => Strip(i?.ItemName) == name);

    private static string Strip(string? text) => string.IsNullOrEmpty(text) ? "" : MenuTitleNormalizer.StripColors(text).Trim();
}
