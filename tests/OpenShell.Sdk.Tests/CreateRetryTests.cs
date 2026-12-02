// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.Extensions.Time.Testing;
using OpenShell.Testing;
using OpenShell.Tests.Support;
using GoogleRpc = Google.Rpc;
using Wire = Openshell.V1;

namespace OpenShell.Tests;

public class CreateRetryTests
{
    private static readonly CreateSandboxOptions Retrying = new() { Retry = new CreateRetryOptions() };

    private static RpcException Rich(StatusCode code, string message, string? reason, TimeSpan? delay)
    {
        var envelope = new GoogleRpc.Status { Code = (int)code, Message = message };
        if (reason is not null)
        {
            envelope.Details.Add(Any.Pack(new GoogleRpc.ErrorInfo { Reason = reason, Domain = "openshell.nvidia.com" }));
        }

        if (delay is { } d)
        {
            envelope.Details.Add(Any.Pack(new GoogleRpc.RetryInfo { RetryDelay = Duration.FromTimeSpan(d) }));
        }

        return new RpcException(new Status(code, message), new Metadata { { "grpc-status-details-bin", envelope.ToByteArray() } });
    }

    private static RpcException LockTimeout(TimeSpan? delay = null) =>
        Rich(StatusCode.Unavailable, "gateway busy", "MUTATION_LOCK_TIMEOUT", delay ?? TimeSpan.FromMilliseconds(5));

    private static RpcException NameTaken() =>
        Rich(StatusCode.AlreadyExists, "sandbox 'sb' already exists", null, TimeSpan.FromMilliseconds(5));

    /// <summary>A gateway whose CreateSandbox and GetSandbox answer from the queues in order, repeating the last entry.</summary>
    private static FakeCallInvoker Gateway(Queue<Func<Wire.SandboxResponse>> creates, Queue<Func<Wire.SandboxResponse>>? gets = null)
    {
        static Wire.SandboxResponse Next(Queue<Func<Wire.SandboxResponse>> queue) =>
            (queue.Count > 1 ? queue.Dequeue() : queue.Peek())();

        var invoker = new FakeCallInvoker().Unary<Wire.CreateSandboxRequest, Wire.SandboxResponse>("CreateSandbox", _ => Next(creates));
        return gets is null ? invoker : invoker.Unary<Wire.GetSandboxRequest, Wire.SandboxResponse>("GetSandbox", _ => Next(gets));
    }

    private static Func<Wire.SandboxResponse> Throw(RpcException e) => () => throw e;

    private static Func<Wire.SandboxResponse> Reply(Wire.SandboxPhase phase = Wire.SandboxPhase.Ready, string id = "id-1") =>
        () => ClientTests.SandboxReply("sb", phase, id);

    [Test]
    public async Task Lock_timeouts_are_retried_without_a_request_id_until_the_create_succeeds()
    {
        var invoker = Gateway(new([Throw(LockTimeout()), Throw(LockTimeout()), Reply()]));
        using var client = ClientTests.NewClient(invoker);

        var sandbox = await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying);

