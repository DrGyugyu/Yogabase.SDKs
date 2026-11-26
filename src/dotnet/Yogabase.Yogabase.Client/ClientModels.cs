using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Yogabase.Yogabase;

public sealed class YogabaseClientConfiguration
{
    // The four core rows and the two requested-only rows this package names in
    // X-Yogabase-Accept-Capabilities and has a client for.
    private static readonly HashSet<string> KnownCapabilities = new(
        new[] { "auth", "storage", "functions-rest", "realtime-subscribe", YogabaseCapability.RealtimePresence, YogabaseCapability.DataRest },
        StringComparer.Ordinal);

    public string Schema { get; init; } = string.Empty;
    public Guid ProjectId { get; init; }
    public Guid EnvironmentId { get; init; }
    public string GatewayEndpoint { get; init; } = string.Empty;
    public string RealtimeEndpoint { get; init; } = string.Empty;
    public string OidcAuthority { get; init; } = string.Empty;
    public string OidcDiscoveryEndpoint { get; init; } = string.Empty;
    public string OidcPublicClientId { get; init; } = string.Empty;
    public IReadOnlyList<string> OidcScopes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> OidcRedirectUris { get; init; } = Array.Empty<string>();
    public string RealtimePath { get; init; } = "/v1/realtime";
    public IReadOnlyList<YogabaseCapability> Capabilities { get; init; } = Array.Empty<YogabaseCapability>();
    public DateTimeOffset IssuedAt { get; init; }

    public bool IsAvailable(string capabilityId)
    {
        if (string.IsNullOrWhiteSpace(capabilityId) || !KnownCapabilities.Contains(capabilityId))
        {
            return false;
        }

        foreach (var capability in Capabilities)
        {
            if (string.Equals(capability.Id, capabilityId, StringComparison.Ordinal))
            {
                return capability.Available;
            }
        }

        return false;
    }
}

public sealed class YogabaseCapability
{
    /// <summary>
    /// The client Data API (<see cref="YogabaseClient.Data"/>). A requested-only row since the Data API was
    /// restored (2026-09-23): the gateway adds it after the core rows only for a client that names it in
    /// <c>X-Yogabase-Accept-Capabilities</c>, which <see cref="YogabaseClient.CreateAsync"/> does, and it is
    /// available exactly when the runtime enables the Data API. A gateway that predates the row ignores
    /// the header and publishes none, which reads as unavailable.
    /// </summary>
    public const string DataRest = "data-rest";

    /// <summary>
    /// The name <see cref="DataRest"/> had while the package had no Data client. Kept so code that named
    /// it still compiles; it is the same id.
    /// </summary>
    public const string WithdrawnDataRest = DataRest;

    /// <summary>
    /// Realtime presence. A requested-only row: the gateway adds it after the four core rows only
    /// for a client that names it in <c>X-Yogabase-Accept-Capabilities</c>, which
    /// <see cref="YogabaseClient.CreateAsync"/> does. A gateway that predates presence ignores the
    /// header and publishes no row, which reads as unavailable.
    /// </summary>
    public const string RealtimePresence = "realtime-presence";

    public string Id { get; init; } = string.Empty;
    public bool Available { get; init; }
    public string? UnavailableReason { get; init; }
}

public sealed class YogabaseClientOptions
{
    /// <summary>
    /// Optional direct transport handler for tests or platform integration. Redirect-capable
    /// handlers are rejected; custom handlers must return redirects without following them.
    /// </summary>
    public System.Net.Http.HttpMessageHandler? TransportHandler { get; set; }
    public IYogabaseSessionStore? SessionStore { get; set; }
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public bool AllowInsecureLoopback { get; set; }
}

public sealed class YogabaseTokenSet
{
    public string AccessToken { get; set; } = string.Empty;
    public string? RefreshToken { get; set; }
    public string TokenType { get; set; } = "Bearer";
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The signed-in user's id, as <see cref="YogabaseSession.Subject"/> describes it.</summary>
    public string? Subject { get; set; }
}

