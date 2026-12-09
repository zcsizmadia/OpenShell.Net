// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using OpenShell.Testing;

namespace OpenShell.Tests;

public class FakeSecretTests
{
    private const string TokenUrl = "https://idp.example.com/token";

    private static SecretSpec Shared(string value = "hunter2") => new()
    {
        Value = value,
        Description = "shared client secret",
        RefreshUse = new SecretRefreshUse([TokenUrl]),
        Labels = new Dictionary<string, string> { ["team"] = "a" },
    };

    private static async Task<OpenShellException> Reject(Func<Task> action) =>
        (await Assert.That(action).Throws<OpenShellException>())!;

    [Test]
    public async Task Secrets_are_created_read_listed_updated_revealed_and_deleted()
    {
        using var client = FakeCoreTests.New();

        var created = await client.Secrets.CreateAsync("oauth", Shared(), new CreateSecretOptions { RequestId = "r" });
        var replay = await client.Secrets.CreateAsync("other", Shared(), new CreateSecretOptions { RequestId = "r" });
        await client.Secrets.CreateAsync("plain", new SecretSpec { Value = "v" });
        var fetched = await client.Secrets.GetAsync("oauth");
        var all = await client.Secrets.List(new ListOptions { PageSize = 1 }).ToListAsync();
        var labelled = await client.Secrets.List(new ListOptions { LabelSelector = "team=a" }).ToListAsync();
        var updated = await client.Secrets.UpdateAsync(
            "oauth", new SecretUpdate { Value = "rotated", Labels = new Dictionary<string, string>() }, new UpdateSecretOptions { ExpectedResourceVersion = created.ResourceVersion });
        var revealed = await client.Secrets.RevealAsync("oauth");
        var deleted = await client.Secrets.DeleteAsync("oauth");
        var tolerated = await client.Secrets.DeleteAsync("oauth", new DeleteOptions { AllowMissing = true });

        await Assert.That(created.Workspace).IsEqualTo("default");
        await Assert.That(created.RefreshUse!.AllowedEndpoints).IsEquivalentTo(new[] { TokenUrl });
        await Assert.That(created.ValueUpdatedAt).IsNotNull();
        await Assert.That(replay.Id).IsEqualTo(created.Id);
        await Assert.That(fetched.Description).IsEqualTo("shared client secret");
        await Assert.That(all.Select(s => s.Name)).IsEquivalentTo(new[] { "oauth", "plain" });
        await Assert.That(labelled.Select(s => s.Name)).IsEquivalentTo(new[] { "oauth" });
        await Assert.That(updated.ResourceVersion).IsGreaterThan(created.ResourceVersion);
        await Assert.That(updated.Labels).IsEmpty();
        await Assert.That(updated.Description).IsEqualTo("shared client secret");
        await Assert.That(revealed.Value).IsEqualTo("rotated");
        await Assert.That(deleted.Outcome).IsEqualTo(DeletionOutcome.Completed);
        await Assert.That(tolerated.Outcome).IsEqualTo(DeletionOutcome.AlreadyAbsent);
        await Assert.That((await Reject(() => client.Secrets.GetAsync("oauth").AsTask())).IsNotFound).IsTrue();
    }

    [Test]
    public async Task Secret_errors_are_typed()
    {
        using var client = FakeCoreTests.New();
        var secret = await client.Secrets.CreateAsync("oauth", Shared());

        await Assert.That((await Reject(() => client.Secrets.CreateAsync("oauth", Shared()).AsTask())).IsAlreadyExists).IsTrue();
        await Assert.That((await Reject(() => client.Secrets.CreateAsync("Bad_Name", Shared()).AsTask())).Kind).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That((await Reject(() => client.Secrets.CreateAsync("e", Shared() with { RefreshUse = new SecretRefreshUse([]) }).AsTask())).Kind)
            .IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That((await Reject(() => client.Secrets.CreateAsync("e", Shared() with { RefreshUse = new SecretRefreshUse(["http://idp.example.com/token"]) }).AsTask())).Kind)
            .IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await client.Secrets.CreateAsync("loopback", Shared() with { RefreshUse = new SecretRefreshUse(["http://127.0.0.1:8080/token", "http://localhost/token"]) });
        await Assert.That((await Reject(() => client.Secrets.UpdateAsync("oauth", new SecretUpdate { Description = "d" }, new UpdateSecretOptions { ExpectedResourceVersion = secret.ResourceVersion + 100 }).AsTask())).Kind)
            .IsEqualTo(OpenShellErrorKind.Conflict);
        await Assert.That((await Reject(() => client.Secrets.UpdateAsync("nope", new SecretUpdate { Description = "d" }).AsTask())).IsNotFound).IsTrue();
        await Assert.That((await Reject(() => client.Secrets.DeleteAsync("nope").AsTask())).IsNotFound).IsTrue();
        await Assert.That((await Reject(() => client.Secrets.RevealAsync("nope").AsTask())).IsNotFound).IsTrue();
        await Assert.That(() => client.Secrets.List(new ListOptions { AllWorkspaces = true })).Throws<ArgumentException>();
        await Assert.That(async () => await client.Secrets.UpdateAsync("oauth", new SecretUpdate())).Throws<ArgumentException>();
        await Assert.That(async () => await client.Secrets.UpdateAsync("oauth", new SecretUpdate { Value = "" })).Throws<ArgumentException>();
        await Assert.That(async () => await client.Secrets.CreateAsync("x", new SecretSpec { Value = "" })).Throws<ArgumentException>();
    }

