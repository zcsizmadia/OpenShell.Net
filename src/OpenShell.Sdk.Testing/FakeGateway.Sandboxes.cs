// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

namespace OpenShell.Testing;

public sealed partial class FakeGateway
{
    private const int MaxRecordsPerSandbox = 5000;

    /// <summary>
    /// Sets a sandbox phase directly and cancels any scheduled transition, so tests can reach states such as
    /// <see cref="SandboxPhase.Error"/> without waiting. Watchers see the change.
    /// </summary>
    /// <param name="sandbox">The sandbox name.</param>
    /// <param name="phase">The phase to pin.</param>
    /// <param name="workspace">The workspace; defaults to the gateway default workspace.</param>
    /// <param name="exitCode">The main-process exit code to report, when relevant.</param>
    public void SetPhase(string sandbox, SandboxPhase phase, string? workspace = null, int? exitCode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandbox);
        lock (Sync)
        {
            var entry = FindSandbox(workspace ?? Options.DefaultWorkspace, sandbox);
            entry.Phase = phase;
            entry.NextPhase = null;
            entry.NextAt = null;
            entry.RemoveOnTransition = false;
            entry.ExitCode = exitCode;
            Touch(entry);
        }
    }

    /// <summary>
    /// Leaves a configuration update pending on a sandbox, as an update interrupted after the gateway admitted it does.
    /// Start and stop then fail until <see cref="ISandboxClient.ResumePendingUpdateAsync"/> applies it.
    /// </summary>
    /// <param name="sandbox">The sandbox name.</param>
    /// <param name="update">The admitted change.</param>
    /// <param name="workspace">The workspace; defaults to the gateway default workspace.</param>
    public void SetPendingUpdate(string sandbox, SandboxUpdate update, string? workspace = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandbox);
        ArgumentNullException.ThrowIfNull(update);
        lock (Sync)
        {
            var entry = FindSandbox(workspace ?? Options.DefaultWorkspace, sandbox);
            entry.PendingUpdate = update;
            Touch(entry);
        }
    }

    /// <summary>
    /// Reports what the sandbox supervisor observed for its endpoints, as a real supervisor does through the gateway.
    /// Reads return the values on <see cref="Sandbox.EndpointStatuses"/> and <see cref="Sandbox.LastTokenGrantFailure"/>,
    /// and watchers see the change.
    /// </summary>
    /// <param name="sandbox">The sandbox name.</param>
    /// <param name="endpointStatuses">The endpoint statuses; replaces the previous ones.</param>
    /// <param name="lastTokenGrantFailure">The latest token-grant failure, or null for none.</param>
    /// <param name="workspace">The workspace; defaults to the gateway default workspace.</param>
    public void ReportEndpointStatuses(
        string sandbox,
        IReadOnlyList<EndpointStatus> endpointStatuses,
        TokenGrantFailureObservation? lastTokenGrantFailure = null,
        string? workspace = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandbox);
        ArgumentNullException.ThrowIfNull(endpointStatuses);
        lock (Sync)
        {
            var entry = FindSandbox(workspace ?? Options.DefaultWorkspace, sandbox);

            // Records are immutable except for the port list, so copying the list keeps later caller edits out.
            entry.EndpointStatuses = [.. endpointStatuses.Select(s => s with { Ports = [.. s.Ports] })];
            entry.LastTokenGrantFailure = lastTokenGrantFailure;
            Touch(entry);
        }
    }

    /// <summary>Adds a log line to a sandbox. It reaches watchers and <see cref="ISandboxWatchClient.GetLogsAsync"/>. Returns its cursor.</summary>
    public string EmitLog(string sandbox, string message, string level = "INFO", string source = "sandbox", string? workspace = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandbox);
        ArgumentNullException.ThrowIfNull(message);
        lock (Sync)
        {
            var entry = FindSandbox(workspace ?? Options.DefaultWorkspace, sandbox);
            var line = new LogLine(entry.Id, Time.GetUtcNow(), level, "fake", message, source, new Dictionary<string, string>()) { Provenance = LogProvenance.Live };
            return AddRecord(entry, WatchKind.Log, log: line).Cursor;
        }
    }

    /// <summary>Adds a platform event to a sandbox watch stream. Returns its cursor.</summary>
    public string EmitEvent(string sandbox, string reason, string message, string type = "Normal", string source = "fake", string? workspace = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandbox);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(message);
        lock (Sync)
        {
            var entry = FindSandbox(workspace ?? Options.DefaultWorkspace, sandbox);
            var ev = new PlatformEvent(Time.GetUtcNow(), source, type, reason, message, new Dictionary<string, string>()) { Provenance = LogProvenance.Live };
            return AddRecord(entry, WatchKind.Event, platformEvent: ev).Cursor;
        }
    }

    internal SandboxEntry FindSandbox(string workspace, string name) =>
        Sandboxes.TryGetValue(new Key(workspace, name), out var entry) ? entry : throw NotFound("sandbox", name);

    /// <summary>The children of a sandbox, matched by the parent's id because names can be reused.</summary>
    internal SandboxEntry[] ChildrenOf(SandboxEntry parent) => [.. Sandboxes.Values.Where(e => e.Parent?.Id == parent.Id)];

    internal SandboxEntry FindParent(string workspace, string name)
    {
        if (!Options.ChildSandboxesEnabled)
        {
            throw Conflict("child sandboxes are disabled on this gateway");
        }

        return Sandboxes.TryGetValue(new Key(workspace, name), out var entry) ? entry : throw NotFound("parent sandbox", name);
    }

    /// <summary>A child always uses its parent's policy, so callers cannot change it.</summary>
    internal static void RejectChildPolicyWrite(SandboxEntry entry)
    {
        if (entry.Parent is not null)
        {
            throw Conflict("child sandboxes use their parent's policy; change the parent's policy instead");
        }
    }

    internal static bool IsTerminal(SandboxPhase phase) => phase is SandboxPhase.Error or SandboxPhase.Completed;

    internal Sandbox Project(SandboxEntry e)
    {
        var urls = new Dictionary<string, string>();
        var applicationUrls = new Dictionary<string, string>();
        var gatewayUrls = new Dictionary<string, string>();
        foreach (var service in Services.Values)
        {
            if (service.Workspace == e.Workspace && service.Sandbox == e.Name)
            {
                var application = ApplicationUrl(service);
                var routed = GatewayUrl(service);
                if ((application ?? routed) is { } preferred)
                {
                    urls[service.Name] = preferred;
                }

                if (routed is not null)
                {
                    gatewayUrls[service.Name] = routed;
                }

                if (application is not null)
                {
                    applicationUrls[service.Name] = application;
                }
            }
        }

        var ready = e.Phase == SandboxPhase.Ready;
        return new Sandbox
        {
            Id = e.Id,
            Name = e.Name,
            Workspace = e.Workspace,
            Phase = e.Phase,
            Labels = new Dictionary<string, string>(e.Labels),
            Annotations = new Dictionary<string, string>(e.Annotations),
            ResourceVersion = e.ResourceVersion,
            CreatedAt = e.CreatedAt,
            DeletedAt = e.DeletedAt,
            ServiceUrls = urls,
            ApplicationServiceUrls = applicationUrls,
            GatewayServiceUrls = gatewayUrls,
            Conditions = [new SandboxCondition("Ready", ready ? "True" : "False", e.Phase.ToString(), "", e.CreatedAt)],
            ExitCode = e.ExitCode,
            CurrentPolicyVersion = e.PolicyVersion,
            RestartCount = (uint)e.RestartCount,
            Image = e.Spec.Template?.Image ?? e.Spec.Image,
            EndpointStatuses = e.EndpointStatuses,
            LastTokenGrantFailure = e.LastTokenGrantFailure,
            Parent = e.Parent,
        };
    }

    internal static string ServiceUrl(ServiceEntry service)
    {
        var suffix = service.Name.Length > 0 ? "/" + service.Name : "";
        return service.Domain
            ? $"https://{(service.Name.Length > 0 ? service.Name + "." : "")}{service.Sandbox}.fake.example.com"
            : $"https://fake.gateway.local/services/{service.Workspace}/{service.Sandbox}{suffix}";
    }

    /// <summary>The application URL of a domain service under <see cref="FakeGatewayOptions.ApplicationBaseUrl"/>, or null.</summary>
    internal string? ApplicationUrl(ServiceEntry service)
    {
        if (Options.ApplicationBaseUrl is not { } origin || !service.Domain)
        {
            return null;
        }

        var label = $"{service.Workspace}--{service.Sandbox}{(service.Name.Length > 0 ? "--" + service.Name : "")}";
        var port = origin.IsDefaultPort ? "" : ":" + origin.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"{origin.Scheme}://{label}.{origin.Host}{port}";
    }

    /// <summary>Marks a mutation: bumps the resource version and notifies watchers with a fresh snapshot.</summary>
    internal void Touch(SandboxEntry entry)
    {
        entry.ResourceVersion = NextVersion();
        AddRecord(entry, WatchKind.Status, Project(entry));
    }

    internal WatchRecord AddRecord(
        SandboxEntry entry,
        WatchKind kind,
        Sandbox? sandbox = null,
        LogLine? log = null,
        PlatformEvent? platformEvent = null,
        DraftPolicyUpdate? draft = null)
    {
        var record = new WatchRecord
        {
            Sequence = ++entry.Sequence,
            Kind = kind,
            Sandbox = sandbox,
            Log = log,
            Event = platformEvent,
            Draft = draft,
            Time = Time.GetUtcNow(),
        };
        entry.Records.Add(record);
        if (entry.Records.Count > MaxRecordsPerSandbox)
        {
            entry.Records.RemoveAt(0);
        }

        Signal();
        return record;
    }

    /// <summary>Starts a timed transition. Reads settle it lazily; the timer wakes blocked watchers.</summary>
    internal void BeginTransition(SandboxEntry entry, SandboxPhase next, TimeSpan delay, bool remove = false)
    {
        entry.NextPhase = next;
        entry.NextAt = Time.GetUtcNow() + delay;
        entry.RemoveOnTransition = remove;
        Schedule(delay);
    }

    /// <summary>Applies every timed transition that has come due.</summary>
    internal void SettleLocked()
    {
        var now = Time.GetUtcNow();
        foreach (var entry in Sandboxes.Values.Where(e => e.NextAt is { } due && due <= now).ToArray())
        {
            entry.NextAt = null;
            if (entry.RemoveOnTransition)
            {
                RemoveSandboxLocked(entry);
                continue;
            }

            entry.Phase = entry.NextPhase!.Value;
            entry.NextPhase = null;
            Touch(entry);
        }
    }

    internal void RemoveSandboxLocked(SandboxEntry entry)
    {
        Sandboxes.Remove(new Key(entry.Workspace, entry.Name));
        foreach (var key in Services.Keys.Where(k => k.Workspace == entry.Workspace && k.Sandbox == entry.Name).ToArray())
        {
            Services.Remove(key);
        }

        Files.Remove(new Key(entry.Workspace, entry.Name));
        Directories.Remove(new Key(entry.Workspace, entry.Name));
        Signal();
    }
}
