using System;
using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.PlayerState.Models;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Keeps the 36 player slots (main inventory, then hotbar) of every upload in <see cref="Models.StateObject.Inventory"/>.
/// Uses <see cref="InventoryLayout"/>: taking the last 36 slots of a 46 slot (1.21) bare inventory kept the offhand
/// and dropped the first main slot.
/// </summary>
public class InventoryChangeUpdate : UpdateListener
{
    /// <inheritdoc/>
    public override Task Process(UpdateArgs args)
    {
        if (IsAlphaNetwork(args) || !ReceivedAtGuard.TryClaim(args, ReceivedAtGuard.Inventory))
            return Task.CompletedTask; // a deferred older upload must not replace the newer inventory
        // RunHandlers already rejects any mismatch. Keep this evidence if the join chat arrives later.
        if (args.msg.Tab != null && ProfileSwitchListener.ParseTabProfileName(args.msg.Tab) != null
            && args.currentState.ExtractedInfo.CurrentProfileName != null)
            ReceivedAtGuard.TryClaim(args, ReceivedAtGuard.ProfileMenu);
        var state = args.currentState;
        var inventory = InventoryLayout.PlayerInventory(args.msg.Chest.Items);
        // Opening each bag page uploads the same player slots. A slot change invalidates earlier pages.
        static (string?, int?) Slot(Item? item) => (item?.Tag, item?.Count);
        if (state.DataReceivedAt?.ContainsKey(ReceivedAtGuard.InventoryChanged) != true
            || !inventory.Select(Slot).SequenceEqual(state.Inventory.Select(Slot)))
            ReceivedAtGuard.TryClaim(state, ReceivedAtGuard.InventoryChanged, args.msg.ReceivedAt == default ? DateTime.UtcNow : args.msg.ReceivedAt);
        state.Inventory = inventory;
        return Task.CompletedTask;
    }
}
