using System;
using System.Collections.Generic;
using System.Threading;
using Coflnet.Sky.PlayerState.Bazaar;
using MessagePack;

namespace Coflnet.Sky.PlayerState.Models;

/// <summary>
/// Container for the player state
/// </summary>
[MessagePackObject]
public class StateObject
{
    /// <summary>
    /// Items in the inventory
    /// </summary>
    [Key(0)]
    public List<Item> Inventory = new List<Item>();
    /// <summary>
    /// Items in some kind of storage (enderchest, backpack etc)
    /// </summary>
    [Key(1)]
    public List<List<Item>> Storage = new List<List<Item>>();
    /// <summary>
    /// The last few views uploaded (for context)
    /// </summary>
    [Key(2)]
    public Queue<ChestView> RecentViews = new();
    /// <summary>
    /// last chat contents
    /// </summary>
    [Key(3)]
    public Queue<ChatMessage> ChatHistory = new();
    /// <summary>
    /// Purse changes
    /// </summary>
    [Key(4)]
    public Queue<PurseUpdate> PurseHistory = new();
    [Key(5)]
    public McInfo McInfo = new();
    [Key(6)]
    public string PlayerId = string.Empty;
    /// <summary>
    /// Sentinel player id used for updates that carry no identifiable player (no uuid).
    /// These are not tied to a real account and must never be persisted.
    /// </summary>
    public const string AnonymousId = "!anonym";
    /// <summary>
    /// True when the id is missing or the shared anonymous sentinel. Such states share a single
    /// bucket across unrelated sessions and have no valid partition key, so they are not persisted.
    /// </summary>
    public static bool IsAnonymous(string playerId) => string.IsNullOrWhiteSpace(playerId) || playerId == AnonymousId;
    /// <summary>
    /// List of profiles the one at index 0 is used as active profile
    /// </summary>
    [Key(7)]
    public List<Profile> Profiles = new();
    [Key(8)]
    public List<Offer> BazaarOffers = new();
    [Key(17)]
    public List<Offer> ClosedBazaarOffers = new();
    [Key(14)]
    public DateTime BazaarUpdatedAt;
    [Key(15)]
    public DateTime BazaarObservedAt;
    /// <summary>Profile shown in the most recent orders menu. The Community Shop limit is account-wide.</summary>
    [Key(22)]
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid BazaarObservedProfileId;
    /// <summary>Orders parked while another profile is active. The active lists retain their original keys.</summary>
    [Key(23)]
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<Guid, (List<Offer> Open, List<Offer> Closed)> InactiveBazaarOrders = new();
    // A profile tab may arrive while Fabric is still batching the previous profile's final chat lines.
    [Key(24)]
    [System.Text.Json.Serialization.JsonIgnore]
    public (Guid ProfileId, DateTime ObservedAt, DateTime Since) BazaarProfileBeforeTab;
    [Key(9)]
    public ExtractedInfo ExtractedInfo = new();
    [Key(10)]
    public StateSettings Settings = new();
    // Key 11 previously held LimitsSummary; PersistenceService retains a legacy reader for those blobs.
    [Key(11)]
    public string[] LastTab = Array.Empty<string>();
    [Key(12)]
    public Dictionary<string, int> ItemsCollectedRecently = new();
    /// <summary>
    /// Achievements the player has unlocked. The mod (SkyModCommands) maps these to displayable emblems.
    /// Older serialized states predating this field deserialize this as null, so always null-check before use.
    /// </summary>
    [Key(13)]
    public HashSet<Achievement> UnlockedAchievements = new();
    // The trade detector identifies each completed purchase by its trade window's opening time.
    [Key(25)]
    [System.Text.Json.Serialization.JsonIgnore]
    public HashSet<long>? LowballPurchases;
    /// <summary>
    /// Bounded, oldest-first set of 64-bit hashes of item uuids (<see cref="Item.ExtraAttributes"/>
    /// <c>["uuid"]</c>) this player has been seen to own, across the player's own inventory AND
    /// storage containers (Ender Chest, backpacks - see <see cref="Services.StorageListener"/>).
    /// Lets <see cref="Services.CollectionListener.HandleInventory"/> tell a genuinely new unique
    /// item (crafted/bought/dropped) apart from gear the player already had that merely flipped its
    /// stack count (equipping a second copy, entering a dungeon, ...) - see the class docs there for
    /// why that was the largest source of false "collected" revenue in production. Capped at 1024
    /// entries (oldest evicted first) so this can never grow unbounded. Older serialized states
    /// predating this field deserialize it as an empty (not null) queue via this field initializer -
    /// verified in PersistenceServiceTests - but code adding to it still defensively lazy-inits with
    /// <c>??=</c> (see <see cref="Services.CollectionListener.RegisterKnownItemUuids"/>) rather than
    /// relying on that.
    /// </summary>
    [Key(16)]
    public Queue<long> KnownItemUuids = new();
    /// <summary>
    /// When the first update carrying a UserId (logged in sender) was applied. From then on updates without
    /// a UserId must not write to this state (see <see cref="Services.StateWriteGuard"/>).
    /// Null while nobody authenticated for this player.
    /// </summary>
    [Key(18)]
    [System.Text.Json.Serialization.JsonIgnore] // internal bookkeeping, redis and cassandra use MessagePack, so REST must not expose it
    public DateTime? AuthenticatedSince;
    /// <summary>
    /// When (<see cref="UpdateMessage.ReceivedAt"/>) the data of each last-write-wins listener was last written, by data key
    /// (see <see cref="Services.ReceivedAtGuard"/>). An update older than the stored time must not overwrite the data.
    /// Older serialized states deserialize this as null, so go through the guard.
    /// </summary>
    [Key(19)]
    [System.Text.Json.Serialization.JsonIgnore] // internal bookkeeping, redis and cassandra use MessagePack, so REST must not expose it
    public Dictionary<string, DateTime> DataReceivedAt = new();
    /// <summary>
    /// When the owning pod last applied an update to this state (strictly increasing per state). Orders copies of the
    /// state: the Redis mirror and the Cassandra copy can lag the live one, so a focus snapshot built from a copy with an
    /// older value must not replace one built from a newer copy (see <see cref="Recommendations.IFocusSessionStore"/>).
    /// </summary>
    [Key(20)]
    [System.Text.Json.Serialization.JsonIgnore] // internal bookkeeping, redis and cassandra use MessagePack, so REST must not expose it
    public DateTime AppliedAt;
    /// <summary>
    /// Coflnet users McConnect confirmed to have verified this minecraft account, with when that was last confirmed.
    /// Updates of these users skip the McConnect lookup (see <see cref="Services.VerifiedSenderCheck"/>).
    /// Several users (emails) can verify the same account. Older serialized states deserialize this as null.
    /// </summary>
    [Key(21)]
    [System.Text.Json.Serialization.JsonIgnore] // user ids must not be exposed over REST
    public Dictionary<string, DateTime> VerifiedUserIds = new();
    // [IgnoreMember] only excludes these from MessagePack (cassandra/redis). The api also serializes
    // StateObject with System.Text.Json (IncludeFields = true), which chokes on the SemaphoreSlim's
    // native handle ("IntPtr ... not supported"), so GetFullState needs [JsonIgnore] too.
    /// <summary>Moves <see cref="AppliedAt"/> to now, at least one tick past its last value.</summary>
    public void MarkApplied(DateTime now)
    {
        if (IsBreak(now))
            LastBreakStart = AppliedAt;
        AppliedAt = now > AppliedAt ? now : AppliedAt.AddTicks(1);
    }

