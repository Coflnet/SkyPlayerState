using System;
using System.Collections.Generic;
using System.Linq;
using MessagePack;

namespace Coflnet.Sky.PlayerState.Models;

/// <summary>
/// Player specific variables extracted from chat/chests
/// </summary>
[MessagePackObject]
public class ExtractedInfo
{
    [Key(0)]
    public DateTime BoosterCookieExpires;
    [Key(1)]
    public DateTime KuudraStart;
    [Key(2)]
    public KatStatus? KatStatus;
    [Key(3)]
    public List<ForgeItem?>? ForgeItems = [];
    [Key(4)]
    public string CurrentServer { get; set; } = string.Empty;
    [Key(5)]
    public string CurrentLocation { get; set; } = "Unknown";
    [Key(6)]
    public DateTime LastLocationChange { get; set; } = DateTime.UtcNow;
    [Key(7)]
    public HeartOfThe? HeartOfTheMountain { get; set; } = null;
    [Key(8)]
    public HeartOfThe? HeartOfTheForest { get; set; } = null;
    [Key(9)]
    public int AgathaLevel { get; set; }
    [Key(10)]
    public Dictionary<string, int>? ShardCounts { get; set; }
    [Key(11)]
    public Dictionary<string, int>? AttributeLevel { get; set; }
    [Key(12)]
    public Composter? Composter { get; set; } = null;
    [Key(13)]
    public ActivePet? ActivePet { get; set; } = null;
    [Key(14)]
    public List<PetState>? Pets { get; set; } = null;
    [Key(15)]
    public Item? WeaponInHuntaxe { get; set; } = null;
    [Key(16)]
    public Item[]? HuntingToolkitItems { get; set; } = null;
    [Key(17)]
    public PlayerElectionVote? PlayerElectionVote { get; set; } = null;
    [Key(18)]
    public int MithrilPowder { get; set; }
    /// <summary>
    /// Task the classifier currently attributes the player's activity to, null when unknown.
    /// </summary>
    [Key(19)]
    public string? CurrentTask { get; set; }
    /// <summary>
    /// When <see cref="CurrentTask"/> last changed to its current value.
    /// </summary>
    [Key(20)]
    public DateTime CurrentTaskSince { get; set; }
    /// <summary>
    /// Task the player manually claimed, biases the classifier. Null when none.
    /// </summary>
    [Key(21)]
    public string? ClaimedTask { get; set; }
    /// <summary>
    /// When <see cref="ClaimedTask"/> was set, used for claim expiry.
    /// </summary>
    [Key(22)]
    public DateTime ClaimedAt { get; set; }
    /// <summary>
    /// The task session currently being accumulated across location changes.
    /// Location fragments are folded per session (not per area) so tasks that
    /// span multiple locations are not chopped below the classifier's minimum
    /// window. Null when no activity is being tracked.
    /// </summary>
    [Key(23)]
    public TaskSession? CurrentSession { get; set; }
    /// <summary>
    /// Coins currently in the players purse, parsed from the sidebar scoreboard.
    /// Defaults to 0 until observed. The purse timestamp distinguishes an observed zero. -1 while outside SkyBlock.
    /// </summary>
    [Key(24)]
    public long Purse { get; set; }
    /// <summary>
    /// Bits the player currently has available, parsed from the sidebar scoreboard.
    /// 0 when not yet known.
    /// </summary>
    [Key(25)]
    public long Bits { get; set; }
    /// <summary>
    /// The island the player is currently on, parsed from the tab list's "Area: &lt;Island&gt;"
    /// line (see TabListUpdate). Unlike <see cref="CurrentLocation"/> (the scoreboard sub-zone,
    /// e.g. "Jungle"), this is the island itself (e.g. "Crystal Hollows"), and is only set while
    /// the tab list carries that line. Takes priority over the static zone-to-island map (see
    /// Tasks.SkyblockZones) for live classification since it can resolve zones the map leaves
    /// ambiguous (e.g. "Dragon's Lair").
    /// </summary>
    [Key(26)]
    public string? CurrentIsland { get; set; }
    /// <summary>
    /// When <see cref="CurrentIsland"/> was last set from the tab list (see TabListUpdate). The tab
    /// list is sent far less often than the scoreboard, so this can predate the player's current
    /// zone/location; classification must only trust <see cref="CurrentIsland"/> for a zone when
    /// this is at or after <see cref="LastLocationChange"/> - see TaskClassifier.Classify.
    /// </summary>
    [Key(27)]
    public DateTime CurrentIslandAt { get; set; }
    /// <summary>
    /// When <see cref="CurrentLocation"/> last actually CHANGED to a different zone (or was first
    /// seen) - unlike <see cref="LastLocationChange"/> (really "last profit flush", also bumped by
    /// the 5-minute same-zone flush - see CollectionListener.StoreLocationProfit), this only moves
    /// on a genuine zone change. Together with <see cref="CurrentLocationSeenAt"/> this bounds the
    /// window in which a tab-reported <see cref="CurrentIsland"/> reading can be trusted for the
    /// current zone - see TaskClassifier.Classify.
    /// </summary>
    [Key(28)]
    public DateTime CurrentLocationSince { get; set; }
    /// <summary>
    /// Time of the last scoreboard update that confirmed the player is still in
    /// <see cref="CurrentLocation"/> (bumped on every scoreboard tick while the zone is unchanged,
    /// not just on a flush). A tab reading is only trusted for the current zone's fragment when it
    /// arrived at/after <see cref="CurrentLocationSince"/> and at/before this - i.e. while the
    /// player was actually confirmed to be in that zone - see TaskClassifier.Classify.
    /// </summary>
    [Key(29)]
    public DateTime CurrentLocationSeenAt { get; set; }
    /// <summary>
    /// The Catacombs floor zone string (e.g. "The Catacombs (F7)") the player was last confirmed in,
    /// or null when they have not been in a dungeon floor recently. Set from every scoreboard tick
    /// while <see cref="CurrentLocation"/> is a Catacombs floor zone (Entrance excluded - it has no
    /// reward chests), and overridden from a Croesus reward-chest GUI title (which names the floor
    /// being claimed and can be for an older run) - see
    /// <see cref="Tasks.DungeonRewardAttribution"/>/<see cref="Services.CollectionListener"/>. Used
    /// to attribute a "Dungeon Hub" reward-claim period back to the run's own floor.
    /// </summary>
    [Key(30)]
    public string? LastDungeonFloor { get; set; }
    /// <summary>
    /// When <see cref="LastDungeonFloor"/> was last set - see <see cref="Tasks.DungeonRewardAttribution.ResolveLocation"/>,
    /// which only attributes a Dungeon Hub claim period to the floor within a short window of this.
    /// </summary>
    [Key(31)]
    public DateTime LastDungeonFloorAt { get; set; }
    /// <summary>
    /// The last Kuudra tier zone ("Kuudra's Hollow (T5)") the player was seen in, or null. Used by
    /// <see cref="Tasks.KuudraRewardAttribution"/> to attribute chest claims made at the Dungeon Hub /
    /// Forgotten Skull back to the tier. Keys 41/42: 40 is <see cref="LastTransferViewAt"/>.
    /// </summary>
    [Key(41)]
    public string? LastKuudraTier { get; set; }
    /// <summary>When <see cref="LastKuudraTier"/> was last seen.</summary>
    [Key(42)]
    public DateTime LastKuudraTierAt { get; set; }
    /// <summary>
    /// Seconds spent in Kuudra tier zones without anything collected (so no stored period) since the
    /// last claim - added to the claim period's start by <see cref="Tasks.KuudraRewardAttribution.UpdatePendingRun"/>.
    /// </summary>
    [Key(43)]
    public double KuudraPendingRunSeconds { get; set; }
    /// <summary>
    /// A dungeon reward chest GUI with a non-zero coin cost seen but not yet confirmed as bought (the
    /// click itself is invisible - only a purse drop on a later update confirms it) - see
    /// <see cref="Services.DungeonRewardListener"/>.
    /// </summary>
    [Key(32)]
    public PendingDungeonChestCharge? PendingDungeonChestCharge { get; set; }
    [MessagePackObject]
    public class PetState
    {
        [Key(0)] public string? Name { get; set; }
        [Key(1)] public string? Type { get; set; }
        [Key(2)] public string? Tier { get; set; }
        [Key(3)] public int Level { get; set; }
        [Key(4)] public double Exp { get; set; }
        [Key(5)] public bool IsActive { get; set; }
        [Key(6)] public string? HeldItem { get; set; }
        [Key(7)] public int CandyUsed { get; set; }
        [Key(8)] public string? ColorCode { get; set; }
        [Key(9)] public string? Tag { get; set; }
        [Key(10)] public string? Uuid { get; set; }
        [Key(11)] public double ProgressPercent { get; set; }
        [Key(12)] public int TargetLevel { get; set; }
        [Key(13)] public double CurrentExp { get; set; }
        [Key(14)] public double ExpForLevel { get; set; }
        [Key(15)] public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

