// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

namespace OpenShell.IntegrationTests;

/// <summary>Workspace secrets against a real gateway (scripts/integration-gateway.sh enables them).</summary>
public class SecretTests
{
    private const string TokenUrl = "https://idp.example.com/oauth/token";

    [Test]
    [Timeout(120_000)]
    public async Task Secrets_support_create_get_list_update_and_delete(CancellationToken cancellationToken)
    {
        using var client = GatewayFixture.Connect();
        var run = GatewayFixture.UniqueName("run");
        var name = GatewayFixture.UniqueName("dn-secret");
        var created = await client.Secrets.CreateAsync(
            name,
            new SecretSpec
            {
                Value = "dotnet-it-original",
                Description = "integration test",
                RefreshUse = new SecretRefreshUse([TokenUrl]),
                Labels = new Dictionary<string, string> { ["dotnet-it-run"] = run },
            },
            cancellationToken: cancellationToken);
        try
        {
            await Assert.That(created.Name).IsEqualTo(name);
            await Assert.That(created.Workspace).IsEqualTo(GatewayFixture.Workspace);
            await Assert.That(created.Description).IsEqualTo("integration test");
            await Assert.That(created.RefreshUse!.AllowedEndpoints).IsEquivalentTo(new[] { TokenUrl });

            var fetched = await client.Secrets.GetAsync(name, cancellationToken);
            await Assert.That(fetched.Id).IsEqualTo(created.Id);

            var listed = await client.Secrets.List(new ListOptions { LabelSelector = $"dotnet-it-run={run}" }).ToListAsync(cancellationToken);
            await Assert.That(listed.Select(s => s.Name)).IsEquivalentTo(new[] { name });

            var updated = await client.Secrets.UpdateAsync(
                name,
                new SecretUpdate { Value = "dotnet-it-rotated", Description = "rotated" },
                new UpdateSecretOptions { ExpectedResourceVersion = fetched.ResourceVersion },
                cancellationToken);
            await Assert.That(updated.Description).IsEqualTo("rotated");
            await Assert.That(updated.ResourceVersion).IsGreaterThan(fetched.ResourceVersion);

            var stale = await Assert.That(async () => await client.Secrets.UpdateAsync(
                name, new SecretUpdate { Description = "stale" }, new UpdateSecretOptions { ExpectedResourceVersion = fetched.ResourceVersion }, cancellationToken))
                .Throws<OpenShellException>();
            await Assert.That(stale!.Kind).IsEqualTo(OpenShellErrorKind.Conflict);

            // Reveal needs an operator client certificate (OU=operator) and enable_secret_reveal; the test PKI issues a user one.
            var reveal = await Assert.That(async () => await client.Secrets.RevealAsync(name, cancellationToken)).Throws<OpenShellException>();
            await Assert.That(reveal!.Kind is OpenShellErrorKind.PermissionDenied or OpenShellErrorKind.Unauthenticated or OpenShellErrorKind.Conflict).IsTrue();

            // Endpoint edits (v0.1.12) need the same operator identity, checked before enable_secret_endpoint_updates.
            var endpoints = await Assert.That(async () => await client.Secrets.SetAllowedEndpointsAsync(updated, [], cancellationToken: cancellationToken))
                .Throws<OpenShellException>();
            await Assert.That(endpoints!.Kind is OpenShellErrorKind.PermissionDenied or OpenShellErrorKind.Unauthenticated).IsTrue();
            await Assert.That((await client.Secrets.GetAsync(name, cancellationToken)).RefreshUse!.AllowedEndpoints).IsEquivalentTo(new[] { TokenUrl });
        }
        finally
        {
            await client.Secrets.DeleteAsync(name, new DeleteOptions { AllowMissing = true }, CancellationToken.None);
        }

        var missing = await Assert.That(async () => await client.Secrets.GetAsync(name, cancellationToken)).Throws<OpenShellException>();
        await Assert.That(missing!.IsNotFound).IsTrue();
        var absent = await client.Secrets.DeleteAsync(name, new DeleteOptions { AllowMissing = true }, cancellationToken);
        await Assert.That(absent.Outcome).IsEqualTo(DeletionOutcome.AlreadyAbsent);
    }
}
