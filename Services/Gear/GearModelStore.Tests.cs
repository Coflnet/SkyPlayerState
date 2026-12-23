using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using StackExchange.Redis;
using static Coflnet.Sky.PlayerState.Services.Gear.GearModelTestData;

namespace Coflnet.Sky.PlayerState.Services.Gear;

/// <summary>Regression (2026-12-23): for about ten minutes after a restart the mining estimates had no gear model and showed the old, far too high rates.</summary>
public class GearModelStoreTests
{
    private RedisValue saved;
    private Mock<IDatabase> db = null!;

    [SetUp]
    public void Setup()
    {
        saved = RedisValue.Null;
        db = new Mock<IDatabase>();
        db.Setup(d => d.StringGetAsync(GearModelStore.Key, It.IsAny<CommandFlags>())).ReturnsAsync(() => saved);
        db.SetReturnsDefault(Task.FromResult(true));
    }

    private GearModelStore Store()
    {
        var redis = new Mock<IConnectionMultiplexer>();
        redis.Setup(r => r.GetDatabase(It.IsAny<int>(), It.IsAny<object>())).Returns(db.Object);
        return new GearModelStore(redis.Object, NullLogger<GearModelStore>.Instance);
    }

    private GearModelService Service(IGearObservationReader reader)
        => new(reader, new Tasks.TaskRegistry(), null!, NullLogger<GearModelService>.Instance, Store());

    /// <summary>What the last write stored; Redis has several overloads of the same command.</summary>
    private RedisValue Written()
        => (RedisValue)db.Invocations.Last(i => i.Method.Name == nameof(IDatabase.StringSetAsync)).Arguments[1];

    private int Writes => db.Invocations.Count(i => i.Method.Name == nameof(IDatabase.StringSetAsync));

    /// <summary>Twelve players whose rate grows with their gear, two of them after an upgrade: every part of the model is filled.</summary>
    private static InMemoryGearReader Reader()
    {
        var now = DateTime.UtcNow;
        var reader = new InMemoryGearReader();
        reader.Add(Enumerable.Range(1, 12).Select(i => Obs(i, ScoreGear(100 * i), 3, 100_000 * i, at: now.AddHours(-2))).ToArray());
        reader.Add(Enumerable.Range(1, 2).Select(i => Obs(i, ScoreGear(100 * i + 50), 3, 200_000 * i, at: now.AddHours(-1))).ToArray());
        return reader;
    }

    [Test]
    public async Task RestartedPod_HasTheLastModelsBeforeDerivingAny()
    {
        var before = Service(Reader());
        await before.RefreshAll(CancellationToken.None);
        Writes.Should().Be(1, "one save for all tasks");
        saved = Written();
        var derived = before.GetMeasured(Wheat)!;
        derived.Curve.Should().NotBeNull();
        derived.LateGame.Should().NotBeNull();
        derived.Recommended.Should().NotBeNull();
        derived.Pieces.Should().NotBeEmpty();
        var restarted = Service(new InMemoryGearReader());

        await restarted.LoadSaved();

        restarted.GetMeasured(Wheat).Should().BeEquivalentTo(derived);
        restarted.GetMeasured("Amber Mining").Should().NotBeNull();
    }

    [Test]
    public async Task ModelOfAnotherScoreFormula_IsNotLoaded()
    {
        var model = await Service(Reader()).Refresh(Wheat, DateTime.UtcNow);
        await Store().Save([model with { Formula = new GearScoreFormulaInfo { Expression = "2 × Farming Fortune" } }]);
        saved = Written();
        var restarted = Service(new InMemoryGearReader());

        await restarted.LoadSaved();

        restarted.GetMeasured(Wheat).Should().BeNull();
    }

    [Test]
    public async Task RedisDown_ModelsAreStillDerived()
    {
        db.Setup(d => d.StringGetAsync(GearModelStore.Key, It.IsAny<CommandFlags>())).ThrowsAsync(new RedisTimeoutException("down", CommandStatus.Unknown));
        db.SetReturnsDefault(Task.FromException<bool>(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down")));
        var service = Service(Reader());

        await service.LoadSaved();
        await service.RefreshAll(CancellationToken.None);

        service.GetMeasured(Wheat).Should().NotBeNull();
    }

    /// <summary>An exception here would stop the host, on every restart.</summary>
    [TestCase("not compressed", false)]
    [TestCase("[null]", true)]
    [TestCase("[{}]", true)]
    public async Task UnreadableSavedModels_AreIgnored(string content, bool compress)
    {
        saved = compress ? Compressed(content) : content;
        var service = Service(Reader());

        await service.LoadSaved();
        await service.RefreshAll(CancellationToken.None);

        service.GetMeasured(Wheat).Should().NotBeNull();
    }

    private static byte[] Compressed(string text)
    {
        using var result = new MemoryStream();
        using (var gzip = new GZipStream(result, CompressionLevel.Fastest))
            gzip.Write(Encoding.UTF8.GetBytes(text));
        return result.ToArray();
    }

    [Test]
    public async Task RunWithoutAModelForSomeTask_DoesNotReplaceTheSavedOnes()
    {
        await Service(new FailingReader("Amber Mining")).RefreshAll(CancellationToken.None);

        Writes.Should().Be(0);
    }

    private sealed class FailingReader(string failing) : InMemoryGearReader, IGearObservationReader
    {
        Task<List<GearObservationRow>> IGearObservationReader.ReadWeek(string taskName, DateTime weekStart, int limit, CancellationToken cancellationToken)
            => taskName == failing ? throw new TimeoutException("store") : ReadWeek(taskName, weekStart, limit, cancellationToken);
    }
}
