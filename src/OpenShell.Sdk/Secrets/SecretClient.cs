// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using Wire = Openshell.V1;

namespace OpenShell;

/// <summary>
/// Workspace secrets (v0.1.10), scoped to one workspace. The gateway serves them only when it sets
/// <c>enable_workspace_secrets</c>. Values go in but never come back, except through <see cref="RevealAsync"/>.
/// </summary>
public interface ISecretClient
{
    /// <summary>Creates a secret.</summary>
    ValueTask<Secret> CreateAsync(string name, SecretSpec spec, CreateSecretOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Gets a secret's metadata by name. The value is never returned.</summary>
    ValueTask<Secret> GetAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Lists secret metadata lazily. <see cref="ListOptions.AllWorkspaces"/> is not supported.</summary>
    Pager<Secret> List(ListOptions? options = null);

    /// <summary>Replaces a secret's value, description, or labels.</summary>
    ValueTask<Secret> UpdateAsync(string name, SecretUpdate update, UpdateSecretOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Deletes a secret. The gateway refuses while a provider refresh references it.</summary>
    ValueTask<DeletionResult> DeleteAsync(string name, DeleteOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a secret's plaintext value. Requires direct operator mTLS (a trusted <c>OU=operator</c> client
    /// certificate) and a gateway that sets <c>enable_secret_reveal</c>; every call is audited. Treat the result as
    /// secret.
    /// </summary>
    ValueTask<SecretValue> RevealAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the token endpoints a secret's value may be sent to during provider refresh, without reading or
    /// rewriting the value (v0.1.12). An empty list removes refresh use, so the secret becomes reveal-only. The edit
    /// applies only to the secret as <paramref name="secret"/> read it: the gateway rejects it with
    /// <see cref="OpenShellErrorKind.Conflict"/> when the secret changed since, or was deleted and recreated under the
    /// same name. Requires direct operator mTLS (a trusted <c>OU=operator</c> client certificate) and a gateway that
    /// sets <c>enable_secret_endpoint_updates</c>; every call is audited. Refresh grants inlined before the edit keep
    /// their own copy of the endpoints.
    /// </summary>
    /// <param name="secret">The secret as last read, for example from <see cref="GetAsync"/>; its name, id, and resource version are sent.</param>
    /// <param name="allowedEndpoints">The complete new list: absolute <c>https</c> URLs, or <c>http</c> URLs for loopback hosts.</param>
    /// <param name="options">Optional idempotency key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<Secret> SetAllowedEndpointsAsync(Secret secret, IReadOnlyList<string> allowedEndpoints, SetSecretEndpointsOptions? options = null, CancellationToken cancellationToken = default);
}

internal sealed class SecretClient(ClientCore core, string workspace) : ISecretClient
{
    public async ValueTask<Secret> CreateAsync(string name, SecretSpec spec, CreateSecretOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrEmpty(spec.Value, nameof(spec));
        var request = new Wire.CreateSecretRequest
        {
            WorkspaceScope = ClientCore.Scope(workspace),
            Name = name,
            Description = spec.Description ?? "",
            Value = spec.Value,
            RefreshUse = ToWire(spec.RefreshUse),
            RequestId = options?.RequestId ?? "",
        };
        SandboxMapping.AddAll(request.Labels, spec.Labels);
        var response = await core.UnaryAsync(o => core.Grpc.CreateSecretAsync(request, o), cancellationToken).ConfigureAwait(false);
        return ToDomain(response.Secret);
    }

    public async ValueTask<Secret> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var request = new Wire.GetSecretRequest { WorkspaceScope = ClientCore.Scope(workspace), Name = name };
        var response = await core.UnaryAsync(o => core.Grpc.GetSecretAsync(request, o), cancellationToken).ConfigureAwait(false);
        return ToDomain(response.Secret);
    }

    public Pager<Secret> List(ListOptions? options = null)
    {
        options ??= new ListOptions();
        if (options.AllWorkspaces)
        {
            throw new ArgumentException("secrets can only be listed in one named workspace", nameof(options));
        }

        return new Pager<Secret>(
            async (token, ct) =>
            {
                var request = new Wire.ListSecretsRequest
                {
                    WorkspaceScope = ClientCore.Scope(workspace),
                    PageSize = options.PageSize,
                    PageToken = token ?? "",
                    LabelSelector = options.LabelSelector ?? "",
                };
                var response = await core.UnaryAsync(o => core.Grpc.ListSecretsAsync(request, o), ct).ConfigureAwait(false);
                return new Page<Secret>(
                    response.Secrets.Select(ToDomain).ToArray(),
                    response.NextPageToken is { Length: > 0 } next ? next : null);
            },
            options.PageToken);
    }

    public async ValueTask<Secret> UpdateAsync(string name, SecretUpdate update, UpdateSecretOptions? options = null, CancellationToken cancellationToken = default)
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

        var request = new Wire.UpdateSecretRequest
        {
            WorkspaceScope = ClientCore.Scope(workspace),
            Name = name,
            RequestId = options?.RequestId ?? "",
        };
        if (update.Value is { } value)
        {
            request.Value = value;
        }

        if (update.Description is { } description)
        {
            request.Description = description;
        }

        if (update.Labels is { } labels)
        {
            request.Labels = new Wire.SecretLabels();
            SandboxMapping.AddAll(request.Labels.Labels, labels);
        }

        if (options?.ExpectedResourceVersion is { } version)
        {
            request.ExpectedResourceVersion = version;
        }

        var response = await core.UnaryAsync(o => core.Grpc.UpdateSecretAsync(request, o), cancellationToken).ConfigureAwait(false);
        return ToDomain(response.Secret);
    }

    public async ValueTask<DeletionResult> DeleteAsync(string name, DeleteOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var request = new Wire.DeleteSecretRequest
        {
            WorkspaceScope = ClientCore.Scope(workspace),
            Name = name,
            AllowMissing = options?.AllowMissing ?? false,
            RequestId = options?.RequestId ?? "",
        };
        var response = await core.UnaryAsync(o => core.Grpc.DeleteSecretAsync(request, o), cancellationToken).ConfigureAwait(false);
        return ProviderMapping.ToDeletion(response.Outcome);
    }

    public async ValueTask<SecretValue> RevealAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var request = new Wire.RevealSecretRequest { WorkspaceScope = ClientCore.Scope(workspace), Name = name };
        var response = await core.UnaryAsync(o => core.Grpc.RevealSecretAsync(request, o), cancellationToken).ConfigureAwait(false);
        return new SecretValue(response.Value, ProviderMapping.ToTime(response.ValueUpdateTime));
    }

