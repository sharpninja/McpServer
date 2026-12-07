using QBrainAi.Support.Mcp.Models;
using QBrainAi.Support.Mcp.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Services;

/// <summary>
/// TEST-MCP-QBEXEC-003: Verifies inter-brain interactions are written to the session log in full text with secret
/// redaction, that logging is a no-op without session/turn context, and that append failures never propagate
/// (FR-MCP-QBEXEC-003).
/// </summary>
/// <remarks>
/// Requirement coverage named by requirement evidence: FR-MCP-QBEXEC-001 (its fifth criterion, which carries no criterion id).
/// <list type="table">
/// <listheader><term>Date</term><description>Requirements; AC; change and reason</description></listheader>
/// <item><term>2026-11-06</term><description>FR-MCP-QBEXEC-001 (criterion without an id): cites the criterion whose evidence names this class, so the evidence no longer names the test (operator: "Must be fixed.").</description></item>
/// </list>
/// </remarks>
public sealed class BrainInteractionSessionLoggerTests
{
    private readonly ISessionLogService _sessionLog = Substitute.For<ISessionLogService>();

    private BrainInteractionSessionLogger CreateSut()
        => new(_sessionLog, NullLogger<BrainInteractionSessionLogger>.Instance);

    /// <summary>A brain interaction appends the full prompt and full output as two dialog items.</summary>
    [Fact]
    public async Task Log_AppendsFullPromptAndOutput()
    {
        _sessionLog.AppendProcessingDialogAsync("QBAgent", "S", "T", Arg.Any<IReadOnlyList<ProcessingDialogItemDto>>(), Arg.Any<CancellationToken>())
            .Returns(2);
        var sut = CreateSut();

        await sut.LogInteractionAsync("QBAgent", "S", "T", "Creativity", "the full prompt", "the full output", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

        await _sessionLog.Received(1).AppendProcessingDialogAsync(
            "QBAgent", "S", "T",
            Arg.Is<IReadOnlyList<ProcessingDialogItemDto>>(items =>
                items != null
                && items.Count == 2
                && items[0].Content!.Contains("the full prompt", StringComparison.Ordinal)
                && items[1].Content!.Contains("the full output", StringComparison.Ordinal)
                && items[0].Content!.Contains("Creativity", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>()).ConfigureAwait(true);
    }

    /// <summary>FR-MCP-QBEXEC-001 AC-5: an internal-tool failure is appended through ISessionLogService.</summary>
    [Fact]
    public async Task LogInternalToolFailure_AppendsDialogViaSessionLog()
    {
        _sessionLog.AppendProcessingDialogAsync("QBAgent", "S", "T", Arg.Any<IReadOnlyList<ProcessingDialogItemDto>>(), Arg.Any<CancellationToken>())
            .Returns(1);
        var sut = CreateSut();

        await sut.LogInternalToolFailureAsync("QBAgent", "S", "T", "mcp_todo_update", "transaction rejected", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

        await _sessionLog.Received(1).AppendProcessingDialogAsync(
            "QBAgent", "S", "T",
            Arg.Is<IReadOnlyList<ProcessingDialogItemDto>>(items =>
                items != null
                && items.Count == 1
                && items[0].Content!.Contains("mcp_todo_update", StringComparison.Ordinal)
                && items[0].Content!.Contains("transaction rejected", StringComparison.Ordinal)
                && string.Equals(items[0].Category, "error", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>()).ConfigureAwait(true);
    }

    /// <summary>Without session/turn context, nothing is appended.</summary>
    [Fact]
    public async Task Log_NoSessionContext_NoOps()
    {
        var sut = CreateSut();

        await sut.LogInteractionAsync("QBAgent", sessionId: null, turnId: "T", "Left", "p", "o", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        await sut.LogInteractionAsync("QBAgent", "S", turnId: " ", "Left", "p", "o", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

        await _sessionLog.DidNotReceive().AppendProcessingDialogAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<IReadOnlyList<ProcessingDialogItemDto>>(), Arg.Any<CancellationToken>()).ConfigureAwait(true);
    }

    /// <summary>Secrets in the prompt/output are redacted before logging.</summary>
    [Fact]
    public async Task Log_RedactsSecrets()
    {
        _sessionLog.AppendProcessingDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<ProcessingDialogItemDto>>(), Arg.Any<CancellationToken>())
            .Returns(2);
        var sut = CreateSut();

        await sut.LogInteractionAsync("QBAgent", "S", "T", "Left", "auth Bearer abc123XYZ.def trailing", "x", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

        await _sessionLog.Received(1).AppendProcessingDialogAsync(
            "QBAgent", "S", "T",
            Arg.Is<IReadOnlyList<ProcessingDialogItemDto>>(items =>
                items != null
                && items[0].Content!.Contains("[REDACTED]", StringComparison.Ordinal)
                && !items[0].Content!.Contains("abc123XYZ", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>()).ConfigureAwait(true);
    }

    /// <summary>An append failure is swallowed so orchestration is never interrupted.</summary>
    [Fact]
    public async Task Log_WhenAppendThrows_DoesNotPropagate()
    {
        _sessionLog.AppendProcessingDialogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<ProcessingDialogItemDto>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("turn not found"));
        var sut = CreateSut();

        await sut.LogInteractionAsync("QBAgent", "S", "T", "Left", "p", "o", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        // No exception thrown = pass.
    }

    /// <summary>Redact replaces bearer tokens and api keys.</summary>
    [Fact]
    public void Redact_RemovesBearerAndApiKey()
    {
        Assert.Equal("Bearer [REDACTED]", BrainInteractionSessionLogger.Redact("Bearer abc.def-123"));
        Assert.DoesNotContain("secretvalue123", BrainInteractionSessionLogger.Redact("api_key: secretvalue123"), StringComparison.Ordinal);
    }
}

/// <summary>Proves the concurrent dialog assertion accepts both role pairs and rejects a dropped pair.</summary>
/// <remarks>2026-12-07, FR-MCP-QBEXEC-003 ac-1, TR-MCP-QBEXEC-003, TEST-MCP-QBEXEC-003 ac-1.</remarks>
public sealed class BrainInteractionSessionLoggerConcurrencyMockTests
{
    /// <summary>A single active writer preserves both pairs, while overlapping writes lose one.</summary>
    [Fact]
    public async Task ConcurrentRoleAssertionRejectsLostDialog()
    {
        var complete = await BrainInteractionDialogConcurrencyFixture.ObserveAsync(
            store => CreateScriptedWriter(store, serialize: true));
        BrainInteractionDialogConcurrencyFixture.AssertComplete(complete);

        var incomplete = await BrainInteractionDialogConcurrencyFixture.ObserveAsync(
            store => CreateScriptedWriter(store, serialize: false));
        Assert.Equal(2, incomplete.Length);
        Assert.Throws<Xunit.Sdk.EqualException>(() => BrainInteractionDialogConcurrencyFixture.AssertComplete(incomplete));
    }

    private static Func<string, CancellationToken, Task> CreateScriptedWriter(ISessionLogService store, bool serialize)
    {
        var preceding = Task.CompletedTask;
        return (role, ct) =>
        {
            var write = AppendScriptedRoleAsync(serialize ? preceding : Task.CompletedTask, store, role, ct);
            preceding = write;
            return write;
        };
    }

    private static async Task AppendScriptedRoleAsync(Task preceding, ISessionLogService store, string role, CancellationToken ct)
    {
        await preceding.ConfigureAwait(false);
        try
        {
            await store.AppendProcessingDialogAsync("QBAgent", "S", "T",
            [
                new() { Content = $"[{role}] prompt:\n{role} input" },
                new() { Content = $"[{role}] output:\n{role} answer" },
            ], ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // The scripted writer continues when the shared backend rejects an overlapping append.
        }
    }
}

/// <summary>Binds the concurrent prompt and output assertions to the request-scoped logger.</summary>
/// <remarks>2026-12-07, FR-MCP-QBEXEC-003 ac-1, TR-MCP-QBEXEC-003, TEST-MCP-QBEXEC-003 ac-1.</remarks>
public sealed class BrainInteractionSessionLoggerConcurrencyBindingTests
{
    /// <summary>Retains both role pairs when two provider calls complete during the same turn.</summary>
    [Fact]
    public async Task ConcurrentRolesPersistBothPairs()
    {
        var dialog = await BrainInteractionDialogConcurrencyFixture.ObserveAsync(store =>
        {
            var logger = new BrainInteractionSessionLogger(store, NullLogger<BrainInteractionSessionLogger>.Instance);
            return (role, ct) => logger.LogInteractionAsync("QBAgent", "S", "T", role, role + " input", role + " answer", ct);
        });

        BrainInteractionDialogConcurrencyFixture.AssertComplete(dialog);
    }
}

/// <summary>Holds the first append open while a second role attempts to log to the same turn.</summary>
internal static class BrainInteractionDialogConcurrencyFixture
{
    /// <summary>Returns only the full-text items the simulated scoped store accepted.</summary>
    internal static async Task<string?[]> ObserveAsync(Func<ISessionLogService, Func<string, CancellationToken, Task>> bind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var store = Substitute.For<ISessionLogService>();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new List<string?>();
        var activeWrites = 0;
        store.AppendProcessingDialogAsync("QBAgent", "S", "T",
            Arg.Any<IReadOnlyList<ProcessingDialogItemDto>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                if (Interlocked.Increment(ref activeWrites) != 1)
                {
                    Interlocked.Decrement(ref activeWrites);
                    throw new InvalidOperationException("The scoped context already has an active append.");
                }

                try
                {
                    if (firstEntered.TrySetResult())
                        await releaseFirst.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

                    dialog.AddRange(call.ArgAt<IReadOnlyList<ProcessingDialogItemDto>>(3).Select(item => item.Content));
                    return dialog.Count;
                }
                finally
                {
                    Interlocked.Decrement(ref activeWrites);
                }
            });

        var append = bind(store);
        var creativity = append(BrainSlotRoles.Creativity, cancellationToken);
        Task logic;
        try
        {
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            logic = append(BrainSlotRoles.Logic, cancellationToken);
        }
        finally
        {
            releaseFirst.TrySetResult();
        }

        await Task.WhenAll(creativity, logic);
        return [.. dialog];
    }

    /// <summary>Requires exact prompt and output pairs for both role deliveries.</summary>
    internal static void AssertComplete(string?[] dialog)
        => Assert.Equal<string?>(
            [
                "[Creativity] prompt:\nCreativity input",
                "[Creativity] output:\nCreativity answer",
                "[Logic] prompt:\nLogic input",
                "[Logic] output:\nLogic answer",
            ],
            (IEnumerable<string?>)dialog);
}