public sealed class YogabaseSession
{
    public string AccessToken { get; set; } = string.Empty;
    public string TokenType { get; set; } = "Bearer";
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>
    /// The signed-in user's id: the <c>sub</c> of the identity token the gateway's token endpoint returns for the
    /// <c>openid</c> scope, checked against this client (issuer, audience, authorized party) and against the access
    /// token beside it (<c>at_hash</c>), but not signature-verified. Use it to display or correlate the user, never to
    /// authorize anything. The access token is never opened: the gateway encrypts it for itself. A refresh keeps the
    /// id, and refuses (<c>502 id_token_invalid</c>) an identity token that names another user; a refused refresh
    /// answer ends the local session, because the gateway has already spent the refresh token it answered, and so does
    /// a refresh the gateway refuses as <c>400 invalid_grant</c>.
    /// <see langword="null"/> when the sign-in returned no identity token.
    /// </summary>
    public string? Subject { get; set; }

    internal static YogabaseSession FromTokenSet(YogabaseTokenSet tokens) => new()
    {
        AccessToken = tokens.AccessToken,
        TokenType = tokens.TokenType,
        ExpiresAt = tokens.ExpiresAt,
        Subject = tokens.Subject,
    };
}

public interface IYogabaseSessionStore
{
    Task<YogabaseTokenSet?> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(YogabaseTokenSet tokens, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public sealed class InMemoryYogabaseSessionStore : IYogabaseSessionStore
{
    private readonly object gate = new();
    private YogabaseTokenSet? tokens;

    public Task<YogabaseTokenSet?> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            return Task.FromResult(tokens is null ? null : Copy(tokens));
        }
    }

    public Task SaveAsync(YogabaseTokenSet tokens, CancellationToken cancellationToken = default)
    {
        if (tokens is null)
        {
            throw new ArgumentNullException(nameof(tokens));
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            this.tokens = Copy(tokens);
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            tokens = null;
        }

        return Task.CompletedTask;
    }

    private static YogabaseTokenSet Copy(YogabaseTokenSet source) => new()
    {
        AccessToken = source.AccessToken,
        RefreshToken = source.RefreshToken,
        TokenType = source.TokenType,
        ExpiresAt = source.ExpiresAt,
        Subject = source.Subject,
    };
}

public sealed class YogabasePkceOptions
{
    public Uri? RedirectUri { get; set; }
    public IReadOnlyList<string>? Scopes { get; set; }
    public Func<Uri, CancellationToken, Task<Uri>>? OpenBrowserAsync { get; set; }
}

/// <summary>An external sign-in that has started: the address to open, and what the client keeps until the browser returns.</summary>
public sealed class YogabaseExternalSignIn
{
    internal YogabaseExternalSignIn(Uri authorizationUrl, string provider, string redirectUri, string state, string codeVerifier)
    {
        AuthorizationUrl = authorizationUrl;
        Provider = provider;
        RedirectUri = redirectUri;
        State = state;
        CodeVerifier = codeVerifier;
    }

    /// <summary>The provider's address, to open in the system browser.</summary>
    public Uri AuthorizationUrl { get; }
    internal string Provider { get; }
    internal string RedirectUri { get; }
    internal string State { get; }
    internal string CodeVerifier { get; }
    // Set once the gateway answered the callback: the code is spent, so a call after MfaRequired skips it.
    internal YogabaseInteractiveSignInOutcome? Outcome { get; set; }
}

public sealed class YogabaseApiException : Exception
{
    public YogabaseApiException(int statusCode, string code, string message, string? traceId = null)
        : this(statusCode, code, message, traceId, limitBytes: null, maxBodyBytes: null)
    {
    }

    public YogabaseApiException(
        int statusCode,
        string code,
        string message,
        string? traceId,
        long? limitBytes,
        long? maxBodyBytes)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
        TraceId = traceId;
        LimitBytes = limitBytes;
        MaxBodyBytes = maxBodyBytes;
    }

    public int StatusCode { get; }
    public string Code { get; }
    public string? TraceId { get; }

    /// <summary>
    /// The most bytes the refused request's payload may have, before base64 encoding, when the gateway
    /// named it: a <c>413</c> from the function invoke route (<see cref="YogabaseInvocationErrors.PayloadTooLarge"/>),
    /// the actor invoke and workflow routes (the same code, at 480 KiB), the Jobs submit route
    /// (<see cref="YogabaseJobErrors.PayloadTooLarge"/>) or the schedule write route
    /// (<see cref="YogabaseScheduleErrors.PayloadTooLarge"/>) carries it as <c>limitBytes</c>.
    /// <see langword="null"/> for every other refusal.
    /// </summary>
    public long? LimitBytes { get; }

    /// <summary>
    /// The most bytes the route's whole request body may have, when the gateway named it
    /// (<c>maxBodyBytes</c> on the same <c>413</c> problem), so a caller can tell a payload over the
    /// limit from a body over it. <see langword="null"/> for every other refusal.
    /// </summary>
    public long? MaxBodyBytes { get; }
}

