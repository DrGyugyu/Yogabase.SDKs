using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Yogabase.Yogabase;

namespace Yogabase.Tests;

// The answers the client cannot read as text at all (bytes that are not UTF-8, a body over the bound), and the one
// refusal of a refresh that says the refresh token itself is finished (RFC 6749 section 5.2, invalid_grant).
public sealed partial class YogabaseClientTests
{
    [Theory]
    [InlineData("not-utf8")]
    [InlineData("oversized")]
    public async Task SignInRefusesATokenAnswerThatIsNotBoundedTextAndStoresNothing(string variant)
    {
        var store = new InMemoryYogabaseSessionStore();
        await using var client = Client(SignInThenToken(() => UnreadableAnswer(HttpStatusCode.OK, variant)), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.SignInWithPasswordAsync("user@example.com", "pw", cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal((502, "token_response_invalid"), (refused.StatusCode, refused.Code));
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    // A 2xx answer means the gateway redeemed the refresh token, whatever the body turned out to be.
    [Theory]
    [InlineData("not-utf8")]
    [InlineData("oversized")]
    public async Task ARefreshAnswerThatIsNotBoundedTextEndsTheSession(string variant)
    {
        var bodies = new List<string>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await using var client = RefreshGatewayClient(bodies, () => UnreadableAnswer(HttpStatusCode.OK, variant), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal((502, "token_response_invalid"), (refused.StatusCode, refused.Code));
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
        var ended = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));
        Assert.Equal((401, "refresh_token_missing"), (ended.StatusCode, ended.Code));
        Assert.Single(bodies);
    }

    // The gateway says the refresh token is invalid, expired, revoked or already redeemed: no later refresh can succeed,
    // so a session kept would report a signed-in user whose every call fails. This is also where a refresh whose 2xx
    // answer was lost on the way (a cancelled call, a dropped connection) ends: its next refresh replays the spent token.
    [Fact]
    public async Task ARefreshTheGatewayRefusesAsInvalidGrantEndsTheSession()
    {
        var bodies = new List<string>();
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(30));
        await using var client = RefreshGatewayClient(
            bodies,
            () => Json(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\",\"error_description\":\"The specified refresh token is no longer valid.\"}"),
            store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal((400, "invalid_grant"), (refused.StatusCode, refused.Code));
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
        Assert.Null(await client.Auth.GetValidSessionAsync(TestContext.Current.CancellationToken));
        Assert.Equal("old-family", ParseQuery(Assert.Single(bodies))["refresh_token"]);
    }

    // Any other refusal says nothing about the refresh token: the request, the client or the moment was wrong.
    [Theory]
    [InlineData(400, "{\"error\":\"invalid_request\"}", "invalid_request")]
    [InlineData(400, "{\"error\":\"invalid_client\"}", "invalid_client")]
    [InlineData(400, "{\"error\":42}", "token_request_failed")]
    [InlineData(400, "invalid_grant", "token_request_failed")]
    [InlineData(400, "[\"invalid_grant\"]", "token_request_failed")]
    [InlineData(401, "{\"error\":\"invalid_grant\"}", "invalid_grant")]
    [InlineData(429, "{\"error\":\"invalid_grant\"}", "invalid_grant")]
    [InlineData(500, "{\"error\":\"invalid_grant\"}", "invalid_grant")]
    public async Task ARefreshTheGatewayRefusesForAnotherReasonKeepsTheSession(int status, string body, string code)
    {
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await using var client = RefreshGatewayClient([], () => Json((HttpStatusCode)status, body), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal((status, code), (refused.StatusCode, refused.Code));
        var kept = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("stored-access", "old-family", UserA), (kept!.AccessToken, kept.RefreshToken, kept.Subject));
    }

    // A refusal keeps its status when its body cannot be read; the body only ever added a code and a description.
    [Theory]
    [InlineData("not-utf8")]
    [InlineData("oversized")]
    [InlineData("lone-surrogate")]
    public async Task ATokenRefusalWhoseBodyCannotBeReadIsStillTheGatewaysRefusal(string variant)
    {
        var store = await SessionStoreAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await using var client = RefreshGatewayClient([], () => UnreadableAnswer(HttpStatusCode.BadRequest, variant), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal((400, "token_request_failed"), (refused.StatusCode, refused.Code));
        Assert.NotNull(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("not-utf8")]
    [InlineData("oversized")]
    [InlineData("lone-surrogate")]
    public async Task ADiscoveryAnswerThatCannotBeReadIsRefusedBeforeThePasswordIsSent(string variant)
    {
        var paths = new List<string>();
        var store = new InMemoryYogabaseSessionStore();
        await using var client = Client(
            new ScriptedHandler((request, _) =>
            {
                paths.Add(request.RequestUri!.AbsolutePath);
                return Task.FromResult(request.RequestUri.AbsolutePath == "/.well-known/openid-configuration"
                    ? UnreadableAnswer(HttpStatusCode.OK, variant)
                    : new HttpResponseMessage(HttpStatusCode.NoContent));
            }),
            store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal((401, "refresh_token_missing"), (refused.StatusCode, refused.Code));
        Assert.Empty(paths);

        await store.SaveAsync(
            new YogabaseTokenSet { AccessToken = "stored-access", RefreshToken = "old-family", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) },
            TestContext.Current.CancellationToken);
        refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal((502, "oidc_discovery_invalid"), (refused.StatusCode, refused.Code));
        Assert.Equal(["/.well-known/openid-configuration"], paths);
        Assert.Equal("old-family", (await store.LoadAsync(TestContext.Current.CancellationToken))!.RefreshToken);
    }

    // The headless sign-in up to the token endpoint, which gives the scripted answer.
    private static ScriptedHandler SignInThenToken(Func<HttpResponseMessage> token) => new((request, _) =>
    {
        var uri = request.RequestUri!;
        return Task.FromResult(uri.AbsolutePath switch
        {
            "/auth/login" => new HttpResponseMessage(HttpStatusCode.NoContent),
            "/.well-known/openid-configuration" => Json(HttpStatusCode.OK, Discovery()),
            "/connect/authorize" => Found($"{Callback}?code=code-1&state={ParseQuery(uri.Query)["state"]}"),
            _ => token(),
        });
    });

    // An answer whose body no client can use as text: a byte that is not UTF-8, more than the 256 KiB a token or
    // discovery answer may be, or JSON whose every string holds an escaped lone surrogate.
    private static HttpResponseMessage UnreadableAnswer(HttpStatusCode status, string variant)
    {
        var bytes = variant switch
        {
            "not-utf8" => [.. "{\"error\":\"invalid_grant\",\"access_token\":\""u8, 0xFF, .. "\"}"u8],
            "oversized" => Encoding.ASCII.GetBytes("{\"error\":\"invalid_grant\",\"padding\":\"" + new string('a', 256 * 1024) + "\"}"),
            _ => Encoding.ASCII.GetBytes(
                "{\"error\":\"" + LoneSurrogate + "\",\"error_description\":\"" + LoneSurrogate + "\",\"issuer\":\"" + LoneSurrogate + "\"}"),
        };
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return new HttpResponseMessage(status) { Content = content };
    }
}
