using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerName.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Recommendations;
using Coflnet.Sky.PlayerState.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Coflnet.Sky.PlayerState.Controllers;

/// <summary>
/// What one player should do next for profit (prem+ feature; callers do the premium check). Every response is
/// per player, so nothing may be cached (response caching is enabled in Startup).
/// State is keyed by Minecraft name. State-backed requests also accept a Minecraft UUID and verify it against the state.
/// </summary>
[ApiController]
[Route("[controller]")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class RecommendationController : ControllerBase
{
    public const int MaxItemIdLength = 128;
    public const string UntilDerpy = "derpy";
    public static readonly TimeSpan MaxSnooze = TimeSpan.FromDays(90);
    /// <summary>Preference rows per player; further item-level writes are rejected.</summary>
    public const int MaxPreferenceRows = 200;
    private static readonly TimeSpan StateReadTimeout = TimeSpan.FromSeconds(2);
    /// <summary>
    /// How long the plan GET waits for the full build: not at all. Requests answer in under 1 s (user decision
    /// 2026-12-06); a plan that is not finished is answered partially and completes in the background.
    /// </summary>
    public static readonly TimeSpan PlanBudget = TimeSpan.Zero;
    private readonly RecommendationEngine engine;
    private readonly RecommendationFocusService focus;
    private readonly IRecommendationPreferenceStore preferences;
    private readonly IPersistenceService persistence;
    private readonly IPlayerNameApi names;
    private readonly TimeProvider time;
    private readonly IDerpySchedule derpy;

    public RecommendationController(RecommendationEngine engine, RecommendationFocusService focus,
        IRecommendationPreferenceStore preferences, IPersistenceService persistence, TimeProvider time, IDerpySchedule derpy, IPlayerNameApi names)
    {
        this.derpy = derpy;
        this.engine = engine;
        this.focus = focus;
        this.preferences = preferences;
        this.persistence = persistence;
        this.names = names;
        this.time = time;
    }

    /// <summary>
    /// The full plan: checklist, active task, scans, suppressed items and provider status. When the full build is not
    /// finished, a partial plan is returned right away (checklist from the current state, task-list sections from the
    /// last plan when there is one) with the task-list providers in state "pending"; the build continues and a later
    /// request gets the full plan.
    /// </summary>
    [HttpGet("player/{playerId}")]
    [ProducesResponseType(typeof(RecommendationPlan), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<RecommendationPlan>> GetPlan(string playerId, CancellationToken cancellationToken)
    {
        var player = await ResolvePlayer(playerId);
        if (player.Error != null)
            return player.Error;
        return await engine.GetPlanWithin(player.Name, player.State, PlanBudget, cancellationToken, reportRefresh: playerId != player.Name);
    }

    /// <summary>Every kind that can be snoozed or disabled.</summary>
    [HttpGet("kinds")]
    [ProducesResponseType(typeof(IReadOnlyList<RecommendationKindInfo>), StatusCodes.Status200OK)]
    public IReadOnlyList<RecommendationKindInfo> GetKinds() => engine.Kinds;

    /// <summary>The player's snoozes and disables.</summary>
    [HttpGet("player/{playerId}/preferences")]
    [ProducesResponseType(typeof(RecommendationPreferences), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<RecommendationPreferences>> GetPreferences(string playerId)
    {
        var player = await ResolvePlayer(playerId);
        if (player.Error != null)
            return player.Error;
        return await preferences.Get(player.Uuid);
    }

    /// <summary>Snoozes, disables or explicitly enables a whole kind.</summary>
    [HttpPut("player/{playerId}/preferences/{kind}")]
    [ProducesResponseType(typeof(RecommendationPreferences), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public Task<ActionResult<RecommendationPreferences>> SetKindPreference(string playerId, string kind, [FromBody] RecommendationPreferenceUpdate update)
        => SetPreference(playerId, kind, "", update);

    /// <summary>Snoozes, disables or explicitly enables one recommendation (its id, for example "active_task:Mithril").</summary>
    [HttpPut("player/{playerId}/preferences/{kind}/{itemId}")]
    [ProducesResponseType(typeof(RecommendationPreferences), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public Task<ActionResult<RecommendationPreferences>> SetItemPreference(string playerId, string kind, string itemId,
        [FromBody] RecommendationPreferenceUpdate update)
        => SetPreference(playerId, kind, itemId, update);

    /// <summary>Removes every preference of the player.</summary>
    [HttpDelete("player/{playerId}/preferences")]
    [ProducesResponseType(typeof(RecommendationPreferences), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<RecommendationPreferences>> ClearPreferences(string playerId)
    {
        var player = await ResolvePlayer(playerId);
        if (player.Error != null)
            return player.Error;
        await engine.ClearPreferences(player.Name, player.Uuid);
        await ForgetStoredFocus(player.Uuid);
        return await preferences.Get(player.Uuid);
    }

    /// <summary>Removes the preference of a kind and of all its items.</summary>
    [HttpDelete("player/{playerId}/preferences/{kind}")]
    [ProducesResponseType(typeof(RecommendationPreferences), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public Task<ActionResult<RecommendationPreferences>> ClearKindPreference(string playerId, string kind)
        => ClearPreference(playerId, kind, null);

    /// <summary>Removes the preference of one recommendation.</summary>
    [HttpDelete("player/{playerId}/preferences/{kind}/{itemId}")]
    [ProducesResponseType(typeof(RecommendationPreferences), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public Task<ActionResult<RecommendationPreferences>> ClearItemPreference(string playerId, string kind, string itemId)
        => ClearPreference(playerId, kind, itemId);

    /// <summary>The one item the guide display shows, with a short queue.</summary>
    [HttpGet("player/{playerId}/focus")]
    [ProducesResponseType(typeof(FocusSnapshot), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<FocusSnapshot>> GetFocus(string playerId, CancellationToken cancellationToken)
    {
        var player = await ResolvePlayer(playerId);
        if (player.Error != null)
            return player.Error;
        return await focus.Get(player.Name, player.State, cancellationToken);
    }

    /// <summary>
    /// The focus snapshot the advisor last stored for the player, without evaluating anything: no state read, no task
    /// parameters, no plan, no write, not counted as a read by the mod. 204 unless the player has an active advisor
    /// session (the mod read the focus within 15 min) with a snapshot built with the current preferences. The name is
    /// resolved through a name to uuid key written with the snapshot, so a player who never used the advisor costs one
    /// Redis read.
    /// </summary>
    [HttpGet("player/{playerId}/focus/stored")]
    [ProducesResponseType(typeof(FocusSnapshot), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<FocusSnapshot>> GetStoredFocus(string playerId)
    {
        var stored = await focus.ReadStored(playerId);
        if (stored == null)
            return NoContent();
        return stored;
    }

    /// <summary>Pins a kind or one of its recommendations; a pinned focus does not advance on its own.</summary>
    [HttpPut("player/{playerId}/focus")]
    [ProducesResponseType(typeof(FocusSnapshot), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<FocusSnapshot>> PinFocus(string playerId, [FromBody] FocusPin pin, CancellationToken cancellationToken)
    {
        var invalid = pin == null ? BadRequest("body required") : ValidateTarget(pin.Kind, pin.ItemId);
        if (invalid != null)
            return invalid;
        var player = await ResolvePlayer(playerId);
        if (player.Error != null)
            return player.Error;
        return await focus.Pin(player.Name, player.State, pin.Kind, pin.ItemId, cancellationToken);
    }

    /// <summary>Returns to the automatic focus.</summary>
    [HttpDelete("player/{playerId}/focus")]
    [ProducesResponseType(typeof(FocusSnapshot), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<FocusSnapshot>> UnpinFocus(string playerId, CancellationToken cancellationToken)
    {
        var player = await ResolvePlayer(playerId);
        if (player.Error != null)
            return player.Error;
        return await focus.Unpin(player.Name, player.State, cancellationToken);
    }

    private async Task<ActionResult<RecommendationPreferences>> SetPreference(string playerId, string kind, string itemId,
        RecommendationPreferenceUpdate update)
    {
        var invalid = ValidateTarget(kind, NullIfEmpty(itemId)) ?? ValidateUpdate(update) ?? ValidateUntil(kind, itemId, update);
        if (invalid != null)
            return invalid;
        var snoozeEnd = await SnoozeEnd(update);
        if (snoozeEnd.Error != null)
            return snoozeEnd.Error;
        var player = await ResolvePlayer(playerId);
        if (player.Error != null)
            return player.Error;
        var current = await preferences.Get(player.Uuid);
        if (ExceedsRowCap(current, kind, itemId))
            return BadRequest($"at most {MaxPreferenceRows} preferences per player, clear some first");
        await engine.SetPreference(player.Name, player.Uuid, kind, itemId, update.Disabled, snoozeEnd.Until);
        await ForgetStoredFocus(player.Uuid);
        return await preferences.Get(player.Uuid);
    }

    /// <summary>The end of the snooze: minutes from now, or the start of the Derpy term for <c>until: "derpy"</c> (409 when none is scheduled).</summary>
    private async Task<(DateTime? Until, ActionResult Error)> SnoozeEnd(RecommendationPreferenceUpdate update)
    {
        if (update.Until == null)
            return (update.SnoozeMinutes == null ? null : time.GetUtcNow().UtcDateTime.AddMinutes(update.SnoozeMinutes.Value), null);
        var outlook = await derpy.GetOutlook();
        if (!outlook.IsScheduled || outlook.TermStart <= time.GetUtcNow().UtcDateTime)
            return (null, Conflict("no Derpy term is scheduled right now"));
        return (outlook.TermStart, null);
    }

    /// <summary>"until" only takes "derpy", for the minion collect marker item, without a snooze length or disable.</summary>
    private static ActionResult ValidateUntil(string kind, string itemId, RecommendationPreferenceUpdate update)
    {
        if (update.Until == null)
            return null;
        if (update.Until != UntilDerpy)
            return new BadRequestObjectResult($"until must be '{UntilDerpy}'");
        if (update.SnoozeMinutes != null || update.Disabled)
            return new BadRequestObjectResult("until cannot be combined with snoozeMinutes or disabled");
        if (kind != MinionCollectProvider.Kind || itemId != MinionCollectProvider.UntilDerpyId)
            return new BadRequestObjectResult($"until '{UntilDerpy}' is only for {MinionCollectProvider.UntilDerpyId}");
        return null;
    }

    /// <summary>A new item-level row when the player already has <see cref="MaxPreferenceRows"/>; kind rows and updates always pass.</summary>
    internal static bool ExceedsRowCap(RecommendationPreferences current, string kind, string itemId)
    {
        if (string.IsNullOrEmpty(itemId) || current.Entries.Count < MaxPreferenceRows)
            return false;
        return !current.Entries.Any(e => e.Kind == kind && e.ItemId == itemId);
    }

    private async Task<ActionResult<RecommendationPreferences>> ClearPreference(string playerId, string kind, string itemId)
    {
        var invalid = ValidateTarget(kind, itemId);
        if (invalid != null)
            return invalid;
        var player = await ResolvePlayer(playerId);
        if (player.Error != null)
            return player.Error;
        await engine.ClearPreference(player.Name, player.Uuid, kind, itemId);
        await ForgetStoredFocus(player.Uuid);
        return await preferences.Get(player.Uuid);
    }

    /// <summary>Unknown kind, or an item id that is too long or not of that kind.</summary>
    private ActionResult ValidateTarget(string kind, string itemId)
    {
        if (engine.FindKind(kind) == null)
            return BadRequest($"unknown kind '{kind}', see /Recommendation/kinds");
        if (itemId == null)
            return null;
        if (itemId.Length > MaxItemIdLength)
            return BadRequest($"item id longer than {MaxItemIdLength} characters");
        if (!itemId.StartsWith(kind + ":", StringComparison.Ordinal))
            return BadRequest($"item id must start with '{kind}:'");
        return null;
    }

    private ActionResult ValidateUpdate(RecommendationPreferenceUpdate update)
    {
        if (update == null)
            return BadRequest("body required");
        if (update.SnoozeMinutes is <= 0 || update.SnoozeMinutes > MaxSnooze.TotalMinutes)
            return BadRequest($"snoozeMinutes must be between 1 and {MaxSnooze.TotalMinutes}");
        return null;
    }

    /// <summary>
    /// The stored focus snapshot (which a GET prefers while the state mirror lags) was built with the old preferences.
    /// Best effort: the preference is already written, and the snapshot is replaced by the next change anyway.
    /// </summary>
    private async Task ForgetStoredFocus(Guid uuid)
    {
        try
        {
            await focus.ForgetStoredSnapshot(uuid);
        }
        catch (Exception e) when (e is StackExchange.Redis.RedisException or TimeoutException)
        {
            // a skip shows the snoozed item until the next update replaces the snapshot, at most PreferStoredFor
        }
    }

    private static string NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>
    /// The player's name and state, or 504 on timeout and 404 when no matching state exists.
    /// </summary>
    private async Task<PlayerLookup> ResolvePlayer(string playerId)
    {
        var name = playerId;
        var byUuid = Guid.TryParse(playerId, out var requestedUuid);
        try
        {
            if (byUuid)
            {
                if (requestedUuid == Guid.Empty)
                    return new PlayerLookup(null, null, NotFound("unknown player"));
                name = (await names.PlayerNameNameUuidGetAsync(requestedUuid.ToString("N")).WaitAsync(StateReadTimeout))?.Trim('"');
                if (string.IsNullOrWhiteSpace(name) || Guid.TryParse(name, out _))
                    return new PlayerLookup(null, null, NotFound("unknown player"));
            }

            var state = await persistence.GetStateObject(name).WaitAsync(StateReadTimeout);
            var stateUuid = state?.McInfo?.Uuid ?? Guid.Empty;
            if (stateUuid == Guid.Empty || (byUuid && stateUuid != requestedUuid))
                return new PlayerLookup(null, null, NotFound("unknown player: no matching state under this name"));
            return new PlayerLookup(name, state, null);
        }
        catch (TimeoutException)
        {
            return new PlayerLookup(null, null, StatusCode(StatusCodes.Status504GatewayTimeout, "player lookup timed out, retry shortly"));
        }
    }

    private sealed record PlayerLookup(string Name, StateObject State, ActionResult Error)
    {
        public Guid Uuid => State.McInfo.Uuid;
    }
}

/// <summary>Body of a preference write. Disabled false without a snooze turns a kind or item explicitly on.</summary>
public class RecommendationPreferenceUpdate
{
    public bool Disabled { get; set; }
    /// <summary>Hide for this many minutes (1 to 90 days); null for no snooze.</summary>
    public int? SnoozeMinutes { get; set; }
    /// <summary>
    /// "derpy": hide until the next Derpy term starts (the server computes the time). Only for the item
    /// <c>minion_collect:until_derpy</c>, not with <see cref="SnoozeMinutes"/> or <see cref="Disabled"/>; 409 when no term is scheduled.
    /// </summary>
    public string? Until { get; set; }
}

/// <summary>Body of a focus pin.</summary>
public class FocusPin
{
    public string Kind { get; set; }
    /// <summary>A recommendation id of <see cref="Kind"/>; null pins the whole kind.</summary>
    public string? ItemId { get; set; }
}
