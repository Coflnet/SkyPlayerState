using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Coflnet.Sky.PlayerName.Client.Api;
using Coflnet.Sky.PlayerState.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using McAccount = Coflnet.Sky.McConnect.Model.MinecraftUuid;
using McUser = Coflnet.Sky.McConnect.Model.User;

namespace Coflnet.Sky.PlayerState.Services;

public class VerifiedSenderCheckTests
{
    private static readonly Guid Uuid = Guid.Parse("0123456789abcdef0123456789abcdef");
    private const string McUuid = "0123456789abcdef0123456789abcdef";
    private Mock<McConnect.Api.IConnectApi> connect = null!;
    private Mock<IPlayerNameApi> names = null!;
    private VerifiedSenderCheck check = null!;

    [SetUp]
    public void Setup()
    {
        connect = new Mock<McConnect.Api.IConnectApi>();
        names = new Mock<IPlayerNameApi>();
        names.Setup(n => n.PlayerNameUuidNameGetAsync("Victim", It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync($"\"{McUuid}\"");
        check = new VerifiedSenderCheck(connect.Object, names.Object, NullLogger<VerifiedSenderCheck>.Instance);
    }

    private static StateObject State() => new() { PlayerId = "Victim" };
    private static UpdateMessage Msg(string? user) => new() { Kind = UpdateMessage.UpdateKind.CHAT, PlayerId = "Victim", UserId = user! };

    private void VerifiedBy(string? owner)
        => connect.Setup(c => c.ConnectMinecraftMcUuidGetAsync(McUuid, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(owner == null ? null! : new McUser { ExternalId = owner, Accounts = new() { new McAccount { AccountUuid = McUuid, Verified = true } } });

    private void UserAccounts(string user, params McAccount[] accounts)
        => connect.Setup(c => c.ConnectUserUserIdGetAsync(user, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McUser { ExternalId = user, Accounts = new List<McAccount>(accounts) });

    [TestCase(null)]
    [TestCase("")]
    public async Task WithoutUserId_IsNotChecked(string? user)
    {
        (await check.Check(Msg(user), State())).Should().Be(SenderVerification.NotChecked);
        connect.VerifyNoOtherCalls();
    }

    [Test]
    public async Task AnonymousState_IsNotChecked()
        => (await check.Check(Msg("5"), new StateObject { PlayerId = StateObject.AnonymousId })).Should().Be(SenderVerification.NotChecked);

    [Test]
    public async Task RecentlyConfirmedSender_NeedsNoLookup()
    {
        var state = State();
        state.VerifiedUserIds["5"] = DateTime.UtcNow.AddHours(-1);

        (await check.Check(Msg("5"), state)).Should().Be(SenderVerification.Verified);

        connect.VerifyNoOtherCalls();
        names.VerifyNoOtherCalls();
    }

    [Test]
    public async Task AccountNobodyVerified_IsUnclaimedAndNotStored()
    {
        VerifiedBy(null);
        var state = State();

        (await check.Check(Msg("5"), state)).Should().Be(SenderVerification.Unclaimed);

        state.VerifiedUserIds.Should().BeEmpty();
    }

    [Test]
    public async Task Owner_IsVerifiedAndStored()
    {
        VerifiedBy("5");
        var state = State();

        (await check.Check(Msg("5"), state)).Should().Be(SenderVerification.Verified);

        state.VerifiedUserIds.Should().ContainKey("5");
    }

    [Test]
    public async Task SecondUserThatVerifiedTheAccount_IsVerified()
    {
        // McConnect names only one user per account
        VerifiedBy("5");
        UserAccounts("7", new McAccount { AccountUuid = McUuid, Verified = true });
        var state = State();

        (await check.Check(Msg("7"), state)).Should().Be(SenderVerification.Verified);

        state.VerifiedUserIds.Should().ContainKey("7");
    }

    [Test]
    public async Task LoggedInUserThatDidNotVerify_IsNotVerified()
    {
        VerifiedBy("5");
        UserAccounts("7", new McAccount { AccountUuid = McUuid, Verified = false },
                          new McAccount { AccountUuid = "fedcba9876543210fedcba9876543210", Verified = true });

        (await check.Check(Msg("7"), State())).Should().Be(SenderVerification.NotVerified);
    }

    [Test]
    public async Task StaleSenderThatUnverified_IsRemoved()
    {
        VerifiedBy("5");
        UserAccounts("7");
        var state = State();
        state.VerifiedUserIds["7"] = DateTime.UtcNow - VerifiedSenderCheck.RecheckAfter - TimeSpan.FromMinutes(1);

        (await check.Check(Msg("7"), state)).Should().Be(SenderVerification.NotVerified);

        state.VerifiedUserIds.Should().NotContainKey("7");
    }

    [Test]
    public async Task UsesTheUuidOfTheStateOverTheName()
    {
        VerifiedBy("5");
        var state = State();
        state.McInfo.Uuid = Uuid;

        (await check.Check(Msg("5"), state)).Should().Be(SenderVerification.Verified);

        names.VerifyNoOtherCalls();
    }

    [Test]
    public async Task McConnectDown_KnownSenderKeepsWriting()
    {
        connect.Setup(c => c.ConnectMinecraftMcUuidGetAsync(McUuid, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new McConnect.Client.ApiException(500, "down"));
        var state = State();
        state.VerifiedUserIds["5"] = DateTime.UtcNow - VerifiedSenderCheck.RecheckAfter - TimeSpan.FromMinutes(1);

        (await check.Check(Msg("5"), state)).Should().Be(SenderVerification.Verified);
        (await check.Check(Msg("7"), state)).Should().Be(SenderVerification.Unknown);
        state.VerifiedUserIds.Should().ContainKey("5");
    }

    [Test]
    public async Task AfterAFailure_DoesNotLookUpAgainForAWhile()
    {
        connect.Setup(c => c.ConnectMinecraftMcUuidGetAsync(McUuid, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new McConnect.Client.ApiException(500, "down"));

        (await check.Check(Msg("5"), State())).Should().Be(SenderVerification.Unknown);
        (await check.Check(Msg("7"), State())).Should().Be(SenderVerification.Unknown);

        connect.Verify(c => c.ConnectMinecraftMcUuidGetAsync(McUuid, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task McConnectNotAnswering_TimesOut()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = listener.GetContextAsync(); // accepts, never answers
        var realCheck = new VerifiedSenderCheck(new McConnect.Api.ConnectApi($"http://127.0.0.1:{port}"), names.Object, NullLogger<VerifiedSenderCheck>.Instance);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        (await realCheck.Check(Msg("5"), State())).Should().Be(SenderVerification.Unknown);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the consumer holds the state lock meanwhile");
    }

    [Test]
    public async Task NameLookupDown_IsUnknown()
    {
        names.Setup(n => n.PlayerNameUuidNameGetAsync("Victim", It.IsAny<int>(), It.IsAny<CancellationToken>())).ThrowsAsync(new Exception("down"));

        (await check.Check(Msg("5"), State())).Should().Be(SenderVerification.Unknown);
    }

    [Test]
    public async Task UnknownName_IsUnclaimedOnlyWhileNobodyIsStored()
    {
        names.Setup(n => n.PlayerNameUuidNameGetAsync("Victim", It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((string)null!);
        var state = State();

        (await check.Check(Msg("5"), state)).Should().Be(SenderVerification.Unclaimed);
        state.VerifiedUserIds["9"] = DateTime.UtcNow;
        (await check.Check(Msg("5"), state)).Should().Be(SenderVerification.Unknown);
        state.VerifiedUserIds.Should().ContainKey("9", "a failed lookup must not drop a confirmed sender");
    }

    /// <summary>
    /// "nobody verified" relies on the generated client turning McConnects empty 204 into null
    /// and every error status into an exception, checked against the real client
    /// </summary>
    [TestCase(204, SenderVerification.Unclaimed)]
    [TestCase(404, SenderVerification.Unknown)]
    [TestCase(500, SenderVerification.Unknown)]
    public async Task RealClientStatusHandling(int status, SenderVerification expected)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var serve = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            context.Response.StatusCode = status;
            context.Response.Close();
            return context.Request.Url!.AbsolutePath;
        });
        var realCheck = new VerifiedSenderCheck(new McConnect.Api.ConnectApi($"http://127.0.0.1:{port}"), names.Object, NullLogger<VerifiedSenderCheck>.Instance);

        (await realCheck.Check(Msg("5"), State())).Should().Be(expected);
        (await serve).Should().BeEquivalentTo($"/connect/minecraft/{McUuid}");
    }
}
