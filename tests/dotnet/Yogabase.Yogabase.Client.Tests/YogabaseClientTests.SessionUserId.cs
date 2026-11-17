using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Yogabase.Yogabase;

namespace Yogabase.Tests;

// The session's user id (Subject). The gateway's OpenIddict server encrypts every access token for itself (seen on
// 2026-11-17: a five-part JWE of about 6.6 KB), so a client cannot read the user from it and must not try. The user id
// is the sub of the identity token the token endpoint returns beside it for the openid scope, which the bootstrap
// always grants, held to this client and to that access token.
public sealed partial class YogabaseClientTests
{
    private const string UserA = "3f2b8c1e-5d4a-4e6f-9a7b-1c2d3e4f5a6b";
    private const string UserB = "8e7d6c5b-4a3f-4e2d-9c1b-0a9f8e7d6c5b";
    private const string IdentityIssuer = "http://localhost/p/11111111-1111-4111-8111-111111111111";
    private const string PublicClientId = "yogabase-native-preview";
    private static readonly RSA IdentityTokenKey = RSA.Create(2048);

    [Fact]
    public async Task PasswordSignInReadsTheUserIdFromTheIdentityTokenBesideAnEncryptedAccessToken()
    {
        var accessToken = EncryptedAccessToken();
        var seen = new List<(string Path, string Query, string Body)>();
        var store = new InMemoryYogabaseSessionStore();
        await using var client = Client(
            SignInGateway(
                seen,
                () => new(HttpStatusCode.NoContent),
                state => Found($"{Callback}?code=code-1&state={state}"),
                tokens: () => TokenResponse(accessToken, IdentityToken(IdentityClaims(UserA, accessToken)))),
            store);

        var session = await client.Auth.SignInWithPasswordAsync("user@example.com", "pw", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(5, accessToken.Split('.').Length);
        Assert.Equal((accessToken, UserA), (session.AccessToken, session.Subject));
        Assert.Equal(UserA, (await store.LoadAsync(TestContext.Current.CancellationToken))!.Subject);
        Assert.Equal(UserA, (await client.Auth.GetSessionAsync(TestContext.Current.CancellationToken))!.Subject);
        Assert.Contains("openid", ParseQuery(seen[2].Query)["scope"].Split(' '));
    }

    [Theory]
    [InlineData("as-issued")]
    [InlineData("audience-list-with-authorized-party")]
    [InlineData("audience-without-authorized-party")]
    [InlineData("without-access-token-hash")]
    [InlineData("expired-by-this-device-clock")]
    [InlineData("rs512")]
    public async Task SignInReadsTheUserIdOfAnIdentityTokenIssuedToThisClient(string variant)
    {
        var accessToken = EncryptedAccessToken();
        var store = new InMemoryYogabaseSessionStore();
        await using var client = TokenEndpointClient(TokenResponse(accessToken, AcceptedIdentityToken(variant, accessToken)), store);

        var session = await client.Auth.SignInWithPasswordAsync("user@example.com", "pw", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(UserA, session.Subject);
        Assert.Equal(UserA, (await store.LoadAsync(TestContext.Current.CancellationToken))!.Subject);
    }

    [Theory]
    [InlineData("another-issuer", "id_token_invalid")]
    [InlineData("issuer-with-trailing-slash", "id_token_invalid")]
    [InlineData("no-issuer", "id_token_invalid")]
    [InlineData("another-audience", "id_token_invalid")]
    [InlineData("audience-list-without-this-client", "id_token_invalid")]
    [InlineData("no-audience", "id_token_invalid")]
    [InlineData("another-authorized-party", "id_token_invalid")]
    [InlineData("two-audiences-without-authorized-party", "id_token_invalid")]
    [InlineData("another-access-token", "id_token_invalid")]
    [InlineData("no-subject", "id_token_invalid")]
    [InlineData("blank-subject", "id_token_invalid")]
    [InlineData("padded-subject", "id_token_invalid")]
    [InlineData("numeric-subject", "id_token_invalid")]
    [InlineData("oversized-subject", "id_token_invalid")]
    [InlineData("unsigned", "id_token_invalid")]
    [InlineData("symmetric", "id_token_invalid")]
    [InlineData("encrypted", "id_token_invalid")]
    [InlineData("payload-not-json", "id_token_invalid")]
    [InlineData("payload-not-an-object", "id_token_invalid")]
    [InlineData("oversized", "id_token_invalid")]
    [InlineData("header-invalid-utf8", "id_token_invalid")]
    [InlineData("audience-invalid-utf8", "id_token_invalid")]
    [InlineData("subject-invalid-utf8", "id_token_invalid")]
    [InlineData("subject-lone-surrogate", "id_token_invalid")]
    [InlineData("access-token-hash-lone-surrogate", "id_token_invalid")]
    [InlineData("not-a-string", "token_response_invalid")]
    public async Task SignInRefusesAnIdentityTokenNotIssuedToThisClientAndStoresNoUserId(string variant, string code)
    {
        var accessToken = EncryptedAccessToken();
        var store = new InMemoryYogabaseSessionStore();
        await using var client = TokenEndpointClient(
            TokenResponse(accessToken, variant == "not-a-string" ? 42 : RefusedIdentityToken(variant, accessToken)),
            store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.SignInWithPasswordAsync("user@example.com", "pw", cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal((502, code), (refused.StatusCode, refused.Code));
        Assert.DoesNotContain(accessToken, refused.Message, StringComparison.Ordinal);
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    // A token whose header names no asymmetric algorithm but which has the shape of a signed JWT (three non-empty
    // parts), so that the algorithm check refuses it, not the shape check.
    [Theory]
    [InlineData("none")]
    [InlineData("None")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("HS256")]
    [InlineData("rs256")]
    public async Task SignInRefusesAnIdentityTokenNotSignedWithAnAsymmetricAlgorithm(string? algorithm)
    {
        var accessToken = EncryptedAccessToken();
        var header = new Dictionary<string, object>(StringComparer.Ordinal) { ["kid"] = "signing-1", ["typ"] = "JWT" };
        if (algorithm is not null)
        {
            header["alg"] = algorithm;
        }
        var idToken = WithHeader(IdentityToken(IdentityClaims(UserA, accessToken)), JsonSerializer.SerializeToUtf8Bytes(header));
        var store = new InMemoryYogabaseSessionStore();
        await using var client = TokenEndpointClient(TokenResponse(accessToken, idToken), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.SignInWithPasswordAsync("user@example.com", "pw", cancellationToken: TestContext.Current.CancellationToken));

        Assert.All(idToken.Split('.'), part => Assert.NotEmpty(part));
        Assert.Equal((502, "id_token_invalid"), (refused.StatusCode, refused.Code));
        Assert.Contains("is not signed with an asymmetric algorithm", refused.Message, StringComparison.Ordinal);
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    // A string the token response's JSON parses but that cannot be read back as one: an escaped lone surrogate.
    [Theory]
    [InlineData("access_token")]
    [InlineData("refresh_token")]
    [InlineData("id_token")]
    public async Task SignInRefusesATokenResponseWithAnUnreadableStringAndStoresNothing(string field)
    {
        const string Marker = "unreadable-string";
        var accessToken = EncryptedAccessToken();
        var response = field switch
        {
            "access_token" => TokenResponse(Marker, idToken: null),
            "refresh_token" => TokenResponse(accessToken, idToken: null).Replace("refresh-2", Marker, StringComparison.Ordinal),
            _ => TokenResponse(accessToken, Marker),
        };
        var store = new InMemoryYogabaseSessionStore();
        await using var client = TokenEndpointClient(response.Replace(Marker, LoneSurrogate, StringComparison.Ordinal), store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.SignInWithPasswordAsync("user@example.com", "pw", cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal((502, "token_response_invalid"), (refused.StatusCode, refused.Code));
        Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SignInWithoutAnIdentityTokenLeavesTheUserIdUnknownAndNeverReadsTheAccessToken()
    {
        // A three-part access token whose payload names a user: a client still treats an access token as opaque.
        var readable = IdentityToken(IdentityClaims(UserA, "unrelated"));
        var store = new InMemoryYogabaseSessionStore();
        await using var client = TokenEndpointClient(TokenResponse(readable, idToken: null), store);

        var session = await client.Auth.SignInWithPasswordAsync("user@example.com", "pw", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(readable, session.AccessToken);
        Assert.Null(session.Subject);
        Assert.Null((await store.LoadAsync(TestContext.Current.CancellationToken))!.Subject);
    }

    [Fact]
    public async Task RefreshReadsTheUserIdFromTheIdentityTokenAndKeepsItWhenNoneComes()
    {
        var accessToken = EncryptedAccessToken();
        var response = TokenResponse(accessToken, IdentityToken(IdentityClaims(UserA, accessToken)));
        var handler = new ScriptedHandler((request, _) => Task.FromResult(Json(
            HttpStatusCode.OK,
            request.RequestUri!.AbsolutePath == "/.well-known/openid-configuration" ? Discovery() : response)));
        var store = await ExpiredStoreAsync(); // a session an earlier client stored with no user id
        await using var client = Client(handler, store);
        Assert.Null((await store.LoadAsync(TestContext.Current.CancellationToken))!.Subject);

        Assert.Equal(UserA, (await client.Auth.RefreshAsync(TestContext.Current.CancellationToken)).Subject);

        response = TokenResponse(accessToken, idToken: null);
        Assert.Equal(UserA, (await client.Auth.RefreshAsync(TestContext.Current.CancellationToken)).Subject);
        Assert.Equal(UserA, (await store.LoadAsync(TestContext.Current.CancellationToken))!.Subject);
    }

    [Fact]
    public async Task RefreshRefusesAnIdentityTokenNamingAnotherUserIdAndKeepsTheSession()
    {
        var accessToken = EncryptedAccessToken();
        var handler = new ScriptedHandler((request, _) => Task.FromResult(Json(
            HttpStatusCode.OK,
            request.RequestUri!.AbsolutePath == "/.well-known/openid-configuration"
                ? Discovery()
                : TokenResponse(accessToken, IdentityToken(IdentityClaims(UserB, accessToken))))));
        var store = new InMemoryYogabaseSessionStore();
        await store.SaveAsync(new YogabaseTokenSet
        {
            AccessToken = "expired",
            RefreshToken = "old-family",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            Subject = UserA,
        }, TestContext.Current.CancellationToken);
        await using var client = Client(handler, store);

        var refused = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Auth.RefreshAsync(TestContext.Current.CancellationToken));

        Assert.Equal((502, "id_token_invalid"), (refused.StatusCode, refused.Code));
        var kept = await store.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("expired", "old-family", UserA), (kept!.AccessToken, kept.RefreshToken, kept.Subject));
    }

    private static YogabaseClient TokenEndpointClient(string tokenResponse, InMemoryYogabaseSessionStore store) => Client(
        SignInGateway([], () => new(HttpStatusCode.NoContent), state => Found($"{Callback}?code=code-1&state={state}"), tokens: () => tokenResponse),
        store);

    private static string AcceptedIdentityToken(string variant, string accessToken)
    {
        var claims = IdentityClaims(UserA, accessToken);
        switch (variant)
        {
            case "audience-list-with-authorized-party":
                claims["aud"] = (string[])[PublicClientId, "yogabase:project:11111111-1111-4111-8111-111111111111"];
                break;
            case "audience-without-authorized-party":
                claims.Remove("azp");
                break;
            case "without-access-token-hash":
                claims.Remove("at_hash");
                break;
            case "expired-by-this-device-clock":
                claims["iat"] = DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeSeconds();
                claims["exp"] = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
                break;
            case "rs512":
                claims["at_hash"] = AccessTokenHash(accessToken, HashAlgorithmName.SHA512);
                return IdentityToken(claims, "RS512");
        }

        return IdentityToken(claims);
    }

    private static string RefusedIdentityToken(string variant, string accessToken)
    {
        var claims = IdentityClaims(UserA, accessToken);
        switch (variant)
        {
            case "another-issuer":
                claims["iss"] = "http://localhost/p/33333333-3333-4333-8333-333333333333";
                break;
            case "issuer-with-trailing-slash":
                claims["iss"] = IdentityIssuer + "/";
                break;
            case "no-issuer":
                claims.Remove("iss");
                break;
            case "another-audience":
                claims["aud"] = "another-client";
                claims.Remove("azp");
                break;
            case "audience-list-without-this-client":
                claims["aud"] = (string[])["another-client"];
                claims.Remove("azp");
                break;
            case "no-audience":
                claims.Remove("aud");
                break;
            case "another-authorized-party":
                claims["azp"] = "another-client";
                break;
            case "two-audiences-without-authorized-party":
                claims["aud"] = (string[])[PublicClientId, "another-client"];
                claims.Remove("azp");
                break;
            case "another-access-token":
                claims["at_hash"] = AccessTokenHash(EncryptedAccessToken(), HashAlgorithmName.SHA256);
                break;
            case "no-subject":
                claims.Remove("sub");
                break;
            case "blank-subject":
                claims["sub"] = " ";
                break;
            case "padded-subject":
                claims["sub"] = UserA + " ";
                break;
            case "numeric-subject":
                claims["sub"] = 42;
                break;
            case "oversized-subject":
                claims["sub"] = new string('a', 257);
                break;
            case "oversized":
                claims["padding"] = new string('a', 64 * 1024);
                break;
            case "unsigned":
                return IdentityToken(claims, "none");
            case "symmetric":
                return IdentityToken(claims, "HS256");
            case "encrypted":
                return EncryptedAccessToken();
            case "payload-not-json":
                return WithPayload(IdentityToken(claims), "not json"u8.ToArray());
            case "payload-not-an-object":
                return WithPayload(IdentityToken(claims), "[1]"u8.ToArray());
            case "header-invalid-utf8":
                return WithHeader(
                    IdentityToken(claims),
                    WithRawString(new(StringComparer.Ordinal) { ["alg"] = "RS256", ["typ"] = "JWT" }, "alg", InvalidUtf8));
            case "audience-invalid-utf8":
                return WithPayload(IdentityToken(claims), WithRawString(claims, "aud", InvalidUtf8));
            case "subject-invalid-utf8":
                return WithPayload(IdentityToken(claims), WithRawString(claims, "sub", InvalidUtf8));
            case "subject-lone-surrogate":
                return WithPayload(IdentityToken(claims), WithRawString(claims, "sub", Encoding.ASCII.GetBytes(LoneSurrogate)));
            case "access-token-hash-lone-surrogate":
                return WithPayload(IdentityToken(claims), WithRawString(claims, "at_hash", Encoding.ASCII.GetBytes(LoneSurrogate)));
        }

        return IdentityToken(claims);
    }

    // What System.Text.Json parses as a string but cannot read back as one, and its serializer never writes: a byte that
    // is not UTF-8, and an escaped high surrogate with no low surrogate after it.
    private static readonly byte[] InvalidUtf8 = [0xFF];
    private const string LoneSurrogate = "\\ud800";

    // The object as JSON, with one string member's contents replaced by the given raw bytes.
    private static byte[] WithRawString(Dictionary<string, object> values, string name, byte[] contents)
    {
        const string Marker = "raw-string-contents";
        var json = JsonSerializer.Serialize(new Dictionary<string, object>(values, StringComparer.Ordinal) { [name] = Marker });
        var at = json.IndexOf(Marker, StringComparison.Ordinal);
        return [.. Encoding.UTF8.GetBytes(json[..at]), .. contents, .. Encoding.UTF8.GetBytes(json[(at + Marker.Length)..])];
    }

    // The claims the gateway's identity token carries for a user signed in by this client.
    private static Dictionary<string, object> IdentityClaims(string subject, string accessToken)
    {
        var now = DateTimeOffset.UtcNow;
        return new(StringComparer.Ordinal)
        {
            ["iss"] = IdentityIssuer,
            ["aud"] = PublicClientId,
            ["azp"] = PublicClientId,
            ["sub"] = subject,
            ["at_hash"] = AccessTokenHash(accessToken, HashAlgorithmName.SHA256),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(20).ToUnixTimeSeconds(),
        };
    }

    // A compact JWS signed as the gateway signs it (RS256 with its own key). The client does not check the signature.
    private static string IdentityToken(Dictionary<string, object> claims, string algorithm = "RS256")
    {
        var header = Base64UrlText(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["alg"] = algorithm,
            ["kid"] = "signing-1",
            ["typ"] = "JWT",
        }));
        var payload = Base64UrlText(JsonSerializer.SerializeToUtf8Bytes(claims));
        var input = Encoding.ASCII.GetBytes(header + "." + payload);
        byte[] signature = algorithm switch
        {
            "none" => [],
            "HS256" => HMACSHA256.HashData(Encoding.ASCII.GetBytes("a secret no public client holds"), input),
            "RS512" => IdentityTokenKey.SignData(input, HashAlgorithmName.SHA512, RSASignaturePadding.Pkcs1),
            _ => IdentityTokenKey.SignData(input, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
        };
        return header + "." + payload + "." + Base64UrlText(signature);
    }

    // The shape of the gateway's access token: a five-part JWE (RSA-OAEP, A256CBC-HS512) of about 6.6 KB, encrypted
    // for the gateway alone. Random bytes stand in for its encrypted parts.
    private static string EncryptedAccessToken()
    {
        var header = Base64UrlText(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["alg"] = "RSA-OAEP",
            ["enc"] = "A256CBC-HS512",
            ["kid"] = "encryption-1",
            ["typ"] = "at+jwt",
            ["cty"] = "JWT",
        }));
        return string.Join(
            '.',
            header,
            Base64UrlText(RandomNumberGenerator.GetBytes(256)),
            Base64UrlText(RandomNumberGenerator.GetBytes(16)),
            Base64UrlText(RandomNumberGenerator.GetBytes(4512)),
            Base64UrlText(RandomNumberGenerator.GetBytes(32)));
    }

    // OpenID Connect Core 1.0 §3.1.3.6: the left half of the hash of the access token's ASCII octets.
    private static string AccessTokenHash(string accessToken, HashAlgorithmName hash)
    {
        var octets = Encoding.ASCII.GetBytes(accessToken);
        var digest = hash == HashAlgorithmName.SHA512 ? SHA512.HashData(octets) : SHA256.HashData(octets);
        return Base64UrlText(digest[..(digest.Length / 2)]);
    }

    private static string WithHeader(string token, byte[] header)
    {
        var parts = token.Split('.');
        parts[0] = Base64UrlText(header);
        return string.Join('.', parts);
    }

    private static string WithPayload(string token, byte[] payload)
    {
        var parts = token.Split('.');
        parts[1] = Base64UrlText(payload);
        return string.Join('.', parts);
    }

    private static string TokenResponse(string accessToken, object? idToken)
    {
        var response = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["access_token"] = accessToken,
            ["token_type"] = "Bearer",
            ["expires_in"] = 3600,
            ["scope"] = "openid offline_access",
            ["refresh_token"] = "refresh-2",
        };
        if (idToken is not null)
        {
            response["id_token"] = idToken;
        }

        return JsonSerializer.Serialize(response);
    }

    private static string Base64UrlText(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