        public PetState() { }
        public PetState(PetState other)
        {
            Name = other.Name;
            Type = other.Type;
            Tier = other.Tier;
            Level = other.Level;
            Exp = other.Exp;
            IsActive = other.IsActive;
            HeldItem = other.HeldItem;
            CandyUsed = other.CandyUsed;
            ColorCode = other.ColorCode;
            Tag = other.Tag;
            Uuid = other.Uuid;
            ProgressPercent = other.ProgressPercent;
            TargetLevel = other.TargetLevel;
            CurrentExp = other.CurrentExp;
            ExpForLevel = other.ExpForLevel;
            LastUpdated = other.LastUpdated;
        }
    }
    public ExtractedInfo()
    {
    }
    public ExtractedInfo(ExtractedInfo extractedInfo)
    {
        BoosterCookieExpires = extractedInfo.BoosterCookieExpires;
        KuudraStart = extractedInfo.KuudraStart;
        KatStatus = extractedInfo.KatStatus == null ? null : new KatStatus
        {
            IsKatActive = extractedInfo.KatStatus.IsKatActive,
            KatEnd = extractedInfo.KatStatus.KatEnd,
            ItemName = extractedInfo.KatStatus.ItemName
        };
        ForgeItems = extractedInfo.ForgeItems == null ? null : [.. extractedInfo.ForgeItems];
        CurrentServer = extractedInfo.CurrentServer;
        SafariInventorySeen = extractedInfo.SafariInventorySeen;
        CurrentLocation = extractedInfo.CurrentLocation;
        LastLocationChange = extractedInfo.LastLocationChange;
        HeartOfTheMountain = extractedInfo.HeartOfTheMountain;
        HeartOfTheForest = extractedInfo.HeartOfTheForest;
        AgathaLevel = extractedInfo.AgathaLevel;
        ShardCounts = extractedInfo.ShardCounts == null ? null : new(extractedInfo.ShardCounts);
        AttributeLevel = extractedInfo.AttributeLevel == null ? null : new(extractedInfo.AttributeLevel);
        Composter = extractedInfo.Composter == null ? null : new Composter
        {
            NextCompostAt = extractedInfo.Composter.NextCompostAt,
            FuelStored = extractedInfo.Composter.FuelStored,
            MatterStored = extractedInfo.Composter.MatterStored,
            LastCompostToClaim = extractedInfo.Composter.LastCompostToClaim,
            SpeedPercentIncrease = extractedInfo.Composter.SpeedPercentIncrease,
            MultiDropChance = extractedInfo.Composter.MultiDropChance,
            FuelCap = extractedInfo.Composter.FuelCap,
            MatterCap = extractedInfo.Composter.MatterCap,
            CostReductionPercent = extractedInfo.Composter.CostReductionPercent,
            SeenAt = extractedInfo.Composter.SeenAt,
            UpgradesSeenAt = extractedInfo.Composter.UpgradesSeenAt,
            MatterPerCompost = extractedInfo.Composter.MatterPerCompost,
            FuelPerCompost = extractedInfo.Composter.FuelPerCompost
        };
        ActivePet = extractedInfo.ActivePet == null ? null : new ActivePet(extractedInfo.ActivePet);
        if (extractedInfo.Pets != null)
        {
            Pets = new List<PetState>();
            foreach (var pet in extractedInfo.Pets)
            {
                Pets.Add(new PetState(pet));
            }
        }
        else
        {
            Pets = null;
        }
        WeaponInHuntaxe = extractedInfo.WeaponInHuntaxe == null ? null : new Item(extractedInfo.WeaponInHuntaxe);
        HuntingToolkitItems = extractedInfo.HuntingToolkitItems == null ? null : [.. extractedInfo.HuntingToolkitItems];
        PlayerElectionVote = extractedInfo.PlayerElectionVote == null ? null : new PlayerElectionVote
        {
            VotedFor = extractedInfo.PlayerElectionVote.VotedFor,
            VoteCount = extractedInfo.PlayerElectionVote.VoteCount
        };
        MithrilPowder = extractedInfo.MithrilPowder;
        GemstonePowder = extractedInfo.GemstonePowder;
        GlacitePowder = extractedInfo.GlacitePowder;
        PowderProfile = extractedInfo.PowderProfile;
        PowderSeenAt = extractedInfo.PowderSeenAt;
        CurrentTask = extractedInfo.CurrentTask;
        CurrentTaskSince = extractedInfo.CurrentTaskSince;
        ClaimedTask = extractedInfo.ClaimedTask;
        ClaimedAt = extractedInfo.ClaimedAt;
        CurrentSession = extractedInfo.CurrentSession == null ? null : new TaskSession(extractedInfo.CurrentSession);
        Purse = extractedInfo.Purse;
        Bits = extractedInfo.Bits;
        Copper = extractedInfo.Copper;
        CopperSeenAt = extractedInfo.CopperSeenAt;
        CurrentIsland = extractedInfo.CurrentIsland;
        CurrentIslandAt = extractedInfo.CurrentIslandAt;
        CurrentLocationSince = extractedInfo.CurrentLocationSince;
        CurrentLocationSeenAt = extractedInfo.CurrentLocationSeenAt;
        LastDungeonFloor = extractedInfo.LastDungeonFloor;
        LastDungeonFloorAt = extractedInfo.LastDungeonFloorAt;
        LastKuudraTier = extractedInfo.LastKuudraTier;
        LastKuudraTierAt = extractedInfo.LastKuudraTierAt;
        KuudraPendingRunSeconds = extractedInfo.KuudraPendingRunSeconds;
        OnAlphaNetwork = extractedInfo.OnAlphaNetwork;
        OnAlphaNetworkSeenAt = extractedInfo.OnAlphaNetworkSeenAt;
        LastLateRewardTask = extractedInfo.LastLateRewardTask;
        LastLateRewardTaskAt = extractedInfo.LastLateRewardTaskAt;
        LastLateRewardTaskLocation = extractedInfo.LastLateRewardTaskLocation;
        PendingDungeonChestCharge = extractedInfo.PendingDungeonChestCharge == null ? null : new PendingDungeonChestCharge
        {
            ChestType = extractedInfo.PendingDungeonChestCharge.ChestType,
            CostCoins = extractedInfo.PendingDungeonChestCharge.CostCoins,
            PurseAtOpen = extractedInfo.PendingDungeonChestCharge.PurseAtOpen,
            SeenAt = extractedInfo.PendingDungeonChestCharge.SeenAt,
            Floor = extractedInfo.PendingDungeonChestCharge.Floor,
            MaxCostCoins = extractedInfo.PendingDungeonChestCharge.MaxCostCoins,
            PurchasesAtOpen = extractedInfo.PendingDungeonChestCharge.PurchasesAtOpen,
            KuudraKeyTag = extractedInfo.PendingDungeonChestCharge.KuudraKeyTag,
            KuudraKeysAtOpen = extractedInfo.PendingDungeonChestCharge.KuudraKeysAtOpen,
            Essences = extractedInfo.PendingDungeonChestCharge.Essences == null ? null : new Dictionary<string, int>(extractedInfo.PendingDungeonChestCharge.Essences)
        };
        LastTransferViewAt = extractedInfo.LastTransferViewAt;
        LastCraftViewAt = extractedInfo.LastCraftViewAt;
        LastCraftIngredients = extractedInfo.LastCraftIngredients == null ? new() : new List<string>(extractedInfo.LastCraftIngredients);
        PeriodSplitPending = extractedInfo.PeriodSplitPending;
        LastDungeonRunCompletedAt = extractedInfo.LastDungeonRunCompletedAt;
        LastKuudraRunCompletedAt = extractedInfo.LastKuudraRunCompletedAt;
        UnrecordedRunKey = extractedInfo.UnrecordedRunKey;
        UnrecordedRunSeconds = extractedInfo.UnrecordedRunSeconds;
        UnrecordedRunEndedAt = extractedInfo.UnrecordedRunEndedAt;
        BazaarProductTag = extractedInfo.BazaarProductTag;
        BazaarProductSeenAt = extractedInfo.BazaarProductSeenAt;
        BazaarGuardSkipped = extractedInfo.BazaarGuardSkipped;
        PendingPurchaseDiscounts = extractedInfo.PendingPurchaseDiscounts == null ? new() : new Dictionary<string, int>(extractedInfo.PendingPurchaseDiscounts);
        PendingPurchaseDiscountAt = extractedInfo.PendingPurchaseDiscountAt;
        WornGearTags = extractedInfo.WornGearTags == null ? new() : new List<string>(extractedInfo.WornGearTags);
        PlayerStats = extractedInfo.PlayerStats == null ? new() : new Dictionary<string, double>(extractedInfo.PlayerStats);
        PlayerStatsAt = extractedInfo.PlayerStatsAt;
        PlayerStatSetAt = extractedInfo.PlayerStatSetAt == null ? new() : new Dictionary<string, DateTime>(extractedInfo.PlayerStatSetAt);
        CurrentProfileId = extractedInfo.CurrentProfileId;
        CurrentProfileName = extractedInfo.CurrentProfileName;
        CurrentGear = extractedInfo.CurrentGear == null ? null : new GearSnapshot(extractedInfo.CurrentGear);
        MiningGear = extractedInfo.MiningGear == null ? null : new GearSnapshot(extractedInfo.MiningGear);
        GatheringGear = extractedInfo.GatheringGear?.ToDictionary(g => g.Key, g => new GearSnapshot(g.Value));
        GatheringArmorSets = extractedInfo.GatheringArmorSets?.ToDictionary(p => p.Key, p => p.Value.Select(s => new GearSnapshot(s)).ToList());
        LiveStats = extractedInfo.LiveStats == null ? null : new(extractedInfo.LiveStats);
        LiveStatsAt = extractedInfo.LiveStatsAt;
        BaseStats = extractedInfo.BaseStats == null ? null : new BaseStatsReading(extractedInfo.BaseStats);
        LivePet = extractedInfo.LivePet == null ? null : new GearPet(extractedInfo.LivePet);
        NucleusRun = extractedInfo.NucleusRun == null ? null : new NucleusRunState(extractedInfo.NucleusRun);
        SackCounts = extractedInfo.SackCounts == null ? new() : new Dictionary<string, long>(extractedInfo.SackCounts);
        SackProfileId = extractedInfo.SackProfileId;
        RecentSackMessages = extractedInfo.RecentSackMessages?.Select(m => new SackMessageMark { Hash = m.Hash, At = m.At }).ToList() ?? new();
        LastSackMessageAt = extractedInfo.LastSackMessageAt;
        MinionsSeenAt = extractedInfo.MinionsSeenAt == null ? new() : new Dictionary<Guid, DateTime>(extractedInfo.MinionsSeenAt);
        MinionCounts = extractedInfo.MinionCounts == null ? new() : extractedInfo.MinionCounts.ToDictionary(c => c.Key, c => new MinionCountReading { Placed = c.Value.Placed, Max = c.Value.Max, SeenAt = c.Value.SeenAt });
        MinionScans = extractedInfo.MinionScans == null ? new() : extractedInfo.MinionScans.ToDictionary(c => c.Key, c => new MinionScanPass(c.Value));
        AuctionSlots = extractedInfo.AuctionSlots == null ? new() : extractedInfo.AuctionSlots.ToDictionary(c => c.Key, c => new AuctionSlotsReading(c.Value));
        ObservedBazaarOrderLimit = extractedInfo.ObservedBazaarOrderLimit;
        BazaarOrderLimitPending = extractedInfo.BazaarOrderLimitPending;
        ForgeSlots = extractedInfo.ForgeSlots == null ? new() : extractedInfo.ForgeSlots.ToDictionary(c => c.Key, c => new ForgeSlotsReading(c.Value));
        HotmTiers = extractedInfo.HotmTiers == null ? new() : extractedInfo.HotmTiers.ToDictionary(c => c.Key, c => new HotmTierReading(c.Value));
        Bank = extractedInfo.Bank == null ? new() : extractedInfo.Bank.ToDictionary(c => c.Key, c => new BankReading(c.Value));
        Visitors = extractedInfo.Visitors == null ? new() : extractedInfo.Visitors.ToDictionary(c => c.Key, c => new VisitorsReading(c.Value));
        Greenhouse = extractedInfo.Greenhouse == null ? new() : extractedInfo.Greenhouse.ToDictionary(c => c.Key, c => new GreenhouseReading(c.Value));
        LastCoinSourceAt = extractedInfo.LastCoinSourceAt;
        SlayerQuest = extractedInfo.SlayerQuest == null ? null : new SlayerQuestState(extractedInfo.SlayerQuest);
    }

