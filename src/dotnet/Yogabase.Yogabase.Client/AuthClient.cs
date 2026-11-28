using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Yogabase.Yogabase;

internal sealed class YogabaseAuthClient : IYogabaseAuth, IDisposable
{
    private static readonly TimeSpan RefreshSkew = TimeSpan.FromMinutes(1);
    private static readonly char[] EqualsSeparator = { '=' };

    // The gateway's identity token is about a kilobyte; its access token is the large one.
    private const int MaximumIdentityTokenLength = 64 * 1024;
    private const int MaximumSubjectLength = 256;
    private readonly YogabaseClientConfiguration configuration;
    private readonly YogabaseClientOptions options;
    private readonly IYogabaseSessionStore store;
    private readonly SemaphoreSlim sessionMutationGate = new(1, 1);
    private YogabaseHttpTransport? transport;
    private OidcEndpoints? endpoints;
    private long sessionGeneration;
    private int renewAfterEnrolment; // 1 once a setup began while a session was held

    internal YogabaseAuthClient(
        YogabaseClientConfiguration configuration,
        YogabaseClientOptions options,
        IYogabaseSessionStore store)
    {
        this.configuration = configuration;
        this.options = options;
        this.store = store;
    }

    internal void AttachTransport(YogabaseHttpTransport value) => transport = value;

    public async Task<YogabaseSession?> GetSessionAsync(CancellationToken cancellationToken = default)
    {
        var tokens = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        return tokens is null ? null : YogabaseSession.FromTokenSet(tokens);
    }

    public async Task<YogabaseSession?> GetValidSessionAsync(CancellationToken cancellationToken = default)
    {
        var accessToken = await GetValidAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        var tokens = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        return tokens is null ? null : YogabaseSession.FromTokenSet(tokens);
    }

    public async Task SignUpAsync(
        string email,
        string password,
        string? invitationToken = null,
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        ValidateEmail(email);
        ValidatePassword(password);
        ValidateOptionalBoundedValue(invitationToken, 8192, nameof(invitationToken));

        using var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.AuthSignUp,
            new { email, password, invitationToken },
            authenticated: false,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<YogabaseInteractiveSignInOutcome> LoginAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        ValidateEmail(email);
        ValidatePassword(password);
        return await PostSignInAsync(YogabaseRoutes.AuthLogin, new { email, password }, cancellationToken).ConfigureAwait(false);
    }

    // The two routes that set the identity cookie answer 204, or 202 when the account has MFA.
    private async Task<YogabaseInteractiveSignInOutcome> PostSignInAsync(string path, object body, CancellationToken cancellationToken)
    {
        var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            path,
            body,
            authenticated: false,
            cancellationToken,
            ensureSuccess: false).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        if (status is 204 or 202)
        {
            response.Dispose();
            return status == 204 ? YogabaseInteractiveSignInOutcome.SignedIn : YogabaseInteractiveSignInOutcome.MfaRequired;
        }

        await YogabaseHttpTransport.ThrowApiExceptionAsync(response, cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException("The authentication response was not handled.");
    }

