using System;
using System.Collections.Generic;
using Coflnet.Sky.PlayerState.Tasks;

namespace Coflnet.Sky.PlayerState.Recommendations;

/// <summary>One kind of advice: the unit a user snoozes or disables.</summary>
public class RecommendationKindInfo
{
    /// <summary>Stable key, for example "forge" or "active_task".</summary>
    public string Kind { get; set; }
    public string DisplayName { get; set; }
    /// <summary>"Garden", "Mining", "Pets", "Tasks", ...</summary>
    public string Group { get; set; }
    public bool DefaultEnabled { get; set; } = true;
    /// <summary>
    /// Shortest time one cycle keeps the player busy, travel (warp and walk) included. Used when a recommendation
    /// does not state its own range; null for open-ended kinds.
    /// </summary>
    public double? DefaultActiveMinutesMin { get; set; }
    /// <summary>Longest time one cycle keeps the player busy, travel included; null for open-ended kinds.</summary>
    public double? DefaultActiveMinutesMax { get; set; }
    /// <summary>Expected minutes of an open-ended kind (no range), used only for ranking.</summary>
    public double? OpenEndedActiveMinutes { get; set; }
    /// <summary>Midpoint of the default range, else <see cref="OpenEndedActiveMinutes"/>; used for ranking, not part of the api.</summary>
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public double? DefaultActiveMinutesExpected
        => DefaultActiveMinutesMin != null && DefaultActiveMinutesMax != null
            ? (DefaultActiveMinutesMin + DefaultActiveMinutesMax) / 2
            : OpenEndedActiveMinutes;
    /// <summary>Only these kinds may run every task (<see cref="RecommendationContext.AllTasks"/>).</summary>
    public bool NeedsTaskList { get; set; }
}

/// <summary>Values of <see cref="Recommendation.Type"/>. Strings, not an enum: the api has no string enum converter.</summary>
public static class RecommendationTypes
{
    public const string Slot = "slot", Collect = "collect", ActiveTask = "active_task", Companion = "companion",
        Housekeeping = "housekeeping", Scan = "scan", Investment = "investment";

    /// <summary>Types that make up <see cref="RecommendationPlan.Checklist"/>.</summary>
    public static bool IsChecklist(string type) => type is Slot or Collect or Housekeeping;
}

/// <summary>Values of <see cref="Recommendation.DataState"/>.</summary>
public static class DataStates
{
    /// <summary>The input has a timestamp after the player's first login.</summary>
    public const string Fresh = "fresh";
    /// <summary>The input was seen before <see cref="RecommendationContext.AuthenticatedSince"/>.</summary>
    public const string Stale = "stale";
    /// <summary>The input was never seen.</summary>
    public const string Missing = "missing";
    /// <summary>The input exists, but the state keeps no timestamp for it, so its age is unknown.</summary>
    public const string Undated = "undated";
}

/// <summary>Values of <see cref="GuideStep.Status"/>.</summary>
public static class GuideStepStatus
{
    public const string Todo = "todo", Doing = "doing", Done = "done";
}

/// <summary>Values of <see cref="SuppressedRecommendation.Reason"/>.</summary>
public static class SuppressionReasons
{
    public const string Disabled = "disabled", Snoozed = "snoozed", DefaultOff = "default_off";
}

/// <summary>Values of <see cref="FocusSnapshot.Status"/>.</summary>
public static class FocusStatuses
{
    /// <summary>There is a focus.</summary>
    public const string Ok = "ok";
    /// <summary>The pinned item (or every item of the pinned kind) is finished.</summary>
    public const string Done = "done";
    /// <summary>The provider failed, or there is no data to focus on.</summary>
    public const string Unavailable = "unavailable";
    /// <summary>Every provider answered and there is nothing to do right now.</summary>
    public const string Idle = "idle";
}

/// <summary>Values of <see cref="RecommendationProviderStatus.State"/>.</summary>
public static class ProviderStates
{
    public const string Ok = "ok", Failed = "failed", Timeout = "timeout", Skipped = "skipped";
    /// <summary>The provider is still running in the full build; this plan was answered without it (see <c>RecommendationEngine.GetPlanWithin</c>).</summary>
    public const string Pending = "pending";
}

