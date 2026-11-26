using System.Net;
using System.Net.Http.Headers;
using Yogabase.Yogabase;

namespace Yogabase.Tests;

// What the gateway changed on 2026-11-25: signing out with the session's bearer revokes the session's refresh token
// (and the realm serves RFC 7009 revocation at /connect/revoke), a recovery code completes the sign-in the password
// started, and an authenticator's enrolment ends every refresh token the user holds while the enrolling client's
// identity cookie goes on authorizing.
public sealed partial class YogabaseClientTests
{
    private const string RevocationDiscovery =
        "{\"issuer\":\"http://localhost/p/11111111-1111-4111-8111-111111111111\","
        + "\"authorization_endpoint\":\"http://localhost/connect/authorize\","
        + "\"token_endpoint\":\"http://localhost/connect/token\","
        + "\"revocation_endpoint\":\"http://localhost/connect/revoke\"}";

    [Fact]
    public async Task SigningOutSendsTheSessionsBearerAndRevokesNothingElse()
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(10));
        await using var client = Client(SignOutGateway(seen, RevocationDiscovery, revoke: () => new(HttpStatusCode.OK)), store);

        await client.Auth.LogoutAsync(TestContext.Current.CancellationToken);

        var logout = Assert.Single(seen);
        Assert.Equal("/auth/logout", logout.Path);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "stored-access"), logout.Authorization);
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    // An access token within a minute of its expiry may lapse before the gateway reads it, and refreshing to sign out
    // would mint a session only to end it: the refresh token is revoked at the revocation endpoint instead.
    [Fact]
    public async Task SigningOutWithAnExpiringAccessTokenRevokesTheRefreshTokenAtTheRevocationEndpoint()
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddSeconds(30));
        await using var client = Client(SignOutGateway(seen, RevocationDiscovery, revoke: () => new(HttpStatusCode.OK)), store);

        await client.Auth.LogoutAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["/auth/logout", "/.well-known/openid-configuration", "/connect/revoke"], seen.Select(item => item.Path));
        Assert.All(seen, item => Assert.Null(item.Authorization));
        var revocation = ParseQuery(seen[2].Body);
        Assert.Equal("old-family", revocation["token"]);
        Assert.Equal("refresh_token", revocation["token_type_hint"]);
        Assert.Equal("yogabase-native-preview", revocation["client_id"]);
        Assert.Equal(3, revocation.Count);
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(400, "{\"error\":\"invalid_client\"}", "invalid_client")]
    [InlineData(503, "", "token_revocation_failed")]
    public async Task ARefusedRevocationKeepsTheStoredSessionSoTheSignOutCanBeRepeated(int status, string body, string code)
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-5));
        await using var client = Client(SignOutGateway(seen, RevocationDiscovery, revoke: () => Json((HttpStatusCode)status, body)), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.LogoutAsync(TestContext.Current.CancellationToken));

        Assert.Equal((status, code), (refused.StatusCode, refused.Code));
        var kept = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("stored-access", "old-family"), (kept!.AccessToken, kept.RefreshToken));
    }

    // A gateway from before 2026-11-25 advertises no revocation endpoint: there is nothing more to ask of it.
    [Fact]
    public async Task AGatewayWithoutARevocationEndpointIsSignedOutOfWithTheCookieAlone()
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-5));
        await using var client = Client(SignOutGateway(seen, Discovery(), revoke: () => throw new InvalidOperationException("not advertised")), store);

        await client.Auth.LogoutAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["/auth/logout", "/.well-known/openid-configuration"], seen.Select(item => item.Path));
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("https://elsewhere.example/connect/revoke")]
    [InlineData("http://localhost/connect/revocation")]
    [InlineData("http://localhost/connect/revoke?client=1")]
    [InlineData("")]
    public async Task ARevocationEndpointThatIsNotTheGatewaysOwnIsAnInvalidDiscoveryDocument(string endpoint)
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-5));
        var discovery = RevocationDiscovery.Replace("http://localhost/connect/revoke", endpoint, StringComparison.Ordinal);
        await using var client = Client(SignOutGateway(seen, discovery, revoke: () => new(HttpStatusCode.OK)), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.LogoutAsync(TestContext.Current.CancellationToken));

        Assert.Equal((502, "oidc_discovery_invalid"), (refused.StatusCode, refused.Code));
        Assert.DoesNotContain(seen, item => item.Body.Contains("old-family", StringComparison.Ordinal));
        Assert.NotNull(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ARecoveryCodeCompletesTheSignInThePasswordStarted()
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        var store = new InMemoryYogabaseSessionStore();
        await using var client = Client(SecondFactorGateway(seen, login: HttpStatusCode.Accepted, recovery: () => new(HttpStatusCode.NoContent)), store);

        var session = await client.Auth.SignInWithRecoveryCodeAsync("user@example.com", "pw", "recovery-1", TestContext.Current.CancellationToken);

        Assert.Equal(
            ["/auth/login", "/auth/mfa/recovery/use", "/.well-known/openid-configuration", "/connect/authorize", "/connect/token"],
            seen.Select(item => item.Path));
        Assert.Equal("{\"code\":\"recovery-1\"}", seen[1].Body);
        Assert.Equal("access-1", session.AccessToken);
        Assert.Equal("access-1", (await store.LoadAsync(TestContext.Current.CancellationToken))!.AccessToken);
    }

    [Fact]
    public async Task AnAccountWithoutMfaSignsInWithoutSpendingTheRecoveryCode()
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        await using var client = Client(SecondFactorGateway(seen, login: HttpStatusCode.NoContent, recovery: () => new(HttpStatusCode.NoContent)), new InMemoryYogabaseSessionStore());

        await client.Auth.SignInWithRecoveryCodeAsync("user@example.com", "pw", "recovery-1", TestContext.Current.CancellationToken);

        Assert.DoesNotContain(seen, item => item.Path == "/auth/mfa/recovery/use");
    }

    [Theory]
    [InlineData(400, "recovery_code_invalid")]
    [InlineData(401, "mfa_challenge_missing")]
    [InlineData(429, "authentication_rate_limited")]
    public async Task ARefusedRecoveryCodeRequestsNoToken(int status, string code)
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        await using var client = Client(
            SecondFactorGateway(seen, login: HttpStatusCode.Accepted, recovery: () => Json((HttpStatusCode)status, $"{{\"code\":\"{code}\"}}")),
            new InMemoryYogabaseSessionStore());

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() =>
            client.Auth.SignInWithRecoveryCodeAsync("user@example.com", "pw", "recovery-1", TestContext.Current.CancellationToken));

        Assert.Equal((status, code), (refused.StatusCode, refused.Code));
        Assert.DoesNotContain(seen, item => item.Path is "/connect/authorize" or "/connect/token");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" recovery-1")]
    public async Task AMalformedRecoveryCodeIsRefusedBeforeThePasswordIsSent(string recoveryCode)
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        await using var client = Client(SecondFactorGateway(seen, login: HttpStatusCode.Accepted, recovery: () => new(HttpStatusCode.NoContent)), new InMemoryYogabaseSessionStore());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.Auth.SignInWithRecoveryCodeAsync("user@example.com", "pw", recoveryCode, TestContext.Current.CancellationToken));

        Assert.Empty(seen);
    }

    // Confirming an authenticator ends every refresh token the user holds; the enrolling client's cookie authorizes
    // again, so the session it held is renewed at once rather than ending at its next refresh.
    [Fact]
    public async Task ConfirmingAnAuthenticatorRenewsTheSessionThisClientHeld()
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(10));
        await using var client = Client(SecondFactorGateway(seen, login: HttpStatusCode.NoContent, recovery: () => new(HttpStatusCode.NoContent)), store);

        await client.Auth.SetupMfaAsync(TestContext.Current.CancellationToken);
        await client.Auth.ConfirmMfaAsync("123456", TestContext.Current.CancellationToken);

        Assert.Equal(
            ["/auth/mfa/setup", "/auth/mfa/confirm", "/.well-known/openid-configuration", "/connect/authorize", "/connect/token"],
            seen.Select(item => item.Path));
        var renewed = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("access-1", "refresh-1"), (renewed!.AccessToken, renewed.RefreshToken));
    }

    // A refresh between the setup and the confirmation is refused (invalid_grant: the setup changed the stamp) and
    // ends the stored session; the confirmation still renews it, because the client held one when setup began.
    [Fact]
    public async Task ASessionEndedBetweenSetupAndConfirmationIsStillRenewed()
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(10));
        await using var client = Client(SecondFactorGateway(seen, login: HttpStatusCode.NoContent, recovery: () => new(HttpStatusCode.NoContent)), store);

        await client.Auth.SetupMfaAsync(TestContext.Current.CancellationToken);
        await store.ClearAsync(TestContext.Current.CancellationToken);
        await client.Auth.ConfirmMfaAsync("123456", TestContext.Current.CancellationToken);

        Assert.Equal("access-1", (await store.LoadAsync(TestContext.Current.CancellationToken))!.AccessToken);
    }

    // An enrolment the project required at sign-in (403 mfa_enrollment_required) holds no session: the user signs in
    // again, now with a second factor, and the confirmation requests no token.
    [Fact]
    public async Task ConfirmingAnAuthenticatorWithoutASessionRequestsNoToken()
    {
        var seen = new List<(string Path, string Body, AuthenticationHeaderValue? Authorization)>();
        var store = new InMemoryYogabaseSessionStore();
        await using var client = Client(SecondFactorGateway(seen, login: HttpStatusCode.NoContent, recovery: () => new(HttpStatusCode.NoContent)), store);

        await client.Auth.SetupMfaAsync(TestContext.Current.CancellationToken);
        await client.Auth.ConfirmMfaAsync("123456", TestContext.Current.CancellationToken);

        Assert.Equal(["/auth/mfa/setup", "/auth/mfa/confirm"], seen.Select(item => item.Path));
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    // After an enrolment on another device the stored refresh token is refused as invalid_grant: the session ends.
    [Fact]
    public async Task ARefreshRefusedAfterAnEnrolmentElsewhereEndsTheSession()
    {
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await using var client = RefreshGatewayClient([], () => Json(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}"), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.GetValidSessionAsync(TestContext.Current.CancellationToken));

        Assert.Equal((400, "invalid_grant"), (refused.StatusCode, refused.Code));
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
        Assert.Null(await client.Auth.GetValidSessionAsync(TestContext.Current.CancellationToken));
    }

    private static ScriptedHandler SignOutGateway(
        List<(string Path, string Body, AuthenticationHeaderValue? Authorization)> seen,
        string discovery,
        Func<HttpResponseMessage> revoke) => new(async (request, cancellationToken) =>
    {
        var path = request.RequestUri!.AbsolutePath;
        seen.Add((path, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken), request.Headers.Authorization));
        return path switch
        {
            "/auth/logout" => new HttpResponseMessage(HttpStatusCode.NoContent),
            "/.well-known/openid-configuration" => Json(HttpStatusCode.OK, discovery),
            "/connect/revoke" => revoke(),
            _ => throw new InvalidOperationException($"Signing out must not call {path}."),
        };
    });

    private static ScriptedHandler SecondFactorGateway(
        List<(string Path, string Body, AuthenticationHeaderValue? Authorization)> seen,
        HttpStatusCode login,
        Func<HttpResponseMessage> recovery) => new(async (request, cancellationToken) =>
    {
        var uri = request.RequestUri!;
        seen.Add((uri.AbsolutePath, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken), request.Headers.Authorization));
        return uri.AbsolutePath switch
        {
            "/auth/login" => new HttpResponseMessage(login),
            "/auth/mfa/recovery/use" => recovery(),
            "/auth/mfa/setup" => Json(HttpStatusCode.OK, "{\"sharedKey\":\"enrollment-secret\"}"),
            "/auth/mfa/confirm" => new HttpResponseMessage(HttpStatusCode.NoContent),
            "/.well-known/openid-configuration" => Json(HttpStatusCode.OK, Discovery()),
            "/connect/authorize" => Found($"{Callback}?code=code-1&state={ParseQuery(uri.Query)["state"]}"),
            "/connect/token" => Json(HttpStatusCode.OK, TokenBody),
            _ => throw new InvalidOperationException($"Unexpected call to {uri.AbsolutePath}."),
        };
    });
}
