# Yogabase.Yogabase.RuntimeHost

Preview .NET/Unity runtime-host client for a Yogabase hosted self-contained service workload — a
dedicated server that carries its own runtime and participates in lifecycle only through the
runtime-host wire contract. The package targets .NET Standard 2.1 and .NET 10.

It is deliberately **separate** from `Yogabase.Yogabase.Client`. A headless dedicated server does
not want a SignalR dependency, and it does not want reflection-based JSON: this package depends on
nothing beyond `HttpClient` and `System.Text.Json`, and it reads every response through the JSON
DOM (`JsonNode`/`JsonObject`) rather than `JsonSerializer.Deserialize<T>`, so an IL2CPP build has
nothing to strip.

```csharp
using Yogabase.Yogabase.RuntimeHost;

await using var host = new YogabaseRuntimeHostClient();
host.Connect();                       // starts the background heartbeat loop
await host.ReadyAsync();              // request readiness once the server can accept players

await foreach (var assignment in host.WatchAssignmentsAsync(TimeSpan.FromSeconds(2), stopping))
{
    if (assignment.Kind == "allocated")
    {
        // the match has been placed on this instance
    }
}

await host.ShutdownAsync();           // begin an auditable drain
```

## Refusals and the startup window

A refused call throws `YogabaseRuntimeHostException`, carrying the HTTP status, the relay's `code`
and the raw body. Two codes are not terminal. A freshly started Pod's first calls can reach the relay
before the member has reported that Pod, and the relay then answers
`503 RUNTIME_HOST_INSTANCE_PENDING` with a `retryAfterSeconds` hint. `HeartbeatOnceAsync` and
`ReadyAsync` wait that out, each wait being the hint (2 seconds without one), until
`YogabaseRuntimeHostOptions.StartupPendingBudget` is spent (default 60 seconds; zero disables it),
and then throw the last pending refusal. Every other code is thrown on the first attempt, and
`ReserveAsync`, `ShutdownAsync` and the assignment watch never wait. Tests substitute
`StartupPendingDelay` so nothing sleeps.

The other is `503 RUNTIME_HOST_UNAVAILABLE`, which any of the five operations can answer: the call
could not be completed, so repeat it. The contract made it retryable on 2026-11-26 (it had said an
open-gate build never answers it, and a build whose compiled runtime-host gate is closed still answers
it to every call). It carries no `retryAfterSeconds`, `IsRetryable` is true, and it is thrown at once
like `429` and `504`, not waited out.

The relay answers three statuses with no body at all: `413` (the request body is over its 64 KiB
limit), `429` (64 calls of this Pod are already waiting for their answers; nothing was forwarded)
and `504` (no answer within its 30 seconds, so the call may or may not have taken effect). Each
throws `YogabaseRuntimeHostException` too, with that status, the code `UNKNOWN` and an empty
`BodyJson`. `IsRetryable` is true for the pending refusal, `RUNTIME_HOST_UNAVAILABLE`, `429` and
`504` and false for everything else, `413` included. The client does not retry
`RUNTIME_HOST_UNAVAILABLE`, `429` or `504` itself: repeat `ReadyAsync`,
`ReserveAsync`, `ShutdownAsync` and the assignment read as they were, and a heartbeat with the next
sequence, which `HeartbeatOnceAsync` sends.

The background loop that `Connect` starts keeps going after a failed heartbeat. Pass
`Connect(onHeartbeatFailure)` to see those failures instead of losing them.

A refusal is `{code, detail}` (with `retryAfterSeconds` on the pending refusal only), so the code is
read from `code` alone: a body that carries a `title` and no `code`, or no JSON body at all, reads as
the code `UNKNOWN`.

## The request timeout

`YogabaseRuntimeHostOptions.RequestTimeout` bounds every call. Its default is the relay's own answer
timeout (30 seconds, `answerTimeoutSeconds` in the contract) plus 10 seconds, so a call the relay cannot
get answered ends with the relay's `504` rather than a cancellation the client raised just before it.
When the timeout does fire (you set it shorter, or the relay itself stalled), the call throws
`YogabaseRuntimeHostException` with a `StatusCode` of 0, the code
`YogabaseRuntimeHostException.RequestTimeoutCode` (`CLIENT_REQUEST_TIMEOUT`), `IsRetryable` true and a
message that names the timeout. The call may or may not have taken effect, exactly as after a `504`.
Only the token you pass in cancels as `OperationCanceledException`.

## The assignment watch

`WatchAssignmentsAsync(pollInterval, onFailure, cancellationToken)` (and the same call without the
callback) treats a failed poll as the contract does for the assignments route:

- A terminal refusal ends the watch: the `YogabaseRuntimeHostException` is thrown out of the
  `await foreach`. The terminal set is what the document lists for the route: `RUNTIME_HOST_RELAY_INVALID`,
  `RUNTIME_HOST_REQUEST_INVALID`, `RUNTIME_HOST_RESUME_TOKEN_INVALID`, `RUNTIME_HOST_STALE_EPOCH` and
  `RUNTIME_HOST_WRONG_GENERATION`.
