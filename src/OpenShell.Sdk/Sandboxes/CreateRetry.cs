// SPDX-FileCopyrightText: Copyright (c) 2026 Zoltan Csizmadia
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;

namespace OpenShell;

/// <summary>
/// Opt-in retry policy for sandbox creates (<see cref="CreateSandboxOptions.Retry"/>), as in the Rust SDK's
/// <c>create_sandbox_with_retry</c> (OpenShell v0.1.11).
/// </summary>
/// <remarks>
/// <para>
/// Only a gateway mutation-lock timeout (<see cref="OpenShellException.IsMutationLockTimeout"/>) is retried; every
/// other failure is terminal, because a create can fail after the gateway persisted it. Each retry waits the
/// gateway's suggested delay, or one second, doubling per retry up to ten seconds, plus jitter of at most half the
/// delay. A call makes at most five create attempts.
/// </para>
/// <para>
/// A named create that fails with <see cref="OpenShellErrorKind.AlreadyExists"/> looks at the sandbox holding the
/// name: one that is being deleted is waited out, then the create is retried; one that is missing permits an
/// immediate retry (up to three times in a row); a live one, or a different sandbox under the same name, surfaces the
/// conflict. A holder that is still provisioning is waited out only when an earlier attempt of the same call may have
/// created it.
/// </para>
/// <para>
/// <see cref="Budget"/> bounds the waits, not the attempt in flight: an attempt that starts as the budget runs out
/// can still wait out the gateway's own ten-second lock budget. Retries never send a request id, so durable request
/// admission cannot replay the recorded failure; setting both <see cref="CreateSandboxOptions.RequestId"/> and
/// <see cref="CreateSandboxOptions.Retry"/> is rejected.
/// </para>
/// </remarks>
public sealed record CreateRetryOptions
{
    /// <summary>Wall-clock budget for retry delays and cleanup waits. The first attempt always runs. Defaults to one minute.</summary>
    public TimeSpan Budget { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>The retry decisions of upstream <c>openshell_core::create_retry</c>, ported for exact behavior.</summary>
internal static class CreateRetryPolicy
{
    public static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxCleanupWaitDelay = TimeSpan.FromSeconds(5);
    public const int MaxCreateAttempts = 5;
    public const int MaxNotFoundRetries = 3;

    public enum CleanupPhase
    {
        Deleting,
        Provisioning,
        NotFound,
        Live,
    }

    /// <summary>The delay before the next create, or null to stop.</summary>
    public static TimeSpan? PlanRetry(TimeSpan? serverDelay, int attempt, TimeSpan waited, ulong seed, TimeSpan remainingBudget)
    {
        if (attempt >= MaxCreateAttempts)
        {
            return null;
        }

        var delay = BackoffFloor(RetryDelayFloor(serverDelay), Math.Max(attempt - 1, 0), MaxRetryDelay);
        var sleep = Add(delay, Jitter(seed, attempt, delay > waited ? delay : waited));
        return sleep <= remainingBudget ? sleep : null;
    }

    /// <summary>What to do about an <c>AlreadyExists</c> holder: a delay to wait, <see cref="TimeSpan.Zero"/> to create again, or null to stop.</summary>
    public static TimeSpan? PlanAlreadyExists(
        CleanupPhase observed,
        int notFoundRetries,
        TimeSpan? pollDelay,
        int waitAttempt,
        int attemptsMade,
        ulong seed,
        bool ownPriorAttempt)
    {
        var canCreateAgain = attemptsMade < MaxCreateAttempts;
        return observed switch
        {
            CleanupPhase.Deleting when canCreateAgain => CleanupWaitDelay(pollDelay, waitAttempt, seed),
            CleanupPhase.Provisioning when canCreateAgain && ownPriorAttempt => CleanupWaitDelay(pollDelay, waitAttempt, seed),
            CleanupPhase.NotFound when canCreateAgain && notFoundRetries < MaxNotFoundRetries => TimeSpan.Zero,
            _ => null,
        };
    }

    public static TimeSpan CleanupWaitDelay(TimeSpan? pollDelay, int waitAttempt, ulong seed)
    {
        var delay = BackoffFloor(RetryDelayFloor(pollDelay), waitAttempt, MaxCleanupWaitDelay);
        return Add(delay, Jitter(seed, waitAttempt, delay));
    }

    public static string RetryStoppedSuffix(int attempts, string? lockTimeout)
    {
        var suffix = string.Create(
            CultureInfo.InvariantCulture,
            $" (create retry stopped after {attempts} create attempt{(attempts == 1 ? "" : "s")}");
        if (lockTimeout is not null)
        {
            suffix += "; last mutation lock timeout: " + lockTimeout;
        }

        return suffix + ")";
    }

    /// <summary>A jitter seed drawn once per retrying call, so clients contending on one name spread their attempts.</summary>
    public static ulong NewSeed() => unchecked((ulong)Random.Shared.NextInt64(long.MinValue, long.MaxValue));

    internal static TimeSpan Jitter(ulong seed, int attempt, TimeSpan delay)
    {
        var bound = (ulong)(delay.Ticks / 2);
        return bound == 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)(Mix(seed ^ Mix((ulong)attempt)) % bound));
    }

