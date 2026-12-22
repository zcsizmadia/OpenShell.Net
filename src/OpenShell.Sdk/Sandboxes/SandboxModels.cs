// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using Openshell.Sandbox.V1;

namespace OpenShell;

/// <summary>Lifecycle phase of a sandbox. Values match the wire enum.</summary>
public enum SandboxPhase
{
    /// <summary>Not reported.</summary>
    Unspecified = 0,
    /// <summary>Resources are being created.</summary>
    Provisioning = 1,
    /// <summary>Running and usable.</summary>
    Ready = 2,
    /// <summary>Failed.</summary>
    Error = 3,
    /// <summary>Being deleted.</summary>
    Deleting = 4,
    /// <summary>The gateway cannot determine the phase.</summary>
    Unknown = 5,
    /// <summary>Being stopped.</summary>
    Stopping = 6,
    /// <summary>Stopped; can be started again.</summary>
    Stopped = 7,
    /// <summary>Being started.</summary>
    Starting = 8,
    /// <summary>The main process finished and will not restart.</summary>
    Completed = 9,
    /// <summary>Suspension was requested; the compute driver has not confirmed it yet.</summary>
    Suspending = 11,
    /// <summary>Frozen with its memory retained. Resuming restores it; starting discards the retained state.</summary>
    Suspended = 12,
}

/// <summary>Restart behaviour for the sandbox main process.</summary>
public enum SandboxRestartPolicy
{
    /// <summary>Gateway default.</summary>
    Unspecified = 0,
    /// <summary>Never restart.</summary>
    Never = 1,
    /// <summary>Restart after a failure.</summary>
    OnFailure = 2,
    /// <summary>Always restart.</summary>
    Always = 3,
}

/// <summary>How the gateway treats the Authorization header toward an exposed service.</summary>
public enum ServiceAuthorizationMode
{
    /// <summary>Gateway default (strip).</summary>
    Unspecified = 0,
    /// <summary>Remove Authorization before forwarding.</summary>
    Strip = 1,
    /// <summary>Forward one valid bearer Authorization header unchanged.</summary>
    BearerPassthrough = 2,
}

/// <summary>HTTP version the supervisor uses on the loopback hop to an exposed service (v0.1.11).</summary>
public enum ServiceBackendHttpVersion
{
    /// <summary>Gateway default (HTTP/1.1).</summary>
    Unspecified = 0,
    /// <summary>Cleartext HTTP/1.1.</summary>
    Http1 = 1,
    /// <summary>
    /// Cleartext HTTP/2 with prior knowledge, for example a native gRPC service. Served only through the supervisor
    /// application listener, so such a service has no gateway-routed URL.
    /// </summary>
    Http2 = 2,
}

/// <summary>Result of a delete request.</summary>
public enum DeletionOutcome
{
    /// <summary>Not reported; does not establish completion.</summary>
    Unspecified = 0,
    /// <summary>Deleted.</summary>
    Completed = 1,
    /// <summary>Cleanup is pending.</summary>
    Accepted = 2,
    /// <summary>The target did not exist and <c>AllowMissing</c> was set.</summary>
    AlreadyAbsent = 3,
}

/// <summary>Typed result of a delete. A boolean would hide the pending-cleanup case.</summary>
/// <param name="Outcome">What the gateway reported about the deletion.</param>
/// <param name="ResourceId">The id of the deleted resource, when reported; for a sandbox, pass it as <see cref="WaitOptions.ExpectedSandboxId"/>.</param>
public sealed record DeletionResult(DeletionOutcome Outcome, string? ResourceId = null)
{
    /// <summary>True when the gateway confirmed the resource is gone.</summary>
    public bool IsComplete => Outcome is DeletionOutcome.Completed or DeletionOutcome.AlreadyAbsent;
}