    /// <summary>
    /// ReceivedAt of the last inventory update where the current or previous view was a transfer view
    /// (trade, sack, NPC shop, bazaar) - sack chat notifications shortly after it report a transfer or
    /// sale, not loot. See <see cref="Services.CollectionListener.IsTransferView"/>. Key 40 leaves
    /// room for other properties added after <see cref="PendingDungeonChestCharge"/>.
    /// </summary>
    [Key(40)]
    public DateTime LastTransferViewAt { get; set; }
    /// <summary>
    /// ReceivedAt of the last inventory update where the current or previous view was a recipe view
    /// (see <see cref="Services.CollectionListener.TryGetRecipe"/>) - sack chat notifications shortly
    /// after it that remove one of <see cref="LastCraftIngredients"/> are the craft's input, not a loss.
    /// </summary>
    [Key(44)]
    public DateTime LastCraftViewAt { get; set; }
    /// <summary>Ingredient tags of the recipe views behind <see cref="LastCraftViewAt"/> (union of current and previous view).</summary>
    [Key(45)]
    public List<string> LastCraftIngredients { get; set; } = new();
    /// <summary>
    /// An inventory change worth enough to end the period happened while a crafting view was open; the
    /// period ends with the first view after it instead, so the craft's input and output stay together.
    /// See <see cref="Services.CollectionListener.StartNewPeriodAfterLargeChange"/>.
    /// </summary>
    [Key(46)]
    public bool PeriodSplitPending { get; set; }
    /// <summary>
    /// Last task that declares a late reward (see <c>MethodTask.LateReward</c>) the player worked at, with the
    /// time and zone of that period: a reward-only period (Galatea contest coupons) shortly after it is
    /// credited to that task. See <c>LateRewardAttribution</c>.
    /// </summary>
    [Key(47)]
    public string? LastLateRewardTask { get; set; }
    [Key(48)]
    public DateTime LastLateRewardTaskAt { get; set; }
    [Key(49)]
    public string? LastLateRewardTaskLocation { get; set; }
    /// <summary>
    /// Tags of the worn equipment, armor and active pet seen in the "Stats &amp; Equipment" and "Loadouts" menus
    /// (see <see cref="Services.WornGearListener"/>): worn gear is not part of <see cref="StateObject.Inventory"/>, so this
    /// is what makes it count as owned. Only grows (capped), a swapped out piece is still owned. The currently worn armor
    /// is also read from the bare inventory upload into <see cref="CurrentGear"/>.
    /// </summary>
    [Key(50)]
    public List<string> WornGearTags { get; set; } = new();
    /// <summary>
    /// When the dungeon results header ("The Catacombs - Floor VII", see <see cref="Services.DungeonRewardListener"/>) was last
    /// seen: a floor stay that contains it is a completed run, one that does not was left or failed.
    /// </summary>
    [Key(51)]
    public DateTime LastDungeonRunCompletedAt { get; set; }
    /// <summary>
    /// When Kuudra's "KUUDRA DOWN!" chat line was last seen (a defeat sets nothing): a tier stay that contains it is
    /// a completed run, see <see cref="Services.CollectionListener.IsCompletedKuudraRun"/>.
    /// </summary>
    [Key(52)]
    public DateTime LastKuudraRunCompletedAt { get; set; }
    /// <summary>
    /// Key ("dungeon:M7", "kuudra:T5") of the last run stay that ended without a completion signal, kept for
    /// <see cref="Services.RunLengthCredit.LateCompletionWindow"/> because the completion line can arrive just after the zone changed.
    /// </summary>
    [Key(53)]
    public string? UnrecordedRunKey { get; set; }
    /// <summary>Length in seconds of the stay behind <see cref="UnrecordedRunKey"/>.</summary>
    [Key(54)]
    public double UnrecordedRunSeconds { get; set; }
    /// <summary>When the stay behind <see cref="UnrecordedRunKey"/> ended (the zone change).</summary>
    [Key(55)]
    public DateTime UnrecordedRunEndedAt { get; set; }
    /// <summary>Item tag of the last bazaar product page seen ("Buy Instantly" + "Create Buy Order"), see <see cref="Tasks.PurchaseDiscount"/>.</summary>
    [Key(56)]
    public string? BazaarProductTag { get; set; }
    /// <summary>When <see cref="BazaarProductTag"/>'s page was last seen.</summary>
    [Key(57)]
    public DateTime BazaarProductSeenAt { get; set; }
    /// <summary>Items of <see cref="BazaarProductTag"/> kept out of the drops by the page guard that no bazaar chat line explained yet.</summary>
    [Key(58)]
    public int BazaarGuardSkipped { get; set; }
    /// <summary>Bazaar purchases from chat not yet seen as an inventory increase (tag -> amount), see <see cref="Tasks.PurchaseDiscount"/>.</summary>
    [Key(59)]
    public Dictionary<string, int> PendingPurchaseDiscounts { get; set; } = new();
    /// <summary>When <see cref="PendingPurchaseDiscounts"/> was last added to; the whole set expires together.</summary>
    [Key(60)]
    public DateTime PendingPurchaseDiscountAt { get; set; }
    /// <summary>
    /// An inventory upload arrived while the player was in the Critter Safari. The game shows another (or an empty)
    /// inventory there and the real one returns on exit, so the first upload after leaving is a swap, not loot.
    /// </summary>
    [Key(61)]
    public bool SafariInventorySeen { get; set; }
    /// <summary>
    /// The player is on the Hypixel alpha network (scoreboard footer "alpha.hypixel.net"), where Featured Update
    /// Items are created for free: nothing done there may count as profit. Set from every scoreboard that shows
    /// either footer, unchanged by scoreboards showing neither.
    /// </summary>
    [Key(62)]
    public bool OnAlphaNetwork { get; set; }
    /// <summary>When a scoreboard last showed the alpha footer.</summary>
    [Key(63)]
    public DateTime OnAlphaNetworkSeenAt { get; set; }
    /// <summary>
    /// Player stats from the "Stats &amp; Equipment" menu (Mining Speed, Mining Spread, Combat Wisdom, ...), see
    /// <see cref="Services.PlayerStatsListener"/>. Per stat the highest value seen (stats depend on the held tool and
    /// temporary buffs), replaced once the stored value is older than 14 days.
    /// </summary>
    [Key(64)]
    public Dictionary<string, double> PlayerStats { get; set; } = new();
    /// <summary>When the stats menu was last read.</summary>
    [Key(65)]
    public DateTime PlayerStatsAt { get; set; }
    /// <summary>
    /// When each stat of <see cref="PlayerStats"/> was last raised or replaced. Per stat on purpose: a single timestamp
    /// refreshed on every read would keep a stale buffed peak alive forever as long as the menu is opened.
    /// </summary>
    [Key(66)]
    public Dictionary<string, DateTime> PlayerStatSetAt { get; set; } = new();
    /// <summary>
    /// Copper (the Garden currency, spent at SkyMart) the player currently has, parsed from the sidebar
    /// scoreboard. 0 when not yet known. Increases between scoreboards are booked as earned copper.
    /// </summary>
    [Key(67)]
    public long Copper { get; set; }
    /// <summary>
    /// When <see cref="Copper"/> was last read from the scoreboard. Copper is per profile and profile switches are not
    /// tracked, so a gain is only booked against a recent reading.
    /// </summary>
    [Key(68)]
    public DateTime CopperSeenAt { get; set; }
    /// <summary>
    /// SkyBlock profile the player is currently on, Guid.Empty while unknown (see <see cref="Services.ProfileSwitchListener"/>).
    /// Per profile data must be saved under this id, never under a guessed one.
    /// </summary>
    [Key(69)]
    public Guid CurrentProfileId { get; set; }
    /// <summary>Name (fruit) of the current profile, null while unknown.</summary>
    [Key(70)]
    public string? CurrentProfileName { get; set; }
    /// <summary>
    /// Worn armor/equipment, the inventory tools (the task's optimal one in the tool slot) and the active pet, reduced to rate relevant modifiers and lore stats (see
    /// <see cref="Services.GearSnapshotListener"/>). Null until gear was seen. Copied into each task session.
    /// </summary>
    [Key(71)]
    public GearSnapshot? CurrentGear { get; set; }
    /// <summary>
    /// Rate relevant stats of the last tab list that showed the Stats widget (see <see cref="Services.TabStatsListener"/>):
    /// the last values, not max-merged. A stat missing from the widget is absent, never 0.
    /// </summary>
    [Key(72)]
    public Dictionary<string, double>? LiveStats { get; set; }
    [Key(73)]
    public DateTime LiveStatsAt { get; set; }
    /// <summary>
    /// Stats without the gear, derived from the last "Stats &amp; Equipment" read outside dungeon and Kuudra instances (see
    /// <see cref="Services.Gear.GearBaseStats"/>). Only used for the profile it was read on. Keys 75-78 are unused.
    /// </summary>
    [Key(74)]
    public BaseStatsReading? BaseStats { get; set; }
    /// <summary>The pet named by the tab list's Pet widget (" [Lvl 100] Elephant"); its tier is only known when it matches a Pets menu entry.</summary>
    [Key(79)]
    public GearPet? LivePet { get; set; }
    /// <summary>Gemstone Powder last read from the tab list's Powders widget, the baseline for booking gains (0 = never seen).</summary>
    [Key(80)]
    public int GemstonePowder { get; set; }
    /// <summary>Glacite Powder last read from the tab list's Powders widget, the baseline for booking gains (0 = never seen).</summary>
    [Key(81)]
    public int GlacitePowder { get; set; }
    /// <summary>
    /// Profile name the powder baselines were read on. A reading on another profile resets all three baselines, so a
    /// profile switch is never booked as a powder gain.
    /// </summary>
    [Key(82)]
    public string? PowderProfile { get; set; }
    /// <summary>Message time of the last powder reading; gains over an older or unknown (default) baseline are not booked.</summary>
    [Key(83)]
    public DateTime PowderSeenAt { get; set; }
    /// <summary>
    /// The Crystal Nucleus run in progress and the last claim, see <see cref="Services.NucleusRunTracker"/>. Null until
    /// the first nucleus chat line.
    /// </summary>
    [Key(84)]
    public NucleusRunState? NucleusRun { get; set; }
    /// <summary>
    /// Sack ledger: item tag to the count the "[Sacks]" chat notifications added minus removed since tracking began on
    /// <see cref="SackProfileId"/>. There is no baseline (the sacks' content is not readable), so this is a LOWER BOUND
    /// of what the sacks hold: floored at 0, never above the real count unless a notification was missed in the other direction.
    /// </summary>
    [Key(85)]
    public Dictionary<string, long> SackCounts { get; set; } = new();
    /// <summary>Profile the <see cref="SackCounts"/> belong to; a different current profile starts a new ledger.</summary>
    [Key(86)]
    public Guid SackProfileId { get; set; }
    /// <summary>
    /// Hashes of the sack notifications applied within the redelivery window (a few, newest last), to drop a redelivered
    /// batch: one batch can hold several notifications ("Added items:" and "Removed items:").
    /// </summary>
    [Key(87)]
    public List<SackMessageMark> RecentSackMessages { get; set; } = new();
    /// <summary>Message time of the newest applied sack notification.</summary>
    [Key(88)]
    public DateTime LastSackMessageAt { get; set; }
    /// <summary>
    /// Per profile id, when a placed minion menu was last seen (see <see cref="Services.PlacedMinionListener"/>). Tells the advisor
    /// whether minions are known without reading the placed_minions table on every evaluation.
    /// </summary>
    [Key(89)]
    public Dictionary<Guid, DateTime> MinionsSeenAt { get; set; } = new();
    /// <summary>Per profile id, the "Minions: placed/max" tab widget reading (see <see cref="Services.MinionCountTab"/>).</summary>
    [Key(90)]
    public Dictionary<Guid, MinionCountReading> MinionCounts { get; set; } = new();
    /// <summary>Per profile id, what the "Manage Auctions" menu showed (see <see cref="Services.ManageAuctionsParser"/>).</summary>
    [Key(95)]
    public Dictionary<Guid, AuctionSlotsReading> AuctionSlots { get; set; } = new();
    /// <summary>
    /// The account's Bazaar order limit (14, 21 or 28) read from the Community Shop. Null while unknown. Key 96 stays reserved.
    /// </summary>
    [Key(97)]
    public int? ObservedBazaarOrderLimit { get; set; }
    /// <summary>Per profile id, what "The Forge" menu showed: usable and locked slots and their state (see <see cref="Bazaar.ForgeMenuParser"/>).</summary>
    [Key(100)]
    public Dictionary<Guid, ForgeSlotsReading> ForgeSlots { get; set; } = new();
    /// <summary>Per profile id, the Heart of the Mountain tier the menu showed (see <see cref="Tasks.HotmTiers"/>).</summary>
    [Key(101)]
    public Dictionary<Guid, HotmTierReading> HotmTiers { get; set; } = new();
    /// <summary>Per profile id, the minion scan pass in progress or last finished (see <see cref="Services.MinionScans"/>).</summary>
    [Key(104)]
    public Dictionary<Guid, MinionScanPass> MinionScans { get; set; } = new();
    /// <summary>Per profile id, what the bank menus showed (see <see cref="Services.BankParser"/>). Key 99 is reserved for a later bank field.</summary>
    [Key(98)]
    public Dictionary<Guid, BankReading> Bank { get; set; } = new();
    /// <summary>
    /// Per profile id, the Garden visitor offers the visitor menus showed and the Visitor's Logbook countdown (see
    /// <see cref="Services.VisitorParser"/>). Key 103 may be taken by WP8c.
    /// </summary>
    [Key(102)]
    public Dictionary<Guid, VisitorsReading> Visitors { get; set; } = new();
    /// <summary>
    /// Per profile id, what the Greenhouse menus showed (see <see cref="Services.GreenhouseParser"/>); an entry exists only after a
    /// Greenhouse signal. Key 110 is reserved for a later Greenhouse field.
    /// </summary>
    [Key(109)]
    public Dictionary<Guid, GreenhouseReading> Greenhouse { get; set; } = new();
    /// <summary>The slayer quest waiting to be charged (see <see cref="Services.SlayerQuestListener"/>), null before any quest line.</summary>
    [Key(113)]
    public SlayerQuestState? SlayerQuest { get; set; }
    /// <summary>
    /// When a coin source other than kills was last seen in a mob grind zone (see <see cref="Services.KillCoinTracker"/>); purse
    /// gains shortly after it are no kill coins. Key 114: 110 is reserved, 111 to 113 may be taken by parallel batch 4 work.
    /// </summary>
    [Key(114)]
    public DateTime LastCoinSourceAt { get; set; }
    /// <summary>The order limit granted by a Bazaar Flipper upgrade underway for this account, until its completion is seen.</summary>
    [Key(115)]
    public int? BazaarOrderLimitPending { get; set; }
    /// <summary>
    /// The last <see cref="CurrentGear"/> that was mining gear (see <see cref="Tasks.GatheringGearRates.Remember"/>), on the current
    /// profile; null until seen.
    /// </summary>
    [Key(116)]
    [System.Text.Json.Serialization.JsonIgnore]
    public GearSnapshot? MiningGear { get; set; }
    /// <summary>
    /// The mining, farming, foraging and fishing armor stored in the "Armor Sets" menu (the wardrobe) of the current profile per menu page, each set with only
    /// its armor and when it was seen (see <see cref="Tasks.GatheringGearRates.RememberSets"/>).
    /// </summary>
    [Key(117)]
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<int, List<GearSnapshot>>? GatheringArmorSets { get; set; }
    /// <summary>Like <see cref="MiningGear"/> for farming, foraging and fishing: the last worn gear per kind and tool group ("farming/Wheat Farming").</summary>
    [Key(118)]
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<string, GearSnapshot>? GatheringGear { get; set; }
}

