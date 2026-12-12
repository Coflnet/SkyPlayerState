using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Reads the "Manage Auctions" menu. Every own auction is one item whose lore ends with "This is your own auction!";
/// running ones show "Ends in:", ended ones "Status: Sold!" (with "Sold for:" and "Buyer:"), "Status: Expired!" or
/// "Status: Ended!" (bid auctions, with "Bidder:" when someone won). The menu does not show the slot limit. The items
/// sit in the chest part (view size minus the player inventory); the navigation buttons ("Go Back", "Sort",
/// "Create Auction", "Claim All") are items without a tag.
/// </summary>
public static class ManageAuctionsParser
{
    public const string Title = "Manage Auctions";
    private const string OwnAuction = "This is your own auction!";
    private static readonly Regex ColorCodes = new("§.", RegexOptions.Compiled);
    private static readonly Regex Ended = new(@"Status:\s*(Ended|Expired|Sold)", RegexOptions.Compiled);
    private static readonly Regex SoldEvidence = new(@"Sold for:|Status:\s*Sold!|Buyer:|Bidder:", RegexOptions.Compiled);
    private static readonly Regex Seller = new(@"Seller:\s*(?:\[[^\]]*\]\s*)*(\w+)", RegexOptions.Compiled);

    public static bool IsManageAuctions(string? chestName)
        => chestName != null && ColorCodes.Replace(chestName, "").Trim() == Title;

    /// <summary>
    /// The counts of the view, null when the page is not the first one (a "Previous Page" button, so the counts would be
    /// partial) or the view is too small. A page with a "Next Page" button is stored as is: it is full, so the count only
    /// ever errs towards "many used". With a <paramref name="playerName"/>, auctions whose "Seller:" line names someone
    /// else are skipped (a co-op member's auction, in case the own-auction marker is shared); without a seller line they count.
    /// </summary>
    public static AuctionSlotsReading? Parse(IReadOnlyList<Item?>? items, DateTime seenAt, string? playerName = null)
    {
        if (items == null || items.Count <= InventoryLayout.PlayerSlots)
            return null;
        var reading = new AuctionSlotsReading { SeenAt = seenAt };
        for (var i = 0; i < items.Count - InventoryLayout.PlayerSlots; i++)
        {
            if (IsPreviousPage(items[i]))
                return null;
            Count(reading, items[i], playerName);
        }
        return reading;
    }

    private static bool IsPreviousPage(Item? item)
        => item?.ItemName != null && ColorCodes.Replace(item.ItemName, "").Trim() == "Previous Page";

    private static void Count(AuctionSlotsReading reading, Item? item, string? playerName)
    {
        if (item?.Description == null || !item.Description.Contains(OwnAuction))
            return;
        var lore = ColorCodes.Replace(item.Description, "");
        if (IsOfSomeoneElse(lore, playerName))
        {
            reading.Others++;
            return;
        }
        if (lore.Contains("Ends in:"))
            reading.Active++;
        else if (!Ended.IsMatch(lore))
            return;
        else if (SoldEvidence.IsMatch(lore))
            reading.Sold++;
        else if (lore.Contains("Status: Expired!"))
            reading.Expired++;
        else
            reading.Ended++;
    }

    private static bool IsOfSomeoneElse(string lore, string? playerName)
    {
        if (string.IsNullOrEmpty(playerName) || Seller.Match(lore) is not { Success: true } seller)
            return false;
        return !seller.Groups[1].Value.Equals(playerName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Stores the reading for the profile; only moves forward in time.</summary>
    public static void Store(ExtractedInfo info, Guid profileId, AuctionSlotsReading reading)
    {
        info.AuctionSlots ??= new();
        if (info.AuctionSlots.TryGetValue(profileId, out var known) && known.SeenAt >= reading.SeenAt)
            return;
        info.AuctionSlots[profileId] = reading;
    }
}