/// <summary>One piece of advice.</summary>
public class Recommendation
{
    public string Kind { get; set; }
    /// <summary>Stable within the kind and prefixed with it: "forge:collect", "active_task:Mithril".</summary>
    public string Id { get; set; }
    /// <summary>One of <see cref="RecommendationTypes"/>.</summary>
    public string Type { get; set; }
    /// <summary>Plain text, no colour codes.</summary>
    public string Title { get; set; }
    public string Summary { get; set; }
    public string OnClick { get; set; }
    /// <summary>Registry name of the task backing it, if any.</summary>
    public string TaskName { get; set; }
    public ValueEstimate Value { get; set; }
    /// <summary>Status is recomputed from state on every evaluation.</summary>
    public List<GuideStep> Steps { get; set; }
    /// <summary>"/cofl goal ..." when the goal guide can walk the player through it.</summary>
    public string StartAsGoal { get; set; }
    /// <summary>One line while in progress.</summary>
    public string LiveStatus { get; set; }
    /// <summary>
    /// World positions (own island blocks) the mod may highlight while this item is focused; the open minion scan lists the
    /// minions still to open. Null for every other item.
    /// </summary>
    public List<GuidePosition> Positions { get; set; }
    public List<TaskRequirement> Requirements { get; set; }
    public List<RequiredItem> RequiredItems { get; set; }
    /// <summary>Companion: "kind:id" it accompanies.</summary>
    public string AttachTo { get; set; }
    /// <summary>When it becomes actionable; null or past means now.</summary>
    public DateTime? DueAt { get; set; }
    /// <summary>When the item should be evaluated again although nothing is due then (for example when a throttled read is allowed again).</summary>
    public DateTime? RefreshAt { get; set; }
    /// <summary>
    /// Informational: when the opportunity ends (for example the next interest payout). The engine does not drop an item
    /// at this time: providers re-evaluate on <see cref="RefreshAt"/> and the focus refresh, and an item whose window
    /// passed must come from the provider's own check, so the display never hides something the player can still do.
    /// </summary>
    public DateTime? ExpiresAt { get; set; }
    /// <summary>One of <see cref="DataStates"/>.</summary>
    public string DataState { get; set; }
    public DateTime? DataSeenAt { get; set; }
    /// <summary>
    /// False when the known purse cannot pay for it (it is marked, not hidden), true when it can, null when the
    /// purse or the cost is unknown.
    /// </summary>
    public bool? Affordable { get; set; }
    /// <summary>
    /// What a passive slot item starts (forge items, Kat pet and materials), kept so the focus scope, which has no
    /// tasks, can rebuild the concrete steps from the current state. Null for everything else.
    /// </summary>
    public SlotPlan Plan { get; set; }
    /// <summary>
    /// Extra buttons the display may offer for this item, for example "Until Derpy" (<see cref="RecommendationActions"/>).
    /// Null when there are none; a display ignores ids it does not know.
    /// </summary>
    public List<RecommendationAction> Actions { get; set; }

    /// <summary>Actionable at <paramref name="now"/>. An item waiting for buy orders is due later (<see cref="OpenBuyOrders"/>).</summary>
    public bool IsDue(DateTime now) => DueAt == null || DueAt <= now;

    /// <summary>A copy sharing the nested objects, for changing top-level fields of an item a cached plan holds.</summary>
    internal Recommendation ShallowCopy() => (Recommendation)MemberwiseClone();

    /// <summary>
    /// A queue entry of a stored snapshot (title, value and order steps only): a push may recheck and sort it but never
    /// shows it as the focus. Not serialized.
    /// </summary>
    internal bool IsSlim { get; set; }

    /// <summary>Slot counts and setup cost behind the cached minion reminder.</summary>
    internal (int Placed, int Max, double Cost, bool Pending)? MinionSetup { get; set; }
}

/// <summary>A button of a recommendation: what it is (<see cref="Id"/>), its label and a longer hover text.</summary>
public class RecommendationAction
{
    /// <summary>One of <see cref="RecommendationActions"/>.</summary>
    public string Id { get; set; }
    public string Label { get; set; }
    public string Hover { get; set; }
}

/// <summary>Values of <see cref="RecommendationAction.Id"/>.</summary>
public static class RecommendationActions
{
    /// <summary>Keep the minion items for Derpy's term: only what would overflow is shown until then.</summary>
    public const string UntilDerpy = "until_derpy";
    /// <summary>Stop waiting for Derpy and collect everything now.</summary>
    public const string ResumeCollect = "resume_collect";
}

/// <summary>A block position in the world.</summary>
public class GuidePosition
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Z { get; set; }
}