/// <summary>
/// "The Forge" menu of one profile. Locked slots ("Requires Heart of the Mountain Tier 5") are not in
/// <see cref="Items"/>, so <see cref="Items"/> holds exactly the slots the player can use, running or empty.
/// </summary>
[MessagePackObject]
public class ForgeSlotsReading
{
    public ForgeSlotsReading() { }
    public ForgeSlotsReading(ForgeSlotsReading other)
    {
        SeenAt = other.SeenAt;
        Locked = other.Locked;
        NextLockedTier = other.NextLockedTier;
        Items = other.Items?.Select(i => new ForgeItem { ItemName = i.ItemName, ForgeEnd = i.ForgeEnd, Tag = i.Tag }).ToList() ?? [];
    }

    /// <summary>When the menu was read (the message time).</summary>
    [Key(0)]
    public DateTime SeenAt { get; set; }
    /// <summary>The usable slots: a craft running or finished (tag set) or empty (tag null).</summary>
    [Key(1)]
    public List<ForgeItem> Items { get; set; } = [];
    /// <summary>Slots shown as locked behind a Heart of the Mountain tier.</summary>
    [Key(2)]
    public int Locked { get; set; }
    /// <summary>The lowest Heart of the Mountain tier a locked slot asks for, 0 when none is locked.</summary>
    [Key(3)]
    public int NextLockedTier { get; set; }
}