    /// <summary>The last update before the latest break, see <see cref="OnlineUntil"/>.</summary>
    [Key(26)]
    [System.Text.Json.Serialization.JsonIgnore] // internal bookkeeping, redis and cassandra use MessagePack, so REST must not expose it
    public DateTime LastBreakStart;

    /// <summary>
    /// The end of the time the player was online since <paramref name="start"/>: the start of a break in it, else
    /// <paramref name="now"/>. Only a silence longer than any Kuudra run is a break: the mod sends a scoreboard only when the
    /// purse or the area changes and an inventory only with a menu, so a whole run can pass without an update.
    /// </summary>
    internal DateTime OnlineUntil(DateTime start, DateTime now)
    {
        if (IsBreak(now))
            return AppliedAt;
        return LastBreakStart >= start ? LastBreakStart : now;
    }

    private bool IsBreak(DateTime now) => AppliedAt != default && now - AppliedAt > Services.RunLengthBounds.Kuudra.Max;

    [IgnoreMember]
    [System.Text.Json.Serialization.JsonIgnore]
    public SemaphoreSlim Lock = new SemaphoreSlim(1);
    [IgnoreMember]
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime LastAccess { get; internal set; }
    /// <summary>
    /// When this in-memory copy was last read from persistence (or its claim re-checked). Not persisted.
    /// </summary>
    [IgnoreMember]
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime LoadedAt { get; internal set; }