        await Assert.That(sandbox.Name).IsEqualTo("sb");
        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(3);
        var requests = invoker.Calls.Where(c => c.Method == "CreateSandbox").Select(c => (Wire.CreateSandboxRequest)c.Request);
        await Assert.That(requests.All(r => r.RequestId.Length == 0)).IsTrue();
    }

    [Test]
    public async Task Plain_creates_never_retry()
    {
        var invoker = Gateway(new([Throw(LockTimeout()), Reply()]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("sb", new SandboxSpec())).Throws<OpenShellException>();

        await Assert.That(ex!.IsMutationLockTimeout).IsTrue();
        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(1);
    }

    [Test]
    public async Task Other_failures_are_terminal_even_when_unavailable()
    {
        var invoker = Gateway(new([Throw(Rich(StatusCode.Unavailable, "db down", "DATABASE_UNAVAILABLE", TimeSpan.FromMilliseconds(5))), Reply()]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying)).Throws<OpenShellException>();

        await Assert.That(ex!.IsMutationLockTimeout).IsFalse();
        await Assert.That(ex.Message).IsEqualTo("db down");
        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(1);
    }

    [Test]
    public async Task A_call_makes_at_most_five_create_attempts()
    {
        var invoker = Gateway(new([Throw(LockTimeout())]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying)).Throws<OpenShellException>();

        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(CreateRetryPolicy.MaxCreateAttempts);
        await Assert.That(ex!.IsMutationLockTimeout).IsTrue();
        await Assert.That(ex.ErrorInfo!.Reason).IsEqualTo("MUTATION_LOCK_TIMEOUT");
        await Assert.That(ex.GrpcStatusCode).IsEqualTo(StatusCode.Unavailable);
        await Assert.That(ex.Message).IsEqualTo("gateway busy (create retry stopped after 5 create attempts)");
    }

    [Test]
    public async Task A_zero_budget_runs_one_attempt()
    {
        var invoker = Gateway(new([Throw(LockTimeout()), Reply()]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync(
            "sb", new SandboxSpec(), new CreateSandboxOptions { Retry = new CreateRetryOptions { Budget = TimeSpan.Zero } })).Throws<OpenShellException>();

        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(1);
        await Assert.That(ex!.Message).IsEqualTo("gateway busy (create retry stopped after 1 create attempt)");
    }

    [Test]
    public async Task A_holder_being_deleted_is_waited_out()
    {
        var invoker = Gateway(
            new([Throw(NameTaken()), Reply()]),
            new([Reply(Wire.SandboxPhase.Deleting), Throw(new RpcException(new Status(StatusCode.NotFound, "gone")))]));
        using var client = ClientTests.NewClient(invoker);

        var sandbox = await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying);

        await Assert.That(sandbox.Name).IsEqualTo("sb");
        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(2);
        await Assert.That(invoker.CountOf("GetSandbox")).IsEqualTo(2);
    }

    [Test]
    public async Task A_live_holder_surfaces_the_plain_conflict()
    {
        var invoker = Gateway(new([Throw(NameTaken())]), new([Reply()]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying)).Throws<OpenShellException>();

        await Assert.That(ex!.IsAlreadyExists).IsTrue();
        await Assert.That(ex.Message).IsEqualTo("sandbox 'sb' already exists");
        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(1);
    }

    [Test]
    public async Task A_holder_another_caller_is_provisioning_is_not_waited_for()
    {
        var invoker = Gateway(new([Throw(NameTaken())]), new([Reply(Wire.SandboxPhase.Provisioning)]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying)).Throws<OpenShellException>();

        await Assert.That(ex!.IsAlreadyExists).IsTrue();
        await Assert.That(ex.Message).EndsWith("; the holder is still being created by another caller");
        await Assert.That(invoker.CountOf("GetSandbox")).IsEqualTo(1);
    }

    [Test]
    public async Task A_provisioning_holder_after_a_lock_timeout_is_waited_out()
    {
        var invoker = Gateway(
            new([Throw(LockTimeout()), Throw(NameTaken())]),
            new([Reply(Wire.SandboxPhase.Provisioning), Reply(Wire.SandboxPhase.Ready)]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying)).Throws<OpenShellException>();

        // The holder became live, so the name is taken; the lock timeout that may have created it is named.
        await Assert.That(ex!.IsAlreadyExists).IsTrue();
        await Assert.That(ex.Message).IsEqualTo(
            "sandbox 'sb' already exists (create retry stopped after 2 create attempts; last mutation lock timeout: gateway busy)");
        await Assert.That(invoker.CountOf("GetSandbox")).IsEqualTo(2);
    }

    [Test]
    public async Task A_same_name_replacement_is_not_followed()
    {
        var invoker = Gateway(
            new([Throw(NameTaken())]),
            new([Reply(Wire.SandboxPhase.Deleting, "id-1"), Reply(Wire.SandboxPhase.Deleting, "id-2")]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying)).Throws<OpenShellException>();

        await Assert.That(ex!.IsAlreadyExists).IsTrue();
        await Assert.That(invoker.CountOf("GetSandbox")).IsEqualTo(2);
        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(1);
    }

    [Test]
    public async Task A_failed_holder_read_keeps_the_conflict_and_names_the_read_error()
    {
        var invoker = Gateway(new([Throw(NameTaken())]), new([Throw(new RpcException(new Status(StatusCode.PermissionDenied, "no read")))]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying)).Throws<OpenShellException>();

        await Assert.That(ex!.IsAlreadyExists).IsTrue();
        await Assert.That(ex.Message).IsEqualTo("sandbox 'sb' already exists; holder status unavailable: no read");
    }

    [Test]
    public async Task A_missing_holder_is_retried_at_most_three_times_in_a_row()
    {
        var invoker = Gateway(new([Throw(NameTaken())]), new([Throw(new RpcException(new Status(StatusCode.NotFound, "gone")))]));
        using var client = ClientTests.NewClient(invoker);

        var ex = await Assert.That(async () => await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying)).Throws<OpenShellException>();

        await Assert.That(ex!.IsAlreadyExists).IsTrue();
        await Assert.That(invoker.CountOf("CreateSandbox")).IsEqualTo(1 + CreateRetryPolicy.MaxNotFoundRetries);
        await Assert.That(ex.Message).EndsWith("(create retry stopped after 4 create attempts)");
    }

    [Test]
    public async Task An_unnamed_create_never_waits_on_a_conflict()
    {
        var invoker = Gateway(new([Throw(NameTaken())]), new([Reply()]));
        using var client = ClientTests.NewClient(invoker);

        await Assert.That(async () => await client.Sandboxes.CreateAsync(null, new SandboxSpec(), Retrying)).Throws<OpenShellException>();

        await Assert.That(invoker.CountOf("GetSandbox")).IsEqualTo(0);
    }

    [Test]
    public async Task Retry_rejects_a_request_id_and_a_negative_budget()
    {
        using var client = ClientTests.NewClient(Gateway(new([Reply()])));

        await Assert.That(async () => await client.Sandboxes.CreateAsync(
            "sb", new SandboxSpec(), Retrying with { RequestId = "rid" })).Throws<ArgumentException>();
        await Assert.That(async () => await client.Sandboxes.CreateFromTemplateAsync(
            "sb", "tpl", options: new CreateSandboxOptions { Retry = new CreateRetryOptions { Budget = TimeSpan.FromSeconds(-1) } })).Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task Mutation_lock_timeout_matches_only_the_unavailable_reason()
    {
        await Assert.That(OpenShellException.FromRpc(LockTimeout()).IsMutationLockTimeout).IsTrue();
        await Assert.That(OpenShellException.FromRpc(Rich(StatusCode.Unavailable, "busy", "MUTATION_LOCK_TIMEOUT", null)).IsMutationLockTimeout).IsTrue();
        await Assert.That(OpenShellException.FromRpc(Rich(StatusCode.Aborted, "busy", "MUTATION_LOCK_TIMEOUT", null)).IsMutationLockTimeout).IsFalse();
        await Assert.That(OpenShellException.FromRpc(new RpcException(new Status(StatusCode.Unavailable, "busy"))).IsMutationLockTimeout).IsFalse();
        await Assert.That(FakeGateway.MutationLockTimeout(TimeSpan.FromSeconds(2)).IsMutationLockTimeout).IsTrue();
        await Assert.That(FakeGateway.MutationLockTimeout(TimeSpan.FromSeconds(2)).RetryDelay).IsEqualTo(TimeSpan.FromSeconds(2));
        await Assert.That(new CreateRetryOptions().Budget).IsEqualTo(TimeSpan.FromMinutes(1));
    }

    [Test]
    public async Task Retry_delays_stay_between_the_doubling_floor_and_the_jitter_bound()
    {
        var delay = TimeSpan.FromMilliseconds(400);
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var floor = delay * (1 << (attempt - 1));
            var wait = CreateRetryPolicy.PlanRetry(delay, attempt, TimeSpan.Zero, 11, TimeSpan.FromMinutes(1));
            await Assert.That(wait).IsNotNull();
            await Assert.That(wait!.Value).IsGreaterThanOrEqualTo(floor);
            await Assert.That(wait.Value).IsLessThanOrEqualTo(floor + (floor / 2));
        }

        await Assert.That(CreateRetryPolicy.PlanRetry(null, 1, TimeSpan.Zero, 7, TimeSpan.FromMinutes(1))!.Value).IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(CreateRetryPolicy.PlanRetry(TimeSpan.Zero, 1, TimeSpan.Zero, 7, TimeSpan.FromMinutes(1))!.Value).IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(CreateRetryPolicy.PlanRetry(TimeSpan.FromSeconds(1), CreateRetryPolicy.MaxCreateAttempts, TimeSpan.Zero, 7, TimeSpan.FromMinutes(1))).IsNull();
        await Assert.That(CreateRetryPolicy.PlanRetry(TimeSpan.FromSeconds(1), 1, TimeSpan.Zero, 7, TimeSpan.Zero)).IsNull();

        // The ten-second ceiling caps the doubling; a larger server delay stays binding.
        await Assert.That(CreateRetryPolicy.BackoffFloor(TimeSpan.FromSeconds(1), 10, CreateRetryPolicy.MaxRetryDelay)).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(CreateRetryPolicy.BackoffFloor(TimeSpan.FromSeconds(30), 3, CreateRetryPolicy.MaxRetryDelay)).IsEqualTo(TimeSpan.FromSeconds(30));
        await Assert.That(CreateRetryPolicy.BackoffFloor(TimeSpan.MaxValue, 70, CreateRetryPolicy.MaxRetryDelay)).IsEqualTo(TimeSpan.MaxValue);
        await Assert.That(CreateRetryPolicy.CleanupWaitDelay(null, 10, 3)).IsLessThanOrEqualTo(TimeSpan.FromSeconds(7.5));
    }

    [Test]
    public async Task Jitter_is_seeded_and_spreads_contending_clients()
    {
        var delay = TimeSpan.FromSeconds(10);
        await Assert.That(CreateRetryPolicy.Jitter(7, 2, delay)).IsEqualTo(CreateRetryPolicy.Jitter(7, 2, delay));
        var spread = Enumerable.Range(0, 64).Select(s => CreateRetryPolicy.Jitter((ulong)s, 0, delay)).ToHashSet();
        await Assert.That(spread.Count).IsGreaterThan(1);
        await Assert.That(spread.Max()).IsLessThanOrEqualTo(delay / 2);
        await Assert.That(CreateRetryPolicy.Jitter(7, 0, TimeSpan.Zero)).IsEqualTo(TimeSpan.Zero);
        await Assert.That(Enumerable.Range(0, 8).Select(_ => CreateRetryPolicy.NewSeed()).Distinct().Count()).IsGreaterThan(1);
    }

    [Test]
    public async Task Already_exists_plans_follow_the_holder_phase()
    {
        var own = CreateRetryPolicy.PlanAlreadyExists(CreateRetryPolicy.CleanupPhase.Provisioning, 0, null, 0, 1, 1, ownPriorAttempt: true);
        var other = CreateRetryPolicy.PlanAlreadyExists(CreateRetryPolicy.CleanupPhase.Provisioning, 0, null, 0, 1, 1, ownPriorAttempt: false);
        var deleting = CreateRetryPolicy.PlanAlreadyExists(CreateRetryPolicy.CleanupPhase.Deleting, 0, null, 0, 1, 1, false);
        var capped = CreateRetryPolicy.PlanAlreadyExists(CreateRetryPolicy.CleanupPhase.Deleting, 0, null, 0, CreateRetryPolicy.MaxCreateAttempts, 1, false);
        var gone = CreateRetryPolicy.PlanAlreadyExists(CreateRetryPolicy.CleanupPhase.NotFound, 0, null, 0, 1, 1, false);
        var goneTooOften = CreateRetryPolicy.PlanAlreadyExists(CreateRetryPolicy.CleanupPhase.NotFound, CreateRetryPolicy.MaxNotFoundRetries, null, 0, 1, 1, false);
        var live = CreateRetryPolicy.PlanAlreadyExists(CreateRetryPolicy.CleanupPhase.Live, 0, null, 0, 1, 1, true);

        await Assert.That(own!.Value).IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(other).IsNull();
        await Assert.That(deleting!.Value).IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(capped).IsNull();
        await Assert.That(gone).IsEqualTo(TimeSpan.Zero);
        await Assert.That(goneTooOften).IsNull();
        await Assert.That(live).IsNull();
        await Assert.That(CreateRetryPolicy.RetryStoppedSuffix(1, null)).IsEqualTo(" (create retry stopped after 1 create attempt)");
    }

    [Test]
    public async Task The_fake_retries_injected_lock_timeouts()
    {
        using var client = new FakeOpenShellClient();
        client.Gateway.FailNext("Sandboxes.Create", FakeGateway.MutationLockTimeout(TimeSpan.FromMilliseconds(5)), times: 2);

        var sandbox = await client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying);

        await Assert.That(sandbox.Name).IsEqualTo("sb");
        await Assert.That(client.Gateway.Calls.Count(c => c.Operation == "Sandboxes.Create")).IsEqualTo(3);
        await Assert.That(async () => await client.Sandboxes.CreateAsync("x", new SandboxSpec(), Retrying with { RequestId = "r" })).Throws<ArgumentException>();
    }

    [Test]
    public async Task The_fake_waits_out_a_holder_being_deleted()
    {
        var time = new FakeTimeProvider();
        using var client = new FakeOpenShellClient(new FakeGatewayOptions { TimeProvider = time, DeletionDelay = TimeSpan.FromSeconds(3) });
        var old = await client.Sandboxes.CreateAsync("sb", new SandboxSpec());
        await client.Sandboxes.DeleteAsync("sb");

        var create = client.Sandboxes.CreateAsync("sb", new SandboxSpec(), Retrying).AsTask();
        for (var i = 0; i < 200 && !create.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(1);
        }

        var sandbox = await create;
        await Assert.That(sandbox.Id).IsNotEqualTo(old.Id);
        await Assert.That(client.Gateway.Calls.Count(c => c.Operation == "Sandboxes.Create")).IsEqualTo(3);
    }
}