/// <summary>The Heart of the Mountain tier of one profile as the menu showed it.</summary>
[MessagePackObject]
public class HotmTierReading
{
    public HotmTierReading() { }
    public HotmTierReading(HotmTierReading other)
    {
        Tier = other.Tier;
        Exact = other.Exact;
        SeenAt = other.SeenAt;
    }

    /// <summary>The highest unlocked tier seen.</summary>
    [Key(0)]
    public int Tier { get; set; }
    /// <summary>True when a locked tier was visible above it, so this is the real tier; false when the menu was scrolled and it is only a lower bound.</summary>
    [Key(1)]
    public bool Exact { get; set; }
    [Key(2)]
    public DateTime SeenAt { get; set; }
}


/// <summary>
/// The Greenhouse of one profile as the menus showed it. The grid itself (what grows where) is world state and never
/// reaches the state, only the "Crop Diagnostics" and "All Mutations" menus do.
/// </summary>
[MessagePackObject]
public class GreenhouseReading
{
    public GreenhouseReading() { }
    public GreenhouseReading(GreenhouseReading other)
    {
        SeenAt = other.SeenAt;
        KnownMutations = other.KnownMutations == null ? new() : new List<string>(other.KnownMutations);
        MutationsSeenAt = other.MutationsSeenAt;
        CycleSeconds = other.CycleSeconds;
        CycleSeenAt = other.CycleSeenAt;
    }

    /// <summary>When a menu proving the Greenhouse was last seen.</summary>
    [Key(0)]
    public DateTime SeenAt { get; set; }
    /// <summary>Tags of the mutations the "All Mutations" menu marked DISCOVERED or ANALYZED; only ever grows (the menu has two pages).</summary>
    [Key(1)]
    public List<string> KnownMutations { get; set; } = new();
    /// <summary>When an "All Mutations" page was last read; default when never, then <see cref="KnownMutations"/> is unknown, not empty.</summary>
    [Key(2)]
    public DateTime MutationsSeenAt { get; set; }
    /// <summary>The growth cycle (seconds per growth stage) derived from a "Crop Diagnostics" view; null when never read.</summary>
    [Key(3)]
    public double? CycleSeconds { get; set; }
    [Key(4)]
    public DateTime CycleSeenAt { get; set; }
}

