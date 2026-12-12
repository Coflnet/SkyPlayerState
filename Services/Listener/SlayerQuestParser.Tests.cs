using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class SlayerQuestParserTests
{
    [TestCase("  SLAYER QUEST STARTED!")]
    [TestCase("§5§l  SLAYER QUEST STARTED!")]
    public void StartHeader_IsRecognised(string line)
        => SlayerQuestParser.IsStartHeader(line).Should().BeTrue();

    [TestCase("  SLAYER QUEST COMPLETE!")]
    [TestCase("[MVP+] Steve: SLAYER QUEST STARTED!")]
    [TestCase(null)]
    public void OtherLines_AreNoStartHeader(string? line)
        => SlayerQuestParser.IsStartHeader(line).Should().BeFalse();

    [TestCase("   » Slay 4,800 Combat XP worth of Zombies.", "zombie")]
    [TestCase("  » Slay 2,400 Combat XP worth of Spiders.", "spider")]
    [TestCase("» Slay 3,000 Combat XP worth of Wolves.", "wolf")]
    [TestCase("§5§l  » §7Slay §c22,000 Combat XP §7worth of Endermen§7.", "enderman")]
    [TestCase("» Slay 33,600 Combat XP worth of Blazes.", "blaze")]
    [TestCase("   » Slay 600 Combat XP worth of Vampires.", "vampire")]
    public void Objective_NamesTheSlayer(string line, string slayer)
        => SlayerQuestParser.ObjectiveSlayer(line).Should().Be(slayer);

    [TestCase("Steve: » Slay 4,800 Combat XP worth of Zombies.")]
    [TestCase("» Slay 100 Combat XP worth of Moonfang Alpha mobs.")]
    [TestCase("  SLAYER QUEST STARTED!")]
    public void OtherLines_NameNoSlayer(string line)
        => SlayerQuestParser.ObjectiveSlayer(line).Should().BeNull();

    // the sidebar sample in SkyModCommands UploadScoreboardCommand (lines bottom up)
    [Test]
    public void GrindingSidebar_GivesSlayerAndTier()
        => SlayerQuestParser.GrindingQuest(["SKYBLOCK CO-OP", " (56/4.8k) Combat XP", "Revenant Horror IV", "Slayer Quest", $" {ScoreboardParser.AreaGlyphPrivateUse} Upper Mines"])
            .Should().Be(("zombie", 4));

    [TestCase("Sven Packmaster V", "wolf", 5)]
    [TestCase("§cVoidgloom Seraph §4II", "enderman", 2)]
    [TestCase("Inferno Demonlord I", "blaze", 1)]
    [TestCase("Tarantula Broodfather III", "spider", 3)]
    public void GrindingSidebar_ReadsEveryBoss(string bossLine, string slayer, int tier)
        => SlayerQuestParser.GrindingQuest(["Slayer Quest", bossLine, "(10/3k) Combat XP"]).Should().Be((slayer, tier));

    // once the boss spawned or died the sidebar may still name the previous quest right after a new one started
    [TestCase("Slay the boss!")]
    [TestCase("Boss slain!")]
    public void BossPhaseSidebar_IsNoGrindingQuest(string phase)
        => SlayerQuestParser.GrindingQuest(["Slayer Quest", "Sven Packmaster IV", phase]).Should().BeNull();

    // a fresh quest: the player may still be at Maddox or on the way to the mobs
    [TestCase(" (0/22k) Combat XP")]
    [TestCase("(0/4.8k) Combat XP")]
    public void SidebarWithoutKills_IsNoGrindingQuest(string progress)
        => SlayerQuestParser.GrindingQuest(["Slayer Quest", "Voidgloom Seraph IV", progress]).Should().BeNull();

    [TestCase("(1/22k) Combat XP")]
    [TestCase(" (10,200/22k) Combat XP")]
    [TestCase("(1.2k/4.8k) Combat XP")]
    public void SidebarWithKills_IsAGrindingQuest(string progress)
        => SlayerQuestParser.GrindingQuest(["Slayer Quest", "Voidgloom Seraph IV", progress]).Should().Be(("enderman", 4));

    [Test]
    public void SidebarWithoutQuest_IsNoGrindingQuest()
        => SlayerQuestParser.GrindingQuest(["Purse: 1,000", $" {ScoreboardParser.AreaGlyphPrivateUse} Howling Cave", "Sven Packmaster IV"]).Should().BeNull();
}