    public StateObject()
    {
    }
    // deep copy constructor with null checks
    public StateObject(StateObject other)
    {
        if (other.Inventory != null)
            Inventory = new List<Item>(other.Inventory);
        if (other.Storage != null)
            Storage = new List<List<Item>>(other.Storage);
        if (other.RecentViews != null)
            RecentViews = new Queue<ChestView>(other.RecentViews);
        if (other.ChatHistory != null)
        {
            var intermediate = new ChatMessage[other.ChatHistory.Count];
            // prevent concurrent modification
            other.ChatHistory.CopyTo(intermediate, 0);
            ChatHistory = new Queue<ChatMessage>(intermediate);
        }
        if (other.PurseHistory != null)
            PurseHistory = new Queue<PurseUpdate>(other.PurseHistory);
        if (other.McInfo != null)
            McInfo = other.McInfo;
        if (other.PlayerId != null)
            PlayerId = other.PlayerId;
        if (other.Profiles != null)
            Profiles = new List<Profile>(other.Profiles);
        if (other.BazaarOffers != null)
            BazaarOffers = new List<Offer>(other.BazaarOffers);
        if (other.ClosedBazaarOffers != null)
            ClosedBazaarOffers = new List<Offer>(other.ClosedBazaarOffers);
        if(other.ExtractedInfo != null)
            ExtractedInfo = new ExtractedInfo(other.ExtractedInfo);
        if (other.LastTab != null)
            LastTab = (string[])other.LastTab.Clone();
        if (other.ItemsCollectedRecently != null)
            ItemsCollectedRecently = new Dictionary<string, int>(other.ItemsCollectedRecently);
        if (other.UnlockedAchievements != null)
            UnlockedAchievements = new HashSet<Achievement>(other.UnlockedAchievements);
        if (other.LowballPurchases != null)
            LowballPurchases = new(other.LowballPurchases);
        if (other.KnownItemUuids != null)
            KnownItemUuids = new Queue<long>(other.KnownItemUuids);
        AuthenticatedSince = other.AuthenticatedSince;
        if (other.InactiveBazaarOrders != null)
            InactiveBazaarOrders = new(other.InactiveBazaarOrders);
        BazaarUpdatedAt = other.BazaarUpdatedAt;
        BazaarObservedAt = other.BazaarObservedAt;
        BazaarObservedProfileId = other.BazaarObservedProfileId;
        BazaarProfileBeforeTab = other.BazaarProfileBeforeTab;
        Settings = other.Settings;
        if (other.DataReceivedAt != null)
            DataReceivedAt = new Dictionary<string, DateTime>(other.DataReceivedAt);
        AppliedAt = other.AppliedAt;
        LastBreakStart = other.LastBreakStart;
        if (other.VerifiedUserIds != null)
            VerifiedUserIds = new Dictionary<string, DateTime>(other.VerifiedUserIds);
    }
}



[MessagePackObject]
public class McInfo
{
    [Key(0)]
    public Guid Uuid;
    [Key(1)]
    public string Name = string.Empty;
}
[MessagePackObject]
public class Profile
{
    [Key(0)]
    public Guid Uuid;
    [Key(1)]
    public string Name = string.Empty;
}
[MessagePackObject]
public class PurseUpdate
{
    [Key(0)]
    public double Amount;
    [Key(1)]
    public DateTime Time;
}
#nullable restore