/// <summary>Registers a loopback HTTP service during sandbox creation.</summary>
/// <param name="Name">The service name.</param>
/// <param name="TargetPort">The loopback port inside the sandbox.</param>
/// <param name="AuthorizationMode">How the gateway treats the Authorization header toward the service.</param>
public sealed record ServiceExposure(string Name, uint TargetPort, ServiceAuthorizationMode AuthorizationMode = ServiceAuthorizationMode.Unspecified);

/// <summary>One status condition of a sandbox.</summary>
/// <param name="Type">The condition type, for example <c>Ready</c>.</param>
/// <param name="Status">The condition status, for example <c>True</c>.</param>
/// <param name="Reason">A short machine-readable reason.</param>
/// <param name="Message">A human-readable message.</param>
/// <param name="TransitionTime">When the condition last changed, when reported.</param>
public sealed record SandboxCondition(string Type, string Status, string Reason, string Message, DateTimeOffset? TransitionTime);

/// <summary>Per-sandbox workload template fields.</summary>
public sealed record SandboxTemplateSpec
{
    /// <summary>Container image.</summary>
    public string? Image { get; init; }

    /// <summary>Runtime class (for example <c>gvisor</c>).</summary>
    public string? RuntimeClassName { get; init; }

    /// <summary>Labels applied to the workload.</summary>
    public IReadOnlyDictionary<string, string>? Labels { get; init; }

    /// <summary>Annotations applied to the workload.</summary>
    public IReadOnlyDictionary<string, string>? Annotations { get; init; }

    /// <summary>Environment for the workload.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>Enable user namespace isolation.</summary>
    public bool? UserNamespaces { get; init; }

    /// <summary>Resource requests and limits as JSON, merged into the workload.</summary>
    public string? ResourcesJson { get; init; }

    /// <summary>Compute-driver-specific configuration as JSON.</summary>
    public string? DriverConfigJson { get; init; }
}

/// <summary>Desired state of a sandbox.</summary>
public sealed record SandboxSpec
{
    /// <summary>Shorthand for <see cref="Template"/>.<see cref="SandboxTemplateSpec.Image"/>.</summary>
    public string? Image { get; init; }

    /// <summary>Full workload template.</summary>
    public SandboxTemplateSpec? Template { get; init; }

    /// <summary>Main-process command; empty uses the image default.</summary>
    public IReadOnlyList<string>? Command { get; init; }

    /// <summary>Sandbox-wide environment.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>Attached provider names.</summary>
    public IReadOnlyList<string>? Providers { get; init; }

    /// <summary>Log level for the sandbox supervisor.</summary>
    public string? LogLevel { get; init; }

    /// <summary>Allocate a TTY for the main process.</summary>
    public bool Tty { get; init; }

    /// <summary>Restart behaviour.</summary>
    public SandboxRestartPolicy RestartPolicy { get; init; }

    /// <summary>
    /// Create-time safety boundary (filesystem, landlock, process and initial network policy).
    /// This is the generated wire type (<c>Openshell.Sandbox.V1.SandboxPolicy</c>); build it directly, as the SDK has no policy builder.
    /// </summary>
    public SandboxPolicy? Policy { get; init; }

    /// <summary>Services to expose at creation.</summary>
    public IReadOnlyList<ServiceExposure>? ServiceExposures { get; init; }

    /// <summary>Adjusts the assembled wire spec for fields the curated shape does not surface.</summary>
    public Action<Openshell.V1.SandboxSpec>? RawSpec { get; init; }
}

/// <summary>The parent of a child sandbox (v0.1.14). Experimental upstream: child sandboxes may change or be removed.</summary>
/// <param name="Name">The parent's name, for display.</param>
/// <param name="Id">The parent's immutable id. Names can be reused after a delete, so compare ids.</param>
public sealed record SandboxParent(string Name, string Id);

/// <summary>A sandbox as reported by the gateway.</summary>
public sealed record Sandbox
{
    /// <summary>Immutable identifier.</summary>
    public required string Id { get; init; }

