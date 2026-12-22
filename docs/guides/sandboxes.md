<!--
SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
SPDX-License-Identifier: Apache-2.0
-->

# Sandboxes

`client.Sandboxes` (<xref:OpenShell.ISandboxClient>) creates and manages sandboxes in the client's workspace. A <xref:OpenShell.Sandbox> is an immutable snapshot: read the current state with `GetAsync`, a wait, or a [watch](exec-and-streaming.md#watch-a-sandbox).

## Lifecycle

<xref:OpenShell.Sandbox.Phase?displayProperty=nameWithType> is a <xref:OpenShell.SandboxPhase>:

| Phase | Meaning | Reached by |
| --- | --- | --- |
| `Provisioning` | Resources are being created. | `CreateAsync` |
| `Ready` | Running and usable. | provisioning, `StartAsync`, `ResumeAsync` |
| `Stopping`, `Stopped` | Being stopped; stopped and can be started again. | `StopAsync` |
| `Starting` | Being started. | `StartAsync`, `ResumeAsync` |
| `Suspending`, `Suspended` | Being frozen; frozen with its memory retained. | `SuspendAsync` |
| `Completed` | The main process finished and will not restart. | the workload |
| `Error` | Failed. | the workload or the driver |
| `Deleting` | Being deleted. | `DeleteAsync` |
| `Unknown`, `Unspecified` | The gateway cannot tell, or did not report. | |

## Create

`CreateAsync` returns as soon as the gateway accepts the sandbox, usually in `Provisioning`. <xref:OpenShell.SandboxSpec> describes the workload (image, command, environment, providers, policy, restart policy, services to expose); <xref:OpenShell.CreateSandboxOptions> adds labels, annotations, and an idempotency key.

