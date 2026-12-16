<!--
SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
SPDX-License-Identifier: Apache-2.0
-->

# Networking

Three ways to reach a port inside a sandbox: a TCP forward through the gateway (`client.Tcp`), an SSH relay (`client.Ssh`), and a service the gateway publishes (`client.Services`).

## TCP forwarding

<xref:OpenShell.ITcpClient.ForwardAsync*> opens a duplex <xref:OpenShell.ForwardStream> to a loopback port inside the sandbox. One reader and one writer may be active at the same time; `CompleteWriteAsync` half-closes the stream so the remote side sees end-of-file while the response keeps flowing. Disposing the stream does not wait for a write that is blocked because the remote side is not reading: it cancels the write, which then throws `ObjectDisposedException` (or `OperationCanceledException` when the caller's own token cancelled it).

Forwards, listeners, and SSH tunnels are streaming calls, so `OpenShellClientOptions.DefaultTimeout` does not bound them; end them by disposing them or with a `CancellationToken`. See [Retries and timeouts](retries.md#timeouts).

[!code-csharp[](../snippets/Networking.cs#Forward)]

<xref:OpenShell.ITcpClient.ListenAsync*> binds a local port (0 picks a free one) and forwards each accepted connection to the sandbox port, so ordinary clients such as `HttpClient` or a browser can connect. Dispose the listener to stop accepting and tear down the active connections.

[!code-csharp[](../snippets/Networking.cs#Listen)]

<xref:OpenShell.ListenOptions> sets the bind address (loopback by default), a service id for audit and correlation, and `UseSshTunnel` to carry the connections over SSH relays instead.

## SSH

<xref:OpenShell.ISshClient.TunnelAsync*> opens the raw SSH byte stream to the sandbox, for an SSH client library to drive. From OpenShell v0.1.11, a gateway that advertises direct SSH (the `x-openshell-direct-ssh: 1` header on `GetSandbox`) authorizes the stream as the authenticated caller, bound to the sandbox's id, with no session token. With an older gateway, the tunnel creates a session and revokes it when the stream is disposed.

[!code-csharp[](../snippets/Networking.cs#Ssh)]

For an external SSH client, create a session yourself. <xref:OpenShell.SshSession> carries the gateway host, port and scheme, the host key fingerprint to pin, the expiry, and the token; the token is a credential and `ToString` redacts it. The response is validated before it is returned. Keep the token out of SSH command lines and process arguments, where other local users can read it: hand it to your relay in memory or through a file only you can read.

[!code-csharp[](../snippets/Networking.cs#SshSession)]

## Services

A service publishes a sandbox port through the gateway under a URL. Declare them when you create the sandbox (`SandboxSpec.ServiceExposures`), or expose them later:

[!code-csharp[](../snippets/Networking.cs#Services)]

`ExposeServiceOptions.Domain` publishes the service on its own domain. `AuthorizationMode` decides what happens to the caller's `Authorization` header: `Strip` (the default) removes it before forwarding, and `BearerPassthrough` forwards one valid bearer header unchanged. `Sandbox.ServiceUrls` lists the URLs of a sandbox's services.

From OpenShell v0.1.11, `ExposeServiceOptions.BackendHttpVersion = ServiceBackendHttpVersion.Http2` serves the sandbox port over cleartext HTTP/2, for example a native gRPC server. HTTP/2 services run only through the supervisor app listener: a gateway without it rejects them with `Conflict`, and they have an application URL but no gateway URL. The default is HTTP/1.1, which `ServiceEndpoint.BackendHttpVersion` reports as `Http1`.

From OpenShell v0.1.10 a service can have two addresses. When the gateway has an application origin configured (the supervisor app listener's `base_url`), `ServiceEndpoint.ApplicationUrl` is the public application address, such as `https://workspace--sandbox--web.apps.example.com:8443`; keep its port. `ServiceEndpoint.GatewayUrl` is the gateway-routed alternative, and `Url` is the preferred one: the application URL when configured, otherwise the gateway URL. Sandbox creation returns the same split in `Sandbox.ApplicationServiceUrls` and `Sandbox.GatewayServiceUrls`. A configured address does not mean the service is installed or healthy. Kubernetes Helm deployments of v0.1.10 turn gateway routing off by default (`enable_gateway_service_routing`). <xref:OpenShell.Testing.FakeGatewayOptions.ApplicationBaseUrl?displayProperty=nameWithType> models an application origin in the fake.

### Service route discovery

Ingress proxies and controllers can discover the routes that sandbox supervisors installed for a workspace through `client.ServiceDiscovery` (the `openshell.v1.ServiceDiscovery` service, new in OpenShell v0.1.9). `GetSnapshotAsync` reads them once; `WatchAsync` streams a full replacement snapshot first and again whenever the view changes:

[!code-csharp[](../snippets/Networking.cs#ServiceDiscovery)]

The gateway ends each watch after a bounded lifetime (one minute); `WatchAsync` reopens it, skips a snapshot whose `Revision` it already returned, and reconnects with backoff when the gateway is unavailable. Set `ServiceRouteWatchOptions.Reconnect` to `false` to end at the gateway's bound instead. A route proves installation, not application health. An error is never an empty snapshot, so while the watch fails, decide how long to keep serving cached routes. Up to v0.1.11, `ExpiresAt` was the installation lease deadline; from v0.1.12 the gateway acknowledges route reports instead of leasing them, and `ExpiresAt` is only a hint for when to refresh.

The gateway serves discovery only when its supervisor app listener is enabled and otherwise fails with `Conflict` (`FailedPrecondition`). The caller needs the workspace `user` role, and each `InWorkspace` view watches one workspace. From v0.1.12 a discovery-only reader identity (an `OU=discovery` client certificate with a grant under `[openshell.gateway.auth.discovery]`) can also read all active workspaces at once; use `OpenShellClient.RawServiceDiscovery` with an all-workspaces selector for that. Upstream marks discovery experimental in v0.1.12 and asks for gateways, supervisors, and discovery consumers to be upgraded together. From v0.1.13, supervisors register application endpoints only in the shared-supervisor topology (`supervisor_topology = "gateway"`, or `node` on Kubernetes); a gateway that uses dedicated per-sandbox supervisors publishes no routes.

## Multi-replica gateways

Forwards and SSH tunnels are routed to the replica that holds the sandbox's supervisor session. See [Multi-replica gateways](multi-replica.md).