    /// <summary>Canonical name within the workspace.</summary>
    public required string Name { get; init; }

    /// <summary>Owning workspace.</summary>
    public required string Workspace { get; init; }

    /// <summary>Current phase.</summary>
    public SandboxPhase Phase { get; init; }

    /// <summary>User labels.</summary>
    public IReadOnlyDictionary<string, string> Labels { get; init; } = EmptyMap;

    /// <summary>User annotations.</summary>
    public IReadOnlyDictionary<string, string> Annotations { get; init; } = EmptyMap;

    /// <summary>Optimistic-concurrency version.</summary>
    public ulong ResourceVersion { get; init; }

    /// <summary>Creation time.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>Deletion time, when deletion is in progress.</summary>
    public DateTimeOffset? DeletedAt { get; init; }

    /// <summary>
    /// Exposed service URLs by service name; the unnamed service uses the empty key. From v0.1.10 each is the
    /// application URL when the gateway has an application origin configured, otherwise the gateway-routed URL.
    /// </summary>
    public IReadOnlyDictionary<string, string> ServiceUrls { get; init; } = EmptyMap;

    /// <summary>
    /// Configured public application addresses by service name (v0.1.10), returned by sandbox creation. They do not
    /// establish that a service is installed or healthy. Empty when the gateway has no application origin.
    /// </summary>
    public IReadOnlyDictionary<string, string> ApplicationServiceUrls { get; init; } = EmptyMap;

    /// <summary>Gateway-routed service addresses by service name (v0.1.10), returned by sandbox creation.</summary>
    public IReadOnlyDictionary<string, string> GatewayServiceUrls { get; init; } = EmptyMap;

    /// <summary>Status conditions.</summary>
    public IReadOnlyList<SandboxCondition> Conditions { get; init; } = [];

    /// <summary>Exit code of the main process once it finished.</summary>
    public int? ExitCode { get; init; }

    /// <summary>Currently active policy version.</summary>
    public uint CurrentPolicyVersion { get; init; }

    /// <summary>Number of main-process restarts.</summary>
    public uint RestartCount { get; init; }

    /// <summary>SSH host key fingerprint, when known.</summary>
    public string? HostKeyFingerprint { get; init; }

    /// <summary>Image from the desired spec, when set.</summary>
    public string? Image { get; init; }

    /// <summary>What the supervisor last observed for each declared endpoint.</summary>
    public IReadOnlyList<EndpointStatus> EndpointStatuses { get; init; } = [];

    /// <summary>The latest gateway-managed token grant that failed in this sandbox; null when there is none.</summary>
    public TokenGrantFailureObservation? LastTokenGrantFailure { get; init; }

    /// <summary>
    /// The parent this sandbox was created under (v0.1.14); null for a sandbox without one. It never changes, and stays
    /// set when the parent no longer exists. Experimental upstream.
    /// </summary>
    public SandboxParent? Parent { get; init; }

    internal static IReadOnlyDictionary<string, string> EmptyMap { get; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>());
}

/// <summary>Options for <see cref="ISandboxClient.CreateAsync"/>.</summary>
public sealed record CreateSandboxOptions
{
    /// <summary>Labels to attach.</summary>
    public IReadOnlyDictionary<string, string>? Labels { get; init; }

    /// <summary>Annotations to attach.</summary>
    public IReadOnlyDictionary<string, string>? Annotations { get; init; }

    /// <summary>Wait for the main process to attach before returning.</summary>
    public bool AwaitMainProcessAttachment { get; init; }

    /// <summary>Idempotency key; a retry with the same key returns the original result.</summary>
    public string? RequestId { get; init; }

    /// <summary>
    /// Opt in to retrying the create while the gateway's mutation lock is busy, and to waiting out a same-name sandbox
    /// that is still being deleted (v0.1.11). Null (the default) never retries. Cannot be combined with
    /// <see cref="RequestId"/>. See <see cref="CreateRetryOptions"/> for the policy.
    /// </summary>
    public CreateRetryOptions? Retry { get; init; }