    // Signing out ends the session at the gateway, not only here: /auth/logout clears the identity cookie, and
    // carrying the session's access token as a bearer also revokes the authorization its tokens belong to, so the
    // refresh token is refused from then on (other devices stay signed in). An access token too close to its expiry
    // to be accepted is not sent; the refresh token is revoked at the discovery document's revocation endpoint
    // (RFC 7009) instead. Nothing is refreshed to sign out. The stored session is cleared only once the gateway has
    // accepted both, so a failed sign-out can be repeated.
    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        var held = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        var bearer = held is not null
            && !string.IsNullOrEmpty(held.AccessToken)
            && held.ExpiresAt > DateTimeOffset.UtcNow + RefreshSkew
                ? held.AccessToken
                : null;
        using (await RequireTransport().SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.AuthLogout,
            body: null,
            authenticated: false,
            cancellationToken,
            configure: bearer is null
                ? null
                : request => request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer))
            .ConfigureAwait(false))
        {
        }

        if (bearer is null && !string.IsNullOrEmpty(held?.RefreshToken))
        {
            await RevokeRefreshTokenAsync(held!.RefreshToken!, cancellationToken).ConfigureAwait(false);
        }

        await ClearLocalSessionAsync(cancellationToken).ConfigureAwait(false);
    }

    // RFC 7009 revocation of a refresh token by this public client. A gateway that advertises no revocation endpoint
    // predates it: its refresh token cannot be revoked and lapses on its own.
    private async Task RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var oidc = await GetEndpointsAsync(cancellationToken).ConfigureAwait(false);
        if (oidc.RevocationEndpoint is null)
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, oidc.RevocationEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = refreshToken,
                ["token_type_hint"] = "refresh_token",
                ["client_id"] = configuration.OidcPublicClientId,
            }),
        };
        using var response = await RequireTransport().SendExternalAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var code = "token_revocation_failed";
            var message = "The Yogabase authorization server did not revoke the refresh token.";
            var payload = await ReadBoundedTextAsync(response.Content, cancellationToken).ConfigureAwait(false);
            if (payload is not null)
            {
                TryReadOAuthError(payload, ref code, ref message);
            }

            throw new YogabaseApiException((int)response.StatusCode, code, message);
        }
    }

    public async Task ConfirmEmailAsync(
        Guid userId,
        string token,
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        ValidateUserId(userId);
        ValidateRequiredBoundedValue(token, 8192, nameof(token));
        using var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.AuthEmailConfirm,
            new { userId, token },
            authenticated: false,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task RequestPasswordResetAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        ValidateEmail(email);
        using var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.AuthPasswordResetRequest,
            new { email },
            authenticated: false,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task CompletePasswordResetAsync(
        Guid userId,
        string token,
        string password,
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        ValidateUserId(userId);
        ValidateRequiredBoundedValue(token, 8192, nameof(token));
        ValidatePassword(password);
        using var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.AuthPasswordResetComplete,
            new { userId, token, password },
            authenticated: false,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<YogabaseMfaSetupResult> SetupMfaAsync(
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        // Setup changes the account's security stamp, which ends every refresh token the user holds; the confirmation
        // renews the session this client holds now, even if a refresh in between has already ended it.
        if (await store.LoadAsync(cancellationToken).ConfigureAwait(false) is not null)
        {
            Volatile.Write(ref renewAfterEnrolment, 1);
        }

        var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.AuthMfaSetup,
            body: null,
            authenticated: false,
            cancellationToken).ConfigureAwait(false);
        var result = await YogabaseHttpTransport.ReadJsonAsync<YogabaseMfaSetupResult>(response, cancellationToken)
            .ConfigureAwait(false);
        ValidateRequiredBoundedValue(result.SharedKey, 512, nameof(result.SharedKey));
        return result;
    }

    // Confirming an authenticator changes the account's security stamp, so every refresh token issued before it is
    // refused (invalid_grant) on every device. The gateway re-issues this client's identity cookie, so a client that
    // held a session gets new tokens with it at once, as a sign-in does; one that held none (an enrolment the project
    // required at sign-in) signs in again, now with a second factor.
    public async Task ConfirmMfaAsync(string code, CancellationToken cancellationToken = default)
    {
        await SendMfaCodeAsync(YogabaseRoutes.AuthMfaConfirm, code, cancellationToken).ConfigureAwait(false);
        var renew = Interlocked.Exchange(ref renewAfterEnrolment, 0) == 1
            || await store.LoadAsync(cancellationToken).ConfigureAwait(false) is not null;
        if (renew)
        {
            await SignInWithCookieAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task VerifyMfaAsync(string code, CancellationToken cancellationToken = default) =>
        SendMfaCodeAsync(YogabaseRoutes.AuthMfaVerify, code, cancellationToken);

    public async Task<IReadOnlyList<string>> RegenerateRecoveryCodesAsync(
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.AuthMfaRecoveryRegenerate,
            body: null,
            authenticated: false,
            cancellationToken).ConfigureAwait(false);
        var result = await YogabaseHttpTransport.ReadJsonAsync<RecoveryCodesResponse>(response, cancellationToken)
            .ConfigureAwait(false);
        if (result.RecoveryCodes is null
            || result.RecoveryCodes.Count is < 1 or > 10
            || result.RecoveryCodes.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 256))
        {
            throw new YogabaseApiException(502, "recovery_codes_invalid", "Yogabase returned invalid recovery codes.");
        }

        return result.RecoveryCodes.ToArray();
    }

    public async Task UseRecoveryCodeAsync(
        string code,
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        ValidateRequiredBoundedValue(code, 256, nameof(code));
        using var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.AuthMfaRecoveryUse,
            new { code },
            authenticated: false,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<YogabaseExternalSignIn> StartExternalSignInAsync(
        string provider,
        string redirectUri,
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        ValidateProvider(provider);
        ValidateRequiredBoundedValue(redirectUri, 2048, nameof(redirectUri));
        var verifier = Base64Url(RandomBytes(48));
        var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.AuthExternalStart(provider),
            new { redirectUri, codeChallenge = S256(verifier) },
            authenticated: false,
            cancellationToken).ConfigureAwait(false);
        var started = await YogabaseHttpTransport.ReadJsonAsync<ExternalStartResponse>(response, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(started.State)
            || started.State!.Length > 2048
            || !Uri.TryCreate(started.AuthorizationUrl, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps && !(options.AllowInsecureLoopback && url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))
        {
            throw new YogabaseApiException(502, "external_start_invalid", "Yogabase returned an invalid external sign-in start.");
        }

        return new YogabaseExternalSignIn(url, provider, redirectUri, started.State, verifier);
    }

    public async Task<YogabaseSession> CompleteExternalSignInAsync(
        YogabaseExternalSignIn pending,
        Uri redirect,
        string? mfaCode = null,
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        if (pending is null)
        {
            throw new ArgumentNullException(nameof(pending));
        }
        if (pending.Outcome is null)
        {
            var code = ReadAuthorizationResponse(new Uri(pending.RedirectUri, UriKind.Absolute), redirect, pending.State);
            await GetEndpointsAsync(cancellationToken).ConfigureAwait(false); // a bad discovery document ends the call before the one-time code is sent
            pending.Outcome = await PostSignInAsync(
                YogabaseRoutes.AuthExternalCallback(pending.Provider),
                new { code, state = pending.State, codeVerifier = pending.CodeVerifier },
                cancellationToken).ConfigureAwait(false);
        }
        if (pending.Outcome == YogabaseInteractiveSignInOutcome.MfaRequired)
        {
            if (mfaCode is null)
            {
                throw new YogabaseApiException(202, "mfa_required", "Complete the second authentication factor: call again with mfaCode.");
            }
            await VerifyMfaAsync(mfaCode, cancellationToken).ConfigureAwait(false);
            pending.Outcome = YogabaseInteractiveSignInOutcome.SignedIn;
        }

        return await SignInWithCookieAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<YogabaseSession> SignInWithPkceAsync(
        YogabasePkceOptions options,
        CancellationToken cancellationToken = default)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        if (options is null)
        {
            throw new ArgumentNullException(nameof(options));
        }
        if (options.RedirectUri is null || !options.RedirectUri.IsAbsoluteUri)
        {
            throw new ArgumentException("An absolute redirect URI is required.", nameof(options));
        }
        if (!configuration.OidcRedirectUris.Contains(options.RedirectUri.AbsoluteUri, StringComparer.Ordinal))
        {
            throw new ArgumentException("The redirect URI is not registered for this Yogabase client.", nameof(options));
        }
        if (options.OpenBrowserAsync is null)
        {
            throw new ArgumentException("A browser callback is required for PKCE sign-in.", nameof(options));
        }

        var expectedSessionGeneration = Volatile.Read(ref sessionGeneration);
        var oidc = await GetEndpointsAsync(cancellationToken).ConfigureAwait(false);
        var verifier = Base64Url(RandomBytes(48));
        var challenge = S256(verifier);
        var state = Base64Url(RandomBytes(32));
        var scopes = NormalizeScopes(options.Scopes);
        var authorize = Query(oidc.AuthorizationEndpoint, new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = configuration.OidcPublicClientId,
            ["redirect_uri"] = options.RedirectUri.AbsoluteUri,
            ["scope"] = string.Join(" ", scopes),
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
        });
        var callback = await options.OpenBrowserAsync(authorize, cancellationToken).ConfigureAwait(false);
        var code = ReadAuthorizationResponse(options.RedirectUri, callback, state);

        return await ExchangeNewSessionAsync(
            oidc,
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = configuration.OidcPublicClientId,
                ["code"] = code,
                ["redirect_uri"] = options.RedirectUri.AbsoluteUri,
                ["code_verifier"] = verifier,
            },
            expectedSessionGeneration,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<YogabaseSession> SignInWithPasswordAsync(
        string email,
        string password,
        string? mfaCode = null,
        CancellationToken cancellationToken = default)
    {
        if (await LoginAsync(email, password, cancellationToken).ConfigureAwait(false)
            == YogabaseInteractiveSignInOutcome.MfaRequired)
        {
            if (mfaCode is null)
            {
                throw new YogabaseApiException(202, "mfa_required", "Complete the second authentication factor: pass mfaCode.");
            }
            await VerifyMfaAsync(mfaCode, cancellationToken).ConfigureAwait(false);
        }

        return await SignInWithCookieAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<YogabaseSession> SignInWithRecoveryCodeAsync(
        string email,
        string password,
        string recoveryCode,
        CancellationToken cancellationToken = default)
    {
        ValidateRequiredBoundedValue(recoveryCode, 256, nameof(recoveryCode));
        if (await LoginAsync(email, password, cancellationToken).ConfigureAwait(false)
            == YogabaseInteractiveSignInOutcome.MfaRequired)
        {
            await UseRecoveryCodeAsync(recoveryCode, cancellationToken).ConfigureAwait(false);
        }

        return await SignInWithCookieAsync(cancellationToken).ConfigureAwait(false);
    }

    // The code flow with the identity cookie the gateway has just set standing in for the browser.
    private Task<YogabaseSession> SignInWithCookieAsync(CancellationToken cancellationToken) => SignInWithPkceAsync(
        new YogabasePkceOptions
        {
            RedirectUri = new Uri(configuration.OidcRedirectUris[0], UriKind.Absolute),
            OpenBrowserAsync = AuthorizeWithCookieAsync,
        },
        cancellationToken);

    // Stands in for the browser: the transport's cookie jar answers /connect/authorize with a 302 to the
    // redirect URI, which is read here and never followed. Without the cookie it is a 401.
    private async Task<Uri> AuthorizeWithCookieAsync(Uri authorize, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, authorize);
        var response = await RequireTransport().SendExternalAsync(request, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode == 302 && response.Headers.Location is { } location)
        {
            response.Dispose();
            return location;
        }

        await YogabaseHttpTransport.ThrowApiExceptionAsync(response, cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException("The authorization response was not handled.");
    }

    public Task<YogabaseSession> RefreshAsync(CancellationToken cancellationToken = default) =>
        RefreshCoreAsync(force: true, cancellationToken);

    private async Task<YogabaseSession> RefreshCoreAsync(
        bool force,
        CancellationToken cancellationToken)
    {
        await sessionMutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (!force && current is not null && current.ExpiresAt > DateTimeOffset.UtcNow + RefreshSkew)
            {
                return YogabaseSession.FromTokenSet(current);
            }
            if (current is null || string.IsNullOrWhiteSpace(current.RefreshToken))
            {
                throw new YogabaseApiException(401, "refresh_token_missing", "This session cannot be refreshed.");
            }

            var oidc = await GetEndpointsAsync(cancellationToken).ConfigureAwait(false);
            return await ExchangeTokenAsync(
                oidc,
                new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = configuration.OidcPublicClientId,
                    ["refresh_token"] = current.RefreshToken!,
                },
                current,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            sessionMutationGate.Release();
        }
    }

    public async Task ClearLocalSessionAsync(CancellationToken cancellationToken = default)
    {
        await sessionMutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await store.ClearAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref sessionGeneration);
        }
        finally
        {
            sessionMutationGate.Release();
        }
    }

    internal async Task<string?> GetValidAccessTokenAsync(CancellationToken cancellationToken)
    {
        var current = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            return null;
        }
        if (current.ExpiresAt > DateTimeOffset.UtcNow + RefreshSkew)
        {
            return current.AccessToken;
        }
        if (string.IsNullOrEmpty(current.RefreshToken))
        {
            return current.ExpiresAt > DateTimeOffset.UtcNow ? current.AccessToken : null;
        }

        var refreshed = await RefreshCoreAsync(force: false, cancellationToken).ConfigureAwait(false);
        return refreshed.AccessToken;
    }

    // refreshed is the stored session a refresh grant continues, or null for a new sign-in. The caller holds
    // sessionMutationGate.
    private async Task<YogabaseSession> ExchangeTokenAsync(
        OidcEndpoints oidc,
        IReadOnlyDictionary<string, string> fields,
        YogabaseTokenSet? refreshed,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, oidc.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(fields),
        };
        using var response = await RequireTransport().SendExternalAsync(request, cancellationToken).ConfigureAwait(false);
        var payload = await ReadBoundedTextAsync(response.Content, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var code = "token_request_failed";
            var message = "The Yogabase authorization server rejected the token request.";
            if (payload is not null)
            {
                TryReadOAuthError(payload, ref code, ref message);
            }

            // invalid_grant on a refresh grant says the refresh token itself is invalid, expired, revoked or already
            // redeemed (RFC 6749 section 5.2): no later refresh can succeed, so the session ends here instead of
            // reporting a signed-in user whose every call fails. This is also where a refresh whose 2xx answer never
            // arrived (a cancelled call, a dropped connection) ends, when its next refresh replays the spent token.
            // Any other refusal says nothing about the token and keeps the session.
            if (refreshed is not null
                && (int)response.StatusCode == 400
                && string.Equals(code, "invalid_grant", StringComparison.Ordinal))
            {
                await store.ClearAsync(CancellationToken.None).ConfigureAwait(false);
            }

            throw new YogabaseApiException((int)response.StatusCode, code, message);
        }

        YogabaseTokenSet tokens;
        try
        {
            tokens = payload is null
                ? throw new YogabaseApiException(502, "token_response_invalid", "The Yogabase authorization server returned an invalid token response.")
                : ReadTokenResponse(oidc, payload, refreshed?.Subject);
        }
        catch (YogabaseApiException) when (refreshed is not null)
        {
            // A 2xx answer to a refresh grant means the gateway has redeemed the refresh token it carried, and the
            // gateway rotates refresh tokens with no reuse leeway: presenting the stored one again would revoke the
            // whole grant. An answer refused here therefore ends the session instead of keeping a spent token. The
            // sign-in generation is left alone: this is not a logout, and a sign-in in progress is the way back.
            await store.ClearAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await store.SaveAsync(tokens, cancellationToken).ConfigureAwait(false);
        return YogabaseSession.FromTokenSet(tokens);
    }

    // refreshedSubject is the user id of the session a refresh grant continues, or null.
    private YogabaseTokenSet ReadTokenResponse(OidcEndpoints oidc, string payload, string? refreshedSubject)
    {
        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            var accessToken = RequiredString(root, "access_token");
            var tokenType = RequiredString(root, "token_type");
            if (!string.Equals(tokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
                || !root.TryGetProperty("expires_in", out var expiresElement)
                || !expiresElement.TryGetInt32(out var expiresIn)
                || expiresIn is < 1 or > 86_400)
            {
                throw new JsonException();
            }

            // The access token is never opened: the gateway encrypts it for itself, and to a client it is opaque.
            // The user id is the identity token's (the token endpoint returns one for the openid scope); a refresh
            // without one continues the same user, and one that names another user is refused (OpenID Connect
            // Core 1.0 §12.2). The gateway serves no userinfo endpoint, so a sign-in without one names no user.
            var subject = refreshedSubject;
            if (root.TryGetProperty("id_token", out var idToken))
            {
                if (idToken.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(idToken.GetString()))
                {
                    throw new JsonException();
                }

                subject = ReadIdentityTokenSubject(oidc, idToken.GetString()!, accessToken);
                if (refreshedSubject is not null && !string.Equals(subject, refreshedSubject, StringComparison.Ordinal))
                {
                    throw InvalidIdentityToken("names another user than the session it refreshes");
                }
            }

            return new YogabaseTokenSet
            {
                AccessToken = accessToken,
                RefreshToken = OptionalString(root, "refresh_token"),
                TokenType = "Bearer",
                ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn),
                Subject = subject,
            };
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
        {
            // InvalidOperationException: GetString on a string that parsed but cannot be read (an escaped lone surrogate).
            throw new YogabaseApiException(502, "token_response_invalid", "The Yogabase authorization server returned an invalid token response.");
        }
    }

    private async Task<YogabaseSession> ExchangeNewSessionAsync(
        OidcEndpoints oidc,
        IReadOnlyDictionary<string, string> fields,
        long expectedSessionGeneration,
        CancellationToken cancellationToken)
    {
        await sessionMutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref sessionGeneration) != expectedSessionGeneration)
            {
                throw new YogabaseApiException(
                    409,
                    "authentication_state_changed",
                    "The local Yogabase session changed while sign-in was in progress.");
            }

            var session = await ExchangeTokenAsync(oidc, fields, refreshed: null, cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref sessionGeneration);
            return session;
        }
        finally
        {
            sessionMutationGate.Release();
        }
    }

    private async Task<OidcEndpoints> GetEndpointsAsync(CancellationToken cancellationToken)
    {
        if (endpoints is not null)
        {
            return endpoints;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, configuration.OidcDiscoveryEndpoint);
        using var response = await RequireTransport().SendExternalAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new YogabaseApiException((int)response.StatusCode, "oidc_discovery_unavailable", "Yogabase OIDC discovery is unavailable.");
        }
        var payload = await ReadBoundedTextAsync(response.Content, cancellationToken).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(payload ?? throw new JsonException(), new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            var issuerIdentifier = RequiredString(root, "issuer");
            var issuer = new Uri(issuerIdentifier, UriKind.Absolute);
            var authorization = new Uri(RequiredString(root, "authorization_endpoint"), UriKind.Absolute);
            var token = new Uri(RequiredString(root, "token_endpoint"), UriKind.Absolute);
            var revocation = root.TryGetProperty("revocation_endpoint", out _)
                ? new Uri(RequiredString(root, "revocation_endpoint"), UriKind.Absolute)
                : null;
            if (!string.Equals(issuer.AbsoluteUri.TrimEnd('/'), configuration.OidcAuthority.TrimEnd('/'), StringComparison.Ordinal)
                || !SameOrigin(issuer, authorization)
                || !SameOrigin(issuer, token)
                || !string.IsNullOrEmpty(authorization.UserInfo)
                || !string.IsNullOrEmpty(authorization.Query)
                || !string.IsNullOrEmpty(authorization.Fragment)
                || !string.Equals(authorization.AbsolutePath, YogabaseRoutes.OidcAuthorizePath, StringComparison.Ordinal)
                || !string.IsNullOrEmpty(token.UserInfo)
                || !string.IsNullOrEmpty(token.Query)
                || !string.IsNullOrEmpty(token.Fragment)
                || !string.Equals(token.AbsolutePath, YogabaseRoutes.OidcTokenPath, StringComparison.Ordinal)
                || revocation is not null
                    && (!SameOrigin(issuer, revocation)
                        || !string.IsNullOrEmpty(revocation.UserInfo)
                        || !string.IsNullOrEmpty(revocation.Query)
                        || !string.IsNullOrEmpty(revocation.Fragment)
                        || !string.Equals(revocation.AbsolutePath, YogabaseRoutes.OidcRevocationPath, StringComparison.Ordinal))
                || issuer.Scheme != Uri.UriSchemeHttps && !(options.AllowInsecureLoopback && issuer.IsLoopback))
            {
                throw new JsonException();
            }

            endpoints = new OidcEndpoints(issuerIdentifier, authorization, token, revocation);
            return endpoints;
        }
        catch (Exception exception) when (exception is JsonException or UriFormatException or InvalidOperationException)
        {
            // InvalidOperationException: GetString on a string that parsed but cannot be read (an escaped lone surrogate).
            throw new YogabaseApiException(502, "oidc_discovery_invalid", "Yogabase OIDC discovery returned an invalid document.");
        }
    }

    private string[] NormalizeScopes(IReadOnlyList<string>? requested)
    {
        var allowed = new HashSet<string>(configuration.OidcScopes, StringComparer.Ordinal);
        var scopes = requested is null || requested.Count == 0
            ? configuration.OidcScopes.ToArray()
            : requested.Distinct(StringComparer.Ordinal).ToArray();
        if (scopes.Length is < 1 or > 64
            || scopes.Any(scope => string.IsNullOrWhiteSpace(scope) || scope.Length > 128 || !allowed.Contains(scope)))
        {
            throw new ArgumentException("One or more requested OIDC scopes are not allowed.", nameof(requested));
        }

        return scopes;
    }

    private async Task SendMfaCodeAsync(
        string path,
        string code,
        CancellationToken cancellationToken)
    {
        YogabaseClient.EnsureCapability(configuration, "auth");
        ValidateRequiredBoundedValue(code, 128, nameof(code));
        using var response = await RequireTransport().SendAsync(
            HttpMethod.Post,
            path,
            new { code },
            authenticated: false,
            cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateEmail(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 320
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException("A bounded email address is required.", nameof(value));
        }
    }

    private static void ValidatePassword(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 1024)
        {
            throw new ArgumentException("A non-empty password within the gateway limit is required.", nameof(value));
        }
    }

    private static void ValidateUserId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A non-empty user id is required.", nameof(value));
        }
    }

    private static void ValidateRequiredBoundedValue(string value, int maximumLength, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maximumLength
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException("A bounded non-empty value is required.", parameterName);
        }
    }

    private static void ValidateOptionalBoundedValue(string? value, int maximumLength, string parameterName)
    {
        if (value is not null
            && (string.IsNullOrWhiteSpace(value)
                || value.Length > maximumLength
                || !string.Equals(value, value.Trim(), StringComparison.Ordinal)))
        {
            throw new ArgumentException("The optional value must be bounded and non-empty when supplied.", parameterName);
        }
    }

    private static void ValidateProvider(string value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > 64
            || value.Any(static character => !(character is >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '.' or '_' or '-')))
        {
            throw new ArgumentException("External identity providers use 1..64 lowercase [a-z0-9._-] characters.", nameof(value));
        }
    }

    private YogabaseHttpTransport RequireTransport() => transport
        ?? throw new InvalidOperationException("The Yogabase client is not initialized.");

    private static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        using var random = RandomNumberGenerator.Create();
        random.GetBytes(bytes);
        return bytes;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes)
        .TrimEnd('=')
        .Replace('+', '-')
        .Replace('/', '_');

    private static string S256(string verifier)
    {
        using var sha = SHA256.Create();
        return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
    }

    // What came back to the redirect URI, held to the one it was sent to and the state sent: its code, or a refusal.
    private static string ReadAuthorizationResponse(Uri expected, Uri callback, string state)
    {
        ValidateRedirect(expected, callback);
        Dictionary<string, string> query;
        try
        {
            query = ParseQuery(callback.Query);
        }
        catch (UriFormatException)
        {
            throw new YogabaseApiException(400, "authorization_response_invalid", "The authorization response is malformed.");
        }
        if (!query.TryGetValue("state", out var returnedState) || !FixedTimeEquals(state, returnedState))
        {
            throw new YogabaseApiException(400, "authorization_response_invalid", "The authorization response failed state validation.");
        }
        if (query.TryGetValue("error", out var error))
        {
            throw new YogabaseApiException(400, error, "The authorization server rejected sign-in.");
        }
        if (!query.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
        {
            throw new YogabaseApiException(400, "authorization_response_invalid", "The authorization response did not contain a code.");
        }
        return code;
    }

    private static Uri Query(Uri endpoint, IReadOnlyDictionary<string, string> fields)
    {
        var builder = new UriBuilder(endpoint)
        {
            Query = string.Join("&", fields.Select(pair =>
                $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}")),
        };
        return builder.Uri;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var segment in query.TrimStart('?').Split('&'))
        {
            if (string.IsNullOrEmpty(segment))
            {
                continue;
            }
            var parts = segment.Split(EqualsSeparator, 2);
            var key = Uri.UnescapeDataString(parts[0].Replace('+', ' '));
            var value = parts.Length == 2 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : string.Empty;
            if (!values.TryAdd(key, value))
            {
                throw new YogabaseApiException(400, "authorization_response_invalid", "The authorization response contains duplicate parameters.");
            }
        }
        return values;
    }

    private static void ValidateRedirect(Uri expected, Uri actual)
    {
        if (actual is null
            || !actual.IsAbsoluteUri
            || !string.Equals(expected.Scheme, actual.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(expected.Host, actual.Host, StringComparison.OrdinalIgnoreCase)
            || expected.Port != actual.Port
            || !string.Equals(expected.AbsolutePath, actual.AbsolutePath, StringComparison.Ordinal)
            || !string.IsNullOrEmpty(actual.UserInfo)
            || !string.IsNullOrEmpty(actual.Fragment))
        {
            throw new YogabaseApiException(400, "authorization_redirect_mismatch", "The authorization response used another redirect URI.");
        }
    }

    private static bool FixedTimeEquals(string expected, string actual)
    {
        var left = Encoding.UTF8.GetBytes(expected);
        var right = Encoding.UTF8.GetBytes(actual);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static string RequiredString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new JsonException();
        }
        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static void TryReadOAuthError(string payload, ref string code, ref string message)
    {
        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 8 });
            code = OptionalString(document.RootElement, "error") ?? code;
            message = OptionalString(document.RootElement, "error_description") ?? message;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // A refusal whose body is not a readable OAuth error keeps its status and the code and message given.
        }
    }

    // A discovery or token answer's body as text, or null when it is larger than such an answer may be or is not
    // UTF-8. The caller names the refusal: nothing of the body is quoted in it.
    private static async Task<string?> ReadBoundedTextAsync(HttpContent content, CancellationToken cancellationToken)
    {
        try
        {
            return await YogabaseHttpContent.ReadBoundedStringAsync(content, 256 * 1024, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is System.IO.InvalidDataException or DecoderFallbackException)
        {
            return null;
        }
    }

    // The user id an identity token names (OpenID Connect Core 1.0 §2), for display and correlation, never for an
    // authorization decision: the gateway makes those from the access token. The token came straight from the
    // issuer's token endpoint over this exchange's own connection, which §3.1.3.7 accepts in place of checking its
    // signature, and this client holds no keys, so the signature is not checked. What ties the token to this client
    // and this exchange is: a compact JWS (never unsecured or encrypted) under an asymmetric algorithm, the
    // discovered issuer exactly, this client as its audience and authorized party, and, when the token carries its
    // hash (at_hash), the access token beside it. Its times are not compared with this device's clock, so a wrong
    // clock cannot fail a sign-in the gateway accepted. Anything else refuses the token response; nothing is stored.
    private string ReadIdentityTokenSubject(OidcEndpoints oidc, string idToken, string accessToken)
    {
        var parts = idToken.Length <= MaximumIdentityTokenLength ? idToken.Split('.') : Array.Empty<string>();
        if (parts.Length != 3 || parts.Any(static part => part.Length == 0))
        {
            throw InvalidIdentityToken("is not a signed JWT of a bounded size");
        }

        try
        {
            using var header = ParseJsonObject(parts[0]);
            using var payload = ParseJsonObject(parts[1]);
            var hash = TokenHashFor(OptionalString(header.RootElement, "alg"))
                ?? throw InvalidIdentityToken("is not signed with an asymmetric algorithm");
            var claims = payload.RootElement;
            if (!string.Equals(OptionalString(claims, "iss"), oidc.Issuer, StringComparison.Ordinal))
            {
                throw InvalidIdentityToken("names another issuer");
            }

            var clientId = configuration.OidcPublicClientId;
            var audiences = ReadAudiences(claims);
            var hasAuthorizedParty = claims.TryGetProperty("azp", out var authorizedParty);
            if (!audiences.Contains(clientId, StringComparer.Ordinal)
                || audiences.Count > 1 && !hasAuthorizedParty
                || hasAuthorizedParty
                    && (authorizedParty.ValueKind != JsonValueKind.String
                        || !string.Equals(authorizedParty.GetString(), clientId, StringComparison.Ordinal)))
            {
                throw InvalidIdentityToken("was not issued to this client");
            }

            var subject = OptionalString(claims, "sub");
            if (string.IsNullOrWhiteSpace(subject)
                || subject!.Length > MaximumSubjectLength
                || !string.Equals(subject, subject.Trim(), StringComparison.Ordinal))
            {
                throw InvalidIdentityToken("names no usable user id");
            }

            if (claims.TryGetProperty("at_hash", out var accessTokenHash)
                && (accessTokenHash.ValueKind != JsonValueKind.String
                    || !string.Equals(accessTokenHash.GetString(), LeftHalfHash(hash, accessToken), StringComparison.Ordinal)))
            {
                throw InvalidIdentityToken("belongs to another access token");
            }

            return subject;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
        {
            // The segments are parsed as raw bytes, and System.Text.Json checks a string's UTF-8 and surrogates only when
            // it is read: GetString throws InvalidOperationException for one that is not UTF-8 or holds a lone surrogate.
            throw InvalidIdentityToken("is not readable");
        }
    }

    private static YogabaseApiException InvalidIdentityToken(string reason) => new(
        502,
        "id_token_invalid",
        $"The Yogabase authorization server returned an identity token that {reason}.");

    // One base64url segment of a compact JWT, as a JSON object.
    private static JsonDocument ParseJsonObject(string segment)
    {
        var document = JsonDocument.Parse(Base64UrlDecode(segment), new JsonDocumentOptions { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new JsonException();
        }

        return document;
    }

    private static byte[] Base64UrlDecode(string value)
    {
        if (value.Length % 4 == 1
            || value.Any(static character => !(character is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')))
        {
            throw new FormatException();
        }

        var base64 = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '='));
    }

    // aud is one string or an array of strings (RFC 7519 §4.1.3); any other shape names no audience.
    private static List<string> ReadAudiences(JsonElement claims)
    {
        var audiences = new List<string>();
        if (!claims.TryGetProperty("aud", out var audience))
        {
            return audiences;
        }
        if (audience.ValueKind == JsonValueKind.String)
        {
            audiences.Add(audience.GetString()!);
            return audiences;
        }
        if (audience.ValueKind != JsonValueKind.Array)
        {
            return audiences;
        }

        foreach (var item in audience.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return new List<string>();
            }
            audiences.Add(item.GetString()!);
        }
        return audiences;
    }

    // The hash behind an at_hash, by the identity token's signing algorithm: the asymmetric JWS algorithms only.
    // "none" is unsigned, and an HMAC would be keyed with a client secret that a public client does not have.
    private static HashAlgorithmName? TokenHashFor(string? algorithm) => algorithm switch
    {
        "RS256" or "PS256" or "ES256" => HashAlgorithmName.SHA256,
        "RS384" or "PS384" or "ES384" => HashAlgorithmName.SHA384,
        "RS512" or "PS512" or "ES512" => HashAlgorithmName.SHA512,
        _ => null,
    };

    // OpenID Connect Core 1.0 §3.1.3.6: base64url of the left half of the hash of the access token's ASCII octets.
    private static string LeftHalfHash(HashAlgorithmName name, string accessToken)
    {
        using var hash = IncrementalHash.CreateHash(name);
        hash.AppendData(Encoding.ASCII.GetBytes(accessToken));
        var digest = hash.GetHashAndReset();
        var half = new byte[digest.Length / 2];
        Array.Copy(digest, half, half.Length);
        return Base64Url(half);
    }

    private static bool SameOrigin(Uri left, Uri right) =>
        string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase)
        && left.Port == right.Port;

    public void Dispose()
    {
        sessionMutationGate.Dispose();
    }

    private sealed class OidcEndpoints
    {
        internal OidcEndpoints(string issuer, Uri authorizationEndpoint, Uri tokenEndpoint, Uri? revocationEndpoint)
        {
            Issuer = issuer;
            AuthorizationEndpoint = authorizationEndpoint;
            TokenEndpoint = tokenEndpoint;
            RevocationEndpoint = revocationEndpoint;
        }

        // The discovery document's issuer identifier, verbatim: an identity token's iss must equal it exactly.
        internal string Issuer { get; }
        internal Uri AuthorizationEndpoint { get; }
        internal Uri TokenEndpoint { get; }
        // Null for a gateway that advertises none.
        internal Uri? RevocationEndpoint { get; }
    }

    private sealed class ExternalStartResponse
    {
        public string? AuthorizationUrl { get; set; }
        public string? State { get; set; }
    }

    private sealed class RecoveryCodesResponse
    {
        public IReadOnlyList<string>? RecoveryCodes { get; set; }
    }
}
