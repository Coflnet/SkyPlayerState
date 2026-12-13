using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;
using StackExchange.Redis;

namespace Coflnet.Sky.PlayerState.Services;

public class KatOffersTests
{
    const string Scatha = "{{Kat Cost table\n|cost_r = 250k\n|mats_r = Gemstone Mixture, 16\n|time_r=1 day\n|cost_c=50k|mats_c=Gemstone Mixture, 4}}";

    static MenuSample Sample(string costs = "§9Gemstone Mixture §8x16\n§6249,250 Coins", int level = 1) => new()
    {
        Title = "Kat offer PET_SCATHA RARE", SampledAt = DateTime.UtcNow,
        Items = [new() { Slot = 13, Tag = "PET_SCATHA", Name = $"§7[Lvl {level}] Scatha" },
            new() { Slot = 22, Name = "§aHire Kat", Description = $"Kat will take care of your Scatha\n\n§7Cost\n{costs}\n\nClick to hire!" }]
    };

    [Test]
    public void NormalizesTheLevelDiscountWithoutUsingPersonalWaitTime()
    {
        var price = KatOffers.Match(Sample(), Scatha)!;
        Assert.That(price.Cost, Is.EqualTo(250_000));
        Assert.That(price.Materials, Is.EqualTo(new Dictionary<string, int> { ["Gemstone Mixture"] = 16 }));
        Assert.That(KatOffers.Match(Sample("- 16 Gemstone Mixture\n- 175,000 coins", 100), Scatha)!.Cost, Is.EqualTo(250_000));
        Assert.That(KatOffers.Match(Sample("175,000 Coins", 100), "{{Kat Cost table|cost_rare=250,000|mats_rare=n/a}}")!.Cost, Is.EqualTo(250_000));
    }

    [Test]
    public void LiveSnailOfferVerifiesBothMaterialsAndIgnoresPersonalWaitTime()
    {
        var sample = Sample();
        sample.Title = "Kat offer PET_SNAIL EPIC";
        sample.Items[0].Tag = "PET_SNAIL";
        sample.Items[0].Name = "§7[Lvl 23] §5Snail";
        sample.Items[1].Description = "§7Kat will take care of your §5Snail §7for\n§911 hours 52 minutes 48 seconds§7\n§7then its §9rarity§7 will be upgraded!\n\nCost\n§aEnchanted Red Sand §8x128\n§aBurning Eye §8x64\n232,750 Coins\n\nYou don't have the required items!";
        const string page = "{{Kat Cost table\n|cost_e = 250000\n|mats_e = \n*Enchanted Red Sand, 128\n*Burning Eye, 64\n|time_e = 12 Hours\n}}";
        var price = KatOffers.Match(sample, page)!;
        Assert.That(price.Cost, Is.EqualTo(250_000));
        Assert.That(price.Materials, Is.EqualTo(new Dictionary<string, int> { ["Enchanted Red Sand"] = 128, ["Burning Eye"] = 64 }));
    }

    [TestCase("249,250 Coins")]
    [TestCase("16 Gemstone Mixture\n373,875 Coins")]
    [TestCase("16 Gemstone Mixture\n249,250 Coins\n1 Dirt")]
    [TestCase("17 Gemstone Mixture\n249,250 Coins")]
    [TestCase("16 Gemstone Mixture\n249,250 Coins\n249,250 Coins")]
    public void RejectsIncompleteModifiedOrConflictingPrices(string costs)
        => Assert.That(KatOffers.Match(Sample(costs), Scatha), Is.Null);

    private class Wiki : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Calls++;
            Assert.That(req.RequestUri!.Query, Does.EndWith("titles=Scatha%20Pet"));
            var page = new { title = "Scatha Pet", revisions = new[] { new { slots = new { main = new { content = Scatha } } } } };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonConvert.SerializeObject(new { query = new { pages = new[] { page } } })) });
        }
    }

    [Test]
    public async Task OnlyOneReplicaFetchesAndStoresACorroboratedPrice()
    {
        var sample = Sample();
        var db = new Mock<IDatabase>(MockBehavior.Strict);
        db.Setup(d => d.HashKeysAsync(RedisMenuSampleStore.KatIndex, CommandFlags.None)).ReturnsAsync([sample.Title]);
        db.SetupSequence(d => d.StringSetAsync(KatOffers.Gate, "1", TimeSpan.FromDays(1), When.NotExists))
            .ReturnsAsync(true).ReturnsAsync(false);
        db.Setup(d => d.HashSetAsync("kat:prices:v1", It.IsAny<HashEntry[]>(), CommandFlags.None)).Returns(Task.CompletedTask);
        var menus = new Mock<IMenuSampleStore>();
        menus.Setup(m => m.GetMany(It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync(new Dictionary<string, List<MenuSample>>
            { [sample.Title] = [sample] });
        var kat = new Mock<Crafts.Client.Api.IKatApi>();
        var recipe = new Crafts.Client.Model.KatUpgradeCost { Name = "Scatha", BaseRarity = Crafts.Client.Model.Tier.RARE };
        typeof(Crafts.Client.Model.KatUpgradeCost).GetProperty("ItemTag")!.SetValue(recipe, "PET_SCATHA");
        kat.Setup(k => k.GetUpgradeDataAsync(0, default)).ReturnsAsync(new List<Crafts.Client.Model.KatUpgradeCost> { recipe });
        var wiki = new Wiki();
        var clients = new Mock<IHttpClientFactory>();
        clients.Setup(c => c.CreateClient(nameof(KatOffers))).Returns(new HttpClient(wiki));
        var job = new KatOffers(null!, menus.Object, kat.Object, clients.Object, NullLogger<KatOffers>.Instance);
        await job.Refresh(db.Object, sample.SampledAt, default);
        await job.Refresh(db.Object, sample.SampledAt, default);
        Assert.That(wiki.Calls, Is.EqualTo(1));
        db.Verify(d => d.HashSetAsync("kat:prices:v1", It.Is<HashEntry[]>(h => h.Length == 1 && h[0].Name == sample.Title),
            CommandFlags.None), Times.Once);
    }
}