/// <summary>A step with progress (TaskStep has no status, so it cannot show progress).</summary>
public class GuideStep
{
    public string Text { get; set; }
    public string OnClick { get; set; }
    /// <summary>One of <see cref="GuideStepStatus"/>.</summary>
    public string Status { get; set; }
    /// <summary>Progress; on a step waiting for its buy order the items no longer to fill of its need (<see cref="Total"/>).</summary>
    public int? Done { get; set; }
    public int? Total { get; set; }
    /// <summary>What the step tells the player to buy; null for every other step. Kept on done steps, consumers filter by <see cref="Status"/>.</summary>
    public StepPurchase Purchase { get; set; }
    // A consumable needed up front in addition to the task's missing gear.
    internal string SupplyTag { get; set; }
    /// <summary>
    /// Set on a "Warp to" or "Go to" step of an active task: where the player must be for it to be done, so the focus
    /// can recompute its status from the player's current location instead of the one at plan build time.
    /// </summary>
    public StepTravel Travel { get; set; }

    internal GuideStep WithStatus(string status)
    {
        var copy = (GuideStep)MemberwiseClone();
        copy.Status = status;
        return copy;
    }
}

/// <summary>Where a travel step takes the player (see <see cref="GuideStep.Travel"/>).</summary>
public class StepTravel
{
    /// <summary>The island the step leads to; a done step only reopens when the player is known to be on another island.</summary>
    public string Island { get; set; }
    /// <summary>The scoreboard zones that count; a warp step without zones is done anywhere on <see cref="Island"/>.</summary>
    public List<string> Zones { get; set; }
    /// <summary>A "Go to" step: done by being in one of <see cref="Zones"/>, the island alone does not count.</summary>
    public bool ZoneOnly { get; set; }
}

/// <summary>The item a buy step names, structured so a display can offer "click to search".</summary>
public class StepPurchase
{
    /// <summary>Item tag, for a pet its pet tag.</summary>
    public string Tag { get; set; }
    /// <summary>In-game display name to search for, without colour codes.</summary>
    public string Name { get; set; }
    /// <summary>
    /// How many are still to buy beyond what the player has (inventory, and the current profile's sack ledger where a step
    /// counts it, a lower bound; storage is not seen and uploads lag by seconds) and the open Bazaar buy orders; null when
    /// the step does not know (composter fill, a task's own /bz click). 0 on a step that waits for its buy order
    /// (<see cref="OnOrder"/>); when that order is gone without its items the step is to buy again with this count.
    /// On a done step the count it asked for, 0 when nothing is left to buy.
    /// </summary>
    public int? Amount { get; set; }
    /// <summary>
    /// Items of the player's open Bazaar buy orders, still unfilled, that this step counts on: at most what the step
    /// still needs (an order shared by several steps is split between them, a big flip order does not count in full);
    /// null when there is none or the step's need is unknown (its text then says how many are on order). Filled but
    /// unclaimed items count as owned and get their own claim step.
    /// </summary>
    public int? OnOrder { get; set; }
    /// <summary>
    /// Bookkeeping of a step waiting for its buy order, for displays to ignore: the item's filled order count
    /// (<see cref="BuyOrderTotals.FilledSince"/>) when the wait was counted. Fills beyond it count toward the step,
    /// claimed or not.
    /// </summary>
    public long? OrderFilledBaseline { get; set; }
    /// <summary>When <see cref="OrderFilledBaseline"/> was counted; orders closed since then still count their fills.</summary>
    public DateTime? OrderCountedAt { get; set; }
    /// <summary>One of <see cref="PurchaseMarkets"/>.</summary>
    public string Market { get; set; }
}

public static class PurchaseMarkets
{
    public const string Bazaar = "bazaar";
    public const string AuctionHouse = "auction";
}

/// <summary>What the guide display shows.</summary>
public class FocusSnapshot
{
    /// <summary>Increases only when the content (focus, pin, queue) changes.</summary>
    public long Revision { get; set; }
    public Recommendation Focus { get; set; }
    /// <summary>The user chose it; it does not advance on its own.</summary>
    public bool Pinned { get; set; }
    /// <summary>One of <see cref="FocusStatuses"/>: lets the display offer "unpin" for a finished pin.</summary>
    public string Status { get; set; } = FocusStatuses.Ok;
    /// <summary>The next few, title and value only.</summary>
    public List<Recommendation> Queue { get; set; } = [];
    public DateTime GeneratedAt { get; set; }
}

