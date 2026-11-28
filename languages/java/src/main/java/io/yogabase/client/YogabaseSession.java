package io.yogabase.client;

import com.microsoft.kiota.authentication.AccessTokenProvider;
import com.microsoft.kiota.authentication.AllowedHostsValidator;
import com.microsoft.kiota.authentication.AuthenticationProvider;
import com.microsoft.kiota.authentication.BaseBearerTokenAuthenticationProvider;
import java.net.URI;
import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Objects;
import java.util.UUID;

/**
 * A signed-in project user's tokens, from {@link YogabaseSignIn}. It is the Kiota {@link AccessTokenProvider} of the
 * application client: wrap it with {@link #authenticationProvider()} for an {@code OkHttpRequestAdapter}, and the
 * bearer goes to the gateway origin the user signed in at and to no other. The access token is refreshed with the
 * rotating refresh token when it expires within a minute, once for concurrent callers.
 *
 * <p>A refresh can end the session. The gateway rotates refresh tokens with no reuse leeway, so a 200 answer has
 * redeemed the one sent whatever its body turned out to be, and {@code 400 invalid_grant} says the token is invalid,
 * expired, revoked or already redeemed. After either, {@link #accessToken()} throws
 * {@code 401 authentication_required} until the user signs in again. Any other refusal, and a refresh that is never
 * answered, keeps the tokens.
 *
 * <p>{@link #userId()} names the signed-in user from the identity token the token endpoint returned, held to this
 * client as the .NET client's {@code Subject} is (a failing token is {@code 502 id_token_invalid} and nothing is kept);
 * {@link #signOut()} ends the session at the gateway.
 */
public final class YogabaseSession implements AccessTokenProvider {
    private static final Duration REFRESH_MARGIN = Duration.ofSeconds(60);

    private final URI gatewayOrigin;
    private final UUID projectId;
    private final String clientId;
    private final URI tokenEndpoint;
    private final String issuer;
    private final URI revocationEndpoint;
    private final YogabaseSignIn.Transport transport;
    private final Clock clock;
    private final AllowedHostsValidator allowedHosts;
    private String accessToken;
    private String refreshToken;
    private String userId;
    private Instant expiresAt;

    YogabaseSession(
        URI gatewayOrigin,
        UUID projectId,
        String clientId,
        URI tokenEndpoint,
        String issuer,
        URI revocationEndpoint,
        YogabaseSignIn.Transport transport,
        Clock clock,
        YogabaseSignIn.TokenSet tokens) {
        this.gatewayOrigin = gatewayOrigin;
        this.projectId = projectId;
        this.clientId = clientId;
        this.tokenEndpoint = tokenEndpoint;
        this.issuer = issuer;
        this.revocationEndpoint = revocationEndpoint;
        this.transport = transport;
        this.clock = clock;
        this.allowedHosts = new AllowedHostsValidator(gatewayOrigin.getHost());
        apply(tokens);
    }

    /** The gateway origin the user signed in at, the only origin the bearer is sent to. */
    public URI gatewayOrigin() {
        return gatewayOrigin;
    }

    /** The project's id from its client configuration, which the Jobs and schedules clients take. */
    public UUID projectId() {
        return projectId;
    }

    /**
     * The access token, refreshed first when it expires within a minute and a refresh token is held.
     *
     * @throws YogabaseAuthException {@code 401 authentication_required} once a refresh has ended the session
     */
    public synchronized String accessToken() {
        if (refreshToken != null && clock.instant().isAfter(expiresAt.minus(REFRESH_MARGIN))) {
            apply(YogabaseSignIn.exchange(transport, tokenEndpoint, Map.of(
                "grant_type", "refresh_token",
                "client_id", clientId,
                "refresh_token", refreshToken), new YogabaseSignIn.Audience(issuer, clientId, userId), this::end));
        }
        if (accessToken == null) {
            throw new YogabaseAuthException("This session has ended: sign in again.", 401, YogabaseStatusErrorCodes.AUTHENTICATION_REQUIRED, null);
        }
        return accessToken;
    }

    // The refresh token just sent can never be used again: drop both tokens instead of keeping it to send again.
    private void end() {
        accessToken = null;
        refreshToken = null;
        userId = null;
    }

