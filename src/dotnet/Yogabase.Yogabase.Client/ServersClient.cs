using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Yogabase.Yogabase;

/// <summary>
/// One allocated hosted-service instance and the addresses a client may connect to.
/// </summary>
public sealed class YogabaseServer
{
    /// <summary>Opaque instance identifier. Treat it as a bounded token, not a parsed value.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>
    /// Lifecycle state reported by the gateway, verbatim. The client does not translate it into an
    /// enumeration, because a state Yogabase adds later must stay readable rather than throw.
    /// </summary>
    public string State { get; set; } = string.Empty;

    /// <summary>
    /// Externally reachable addresses of this instance's declared ports. Empty when no member has
    /// observed an address for the instance yet, and always empty once the instance has ended
    /// (<c>Terminated</c>, or its Pod proven gone); a client must not connect to such an instance.
    /// </summary>
    public IReadOnlyList<YogabaseServerPort> NetworkPorts { get; set; } = Array.Empty<YogabaseServerPort>();

    /// <summary>
    /// The instance's one address, in the Agones shape: the same host every <see cref="NetworkPorts"/> entry
    /// carries, an IP literal or a DNS name. <see langword="null"/>, never empty, exactly when
    /// <see cref="NetworkPorts"/> is empty.
    /// </summary>
    public string? Address { get; set; }

    /// <summary>
    /// Always <see langword="null"/> against Yogabase: the product sends no typed address list, on the instance or
    /// on a port (the mirrored contract says so), and <see cref="Address"/> is the instance's one address. Kept so
    /// that code written against it still compiles; it will be removed.
    /// </summary>
    [Obsolete("Yogabase sends no typed address list; this is always null. Use Address, or each port's Host.")]
    public IReadOnlyList<YogabaseServerAddress>? Addresses { get; set; }

    /// <summary>The named port, or <see langword="null"/> when the instance does not declare it.</summary>
    public YogabaseServerPort? FindPort(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("A port name is required.", nameof(name));
        }

        foreach (var port in NetworkPorts)
        {
            if (string.Equals(port.Name, name, StringComparison.Ordinal))
            {
                return port;
            }
        }

        return null;
    }
}

/// <summary>One externally reachable port of an allocated instance.</summary>
public sealed class YogabaseServerPort
{
    /// <summary>Port name as declared by the build (for example <c>game</c>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Port the workload itself listens on inside its Pod.</summary>
    public int InternalPort { get; set; }

    /// <summary>Port a client connects to on <see cref="Host"/>.</summary>
    public int ExternalPort { get; set; }

    /// <summary>Transport protocol, <c>udp</c> or <c>tcp</c>.</summary>
    public string Protocol { get; set; } = string.Empty;

    /// <summary>
    /// The address to dial for this port, as the member observed and signed it: an IP literal or a DNS name of up
    /// to 253 characters, the same value as the instance's <see cref="YogabaseServer.Address"/>.
    /// </summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>The <c>host:port</c> a client dials.</summary>
    public string Endpoint => Host + ":" + ExternalPort.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Always <see langword="null"/> against Yogabase: a port has no address of its own, and every port of an
    /// instance is reached at the instance's one address, which <see cref="Host"/> repeats. Kept so that code
    /// written against it still compiles; it will be removed.
    /// </summary>
    [Obsolete("Yogabase sends no per-port address; this is always null. Use Host.")]
    public string? Address { get; set; }

    /// <summary>Always <see langword="null"/> against Yogabase; see <see cref="YogabaseServer.Addresses"/>.</summary>
    [Obsolete("Yogabase sends no typed address list; this is always null. Use Host.")]
    public IReadOnlyList<YogabaseServerAddress>? Addresses { get; set; }
}

/// <summary>
/// One typed address in the Agones shape: its kind and the address itself. Yogabase sends none; only the obsolete
/// <see cref="YogabaseServer.Addresses"/> and <see cref="YogabaseServerPort.Addresses"/> read it.
/// </summary>
[Obsolete("Yogabase sends no typed address list. Use YogabaseServer.Address, or each port's Host.")]
public sealed class YogabaseServerAddress
{
    /// <summary>
    /// What kind of address this is, verbatim (for example <c>Advertised</c>, <c>ExternalIP</c>,
    /// <c>InternalIP</c>, <c>ExternalDNS</c>, <c>InternalDNS</c>, <c>Hostname</c> or <c>PodIP</c>). Not
    /// an enumeration, so a kind added later stays readable.
    /// </summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>An IP literal or DNS name.</summary>
    public string Address { get; set; } = string.Empty;
}