/// <summary>The bank of one profile: the personal and the co-op account as the "Bank" menus showed them.</summary>
[MessagePackObject]
public class BankReading
{
    public BankReading() { }
    public BankReading(BankReading other)
    {
        Personal = other.Personal == null ? null : new BankAccountReading(other.Personal);
        CoOp = other.CoOp == null ? null : new BankAccountReading(other.CoOp);
        Tier = other.Tier;
        TierSeenAt = other.TierSeenAt;
    }

    /// <summary>The personal account; null until one of its menus was read.</summary>
    [Key(0)]
    public BankAccountReading? Personal { get; set; }
    /// <summary>
    /// The co-op account, shared with the co-op members; null until one of its menus was read. A solo player has no
    /// such menu: the only account is stored as <see cref="Personal"/> (with an interest share of 100%).
    /// </summary>
    [Key(1)]
    public BankAccountReading? CoOp { get; set; }
    /// <summary>Account tier name ("Starter", "Premier"), as the bank menus print it; null when never shown.</summary>
    [Key(2)]
    public string? Tier { get; set; }
    /// <summary>When <see cref="Tier"/> was read; an older menu view does not replace it.</summary>
    [Key(3)]
    public DateTime TierSeenAt { get; set; }
}

/// <summary>One bank account. Unknown values are null, never 0.</summary>
[MessagePackObject]
public class BankAccountReading
{
    public BankAccountReading() { }
    public BankAccountReading(BankAccountReading other)
    {
        Balance = other.Balance;
        BalanceSeenAt = other.BalanceSeenAt;
        Limit = other.Limit;
        NextInterestAt = other.NextInterestAt;
        LastInterest = other.LastInterest;
        Tranches = other.Tranches?.Select(t => new BankTranche { UpTo = t.UpTo, Rate = t.Rate }).ToList();
        InterestSeenAt = other.InterestSeenAt;
        InterestShare = other.InterestShare;
        DepositViewAt = other.DepositViewAt;
        ShareSeenAt = other.ShareSeenAt;
    }

    /// <summary>Coins in the account.</summary>
    [Key(0)]
    public double? Balance { get; set; }
    /// <summary>When <see cref="Balance"/> was read (the mod's request time).</summary>
    [Key(1)]
    public DateTime BalanceSeenAt { get; set; }
    /// <summary>The most coins the account holds ("Balance limit").</summary>
    [Key(2)]
    public double? Limit { get; set; }
    /// <summary>
    /// When the next interest is paid: the read time plus the "Interest in" countdown. The countdown is rounded down
    /// to its biggest unit ("11h"), so the real payout is at or up to one unit after it.
    /// </summary>
    [Key(3)]
    public DateTime? NextInterestAt { get; set; }
    /// <summary>The coins of the last interest payout.</summary>
    [Key(4)]
    public double? LastInterest { get; set; }
    /// <summary>The interest tranches of the player with their effective rates (the account bonus included), ascending.</summary>
    [Key(5)]
    public List<BankTranche>? Tranches { get; set; }
    /// <summary>When the interest fields (<see cref="NextInterestAt"/>, <see cref="Tranches"/>, <see cref="LastInterest"/>) were read.</summary>
    [Key(6)]
    public DateTime InterestSeenAt { get; set; }
    /// <summary>
    /// The part of the tranche interest this account earns: 0.2 for the personal account of a co-op member ("you will
    /// only earn 20% of it on your personal account"), 1 for the co-op account and the only account of a solo player;
    /// null when unknown (taken as 1).
    /// </summary>
    [Key(7)]
    public double? InterestShare { get; set; }
    /// <summary>
    /// When the deposit menu of this account was last opened. A deposit made there is not visible until an account menu
    /// is read again, so while this is not older than <see cref="BalanceSeenAt"/> the balance may be out of date.
    /// </summary>
    [Key(8)]
    public DateTime DepositViewAt { get; set; }
    /// <summary>When the "Bank" menu last stated <see cref="InterestShare"/>; an account view that is older does not replace it.</summary>
    [Key(9)]
    public DateTime ShareSeenAt { get; set; }
}

/// <summary>One interest tranche: the coins up to <see cref="UpTo"/> that are not in a lower tranche yield <see cref="Rate"/>.</summary>
[MessagePackObject]
public class BankTranche
{
    /// <summary>Balance this tranche ends at.</summary>
    [Key(0)]
    public double UpTo { get; set; }
    /// <summary>Interest of one payout as a fraction (0.0232 for 2.32%), the player's bonus included.</summary>
    [Key(1)]
    public double Rate { get; set; }
}

/// <summary>The own auctions of one "Manage Auctions" view: running ones, and ended ones still waiting to be claimed.</summary>
[MessagePackObject]
public class AuctionSlotsReading
{
    public AuctionSlotsReading() { }
    public AuctionSlotsReading(AuctionSlotsReading other)
    {
        Active = other.Active;
        Sold = other.Sold;
        Expired = other.Expired;
        Ended = other.Ended;
        Others = other.Others;
        SeenAt = other.SeenAt;
    }

    /// <summary>Auctions still running.</summary>
    [Key(0)]
    public int Active { get; set; }
    /// <summary>Ended with a buyer, coins not claimed yet.</summary>
    [Key(1)]
    public int Sold { get; set; }
    /// <summary>Ended with the status "Expired" (no buyer), item not taken back yet.</summary>
    [Key(2)]
    public int Expired { get; set; }
    [Key(3)]
    public DateTime SeenAt { get; set; }
    /// <summary>Ended, but the lore shows neither a buyer or bid nor an expiry, so it is unknown whether coins or the item wait.</summary>
    [Key(4)]
    public int Ended { get; set; }

    /// <summary>Auctions of other sellers in the view (co-op members). Counted as slots in use (the limit may be shared), never as something to claim.</summary>
    [Key(5)]
    public int Others { get; set; }

    /// <summary>Auctions that still hold a slot: running ones, ended ones not claimed yet and those of other sellers.</summary>
    [IgnoreMember]
    public int InUse => Active + Sold + Expired + Ended + Others;
    /// <summary>Ended auctions waiting to be claimed.</summary>
    [IgnoreMember]
    public int Waiting => Sold + Expired + Ended;
}

/// <summary>
/// One pass of opening the minions: which minion keys were opened since it started. Tells the advisor "n of m opened"
/// without reading the placed_minions table.
/// </summary>
[MessagePackObject]
public class MinionScanPass
{
    public MinionScanPass() { }

    public MinionScanPass(MinionScanPass other)
    {
        StartedAt = other.StartedAt;
        LastOpenedAt = other.LastOpenedAt;
        Refresh = other.Refresh;
        Finished = other.Finished;
        PreviousSeenAt = other.PreviousSeenAt;
        Keys = other.Keys == null ? new() : new List<string>(other.Keys);
    }

    [Key(0)]
    public DateTime StartedAt { get; set; }
    [Key(1)]
    public DateTime LastOpenedAt { get; set; }
    /// <summary>The pass started because rows were older than 7 days (the first scan of a profile is not a refresh).</summary>
    [Key(2)]
    public bool Refresh { get; set; }
    /// <summary>Every placed minion was opened; the pass is never shown again.</summary>
    [Key(3)]
    public bool Finished { get; set; }
    /// <summary>The profile's last menu time before the pass started; rows seen long before it are ghosts of earlier placements. Null on a first scan.</summary>
    [Key(5)]
    public DateTime? PreviousSeenAt { get; set; }
    /// <summary>Distinct row keys (<c>x,y,z</c> or <c>sig:...</c>) of the minions opened in this pass.</summary>
    [Key(4)]
    public List<string> Keys { get; set; } = new();
}

/// <summary>Placed and unlocked minion slots as the tab list showed them at <see cref="SeenAt"/>.</summary>
[MessagePackObject]
public class MinionCountReading
{
    [Key(0)]
    public int Placed { get; set; }
    [Key(1)]
    public int Max { get; set; }
    [Key(2)]
    public DateTime SeenAt { get; set; }
}

