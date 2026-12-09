// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using OpenShell.Tests.Support;
using Wire = Openshell.V1;

namespace OpenShell.Tests;

public class SecretClientTests
{
    private static Wire.Secret WireSecret(string name = "oauth", bool refresh = true)
    {
        var secret = new Wire.Secret
        {
            Metadata = new Openshell.Datamodel.V1.ObjectMeta
            {
                Id = "sid",
                Name = name,
                Workspace = "ws",
                ResourceVersion = 7,
                CreatedTime = Timestamp.FromDateTimeOffset(DateTimeOffset.UnixEpoch.AddDays(1)),
            },
            Description = "shared client secret",
            ValueUpdateTime = Timestamp.FromDateTimeOffset(DateTimeOffset.UnixEpoch.AddDays(2)),
        };
        secret.Metadata.Labels["team"] = "a";
        if (refresh)
        {
            secret.RefreshUse = new Wire.SecretRefreshUse();
            secret.RefreshUse.AllowedEndpoints.Add("https://idp.example.com/token");
        }

        return secret;
    }

    [Test]
    public async Task Create_sends_value_refresh_use_and_labels_and_maps_metadata()
    {
        Wire.CreateSecretRequest? seen = null;
        var invoker = new FakeCallInvoker().Unary<Wire.CreateSecretRequest, Wire.SecretResponse>("CreateSecret", r =>
        {
            seen = r;
            return new Wire.SecretResponse { Secret = WireSecret() };
        });
        using var client = ClientTests.NewClient(invoker, "ws");

        var secret = await client.Secrets.CreateAsync(
            "oauth",
            new SecretSpec
            {
                Value = "hunter2",
                Description = "shared client secret",
                RefreshUse = new SecretRefreshUse(["https://idp.example.com/token"]),
                Labels = new Dictionary<string, string> { ["team"] = "a" },
            },
            new CreateSecretOptions { RequestId = "rid" });

        await Assert.That(seen!.WorkspaceScope.Workspace).IsEqualTo("ws");
        await Assert.That(seen.Name).IsEqualTo("oauth");
        await Assert.That(seen.Value).IsEqualTo("hunter2");
        await Assert.That(seen.Description).IsEqualTo("shared client secret");
        await Assert.That(seen.RefreshUse.AllowedEndpoints).IsEquivalentTo(new[] { "https://idp.example.com/token" });
        await Assert.That(seen.Labels["team"]).IsEqualTo("a");
        await Assert.That(seen.RequestId).IsEqualTo("rid");
        await Assert.That(secret.Name).IsEqualTo("oauth");
        await Assert.That(secret.Id).IsEqualTo("sid");
        await Assert.That(secret.Workspace).IsEqualTo("ws");
        await Assert.That(secret.Description).IsEqualTo("shared client secret");
        await Assert.That(secret.RefreshUse!.AllowedEndpoints).IsEquivalentTo(new[] { "https://idp.example.com/token" });
        await Assert.That(secret.Labels["team"]).IsEqualTo("a");
        await Assert.That(secret.ResourceVersion).IsEqualTo(7ul);
        await Assert.That(secret.CreatedAt).IsEqualTo(DateTimeOffset.UnixEpoch.AddDays(1));
        await Assert.That(secret.DeletedAt).IsNull();
        await Assert.That(secret.ValueUpdatedAt).IsEqualTo(DateTimeOffset.UnixEpoch.AddDays(2));
    }

    [Test]
    public async Task Create_reveal_only_omits_refresh_use()
    {
        Wire.CreateSecretRequest? seen = null;
        var invoker = new FakeCallInvoker().Unary<Wire.CreateSecretRequest, Wire.SecretResponse>("CreateSecret", r =>
        {
            seen = r;
            return new Wire.SecretResponse { Secret = WireSecret(refresh: false) };
        });
        using var client = ClientTests.NewClient(invoker);

        var secret = await client.Secrets.CreateAsync("plain", new SecretSpec { Value = "v" });

        await Assert.That(seen!.RefreshUse).IsNull();
        await Assert.That(seen.Description).IsEqualTo("");
        await Assert.That(seen.Labels.Count).IsEqualTo(0);
        await Assert.That(seen.RequestId).IsEqualTo("");
        await Assert.That(secret.RefreshUse).IsNull();
    }

