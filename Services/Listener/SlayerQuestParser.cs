using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Coflnet.Sky.PlayerState.Services;

/// <summary>
/// Reads a slayer quest from Hypixel's chat and sidebar. Slayers are named by the keys of
/// <see cref="Tasks.SlayerRequirements"/> ("zombie", "spider", "wolf", "enderman", "blaze", "vampire").
/// <list type="bullet">
/// <item>Chat at the quest start (one tick, the mod may send the two lines in either order):
/// "  SLAYER QUEST STARTED!" and "   » Slay 4,800 Combat XP worth of Zombies." The objective names the slayer by its mob.
/// Its Combat XP does not give the tier reliably: our own sidebar sample shows 4.8k for Revenant IV where the wiki says
/// 5,000, and community mods list different values again.</item>
/// <item>The sidebar while a quest runs: "Slayer Quest", "Revenant Horror IV" and "(56/4.8k) Combat XP" (sample in
/// SkyModCommands UploadScoreboardCommand), later "Slay the boss!" and "Boss slain!". The boss line gives the tier.</item>
/// </list>
/// </summary>
public static class SlayerQuestParser
{
    private static readonly Regex Formatting = new("§.", RegexOptions.Compiled);
    private static readonly Regex Header = new(@"^\s*SLAYER QUEST STARTED!\s*$", RegexOptions.Compiled);
    private static readonly Regex Objective = new(@"^\s*»\s*Slay [\d,]+ Combat XP worth of (\w+)", RegexOptions.Compiled);
    // "(56/4.8k) Combat XP" with mobs killed already; a fresh quest shows "(0/4.8k) Combat XP"
    private static readonly Regex Progress = new(@"\(\s*(?!0\s*/)[\d,.]+k?\s*/[^)]*\)\s*Combat XP", RegexOptions.Compiled);
    private static readonly Regex Boss = new(
        @"\b(Revenant Horror|Atoned Horror|Tarantula Broodfather|Sven Packmaster|Voidgloom Seraph|Inferno Demonlord|Riftstalker Bloodfiend) ([IV]+)\b",
        RegexOptions.Compiled);

    private static readonly Dictionary<string, string> SlayerOfMob = new()
    {
        ["Zombies"] = "zombie",
        ["Spiders"] = "spider",
        ["Wolves"] = "wolf",
        ["Endermen"] = "enderman",
        ["Blazes"] = "blaze",
        ["Vampires"] = "vampire",
    };

    private static readonly Dictionary<string, string> SlayerOfBoss = new()
    {
        ["Revenant Horror"] = "zombie",
        ["Atoned Horror"] = "zombie",
        ["Tarantula Broodfather"] = "spider",
        ["Sven Packmaster"] = "wolf",
        ["Voidgloom Seraph"] = "enderman",
        ["Inferno Demonlord"] = "blaze",
        ["Riftstalker Bloodfiend"] = "vampire",
    };

    private static readonly string[] Numerals = ["I", "II", "III", "IV", "V"];

    /// <summary>True for "SLAYER QUEST STARTED!" (centered, colour codes allowed).</summary>
    public static bool IsStartHeader(string? line) => line != null && Header.IsMatch(Strip(line));

    /// <summary>The slayer the quest objective line names, null for any other line or an unknown mob.</summary>
    public static string? ObjectiveSlayer(string? line)
    {
        if (line == null)
            return null;
        var match = Objective.Match(Strip(line));
        return match.Success ? SlayerOfMob.GetValueOrDefault(match.Groups[1].Value) : null;
    }

    /// <summary>
    /// The quest the sidebar shows while its mobs are being killed: a "Slayer Quest" line, a boss line with its tier and a
    /// "Combat XP" progress line above zero. Null otherwise: once the boss spawned or was slain the sidebar can still name the
    /// previous quest when a new one was just started, and at zero progress the player may still be at Maddox in the Hub
    /// Tavern or on the way; mobs killed put the player where the quest is ground.
    /// </summary>
    public static (string Slayer, int Tier)? GrindingQuest(IEnumerable<string?>? scoreboard)
    {
        var lines = (scoreboard ?? []).OfType<string>().Select(Strip).ToList();
        if (!lines.Any(l => l.Trim() == "Slayer Quest") || !lines.Any(Progress.IsMatch))
            return null;
        return lines.Select(BossOf).FirstOrDefault(q => q != null);
    }

    private static (string Slayer, int Tier)? BossOf(string line)
    {
        var match = Boss.Match(line);
        if (!match.Success)
            return null;
        var tier = System.Array.IndexOf(Numerals, match.Groups[2].Value) + 1;
        return tier > 0 ? (SlayerOfBoss[match.Groups[1].Value], tier) : null;
    }

    private static string Strip(string line) => Formatting.Replace(line, string.Empty);
}