public interface IYogabaseAuth
{
    Task<YogabaseSession?> GetSessionAsync(CancellationToken cancellationToken = default);
    /// <summary>
    /// Returns the current session only when it has a usable access token. Expired sessions are
    /// refreshed through the configured OIDC authority when a refresh token is available.
    /// </summary>
    Task<YogabaseSession?> GetValidSessionAsync(CancellationToken cancellationToken = default);
    /// <summary>
    /// Creates an account. Besides the refusals of a bad request (<c>400</c>), an existing account
    /// (<c>409 account_exists</c>), invite-only sign-up (<c>403 invitation_required</c>) and a project with no
    /// e-mail transport (<c>503 authentication_email_unavailable</c>), sign-up shares the credential routes'
    /// attempt budget per caller address: past it the gateway answers <c>429 authentication_rate_limited</c> having
    /// created and mailed nothing.
    /// </summary>
    Task SignUpAsync(string email, string password, string? invitationToken = null, CancellationToken cancellationToken = default);
    /// <summary>
    /// Verifies the password for the identity cookie. A body without an address or password is
    /// <c>400 credentials_required</c>; this client refuses an empty one before sending it.
    /// </summary>
    Task<YogabaseInteractiveSignInOutcome> LoginAsync(string email, string password, CancellationToken cancellationToken = default);
    /// <summary>
    /// Signs out at the gateway and then clears the stored session. The request carries the session's access token
    /// as a bearer, which revokes the authorization the session's tokens belong to, so its refresh token is refused
    /// from then on; the user's sessions on other devices go on. When the access token is within a minute of its
    /// expiry it is not sent, and the refresh token is revoked at the discovery document's revocation endpoint
    /// (RFC 7009) instead; a gateway that advertises none predates revocation, and its refresh token lapses on its
    /// own. A refusal of either step throws and keeps the stored session, so the call can be repeated.
    /// </summary>
    Task LogoutAsync(CancellationToken cancellationToken = default);
    Task ConfirmEmailAsync(Guid userId, string token, CancellationToken cancellationToken = default);
    /// <summary>
    /// Asks for a password-reset link. The gateway answers the same whether or not the address has an account or
    /// the request was throttled; it refuses a project with no e-mail transport as
    /// <c>503 authentication_email_unavailable</c> and a body without an address as <c>400 credentials_required</c>.
    /// </summary>
    Task RequestPasswordResetAsync(string email, CancellationToken cancellationToken = default);
    /// <summary>
    /// Sets a new password from the reset link. A completed reset also confirms the address and ends every refresh
    /// token the user holds, on every device: a session's next refresh is <c>invalid_grant</c> and ends it.
    /// </summary>
    Task CompletePasswordResetAsync(Guid userId, string token, string password, CancellationToken cancellationToken = default);
    /// <summary>
    /// Returns an authenticator enrolment key. Setup changes the account's security stamp, which ends every refresh
    /// token the user holds; <see cref="ConfirmMfaAsync"/> renews this client's session.
    /// </summary>
    Task<YogabaseMfaSetupResult> SetupMfaAsync(CancellationToken cancellationToken = default);
    /// <summary>
    /// Confirms the authenticator with a code from it. The confirmation ends every refresh token the user holds, on
    /// every device (their next refresh is <c>invalid_grant</c>, which ends that session); when this client held a
    /// session at setup or holds one now, it then gets new tokens with the identity cookie the gateway re-issued,
    /// as a sign-in does, and stores them. A refusal of that renewal throws although the authenticator is enrolled;
    /// the user signs in again.
    /// </summary>
    Task ConfirmMfaAsync(string code, CancellationToken cancellationToken = default);
    Task VerifyMfaAsync(string code, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> RegenerateRecoveryCodesAsync(CancellationToken cancellationToken = default);
    /// <summary>
    /// Completes a sign-in that answered <c>mfa_required</c> with one unused recovery code in place of the
    /// authenticator code, which establishes the identity cookie; <see cref="SignInWithRecoveryCodeAsync"/> does
    /// this and gets the tokens. Each code works once: <c>400 recovery_code_invalid</c> for a used, wrong or missing
    /// code, <c>401 mfa_challenge_missing</c> without a challenge (or when the account was locked out or lost its
    /// confirmation since), <c>429 authentication_rate_limited</c> past the attempt budget.
    /// </summary>
    Task UseRecoveryCodeAsync(string code, CancellationToken cancellationToken = default);
    /// <summary>
    /// Starts sign-in with a provider the project configured (<c>google</c>, <c>microsoft</c>, <c>apple</c>, under the
    /// id the project gave it). <paramref name="redirectUri"/> must be one of the bootstrap's registered redirect URIs
    /// (<c>OidcRedirectUris</c>). Open <see cref="YogabaseExternalSignIn.AuthorizationUrl"/> in the system browser, and
    /// pass the address the browser returns to <see cref="CompleteExternalSignInAsync"/>. A refusal is a
    /// <see cref="YogabaseApiException"/> with the gateway's code (<c>external_redirect_uri_invalid</c>,
    /// <c>external_provider_unknown</c>, <c>external_provider_unavailable</c>).
    /// </summary>
    Task<YogabaseExternalSignIn> StartExternalSignInAsync(string provider, string redirectUri, CancellationToken cancellationToken = default);
    /// <summary>
    /// Completes the sign-in <paramref name="pending"/> started, from <paramref name="redirect"/>, the full address the
    /// browser was redirected to. A redirect with another state, an <c>error</c> (<c>access_denied</c>) or no code
    /// ends the call before any request. Otherwise it signs in as <see cref="SignInWithPasswordAsync"/> does and leaves
    /// the tokens in the session store. A refusal is a <see cref="YogabaseApiException"/> with the gateway's code:
    /// <c>external_identity_invalid</c> (401), <c>external_identity_email_in_use</c> (409), <c>external_email_unverified</c>,
    /// <c>external_identity_not_enrolled</c> and <c>mfa_enrollment_required</c> (403). An account with MFA throws
    /// <c>mfa_required</c> (202); call again with the same <paramref name="pending"/> and the authenticator code.
    /// </summary>
    Task<YogabaseSession> CompleteExternalSignInAsync(YogabaseExternalSignIn pending, Uri redirect, string? mfaCode = null, CancellationToken cancellationToken = default);
    Task<YogabaseSession> SignInWithPkceAsync(YogabasePkceOptions options, CancellationToken cancellationToken = default);
    /// <summary>
    /// Signs in with e-mail and password and leaves a bearer session in the store, with no browser: it logs
    /// in for the identity cookie, then runs the PKCE code flow with that cookie in place of the browser.
    /// The default transport keeps the cookie; a custom <c>TransportHandler</c> must too. Every refusal is a
    /// <see cref="YogabaseApiException"/> carrying the gateway's code: <c>invalid_credentials</c> (401: a wrong
    /// password, an unknown, unconfirmed or locked account, never told apart), <c>mfa_enrollment_required</c>
    /// (403), <c>authentication_rate_limited</c> (429), and <c>mfa_required</c> (202) when the account has MFA
    /// and no <paramref name="mfaCode"/> was passed; call again with the authenticator code.
    /// </summary>
    Task<YogabaseSession> SignInWithPasswordAsync(string email, string password, string? mfaCode = null, CancellationToken cancellationToken = default);
    /// <summary>
    /// Signs in as <see cref="SignInWithPasswordAsync"/> does, completing an account's second factor with one
    /// unused recovery code (for a user who lost the authenticator) instead of an authenticator code; an account
    /// without MFA signs in without spending it. The refusals of <see cref="UseRecoveryCodeAsync"/> are added to
    /// those of the password sign-in.
    /// </summary>
    Task<YogabaseSession> SignInWithRecoveryCodeAsync(string email, string password, string recoveryCode, CancellationToken cancellationToken = default);
    Task<YogabaseSession> RefreshAsync(CancellationToken cancellationToken = default);
    Task ClearLocalSessionAsync(CancellationToken cancellationToken = default);
}

public enum YogabaseInteractiveSignInOutcome
{
    SignedIn = 0,
    MfaRequired = 1,
}

public sealed class YogabaseMfaSetupResult
{
    public string SharedKey { get; set; } = string.Empty;
}

public sealed class YogabaseObjectWriteResult
{
    public string Key { get; set; } = string.Empty;
    public string Digest { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Encryption { get; set; } = string.Empty;
    public bool AlreadyExisted { get; set; }
}

public sealed class YogabaseObjectRead : IAsyncDisposable, IDisposable
{
    internal YogabaseObjectRead(Stream content, string? contentType, long? contentLength, System.Net.Http.HttpResponseMessage response)
    {
        Content = content;
        ContentType = contentType;
        ContentLength = contentLength;
        this.response = response;
    }

