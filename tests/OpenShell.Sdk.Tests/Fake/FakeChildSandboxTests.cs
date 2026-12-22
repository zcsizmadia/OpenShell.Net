// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using OpenShell.Testing;
using WireSandbox = Openshell.Sandbox.V1;

namespace OpenShell.Tests;

/// <summary>The fake's model of child sandboxes (v0.1.14).</summary>
public class FakeChildSandboxTests
{
    private static CreateSandboxOptions Under(string parent) => new() { Parent = parent };

    private static async Task<OpenShellException> Reject(Func<Task> action) =>
        (await Assert.That(action).Throws<OpenShellException>())!;

    private static WireSandbox.SandboxPolicy PolicyWith(string rule)
    {
        var policy = new WireSandbox.SandboxPolicy();
        policy.NetworkPolicies.Add(rule, new WireSandbox.NetworkPolicyRule { Name = rule });
        return policy;
    }

    private static async Task<IReadOnlyList<string>> RulesAsync(FakeOpenShellClient client, string sandbox) =>
        [.. (await client.Config.GetSandboxAsync(sandbox)).Policy!.NetworkPolicies.Keys];

    /// <summary>A parent with two providers and a policy.</summary>
    private static async Task<FakeOpenShellClient> WithLeadAsync(FakeGatewayOptions? options = null)
    {
        var client = FakeCoreTests.New(options);
        foreach (var provider in new[] { "p1", "p2", "other" })
        {
            await client.Providers.CreateAsync(new Provider { Name = provider, Type = "generic" });
        }

        await client.Sandboxes.CreateAsync("lead", new SandboxSpec { Image = "img", Providers = ["p1", "p2"], Policy = PolicyWith("api") });
        return client;
    }

    [Test]
    public async Task A_child_gets_its_parents_policy_and_providers_and_is_listed_under_it()
    {
        using var client = await WithLeadAsync();
        var lead = await client.Sandboxes.GetAsync("lead");

        var all = await client.Sandboxes.CreateAsync("all", FakeCoreTests.Spec(), Under("lead"));
        await client.Sandboxes.CreateAsync("some", new SandboxSpec { Image = "img", Providers = ["p2"] }, Under("lead"));
        await client.Sandboxes.CreateAsync("unrelated", FakeCoreTests.Spec());

        await Assert.That(all.Parent).IsEqualTo(new SandboxParent("lead", lead.Id));
        await Assert.That(lead.Parent).IsNull();
        await Assert.That(await RulesAsync(client, "all")).IsEquivalentTo(new[] { "api" });
        await Assert.That((await client.Sandboxes.List(new ListOptions { Parent = "lead" }).ToListAsync()).Select(s => s.Name)).IsEquivalentTo(new[] { "all", "some" });
        await Assert.That(await client.Sandboxes.ListIdsAsync(new ListOptions { Parent = "lead" })).Contains(all.Id);
        await Assert.That((await client.SandboxProviders.List("all").ToListAsync()).Select(p => p.Name)).IsEquivalentTo(new[] { "p1", "p2" });
        await Assert.That((await client.SandboxProviders.List("some").ToListAsync()).Select(p => p.Name)).IsEquivalentTo(new[] { "p2" });
    }

    [Test]
    public async Task Creates_that_break_the_parent_rules_are_refused()
    {
        using var client = await WithLeadAsync(new FakeGatewayOptions { DeletionDelay = TimeSpan.FromHours(1) });
        await client.Sandboxes.CreateAsync("child", FakeCoreTests.Spec(), Under("lead"));
        await client.Sandboxes.CreateAsync("leaving", FakeCoreTests.Spec());
        await client.Sandboxes.DeleteAsync("leaving");

        var missing = await Reject(() => client.Sandboxes.CreateAsync("x", FakeCoreTests.Spec(), Under("nope")).AsTask());
        var nested = await Reject(() => client.Sandboxes.CreateAsync("x", FakeCoreTests.Spec(), Under("child")).AsTask());
        var deleting = await Reject(() => client.Sandboxes.CreateAsync("x", FakeCoreTests.Spec(), Under("leaving")).AsTask());
        var policy = await Reject(() => client.Sandboxes.CreateAsync("x", new SandboxSpec { Image = "img", Policy = PolicyWith("own") }, Under("lead")).AsTask());
        var provider = await Reject(() => client.Sandboxes.CreateAsync("x", new SandboxSpec { Image = "img", Providers = ["other"] }, Under("lead")).AsTask());

        await Assert.That(missing.IsNotFound).IsTrue();
        await Assert.That(nested.IsConflict).IsTrue();
        await Assert.That(deleting.IsConflict).IsTrue();
        await Assert.That(policy.Kind).IsEqualTo(OpenShellErrorKind.InvalidArgument);
        await Assert.That(provider.IsConflict).IsTrue();
        await Assert.That(() => client.Sandboxes.List(new ListOptions { Parent = "lead", AllWorkspaces = true })).Throws<ArgumentException>();
    }