    [Test]
    public async Task Get_and_list_page_through_metadata()
    {
        Wire.GetSecretRequest? get = null;
        var lists = new List<Wire.ListSecretsRequest>();
        var invoker = new FakeCallInvoker()
            .Unary<Wire.GetSecretRequest, Wire.SecretResponse>("GetSecret", r =>
            {
                get = r;
                return new Wire.SecretResponse { Secret = WireSecret() };
            })
            .Unary<Wire.ListSecretsRequest, Wire.ListSecretsResponse>("ListSecrets", r =>
            {
                lists.Add(r);
                var reply = new Wire.ListSecretsResponse { NextPageToken = r.PageToken.Length == 0 ? "p2" : "" };
                reply.Secrets.Add(WireSecret(r.PageToken.Length == 0 ? "a" : "b"));
                return reply;
            });
        using var client = ClientTests.NewClient(invoker, "ws");

        var fetched = await client.Secrets.GetAsync("oauth");
        var listed = await client.Secrets.List(new ListOptions { PageSize = 1, LabelSelector = "team=a" }).ToListAsync();

        await Assert.That(get!.Name).IsEqualTo("oauth");
        await Assert.That(get.WorkspaceScope.Workspace).IsEqualTo("ws");
        await Assert.That(fetched.Name).IsEqualTo("oauth");
        await Assert.That(listed.Select(s => s.Name)).IsEquivalentTo(new[] { "a", "b" });
        await Assert.That(lists.Count).IsEqualTo(2);
        await Assert.That(lists[0].PageSize).IsEqualTo(1);
        await Assert.That(lists[0].LabelSelector).IsEqualTo("team=a");
        await Assert.That(lists[1].PageToken).IsEqualTo("p2");
    }

    [Test]
    public async Task List_rejects_all_workspaces()
    {
        using var client = ClientTests.NewClient(new FakeCallInvoker());

        await Assert.That(() => client.Secrets.List(new ListOptions { AllWorkspaces = true })).Throws<ArgumentException>();
    }

    [Test]
    public async Task Update_sends_only_selected_fields()
    {
        var seen = new List<Wire.UpdateSecretRequest>();
        var invoker = new FakeCallInvoker().Unary<Wire.UpdateSecretRequest, Wire.SecretResponse>("UpdateSecret", r =>
        {
            seen.Add(r);
            return new Wire.SecretResponse { Secret = WireSecret() };
        });
        using var client = ClientTests.NewClient(invoker);

        await client.Secrets.UpdateAsync("oauth", new SecretUpdate { Value = "new" }, new UpdateSecretOptions { ExpectedResourceVersion = 7, RequestId = "r" });
        await client.Secrets.UpdateAsync("oauth", new SecretUpdate { Description = "", Labels = new Dictionary<string, string>() });

        var value = seen[0];
        await Assert.That(value.HasValue).IsTrue();
        await Assert.That(value.Value).IsEqualTo("new");
        await Assert.That(value.HasDescription).IsFalse();
        await Assert.That(value.Labels).IsNull();
        await Assert.That(value.HasExpectedResourceVersion).IsTrue();
        await Assert.That(value.ExpectedResourceVersion).IsEqualTo(7ul);
        await Assert.That(value.RequestId).IsEqualTo("r");
        var clear = seen[1];
        await Assert.That(clear.HasValue).IsFalse();
        await Assert.That(clear.HasDescription).IsTrue();
        await Assert.That(clear.Description).IsEqualTo("");
        await Assert.That(clear.Labels).IsNotNull();
        await Assert.That(clear.Labels.Labels.Count).IsEqualTo(0);
        await Assert.That(clear.HasExpectedResourceVersion).IsFalse();
    }