[!code-csharp[](../snippets/Sandboxes.cs#Create)]

Pass `null` as the name to let the gateway generate one, and read it from the returned `Sandbox.Name`. `SandboxSpec.Template` (<xref:OpenShell.SandboxTemplateSpec>) sets driver-level details such as the runtime class, resources, and driver configuration; `SandboxSpec.Policy` is the generated `SandboxPolicy` wire type (see [Policy](policy.md)); `SandboxSpec.RawSpec` adjusts the wire request for fields the curated shape does not cover (see [Raw gRPC access](raw-grpc.md)).

From OpenShell v0.1.13, a create that the compute driver refuses for lack of capacity fails with `RESOURCE_EXHAUSTED` instead of `INTERNAL`. The SDK reports it as `Unknown`; check `GrpcStatusCode` for `StatusCode.ResourceExhausted` (see [Errors](errors.md)).

### Retrying creates

A create is never retried by default, because it can fail after the gateway stored the sandbox. From OpenShell v0.1.11, `CreateSandboxOptions.Retry` (<xref:OpenShell.CreateRetryOptions>) opts in to the retry policy of the Rust SDK: a create that loses the gateway's mutation lock (<xref:OpenShell.OpenShellException.IsMutationLockTimeout>) is repeated after the gateway's suggested delay, and a named create that finds the name held by a sandbox that is still being deleted waits for it to go. A live sandbox under the name, or a different sandbox that took it over, still fails with `AlreadyExists`.

[!code-csharp[](../snippets/Sandboxes.cs#CreateWithRetry)]

`Budget` (one minute by default) bounds the waits; a call makes at most five create attempts, and the error it gives up with names how many it made. A retrying create sends no request id, so it cannot be combined with `RequestId`.

## Wait

The wait helpers poll `GetAsync` with backoff until the sandbox reaches a phase, and throw <xref:OpenShell.OpenShellException> with `DeadlineExceeded` when the <xref:OpenShell.WaitOptions> timeout (two minutes by default) runs out.

[!code-csharp[](../snippets/Sandboxes.cs#Wait)]

| Wait | Ends when | Fails at once when |
| --- | --- | --- |
| `WaitReadyAsync` | `Ready` or `Completed` | `Error`, `Stopped`, `Suspending`, or `Suspended` |
| `WaitStoppedAsync` | `Stopped` | `Error`, `Suspending`, or `Suspended` |
| `WaitSuspendedAsync` | `Suspended` | `Error`, or any phase other than `Suspending`, `Unknown`, or `Unspecified` (the suspension did not happen or was undone) |
| `WaitDeletedAsync` | the sandbox is gone, or its id differs from `ExpectedSandboxId` | |

A wait that fails at once throws <xref:OpenShell.OpenShellException> with `Kind` `Conflict` (so `IsConflict` is true), and a message that names the phase, for example `sandbox 'agent-1' stopped before becoming ready`. `WaitSuspendedAsync` keeps polling while the phase is `Suspending`, and also while it is `Unknown` or `Unspecified`, which are treated as gaps in the reported status.

Cancelling a wait through its `CancellationToken` throws `OperationCanceledException`.

## Read and list

[!code-csharp[](../snippets/Sandboxes.cs#GetAndList)]

`List` returns a lazy <xref:OpenShell.Pager`1>; see [Workspaces and pagination](workspaces-and-pagination.md).

## Child sandboxes

From OpenShell v0.1.14 a sandbox can be created under another one in the same workspace, its parent, for example to run a sub-agent. Upstream marks this experimental, so it may change or be removed. It is off unless the gateway sets `[openshell.gateway] experimental_enable_child_sandboxes = true`; otherwise creating or listing by parent fails with `Conflict`.

[!code-csharp[](../snippets/Sandboxes.cs#Children)]

- A child always uses its parent's policy and follows its changes. Leave `SandboxSpec.Policy` null; policy changes on a child fail with `Conflict`.
- A child gets all of its parent's providers, or the subset named in `SandboxSpec.Providers`. Detaching a provider from the parent detaches it from the children.
- Children are one level deep, and the gateway limits how many one parent has.
- A parent with children cannot be deleted (`Conflict`); a child counts until its delete finishes.

`Sandbox.Parent` (<xref:OpenShell.SandboxParent>) names the parent. Compare its `Id`, because a name can be reused after a delete.

A gateway before v0.1.14 ignores the parent, and would create an independent sandbox without the parent's policy. A create with `Parent` therefore first lists one child of the parent, and fails with `Unimplemented`, creating nothing, when the gateway does not know parents. A list by parent fails the same way instead of returning unrelated sandboxes.

## Stop and start

[!code-csharp[](../snippets/Sandboxes.cs#StopStart)]

## Suspend and resume

A ready sandbox can be suspended: it is frozen with its memory retained and resumed later from that state. The compute driver must support it; otherwise both calls fail with `OpenShellErrorKind.Conflict` (`FAILED_PRECONDITION`).

[!code-csharp[](../snippets/Sandboxes.cs#SuspendResume)]

Repeating a suspend while suspending or suspended, or a resume while it is starting, is safe. `ResumeSandboxOptions.RestartIfRestoreFails` boots the workload cleanly when the memory state cannot be restored, instead of failing. `StopAsync` and `StartAsync` also work on a suspended sandbox, but they discard the retained state. `WaitReadyAsync` and `WaitStoppedAsync` fail fast on a suspended sandbox instead of waiting for a phase it will not reach on its own.

## Update a stopped sandbox

The gateway can change a stopped sandbox in place. From OpenShell v0.1.13 sandbox updates are always on; earlier gateways serve them only with `[openshell.gateway] enable_sandbox_updates = true`. Pass the resource version you read (compare-and-swap), and set only what changes: a null property in <xref:OpenShell.SandboxUpdate> is left alone, while an empty collection replaces the value with nothing. The update does not start the sandbox.

[!code-csharp[](../snippets/Sandboxes.cs#Update)]

| Failure | Kind |
| --- | --- |
| The resource version is stale | `Conflict` (`ABORTED`) |
| The sandbox is running, or a gateway before v0.1.13 has the feature off | `Conflict` (`FAILED_PRECONDITION`) |
| Image, command, or environment change on a compute driver that does not support it (only Kubernetes at first) | `Unimplemented` |

Label and annotation changes work on every driver; gateway-owned keys are preserved and system keys are rejected. An empty `Command` runs the image's default shell, and an empty `Environment` clears the sandbox-level overrides (template defaults remain). With `UpdateSandboxOptions.RequestId` the gateway admits a retried update at most once. If an update fails part-way, it stays pending and blocks start and stop; finish it with `ResumePendingUpdateAsync`:

[!code-csharp[](../snippets/Sandboxes.cs#ResumePendingUpdate)]

## Endpoint statuses

`Sandbox.EndpointStatuses` reports what the sandbox supervisor last observed for each declared endpoint: host, ports, path, the latest <xref:OpenShell.EndpointResult>, and when it was reported. When a gateway-managed token grant fails, `EndpointStatus.LastFailure` and `Sandbox.LastTokenGrantFailure` carry the classified cause (<xref:OpenShell.EndpointFailure>): a stable `Code` and `Stage` (lower_snake_case), the `RecoveryAction` to take, the provider and credential key, the upstream HTTP status, and the `x-openshell-request-id` the workload saw, for correlating with gateway logs.

[!code-csharp[](../snippets/Sandboxes.cs#EndpointStatus)]

## Delete

`DeleteAsync` returns a typed <xref:OpenShell.DeletionResult>, not a boolean:

| `Outcome` | Meaning | `IsComplete` |
| --- | --- | --- |
| `Completed` | Deleted. | true |
| `AlreadyAbsent` | It did not exist, and `DeleteOptions.AllowMissing` was set. | true |
| `Accepted` | Cleanup is still pending; wait with `WaitDeletedAsync`. | false |
| `Unspecified` | The gateway did not say; it does not establish completion. | false |

A missing sandbox is a `NotFound` error unless you pass `AllowMissing = true`. The same result type is returned by every delete in the SDK.

[!code-csharp[](../snippets/Sandboxes.cs#Delete)]

## Templates

`client.Templates` (<xref:OpenShell.ISandboxTemplateClient>) stores reusable workload templates (<xref:OpenShell.SandboxWorkloadTemplate>: image, environment, resources, driver configuration, startup service level). `CreateFromTemplateAsync` creates a sandbox from one, and an optional spec overrides its fields.

[!code-csharp[](../snippets/Sandboxes.cs#Templates)]
