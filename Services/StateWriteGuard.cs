using System;
using System.Collections.Generic;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Decides whether an update may write to a player's persisted state.
/// The player name on a message is self declared by the mod, so only updates that carry a
/// <see cref="UpdateMessage.UserId"/> (sender logged in) may touch a player once a logged in sender
/// has claimed it. Players nobody ever authenticated for stay writable by anonymous updates.
/// Being logged in doesn't prove owning the player, with the result of <see cref="VerifiedSenderCheck"/>
/// a logged in sender that didn't verify a minecraft account someone else verified is diverted too.
/// </summary>
public static class StateWriteGuard
{
    public enum Decision
    {
        /// <summary>Process against the real state, nothing to record.</summary>
        Apply,
        /// <summary>Process against the real state and stamp <see cref="StateObject.AuthenticatedSince"/>.</summary>
        ApplyAndMarkAuthenticated,
        /// <summary>Do not touch the real state, process against a throwaway anonymous state.</summary>
        Divert
    }

    /// <summary>
    /// Kinds produced server side by trusted services without a UserId.
    /// Achievement: SkyModCommands EmblemService.Unlock grants emblems from its own logic, the
    /// content (achievement id) is chosen by the server, not by the mod.
    /// Every other producer (SkyModCommands Chat/Tab/Scoreboard/TaskClaim/Setting commands and
    /// SkyApi ModDescriptionService inventory uploads) forwards mod content and sets UserId.
    /// </summary>
    public static readonly IReadOnlySet<UpdateMessage.UpdateKind> TrustedWithoutUserId = new HashSet<UpdateMessage.UpdateKind>
    {
        UpdateMessage.UpdateKind.Achievement
    };

    /// <summary>
    /// Handlers that may run on a diverted update. Only community data (not tied to the claimed player) is
    /// written by these: item id assignment, menu samples, shen auction history, mayor
    /// aura and election data, bit shop prices (item tag keyed), mythological ritual item tags and
    /// auction browser name caching / wipe reports (global auction data). Everything else writes per player tables keyed by McInfo.Uuid, which is
    /// empty on the anonymous state, so it is skipped (fail closed for new listeners).
    /// </summary>
    public static readonly IReadOnlySet<Type> DivertedHandlers = new HashSet<Type>
    {
        typeof(ItemIdAssignUpdate),
        typeof(MenuSamplerListener),
        typeof(ShensListener),
        typeof(MayorAuraListener),
        typeof(PlayerElectionListener),
        typeof(BitListener),
        typeof(MythologicalRitualListener),
        typeof(AhBrowserListener),
    };

    public static Decision Decide(UpdateMessage msg, StateObject state, SenderVerification sender = SenderVerification.NotChecked)
    {
        if (!string.IsNullOrWhiteSpace(msg.UserId))
        {
            if (sender is SenderVerification.NotVerified or SenderVerification.Unknown)
                return Decision.Divert;
            return state.AuthenticatedSince == null ? Decision.ApplyAndMarkAuthenticated : Decision.Apply;
        }
        if (TrustedWithoutUserId.Contains(msg.Kind))
            return Decision.Apply;
        return state.AuthenticatedSince == null ? Decision.Apply : Decision.Divert;
    }

    public static bool RunsWhenDiverted(UpdateListener handler) => DivertedHandlers.Contains(handler.GetType());

    /// <summary>
    /// Key of the in-memory state diverted updates of one claimed player name are processed on.
    /// </summary>
    public static string DivertedKey(string claimedName)
        => DivertedPrefix + (claimedName ?? string.Empty).ToLowerInvariant();

    private const string DivertedPrefix = StateObject.AnonymousId + ":claimed:";

    public static bool IsDivertedKey(string key) => key.StartsWith(DivertedPrefix, StringComparison.Ordinal);
}