/// <summary>
/// Crystal Nucleus run bookkeeping from chat (see <see cref="Services.NucleusRunTracker"/>): a run starts with the first
/// crystal found after the previous claim and ends with the loot bundle claim.
/// </summary>
[MessagePackObject]
public class NucleusRunState
{
    /// <summary>Message time of the first crystal found of the running run, default while no run is known.</summary>
    [Key(0)] public DateTime Start { get; set; }
    /// <summary>Profile name the run was started on, null when it was unknown.</summary>
    [Key(1)] public string? Profile { get; set; }
    /// <summary>Last crystal found or placed of the running run, for the gap reset.</summary>
    [Key(2)] public DateTime LastEvidenceAt { get; set; }
    /// <summary>Crystals found so far according to the last "CRYSTAL FOUND (n/5)" line.</summary>
    [Key(3)] public int CrystalsFound { get; set; }
    /// <summary>Message time of the last loot bundle claim, default when none was seen.</summary>
    [Key(4)] public DateTime ClaimAt { get; set; }
    /// <summary>Start of the run the last claim completed, default when the claim had no known start.</summary>
    [Key(5)] public DateTime ClaimedRunStart { get; set; }
    /// <summary>
    /// Crystal Hollows task sessions flushed during the run and not folded yet (see <see cref="Tasks.NucleusRunRouter"/>):
    /// merged into the run's Crystal Nucleus period on the claim, folded as their own tasks when the run is abandoned.
    /// Persisted with the rest of the state, capped by <see cref="Tasks.NucleusRunRouter.MaxHeldSessions"/>.
    /// </summary>
    [Key(6)] public List<TaskSession>? Held { get; set; }
    /// <summary>A claim was seen and its run is not closed yet: the bundle loot arrives with the next inventory change.</summary>
    [Key(7)] public bool ClaimPending { get; set; }
    /// <summary>
    /// Processing time of the last claim. Location fragments are stamped with the processing time, the claim's
    /// <see cref="ClaimAt"/> with the message time; Kafka lag between the two would close the run before its bundle loot.
    /// </summary>
    [Key(8)] public DateTime ClaimProcessedAt { get; set; }
    /// <summary>A fragment after the claim brought loot at the nucleus: the bundle is in, the next fragment closes the run.</summary>
    [Key(9)] public bool BundleSeen { get; set; }
    /// <summary>Claims waiting for the close, usually 1 (see NucleusRunTracker.AddPendingClaim).</summary>
    [Key(10)] public int PendingClaims { get; set; }

    public NucleusRunState() { }
    public NucleusRunState(NucleusRunState other)
    {
        Start = other.Start;
        Profile = other.Profile;
        LastEvidenceAt = other.LastEvidenceAt;
        CrystalsFound = other.CrystalsFound;
        ClaimAt = other.ClaimAt;
        ClaimedRunStart = other.ClaimedRunStart;
        Held = other.Held?.ConvertAll(h => new TaskSession(h));
        ClaimPending = other.ClaimPending;
        ClaimProcessedAt = other.ClaimProcessedAt;
        BundleSeen = other.BundleSeen;
        PendingClaims = other.PendingClaims;
    }
}

/// <summary>
/// A dungeon reward chest GUI with a non-zero coin cost, seen but not yet confirmed bought - see
/// <see cref="Services.DungeonRewardListener"/>.
/// </summary>
[MessagePackObject]
public class PendingDungeonChestCharge
{
    [Key(0)] public string? ChestType { get; set; }
    [Key(1)] public long CostCoins { get; set; }
    [Key(2)] public long PurseAtOpen { get; set; }
    [Key(3)] public DateTime SeenAt { get; set; }
    /// <summary>The floor (e.g. "F7") the chest belongs to, for the charge log line.</summary>
    [Key(4)] public string? Floor { get; set; }
    /// <summary>
    /// Essence in the chest's Contents (ESSENCE_WITHER=54, ...), credited when the charge is confirmed.
    /// Nullable/optional so states persisted before this field existed still deserialize.
    /// </summary>
    [Key(5)] public Dictionary<string, int>? Essences { get; set; }
    /// <summary>
    /// Highest purse drop that still confirms the charge, 0 for exactly <see cref="CostCoins"/> or more (dungeon chests).
    /// A Kuudra paid chest's key costs between its full reputation price and its listed price; the drop is booked.
    /// </summary>
    [Key(6)] public long MaxCostCoins { get; set; }
    /// <summary>Bazaar and auction purchase coins in the collected items when the chest was viewed, see <see cref="MaxCostCoins"/>.</summary>
    [Key(7)] public long PurchasesAtOpen { get; set; }
    /// <summary>The Kuudra key a paid chest asks for (KUUDRA_INFERNAL_TIER_KEY ...), null for any other chest.</summary>
    [Key(8)] public string? KuudraKeyTag { get; set; }
    /// <summary>Collected count of <see cref="KuudraKeyTag"/> when the chest was viewed: a drop since means the key came from the inventory.</summary>
    [Key(9)] public int KuudraKeysAtOpen { get; set; }
}

/// <summary>
/// A contiguous run of activity attributed to a single task, accumulated across
/// location changes. Lives on <see cref="ExtractedInfo"/> so it survives across
/// state updates (single writer per player via Kafka partitioning).
/// </summary>
[MessagePackObject]
public class TaskSession
{
    /// <summary>Task the accumulated window currently classifies to, null while still ambiguous.</summary>
    [Key(0)] public string? DetectedTask { get; set; }
    /// <summary>Start of the session (start of its first fragment).</summary>
    [Key(1)] public DateTime StartTime { get; set; }
    /// <summary>Last time items were actually collected, used for idle/AFK finalization.</summary>
    [Key(2)] public DateTime LastItemTime { get; set; }
    [Key(3)] public string? Server { get; set; }
    /// <summary>Most recent location the session collected in.</summary>
    [Key(4)] public string? Location { get; set; }
    /// <summary>Items accumulated across every location the session spanned.</summary>
    [Key(5)] public Dictionary<string, int> Items { get; set; } = new();
    /// <summary>Seconds of item-collecting fragments per canonical zone, for the "best spot" aggregate.</summary>
    [Key(6)] public Dictionary<string, double> ZoneSeconds { get; set; } = new();
    /// <summary>Coin value (costs negative) of the items collected per canonical zone.</summary>
    [Key(7)] public Dictionary<string, double> ZoneValue { get; set; } = new();
    /// <summary>
    /// <see cref="ExtractedInfo.CurrentGear"/> when the session started, filled in and refreshed while nothing known
    /// changes (see <see cref="Services.Gear.GearSessionTracker"/>).
    /// </summary>
    [Key(8)] public GearSnapshot? Gear { get; set; }
    /// <summary><see cref="Services.Gear.GearFingerprint.Of"/> of <see cref="Gear"/>.</summary>
    [Key(9)] public string? GearFingerprint { get; set; }
    /// <summary>A known piece, the pet or the tool changed mid session: the session is excluded from gear observations.</summary>
    [Key(10)] public bool GearChanged { get; set; }
    /// <summary>Sum per stat of the tab Stats widget samples during the session (fallback when no base stats exist).</summary>
    [Key(11)] public Dictionary<string, double> StatSums { get; set; } = new();
    /// <summary>Number of samples per stat in <see cref="StatSums"/> (a stat missing from a sample is not counted).</summary>
    [Key(12)] public Dictionary<string, int> StatSamples { get; set; } = new();
    [Key(13)] public DateTime LastStatSampleAt { get; set; }
    /// <summary>
    /// The session start the gear is tracked from: parts read before it are provisional (they may predate a wardrobe
    /// swap) and are replaced by a newer reading without counting as a change, see <see cref="Services.Gear.GearSessionTracker"/>.
    /// </summary>
    [Key(14)] public DateTime GearSince { get; set; }

    public TaskSession() { }
    public TaskSession(TaskSession other)
    {
        DetectedTask = other.DetectedTask;
        StartTime = other.StartTime;
        LastItemTime = other.LastItemTime;
        Server = other.Server;
        Location = other.Location;
        Items = other.Items == null ? new() : new(other.Items);
        ZoneSeconds = other.ZoneSeconds == null ? new() : new(other.ZoneSeconds);
        ZoneValue = other.ZoneValue == null ? new() : new(other.ZoneValue);
        Gear = other.Gear == null ? null : new GearSnapshot(other.Gear);
        GearFingerprint = other.GearFingerprint;
        GearChanged = other.GearChanged;
        StatSums = other.StatSums == null ? new() : new(other.StatSums);
        StatSamples = other.StatSamples == null ? new() : new(other.StatSamples);
        LastStatSampleAt = other.LastStatSampleAt;
        GearSince = other.GearSince;
    }
}