    public async ValueTask<Secret> SetAllowedEndpointsAsync(Secret secret, IReadOnlyList<string> allowedEndpoints, SetSecretEndpointsOptions? options = null, CancellationToken cancellationToken = default)
    {
        ValidateEndpointEdit(secret, allowedEndpoints, workspace);
        var request = new Wire.SetSecretRefreshUseRequest
        {
            WorkspaceScope = ClientCore.Scope(workspace),
            Name = secret.Name,
            ExpectedId = secret.Id,
            ExpectedResourceVersion = secret.ResourceVersion,
            RefreshUse = new Wire.SecretRefreshUse(),
            RequestId = options?.RequestId ?? "",
        };
        request.RefreshUse.AllowedEndpoints.AddRange(allowedEndpoints);
        var response = await core.UnaryAsync(o => core.Grpc.SetSecretRefreshUseAsync(request, o), cancellationToken).ConfigureAwait(false);
        return ToDomain(response.Secret);
    }

    /// <summary>The argument checks <see cref="ISecretClient.SetAllowedEndpointsAsync"/> makes before it calls the gateway.</summary>
    internal static void ValidateEndpointEdit(Secret secret, IReadOnlyList<string> allowedEndpoints, string workspace)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(allowedEndpoints);
        if (string.IsNullOrWhiteSpace(secret.Name))
        {
            throw new ArgumentException("the secret has no name", nameof(secret));
        }

        if (string.IsNullOrEmpty(secret.Id) || secret.ResourceVersion == 0)
        {
            throw new ArgumentException("the secret has no id or resource version; read it with GetAsync first", nameof(secret));
        }

        if (secret.Workspace.Length > 0 && !string.Equals(secret.Workspace, workspace, StringComparison.Ordinal))
        {
            throw new ArgumentException($"the secret belongs to workspace '{secret.Workspace}', not '{workspace}'", nameof(secret));
        }

        if (allowedEndpoints.Any(string.IsNullOrEmpty))
        {
            throw new ArgumentException("allowed endpoints must not be empty strings", nameof(allowedEndpoints));
        }
    }

    private static Wire.SecretRefreshUse? ToWire(SecretRefreshUse? use)
    {
        if (use is null)
        {
            return null;
        }

        var wire = new Wire.SecretRefreshUse();
        wire.AllowedEndpoints.AddRange(use.AllowedEndpoints);
        return wire;
    }

    internal static Secret ToDomain(Wire.Secret? s)
    {
        var meta = s?.Metadata;
        return new Secret
        {
            Name = meta?.Name ?? "",
            Id = meta?.Id ?? "",
            Workspace = meta?.Workspace ?? "",
            Description = s?.Description ?? "",
            RefreshUse = s?.RefreshUse is { } use ? new SecretRefreshUse([.. use.AllowedEndpoints]) : null,
            Labels = SandboxMapping.Copy(meta?.Labels),
            ResourceVersion = meta?.ResourceVersion ?? 0,
            CreatedAt = ProviderMapping.ToTime(meta?.CreatedTime),
            DeletedAt = ProviderMapping.ToTime(meta?.DeletionTime),
            ValueUpdatedAt = ProviderMapping.ToTime(s?.ValueUpdateTime),
        };
    }
}
