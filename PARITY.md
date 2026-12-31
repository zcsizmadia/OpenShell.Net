<!--
SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
SPDX-License-Identifier: Apache-2.0
-->

# .NET SDK feature parity

Target: the union of the Go, Rust, TypeScript, and Python SDK surfaces (the Python SDK left the upstream repository in
v0.1.12 and is published on PyPI only). Go is the broadest, so the .NET
shape follows it, with additions from the other three. Statuses were checked against the code, not carried
over from the plan.

Legend: ✅ done, 🚧 in progress, ⚠️ implemented with a limitation or not yet verified end to end, ⬜ todo.
Sources: G Go, R Rust, T TypeScript, P Python.

## Gateway API coverage

| Measure | Result |
|---|---|
| User-facing RPCs in the `OpenShell` service | ✅ 75 of 75 called by the curated client (v0.1.10 adds the six workspace secret RPCs and `InlineProviderRefreshSecrets`; v0.1.11 adds none; v0.1.12 adds `SetSecretRefreshUse`; v0.1.13, v0.1.14, and v0.1.15 add none) |
| `SandboxUpdates` service (`UpdateSandbox`, new in v0.1.7; needs compute-driver support, and gateway activation before v0.1.13) | ✅ curated as `ISandboxClient.UpdateAsync`; also `OpenShellClient.RawSandboxUpdates` |
| `ServiceDiscovery` service (`GetServiceRouteSnapshot`, `WatchServiceRoutes`, new in v0.1.9; needs the gateway's supervisor app listener) | ✅ curated as `IOpenShellClient.ServiceDiscovery`, one workspace per client; also `OpenShellClient.RawServiceDiscovery`, which the all-workspaces reads of discovery-only readers (v0.1.12) need |
| Supervisor and sandbox-internal RPCs (`ConnectSupervisor`, `RelayStream`, `PeerRelay`, `Peer*`, `PushSandboxLogs`, `Report*`, `FinalizeMainProcessExit`, `GetSandboxProviderEnvironment`, `GetSandboxProviderAccessToken`, `ExchangeProviderSubjectToken`, `IssueSandboxToken`, `RefreshSandboxToken`, `SubmitPolicyAnalysis`) | Excluded by design; no SDK implements them. Reachable through `OpenShellClient.Raw`. |
| Extension services (`ComputeDriver`, `CredentialDriver`, `GatewayInterceptor`, `SupervisorMiddleware`) | Excluded: they are contracts to implement, not call |

"Called" means the RPC is wired and unit tested against an in-memory gRPC invoker. See Testing for what has
and has not run against a real gateway. Counts are against the protos of the NVIDIA/OpenShell release in
`UPSTREAM_VERSION` (v0.1.15).

## Client surface (`IOpenShellClient`)

| Area | Operations | Seen in | Status |
|---|---|---|---|
| Health | `CheckAsync`, `GetGatewayInfoAsync`, `GetCurrentUserAsync` | G R T P | ✅ |
| Workspaces | create, get, list, delete, add/remove/list members, `InWorkspace(name)` scoped view | G R P | ✅ |
| Sandboxes | create, create from template, get, list, list IDs, stop, start, delete (typed `DeletionResult`) | G R T P | ✅ |
| Retrying sandbox create | opt-in `CreateSandboxOptions.Retry` (`CreateRetryOptions`): retries a mutation-lock timeout and waits out a same-name sandbox that is being deleted, within a budget; the fake shares the loop, with `FakeGateway.MutationLockTimeout` for `FailNext` (v0.1.11) | R | ✅ unit and fake; not run against a real gateway, which cannot be made to time out its lock on demand |
| Child sandboxes (experimental, v0.1.14) | `CreateSandboxOptions.Parent` (checks first that the gateway knows parents), `ListOptions.Parent`, `Sandbox.Parent`; fake with the policy, provider, nesting, and delete rules, but not the limit on children | none: upstream SDKs have no curated method yet | ✅ create, list, and the refused parent delete run against a real gateway with child sandboxes on, in the Integration workflow |
| Sandbox suspend and resume | `SuspendAsync`, `ResumeAsync` (`RestartIfRestoreFails`), `WaitSuspendedAsync`; Ready and Stopped waits fail fast on a suspended sandbox (v0.1.7) | G P | ✅ |
| Sandbox configuration update | `UpdateAsync` (`SandboxUpdate` with null-versus-empty fields, compare-and-swap, request id), `ResumePendingUpdateAsync`; fake with pending updates (v0.1.7) | none: upstream SDKs have no curated method | ✅ label updates and compare-and-swap run against a real gateway with updates enabled (Docker driver, Integration workflow); image, command, and environment changes need a driver that supports them (Kubernetes) and are not run |
| Sandbox waits | `WaitReadyAsync`, `WaitStoppedAsync`, `WaitDeletedAsync` with `ExpectedSandboxId` | G R T P | ✅ |
| Endpoint statuses and token-grant failure diagnostics (`Sandbox.EndpointStatuses`, `LastTokenGrantFailure`, `EndpointFailure`) | G | ✅ |
| Sandbox watch and logs | `WatchAsync`, `WatchLogsAsync`, `GetLogsAsync`, cursor resume, reconnect with backoff; `Provenance` on log lines and platform events (v0.1.15) | G R | ✅ |
| Sandbox providers | attach, detach, list, status, readiness waits (`WaitAsync`, `WaitAllAsync`) | G R T | ✅ attach, update, and detach with readiness waits run against a real sandbox in the Integration workflow |
| Templates | create, get, list, delete | G R T P | ✅ |
| Exec | `RunAsync`, `StreamAsync`, `InteractiveAsync` (stdin, resize, cancel), `ExecPythonAsync`; `TimedOut` on the exit (v0.1.14) | G R T P | ✅ |
| Files | upload and download for files, streams, and directories (tar over exec) | G | ✅ needs `tar` and `sh` in the sandbox image; files, streams, and directories round-trip against a real sandbox in the Integration workflow |
| Services | expose, get, list, delete, service exposures at create; application and gateway URLs (`ApplicationUrl`, `GatewayUrl`, `Sandbox.ApplicationServiceUrls`, `Sandbox.GatewayServiceUrls`), with `FakeGatewayOptions.ApplicationBaseUrl` in the fake (v0.1.10); HTTP/2 backends (`BackendHttpVersion`, v0.1.11) | G R T P | ✅ HTTP/2 against a real gateway only as the rejection of a gateway without the supervisor app listener |
| Service route discovery | `ServiceDiscovery.GetSnapshotAsync`, `WatchAsync` (reopens at the gateway's watch lifetime, skips repeated revisions, reconnects with backoff); fake derives routes from domain services of Ready sandboxes (v0.1.9); `ExpiresAt` is a refresh hint from v0.1.12 | R (raw client only) | ✅ unit and fake; against a real gateway only as the rejection of a gateway without the supervisor app listener |
| SSH | create and revoke session, `TunnelAsync`; direct SSH without a session token when `GetSandbox` advertises `x-openshell-direct-ssh` (v0.1.11); the fake keeps the session-token flow | G T | ✅ |
| TCP | `ForwardAsync` (duplex stream), `ListenAsync` (local listener) | G T | ✅ |
| Config | sandbox and gateway config, policy and setting updates, global scope | G T | ✅ |
| Policy | draft get, approve, reject, approve all, edit, undo, clear, history, status, revisions | G | ✅ the Integration workflow turns denied connections into mechanistic draft chunks and edits, approves (and waits for the revision to load), undoes, rejects, bulk-approves, and clears them |
| Providers | create, get, list (with label selector), update, delete, ensure | G P | ✅ run against a real gateway in the Integration workflow |
| Provider credentials | `GetCredentialsAsync` (operator-only, values redacted in `ToString`) | T P | ✅ the Integration workflow checks only the rejection: its mTLS client certificate is not an operator (`OU=operator`) identity |
| Provider profiles | list, get, import, update, lint, delete, platform view; `StablePlaceholder` with a gateway support check (v0.1.7) | G | ✅ lint, import, update, delete, and the platform view run against a real gateway in the Integration workflow, which ships no built-in profiles |
| Provider refresh | status, configure, rotate, delete; `MaterialSecrets` references, `InlineSecretsAsync`, and the `GitHubAppInstallation` strategy (v0.1.10); the `OAuth2JwtBearer` strategy with the profile's `Audience` and `ScopePlacement`, whose rules the fake models (v0.1.15) | G | ✅ |
| Workspace secrets | `Secrets`: create (with `RefreshUse`), get, list (label selector), update (null-versus-set fields, compare-and-swap), delete, reveal (operator only; values redacted in `ToString`); fake models the gateway rules and the `enable_workspace_secrets` and reveal settings (v0.1.10); `SetAllowedEndpointsAsync` (operator only, compare-and-swap on id and resource version) with the `enable_secret_endpoint_updates` setting in the fake (v0.1.12) | none: upstream SDKs have no curated method | ✅ create, get, list, update with compare-and-swap, and delete run against a real gateway with secrets enabled in the Integration workflow; reveal and endpoint edits only as the rejection of a non-operator |
| Rootfs staging | `BeginStagingAsync`, `StageAsync`, `RootfsDriverConfig.WithStagingToken` | none | ✅ |
| Raw access | generated gRPC clients on `OpenShellClient.Raw`, `OpenShellClient.RawSandboxUpdates`, and `OpenShellClient.RawServiceDiscovery`; `SandboxSpec.RawSpec` hook | R T | ✅ |
| Pagination | `Pager<T>` (items and pages), `ToListAsync` | G R T P | ✅ |
| Errors | `OpenShellException` with kind, gRPC status, and predicates, including `IsMutationLockTimeout` (v0.1.11) and `IsRateLimited` (v0.1.14) | G R T P | ✅ |
| Error details | `ErrorInfo`, `FieldViolations`, `RetryDelay` decoded from `google.rpc` details, validated against the call status | G R T P | ✅ |

## Transport and auth

| Feature | Seen in | Status |
|---|---|---|
| Plaintext h2c (loopback dev) | G R T P | ✅ |
| TLS with system roots or a pinned CA | G R T P | ✅ |
| mTLS client certificate | G T P | ✅ |
| Insecure skip-verify (development only) | G R T P | ✅ |
| Static bearer token, no auth | G R T P | ✅ |
| Refreshable token (single flight, proactive, and on `Unauthenticated`) | G R P | ✅ |
| Extra headers wrapper | G | ✅ |
| Cloudflare Access header and cookie auth | G R T | ✅ |
| Edge WebSocket tunnel proxy (`EdgeTunnelProxy`) | G R | ✅ |
| Edge tunnel started automatically for `cloudflare_jwt` gateways (`EdgeTunnelMode.Auto`, owned by the client) | R | ⚠️ tested against a fake WebSocket edge, not a real Cloudflare Access edge |
| Refusal to send credentials over plaintext to a non-loopback host | T | ✅ |
| Retry policy (reads only by default, backoff with jitter, honours the gateway retry delay, deadline aware) | G | ✅ |
| Owner-replica routing for exec, interactive exec, port forwarding, and SSH (`x-openshell-want-owner`, `x-openshell-replica`, one unrouted retry, 30 s owner cache) | G T P | ⚠️ unit tested with scripted headers; not run against a multi-replica gateway |
| Logger option (`ILoggerFactory`) | G | ⚠️ the gRPC channel, edge tunnel, retries, and watch reconnects log; waits and token refresh do not |
| Per-call deadline and cancellation | all | ✅ |

## OIDC (`OpenShell.Oidc`)

| Flow | Seen in | Status |
|---|---|---|
| Discovery and issuer validation; issuer and endpoint URLs with a literal `^` in the path are refused (v0.1.11) | G R T P | ✅ |
| Client credentials | G T P | ✅ |
| Refresh-token exchange | G R P | ✅ |
| Authorization code with PKCE, loopback callback, browser launch | G | ⚠️ tested against a stub identity provider |
| Device-code flow | G | ⚠️ tested against a stub identity provider |
| Keyboard (paste) flow | G | ✅ |
| Token cache, in-memory or on disk, in the CLI's `oidc_token.json` format (`expires_at`, `issuer`, `client_id`); a cached token is reused only for the same issuer and client | G R | ✅ checked against the shared `oidc-token-bundle.json` fixture |

## Gateway configuration (`OpenShell.Gateway`)

| Feature | Seen in | Status |
|---|---|---|
| Resolve the on-disk gateway config and active gateway, falling back to the system `active_gateway` when the user one is missing, empty or invalid | G P | ✅ |
| User entries shadow system registrations only when they hold `metadata.json`; credentials (`mtls/`, `oidc_token.json`, `edge_token`) always live in the user gateway directory (`GatewayMetadata.StateDirectory`) | G R | ✅ |
| List gateways and load metadata (sorted by name, unreadable registrations skipped, system default marked active) | G | ✅ |
| CLI discovery rules from v0.1.7: `OPENSHELL_SYSTEM_GATEWAY_DIR` system root, FQDN and IPv4 gateway names, Windows device names rejected on every platform | G | ✅ |
| mTLS bundle and token loading; renewed OIDC tokens are written back so the CLI stays signed in; a token the CLI marked `client_credentials` is renewed by repeating the grant with `$OPENSHELL_OIDC_CLIENT_SECRET` or `OidcClientSecretProvider` (v0.1.8) | G P | ✅ |
| `GatewayClient.Connect` convenience | P | ✅ |

## Testing support

| Feature | Seen in | Status |
|---|---|---|
| Interfaces for every client area, for mocking | G | ✅ |
| In-memory fake client (`OpenShell.Net.Testing`; 16 contract scenarios run against both the fake and the real client) | G | ✅ |
| `AddOpenShellFake()` to swap the fake into a DI container | none | ⬜ |
| Shared conformance fixtures consumed by tests (`conformance/*.json`) | G T P | ✅ |
| Unit tests on an in-memory gRPC invoker, on the net8.0, net10.0 and net11.0 runtimes (Linux and Windows CI) | G T P | ✅ |
| Integration tests against a real gateway (`OPENSHELL_GATEWAY_ADDRESS`) | G | ✅ the Integration workflow (`scripts/integration-gateway.sh`) runs them on pull requests, `main`, and nightly against the upstream gateway release in `UPSTREAM_VERSION` with the Docker driver and mTLS: lifecycle, stop, update and start, child sandboxes, exec (one-shot, streaming, interactive, gateway timeout), files, watch and logs, TCP forward and listen, SSH session and tunnel (direct when the gateway advertises it), services (HTTP/2 only as the rejection without the supervisor app listener), service discovery (as the rejection of a gateway without the supervisor app listener), config and policy reads, policy draft review, providers and provider profiles, workspace secrets (reveal and endpoint edits as rejections), sandbox provider attach and detach, pagination, and error kinds. Python exec skips because the default image has no `python3`; suspend is checked only as the Docker driver's rejection; provider credential export is checked only as a rejection (no operator certificate); provider refresh is not run (it needs a token endpoint) |
| Testcontainers fixture for a one-command local gateway | none | ⬜ |

## Packaging, docs, and CI

| Feature | Status |
|---|---|
| NuGet packages `OpenShell.Net`, `OpenShell.Net.DependencyInjection`, and `OpenShell.Net.Testing`, with shared metadata, README, and NOTICE; `net8.0` and `net10.0` builds (apps on .NET 11 use `net10.0`) | ✅ packed in CI with package validation; every pull request restores the packages into a consumer app on each framework and publishes a Native AOT consumer (trim and AOT warnings fail). Published to nuget.org (0.1.7, 0.1.8, 0.1.9, 0.1.10, 0.1.12, 0.1.13, 0.1.14); `PackageValidationBaselineVersion` checks API compatibility against the last release |
| `OpenShell.Net.DependencyInjection` (`AddOpenShell`, options binding, startup validation, keyed clients, factory, health check) | ✅ |
| Fluent builder for the DI registration (`AddOpenShellClient`) | ✅ |
| OpenTelemetry `ActivitySource` and `Meter` (`OpenShell.Sdk`, one client span and `rpc.client.duration` per RPC) | ✅ |
| Opt-in forwarding of `TRACEPARENT`/`TRACESTATE` from the environment (`TraceContextFromEnvironment`), as the OpenShell CLI does since v0.1.8 (upstream PR 2931) | ✅ |
| README (overview, install, quick start) and documentation site: getting started, 18 guides (including a feature parity summary), API reference (DocFX, GitHub Pages); every snippet compiled and most run against the fake in CI | ✅ |
| `scripts/ci.sh`, CI workflow (Linux and Windows) | ✅ runs on every pull request and on `main` |
| nuget.org release workflow (Trusted Publishing, tag validated against `UPSTREAM_VERSION`) | ✅ published v0.1.7, v0.1.8, v0.1.9, v0.1.10, v0.1.12, v0.1.13, and v0.1.14 (packages, symbols, GitHub release) |
| Vendored upstream protos and conformance fixtures, `scripts/sync-upstream.sh` (optional files for fixtures newer than the release), drift check in CI | ✅ the drift check runs in CI and fails on script errors |
| Weekly upstream sync pull request (`upstream-sync.yml`) | ✅ opened its first pull request for v0.1.10 (#104); it syncs only the vendored files, so SDK support still needs its own change |
| Editorconfig with analyzer severities and SPDX header enforcement | ✅ |

## Upstream changes in v0.1.15

Reviewed on 2026-12-30 against the ai-openshell/OpenShell v0.1.15 release. `openshell.proto` and `sandbox.proto` changed
among the vendored protos. The one new RPC, `PeerForwardSandboxRecord`, is between gateway replicas, and
`PushSandboxLogs` is deprecated (removal is planned for v0.2.0); both are excluded by design.

- Watch resume (upstream PR 6934): cursors are compared only within one connection. The watch used to keep one
  high-water mark across reconnects, so after a reconnect into another cursor space it could resume from a stale cursor.
- Supervisor-owned logs (upstream PR 6375): `SandboxLogLine.provenance` and `PlatformEvent.provenance` are `Provenance`
  on `LogLine` and `PlatformEvent`. Log-only reads need a live supervisor; the streaming guide says so. The fake reports
  `Live` and keeps logs readable in every phase.
- JWT Bearer refresh (upstream PR 6840): `RefreshStrategy.OAuth2JwtBearer`, and `Audience` and `ScopePlacement` on
  `ProfileCredentialRefresh`. The fake models the profile and material rules. The Integration workflow only lints such a
  profile, because a refresh needs a token endpoint. An older gateway rejects the unknown strategy, so no check is sent
  first.
- Plaintext credentials (upstream PRs 6847, 6861): `NetworkEndpoint.allow_plaintext_credentials` is on the generated
  policy types; a unit test checks it reaches the gateway, and the policy guide covers the new TLS default.
- Names of up to 63 characters (upstream PR 6469): the SDK does not limit name lengths and returns the gateway's service
  URLs, so nothing changes. The fake does not hash long service hostnames.
- The CLI's `sandbox exec` waits for a sandbox that is not Ready (upstream PR 5971). Not curated: `WaitReadyAsync`
  before the exec does the same.
- The Rust SDK's in-process edge tunnel (upstream PR 6856) changes no protocol, and the refusal of `Origin` on the
  WebSocket tunnel (upstream PR 6858) does not affect this SDK, which sends none.
- The release still publishes no Docker driver, and ai-openshell/desktop has no releases, so the Integration workflow
  keeps the v0.1.12 driver.
- KEDA autoscaling, Istio, SPIFFE brokering, Cedar and WebSocket policy fixes, and the CLI's `--credential` change are
  gateway, supervisor, CLI, and deployment changes. No other SDK-facing change.

## Upstream changes in v0.1.14

Reviewed on 2026-12-22 against the ai-openshell/OpenShell v0.1.14 release. `openshell.proto` and `sandbox.proto` changed
among the vendored protos; no RPC or service was added.

- Child sandboxes (upstream PR 5641, experimental, off by default): `CreateSandboxRequest.parent`,
  `ListSandboxesRequest.parent`, `ListSandboxesResponse.parent`, and `Sandbox.parent`. Curated as
  `CreateSandboxOptions.Parent`, `ListOptions.Parent`, and `Sandbox.Parent`. An older gateway ignores the field, so a
  create with a parent first sends a one-item list by parent, as the CLI does, and both fail with `Unimplemented` when
  the reply names no parent. The Rust SDK does not take a parent yet (upstream issue 6247). The gateway's `/mcp` endpoint
  and the Rust SDK's `post_mcp` are not gRPC and are not curated. `child_sandboxes_enabled` is supervisor-only.
- Exec timeouts: `ExecSandboxExit.timed_out` is `TimedOut` on `ExecExit` and `ExecResult`, and on the fake's
  `FakeExecScript`.
- Rate limits: a call refused by the gateway's gRPC rate limit carries the `RATE_LIMITED` reason;
  `OpenShellException.IsRateLimited` matches it. The kind stays `Unknown`.
- The Rust SDK reports definitive certificate rejections as TLS errors. Here a failed handshake stays `Unavailable`, as
  the errors guide documents.
- The release still publishes no Docker driver, and ai-openshell/desktop has no releases, so the Integration workflow
  keeps the v0.1.12 driver. It now sets `experimental_enable_child_sandboxes`.
- The MXC driver leaving core, warm pools without `enabled`/`revision`, the Envoy service router, trusted sidecars,
  image-pull secrets and node selectors, `host.openshell.internal` in the default certificate, browser authorization and
  token-exchange renewal for provider credentials, and supervisor metrics are gateway, CLI, and deployment changes. No
  other SDK-facing change.

## Upstream changes in v0.1.13

Reviewed on 2026-12-16 against the ai-openshell/OpenShell v0.1.13 release. Only `sandbox.proto` changed among the
vendored protos; no RPC, service, or curated type was added.

- Endpoint forwarding (upstream PR 6554): `NetworkEndpoint.forward_request_id` sends `X-OpenShell-Request-ID`
  upstream, and `forward_trace_context` forwards the supervisor's W3C trace context. Policies are the generated wire
  types, so both are available as `ForwardRequestId` and `ForwardTraceContext`; a unit test checks they reach the
  gateway on create. `captured_labels` (upstream PR 6504) is on the supervisor settings messages only.
- Sandbox updates are always on (upstream PR 6351); `enable_sandbox_updates = false` no longer turns them off. The
  docs say activation applies only before v0.1.13, and the Integration workflow no longer sets it. The fake keeps
  `FakeGatewayOptions.SandboxUpdatesEnabled` to model older gateways.
- Service discovery registers application endpoints only through shared supervisors (upstream PRs 6364, 6563); the
  networking guide says so. No SDK change.
- A create that the driver refuses for capacity fails with `RESOURCE_EXHAUSTED` instead of `INTERNAL` (upstream PR
  6456). It maps to `OpenShellErrorKind.Unknown`, with the status in `GrpcStatusCode`; the sandboxes guide says so.
- Core releases no longer publish the Docker, Podman, and VM driver binaries, and the gateway image ships only the
  gateway (upstream PRs 6423, 6463, 6470); the drivers moved to ai-openshell/desktop, which has no releases yet, and
  upstream's `e2e/with-docker-gateway.sh` is gone. The Integration workflow runs the v0.1.13 gateway with the
  checksum-verified v0.1.12 `openshell-driver-docker` (`OPENSHELL_INTEGRATION_DRIVER_TAG`). The v0.1.13
  gateway-to-driver protocol only adds fields (`DriverRuntimeTermination`, a TLS reload interval) and drops the
  experimental `ComputeDriverAppEndpoints` service, which no test here uses.
- OTLP endpoint validation and TLS reload, Kubernetes node supervisors, `empty_dir` workspaces, OOM restarts, Helm
  rollout defaults, cosign signatures, OCSF labels and `process.user`, supervisor and database metrics, trusted DNS
  servers, Windows named-pipe drivers, proxy JSON-RPC/MCP/GraphQL hardening, and endpoint overlap checks are gateway,
  supervisor, and deployment changes. No other SDK-facing change.

## Upstream changes in v0.1.12

Reviewed on 2026-12-09 against the ai-openshell/OpenShell v0.1.12 release. OpenShell.Net 0.1.11 was not published;
0.1.12 is the first release with the v0.1.11 additions below.

- Secret endpoint updates (upstream PR 6277): the operator-only `SetSecretRefreshUse` RPC replaces a workspace
  secret's `refresh_use.allowed_endpoints` without reading or rewriting the value. It needs the secret's id and
  resource version (a changed or recreated secret fails with `FailedPrecondition`, so `Conflict`), accepts an empty
  list to make the secret reveal-only, and is off unless the gateway sets `enable_secret_endpoint_updates`. Curated as
  `ISecretClient.SetAllowedEndpointsAsync`, which takes the secret as last read, as `openshell secret update-endpoints`
  does; the fake models the checks, the 16-endpoint limit, and the setting (`FakeGatewayOptions.SecretEndpointUpdatesEnabled`).
  The Rust SDK has only the raw client.
- Service discovery (upstream PRs 6183 and 4964): supervisors report installed routes and the gateway acknowledges
  them (`ServiceAdvertisementAck`) instead of leasing them, so `DiscoveredServiceRoute.expires_at` is now a refresh
  hint for consumers rather than a serving deadline; the docs here say so. Discovery-only reader identities
  (`OU=discovery` certificates) may read all active workspaces; the curated client stays per workspace, and
  `OpenShellClient.RawServiceDiscovery` takes an all-workspaces selector. Upstream marks discovery experimental and
  asks for gateways, supervisors, and consumers to be upgraded together.
- The Python SDK left the upstream repository (upstream PR 6197) and is published on PyPI only; the parity target is
  unchanged.
- Warm sandbox capacity, gateway service authentication, gateway config drop-ins (`gateway.d/`), Helm resource
  defaults, OCSF process and policy-generation events, `firewall_rule.name` semantics, the CLI `--gw`/`--ws` aliases,
  Git-filtered upload filenames, and middleware retries during rolling restarts are gateway, CLI, and deployment
  changes. `PeerNotifyConfigUpdateRequest.discovery` and `ServiceRouteLease` deprecation are gateway-internal. No other
  SDK-facing change.

## Upstream changes in v0.1.11

Reviewed on 2026-12-01 against the ai-openshell/OpenShell v0.1.11 release. Images stay on `quay.io/ai-openshell`.

- The gateway launches the Docker compute driver as a separate `openshell-driver-docker` binary (upstream PR 5914)
  and does not start without it. The Integration workflow downloads it with the gateway (checked against
  `openshell-checksums-sha256.txt`, falling back to the gateway image) and sets `driver_dir`.

- HTTP/2 service backends (upstream PR 5848): `ExposeServiceRequest.backend_http_version` and
  `ServiceEndpoint.backend_http_version` (`ServiceBackendHttpVersion`). Surfaced as
  `ExposeServiceOptions.BackendHttpVersion` and `ServiceEndpoint.BackendHttpVersion`. HTTP/2 needs the supervisor app
  listener (`FailedPrecondition`, so `Conflict`, without it), and the gateway does not route HTTP/2 services, so they
  have no gateway URL; the fake models both. Service exposures at sandbox create stay HTTP/1.1.
- Direct SSH (upstream PR 5944): a `GetSandbox` reply with `x-openshell-direct-ssh: 1` lets the caller open SSH with
  `TcpForwardInit.direct_ssh_sandbox_id` and no session token. `TunnelAsync` does so; a denied direct connection is
  not retried with a token, and a malformed capability header fails with `InvalidConfig`, as in the CLI. Older
  gateways keep the token flow. `CreateSessionAsync` still returns a token for callers that run their own relay.
- Retrying sandbox creates (upstream PR 5745): the Rust SDK adds opt-in `create_sandbox_with_retry` and
  `create_sandbox_from_template_with_retry`. Ported as `CreateSandboxOptions.Retry` with the same policy (only
  `MUTATION_LOCK_TIMEOUT`, at most five attempts, seeded jitter, `AlreadyExists` cleanup waits, no request id), and
  `OpenShellException.IsMutationLockTimeout` for the Rust SDK's `mutation_lock_timeout()`.
- Literal carets in token endpoints (upstream PR 5945): the gateway refuses credential token endpoints, and the Rust
  SDK refuses OIDC issuer and token endpoints, whose path keeps a literal `^`. The OIDC client here refuses them too.
- SSH host key verification, tokens out of SSH process arguments, the Helm and supervisor image changes, and
  `sandbox create` retries are CLI and deployment changes. `SandboxServiceRoute.backend_http_version` is a supervisor
  field. No SDK-facing change.
- The `@nvidia/openshell-sdk` re-export stub is gone from the upstream repository; the TypeScript SDK is
  `@ai-openshell/sdk`.

## Upstream changes in v0.1.10

Reviewed on 2026-11-30 against the ai-openshell/OpenShell v0.1.10 release (100 commits after v0.1.9):

- Container images moved to `quay.io/ai-openshell` (upstream PRs 5822, 5824, 5825); v0.1.10 is not published to
  `ghcr.io/nvidia/openshell`. The Integration workflow pulls the gateway, supervisor, and sandbox images from Quay.
- Workspace secrets (upstream PR 5699): `CreateSecret`, `GetSecret`, `ListSecrets`, `UpdateSecret`, `DeleteSecret`,
  the operator-only `RevealSecret`, `InlineProviderRefreshSecrets`, and `material_secrets` on refresh configure and
  status. The Rust SDK has only the raw client; here they are curated as `IOpenShellClient.Secrets`,
  `RefreshConfig.MaterialSecrets`, `RefreshStatus.MaterialSecrets`, and `IProviderRefreshClient.InlineSecretsAsync`
  (#107). The Integration workflow's gateway enables them (`enable_workspace_secrets = true`).
- Application origins (upstream PR 4956): `SandboxResponse` adds `application_service_urls` and
  `gateway_service_urls`, and `ServiceEndpointResponse` adds `application_url` and `gateway_url`; `url` becomes the
  preferred of the two. Surfaced on `Sandbox` and `ServiceEndpoint`, as the Rust SDK does.
- GitHub App installation token refresh (upstream PR 3676): `RefreshStrategy.GitHubAppInstallation`.
- `GetSandboxProviderAccessToken` (upstream PR 4732, SPIFFE broker) is a supervisor-only RPC: excluded with the
  other sandbox-internal RPCs.
- Cedar policy fields on `SandboxPolicy` (`cedar_policy`, `provider_credential_rules`, `endpoint_settings`; upstream
  PRs 5005, 5006) are only in experimental upstream builds. The policy surface uses the generated wire types, so they
  are available without a curated change.
- The `audit` authorization method option, `supported_capabilities` on supervisor messages, and
  `SandboxServiceRoute.application_hostname` are gateway and supervisor fields; no SDK-facing change.
- The TypeScript SDK moved to `ai-openshell/sdk-typescript` (`@ai-openshell/sdk`).

## Upstream changes in v0.1.9

Reviewed on 2026-11-20 against the ai-openshell/OpenShell v0.1.9 release (51 commits after v0.1.8; the repository
moved from `NVIDIA/OpenShell`, which redirects, while the container images stay at `ghcr.io/nvidia/openshell`):

- New `openshell.v1.ServiceDiscovery` service (upstream PR 4941): `GetServiceRouteSnapshot` and the bounded
  `WatchServiceRoutes` stream of full replacement snapshots. The Rust SDK adds only the raw client
  (`raw_service_discovery`); here it is curated as `IOpenShellClient.ServiceDiscovery` and reachable raw as
  `OpenShellClient.RawServiceDiscovery` (#97). It is the only proto change; `sandbox.proto`, `datamodel.proto`,
  `options.proto`, and the conformance fixtures are unchanged.
- CLI `sandbox create --timeout` (upstream PR 5545) bounds how long the CLI waits for provisioning. The SDK's
  `WaitReadyAsync` already takes one (`WaitOptions.Timeout`).
- Inspected HTTP responses carry `X-OpenShell-Request-ID` (upstream PR 5214). It is set by the sandbox proxy on
  traffic inside the sandbox, not on gateway responses, so the SDK has nothing to read.
- Gateway, supervisor, Helm, and OCSF audit changes (write-method denials report Create, Update, or Delete; private
  IP literals no longer match wildcard policy endpoints) need no SDK change.
- The Go SDK moved to `github.com/ai-openshell/sdk-go`.

## Upstream changes in v0.1.8

Reviewed on 2026-11-11 against the NVIDIA/OpenShell v0.1.8 release (80 commits after v0.1.7):

- CLI-compatible `oidc_token.json` (upstream PR 4830) and the system `active_gateway` fallback (upstream PR 4917):
  implemented here (#10, #11). The shared `oidc-token-bundle.json` fixture is part of v0.1.8.
- Go SDK: Listen tunnels are set up in parallel (upstream PR 4995). The .NET forwarder already opens each
  accepted connection independently.
- Go SDK: `RefreshableToken` no longer serves an expired cached token after a failed refresh. The .NET
  `RefreshableToken` already surfaces the refresh error.
- CLI renewal of client-credentials OIDC tokens (upstream PR 4389): `oidc_token.json` gains an optional
  `client_credentials` marker, read and preserved here, and `GatewayClient` renews a marked token by repeating the
  grant (#90).
- CLI forwarding of `TRACEPARENT`/`TRACESTATE` from the environment to the gateway (upstream PR 2931):
  implemented as the opt-in `TraceContextFromEnvironment` (#92).
- TypeScript SDK: forward tokens are revoked on close (upstream PR 5079). The .NET forwarder uses `ForwardTcp`
  and creates no SSH session tokens.
- Proto changes (`ServiceRouteLease`, `SupervisorServiceAdvertisement`, `supports_service_advertisements`) are
  supervisor-session messages; no SDK-facing change.

## Known differences from the other SDKs

- Policy types in `SandboxSpec` and the policy client are the generated wire types, as in TypeScript. There is
  no policy builder because neither Go nor TypeScript has one.
- `ExecPythonAsync` sends script source (`python -c`), not a pickled callable, because .NET code cannot be pickled.
- File transfer uses tar over exec, so the sandbox image needs `tar` and `sh`. Go's file transfer is a stub, so
  there is nothing to compare against.
- `TunnelAsync` has no `port` argument; the relay ignores it.
- For `cloudflare_jwt` gateways the edge token is sent as a bearer token and as the Access header and cookie,
  which is the union of what Go, Rust, and TypeScript send. `mtls` gateways load certificates from the `mtls/`
  directory, where Go rejects them.
- Go's added, modified, and deleted watch event types are not modelled; `Sandbox.Phase` carries that state.
- Streaming calls are not retried by the retry policy; `WatchAsync` reconnects on its own.
- The fake auto-creates unknown workspaces by default (`AutoCreateWorkspaces`), lets a global setting override a
  sandbox value, fails deleting a provider that a sandbox uses with `Conflict`, returns redacted provider credentials
  from listings, and records `ListenAsync` listeners without opening a socket.

## Out of scope

- `netstandard2.0`: needs polyfills and a different transport, and gRPC over HTTP/2 on .NET Framework is limited.
  Revisit if there is a concrete consumer.
- A .NET framework for implementing the extension services.

## .NET specifics

- Targets `net8.0` and `net10.0`; the tests also run on `net11.0`, loading the `net10.0` build. A newer target
  is added only when the code needs its APIs. Building needs the .NET 11 SDK for C# 15. The lists live in
  `OpenShellSdkTargetFrameworks` and `OpenShellTestTargetFrameworks` in `Directory.Build.props`.
- Async only, with `CancellationToken` everywhere and `IAsyncEnumerable<T>` for streams and pages.
- Records and `required` or `init` members for domain types; the generated protobuf types stay reachable
  through `Raw`.
- Proto bindings are generated at build time from the repository `proto/` directory and are never committed, so
  there is no proto-check step.
