using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yogabase.Yogabase;

namespace Yogabase.Tests;

/// <summary>
/// The client contract's <c>x-yogabase-realtime.authenticationExpiry</c> (mirrored 2026-11-26, SHA-256
/// <c>d2240aac…</c>): a connection whose session is ended is closed at its next hub call, and
/// otherwise within 30 seconds, and a reconnect with that session's token is refused with
/// <c>401 invalid_token</c>. Driven against a real SignalR hub on loopback that does what the
/// product's realtime gateway does then: it answers the negotiation <c>401</c> with
/// <c>WWW-Authenticate: Bearer error="invalid_token"</c>, and refuses a hub call with the
/// <see cref="HubException"/> <c>invalid_token: ...</c> before closing the connection. The client
/// must name that as the session ended, and must not go on reconnecting.
/// </summary>
public sealed class RealtimeSessionEndTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task AReconnectRefusedBecauseTheSessionEndedClosesTheConnectionAsSessionEndedAndIsNotRepeated()
    {
        await using var hub = await SessionHubHost.StartAsync();
        await using var client = hub.Client();
        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Realtime.Closed += exception =>
        {
            closed.TrySetResult(exception);
            return Task.CompletedTask;
        };
        await using var subscription = await client.Realtime.SubscribeAsync("scores", TestContext.Current.CancellationToken);
        // Subscribe is sent without an answer: wait until the hub has it, or the drop could lose it.
        await hub.WaitForCallAsync("Subscribe:scores", 1, Wait);

        // A dropped transport of a live session reconnects and subscribes again, as before.
        hub.DropTransports();
        await hub.WaitForCallAsync("Subscribe:scores", 2, Wait);
        Assert.False(closed.Task.IsCompleted);

        // The session ends; the transport drops; the reconnect's negotiation is refused 401.
        hub.EndSession();
        var negotiationsBefore = hub.Negotiations;
        hub.DropTransports();
        var exception = await closed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);

        var ended = Assert.IsType<YogabaseApiException>(exception);
        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (ended.StatusCode, ended.Code));
        Assert.False(client.Realtime.IsConnected);

        // The schedule's next wait is 2 seconds: past it, nothing tried again.
        await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(1, hub.Negotiations - negotiationsBefore);

        // Connecting again is refused the same way, until a new session is signed in.
        var connect = await Assert.ThrowsAsync<YogabaseApiException>(
            () => client.Realtime.ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (connect.StatusCode, connect.Code));

        hub.StartSession();
        await client.Realtime.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.True(client.Realtime.IsConnected);
        await hub.WaitForCallAsync("Subscribe:scores", 3, Wait);
    }

    [Fact]
    public async Task AHubCallOfAnEndedSessionThrowsSessionEndedAndTheConnectionCloses()
    {
        await using var hub = await SessionHubHost.StartAsync();
        await using var client = hub.Client();
        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Realtime.Closed += exception =>
        {
            closed.TrySetResult(exception);
            return Task.CompletedTask;
        };
        await client.Realtime.ConnectAsync(TestContext.Current.CancellationToken);

        hub.EndSession();
        var get = await Assert.ThrowsAsync<YogabaseApiException>(
            () => client.Realtime.GetPresenceAsync("lobby", TestContext.Current.CancellationToken));
        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (get.StatusCode, get.Code));

        // The gateway closes the connection, naming no error and allowing no reconnect; were a
        // reconnect tried, its refusal would be named as the session ended.
        var closedWith = await closed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        Assert.True(
            closedWith is null or YogabaseApiException { StatusCode: 401, Code: YogabaseRealtimeErrors.SessionEnded },
            closedWith?.ToString());
        Assert.False(client.Realtime.IsConnected);

        var track = await Assert.ThrowsAsync<YogabaseApiException>(
            () => client.Realtime.TrackPresenceAsync("lobby", TestContext.Current.CancellationToken));
        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (track.StatusCode, track.Code));
    }

    [Fact]
    public async Task ConnectingWithAnEndedSessionThrowsSessionEndedAndIsNotRetried()
    {
        await using var hub = await SessionHubHost.StartAsync();
        await using var client = hub.Client();
        hub.EndSession();

        var connect = await Assert.ThrowsAsync<YogabaseApiException>(
            () => client.Realtime.ConnectAsync(TestContext.Current.CancellationToken));
        var subscribe = await Assert.ThrowsAsync<YogabaseApiException>(
            () => client.Realtime.SubscribeAsync("scores", TestContext.Current.CancellationToken));

        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (connect.StatusCode, connect.Code));
        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (subscribe.StatusCode, subscribe.Code));
        Assert.Equal(2, hub.Negotiations);
        Assert.False(client.Realtime.IsConnected);
    }

    [Fact]
    public async Task AnotherRefusalOfTheNegotiationIsNotCalledSessionEnded()
    {
        await using var hub = await SessionHubHost.StartAsync(refusalStatus: StatusCodes.Status503ServiceUnavailable);
        await using var client = hub.Client();
        hub.EndSession();

        var exception = await Record.ExceptionAsync(
            () => client.Realtime.ConnectAsync(TestContext.Current.CancellationToken));

        Assert.NotNull(exception);
        Assert.IsNotType<YogabaseApiException>(exception);
    }

    [Fact]
    public async Task DisconnectingRaisesClosedWithNoError()
    {
        await using var hub = await SessionHubHost.StartAsync();
        await using var client = hub.Client();
        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Realtime.Closed += exception =>
        {
            closed.TrySetResult(exception);
            return Task.CompletedTask;
        };
        await client.Realtime.ConnectAsync(TestContext.Current.CancellationToken);

        await client.Realtime.DisconnectAsync(TestContext.Current.CancellationToken);

        Assert.Null(await closed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken));
    }

    private static YogabaseClientConfiguration Configuration(string realtimeEndpoint) => new()
    {
        Schema = YogabaseClient.ClientConfigSchema,
        ProjectId = Guid.Parse("11111111-1111-4111-8111-111111111111"),
        EnvironmentId = Guid.Parse("22222222-2222-4222-8222-222222222222"),
        GatewayEndpoint = "http://localhost/",
        RealtimeEndpoint = realtimeEndpoint,
        OidcAuthority = "http://localhost/p/11111111-1111-4111-8111-111111111111",
        OidcDiscoveryEndpoint = "http://localhost/.well-known/openid-configuration",
        OidcPublicClientId = "yogabase-native-preview",
        OidcScopes = ["openid", "offline_access"],
        OidcRedirectUris = ["io.yogabase.app:/oauth/callback"],
        RealtimePath = "/v1/realtime",
        Capabilities =
        [
            new() { Id = "auth", Available = true },
            new() { Id = "storage", Available = true },
            new() { Id = "functions-rest", Available = true },
            new() { Id = "realtime-subscribe", Available = true },
            new() { Id = "realtime-presence", Available = true },
        ],
        IssuedAt = DateTimeOffset.Parse("2026-11-26T00:00:00+00:00", System.Globalization.CultureInfo.InvariantCulture),
    };

    internal sealed record PresenceMember(string Subject, int Connections);

    internal sealed record PresenceSnapshot(string Topic, IReadOnlyList<PresenceMember> Members, bool Truncated);

    internal sealed class SessionHubState
    {
        private int ended;
        private int negotiations;

        public ConcurrentQueue<string> Calls { get; } = new();
        public ConcurrentDictionary<string, HubCallerContext> Connections { get; } = new();
        public int RefusalStatus { get; init; } = StatusCodes.Status401Unauthorized;
        public bool Ended => Volatile.Read(ref ended) == 1;
        public int Negotiations => Volatile.Read(ref negotiations);
        public void SetEnded(bool value) => Volatile.Write(ref ended, value ? 1 : 0);
        public void CountNegotiation() => Interlocked.Increment(ref negotiations);
    }

    /// <summary>
    /// The product's session check before every hub method: an ended session's call is refused with
    /// <c>invalid_token</c> and its connection closed. (The product closes it as it refuses; here
    /// the close follows the refusal by a moment, so the test sees the refusal every time.)
    /// </summary>
    internal sealed class SessionFilter(SessionHubState state) : IHubFilter
    {
        public async ValueTask<object?> InvokeMethodAsync(
            HubInvocationContext invocationContext,
            Func<HubInvocationContext, ValueTask<object?>> next)
        {
            if (!state.Ended)
            {
                return await next(invocationContext);
            }

            var connection = invocationContext.Context;
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200));
                connection.Abort();
            });
            throw new HubException("invalid_token: The session of this connection has ended.");
        }
    }

    internal sealed class SessionHub(SessionHubState state) : Hub
    {
        public override Task OnConnectedAsync()
        {
            state.Connections[Context.ConnectionId] = Context;
            return base.OnConnectedAsync();
        }

        public override Task OnDisconnectedAsync(Exception? exception)
        {
            state.Connections.TryRemove(Context.ConnectionId, out _);
            return base.OnDisconnectedAsync(exception);
        }

        public Task Subscribe(string topic)
        {
            state.Calls.Enqueue($"Subscribe:{topic}");
            return Groups.AddToGroupAsync(Context.ConnectionId, topic);
        }

        public Task Unsubscribe(string topic)
        {
            state.Calls.Enqueue($"Unsubscribe:{topic}");
            return Groups.RemoveFromGroupAsync(Context.ConnectionId, topic);
        }

        public Task TrackPresence(string topic)
        {
            state.Calls.Enqueue($"TrackPresence:{topic}");
            return Groups.AddToGroupAsync(Context.ConnectionId, topic);
        }

        public Task<PresenceSnapshot> GetPresence(string topic)
        {
            state.Calls.Enqueue($"GetPresence:{topic}");
            return Task.FromResult(new PresenceSnapshot(topic, [new PresenceMember("user-1", 1)], false));
        }
    }

    internal sealed class SessionHubHost : IAsyncDisposable
    {
        private readonly WebApplication application;
        private readonly SessionHubState state;

        private SessionHubHost(WebApplication application, SessionHubState state, Uri address)
        {
            this.application = application;
            this.state = state;
            Address = address;
        }

        public Uri Address { get; }

        public int Negotiations => state.Negotiations;

        public static async Task<SessionHubHost> StartAsync(int refusalStatus = StatusCodes.Status401Unauthorized)
        {
            var state = new SessionHubState { RefusalStatus = refusalStatus };
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(state);
            builder.Services.AddSignalR(options => options.AddFilter<SessionFilter>());
            builder.Services.AddSingleton<SessionFilter>();
            var application = builder.Build();
            application.Use(async (context, next) =>
            {
                if (context.Request.Path.StartsWithSegments("/v1/realtime/negotiate"))
                {
                    state.CountNegotiation();
                }
                if (state.Ended && context.Request.Path.StartsWithSegments("/v1/realtime"))
                {
                    // The realm's refusal of an ended session's token, at negotiate and at the upgrade.
                    context.Response.StatusCode = state.RefusalStatus;
                    if (state.RefusalStatus == StatusCodes.Status401Unauthorized)
                    {
                        context.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
                    }
                    return;
                }
                await next(context);
            });
            application.MapHub<SessionHub>("/v1/realtime");
            await application.StartAsync(TestContext.Current.CancellationToken);
            var address = application.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            return new SessionHubHost(application, state, new Uri(address + "/"));
        }

        public YogabaseClient Client() => YogabaseClient.FromConfiguration(
            Configuration(Address.AbsoluteUri),
            new YogabaseClientOptions { AllowInsecureLoopback = true });

        public void EndSession() => state.SetEnded(true);

        public void StartSession() => state.SetEnded(false);

        /// <summary>Cuts each connection's transport without a close message, as a network fault does, so the client reconnects.</summary>
        public void DropTransports()
        {
            foreach (var connection in state.Connections.Values)
            {
                connection.GetHttpContext()?.Abort();
            }
        }

        public async Task WaitForCallAsync(string call, int count, TimeSpan timeout)
        {
            var deadline = DateTimeOffset.UtcNow + timeout;
            while (state.Calls.Count(recorded => recorded == call) < count)
            {
                if (DateTimeOffset.UtcNow > deadline)
                {
                    throw new TimeoutException($"'{call}' was not seen {count} times; calls: {string.Join(", ", state.Calls)}");
                }
                await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await application.StopAsync(CancellationToken.None);
            await application.DisposeAsync();
        }
    }
}