/// <summary>Value of a recommendation; unknown is null, never 0.</summary>
public class ValueEstimate
{
    internal ValueEstimate ShallowCopy() => (ValueEstimate)MemberwiseClone();
    /// <summary>Profit of one cycle (one Kat upgrade, one forge fill).</summary>
    public double? OneOffProfit { get; set; }
    public double? CoinsPerHour { get; set; }
    /// <summary>"active_hour" or "wall_hour".</summary>
    public string RateBasis { get; set; }
    /// <summary>Expected minutes the player is busy (travel included); ranking uses it.</summary>
    public double? ActiveMinutes { get; set; }
    /// <summary>Shortest busy time in minutes, travel included; null for open-ended recommendations.</summary>
    public double? ActiveMinutesMin { get; set; }
    /// <summary>Longest busy time in minutes, travel included; null for open-ended recommendations.</summary>
    public double? ActiveMinutesMax { get; set; }
    /// <summary>
    /// Passive slots only: minutes the slot keeps working on its own after the player started it (Kat upgrade or craft
    /// duration), in parallel with other tasks. Null when unknown or not a passive slot.
    /// </summary>
    public double? RunsAloneMinutes { get; set; }
    public double? UpfrontCost { get; set; }
    public double? ResaleValue { get; set; }
    /// <summary>Investments: active hours of the task until (cost − resale) is earned back; the full payback while the resale is unknown.</summary>
    public double? PaybackHours { get; set; }
    /// <summary>Investments: active hours of the task until the whole cost is earned back.</summary>
    public double? PaybackHoursFull { get; set; }
    /// <summary>
    /// Investments: <see cref="PaybackHours"/> in calendar days at the hours a week the player spends on the task
    /// (<see cref="ActiveHours.PerWeek"/>); null without tracked time on it.
    /// </summary>
    public double? PaybackDays { get; set; }
    /// <summary>"high", "medium" or "low".</summary>
    public string Confidence { get; set; }
    /// <summary>"personal", "global", "formula", ...</summary>
    public string Basis { get; set; }
}

/// <summary>Something a snooze or disable is hiding, listed so nothing vanishes unnoticed.</summary>
public class SuppressedRecommendation
{
    public string Kind { get; set; }
    /// <summary>"" when the whole kind is suppressed.</summary>
    public string ItemId { get; set; }
    /// <summary>The recommendation title, or the kind's display name for a whole kind.</summary>
    public string Title { get; set; }
    /// <summary>One of <see cref="SuppressionReasons"/>.</summary>
    public string Reason { get; set; }
    public DateTime? SnoozedUntil { get; set; }
}

/// <summary>How one provider fared in an evaluation.</summary>
public class RecommendationProviderStatus
{
    public string Provider { get; set; }
    public List<string> Kinds { get; set; }
    /// <summary>One of <see cref="ProviderStates"/>.</summary>
    public string State { get; set; }
    public string Error { get; set; }
    public long DurationMs { get; set; }
    internal bool RefreshPending { get; set; }
}

/// <summary>Everything the engine recommends to one player.</summary>
public class RecommendationPlan
{
    /// <summary>Slot, collect and housekeeping items: due first, then by profit of one cycle per active minute.</summary>
    public List<Recommendation> Checklist { get; set; } = [];
    public Recommendation ActiveTask { get; set; }
    /// <summary>The next best active tasks, best first.</summary>
    public List<Recommendation> ActiveTaskAlternatives { get; set; } = [];
    /// <summary>Cached locally so a promoted alternative can bring its own companion.</summary>
    internal List<Recommendation> TaskCompanions { get; set; } = [];
    /// <summary>Companions attached to <see cref="ActiveTask"/>.</summary>
    public List<Recommendation> Companions { get; set; } = [];
    /// <summary>Sorted by payback.</summary>
    public List<Recommendation> Investments { get; set; } = [];
    /// <summary>Guided data requests: inputs that are missing or stale.</summary>
    public List<Recommendation> Scans { get; set; } = [];
    public List<SuppressedRecommendation> Suppressed { get; set; } = [];
    /// <summary>The earliest future <see cref="Recommendation.DueAt"/>, when the plan changes on its own.</summary>
    public DateTime? NextEventAt { get; set; }
    public List<RecommendationProviderStatus> ProviderStatus { get; set; } = [];
    public DateTime GeneratedAt { get; set; }
}

/// <summary>The picks of the task behind a passive slot, see <see cref="Recommendation.Plan"/>.</summary>
public class SlotPlan
{
    public List<Coflnet.Sky.PlayerState.Tasks.ForgePick> Forge { get; set; }
    public Coflnet.Sky.PlayerState.Tasks.KatPick Kat { get; set; }
}
