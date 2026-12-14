using System.Collections.Generic;
using MessagePack;

namespace Coflnet.Sky.PlayerState.Bazaar;

[MessagePackObject]
public class Offer
{
    [Key(0)]
    public bool IsSell { get; set; }
    [Key(1)]
    public string ItemTag { get; set; } = null!;
    [Key(2)]
    public string ItemName { get; set => field = NormalizeName(value); } = null!;
    [Key(3)]
    public long Amount { get; set; }
    [Key(4)]
    public double PricePerUnit { get; set; }
    [Key(5)]
    public DateTime Created { get; set; }
    [Key(7)]
    public long FilledAmount { get; set; }
    [Key(8)]
    public bool IsExpired { get; set; }
    [Key(9)]
    public long? ClaimedAmount { get; set; }
    // Withdrawals observed in lore that may still arrive in a later chat upload.
    [Key(10)]
    public long PendingObservedClaims { get; set; }
    [Key(11)]
    public DateTime? ClosedAt { get; set; }
    // A matched tab identifies the ledger even if the request overtook a profile switch.
    [Key(12), System.Text.Json.Serialization.JsonIgnore, Newtonsoft.Json.JsonIgnore]
    public bool ProfileConfirmed { get; set; }
    [Key(6)]
    public List<Fill> Customers { get; set; } = new();

    // Before 155a4b4 the BUY parser used the longer SELL prefix. Repair persisted names
    // on assignment so chat, menu keys and closed orders all use the same identity.
    private static readonly Dictionary<string, string> LegacyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["aleontologist I"] = "Paleontologist I",
    };

    static Offer()
    {
        // 0.26.1 renamed both books without changing their item IDs.
        for (var level = 1; level <= 10; level++)
        {
            var tier = Core.Roman.To(level);
            LegacyNames[$"ana Vampire {tier}"] = LegacyNames[$"Mana Vampire {tier}"] =
                LegacyNames[$"ampiric Vitality {tier}"] = $"Vampiric Vitality {tier}";
            LegacyNames[$"trong Mana {tier}"] = LegacyNames[$"Strong Mana {tier}"] =
                LegacyNames[$"trong Vitality {tier}"] = $"Strong Vitality {tier}";
        }
    }

    internal static string NormalizeName(string name)
        => name != null && LegacyNames.TryGetValue(name, out var fullName) ? fullName : name!;
}

[MessagePackObject]
public class Fill
{
    [Key(0)]
    public string PlayerName { get; set; } = null!;
    [Key(1)]
    public long Amount { get; set; }
    [Key(2)]
    public DateTime TimeStamp { get; set; }
}