    [Test]
    public async Task Delete_returns_typed_outcome()
    {
        Wire.DeleteSecretRequest? seen = null;
        var invoker = new FakeCallInvoker().Unary<Wire.DeleteSecretRequest, Wire.DeleteSecretResponse>("DeleteSecret", r =>
        {
            seen = r;
            return new Wire.DeleteSecretResponse { Outcome = Wire.DeletionOutcome.AlreadyAbsent };
        });
        using var client = ClientTests.NewClient(invoker);

        var result = await client.Secrets.DeleteAsync("oauth", new DeleteOptions { AllowMissing = true, RequestId = "r" });

        await Assert.That(result.Outcome).IsEqualTo(DeletionOutcome.AlreadyAbsent);
        await Assert.That(seen!.AllowMissing).IsTrue();
        await Assert.That(seen.RequestId).IsEqualTo("r");
    }

    [Test]
    public async Task Reveal_returns_a_redacted_value()
    {
        Wire.RevealSecretRequest? seen = null;
        var invoker = new FakeCallInvoker().Unary<Wire.RevealSecretRequest, Wire.RevealSecretResponse>("RevealSecret", r =>
        {
            seen = r;
            return new Wire.RevealSecretResponse { Value = "hunter2", ValueUpdateTime = Timestamp.FromDateTimeOffset(DateTimeOffset.UnixEpoch) };
        });
        using var client = ClientTests.NewClient(invoker, "ws");

        var value = await client.Secrets.RevealAsync("oauth");

        await Assert.That(seen!.Name).IsEqualTo("oauth");
        await Assert.That(seen.WorkspaceScope.Workspace).IsEqualTo("ws");
        await Assert.That(value.Value).IsEqualTo("hunter2");
        await Assert.That(value.UpdatedAt).IsEqualTo(DateTimeOffset.UnixEpoch);
        await Assert.That(value.ToString()).DoesNotContain("hunter2");
    }

    [Test]
    public async Task Reveal_denied_maps_to_permission_denied()
    {
        var invoker = new FakeCallInvoker().Throws<Wire.RevealSecretRequest, Wire.RevealSecretResponse>("RevealSecret", StatusCode.PermissionDenied, "operator required");
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Secrets.RevealAsync("oauth")).Throws<OpenShellException>();

