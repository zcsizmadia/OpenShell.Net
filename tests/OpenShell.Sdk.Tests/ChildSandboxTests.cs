// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using Grpc.Core;
using OpenShell.Tests.Support;
using Wire = Openshell.V1;

namespace OpenShell.Tests;

/// <summary>Child sandboxes (v0.1.14, upstream PR 5641, experimental).</summary>
public class ChildSandboxTests
{
    private static readonly Wire.SandboxParent Lead = new() { Name = "lead", Id = "id-lead" };

    private static readonly SandboxSpec Spec = new() { Image = "img" };

    private static Wire.SandboxResponse ChildReply()
    {
        var reply = ClientTests.SandboxReply("reviewer", Wire.SandboxPhase.Provisioning, "id-child", "ws");
        reply.Sandbox.Parent = Lead;
        return reply;
    }

    [Test]
    public async Task Create_checks_parent_support_then_sends_the_parent()
    {
        var invoker = new FakeCallInvoker()
            .Unary<Wire.ListSandboxesRequest, Wire.ListSandboxesResponse>("ListSandboxes", _ => new Wire.ListSandboxesResponse { Parent = Lead })
            .Unary<Wire.CreateSandboxRequest, Wire.SandboxResponse>("CreateSandbox", _ => ChildReply());
        using var client = ClientTests.NewClient(invoker, "ws");

        var child = await client.Sandboxes.CreateAsync("reviewer", Spec, new CreateSandboxOptions { Parent = "lead" });

        await Assert.That(invoker.Calls.Select(c => c.Method)).IsEquivalentTo(new[] { "ListSandboxes", "CreateSandbox" });
        var check = (Wire.ListSandboxesRequest)invoker.Calls[0].Request;
        await Assert.That(check.Parent).IsEqualTo("lead");
        await Assert.That(check.PageSize).IsEqualTo(1);
        await Assert.That(check.WorkspaceScope.Workspace).IsEqualTo("ws");
        await Assert.That(((Wire.CreateSandboxRequest)invoker.Calls[1].Request).Parent).IsEqualTo("lead");
        await Assert.That(child.Parent).IsEqualTo(new SandboxParent("lead", "id-lead"));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Create_under_a_parent_sends_nothing_to_a_gateway_that_ignores_parents(bool retry)
    {
        var invoker = new FakeCallInvoker()
            .Unary<Wire.ListSandboxesRequest, Wire.ListSandboxesResponse>("ListSandboxes", _ => new Wire.ListSandboxesResponse())
            .Unary<Wire.CreateSandboxRequest, Wire.SandboxResponse>("CreateSandbox", _ => ClientTests.SandboxReply("reviewer"));
        using var client = ClientTests.NewClient(invoker);
        var options = new CreateSandboxOptions { Parent = "lead", Retry = retry ? new CreateRetryOptions() : null };

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("reviewer", Spec, options)).Throws<OpenShellException>();

        await Assert.That(ex!.Kind).IsEqualTo(OpenShellErrorKind.Unimplemented);
        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(0);
    }

    [Test]
    [Arguments(StatusCode.FailedPrecondition, OpenShellErrorKind.Conflict)]
    [Arguments(StatusCode.NotFound, OpenShellErrorKind.NotFound)]
    public async Task Create_reports_why_the_parent_was_refused(StatusCode code, OpenShellErrorKind kind)
    {
        var invoker = new FakeCallInvoker().Throws<Wire.ListSandboxesRequest, Wire.ListSandboxesResponse>("ListSandboxes", code, "refused");
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("reviewer", Spec, new CreateSandboxOptions { Parent = "lead" }))
            .Throws<OpenShellException>();

        await Assert.That(ex!.Kind).IsEqualTo(kind);
        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(0);
    }

    [Test]
    public async Task Create_without_a_parent_sends_only_the_create()
    {
        var invoker = new FakeCallInvoker().Unary<Wire.CreateSandboxRequest, Wire.SandboxResponse>("CreateSandbox", _ => ClientTests.SandboxReply("sb"));
        using var client = ClientTests.NewClient(invoker);

        var sandbox = await client.Sandboxes.CreateAsync("sb", Spec);

        await Assert.That(sandbox.Parent).IsNull();
        await Assert.That(((Wire.CreateSandboxRequest)invoker.Calls.Single().Request).Parent).IsEmpty();
    }

    [Test]
    public async Task List_filters_by_parent()
    {
        var invoker = new FakeCallInvoker().Unary<Wire.ListSandboxesRequest, Wire.ListSandboxesResponse>(
            "ListSandboxes", _ => new Wire.ListSandboxesResponse { Parent = Lead, Sandboxes = { ChildReply().Sandbox } });
        using var client = ClientTests.NewClient(invoker);

        var children = await client.Sandboxes.List(new ListOptions { Parent = "lead" }).ToListAsync();

        await Assert.That(((Wire.ListSandboxesRequest)invoker.Calls.Single().Request).Parent).IsEqualTo("lead");
        await Assert.That(children.Single().Parent!.Id).IsEqualTo("id-lead");
    }

    [Test]
    public async Task List_by_parent_fails_when_the_gateway_ignored_the_filter()
    {
        var invoker = new FakeCallInvoker().Unary<Wire.ListSandboxesRequest, Wire.ListSandboxesResponse>(
            "ListSandboxes", _ => new Wire.ListSandboxesResponse { Sandboxes = { ClientTests.SandboxReply("unrelated").Sandbox } });
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.ListIdsAsync(new ListOptions { Parent = "lead" })).Throws<OpenShellException>();

        await Assert.That(ex!.Kind).IsEqualTo(OpenShellErrorKind.Unimplemented);
    }

    [Test]
    public async Task List_by_parent_needs_one_workspace()
    {
        using var client = ClientTests.NewClient(new FakeCallInvoker());

        await Assert.That(() => client.Sandboxes.List(new ListOptions { Parent = "lead", AllWorkspaces = true })).Throws<ArgumentException>();
    }
}