    /// <summary>
    /// Name of a sandbox in the same workspace to create this one under, as its child (v0.1.14). The child uses its
    /// parent's policy, so <see cref="SandboxSpec.Policy"/> must be null, and all of its parent's providers or the
    /// subset named in <see cref="SandboxSpec.Providers"/>. A child cannot have children. Experimental upstream, and off
    /// unless the gateway sets <c>experimental_enable_child_sandboxes</c> (<see cref="OpenShellErrorKind.Conflict"/>).
    /// </summary>
    /// <remarks>
    /// A gateway before v0.1.14 ignores the parent and would create an independent sandbox without the parent's policy.
    /// The create therefore first sends a one-item list of the parent's children, and fails with
    /// <see cref="OpenShellErrorKind.Unimplemented"/> without creating anything when the gateway does not know parents.
    /// </remarks>
    public string? Parent { get; init; }
}

/// <summary>Options for deleting a resource.</summary>
public sealed record DeleteOptions
{
    /// <summary>Succeed with <see cref="DeletionOutcome.AlreadyAbsent"/> when the target is missing.</summary>
    public bool AllowMissing { get; init; }

    /// <summary>Idempotency key.</summary>
    public string? RequestId { get; init; }
}

/// <summary>
/// A change to a stopped sandbox's configuration, for <see cref="ISandboxClient.UpdateAsync"/>. A null property is left
/// unchanged; a non-null one replaces the current value, and an empty collection is meaningful.
/// </summary>
public sealed record SandboxUpdate
{
    /// <summary>A new OCI image reference. Must not be empty.</summary>
    public string? Image { get; init; }

    /// <summary>The new command (argv). An empty list runs the image's default shell.</summary>
    public IReadOnlyList<string>? Command { get; init; }

    /// <summary>The new sandbox-level environment overrides. An empty map clears them; template defaults remain.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>The new user labels. Gateway-owned labels are preserved; system keys are rejected.</summary>
    public IReadOnlyDictionary<string, string>? Labels { get; init; }

    /// <summary>The new user annotations. Gateway-owned annotations are preserved; system keys are rejected.</summary>
    public IReadOnlyDictionary<string, string>? Annotations { get; init; }

    internal bool IsEmpty => Image is null && Command is null && Environment is null && Labels is null && Annotations is null;
}

/// <summary>Options for <see cref="ISandboxClient.UpdateAsync"/> and <see cref="ISandboxClient.ResumePendingUpdateAsync"/>.</summary>
public sealed record UpdateSandboxOptions
{
    /// <summary>
    /// Idempotency key (a UUID). Retrying with the same key after an unknown outcome returns the original result;
    /// reusing it after an error reports <c>REQUEST_OUTCOME_UNCERTAIN</c>, and with a different payload
    /// <c>REQUEST_ID_PAYLOAD_MISMATCH</c>.
    /// </summary>
    public string? RequestId { get; init; }
}

/// <summary>Options for <see cref="ISandboxClient.ResumeAsync"/>.</summary>
public sealed record ResumeSandboxOptions
{
    /// <summary>
    /// When the isolation backend cannot restore the retained memory state, boot the workload cleanly instead of
    /// failing the resume. The default fails, so the retained state is never discarded silently.
    /// </summary>
    public bool RestartIfRestoreFails { get; init; }
}

/// <summary>Options for the polling waits.</summary>
public sealed record WaitOptions
{
    /// <summary>Overall timeout; defaults to two minutes.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>First poll delay; doubles up to <see cref="MaxPollInterval"/>.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Upper bound for the poll delay.</summary>
    public TimeSpan MaxPollInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>For delete waits: finish once the name resolves to a different sandbox id.</summary>
    public string? ExpectedSandboxId { get; init; }
}