    [Test]
    public async Task Disabled_gateway_rejects_secrets_and_reveal()
    {
        using var disabled = FakeCoreTests.New(new FakeGatewayOptions { WorkspaceSecretsEnabled = false });
        using var noReveal = FakeCoreTests.New(new FakeGatewayOptions { SecretRevealEnabled = false });
        await noReveal.Secrets.CreateAsync("oauth", Shared());

        await Assert.That((await Reject(() => disabled.Secrets.CreateAsync("oauth", Shared()).AsTask())).Kind).IsEqualTo(OpenShellErrorKind.Conflict);
        await Assert.That((await Reject(() => disabled.Secrets.List().ToListAsync().AsTask())).Kind).IsEqualTo(OpenShellErrorKind.Conflict);
        await Assert.That((await Reject(() => noReveal.Secrets.RevealAsync("oauth").AsTask())).Kind).IsEqualTo(OpenShellErrorKind.PermissionDenied);
    }

    [Test]
    public async Task Allowed_endpoints_are_replaced_in_place()
    {
        using var client = FakeCoreTests.New();
        var created = await client.Secrets.CreateAsync("oauth", Shared());
        const string Other = "https://other.example.com/token";

        var swapped = await client.Secrets.SetAllowedEndpointsAsync(created, [Other, TokenUrl, Other]);
        var same = await client.Secrets.SetAllowedEndpointsAsync(swapped, [TokenUrl, Other]);
        var cleared = await client.Secrets.SetAllowedEndpointsAsync(same, []);
        var revealOnly = await client.Secrets.GetAsync("oauth");
        var restored = await client.Secrets.SetAllowedEndpointsAsync(cleared, [TokenUrl]);
        var revealed = await client.Secrets.RevealAsync("oauth");

        await Assert.That(swapped.Id).IsEqualTo(created.Id);
        await Assert.That(swapped.ResourceVersion).IsGreaterThan(created.ResourceVersion);
        await Assert.That(swapped.RefreshUse!.AllowedEndpoints).IsEquivalentTo(new[] { Other, TokenUrl });
        await Assert.That(swapped.ValueUpdatedAt).IsEqualTo(created.ValueUpdatedAt);
        await Assert.That(same.ResourceVersion).IsEqualTo(swapped.ResourceVersion);
        await Assert.That(cleared.RefreshUse).IsNull();
        await Assert.That(revealOnly.RefreshUse).IsNull();
        await Assert.That(restored.RefreshUse!.AllowedEndpoints).IsEquivalentTo(new[] { TokenUrl });
        await Assert.That(revealed.Value).IsEqualTo("hunter2");
    }

    [Test]
    public async Task Allowed_endpoint_edits_reject_stale_or_invalid_requests()
    {
        using var client = FakeCoreTests.New();
        var created = await client.Secrets.CreateAsync("oauth", Shared());
        var newer = await client.Secrets.UpdateAsync("oauth", new SecretUpdate { Description = "d" });
        await client.Secrets.DeleteAsync("oauth");
        var recreated = await client.Secrets.CreateAsync("oauth", Shared());

        async Task<OpenShellErrorKind> Kind(Secret secret, IReadOnlyList<string> endpoints) =>
            (await Reject(() => client.Secrets.SetAllowedEndpointsAsync(secret, endpoints).AsTask())).Kind;

        await Assert.That(await Kind(recreated with { Id = created.Id }, [TokenUrl])).IsEqualTo(OpenShellErrorKind.Conflict);
        await Assert.That(await Kind(newer, [TokenUrl])).IsEqualTo(OpenShellErrorKind.Conflict);
        await Assert.That(await Kind(recreated, ["ftp://idp.example.com/token"])).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That(await Kind(recreated, [.. Enumerable.Range(0, 17).Select(i => $"https://idp.example.com/{i}/token")])).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That(await Kind(recreated with { Name = "missing" }, [TokenUrl])).IsEqualTo(OpenShellErrorKind.NotFound);
        await Assert.That((await client.Secrets.GetAsync("oauth")).ResourceVersion).IsEqualTo(recreated.ResourceVersion);

        using var disabled = FakeCoreTests.New(new FakeGatewayOptions { SecretEndpointUpdatesEnabled = false });
        var secret = await disabled.Secrets.CreateAsync("oauth", Shared());
        await Assert.That((await Reject(() => disabled.Secrets.SetAllowedEndpointsAsync(secret, []).AsTask())).Kind).IsEqualTo(OpenShellErrorKind.Conflict);
    }