- A retryable answer (`IsRetryable`: the pending refusal, `RUNTIME_HOST_UNAVAILABLE`, `429`, `504`,
  the client's own request timeout) and a transport fault (`HttpRequestException`, `IOException`) are tried again on the next
  tick with the same resume token, silently.
- Anything else, such as a refusal the document does not list for the route or a page that is not
  JSON, goes to `onFailure` and the watch keeps polling. The same failure on consecutive polls is
  reported once; a good page, or a different failure, makes the next one a new report. A throwing
  callback is swallowed.

Cancelling the token ends the watch. It ends cleanly when the cancel lands in the delay between polls,
or just after a poll failed with something the watch would have retried or reported (that failure is
then neither thrown nor reported); it throws `OperationCanceledException` when the cancel lands while
a request is in flight. A terminal refusal is thrown even when the cancel lands as it arrives.

Disposing the client ends a running watch (with the cancellation or `ObjectDisposedException` of the
call it was in) rather than polling a disposed client. A poll that failed for its own reason as the
disposal landed ends it with an `ObjectDisposedException` that carries the failure, unless the failure
is a terminal refusal.

## What this client talks to

The workload calls its member's Pod-local relay sidecar over loopback — by default
`http://127.0.0.1:8090`, overridden by the `YOGABASE_RUNTIME_HOST_ENDPOINT` environment variable
the platform injects. Exactly five routes exist:

| Call | Route |
| --- | --- |
| `HeartbeatOnceAsync` | `POST /runtime-host/v1/self/heartbeat` |
| `ReadyAsync` | `POST /runtime-host/v1/self/ready` |
| `ReserveAsync` | `POST /runtime-host/v1/self/reserve` |
| `ShutdownAsync` | `POST /runtime-host/v1/self/shutdown` |
| `WatchAssignmentsOnceAsync` | `GET /runtime-host/v1/self/assignments` |

A page also states the head when the Control Plane does: `HeadState` is the instance's current
lifecycle state as the Control Plane observes it (a lapsed lease reads `Unknown` although no event
records the lapse) and `HeadSequence` the newest event's sequence. `ReadCurrentStateAsync` uses it
to answer the current state in one read, and against a Control Plane that predates the head it
pages the stream to its end instead, which is what a consumer had to do before. A head in a shape
outside the contract reads as no head; the contract makes `headSequence` at least 1, so a value below
1 reads as no sequence. `RuntimeHostCurrentState.IsReady` is true for `Ready`,
`Reserved` and `Allocated` only; a state name the client does not know is not ready.

A Unity project takes this client as a built assembly from `src/unity/Yogabase.Yogabase.RuntimeHost.Unity`:
the same sources, compiled for netstandard2.1 against System.Text.Json 8.0.5, so it binds Unity's own
8.0 copy.

## The contract

The five routes, the lease and page shapes, the refusal codes and the relay's limits (a 64 KiB
body, 64 pending calls, a 30 second answer timeout, 100 events per page, reservations clamped to
1-600 seconds, a 30 second lease, a 2 second retry hint) are those of
`contracts/yogabase-runtime-host-self-v1.openapi.json` in the SDK repository, a byte-identical copy
of the document the product published on 2026-10-20 and revised on 2026-11-26 in description text
only (SHA-256 `2dddade3…`), when `RUNTIME_HOST_UNAVAILABLE` became retryable. The SDK does not generate from it: this client is
authored, and `YogabaseRuntimeHostContractTests` holds its routes, limits and refusal codes to the
document.

## Deliberate omissions

- **No instance id.** Nothing here takes, stores, or sends one. The Control Plane resolves the
  instance from the binding the member Agent stamps from its own Pod observation, so a workload can
  never assert an identity that is not its own.
- **No credential.** This client never sets an `Authorization` header or sends an API key. The relay
  accepts neither application nor delivery credentials, and it holds none itself.
- **No allocation method.** Allocation placement and release are backend-only Control Plane
  operations; the relay refuses `/runtime-host/v1/self/allocate` with
  `403 RUNTIME_HOST_RELAY_ALLOCATION_BACKEND_ONLY`, and no `/allocations` route is mapped on it.
  The absence of an allocate call is contract, not an oversight.
- **Polling, not streaming.** The relay is strictly request/response, so the assignment watch is a
  resume-token poll. An empty resume token in a page means "no progress" and does not reset the
  cursor.

`YogabaseRuntimeHostClient` is not a general-purpose HTTP client: it pins its base address, bounds
every call with a request timeout, and disables redirects, proxies, cookies, and default credentials.

## Third-party notices

The client loop shape is a faithful, modified derivative of Agones' `sdks/csharp/sdk/AgonesSDK.cs`
(Apache-2.0, v1.60.0, commit `67b44a783218f7811084adaa5d9b334fb28e44ba`). Copyright Contributors to
Agones a Series of LF Projects, LLC. The unmodified licence ships in this package at
`licenses/Apache-2.0-Agones.txt`, and every derived source file records the exact modifications.
No Agones wire contract, type name, or resource model is reproduced.
