using System;
using MessagePack;

namespace Coflnet.Sky.PlayerState.Models;

/// <summary>
/// A started slayer quest waiting for its tier, and the last sidebar quest seen (see <see cref="Services.SlayerQuestListener"/>).
/// Slayers are the keys of <see cref="Tasks.SlayerRequirements"/>.
/// </summary>
[MessagePackObject]
public class SlayerQuestState
{
    /// <summary>Message time of the last "SLAYER QUEST STARTED!" line not yet matched with its objective line.</summary>
    [Key(0)] public DateTime HeaderAt { get; set; }
    /// <summary>Slayer of the last objective line not yet matched with its header (the two can come in either order).</summary>
    [Key(6)] public string? ObjectiveSlayer { get; set; }
    /// <summary>Message time of <see cref="ObjectiveSlayer"/>.</summary>
    [Key(7)] public DateTime ObjectiveAt { get; set; }
    /// <summary>Slayer of the started quest that is not charged yet, null when none waits.</summary>
    [Key(1)] public string? PendingSlayer { get; set; }
    /// <summary>Message time of the objective line of <see cref="PendingSlayer"/>.</summary>
    [Key(2)] public DateTime PendingSince { get; set; }
    /// <summary>Slayer of the quest the last sidebar showed while its mobs were killed, null when the last sidebar showed none.</summary>
    [Key(3)] public string? BoardSlayer { get; set; }
    /// <summary>Tier of <see cref="BoardSlayer"/>.</summary>
    [Key(4)] public int BoardTier { get; set; }
    /// <summary>Message time of the sidebar behind <see cref="BoardSlayer"/>.</summary>
    [Key(5)] public DateTime BoardAt { get; set; }

    public SlayerQuestState() { }

    public SlayerQuestState(SlayerQuestState other)
    {
        HeaderAt = other.HeaderAt;
        ObjectiveSlayer = other.ObjectiveSlayer;
        ObjectiveAt = other.ObjectiveAt;
        PendingSlayer = other.PendingSlayer;
        PendingSince = other.PendingSince;
        BoardSlayer = other.BoardSlayer;
        BoardTier = other.BoardTier;
        BoardAt = other.BoardAt;
    }
}
