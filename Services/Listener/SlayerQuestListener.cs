using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;
using Coflnet.Sky.PlayerState.Tasks;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Charges a started slayer quest's coins as <see cref="PseudoItems.SLAYER_QUEST_COST"/> (from
/// <see cref="ScheduledChanges.SlayerQuestCostFrom"/>). The chat lines (<see cref="SlayerQuestParser"/>) say which slayer was
/// started; the next sidebar of that slayer's quest with mobs killed says the tier, and is uploaded where the quest is ground,
/// so the cost lands in that period (registered before <see cref="CollectionListener"/>). The price is the tier's
/// (<see cref="SlayerQuestCosts"/>), halved while Aatrox's perk is active.
/// </summary>
public class SlayerQuestListener : UpdateListener
{
    /// <summary>Header and objective of one start come in the same tick; the mod's batching may split and swap them.</summary>
    internal static readonly TimeSpan HeaderWindow = TimeSpan.FromSeconds(5);
    /// <summary>
    /// A sidebar may be read this much before the chat lines: the mod uploads it at once, the chat after its 500 ms batch
    /// window. The previous quest's last grinding sidebar is older by at least its boss fight.
    /// </summary>
    internal static readonly TimeSpan BoardLead = TimeSpan.FromSeconds(3);
    /// <summary>A started quest whose tier no sidebar showed within this is dropped uncharged.</summary>
    internal static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

    private readonly Func<MayorSnapshot?>? currentMayor;

    /// <summary>Registered without DI: the mayor comes from the update's <see cref="SkyblockEventClock"/>.</summary>
    public SlayerQuestListener() { }

    internal SlayerQuestListener(Func<MayorSnapshot?> currentMayor) => this.currentMayor = currentMayor;

    /// <summary>Enrichment only, a failure must not drop the update</summary>
    public override bool Optional => true;

    /// <inheritdoc/>
    public override Task Process(UpdateArgs args)
    {
        var at = args.msg.ReceivedAt == default ? DateTime.UtcNow : args.msg.ReceivedAt;
        var info = args.currentState.ExtractedInfo;
        if (args.msg.Kind == UpdateMessage.UpdateKind.CHAT)
            ReadChat(info, args.msg.ChatBatch, at);
        if (args.msg.Kind == UpdateMessage.UpdateKind.Scoreboard)
            ReadSidebar(info, args.msg.Scoreboard, at);
        TryCharge(args, info.SlayerQuest, at);
        return Task.CompletedTask;
    }

    private static void ReadChat(ExtractedInfo info, List<string>? batch, DateTime at)
    {
        if (batch == null)
            return;
        var header = batch.Any(SlayerQuestParser.IsStartHeader);
        var slayer = batch.Select(SlayerQuestParser.ObjectiveSlayer).OfType<string>().LastOrDefault();
        if (!header && slayer == null)
            return;
        var state = info.SlayerQuest ??= new();
        if (header)
            state.HeaderAt = at;
        if (slayer != null)
            (state.ObjectiveSlayer, state.ObjectiveAt) = (slayer, at);
        TryStart(state);
    }

    /// <summary>
    /// A quest starts once both of its lines were seen within <see cref="HeaderWindow"/>: the objective line is not known to
    /// come at other times, but only the header proves the start.
    /// </summary>
    private static void TryStart(SlayerQuestState state)
    {
        if (state.HeaderAt == default || state.ObjectiveSlayer == null || (state.HeaderAt - state.ObjectiveAt).Duration() > HeaderWindow)
            return;
        state.PendingSlayer = state.ObjectiveSlayer;
        state.PendingSince = state.HeaderAt < state.ObjectiveAt ? state.HeaderAt : state.ObjectiveAt;
        state.HeaderAt = default;
        state.ObjectiveSlayer = null;
    }

    /// <summary>Every newer sidebar replaces the last one: one without a quest being ground clears it.</summary>
    private static void ReadSidebar(ExtractedInfo info, IEnumerable<string>? scoreboard, DateTime at)
    {
        var quest = SlayerQuestParser.GrindingQuest(scoreboard);
        if (quest == null && info.SlayerQuest == null)
            return;
        var state = info.SlayerQuest ??= new();
        // chat and sidebar are produced separately, an older sidebar can be processed after a newer one
        if (at < state.BoardAt)
            return;
        state.BoardSlayer = quest?.Slayer;
        state.BoardTier = quest?.Tier ?? 0;
        state.BoardAt = at;
    }

    private void TryCharge(UpdateArgs args, SlayerQuestState? state, DateTime at)
    {
        if (state?.PendingSlayer == null)
            return;
        if (at - state.PendingSince > PendingLifetime)
        {
            state.PendingSlayer = null;
            return;
        }
        if (state.BoardSlayer != state.PendingSlayer || state.BoardAt < state.PendingSince - BoardLead)
            return;
        Charge(args, state.PendingSlayer, state.BoardTier, state.PendingSince);
        state.PendingSlayer = null;
    }

    private void Charge(UpdateArgs args, string slayer, int tier, DateTime startedAt)
    {
        // a backlog of quests started before the switch is not charged when it is processed after it
        if (!ScheduledChanges.IsOn(ScheduledChanges.SlayerQuestCostFrom) || startedAt < ScheduledChanges.SlayerQuestCostFrom)
            return;
        var mayor = MayorNow(args);
        if (SlayerQuestCosts.Of(slayer, tier, mayor) is not { } coins || coins <= 0)
            return;
        ItemCountMath.Add(args.currentState.ItemsCollectedRecently, PseudoItems.SLAYER_QUEST_COST, -coins);
        Logger.LogInformation("Slayer quest cost {cost} charged to {playerId} for {slayer} tier {tier} (mayor {mayor})",
            coins, args.currentState.PlayerId, slayer, tier, mayor?.Name ?? "unknown");
    }

    /// <summary>
    /// The mayor of the running term as loaded so far, never waiting (null: unknown, full price). The quest started seconds to
    /// minutes ago, so the current term is the quest's term except right at a term change.
    /// </summary>
    private MayorSnapshot? MayorNow(UpdateArgs args)
        => currentMayor != null ? currentMayor() : args.GetService<SkyblockEventClock>().LoadedMayor();
}