    [Test]
    public async Task A_childs_policy_follows_its_parent_and_cannot_be_changed()
    {
        using var client = await WithLeadAsync();
        await client.Sandboxes.CreateAsync("child", FakeCoreTests.Spec(), Under("lead"));

        await client.Config.SetPolicyAsync("lead", PolicyWith("web"));
        var set = await Reject(() => client.Config.SetPolicyAsync("child", PolicyWith("own")).AsTask());
        client.Gateway.ProposeChunk("child", "own", new WireSandbox.NetworkPolicyRule { Name = "own" });
        var approve = await Reject(() => client.Policy.ApproveAllAsync("child").AsTask());

        await Assert.That(await RulesAsync(client, "child")).IsEquivalentTo(new[] { "web" });
        await Assert.That(set.IsConflict).IsTrue();
        await Assert.That(approve.IsConflict).IsTrue();
    }

    [Test]
    public async Task A_child_only_has_providers_its_parent_has()
    {
        using var client = await WithLeadAsync();
        await client.Sandboxes.CreateAsync("child", FakeCoreTests.Spec(), Under("lead"));

        var attach = await Reject(() => client.SandboxProviders.AttachAsync("child", "other").AsTask());
        await client.SandboxProviders.DetachAsync("lead", "p1");
        await client.SandboxProviders.AttachAsync("lead", "p1");
        var afterDetach = await client.SandboxProviders.List("child").ToListAsync();
        await client.SandboxProviders.AttachAsync("child", "p1");

        await Assert.That(attach.IsConflict).IsTrue();
        await Assert.That(afterDetach.Select(p => p.Name)).IsEquivalentTo(new[] { "p2" });
        await Assert.That((await client.SandboxProviders.List("child").ToListAsync()).Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_parent_is_deleted_after_its_children()
    {
        using var client = await WithLeadAsync();
        await client.Sandboxes.CreateAsync("child", FakeCoreTests.Spec(), Under("lead"));

        var refused = await Reject(() => client.Sandboxes.DeleteAsync("lead").AsTask());
        await client.Sandboxes.DeleteAsync("child");
        var deleted = await client.Sandboxes.DeleteAsync("lead");

        await Assert.That(refused.IsConflict).IsTrue();
        await Assert.That(deleted.IsComplete).IsTrue();
    }

    [Test]
    public async Task Parents_are_refused_when_child_sandboxes_are_off()
    {
        using var client = await WithLeadAsync(new FakeGatewayOptions { ChildSandboxesEnabled = false });

        var create = await Reject(() => client.Sandboxes.CreateAsync("child", FakeCoreTests.Spec(), Under("lead")).AsTask());
        var list = await Reject(() => client.Sandboxes.List(new ListOptions { Parent = "lead" }).ToListAsync().AsTask());

        await Assert.That(create.IsConflict).IsTrue();
        await Assert.That(list.IsConflict).IsTrue();
    }

    [Test]
    public async Task Scripted_exec_timeouts_reach_every_exec_shape()
    {
        using var client = FakeCoreTests.New();
        await client.Sandboxes.CreateAsync("sb", FakeCoreTests.Spec());
        client.Gateway.OnExec(_ => new FakeExecScript(124) { TimedOut = true });

        var run = await client.Exec.RunAsync("sb", ["sleep", "60"]);
        var streamed = new List<ExecEvent>();
        await foreach (var e in client.Exec.StreamAsync("sb", ["sleep", "60"]))
        {
            streamed.Add(e);
        }

        await using var session = await client.Exec.InteractiveAsync("sb", ["sleep", "60"], 80, 24);
        await foreach (var e in session.ReadEventsAsync())
        {
            streamed.Add(e);
        }

        await Assert.That(run.TimedOut).IsTrue();
        await Assert.That(streamed.OfType<ExecExit>().Select(x => x.TimedOut)).IsEquivalentTo(new[] { true, true });
    }
}