/// <summary>Request body of <c>POST /v1/servers/start</c>.</summary>
public sealed class YogabaseServerStartRequest
{
    /// <summary>Canonical id of the hosted service to allocate an instance of.</summary>
    public string Service { get; set; } = string.Empty;

    /// <summary>
    /// Optional bounded string map recorded on the allocation and carried to the instance. It
    /// travels to customer code, so it must never carry a credential or another player's identity.
    /// </summary>
    public IReadOnlyDictionary<string, string>? CustomData { get; set; }

    /// <summary>
    /// Optional key that makes the start safe to retry: 1 to 256 characters, with no leading or trailing white space
    /// and no control character. It belongs to the signed-in player in this environment. The same start repeated
    /// under it, through any gateway and after a <c>504</c> or a restart, is answered with the server the first one
    /// allocated, as it is now, even when no instance is Ready any more; a different start under it, or one after
    /// that server was released, is refused <c>409 server_idempotency_conflict</c> and allocates nothing (start
    /// again under a new key). A key is remembered until 24 hours after its server ended. Without one, every start is
    /// a new allocation. A gateway from before 2026-11-26 refuses a start that carries one as
    /// <c>400 server_request_invalid</c>.
    /// </summary>
    public string? IdempotencyKey { get; set; }
}

/// <summary>
/// The answer of <see cref="IYogabaseServers.ListAsync"/>: the listed instances in server-id order, and whether the
/// gateway cut the list at its bound.
/// </summary>
public sealed class YogabaseServerList : IReadOnlyList<YogabaseServer>
{
    private readonly IReadOnlyList<YogabaseServer> servers;

    internal YogabaseServerList(IReadOnlyList<YogabaseServer> servers, bool truncated)
    {
        this.servers = servers;
        Truncated = truncated;
    }

    /// <summary>
    /// Whether the list left out at least one instance at its bound of 200 instances or 65536 bytes of JSON (the
    /// <c>X-Yogabase-List-Truncated: true</c> response header). The left-out instances follow the listed ones in
    /// server-id order, and <see cref="IYogabaseServers.GetAsync"/> still answers each of them by its id.
    /// </summary>
    public bool Truncated { get; }

    /// <inheritdoc/>
    public YogabaseServer this[int index] => servers[index];

    /// <inheritdoc/>
    public int Count => servers.Count;

    /// <inheritdoc/>
    public IEnumerator<YogabaseServer> GetEnumerator() => servers.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Client-facing game-server allocation. Every call is authenticated with the signed-in player's
/// access token against the application gateway; no developer or workload credential is accepted.
/// </summary>
public interface IYogabaseServers
{
    /// <summary>
    /// Allocates a Ready instance of one hosted service and returns its address. A service with no
    /// Ready instance carrying an observed address is refused with <c>server_none_available</c>
    /// rather than answered with an address nothing listens on. A start under an
    /// <see cref="YogabaseServerStartRequest.IdempotencyKey"/> already used for another start, or whose server was
    /// released, is refused <c>409 server_idempotency_conflict</c>. Every call of this interface may be refused
    /// <c>server_unavailable</c>, which may be retried: <c>429</c> (the gateway shed the call unrelayed),
    /// <c>504</c> (the Control Plane did not answer within 20 seconds; a start may still have been carried out,
    /// and the gateway gives back an unkeyed one) and <c>503</c> (the relay itself refused the call).
    /// </summary>
    Task<YogabaseServer> StartAsync(YogabaseServerStartRequest request, CancellationToken cancellationToken = default);

    /// <summary>Allocates a Ready instance of one hosted service with no custom data.</summary>
    Task<YogabaseServer> StartAsync(string service, CancellationToken cancellationToken = default);

    /// <summary>
    /// The instances the caller's environment still has, including those allocated to other players, ordered by
    /// server id and bounded to the first 200 and to 65536 bytes of JSON; <see cref="YogabaseServerList.Truncated"/>
    /// says whether the bound left any out. An ended instance (<c>Terminated</c>, or its Pod proven gone) is not
    /// listed. An instance whose address no member has observed is listed with empty
    /// <see cref="YogabaseServer.NetworkPorts"/>.
    /// </summary>
    Task<YogabaseServerList> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads one instance, including one that has ended and is no longer listed: it answers in state
    /// <c>Terminated</c> (until 24 hours after it ended, then <c>server_not_found</c>) or in the state last observed
    /// for it, always with empty <see cref="YogabaseServer.NetworkPorts"/> and no address. A server id from another
    /// project is answered as one that does not exist.
    /// </summary>
    Task<YogabaseServer> GetAsync(string serverId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases the allocation this caller holds on one instance and returns the instance's state
    /// after the release. It is never a deletion, and an instance allocated to a different caller
    /// is refused with <c>server_stop_not_available</c>. Stopping an ended instance still releases the allocation
    /// and answers the instance in its ended state.
    /// </summary>
    Task<YogabaseServer> StopAsync(string serverId, CancellationToken cancellationToken = default);
}

internal sealed class YogabaseServersClient : IYogabaseServers
{
    /// <summary>The service-id grammar the product's bundle contract pins, spelled the same way.</summary>
    private static readonly Regex ServiceIdPattern = new(
        "^[a-z0-9](?:[-a-z0-9]{0,61}[a-z0-9])?$",
        RegexOptions.CultureInvariant);