        await Assert.That(ex!.Kind).IsEqualTo(OpenShellErrorKind.PermissionDenied);
    }

    [Test]
    public async Task SetAllowedEndpoints_sends_the_read_identity_and_the_whole_list()
    {
        var requests = new List<Wire.SetSecretRefreshUseRequest>();
        var invoker = new FakeCallInvoker().Unary<Wire.SetSecretRefreshUseRequest, Wire.SecretResponse>("SetSecretRefreshUse", r =>
        {
            requests.Add(r);
            var updated = WireSecret(refresh: r.RefreshUse.AllowedEndpoints.Count > 0);
            updated.Metadata.ResourceVersion = 8;
            return new Wire.SecretResponse { Secret = updated };
        });
        using var client = ClientTests.NewClient(invoker, "ws");
        var read = SecretClient.ToDomain(WireSecret());

        var updated = await client.Secrets.SetAllowedEndpointsAsync(read, ["https://idp.example.com/token", "https://idp2.example.com/token"], new SetSecretEndpointsOptions { RequestId = "rid" });
        var cleared = await client.Secrets.SetAllowedEndpointsAsync(read, []);

        var seen = requests[0];
        await Assert.That(seen.WorkspaceScope.Workspace).IsEqualTo("ws");
        await Assert.That(seen.Name).IsEqualTo("oauth");
        await Assert.That(seen.ExpectedId).IsEqualTo("sid");
        await Assert.That(seen.ExpectedResourceVersion).IsEqualTo(7ul);
        await Assert.That(seen.RefreshUse.AllowedEndpoints).IsEquivalentTo(new[] { "https://idp.example.com/token", "https://idp2.example.com/token" });
        await Assert.That(seen.RequestId).IsEqualTo("rid");
        await Assert.That(updated.ResourceVersion).IsEqualTo(8ul);

        // Clearing still sends an (empty) refresh_use: the gateway rejects a missing one.
        await Assert.That(requests[1].RefreshUse).IsNotNull();
        await Assert.That(requests[1].RefreshUse.AllowedEndpoints).IsEmpty();
        await Assert.That(requests[1].RequestId).IsEmpty();
        await Assert.That(cleared.RefreshUse).IsNull();
    }

    [Test]
    public async Task SetAllowedEndpoints_rejections_are_typed()
    {
        var invoker = new FakeCallInvoker().Throws<Wire.SetSecretRefreshUseRequest, Wire.SecretResponse>("SetSecretRefreshUse", StatusCode.FailedPrecondition, "secret endpoint updates are not enabled; set enable_secret_endpoint_updates");
        using var client = ClientTests.NewClient(invoker, "ws");

        var ex = await Assert.That(async () => await client.Secrets.SetAllowedEndpointsAsync(SecretClient.ToDomain(WireSecret()), [])).Throws<OpenShellException>();

        await Assert.That(ex!.Kind).IsEqualTo(OpenShellErrorKind.Conflict);
    }

    [Test]
    public async Task SetAllowedEndpoints_argument_validation()
    {
        using var client = ClientTests.NewClient(new FakeCallInvoker(), "ws");
        var secrets = client.Secrets;
        var read = SecretClient.ToDomain(WireSecret());

        await Assert.That(async () => await secrets.SetAllowedEndpointsAsync(null!, [])).Throws<ArgumentNullException>();
        await Assert.That(async () => await secrets.SetAllowedEndpointsAsync(read, null!)).Throws<ArgumentNullException>();
        await Assert.That(async () => await secrets.SetAllowedEndpointsAsync(read with { Name = " " }, [])).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.SetAllowedEndpointsAsync(read with { Id = "" }, [])).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.SetAllowedEndpointsAsync(read with { ResourceVersion = 0 }, [])).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.SetAllowedEndpointsAsync(read with { Workspace = "other" }, [])).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.SetAllowedEndpointsAsync(read, [""])).Throws<ArgumentException>();
    }

    [Test]
    public async Task ToString_never_prints_values()
    {
        var spec = new SecretSpec { Value = "hunter2", RefreshUse = new SecretRefreshUse(["https://idp.example.com/token"]) };
        var update = new SecretUpdate { Value = "hunter3", Labels = new Dictionary<string, string> { ["k"] = "v" } };

        await Assert.That(spec.ToString()).DoesNotContain("hunter2");
        await Assert.That(spec.ToString()).Contains("idp.example.com");
        await Assert.That(update.ToString()).DoesNotContain("hunter3");
        await Assert.That(update.ToString()).Contains("<redacted>");
        await Assert.That(new SecretUpdate { Description = "d" }.ToString()).Contains("Value = unchanged");
        await Assert.That(new SecretSpec { Value = "x" }.ToString()).Contains("RefreshUse = none");
    }

    [Test]
    public async Task Argument_validation()
    {
        using var client = ClientTests.NewClient(new FakeCallInvoker());
        var secrets = client.Secrets;

        await Assert.That(async () => await secrets.CreateAsync(" ", new SecretSpec { Value = "v" })).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.CreateAsync("s", null!)).Throws<ArgumentNullException>();
        await Assert.That(async () => await secrets.CreateAsync("s", new SecretSpec { Value = "" })).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.GetAsync(" ")).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.UpdateAsync(" ", new SecretUpdate { Value = "v" })).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.UpdateAsync("s", null!)).Throws<ArgumentNullException>();
        await Assert.That(async () => await secrets.UpdateAsync("s", new SecretUpdate())).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.UpdateAsync("s", new SecretUpdate { Value = "" })).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.DeleteAsync(" ")).Throws<ArgumentException>();
        await Assert.That(async () => await secrets.RevealAsync(" ")).Throws<ArgumentException>();
    }
}