    private readonly System.Net.Http.HttpResponseMessage response;
    public Stream Content { get; }
    public string? ContentType { get; }
    public long? ContentLength { get; }

    public void Dispose()
    {
        Content.Dispose();
        response.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync().ConfigureAwait(false);
        response.Dispose();
    }
}

public interface IYogabaseStorage
{
    Task<YogabaseObjectWriteResult> PutAsync(string key, Stream content, long contentLength, string contentType, string sha256Digest, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<YogabaseObjectWriteResult> PutBytesAsync(string key, byte[] content, string contentType, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<YogabaseObjectRead> GetAsync(string key, CancellationToken cancellationToken = default);
}

public enum YogabaseInvocationMode
{
    Synchronous = 0,
    Asynchronous = 1,
}

public sealed class YogabaseInvocationRequest
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public DateTimeOffset Deadline { get; set; }
    public YogabaseInvocationMode Mode { get; set; }
    public string PayloadDigest { get; set; } = string.Empty;
    public byte[]? InlinePayload { get; set; }
    public YogabaseObjectReference? ObjectReference { get; set; }
}

public enum YogabaseInvocationOutcome
{
    Accepted = 0,
    Replayed = 1,
    Conflict = 2,
    Unavailable = 3,
    Completed = 4,
    Failed = 5,
    DeadlineExceeded = 6,
    FunctionNotFound = 7,
    ArtifactNotReady = 8,
}

public sealed class YogabaseObjectReference
{
    public string Uri { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
}

public sealed class YogabaseInvocationResult
{
    public YogabaseInvocationOutcome Outcome { get; set; }
    public string InvocationId { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public byte[]? InlineResult { get; set; }
    public string? ResultReference { get; set; }
    public string? FailureCode { get; set; }
}

public interface IYogabaseFunctions
{
    Task<YogabaseInvocationResult> InvokeAsync(string functionId, string functionVersion, YogabaseInvocationRequest request, CancellationToken cancellationToken = default);
}

public sealed class YogabaseActorInvocationRequest
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public DateTimeOffset Deadline { get; set; }
    public string PayloadDigest { get; set; } = string.Empty;
    public byte[] InlinePayload { get; set; } = Array.Empty<byte>();
}

public enum YogabaseActorInvocationStatus
{
    InProgress = 0,
    Completed = 1,
    Failed = 2,
}

public sealed class YogabaseActorInvocationResult
{
    public YogabaseActorInvocationStatus Status { get; set; }
    public Guid InvocationId { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public string? ResultReference { get; set; }
    public string? FailureCode { get; set; }
    public long StateVersion { get; set; }
}

public interface IYogabaseActors
{
    Task<YogabaseActorInvocationResult> InvokeAsync(
        string functionId,
        string functionVersion,
        string instanceKey,
        YogabaseActorInvocationRequest request,
        CancellationToken cancellationToken = default);
}

public sealed class YogabaseWorkflowStartRequest
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public string PayloadDigest { get; set; } = string.Empty;
    public byte[] InlineInput { get; set; } = Array.Empty<byte>();
}

public sealed class YogabaseWorkflowStartResult
{
    public Guid WorkflowInstanceId { get; set; }
}

public sealed class YogabaseWorkflowCancelRequest
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public string PayloadDigest { get; set; } = string.Empty;
    public byte[] InlinePayload { get; set; } = Array.Empty<byte>();
}

public interface IYogabaseWorkflows
{
    Task<YogabaseWorkflowStartResult> StartAsync(
        string workflowId,
        string definitionVersion,
        YogabaseWorkflowStartRequest request,
        CancellationToken cancellationToken = default);

