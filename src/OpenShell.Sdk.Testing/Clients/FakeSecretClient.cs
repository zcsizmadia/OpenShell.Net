// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using System.Net;

namespace OpenShell.Testing;

public sealed partial class FakeGateway
{
    internal static Secret ToSecret(SecretEntry e) => new()
    {
        Id = e.Id,
        Name = e.Name,
        Workspace = e.Workspace,
        Description = e.Description,
        RefreshUse = e.AllowedEndpoints is { } endpoints ? new SecretRefreshUse([.. endpoints]) : null,
        Labels = new Dictionary<string, string>(e.Labels),
        ResourceVersion = e.ResourceVersion,
        CreatedAt = e.CreatedAt,
        ValueUpdatedAt = e.ValueUpdatedAt,
    };

    internal void RequireWorkspaceSecrets()
    {
        if (!Options.WorkspaceSecretsEnabled)
        {
            throw Conflict("workspace secrets are disabled; set enable_workspace_secrets on the gateway");
        }
    }

    internal SecretEntry FindSecret(string workspace, string name) =>
        SecretStore.TryGetValue(new Key(workspace, name), out var entry) ? entry : throw NotFound("secret", name);

    /// <summary>The gateway's limit on a secret's allowed endpoints.</summary>
    internal const int MaxAllowedEndpoints = 16;

    /// <summary>The gateway's checks on a refresh-use endpoint list: at most 16 entries, each allowed.</summary>
    internal static void ValidateAllowedEndpoints(IReadOnlyList<string> endpoints)
    {
        if (endpoints.Count > MaxAllowedEndpoints)
        {
            throw Invalid($"allowed_endpoints exceeds maximum entries ({endpoints.Count} > {MaxAllowedEndpoints})");
        }

        if (endpoints.FirstOrDefault(e => !IsAllowedEndpoint(e)) is { } bad)
        {
            throw Invalid($"allowed endpoint '{bad}' must be an https URL, or http for a loopback host");
        }
    }

    /// <summary>The gateway's refresh-use endpoint rule: absolute https URLs, or http URLs for loopback hosts.</summary>
    internal static bool IsAllowedEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return uri.Scheme == Uri.UriSchemeHttp && IsLoopbackHost(uri);
    }

    private static bool IsLoopbackHost(Uri uri) =>
        uri.IsLoopback || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));
}

internal sealed class FakeSecretClient(FakeGateway gateway, string workspace) : ISecretClient
{
    public ValueTask<Secret> CreateAsync(string name, SecretSpec spec, CreateSecretOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrEmpty(spec.Value, nameof(spec));
        return ValueTask.FromResult(gateway.Run("Secrets.Create", workspace, name, cancellationToken, () =>
        {
            gateway.RequireWorkspaceSecrets();
            gateway.RequireWorkspace(workspace);
            if (gateway.ReplayName("secret", workspace, options?.RequestId) is { } replay
                && gateway.SecretStore.TryGetValue(new Key(workspace, replay), out var original))
            {
                return FakeGateway.ToSecret(original);
            }

            if (!FakeGateway.DnsLabel().IsMatch(name) || name.Length > 63)
            {
                throw FakeGateway.Invalid($"secret name '{name}' must be a DNS label");
            }

            if (spec.RefreshUse is { } use)
            {
                if (use.AllowedEndpoints.Count == 0)
                {
                    throw FakeGateway.Invalid("refresh_use.allowed_endpoints must not be empty");
                }

                FakeGateway.ValidateAllowedEndpoints(use.AllowedEndpoints);
            }

            var key = new Key(workspace, name);
            if (gateway.SecretStore.ContainsKey(key))
            {
                throw FakeGateway.AlreadyExists("secret", name);
            }

            var now = gateway.Time.GetUtcNow();
            var entry = new SecretEntry
            {
                Id = gateway.NextId("secret"),
                Name = name,
                Workspace = workspace,
                Value = spec.Value,
                Description = spec.Description ?? "",
                AllowedEndpoints = spec.RefreshUse is { } refresh ? [.. refresh.AllowedEndpoints] : null,
                Labels = spec.Labels is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(spec.Labels, StringComparer.Ordinal),
                ResourceVersion = gateway.NextVersion(),
                CreatedAt = now,
                ValueUpdatedAt = now,
            };
            gateway.SecretStore[key] = entry;
            gateway.RememberRequest("secret", workspace, options?.RequestId, name);
            return FakeGateway.ToSecret(entry);
        }));
    }

