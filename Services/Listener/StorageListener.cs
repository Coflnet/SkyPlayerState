using System.Linq;
using System.Threading.Tasks;
using Coflnet.Sky.Bazaar.Client.Api;
using Coflnet.Sky.Sniper.Client.Api;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.PlayerState.Services;

public class StorageListener : UpdateListener
{
    /// <inheritdoc/>
    public override async Task Process(UpdateArgs args)
    {
        if (args.msg.Kind != Models.UpdateMessage.UpdateKind.INVENTORY)
        {
            return;
        }
        // the alpha network copies the profile and creates items for free: its storage must neither overwrite the
        // saved main storage nor fill the bounded known-uuid set with items that never exist on the main network
        if (args.currentState.ExtractedInfo.OnAlphaNetwork)
            return;
        var chestView = args.msg.Chest;
        // Every storage container view the service sees contributes its items' uuids to the
        // player's known-item set (see CollectionListener.RegisterKnownItemUuids/HandleInventory's
        // uuid dedup), regardless of whether this turns out to be a storage chest below - so it
        // never depends on the early-return just below or on collection tracking being skipped.
        CollectionListener.RegisterKnownItemUuids(args.currentState, chestView);
        if (chestView.Name == null || IsNotStorage(chestView))
        {
            return; // Only process Ender Chest or Storage chests
        }
        if (!ReceivedAtGuard.TryClaim(args, StorageKey(chestView)))
            return; // an older view of this chest must not replace the newer saved one
        // there can be smaller backpacks or only partial enderchets
        var itemsToStore = (chestView.Items.Count / 9 - 4) * 9;
        await args.GetService<StorageService>().SaveStorageItem(new()
        {
            ChestName = chestView.Name,
            Position = chestView.Position,
            Items = chestView.Items.Take(itemsToStore).ToList(),
            OpenedAt = chestView.OpenedAt,
            PlayerId = args.currentState.McInfo.Uuid
        });
        Logger.LogInformation("Saved storage item for player {playerId} in chest {chestName}, items: {itemCount} at position {position}", args.currentState.PlayerId, chestView.Name, itemsToStore, chestView.Position);
    }

    private static string StorageKey(Models.ChestView chest)
        => ReceivedAtGuard.StoragePrefix + chest.Name + "@" + chest.Position;

    public static bool IsNotStorage(Models.ChestView chestView)
    {
        return !chestView.Name.StartsWith("Ender Chest") && !chestView.Name.Contains("Backpack (Slot")
        && chestView.Name != "Chest" && chestView.Name != "Large Chest" //island chests
        && chestView.Name != "Chest Storage" && chestView.Name != "Medium Shelves" && !chestView.Name.Contains("Chest+") //furniture
        && !chestView.Name.Contains("Huntaxe") && !chestView.Name.StartsWith("Hunting Toolkit") //hunting menus (also read by HuntingListener)
        ;
    }
}