    internal static TimeSpan BackoffFloor(TimeSpan @base, int step, TimeSpan cap)
    {
        var factor = 1L << Math.Min(step, 62);
        var ticks = @base.Ticks > long.MaxValue / factor ? long.MaxValue : @base.Ticks * factor;
        var ceiling = cap > @base ? cap : @base;
        return ticks < ceiling.Ticks ? TimeSpan.FromTicks(ticks) : ceiling;
    }

    private static TimeSpan RetryDelayFloor(TimeSpan? serverDelay) =>
        serverDelay is { } d && d > TimeSpan.Zero ? d : DefaultRetryDelay;

    private static TimeSpan Add(TimeSpan a, TimeSpan b) =>
        a.Ticks > long.MaxValue - b.Ticks ? TimeSpan.MaxValue : a + b;

    private static ulong Mix(ulong value)
    {
        unchecked
        {
            value += 0x9E37_79B9_7F4A_7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D0_49BB_1331_11EBUL;
            return value ^ (value >> 31);
        }
    }
}

/// <summary>The retrying create loop, shared by the gateway client and the fake.</summary>
internal static class CreateRetry
{
    /// <summary>Rejects options a retrying create cannot honor.</summary>
    public static void Validate(CreateSandboxOptions options)
    {
        if (options.Retry is not { } retry)
        {
            return;
        }

        if (!string.IsNullOrEmpty(options.RequestId))
        {
            throw new ArgumentException(
                "CreateSandboxOptions.Retry cannot be combined with RequestId: request replay would return the recorded failure instead of retrying.",
                nameof(options));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(retry.Budget, TimeSpan.Zero, "options.Retry.Budget");
    }

    /// <summary>Runs <paramref name="create"/> under <paramref name="retry"/>; <paramref name="get"/> reads the holder of <paramref name="name"/>.</summary>
    public static async ValueTask<Sandbox> RunAsync(
        string name,
        CreateRetryOptions retry,
        Func<CancellationToken, ValueTask<Sandbox>> create,
        Func<CancellationToken, ValueTask<Sandbox>> get,
        TimeProvider time,
        CancellationToken cancellationToken,
        ulong? seed = null)
    {
        var jitterSeed = seed ?? CreateRetryPolicy.NewSeed();
        var started = time.GetTimestamp();
        TimeSpan Remaining()
        {
            var left = retry.Budget - time.GetElapsedTime(started);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        var attempts = 0;
        var notFoundRetries = 0;

        // The last lock timeout annotates the surfaced failure, and its presence means a holder that is still
        // provisioning may be this call's own earlier attempt.
        OpenShellException? lockTimeout = null;

        // The id of the holder seen during the current conflict; a different id means the name changed hands.
        string? holderId = null;

        while (true)
        {
            attempts++;
            var sent = time.GetTimestamp();
            OpenShellException conflict;
            try
            {
                return await create(cancellationToken).ConfigureAwait(false);
            }
            catch (OpenShellException e) when (e.IsMutationLockTimeout)
            {
                if (CreateRetryPolicy.PlanRetry(e.RetryDelay, attempts, time.GetElapsedTime(sent), jitterSeed, Remaining()) is not { } delay)
                {
                    throw Annotate(e, attempts, lockTimeout);
                }

                await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
                if (Remaining() <= TimeSpan.Zero)
                {
                    throw Annotate(e, attempts, lockTimeout);
                }

                lockTimeout = e;
                continue;
            }
            catch (OpenShellException e) when (e.IsAlreadyExists && name.Length > 0)
            {
                conflict = e;
            }

            var pollDelay = conflict.RetryDelay;
            var waitAttempt = 0;
            while (true)
            {
                var remaining = Remaining();
                if (remaining <= TimeSpan.Zero)
                {
                    throw Annotate(conflict, attempts, lockTimeout);
                }

                Sandbox? holder = null;
                using (var budget = new CancellationTokenSource(remaining, time))
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token))
                {
                    try
                    {
                        holder = await get(linked.Token).ConfigureAwait(false);
                    }
                    catch (Exception) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                    {
                        // The read itself ran past the budget.
                        throw Annotate(conflict, attempts, lockTimeout);
                    }
                    catch (OpenShellException e) when (e.IsNotFound)
                    {
                        // Leaves holder null: the name is free.
                    }
                    catch (OpenShellException e) when (e.Kind is OpenShellErrorKind.Unavailable)
                    {
                        // A transient read failure says nothing about the holder: ask again after one poll interval.
                        var delay = CreateRetryPolicy.CleanupWaitDelay(pollDelay, waitAttempt, jitterSeed);
                        if (delay > Remaining())
                        {
                            throw Annotate(conflict, attempts, lockTimeout);
                        }

                        await Task.Delay(delay, time, cancellationToken).ConfigureAwait(false);
                        waitAttempt++;
                        continue;
                    }
                    catch (OpenShellException e)
                    {
                        // Waiting cannot resolve any other read failure; keep the AlreadyExists contract.
                        throw Stop(conflict, attempts, lockTimeout).WithMessageSuffix("; holder status unavailable: " + e.Message);
                    }
                }

                var observed = CreateRetryPolicy.CleanupPhase.NotFound;
                if (holder is not null)
                {
                    // A different id means the name changed hands; a missing id cannot identify the holder.
                    var observedId = holder.Id.Length > 0 ? holder.Id : null;
                    if (holderId is not null && observedId is not null && holderId != observedId)
                    {
                        throw Stop(conflict, attempts, lockTimeout);
                    }

                    holderId = observedId ?? holderId;
                    observed = holder.Phase switch
                    {
                        SandboxPhase.Deleting => CreateRetryPolicy.CleanupPhase.Deleting,
                        SandboxPhase.Provisioning => CreateRetryPolicy.CleanupPhase.Provisioning,
                        _ => CreateRetryPolicy.CleanupPhase.Live,
                    };
                }

                if (observed != CreateRetryPolicy.CleanupPhase.NotFound)
                {
                    notFoundRetries = 0;
                }

                var ownPriorAttempt = lockTimeout is not null;
                var plan = CreateRetryPolicy.PlanAlreadyExists(observed, notFoundRetries, pollDelay, waitAttempt, attempts, jitterSeed, ownPriorAttempt);
                if (plan is not { } wait)
                {
                    var stopped = Stop(conflict, attempts, lockTimeout);
                    throw observed == CreateRetryPolicy.CleanupPhase.Provisioning && !ownPriorAttempt
                        ? stopped.WithMessageSuffix("; the holder is still being created by another caller")
                        : stopped;
                }

                if (wait == TimeSpan.Zero)
                {
                    // The holder is gone: create again, and compare the next conflict's holder afresh.
                    if (Remaining() <= TimeSpan.Zero)
                    {
                        throw Annotate(conflict, attempts, lockTimeout);
                    }

                    notFoundRetries++;
                    holderId = null;
                    break;
                }

                if (wait > Remaining())
                {
                    throw Annotate(conflict, attempts, lockTimeout);
                }

                await Task.Delay(wait, time, cancellationToken).ConfigureAwait(false);
                waitAttempt++;
            }
        }
    }

    /// <summary>Names the attempt count, plus the last lock timeout when the surfaced failure is not one itself.</summary>
    internal static OpenShellException Annotate(OpenShellException error, int attempts, OpenShellException? lockTimeout)
    {
        var cause = error.IsMutationLockTimeout ? null : lockTimeout;
        return error.WithMessageSuffix(CreateRetryPolicy.RetryStoppedSuffix(attempts, cause?.Message));
    }

    /// <summary>A first-attempt conflict with no lock timeout is the plain "name taken" failure and stays unannotated.</summary>
    internal static OpenShellException Stop(OpenShellException error, int attempts, OpenShellException? lockTimeout)
    {
        var cause = error.IsMutationLockTimeout ? null : lockTimeout;
        return attempts <= 1 && cause is null ? error : Annotate(error, attempts, lockTimeout);
    }
}
