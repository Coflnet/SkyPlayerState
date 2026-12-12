using System.Threading.Tasks;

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
        args.currentState.Inventory = InventoryLayout.PlayerInventory(args.msg.Chest.Items);
        return Task.CompletedTask;
    }
}