    Task CancelAsync(
        Guid workflowInstanceId,
        YogabaseWorkflowCancelRequest request,
        CancellationToken cancellationToken = default);
}

public sealed class YogabaseRealtimeLambdaInvocationRequest
{
    public string BindingId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public DateTimeOffset Deadline { get; set; }
    public byte[] Payload { get; set; } = Array.Empty<byte>();
    public string? InstanceKey { get; set; }
}

public enum YogabaseRealtimeLambdaInvocationOutcome
{
    Accepted = 0,
    Replayed = 1,
    Completed = 2,
    Rejected = 3,
    Unavailable = 4,
}

public sealed class YogabaseRealtimeLambdaInvocationReceipt
{
    public YogabaseRealtimeLambdaInvocationOutcome Outcome { get; set; }
    public string InvocationId { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public string? FailureCode { get; set; }
}

public sealed class YogabaseRealtimeEvent
{
    public const string CurrentSchema = "yogabase.lambda-realtime-event.v1";

    public string Schema { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string InvocationId { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public JsonElement Payload { get; set; }

    /// <summary>
    /// The payload as the JSON text it arrived as, or <see langword="null"/> when the event carried
    /// none. Beside <see cref="Payload"/> for callers that parse with their own serializer (Unity's
    /// <c>JsonUtility</c>, Newtonsoft) rather than walking a <see cref="JsonElement"/>. It is read
    /// from <see cref="Payload"/> on each access and is never part of the wire shape.
    /// </summary>
    [JsonIgnore]
    public string? PayloadJson => Payload.ValueKind == JsonValueKind.Undefined ? null : Payload.GetRawText();

    /// <summary>
    /// The topic this event was published on, or <see langword="null"/> from a server that predates
    /// the field.
    ///
    /// <para>
    /// A broadcast could be attributed by which subscription fired, but an event a Lambda addressed
    /// to this user arrives without any subscription at all — it is routed to the signed-in
    /// identity, not to a topic group — so this is how a handler tells <c>inventory.updated</c> from
    /// <c>match.found</c>. It is nullable rather than required because it was added to the existing
    /// schema version: an older gateway simply does not send it, and treating that as a protocol
    /// error would break clients against installations that have not been upgraded yet.
    /// </para>
    /// </summary>
    public string? Topic { get; set; }
}

/// <summary>
/// The <c>presence</c> client method's payload: <see cref="Subject"/> became present on
/// (<see cref="Join"/>) or absent from (<see cref="Leave"/>) <see cref="Topic"/>. Delivered at least
/// once across gateway replicas; <see cref="IYogabaseRealtime.GetPresenceAsync"/> is authoritative.
/// </summary>
public sealed class YogabaseRealtimePresenceEvent
{
    public const string Join = "join";
    public const string Leave = "leave";

    public string Topic { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
}

/// <summary>One subject present on a topic, and how many of its connections track it.</summary>
public sealed class YogabaseRealtimePresenceMember
{
    public string Subject { get; set; } = string.Empty;
    public int Connections { get; set; }
}

/// <summary>
/// The answer to <c>GetPresence</c>: the subjects present on one topic, at most
/// <see cref="YogabaseRealtimePresenceLimits.MaximumSnapshotMembers"/> of them, and whether more existed.
/// </summary>
public sealed class YogabaseRealtimePresenceSnapshot
{
    public string Topic { get; set; } = string.Empty;
    public IReadOnlyList<YogabaseRealtimePresenceMember> Members { get; set; } = Array.Empty<YogabaseRealtimePresenceMember>();
    public bool Truncated { get; set; }
}

/// <summary>The realtime hub's presence bounds and the codes its presence methods refuse with.</summary>
public static class YogabaseRealtimePresenceLimits
{
    public const int MaximumTrackedTopicsPerConnection = 16;
    public const int MaximumSnapshotMembers = 1000;

    /// <summary>Presence is not enabled for this runtime.</summary>
    public const string Unavailable = "presence_unavailable";

    /// <summary>The topic is outside the realtime topic grammar.</summary>
    public const string TopicInvalid = "presence_topic_invalid";

    /// <summary>The connection already tracks the maximum number of topics.</summary>
    public const string TopicLimit = "presence_topic_limit";

    /// <summary>The shared presence store did not answer; established connections carry on.</summary>
    public const string StoreUnavailable = "presence_store_unavailable";
}

/// <summary>The realtime gateway's refusal of a connection whose session has ended.</summary>
public static class YogabaseRealtimeErrors
{
    /// <summary>
    /// 401: the realtime gateway refused this session's access token, the realm's name for which is
    /// <c>invalid_token</c>. The session ended (a sign-out, a completed password reset, an
    /// authenticator enrolment, or an administrator's MFA reset, disable or delete of the account),
    /// so no reconnect with it can succeed: sign in again, then connect. The gateway closes an open
    /// connection of an ended session at its next hub call, and otherwise within 30 seconds, with
    /// SignalR's close message carrying the error <c>invalid_token: The session of this connection
    /// has ended.</c> and no reconnect allowed; the client reports that close as this refusal too.
    /// </summary>
    public const string SessionEnded = "invalid_token";
}

public interface IYogabaseRealtime
{
    bool IsConnected { get; }
    event Func<YogabaseRealtimeEvent, Task>? MessageReceived;

    /// <summary>A subject joined or left a topic this connection tracks or is subscribed to.</summary>
    event Func<YogabaseRealtimePresenceEvent, Task>? PresenceChanged;

    /// <summary>
    /// The connection closed and will not reconnect by itself. The argument is <see langword="null"/>
    /// after <see cref="DisconnectAsync"/> and when the gateway closed the connection without naming an
    /// error. It is a <see cref="YogabaseApiException"/> with
    /// <see cref="YogabaseRealtimeErrors.SessionEnded"/> (401) when the gateway closed the connection
    /// because its session ended (SignalR's close message with the error
    /// <c>invalid_token: The session of this connection has ended.</c>, at the session's next hub call
    /// or within 30 seconds; a call still pending throws the same) and when a reconnect was refused
    /// because the session ended: the client does not reconnect after that close, and stops
    /// reconnecting at that refusal instead of trying again. Otherwise it is the error the
    /// connection closed with, after the automatic reconnects (at 0, 2, 10 and 30 seconds) were spent.
    /// </summary>
    event Func<Exception?, Task>? Closed;

    /// <summary>
    /// Opens the connection, or does nothing when it is open. A gateway that refuses this session's
    /// access token, because the session ended, throws a <see cref="YogabaseApiException"/> with
    /// <see cref="YogabaseRealtimeErrors.SessionEnded"/> (401), and so does a session whose refresh
    /// the gateway refused as <c>invalid_grant</c>; every call that connects first does the same.
    /// </summary>
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
    Task<IAsyncDisposable> SubscribeAsync(string topic, CancellationToken cancellationToken = default);
    Task<YogabaseRealtimeLambdaInvocationReceipt> InvokeLambdaAsync(
        YogabaseRealtimeLambdaInvocationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes the signed-in subject present on <paramref name="topic"/> and subscribes this
    /// connection to it. Tracking a tracked topic is a no-op. Needs the
    /// <see cref="YogabaseCapability.RealtimePresence"/> capability; refused with
    /// <see cref="YogabaseRealtimePresenceLimits.TopicLimit"/> before it reaches the hub when this
    /// connection already tracks <see cref="YogabaseRealtimePresenceLimits.MaximumTrackedTopicsPerConnection"/>
    /// topics. Tracked topics are tracked again whenever the connection is re-established.
    /// </summary>
    Task TrackPresenceAsync(string topic, CancellationToken cancellationToken = default);

    /// <summary>
    /// Withdraws presence on <paramref name="topic"/>. The hub leaves the connection subscribed; that
    /// implicit subscription is not restored after a reconnect, so use
    /// <see cref="SubscribeAsync"/> to keep receiving the topic.
    /// </summary>
    Task UntrackPresenceAsync(string topic, CancellationToken cancellationToken = default);

    /// <summary>The subjects present on <paramref name="topic"/>, validated against the hub's bounds.</summary>
    Task<YogabaseRealtimePresenceSnapshot> GetPresenceAsync(string topic, CancellationToken cancellationToken = default);
}