    private const int MaximumServiceIdLength = 63;
    private const int MaximumServerIdLength = 128;
    private const int MaximumCustomDataEntries = 32;
    private const int MaximumCustomDataKeyLength = 64;
    private const int MaximumCustomDataValueLength = 1024;
    private const int MaximumCustomDataBytes = 4 * 1024;
    private const int MaximumTypedAddresses = 16;
    private const int MaximumIdempotencyKeyLength = 256;
    private const string ListTruncatedHeader = "X-Yogabase-List-Truncated";

    private readonly YogabaseHttpTransport transport;

    internal YogabaseServersClient(YogabaseHttpTransport transport)
    {
        this.transport = transport;
    }

    public Task<YogabaseServer> StartAsync(string service, CancellationToken cancellationToken = default) =>
        StartAsync(new YogabaseServerStartRequest { Service = service }, cancellationToken);

    public async Task<YogabaseServer> StartAsync(
        YogabaseServerStartRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        ValidateService(request.Service);
        ValidateCustomData(request.CustomData);
        ValidateIdempotencyKey(request.IdempotencyKey);
        var response = await transport.SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.ServersStart,
            new StartBody { Service = request.Service, CustomData = request.CustomData, IdempotencyKey = request.IdempotencyKey },
            authenticated: true,
            cancellationToken).ConfigureAwait(false);
        return Validate(await YogabaseHttpTransport.ReadJsonAsync<YogabaseServer>(response, cancellationToken)
            .ConfigureAwait(false));
    }

    public async Task<YogabaseServerList> ListAsync(CancellationToken cancellationToken = default)
    {
        var response = await transport.SendAsync(
            HttpMethod.Get,
            YogabaseRoutes.Servers,
            body: null,
            authenticated: true,
            cancellationToken).ConfigureAwait(false);
        // The header is sent, as true, exactly when the list was cut; any other value is not the contract's.
        var truncated = false;
        if (response.Headers.TryGetValues(ListTruncatedHeader, out var values))
        {
            var marks = values.ToArray();
            if (marks.Length != 1 || !string.Equals(marks[0], "true", StringComparison.Ordinal))
            {
                response.Dispose();
                throw new YogabaseApiException(502, "server_response_invalid", "Yogabase returned an invalid game-server list mark.");
            }

            truncated = true;
        }

        // The contract pins a bare array; the gateway relays the Control Plane's body verbatim.
        var servers = await YogabaseHttpTransport.ReadJsonAsync<YogabaseServer[]>(response, cancellationToken)
            .ConfigureAwait(false);
        foreach (var server in servers)
        {
            Validate(server);
        }

        return new YogabaseServerList(servers, truncated);
    }

    public async Task<YogabaseServer> GetAsync(string serverId, CancellationToken cancellationToken = default)
    {
        var response = await transport.SendAsync(
            HttpMethod.Get,
            YogabaseRoutes.Server(EscapeServerId(serverId)),
            body: null,
            authenticated: true,
            cancellationToken).ConfigureAwait(false);
        return Validate(await YogabaseHttpTransport.ReadJsonAsync<YogabaseServer>(response, cancellationToken)
            .ConfigureAwait(false));
    }

    public async Task<YogabaseServer> StopAsync(string serverId, CancellationToken cancellationToken = default)
    {
        var response = await transport.SendAsync(
            HttpMethod.Post,
            YogabaseRoutes.ServerStop(EscapeServerId(serverId)),
            body: null,
            authenticated: true,
            cancellationToken).ConfigureAwait(false);
        return Validate(await YogabaseHttpTransport.ReadJsonAsync<YogabaseServer>(response, cancellationToken)
            .ConfigureAwait(false));
    }

