// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

namespace OpenShell;

/// <summary>
/// A workspace secret (v0.1.10): a named value that provider refresh can use as minting material. OpenShell never
/// injects it into sandboxes and never returns its value from get or list.
/// </summary>
public sealed record Secret
{
    /// <summary>Canonical name within the workspace.</summary>
    public required string Name { get; init; }

    /// <summary>Immutable identifier.</summary>
    public string Id { get; init; } = "";

    /// <summary>Owning workspace.</summary>
    public string Workspace { get; init; } = "";

    /// <summary>Free-form description.</summary>
    public string Description { get; init; } = "";

    /// <summary>Where provider refresh may send the value; null for a reveal-only secret. Fixed at creation.</summary>
    public SecretRefreshUse? RefreshUse { get; init; }

    /// <summary>User labels.</summary>
    public IReadOnlyDictionary<string, string> Labels { get; init; } = Sandbox.EmptyMap;

    /// <summary>Optimistic-concurrency version.</summary>
    public ulong ResourceVersion { get; init; }

    /// <summary>Creation time.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>Deletion time, while a deletion is finishing.</summary>
    public DateTimeOffset? DeletedAt { get; init; }

    /// <summary>Last time the value was written.</summary>
    public DateTimeOffset? ValueUpdatedAt { get; init; }
}

/// <summary>How a secret may be used as provider refresh material.</summary>
/// <param name="AllowedEndpoints">
/// Token endpoints the value may be sent to: absolute <c>https</c> URLs, or <c>http</c> URLs for loopback hosts,
/// compared exactly after normalization. Must not be empty at creation; an operator can change it later with
/// <see cref="ISecretClient.SetAllowedEndpointsAsync"/>.
/// </param>
public sealed record SecretRefreshUse(IReadOnlyList<string> AllowedEndpoints);

/// <summary>A new workspace secret, for <see cref="ISecretClient.CreateAsync"/>. Its <see cref="ToString"/> never prints the value.</summary>
public sealed record SecretSpec
{
    /// <summary>The secret value. Must not be empty.</summary>
    public required string Value { get; init; }

    /// <summary>Free-form description.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// Lets provider refresh use the value; omit for a reveal-only secret. Only an operator can change it later, with
    /// <see cref="ISecretClient.SetAllowedEndpointsAsync"/>.
    /// </summary>
    public SecretRefreshUse? RefreshUse { get; init; }

    /// <summary>User labels.</summary>
    public IReadOnlyDictionary<string, string>? Labels { get; init; }

    /// <summary>Describes the spec without printing the value.</summary>
    public override string ToString() =>
        $"SecretSpec {{ Value = <redacted>, Description = {Description}, RefreshUse = {(RefreshUse is null ? "none" : string.Join(", ", RefreshUse.AllowedEndpoints))} }}";
}

/// <summary>
/// A change to a workspace secret, for <see cref="ISecretClient.UpdateAsync"/>. A null property is left unchanged.
/// Its <see cref="ToString"/> never prints the value.
/// </summary>
public sealed record SecretUpdate
{
    /// <summary>A new value. Must not be empty when set.</summary>
    public string? Value { get; init; }

    /// <summary>A new description; an empty string clears it.</summary>
    public string? Description { get; init; }

    /// <summary>The new full label set; an empty map clears the labels.</summary>
    public IReadOnlyDictionary<string, string>? Labels { get; init; }

    internal bool IsEmpty => Value is null && Description is null && Labels is null;

    /// <summary>Describes the update without printing the value.</summary>
    public override string ToString() =>
        $"SecretUpdate {{ Value = {(Value is null ? "unchanged" : "<redacted>")}, Description = {Description ?? "unchanged"}, Labels = {(Labels is null ? "unchanged" : $"[{string.Join(", ", Labels.Keys)}]")} }}";
}

/// <summary>Options for <see cref="ISecretClient.CreateAsync"/>.</summary>
public sealed record CreateSecretOptions
{
    /// <summary>Idempotency key (a nonzero UUID); a retry with the same key returns the original result for 24 hours.</summary>
    public string? RequestId { get; init; }
}

/// <summary>Options for <see cref="ISecretClient.UpdateAsync"/>.</summary>
public sealed record UpdateSecretOptions
{
    /// <summary>Rejects the update unless it matches the secret's current resource version.</summary>
    public ulong? ExpectedResourceVersion { get; init; }

    /// <summary>Idempotency key (a nonzero UUID).</summary>
    public string? RequestId { get; init; }
}

/// <summary>Options for <see cref="ISecretClient.SetAllowedEndpointsAsync"/>.</summary>
public sealed record SetSecretEndpointsOptions
{
    /// <summary>Idempotency key (a nonzero UUID); a retry with the same key returns the original result for 24 hours.</summary>
    public string? RequestId { get; init; }
}

/// <summary>A revealed secret value. Its <see cref="ToString"/> never prints the value.</summary>
/// <param name="Value">The plaintext value. Keep it out of logs.</param>
/// <param name="UpdatedAt">Last time the value was written.</param>
public sealed record SecretValue(string Value, DateTimeOffset? UpdatedAt)
{
    /// <summary>Redacts the value; explicit property access still exposes it.</summary>
    public override string ToString() =>
        $"SecretValue {{ Value = <redacted>, UpdatedAt = {UpdatedAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"} }}";
}