    public ValueTask<Secret> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return ValueTask.FromResult(gateway.Run("Secrets.Get", workspace, name, cancellationToken, () =>
        {
            gateway.RequireWorkspaceSecrets();
            return FakeGateway.ToSecret(gateway.FindSecret(workspace, name));
        }));
    }

    public Pager<Secret> List(ListOptions? options = null)
    {
        options ??= new ListOptions();
        if (options.AllWorkspaces)
        {
            throw new ArgumentException("secrets can only be listed in one named workspace", nameof(options));
        }

        var matches = LabelSelector.Compile(options.LabelSelector);
        return FakePaging.Create(gateway, "Secrets.List", workspace, null, options.PageSize, options.PageToken, () =>
        {
            gateway.RequireWorkspaceSecrets();
            return gateway.SecretStore.Values
                .Where(s => s.Workspace == workspace && matches(s.Labels))
                .OrderBy(s => s.Name, StringComparer.Ordinal)
                .Select(FakeGateway.ToSecret)
                .ToList();
        });
    }

    public ValueTask<Secret> UpdateAsync(string name, SecretUpdate update, UpdateSecretOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(update);
        if (update.IsEmpty)
        {
            throw new ArgumentException("select at least one field to update", nameof(update));
        }

        if (update.Value is { Length: 0 })
        {
            throw new ArgumentException("a new value must not be empty", nameof(update));
        }

        return ValueTask.FromResult(gateway.Run("Secrets.Update", workspace, name, cancellationToken, () =>
        {
            gateway.RequireWorkspaceSecrets();
            var entry = gateway.FindSecret(workspace, name);
            if (options?.ExpectedResourceVersion is { } expected && expected != entry.ResourceVersion)
            {
                throw FakeGateway.Conflict($"secret '{name}' resource version {entry.ResourceVersion} does not match expected {expected}");
            }

            if (update.Value is { } value)
            {
                entry.Value = value;
                entry.ValueUpdatedAt = gateway.Time.GetUtcNow();
            }

            if (update.Description is { } description)
            {
                entry.Description = description;
            }

            if (update.Labels is { } labels)
            {
                entry.Labels = new Dictionary<string, string>(labels, StringComparer.Ordinal);
            }

            entry.ResourceVersion = gateway.NextVersion();
            return FakeGateway.ToSecret(entry);
        }));
    }

    public ValueTask<DeletionResult> DeleteAsync(string name, DeleteOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return ValueTask.FromResult(gateway.Run("Secrets.Delete", workspace, name, cancellationToken, () =>
        {
            gateway.RequireWorkspaceSecrets();
            var key = new Key(workspace, name);
            gateway.SecretStore.TryGetValue(key, out var entry);
            if (entry is not null
                && gateway.Refreshes.FirstOrDefault(r => r.Key.Workspace == workspace && r.Value.MaterialSecrets.ContainsValue(name)) is { Value: { } user })
            {
                throw FakeGateway.Conflict($"secret '{name}' is referenced by the refresh of provider '{user.Provider}' credential '{user.CredentialKey}'");
            }

            return FakeGateway.DeleteResult(entry is not null, options, "secret", name, () => gateway.SecretStore.Remove(key), entry?.Id);
        }));
    }

    public ValueTask<SecretValue> RevealAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return ValueTask.FromResult(gateway.Run("Secrets.Reveal", workspace, name, cancellationToken, () =>
        {
            if (!gateway.Options.SecretRevealEnabled)
            {
                throw new OpenShellException(OpenShellErrorKind.PermissionDenied, "secret reveal is not permitted");
            }

            gateway.RequireWorkspaceSecrets();
            var entry = gateway.FindSecret(workspace, name);
            return new SecretValue(entry.Value, entry.ValueUpdatedAt);
        }));
    }

    public ValueTask<Secret> SetAllowedEndpointsAsync(Secret secret, IReadOnlyList<string> allowedEndpoints, SetSecretEndpointsOptions? options = null, CancellationToken cancellationToken = default)
    {
        SecretClient.ValidateEndpointEdit(secret, allowedEndpoints, workspace);
        return ValueTask.FromResult(gateway.Run("Secrets.SetAllowedEndpoints", workspace, secret.Name, cancellationToken, () =>
        {
            gateway.RequireWorkspaceSecrets();
            if (!gateway.Options.SecretEndpointUpdatesEnabled)
            {
                throw FakeGateway.Conflict("secret endpoint updates are not enabled; set enable_secret_endpoint_updates");
            }

            FakeGateway.ValidateAllowedEndpoints(allowedEndpoints);
            var entry = gateway.FindSecret(workspace, secret.Name);
            if (entry.Id != secret.Id)
            {
                throw FakeGateway.Conflict($"secret '{secret.Name}' has ID {entry.Id}, not {secret.Id}; it was replaced, so review it again");
            }

            if (entry.ResourceVersion != secret.ResourceVersion)
            {
                throw FakeGateway.Conflict($"secret resource version is {entry.ResourceVersion}, not {secret.ResourceVersion}");
            }

            // The gateway stores the normalized set, sorted; an unchanged list leaves the secret and its version alone.
            List<string>? endpoints = allowedEndpoints.Count == 0
                ? null
                : [.. allowedEndpoints.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            var unchanged = endpoints is null
                ? entry.AllowedEndpoints is null
                : entry.AllowedEndpoints is { } current && current.SequenceEqual(endpoints, StringComparer.Ordinal);
            if (!unchanged)
            {
                entry.AllowedEndpoints = endpoints;
                entry.ResourceVersion = gateway.NextVersion();
            }

            return FakeGateway.ToSecret(entry);
        }));
    }
}