[MessagePackObject]
public class Composter
{
    [Key(0)]
    public DateTime NextCompostAt;
    [Key(1)]
    public int FuelStored;
    [Key(2)]
    public int MatterStored;
    [Key(3)]
    public int LastCompostToClaim;
    /// <summary>
    /// From Composter Upgrades
    /// </summary>
    [Key(4)]
    public int SpeedPercentIncrease;
    [Key(5)]
    public int MultiDropChance;
    [Key(6)]
    public int FuelCap;
    [Key(7)]
    public int MatterCap;
    [Key(8)]
    public int CostReductionPercent;
    /// <summary>When the "Composter" menu was last read (amounts, caps, compost waiting); default while it never was.</summary>
    [Key(9)]
    public DateTime SeenAt;
    /// <summary>When the "Composter Upgrades" menu was last read; default while it never was.</summary>
    [Key(10)]
    public DateTime UpgradesSeenAt;
    /// <summary>Organic matter one compost takes, as the Crop Meter lore says (base 4,000 less the cost reduction); 0 when unknown.</summary>
    [Key(11)]
    public int MatterPerCompost;
    /// <summary>Fuel one compost takes, as the Fuel Meter lore says (base 2,000 less the cost reduction); 0 when unknown.</summary>
    [Key(12)]
    public int FuelPerCompost;

    /// <summary>A copy to parse a menu into, so an unreadable one leaves this instance untouched.</summary>
    public Composter Copy() => (Composter)MemberwiseClone();
}

[MessagePackObject]
public class ActivePet
{
    [Key(0)]
    public string? Name { get; set; }
    [Key(1)]
    public string? ColorCode { get; set; }
    [Key(2)]
    public double? ProgressPercent { get; set; }
    [Key(3)]
    public int? TargetLevel { get; set; }
    [Key(4)]
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

    public ActivePet()
    {
    }

    public ActivePet(ActivePet other)
    {
        Name = other.Name;
        ColorCode = other.ColorCode;
        ProgressPercent = other.ProgressPercent;
        TargetLevel = other.TargetLevel;
        LastUpdated = other.LastUpdated;
    }
}

[MessagePackObject]
public class KatStatus
{
    [Key(0)]
    public bool IsKatActive;
    [Key(1)]
    public DateTime KatEnd;
    [Key(2)]
    public string ItemName = string.Empty;
}

[MessagePackObject]
public class ForgeItem
{
    [Key(0)]
    public string ItemName = string.Empty;
    [Key(1)]
    public DateTime ForgeEnd;
    [Key(2)]
    public string Tag = string.Empty;
}

/// <summary>One applied sack notification: a stable hash of its text and its message time.</summary>
[MessagePackObject]
public class SackMessageMark
{
    [Key(0)]
    public long Hash { get; set; }
    [Key(1)]
    public DateTime At { get; set; }
}

/// <summary>The Garden visitors of one profile: the offers opened since they were last read and the logbook's countdown.</summary>
[MessagePackObject]
public class VisitorsReading
{
    public VisitorsReading() { }
    public VisitorsReading(VisitorsReading other)
    {
        Offers = other.Offers?.Select(o => new VisitorOffer(o)).ToList() ?? [];
        LogbookSeenAt = other.LogbookSeenAt;
        NextVisitorAt = other.NextVisitorAt;
        VisitorIntervalSeconds = other.VisitorIntervalSeconds;
        HandInCredits = other.HandInCredits == null ? new() : new Dictionary<string, int>(other.HandInCredits);
        HandInAt = other.HandInAt;
        HandInViewPending = other.HandInViewPending;
        HandInInventory = other.HandInInventory == null ? new() : new Dictionary<string, int>(other.HandInInventory);
    }

    /// <summary>One entry per visitor name, the latest view of its offer menu. Entries expire, see <see cref="Services.VisitorParser.OfferLifetime"/>.</summary>
    [Key(0)]
    public List<VisitorOffer> Offers { get; set; } = [];
    /// <summary>When the Visitor's Logbook was read; default when never.</summary>
    [Key(1)]
    public DateTime LogbookSeenAt { get; set; }
    /// <summary>When the next visitor arrives according to the logbook ("Next Visitor: 2m 59s" counted from the view); null when it showed none. An upper bound: harvesting crops shortens the wait.</summary>
    [Key(2)]
    public DateTime? NextVisitorAt { get; set; }
    /// <summary>"New Visitors come every 8m 11s", in seconds; null when unknown.</summary>
    [Key(3)]
    public int? VisitorIntervalSeconds { get; set; }
    /// <summary>
    /// Item counts an accepted offer already charged that are expected to leave the sacks (see <see cref="Services.VisitorHandIn"/>):
    /// the sack decrease of the same hand-in that arrives later takes these off instead of being booked a second time. Without
    /// a menu view they also cover the inventory part.
    /// </summary>
    [Key(4)]
    public Dictionary<string, int> HandInCredits { get; set; } = new();
    /// <summary>When the last offer was accepted, for the sack line window of <see cref="HandInCredits"/>.</summary>
    [Key(5)]
    public DateTime HandInAt { get; set; }
    /// <summary>True until the first inventory view after the acceptance was diffed: that diff is the hand-in from the inventory.</summary>
    [Key(6)]
    public bool HandInViewPending { get; set; }
    /// <summary>
    /// The inventory part of the pending hand-in per tag (what the visitor's menu view held, at most the requested count). It
    /// was charged already, so the next view's diff adds it back (see <see cref="Services.VisitorHandIn.InventoryPart"/>).
    /// </summary>
    [Key(7)]
    public Dictionary<string, int> HandInInventory { get; set; } = new();
}

/// <summary>One visitor's "Accept Offer" as its menu showed it.</summary>
[MessagePackObject]
public class VisitorOffer
{
    public VisitorOffer() { }
    public VisitorOffer(VisitorOffer other)
    {
        Name = other.Name;
        Rarity = other.Rarity;
        SeenAt = other.SeenAt;
        CanAccept = other.CanAccept;
        Required = other.Required?.Select(i => new VisitorItemAmount(i)).ToList() ?? [];
        RewardItems = other.RewardItems?.Select(i => new VisitorItemAmount(i)).ToList() ?? [];
        Copper = other.Copper;
        Bits = other.Bits;
    }

    /// <summary>The menu title: the visitor's name.</summary>
    [Key(0)]
    public string Name { get; set; } = "";
    /// <summary>"UNCOMMON", "RARE", ... from the visitor's head item; null when not shown.</summary>
    [Key(1)]
    public string? Rarity { get; set; }
    [Key(2)]
    public DateTime SeenAt { get; set; }
    /// <summary>True when the menu said "Click to give!", false for "Missing items to accept!", null when neither line was there.</summary>
    [Key(3)]
    public bool? CanAccept { get; set; }
    /// <summary>The "Items Required" lines, empty when the visitor asks for nothing.</summary>
    [Key(4)]
    public List<VisitorItemAmount> Required { get; set; } = [];
    /// <summary>The item rewards (Dung, Fine Flour x3, ...), without copper, bits and experience.</summary>
    [Key(5)]
    public List<VisitorItemAmount> RewardItems { get; set; } = [];
    /// <summary>Copper reward, 0 when the offer pays none.</summary>
    [Key(6)]
    public int Copper { get; set; }
    /// <summary>Bits reward, 0 when none. Not valued in coins.</summary>
    [Key(7)]
    public int Bits { get; set; }
}

/// <summary>An item as the visitor menu names it ("Enchanted Sugar Cane x2"), with its count.</summary>
[MessagePackObject]
public class VisitorItemAmount
{
    public VisitorItemAmount() { }
    public VisitorItemAmount(VisitorItemAmount other)
    {
        Name = other.Name;
        Count = other.Count;
    }

    [Key(0)]
    public string Name { get; set; } = "";
    [Key(1)]
    public int Count { get; set; } = 1;
}

[MessagePackObject]
public class PlayerElectionVote
{
    [Key(0)]
    public string VotedFor { get; set; } = string.Empty;
    [Key(1)]
    public int VoteCount { get; set; }
}
#nullable restore