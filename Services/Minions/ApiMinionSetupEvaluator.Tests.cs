using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.Api.Client.Client;
using Coflnet.Sky.Api.Client.Model;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Services;

public class ApiMinionSetupEvaluatorTests
{
    private Mock<IMinionApiAsync> api = null!;
    private ApiMinionSetupEvaluator evaluator = null!;
    private MinionSetupRequest? sent;
    private CancellationToken sentToken;

    [SetUp]
    public void Setup()
    {
        api = new Mock<IMinionApiAsync>();
        evaluator = new ApiMinionSetupEvaluator(api.Object, NullLogger<ApiMinionSetupEvaluator>.Instance);
        sent = null;
    }

    private static MinionSetupQuery Query(string id = "1,70,2")
        => new(id, "COAL_GENERATOR_5", 5, "ENCHANTED_COAL", ["COMPACTOR", "MINION_EXPANDER"], "BUDGET_HOPPER");

    private void Returns(MinionSetupEvaluationResponse response)
        => api.Setup(a => a.ApiMinionsEvaluatePostAsync(It.IsAny<MinionSetupRequest>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<MinionSetupRequest, int, CancellationToken>((r, _, t) => (sent, sentToken) = (r, t))
            .ReturnsAsync(response);

    [Test]
    public async Task TheQueriesAreSentAsTheRequest_WithTheAwayHoursAndTheToken()
    {
        Returns(new MinionSetupEvaluationResponse(new List<MinionSetupResult>(), 12, DateTime.UtcNow));
        using var source = new CancellationTokenSource();

        await evaluator.Evaluate([Query()], 12, source.Token);

        sent!.AwayHours.Should().Be(12);
        var input = sent.Setups.Should().ContainSingle().Subject;
        (input.Id, input.GeneratorTag, input.Tier, input.Fuel, input.Shipping).Should().Be(("1,70,2", "COAL_GENERATOR_5", 5, "ENCHANTED_COAL", "BUDGET_HOPPER"));
        input.Upgrades.Should().Equal("COMPACTOR", "MINION_EXPANDER");
        sentToken.Should().Be(source.Token);
    }

    [Test]
    public async Task TheResponseIsMappedToEstimates()
    {
        var result = new MinionSetupResult(id: "1,70,2", known: true, name: "Coal Minion", tier: 5, coinsPerHour: 1500, hoursToFill: 3, storageLimited: true,
            unknownItems: new List<string>(), unpricedFuel: false,
            options: new List<MinionSetupOption> { new("upgrade", "SUPER_COMPACTOR_3000", "Super Compactor 3000", "COMPACTOR", 100000, 2500, 2000, 50, false) },
            replacements: new List<MinionReplacement> { new("Gold Minion", 5, 3000, 1500, 400000, true, 266.7) }, unreliableFigure: false);
        Returns(new MinionSetupEvaluationResponse(new List<MinionSetupResult> { result }, 12, DateTime.UtcNow));

        var estimates = await evaluator.Evaluate([Query()], 12, default);

        var estimate = estimates.Should().ContainSingle().Subject;
        estimate.Should().BeEquivalentTo(new MinionSetupEstimate("1,70,2", true, 1500,
            [new MinionSetupChange("upgrade", "SUPER_COMPACTOR_3000", "Super Compactor 3000", "COMPACTOR", 100000, 2000, 50, false)],
            [new MinionReplacementChange("Gold Minion", 5, 1500, 400000, true, 266.7)]));
    }

    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(false, false, true)]
    public void IncompleteSetupData_DoesNotProduceAdvice(bool unknownItem, bool unpricedFuel, bool unreliableFigure)
    {
        var result = new MinionSetupResult(id: "x", known: true, coinsPerHour: 1500,
            unknownItems: unknownItem ? ["UNKNOWN_UPGRADE"] : [], unpricedFuel: unpricedFuel, unreliableFigure: unreliableFigure,
            options: [new("upgrade", "COMPACTOR", "Compactor", null, 100000, 2500, 1000, 100, false)],
            replacements: [new("Gold Minion", 5, 3000, 1500, 400000, false, 266.7)]);

        var estimate = ApiMinionSetupEvaluator.Map(result);

        estimate.Known.Should().BeTrue();
        estimate.CoinsPerHour.Should().BeNull();
        estimate.Changes.Should().BeEmpty();
        estimate.Replacements.Should().BeEmpty();
    }

    [Test]
    public async Task AnUnknownMinion_KeepsNullFigures()
    {
        var result = new MinionSetupResult(id: "x", known: false, unknownItems: new List<string>(), options: new List<MinionSetupOption>(),
            replacements: new List<MinionReplacement>());
        Returns(new MinionSetupEvaluationResponse(new List<MinionSetupResult> { result }, 12, DateTime.UtcNow));

        var estimate = (await evaluator.Evaluate([Query("x")], 12, default))!.Single();

        estimate.Known.Should().BeFalse();
        estimate.CoinsPerHour.Should().BeNull();
    }

    [Test]
    public async Task A503_IsNull_NotAnException()
    {
        api.Setup(a => a.ApiMinionsEvaluatePostAsync(It.IsAny<MinionSetupRequest>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ApiException(503, "minion prices are unavailable"));

        var estimates = await evaluator.Evaluate([Query()], 12, default);

        estimates.Should().BeNull();
    }

    [Test]
    public async Task AnyOtherException_IsNull()
    {
        api.Setup(a => a.ApiMinionsEvaluatePostAsync(It.IsAny<MinionSetupRequest>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        (await evaluator.Evaluate([Query()], 12, default)).Should().BeNull();
    }

    [Test]
    public async Task ACancelledToken_IsNull()
    {
        api.Setup(a => a.ApiMinionsEvaluatePostAsync(It.IsAny<MinionSetupRequest>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        (await evaluator.Evaluate([Query()], 12, new CancellationToken(true))).Should().BeNull();
    }

    [Test]
    public async Task AnEmptyAnswerBody_IsNull()
    {
        api.Setup(a => a.ApiMinionsEvaluatePostAsync(It.IsAny<MinionSetupRequest>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((MinionSetupEvaluationResponse)null!);

        (await evaluator.Evaluate([Query()], 12, default)).Should().BeNull();
    }

    [Test]
    public async Task NoQueries_AreNotSent()
    {
        (await evaluator.Evaluate([], 12, default)).Should().BeEmpty();

        api.Verify(a => a.ApiMinionsEvaluatePostAsync(It.IsAny<MinionSetupRequest>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
