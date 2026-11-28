using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Yogabase.Yogabase;

namespace Yogabase.Tests;

/// <summary>
/// The client contract's <c>x-yogabase-realtime.authenticationExpiry</c> (mirrored 2026-11-27, SHA-256
/// <c>7c783196…</c>): a connection whose session is ended is closed at its next hub call, and
/// otherwise within 30 seconds, by SignalR's close message with the error
/// <c>invalid_token: The session of this connection has ended.</c> and no reconnect allowed, which
/// also fails a call still pending on it; and a reconnect with that session's token is refused with
/// <c>401 invalid_token</c>. Driven against a real SignalR hub on loopback that does what the
/// product's realtime gateway does then: it answers the negotiation <c>401</c> with
/// <c>WWW-Authenticate: Bearer error="invalid_token"</c>, and writes that close message and aborts
/// the connection, at a hub call (which it does not run) or at its sweep. The client must name that
/// as the session ended, and must not reconnect.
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

    [Theory]
    [InlineData(EndedCallAnswer.CloseMessage)]
    [InlineData(EndedCallAnswer.HubRefusal)]
    public async Task AHubCallOfAnEndedSessionThrowsSessionEndedAndTheConnectionCloses(EndedCallAnswer answer)
    {
        await using var hub = await SessionHubHost.StartAsync(endedCallAnswer: answer);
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

        var closedWith = await closed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        if (answer == EndedCallAnswer.CloseMessage)
        {
            // The gateway's close names the session as ended and allows no reconnect.
            var ended = Assert.IsType<YogabaseApiException>(closedWith);
            Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (ended.StatusCode, ended.Code));
        }
        else
        {
            // An earlier gateway refused the call and then dropped the transport; were a reconnect
            // tried, its refusal would be named as the session ended.
            Assert.True(
                closedWith is null or YogabaseApiException { StatusCode: 401, Code: YogabaseRealtimeErrors.SessionEnded },
                closedWith?.ToString());
        }
        Assert.False(client.Realtime.IsConnected);

        var track = await Assert.ThrowsAsync<YogabaseApiException>(
            () => client.Realtime.TrackPresenceAsync("lobby", TestContext.Current.CancellationToken));
        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (track.StatusCode, track.Code));
    }

    [Theory]
    [InlineData(false)] // the product's gateway: no reconnect allowed
    [InlineData(true)] // a close that allowed one is not reconnected either
    public async Task TheGatewaysCloseOfAnEndedSessionRaisesClosedAsSessionEndedAndIsNeverReconnected(bool allowReconnect)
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
        await hub.WaitForCallAsync("Subscribe:scores", 1, Wait);
        Assert.Equal(1, hub.Negotiations);

        // The session ends with no hub call in flight: the gateway's sweep closes the connection.
        hub.EndSession();
        Assert.Equal(1, await hub.CloseEndedConnectionsAsync(allowReconnect));
        var exception = await closed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);

        var ended = Assert.IsType<YogabaseApiException>(exception);
        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (ended.StatusCode, ended.Code));
        Assert.False(client.Realtime.IsConnected);

        // Past the schedule's first two waits (0 and 2 seconds), nothing tried to reconnect.
        await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(1, hub.Negotiations);

        hub.StartSession();
        await client.Realtime.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.True(client.Realtime.IsConnected);
        await hub.WaitForCallAsync("Subscribe:scores", 2, Wait);
    }

    [Fact]
    public async Task ACallPendingWhenTheGatewayClosesAnEndedSessionThrowsSessionEnded()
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

        // The hub holds this call unanswered until the connection is aborted.
        var pending = client.Realtime.GetPresenceAsync(SessionHub.HeldTopic, TestContext.Current.CancellationToken);
        await hub.WaitForCallAsync($"GetPresence:{SessionHub.HeldTopic}", 1, Wait);
        hub.EndSession();
        Assert.Equal(1, await hub.CloseEndedConnectionsAsync(allowReconnect: false));

        var get = await Assert.ThrowsAsync<YogabaseApiException>(() => pending).WaitAsync(Wait, TestContext.Current.CancellationToken);
        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (get.StatusCode, get.Code));
        var ended = Assert.IsType<YogabaseApiException>(await closed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken));
        Assert.Equal((401, YogabaseRealtimeErrors.SessionEnded), (ended.StatusCode, ended.Code));
        Assert.Equal(1, hub.Negotiations);
    }

    [Fact]
    public async Task ACloseWithAnotherErrorIsNotCalledSessionEnded()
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

        Assert.Equal(1, await hub.CloseConnectionsAsync("server_shutting_down: The gateway is stopping.", allowReconnect: false));

        var exception = await closed.Task.WaitAsync(Wait, TestContext.Current.CancellationToken);
        var hubError = Assert.IsType<HubException>(exception);
        Assert.Contains("server_shutting_down", hubError.Message, StringComparison.Ordinal);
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

    /// <summary>How the loopback hub answers a hub call of an ended session.</summary>
    public enum EndedCallAnswer
    {
        /// <summary>As the product's gateway does since 2026-11-26: the close message, and the call is not run.</summary>
        CloseMessage,

        /// <summary>As an earlier gateway build did: the call refused with a <see cref="HubException"/>, then the transport aborted.</summary>
        HubRefusal,
    }

    internal sealed class SessionHubState
    {
        /// <summary>The product's <c>RealtimeSessionGuard.EndedCloseError</c>.</summary>
        public const string EndedCloseError = "invalid_token: The session of this connection has ended.";

        private int ended;
        private int negotiations;

        public ConcurrentQueue<string> Calls { get; } = new();
        public ConcurrentDictionary<string, HubCallerContext> Connections { get; } = new();
        public ConcurrentDictionary<string, HubConnectionContext> HubConnections { get; } = new();
        public EndedCallAnswer EndedCallAnswer { get; init; } = EndedCallAnswer.CloseMessage;
        public int RefusalStatus { get; init; } = StatusCodes.Status401Unauthorized;
        public bool Ended => Volatile.Read(ref ended) == 1;
        public int Negotiations => Volatile.Read(ref negotiations);
        public void SetEnded(bool value) => Volatile.Write(ref ended, value ? 1 : 0);
        public void CountNegotiation() => Interlocked.Increment(ref negotiations);
    }

    /// <summary>
    /// Writes the product's ended-session close message (<c>new CloseMessage(EndedCloseError,
    /// allowReconnect)</c>, as <c>RealtimeSessionGuard.CloseAsync</c> does) and aborts the connection.
    /// </summary>
    internal static async Task CloseAsync(HubConnectionContext connection, string error, bool allowReconnect)
    {
        try
        {
            await connection.WriteAsync(new CloseMessage(error, allowReconnect), CancellationToken.None);
        }
        finally
        {
            connection.Abort();
        }
    }

    /// <summary>
    /// The product's session check before every hub method. An ended session's call is not run: the
    /// connection is sent the close message and aborted, and the call gets no completion, as the
    /// product's <c>RealtimeSessionHubFilter</c> does; or, for <see cref="EndedCallAnswer.HubRefusal"/>,
    /// refused with <c>invalid_token</c> and the transport aborted a moment later.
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
            if (state.EndedCallAnswer == EndedCallAnswer.CloseMessage)
            {
                await CloseAsync(state.HubConnections[connection.ConnectionId], SessionHubState.EndedCloseError, allowReconnect: false);
                return null;
            }

            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200));
                connection.Abort();
            });
            throw new HubException(SessionHubState.EndedCloseError);
        }
    }

    /// <summary>
    /// Hands the hub's connections to the test as SignalR connects them, as the product's lifetime
    /// manager hands them to its session guard, so it can write a close message to one.
    /// </summary>
    internal sealed class TrackingLifetimeManager(
        SessionHubState state,
        ILogger<DefaultHubLifetimeManager<SessionHub>> logger) : DefaultHubLifetimeManager<SessionHub>(logger)
    {
        public override Task OnConnectedAsync(HubConnectionContext connection)
        {
            state.HubConnections[connection.ConnectionId] = connection;
            return base.OnConnectedAsync(connection);
        }

        public override Task OnDisconnectedAsync(HubConnectionContext connection)
        {
            state.HubConnections.TryRemove(connection.ConnectionId, out _);
            return base.OnDisconnectedAsync(connection);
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

        /// <summary>A topic whose snapshot the hub does not answer until the connection is aborted.</summary>
        public const string HeldTopic = "held";

        public async Task<PresenceSnapshot> GetPresence(string topic)
        {
            state.Calls.Enqueue($"GetPresence:{topic}");
            if (topic == HeldTopic)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, Context.ConnectionAborted);
            }
            return new PresenceSnapshot(topic, [new PresenceMember("user-1", 1)], false);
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

        public static async Task<SessionHubHost> StartAsync(
            int refusalStatus = StatusCodes.Status401Unauthorized,
            EndedCallAnswer endedCallAnswer = EndedCallAnswer.CloseMessage)
        {
            var state = new SessionHubState { RefusalStatus = refusalStatus, EndedCallAnswer = endedCallAnswer };
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(state);
            builder.Services.AddSignalR(options => options.AddFilter<SessionFilter>());
            builder.Services.AddSingleton<SessionFilter>();
            builder.Services.AddSingleton<HubLifetimeManager<SessionHub>, TrackingLifetimeManager>();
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

        /// <summary>
        /// The gateway's sweep of an ended session's connections: each is sent the ended-session close
        /// message and aborted. Returns how many there were.
        /// </summary>
        public Task<int> CloseEndedConnectionsAsync(bool allowReconnect) =>
            CloseConnectionsAsync(SessionHubState.EndedCloseError, allowReconnect);

        /// <summary>Sends each connection a close message with this error, and aborts it.</summary>
        public async Task<int> CloseConnectionsAsync(string error, bool allowReconnect)
        {
            var connections = state.HubConnections.Values.ToArray();
            foreach (var connection in connections)
            {
                await CloseAsync(connection, error, allowReconnect);
            }
            return connections.Length;
        }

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
