using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Tracks which SkyBlock profile the player is on, from the "Profile ID" / "You are playing on profile" chat lines
/// (printed on every server join) and the "Profile: &lt;Name&gt;" tab line. When only a name is known and it maps to
/// no known profile the id is reset to Guid.Empty so per profile data is never saved to the wrong profile.
/// </summary>
public class ProfileSwitchListener : UpdateListener
{
    private static readonly Regex ColorCodes = new("§.", RegexOptions.Compiled);
    private static readonly Regex IdLine = new(@"^Profile ID:\s*([0-9a-fA-F-]{32,36})\s*$", RegexOptions.Compiled);
    // names are fruits, a trailing symbol (ironman, stranded, bingo) is not part of the name
    private static readonly Regex ChatNameLine = new(@"^You are playing on profile:\s*([A-Za-z]+)", RegexOptions.Compiled);
    private static readonly Regex TabNameLine = new(@"^Profile:\s*([A-Za-z]+)", RegexOptions.Compiled);

    /// <summary>Enrichment only, a failure must not drop the update</summary>
    public override bool Optional => true;

    /// <inheritdoc/>
    public override Task Process(UpdateArgs args)
    {
        if (IsAlphaNetwork(args))
            return Task.CompletedTask;
        var state = args.currentState;
        var previous = state.ExtractedInfo.CurrentProfileId;
        var previousName = state.ExtractedInfo.CurrentProfileName;
        if (args.msg.Kind == UpdateMessage.UpdateKind.CHAT)
        {
            var lines = args.msg.ChatBatch ?? [];
            if (lines.Any(l => ParseChatProfileName(l) != null || ParseProfileId(l) != null))
            {
                state.BazaarProfileBeforeTab = default;
                if (ReceivedAtGuard.TryClaim(args, ReceivedAtGuard.ProfileSignal))
                    ApplyChat(state, lines);
                else if (previous == Guid.Empty && previousName != null)
                    ApplyMatchingJoin(state, lines, previousName, args.msg.ReceivedAt);
            }
        }
        else if (args.msg.Kind == UpdateMessage.UpdateKind.Tab && ParseTabProfileName(args.msg.Tab ?? []) is { } name
            && ReceivedAtGuard.TryClaim(args, ReceivedAtGuard.ProfileSignal))
        {
            ApplyTabName(state, name);
            // Returning from Alpha, the main join can precede its scoreboard. Only recover a
            // recent matching join after the last Alpha reading, once the main tab confirms it.
            var alpha = state.ExtractedInfo.OnAlphaNetworkSeenAt;
            if (state.ExtractedInfo.CurrentProfileId == Guid.Empty && alpha != default)
            {
                var join = state.ChatHistory?.LastOrDefault(m => m.Time > alpha && m.Time <= args.msg.ReceivedAt
                    && args.msg.ReceivedAt - m.Time < TimeSpan.FromSeconds(30) && ParseProfileId(m.Content) != null);
                if (join != null)
                    ApplyMatchingJoin(state, state.ChatHistory.Where(m => m.Time > alpha && m.Time <= join.Time
                        && join.Time - m.Time <= TimeSpan.FromSeconds(5)).Select(m => m.Content), name, join.Time);
            }
        }
        var nameChanged = previous == Guid.Empty
            && !string.Equals(previousName, state.ExtractedInfo.CurrentProfileName, StringComparison.OrdinalIgnoreCase);
        if (previous != state.ExtractedInfo.CurrentProfileId || nameChanged)
        {
            if (args.msg.Kind == UpdateMessage.UpdateKind.Tab)
                state.BazaarProfileBeforeTab = (previous, state.BazaarObservedAt, ReceivedAtGuard.LastProfileSwitch(state));
            var switchedAt = ReceivedAtGuard.BaseTime(args);
            var confirmed = state.DataReceivedAt?.GetValueOrDefault(ReceivedAtGuard.ProfileMenu) ?? default;
            // Keep readings taken since the tab selected this name if its ID arrives separately.
            if (previous != Guid.Empty || nameChanged || string.IsNullOrEmpty(previousName))
            {
                ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.ProfileSwitch, switchedAt);
                state.DataReceivedAt?.Remove(ReceivedAtGuard.ProfilePets);
                state.DataReceivedAt?.Remove(ReceivedAtGuard.LivePet);
                // A bare tab name or item must not confirm gear details from the previous profile.
                state.ExtractedInfo.CurrentGear = null;
                state.ExtractedInfo.MiningGear = null;
                state.ExtractedInfo.GatheringArmorSets = null;
                state.ExtractedInfo.GatheringGear = null;
                state.ExtractedInfo.WornGearTags?.Clear();
                state.ExtractedInfo.LivePet = null;
                state.ExtractedInfo.ActivePet = null;
                state.ExtractedInfo.Pets = null;
                if (confirmed > switchedAt && state.DataReceivedAt?.GetValueOrDefault(ReceivedAtGuard.Inventory) == confirmed)
                    state.DataReceivedAt.Remove(ReceivedAtGuard.Inventory);
            }

            // Preserve order identities on a switch. A newer menu can overtake its join,
            // but explicit profile evidence takes precedence over request arrival time.
            var orders = state.InactiveBazaarOrders ??= new();
            var incoming = previous != Guid.Empty && state.BazaarUpdatedAt > switchedAt
                ? state.BazaarOffers.Where(o => o != null && !o.ProfileConfirmed && o.Created >= switchedAt).ToList() : [];
            var old = incoming.Count == 0 ? state.BazaarOffers : state.BazaarOffers.Except(incoming).ToList();
            if (previous != Guid.Empty && (old.Count > 0 || state.ClosedBazaarOffers.Count > 0))
                orders[previous] = (old, state.ClosedBazaarOffers);
            // The join ID can arrive after chat orders or a menu on the same, just-named profile.
            orders.Remove(state.ExtractedInfo.CurrentProfileId, out var saved);
            if (previous != Guid.Empty || (nameChanged && !string.IsNullOrEmpty(previousName)))
            {
                // Prefer existing identities when returning to an already known ledger.
                state.BazaarOffers = saved.Open ?? incoming;
                if (incoming.Count > 0 && saved.Open != null && state.BazaarObservedAt < switchedAt)
                    state.BazaarOffers.AddRange(incoming);
                state.ClosedBazaarOffers = saved.Closed ?? [];
            }
            else if (saved.Open != null)
            {
                state.BazaarOffers.AddRange(saved.Open);
                state.ClosedBazaarOffers.AddRange(saved.Closed);
            }
            state.BazaarObservedAt = default;
        }
        return Task.CompletedTask;
    }

    /// <summary>Applies chat lines in order, the name line precedes the id line of the same join</summary>
    public static void ApplyChat(StateObject state, IEnumerable<string> lines)
    {
        string? pendingName = null;
        foreach (var line in lines)
        {
            var name = ParseChatProfileName(line);
            if (name != null)
            {
                pendingName = name;
                ApplyTabName(state, name);
                continue;
            }
            var id = ParseProfileId(line);
            if (id != null)
                ApplyProfileId(state, id.Value, pendingName);
        }
    }

    // A tab can name a newly joined profile before the matching join chat arrives.
    private static void ApplyMatchingJoin(StateObject state, IEnumerable<string> lines, string current, DateTime at)
    {
        if (lines.Select(ParseProfileId).LastOrDefault(id => id != null) is not { } id)
            return;
        var name = lines.Select(ParseChatProfileName).LastOrDefault(n => n != null);
        // Fabric can drain the name and ID in different batches. Accept a lone, unlisted ID
        // only next to the switch, never across an Alpha transition or a conflicting name.
        if (name == null && at > state.ExtractedInfo.OnAlphaNetworkSeenAt
            && state.DataReceivedAt?.GetValueOrDefault(ReceivedAtGuard.ProfileSignal) - at <= TimeSpan.FromSeconds(5))
        {
            var recent = state.ChatHistory?.LastOrDefault(m => m.Time <= at && at - m.Time <= TimeSpan.FromSeconds(5)
                && ParseChatProfileName(m.Content) != null);
            if (recent != null && recent.Time <= state.ExtractedInfo.OnAlphaNetworkSeenAt)
                return;
            name = state.Profiles?.FirstOrDefault(p => p.Uuid == id)?.Name
                ?? (recent == null ? current : ParseChatProfileName(recent.Content));
        }
        if (string.Equals(name, current, StringComparison.OrdinalIgnoreCase))
            ApplyProfileId(state, id, current);
    }

    private static void ApplyProfileId(StateObject state, Guid id, string? name)
    {
        var info = state.ExtractedInfo;
        name ??= state.Profiles?.FirstOrDefault(p => p.Uuid == id)?.Name;
        name ??= info.CurrentProfileId == id || info.CurrentProfileId == Guid.Empty ? info.CurrentProfileName : null;
        info.CurrentProfileId = id;
        info.CurrentProfileName = name;
        if (!string.IsNullOrEmpty(name))
            UpsertProfile(state.Profiles ??= [], id, name);
    }

    /// <summary>Updates the name of a known profile or adds it</summary>
    public static void UpsertProfile(List<Profile> profiles, Guid id, string name)
    {
        var existing = profiles.FirstOrDefault(p => p.Uuid == id);
        if (existing == null)
            profiles.Add(new Profile { Uuid = id, Name = name });
        else
            existing.Name = name;
    }

    private static void ApplyTabName(StateObject state, string? tabName)
    {
        var info = state.ExtractedInfo;
        if (AdoptNameForKnownId(state, tabName))
            return;
        var switched = DecideSwitch(info.CurrentProfileName, tabName, state.Profiles);
        if (switched == null)
            return;
        info.CurrentProfileId = switched.Value.id;
        info.CurrentProfileName = switched.Value.name;
    }

    /// <summary>
    /// The id is known from chat but its name is not yet: the first reported name belongs to that profile
    /// (unless another known profile has that name), so it must not reset the id
    /// </summary>
    private static bool AdoptNameForKnownId(StateObject state, string? reportedName)
    {
        var info = state.ExtractedInfo;
        if (string.IsNullOrEmpty(reportedName) || info.CurrentProfileId == Guid.Empty || !string.IsNullOrEmpty(info.CurrentProfileName))
            return false;
        var otherHasName = state.Profiles?.Any(p => p.Uuid != info.CurrentProfileId
            && string.Equals(p.Name, reportedName, StringComparison.OrdinalIgnoreCase)) == true;
        if (otherHasName)
            return false;
        info.CurrentProfileName = reportedName;
        UpsertProfile(state.Profiles ??= [], info.CurrentProfileId, reportedName);
        return true;
    }

    /// <summary>
    /// Decides whether a reported profile name means a switch. Null if nothing changes, otherwise the new
    /// (id, name): the id of the known profile with that name or Guid.Empty when it is unknown.
    /// </summary>
    public static (Guid id, string name)? DecideSwitch(string? currentName, string? reportedName, IEnumerable<Profile>? known)
    {
        if (string.IsNullOrEmpty(reportedName)
            || string.Equals(reportedName, currentName, StringComparison.OrdinalIgnoreCase))
            return null;
        var match = known?.FirstOrDefault(p => string.Equals(p.Name, reportedName, StringComparison.OrdinalIgnoreCase));
        return (match?.Uuid ?? Guid.Empty, reportedName);
    }

    /// <summary>Parses "Profile ID: &lt;uuid&gt;" (color codes allowed), null for anything else</summary>
    public static Guid? ParseProfileId(string? line)
    {
        var match = IdLine.Match(Clean(line));
        if (!match.Success || !Guid.TryParse(match.Groups[1].Value, out var id) || id == Guid.Empty)
            return null;
        return id;
    }

    /// <summary>Parses "You are playing on profile: Banana" (also with a trailing symbol), null otherwise</summary>
    public static string? ParseChatProfileName(string? line)
    {
        var match = ChatNameLine.Match(Clean(line));
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Finds the "Profile: Banana" tab line, null if there is none</summary>
    public static string? ParseTabProfileName(IEnumerable<string?> tab)
    {
        foreach (var line in tab)
        {
            var match = TabNameLine.Match(Clean(line));
            if (match.Success)
                return match.Groups[1].Value;
        }
        return null;
    }

    private static string Clean(string? line) => line == null ? "" : ColorCodes.Replace(line, "").Trim();
}