    [Test]
    public async Task Refresh_references_secrets_until_inlined()
    {
        using var client = FakeCoreTests.New();
        await client.Providers.CreateAsync(FakeProviderData.Github());
        await client.Secrets.CreateAsync("oauth", Shared());
        var config = new RefreshConfig
        {
            Provider = "gh",
            CredentialKey = "GITHUB_TOKEN",
            Strategy = RefreshStrategy.OAuth2ClientCredentials,
            Material = new Dictionary<string, string> { ["client_id"] = "id" },
            MaterialSecrets = new Dictionary<string, string> { ["client_secret"] = "oauth" },
            SecretMaterialKeys = ["client_secret"],
        };

        var configured = await client.Providers.Refresh.ConfigureAsync(config);
        var blocked = await Reject(() => client.Secrets.DeleteAsync("oauth").AsTask());
        var status = (await client.Providers.Refresh.GetStatusAsync("gh")).Single();
        var inlined = await client.Providers.Refresh.InlineSecretsAsync("gh", "GITHUB_TOKEN");
        var deleted = await client.Secrets.DeleteAsync("oauth");

        await Assert.That(configured.MaterialSecrets["client_secret"]).IsEqualTo("oauth");
        await Assert.That(status.MaterialSecrets["client_secret"]).IsEqualTo("oauth");
        await Assert.That(blocked.Kind).IsEqualTo(OpenShellErrorKind.Conflict);
        await Assert.That(inlined.MaterialSecrets).IsEmpty();
        await Assert.That(deleted.Outcome).IsEqualTo(DeletionOutcome.Completed);
        await Assert.That((await Reject(() => client.Providers.Refresh.InlineSecretsAsync("gh", "OTHER").AsTask())).IsNotFound).IsTrue();
    }

    [Test]
    public async Task Refresh_reference_rules_match_the_gateway()
    {
        using var client = FakeCoreTests.New();
        await client.Providers.CreateAsync(FakeProviderData.Github());
        await client.Secrets.CreateAsync("oauth", Shared());
        await client.Secrets.CreateAsync("plain", new SecretSpec { Value = "v" });
        var config = new RefreshConfig
        {
            Provider = "gh",
            CredentialKey = "GITHUB_TOKEN",
            Strategy = RefreshStrategy.OAuth2ClientCredentials,
            MaterialSecrets = new Dictionary<string, string> { ["client_secret"] = "oauth" },
            SecretMaterialKeys = ["client_secret"],
        };

        async Task<OpenShellErrorKind> Kind(RefreshConfig c) => (await Reject(() => client.Providers.Refresh.ConfigureAsync(c).AsTask())).Kind;

        await Assert.That(await Kind(config with { SecretMaterialKeys = [] })).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That(await Kind(config with { Material = new Dictionary<string, string> { ["client_secret"] = "inline" } })).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That(await Kind(config with
        {
            MaterialSecrets = new Dictionary<string, string> { ["refresh_token"] = "oauth" },
            SecretMaterialKeys = ["refresh_token"],
        })).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That(await Kind(config with { MaterialSecrets = new Dictionary<string, string> { ["client_secret"] = "plain" } })).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That(await Kind(config with { MaterialSecrets = new Dictionary<string, string> { ["client_secret"] = "missing" } })).IsEqualTo(OpenShellErrorKind.NotFound);
        await Assert.That(await Kind(config with { Strategy = RefreshStrategy.AwsStsAssumeRole })).IsEqualTo(OpenShellErrorKind.InvalidArgument);

        using var disabled = FakeCoreTests.New(new FakeGatewayOptions { WorkspaceSecretsEnabled = false });
        await disabled.Providers.CreateAsync(FakeProviderData.Github());
        var off = await Reject(() => disabled.Providers.Refresh.ConfigureAsync(config).AsTask());
        await Assert.That(off.Kind).IsEqualTo(OpenShellErrorKind.Conflict);
    }

    [Test]
    public async Task Workspaces_with_secrets_cannot_be_deleted()
    {
        using var client = FakeCoreTests.New();
        await client.Workspaces.CreateAsync("team");
        using var team = client.InWorkspace("team");
        await team.Secrets.CreateAsync("oauth", Shared());

        var blocked = await Reject(() => client.Workspaces.DeleteAsync("team").AsTask());
        await team.Secrets.DeleteAsync("oauth");
        var deleted = await client.Workspaces.DeleteAsync("team");

        await Assert.That(blocked.Kind).IsEqualTo(OpenShellErrorKind.Conflict);
        await Assert.That(deleted.Outcome).IsEqualTo(DeletionOutcome.Completed);
        await Assert.That(await client.Secrets.List().ToListAsync()).IsEmpty();
    }
}
