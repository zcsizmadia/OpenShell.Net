// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using OpenShell.Testing;

namespace OpenShell.Tests.Fake;

/// <summary>The fake's model of OAuth 2.0 JWT Bearer refresh (v0.1.15).</summary>
public class FakeJwtBearerTests
{
    private static readonly ProfileCredentialRefresh Refresh = new()
    {
        Strategy = RefreshStrategy.OAuth2JwtBearer,
        TokenUrl = "https://auth.example.org/token",
        Audience = "https://auth.example.org/",
        Scopes = ["inference.read"],
    };

    private static readonly RefreshConfig Config = new()
    {
        Provider = "svc",
        CredentialKey = "ACCESS_TOKEN",
        Strategy = RefreshStrategy.OAuth2JwtBearer,
        Material = new Dictionary<string, string> { ["issuer"] = "my-service", ["subject"] = "worker" },
        MaterialSecrets = new Dictionary<string, string> { ["private_key"] = "service-key" },
        SecretMaterialKeys = ["private_key"],
    };

    private static ProfileImportItem Item(ProfileCredentialRefresh refresh) => new(new ProviderProfile
    {
        Id = "my-service",
        DisplayName = "My service",
        Credentials = [new ProfileCredential { Name = "access_token", EnvVars = ["ACCESS_TOKEN"], Refresh = refresh }],
    });

    private static async Task<OpenShellErrorKind> Kind(FakeOpenShellClient client, RefreshConfig config) =>
        (await Assert.That(async () => await client.Providers.Refresh.ConfigureAsync(config)).Throws<OpenShellException>())!.Kind;

    private static async Task SeedAsync(FakeOpenShellClient client)
    {
        await client.Providers.CreateAsync(new Provider { Name = "svc", Type = "my-service" });
        await client.Secrets.CreateAsync("service-key", new SecretSpec
        {
            Value = "pem",
            RefreshUse = new SecretRefreshUse(["https://auth.example.org/token"]),
        });
    }

    [Test]
    public async Task Configures_a_provider_without_an_initial_token()
    {
        using var client = FakeCoreTests.New();
        await client.Providers.Profiles.ImportAsync([Item(Refresh)]);
        await SeedAsync(client);

        var status = await client.Providers.Refresh.ConfigureAsync(Config);

        await Assert.That(status.Strategy).IsEqualTo(RefreshStrategy.OAuth2JwtBearer);
        await Assert.That(status.MaterialSecrets["private_key"]).IsEqualTo("service-key");
    }

    [Test]
    public async Task Requires_the_profile_to_declare_the_strategy()
    {
        using var client = FakeCoreTests.New();
        await SeedAsync(client);

        await Assert.That(await Kind(client, Config)).IsEqualTo(OpenShellErrorKind.Conflict);

        await client.Providers.Profiles.Platform.ImportAsync([Item(Refresh)]);
        await Assert.That(await Kind(client, Config with { CredentialKey = "OTHER" })).IsEqualTo(OpenShellErrorKind.Conflict);
        await Assert.That((await client.Providers.Refresh.ConfigureAsync(Config)).Provider).IsEqualTo("svc");
    }

    [Test]
    public async Task Material_rules_match_the_gateway()
    {
        using var client = FakeCoreTests.New();
        await client.Providers.Profiles.ImportAsync([Item(Refresh)]);
        await SeedAsync(client);

        var noSubject = Config with { Material = new Dictionary<string, string> { ["issuer"] = "my-service", ["subject"] = " " } };
        var audience = Config with { Material = new Dictionary<string, string>(Config.Material) { ["audience"] = "x" } };

        await Assert.That(await Kind(client, noSubject)).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That(await Kind(client, audience)).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That(await Kind(client, Config with { MaterialSecrets = null, SecretMaterialKeys = null })).IsEqualTo(OpenShellErrorKind.InvalidArgument);
    }

    [Test]
    public async Task Lint_checks_the_refresh_block()
    {
        using var client = FakeCoreTests.New();

        async Task<string> Fields(ProfileCredentialRefresh refresh) =>
            string.Join(",", (await client.Providers.Profiles.LintAsync([Item(refresh)])).Diagnostics.Select(d => d.Field));

        await Assert.That(await Fields(Refresh with { ScopePlacement = JwtBearerScopePlacement.Jwt })).IsEqualTo("");
        await Assert.That(await Fields(Refresh with { Audience = "" })).IsEqualTo("credentials.refresh.audience");
        await Assert.That(await Fields(Refresh with { TokenUrl = "http://auth.example.org/token" })).IsEqualTo("credentials.refresh.token_url");
        await Assert.That(await Fields(Refresh with { Strategy = RefreshStrategy.OAuth2ClientCredentials })).IsEqualTo("credentials.refresh");
        await Assert.That(await Fields(Refresh with
        {
            Strategy = RefreshStrategy.OAuth2ClientCredentials,
            Audience = "",
            ScopePlacement = JwtBearerScopePlacement.Form,
        })).IsEqualTo("credentials.refresh");
    }
}
