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