    private static string EscapeServerId(string serverId)
    {
        if (serverId is null)
        {
            throw new ArgumentNullException(nameof(serverId));
        }
        if (string.IsNullOrWhiteSpace(serverId)
            || serverId.Length > MaximumServerIdLength
            || !string.Equals(serverId, serverId.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException("A bounded non-empty server id is required.", nameof(serverId));
        }

        return Uri.EscapeDataString(serverId);
    }

    private static void ValidateService(string service)
    {
        if (string.IsNullOrWhiteSpace(service)
            || service.Length > MaximumServiceIdLength
            || !ServiceIdPattern.IsMatch(service))
        {
            throw new ArgumentException(
                "A canonical hosted-service id is required: lowercase letters, digits and '-', "
                + "starting and ending with a letter or digit, at most 63 characters.",
                nameof(service));
        }
    }

    private static void ValidateIdempotencyKey(string? key)
    {
        if (key is not null
            && (key.Length is < 1 or > MaximumIdempotencyKeyLength
                || !string.Equals(key, key.Trim(), StringComparison.Ordinal)
                || key.Any(char.IsControl)))
        {
            throw new ArgumentException(
                "An idempotency key is 1 to 256 characters with no leading or trailing white space and no control character.",
                nameof(key));
        }
    }

    private static void ValidateCustomData(IReadOnlyDictionary<string, string>? customData)
    {
        if (customData is null || customData.Count == 0)
        {
            return;
        }
        if (customData.Count > MaximumCustomDataEntries)
        {
            throw new ArgumentException("Custom data carries at most 32 entries.", nameof(customData));
        }

        // Ordinal-ordered, exactly as the Control Plane canonicalizes it before measuring, so the
        // 4 KiB bound refused here is the same one the server applies.
        var ordered = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in customData)
        {
            if (string.IsNullOrWhiteSpace(entry.Key)
                || entry.Key.Length > MaximumCustomDataKeyLength
                || entry.Value is null
                || entry.Value.Length > MaximumCustomDataValueLength)
            {
                throw new ArgumentException("A custom-data entry is outside the gateway limits.", nameof(customData));
            }

            ordered[entry.Key] = entry.Value;
        }

        var canonical = JsonSerializer.Serialize(ordered, YogabaseJson.Options);
        if (Encoding.UTF8.GetByteCount(canonical) > MaximumCustomDataBytes)
        {
            throw new ArgumentException("Custom data must be at most 4096 bytes as canonical JSON.", nameof(customData));
        }
    }

    // A malformed allocation is worse than a failed one: a caller that trusts an empty host will
    // dial its own machine. Reject the response instead of returning an unusable address. The obsolete typed-address
    // members are still checked when an answer carries them, as they were before Yogabase stated it never does.
#pragma warning disable CS0618
    private static YogabaseServer Validate(YogabaseServer server)
    {
        if (string.IsNullOrWhiteSpace(server.ServerId)
            || server.ServerId.Length > MaximumServerIdLength
            || string.IsNullOrWhiteSpace(server.State)
            || server.NetworkPorts is null)
        {
            throw new YogabaseApiException(502, "server_response_invalid", "Yogabase returned an invalid game-server instance.");
        }

        foreach (var port in server.NetworkPorts)
        {
            if (string.IsNullOrWhiteSpace(port.Name)
                || string.IsNullOrWhiteSpace(port.Host)
                || port.ExternalPort is < 1 or > 65535
                || port.InternalPort is < 1 or > 65535
                || port.Protocol is not ("udp" or "tcp")
                || !TypedAddressesAreWellFormed(port.Address, port.Addresses))
            {
                throw new YogabaseApiException(502, "server_response_invalid", "Yogabase returned an invalid game-server address.");
            }
        }

        if (!TypedAddressesAreWellFormed(server.Address, server.Addresses))
        {
            throw new YogabaseApiException(502, "server_response_invalid", "Yogabase returned an invalid game-server address.");
        }

        return server;
    }

    /// <summary>
    /// The Agones-shaped pair is optional, but when present it is bounded, typed and consistent: at
    /// most 16 addresses, each with a type and an address, and a stated address among them.
    /// </summary>
    private static bool TypedAddressesAreWellFormed(string? address, IReadOnlyList<YogabaseServerAddress>? addresses)
    {
        if (address is not null && string.IsNullOrWhiteSpace(address))
        {
            return false;
        }
        if (addresses is null)
        {
            return true;
        }
        if (addresses.Count > MaximumTypedAddresses)
        {
            return false;
        }
        foreach (var typed in addresses)
        {
            if (typed is null || string.IsNullOrWhiteSpace(typed.Type) || string.IsNullOrWhiteSpace(typed.Address))
            {
                return false;
            }
        }
        return address is null || addresses.Any(typed => string.Equals(typed.Address, address, StringComparison.Ordinal));
    }
#pragma warning restore CS0618

    private sealed class StartBody
    {
        public string Service { get; set; } = string.Empty;
        public IReadOnlyDictionary<string, string>? CustomData { get; set; }
        public string? IdempotencyKey { get; set; }
    }
}