    /**
     * The signed-in user's id: the {@code sub} of the identity token the token endpoint returned, checked as the .NET
     * client checks it (a compact JWS under an asymmetric algorithm, the discovered issuer exactly, this client in
     * {@code aud} and as {@code azp} when present, a bounded trimmed {@code sub}, and an {@code at_hash} of the access
     * token when present; not the signature or the times), for display and correlation, never for authorization. Null
     * for a sign-in answered without one and once the session has ended. A refresh keeps it, and a refresh whose
     * identity token names another user ends the session.
     */
    public synchronized String userId() {
        return userId;
    }

    /**
     * Signs out at the gateway, then drops the tokens. The logout carries the access token as a bearer, which revokes
     * the authorization the tokens belong to, so the refresh token is refused from then on (the user's other devices
     * stay signed in). An access token within a minute of its expiry is not sent, and the refresh token is revoked at
     * the discovery document's {@code revocation_endpoint} (RFC 7009) instead; nothing is refreshed to sign out. A
     * gateway that advertises none predates revocation, and its refresh token lapses on its own. A session holding no
     * tokens sends nothing.
     *
     * @throws YogabaseAuthException a refusal of either step, which keeps the tokens so the call can be repeated
     */
    public synchronized void signOut() {
        if (accessToken == null && refreshToken == null) {
            return;
        }
        final String bearer = accessToken != null && clock.instant().isBefore(expiresAt.minus(REFRESH_MARGIN)) ? accessToken : null;
        final YogabaseSignIn.Response logout = transport.send(
            "POST", gatewayOrigin.resolve("/auth/logout"), null, bearer == null ? Map.of() : Map.of("Authorization", "Bearer " + bearer));
        if (logout.status() != 204) {
            throw YogabaseSignIn.refusal(logout);
        }
        if (bearer == null && refreshToken != null && revocationEndpoint != null) {
            final Map<String, String> form = new LinkedHashMap<>();
            form.put("token", refreshToken);
            form.put("token_type_hint", "refresh_token");
            form.put("client_id", clientId);
            final YogabaseSignIn.Response revoked = transport.send("POST", revocationEndpoint, new YogabaseSignIn.Body(
                "application/x-www-form-urlencoded", YogabaseSignIn.form(form).getBytes(java.nio.charset.StandardCharsets.US_ASCII)));
            if (revoked.status() != 200) {
                final YogabaseAuthException refusal = YogabaseSignIn.refusal(revoked);
                final boolean named = YogabaseSignIn.oauthError(revoked) != null;
                throw named ? refusal : new YogabaseAuthException(
                    "The Yogabase authorization server did not revoke the refresh token.", refusal.status(), "token_revocation_failed", refusal.correlationId());
            }
        }
        end();
    }

    /** Whether a refresh token is held, so the session outlives its access token. */
    public synchronized boolean canRefresh() {
        return refreshToken != null;
    }

    /** When the access token held now expires. */
    public synchronized Instant expiresAt() {
        return expiresAt;
    }

    /** The bearer for a request to the gateway origin, and an empty string for any other, which Kiota then sends without one. */
    @Override
    public String getAuthorizationToken(URI uri, Map<String, Object> additionalAuthenticationContext) {
        return uri != null && YogabaseClientOrigin.sameOrigin(uri, gatewayOrigin) ? accessToken() : "";
    }

    @Override
    public AllowedHostsValidator getAllowedHostsValidator() {
        return allowedHosts;
    }

    /** This session as the Kiota authentication provider an {@code OkHttpRequestAdapter} takes. */
    public AuthenticationProvider authenticationProvider() {
        return new BaseBearerTokenAuthenticationProvider(this);
    }

    private void apply(YogabaseSignIn.TokenSet tokens) {
        Objects.requireNonNull(tokens, "tokens");
        accessToken = tokens.accessToken();
        // The refresh token rotates: a refresh spends the one held, and the answer carries its successor or none.
        refreshToken = tokens.refreshToken();
        userId = tokens.userId();
        expiresAt = clock.instant().plusSeconds(tokens.expiresInSeconds());
    }
}
