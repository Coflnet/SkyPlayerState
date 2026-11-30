using System;
using System.Threading;
using System.Threading.Tasks;
using Cassandra;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using ISession = Cassandra.ISession;

namespace Coflnet.Sky.PlayerState.Infrastructure;

public class FreshDatabaseCheckTests
{
    [Test]
    public async Task TimedOutAttemptIsNeverReplacedAndDisposesItsClusterBeforeTheNextOneStarts()
    {
        var connection = new TaskCompletionSource<ISession>();
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cluster = new Mock<ICluster>();
        cluster.Setup(c => c.ConnectAsync(It.IsAny<string>())).Returns(connection.Task);
        cluster.Setup(c => c.Dispose()).Callback(() => disposed.TrySetResult());
        var created = 0;
        var check = Create(() =>
        {
            Interlocked.Increment(ref created);
            return cluster.Object;
        }, stuckAfter: TimeSpan.FromHours(1));

        for (var i = 0; i < 5; i++)
            Assert.That(await check(CancellationToken.None), Is.False);
        Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref created) > 0, TimeSpan.FromSeconds(5)));
        Assert.That(created, Is.EqualTo(1));
        Assert.That(disposed.Task.IsCompleted, Is.False);

        connection.SetException(new InvalidOperationException("synthetic"));
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(SpinWait.SpinUntil(() =>
        {
            check(CancellationToken.None).GetAwaiter().GetResult();
            return Volatile.Read(ref created) > 1;
        }, TimeSpan.FromSeconds(5)), "a finished attempt allows a new one");
    }

    [Test]
    public async Task StuckAttemptAllowsTheRestartInsteadOfOpeningAnotherConnection()
    {
        var created = 0;
        var cluster = new Mock<ICluster>();
        cluster.Setup(c => c.ConnectAsync(It.IsAny<string>())).Returns(new TaskCompletionSource<ISession>().Task);
        var check = Create(() =>
        {
            Interlocked.Increment(ref created);
            return cluster.Object;
        }, stuckAfter: TimeSpan.Zero);

        Assert.That(await check(CancellationToken.None), Is.False);
        Assert.That(await check(CancellationToken.None), Is.True);
        Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref created) > 0, TimeSpan.FromSeconds(5)));
        Assert.That(created, Is.EqualTo(1));
    }

    // reflection keeps this file compiling without the class; a zero timeout ends every unfinished wait at once
    private static Func<CancellationToken, Task<bool>> Create(Func<ICluster> createCluster, TimeSpan stuckAfter)
    {
        var type = typeof(DatabaseReadiness).Assembly.GetType("Coflnet.Sky.PlayerState.Infrastructure.FreshDatabaseCheck");
        Assert.That(type, Is.Not.Null);
        var check = Activator.CreateInstance(type!, createCluster, NullLogger.Instance, TimeSpan.Zero, stuckAfter);
        return type!.GetMethod("AllowsRestart")!.CreateDelegate<Func<CancellationToken, Task<bool>>>(check);
    }
}
