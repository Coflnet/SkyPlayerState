using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

/// <summary>
/// Formula seeds reseeded 2026-12-08 against the live community medians (GET /api/tasks, ratePerHour of each drop). Since
/// 0.27.3 (2026-11-17) Magic Find acts like Fortune on 100% drops, so the 2026-09 seeds were far too low.
/// </summary>
public class ReseededFormulasTests
{
    private static readonly TaskRegistry Registry = new();

    [TestCase("T4 Voidglooms", "NULL_SPHERE", 2549)]
    [TestCase("Sven Slayer", "WOLF_TOOTH", 5321)]
    [TestCase("Tarantula Slayer (Crimson Isle)", "TARANTULA_WEB", 6446)]
    [TestCase("Tarantula Slayer", "TARANTULA_WEB", 6626)]
    [TestCase("End Stone Mining", "ENCHANTED_ENDSTONE", 3667)]
    [TestCase("Fig Foraging", "FIG_LOG", 3549)]
    [TestCase("Fig Foraging", "ENCHANTED_FIG_LOG", 1797)]
    [TestCase("Mangrove Foraging", "MANGROVE_LOG", 2155)]
    [TestCase("Mangrove Foraging", "VINESAP", 494)]
    [TestCase("Ruby Mining", "FLAWED_RUBY_GEM", 80779)]
    [TestCase("Topaz Mining", "FLAWED_TOPAZ_GEM", 29236)]
    [TestCase("Sapphire Mining", "FLAWED_SAPPHIRE_GEM", 10994)]
    [TestCase("Peridot Mining", "FLAWED_PERIDOT_GEM", 11152)]
    [TestCase("Onyx Mining", "FLAWED_ONYX_GEM", 11323)]
    [TestCase("Jade Mining", "FLAWED_JADE_GEM", 5565)]
    [TestCase("Amber Mining", "FLAWED_AMBER_GEM", 6034)]
    [TestCase("Aquamarine Mining", "FLAWED_AQUAMARINE_GEM", 5641)]
    [TestCase("Citrine Mining", "FLAWED_CITRINE_GEM", 6171)]
    [TestCase("Matcho", "SHARD_MATCHO", 16.6)]
    [TestCase("Obsidian Defender (Hunting)", "SHARD_OBSIDIAN_DEFENDER", 35.5)]
    [TestCase("Water Worm Fishing", "WORM_MEMBRANE", 139)]
    [TestCase("Coal Mining", "ENCHANTED_COAL", 24650)]
    // batch-4 audit (2026-12): Volta's live rate from the Mist summaries' Volta:Sorrow ratio, see GhostMistTask
    [TestCase("Ghost (The Mist)", "SORROW", 31.7)]
    [TestCase("Ghost (The Mist)", "PLASMA", 28.1)]
    [TestCase("Ghost (The Mist)", "VOLTA", 81)]
    [TestCase("Moonglade Sea Creatures (Hunting)", "DIVER_FRAGMENT", 4.64)]
    public void FormulaSeed_IsWithinTwiceTheLiveMedian(string taskName, string tag, double liveRatePerHour)
    {
        var formula = ((MethodTask)Registry.GetByName(taskName)).FormulaDropsForTest.Single(d => d.ItemTag == tag).RatePerHour;

        (formula / liveRatePerHour).Should().BeInRange(0.5, 2);
    }
}
