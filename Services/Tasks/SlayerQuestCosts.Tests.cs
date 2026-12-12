using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class SlayerQuestCostsTests
{
    private static readonly MayorSnapshot Aatrox = new("aatrox", [new MayorPerk("SLASHED Pricing", "Starting Slayer quests is half price.")]);
    private static readonly MayorSnapshot Finnegan = new("finnegan", [new MayorPerk("Pest Eradicator", "")]);

    [TestCase("enderman", 4, 50_000)]
    [TestCase("wolf", 4, 50_000)]
    [TestCase("wolf", 5, 100_000)]
    [TestCase("zombie", 5, 100_000)]
    [TestCase("spider", 1, 2_000)]
    [TestCase("blaze", 4, 150_000)]
    [TestCase("blaze", 2, 25_000)]
    public void TierPrice_WithoutDiscount(string slayer, int tier, long coins)
        => SlayerQuestCosts.Of(slayer, tier, Finnegan).Should().Be(coins);

    [TestCase("enderman", 4, 25_000)]
    [TestCase("blaze", 4, 75_000)]
    [TestCase("wolf", 2, 3_750)]
    public void AatroxHalvesThePrice(string slayer, int tier, long coins)
        => SlayerQuestCosts.Of(slayer, tier, Aatrox).Should().Be(coins);

    [Test]
    public void AatroxAsMinister_HalvesThePrice()
    {
        var mayor = new MayorSnapshot("finnegan", Minister: new MinisterSnapshot("aatrox", new MayorPerk("Slashed Pricing", "")));
        SlayerQuestCosts.Of("zombie", 4, mayor).Should().Be(25_000);
    }

    [Test]
    public void UnknownMayor_PaysFullPrice()
        => SlayerQuestCosts.Of("enderman", 4, null).Should().Be(50_000);

    [TestCase("vampire", 3)]
    [TestCase("enderman", 5)]
    [TestCase("blaze", 5)]
    [TestCase("wolf", 0)]
    [TestCase("chicken", 1)]
    [TestCase(null, 1)]
    public void NoCoinPrice(string? slayer, int tier)
        => SlayerQuestCosts.Of(slayer, tier, null).Should().BeNull();
}
