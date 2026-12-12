using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.Api.Client.Model;
using Coflnet.Sky.PlayerState.Recommendations;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class PetLevelingSourceTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static PetLevelingFlip Flip(string type, string tag) => new() { ExpType = type, Tag = tag };

    [Test]
    public async Task FindsTheFlipOfAnExpType_CaseInsensitive_AndCachesIt()
    {
        var api = new Mock<IFlipApi>();
        api.Setup(a => a.ApiFlipPetLevelingGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Flip("MINING", "PET_ROCK"), Flip("COMBAT", "PET_RAT")]);
        var source = new PetLevelingSource(api.Object, new ManualTimeProvider(Now), NullLogger<PetLevelingSource>.Instance);

        (await source.ForExpType("mining"))!.Tag.Should().Be("PET_ROCK");
        (await source.ForExpType("COMBAT"))!.Tag.Should().Be("PET_RAT");
        (await source.ForExpType("FISHING")).Should().BeNull();
        api.Verify(a => a.ApiFlipPetLevelingGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task FailingService_YieldsNull_NeverThrows()
    {
        var api = new Mock<IFlipApi>();
        api.Setup(a => a.ApiFlipPetLevelingGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ThrowsAsync(new Exception("down"));
        var source = new PetLevelingSource(api.Object, new ManualTimeProvider(Now), NullLogger<PetLevelingSource>.Instance);

        (await source.ForExpType("MINING")).Should().BeNull();
    }

    [Test]
    public async Task HangingService_AnswersNullWithinTheCap()
    {
        var api = new Mock<IFlipApi>();
        api.Setup(a => a.ApiFlipPetLevelingGetAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<List<PetLevelingFlip>>().Task);
        var source = new PetLevelingSource(api.Object, new ManualTimeProvider(Now), NullLogger<PetLevelingSource>.Instance);
        var started = DateTime.UtcNow;

        (await source.ForExpType("MINING")).Should().BeNull();

        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(4));
    }
}
