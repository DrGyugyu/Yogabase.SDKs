using System.Net;
using Yogabase.Yogabase;

namespace Yogabase.Tests;

// What a refresh does to the stored session. The gateway's OpenIddict server rotates refresh tokens with no reuse
// leeway: once it has answered a refresh grant with a 2xx it has redeemed the refresh token the request carried, and
// presenting that token again revokes the whole grant. So an answer the client refuses ends the session, while a
// refresh the gateway never answered keeps it, and a refused sign-in leaves the session it would have replaced alone.
public sealed partial class YogabaseClientTests
{
    // Every refresh after a sign-in: the session knows its user, and the identity token names that user again, bound
    // to the new access token beside it.
    [Fact]
    public async Task RefreshKeepsTheUserIdWhenTheIdentityTokenNamesTheSameUser()
    {
        var accessToken = EncryptedAccessToken();
        var bodies = new List<string>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await using var client = RefreshGatewayClient(
            bodies,
            () => Json(HttpStatusCode.OK, TokenResponse(accessToken, IdentityToken(IdentityClaims(UserA, accessToken)))),
            store);

        var session = await client.Auth.GetValidSessionAsync(TestContext.Current.CancellationToken);

        Assert.Equal((accessToken, UserA), (session!.AccessToken, session.Subject));
        var stored = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal((accessToken, "refresh-2", UserA), (stored!.AccessToken, stored.RefreshToken, stored.Subject));
        Assert.Equal("old-family", ParseQuery(Assert.Single(bodies))["refresh_token"]);
    }

    [Theory]
    [InlineData("another-user", "id_token_invalid")]
    [InlineData("another-access-token", "id_token_invalid")]
    [InlineData("subject-lone-surrogate", "id_token_invalid")]
    [InlineData("expires-in-out-of-range", "token_response_invalid")]
    public async Task ARefusedRefreshAnswerEndsTheSessionAndNeverReplaysItsSpentRefreshToken(string variant, string code)
    {
        var accessToken = EncryptedAccessToken();
        var answer = variant switch
        {
            "another-user" => TokenResponse(accessToken, IdentityToken(IdentityClaims(UserB, accessToken))),
            "expires-in-out-of-range" => TokenResponse(accessToken, IdentityToken(IdentityClaims(UserA, accessToken)))
                .Replace("\"expires_in\":3600", "\"expires_in\":86401", StringComparison.Ordinal),
            _ => TokenResponse(accessToken, RefusedIdentityToken(variant, accessToken)),
        };
        var bodies = new List<string>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await using var client = RefreshGatewayClient(bodies, () => Json(HttpStatusCode.OK, answer), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal((502, code), (refused.StatusCode, refused.Code));
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
        Assert.Null(await client.Auth.GetValidSessionAsync(TestContext.Current.CancellationToken));
        var ended = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.Equal((401, "refresh_token_missing"), (ended.StatusCode, ended.Code));
        Assert.Equal("old-family", ParseQuery(Assert.Single(bodies))["refresh_token"]);
    }

    // A refresh the gateway did not answer with a 2xx redeemed nothing: the stored refresh token is still the live one.
    [Fact]
    public async Task ARefreshTheGatewayDoesNotAnswerKeepsTheSession()
    {
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await using var client = RefreshGatewayClient([], () => Json(HttpStatusCode.ServiceUnavailable, "{}"), store);

        var failed = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal(503, failed.StatusCode);
        var kept = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("stored-access", "old-family", UserA), (kept!.AccessToken, kept.RefreshToken, kept.Subject));
    }

    [Fact]
    public async Task ARefusedSignInKeepsTheSessionAlreadyStored()
    {
        var accessToken = EncryptedAccessToken();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(30));
        await using var client = TokenEndpointClient(TokenResponse(accessToken, RefusedIdentityToken("another-issuer", accessToken)), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.SignInWithPasswordAsync("user@example.com", "pw", cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal((502, "id_token_invalid"), (refused.StatusCode, refused.Code));
        var kept = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("stored-access", "old-family", UserA), (kept!.AccessToken, kept.RefreshToken, kept.Subject));
    }

    // A sign-in is refused when a logout or another sign-in overtook it. A session the client ended itself because a
    // refresh answer was refused is neither: signing in again is how the user gets out of it.
    [Fact]
    public async Task ASignInInProgressCompletesAfterARefusedRefreshEndsTheOldSession()
    {
        var accessToken = EncryptedAccessToken();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        // UserB's identity token: refused as the refresh of UserA's session, accepted as a new sign-in.
        await using var client = RefreshGatewayClient(
            [],
            () => Json(HttpStatusCode.OK, TokenResponse(accessToken, IdentityToken(IdentityClaims(UserB, accessToken)))),
            store);
        YogabaseApiException? refused = null;

        var session = await client.Auth.SignInWithPkceAsync(
            new YogabasePkceOptions
            {
                RedirectUri = new Uri(Callback),
                OpenBrowserAsync = async (authorize, cancellationToken) =>
                {
                    refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(cancellationToken));
                    Assert.Null(await store.LoadAsync(cancellationToken));
                    return new Uri($"{Callback}?code=code-1&state={ParseQuery(authorize.Query)["state"]}");
                },
            },
            TestContext.Current.CancellationToken);

        Assert.Equal((502, "id_token_invalid"), (refused!.StatusCode, refused.Code));
        Assert.Equal(UserB, session.Subject);
        var stored = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal((accessToken, UserB), (stored!.AccessToken, stored.Subject));
    }

    // A gateway whose token endpoint gives one answer to every grant, recording each request body.
    private static YogabaseClient RefreshGatewayClient(
        List<string> bodies,
        Func<HttpResponseMessage> answer,
        InMemoryYogabaseSessionStore store) => Client(
        new ScriptedHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri!.AbsolutePath == "/.well-known/openid-configuration")
            {
                return Json(HttpStatusCode.OK, Discovery());
            }

            bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return answer();
        }),
        store);

    // A session this client signed in as UserA, whose access token expires at the given time.
    private static async Task<InMemoryYogabaseSessionStore> SessionStoreAsync(DateTimeOffset expiresAt)
    {
        var store = new InMemoryYogabaseSessionStore();
        await store.SaveAsync(new YogabaseTokenSet
        {
            AccessToken = "stored-access",
            RefreshToken = "old-family",
            ExpiresAt = expiresAt,
            Subject = UserA,
        }, TestContext.Current.CancellationToken);
        return store;
    }
}
