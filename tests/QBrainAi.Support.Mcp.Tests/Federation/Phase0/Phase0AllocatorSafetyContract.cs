namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Test-owned allocation receipt with scope and immutable canonical identity.</summary>
/// <param name="RequestId">Allocation request.</param><param name="Project">Project.</param><param name="Tag">Creator.</param>
/// <param name="Kind">Entity kind.</param><param name="Sequence">Durable sequence.</param><param name="Id">Exact generated identity.</param>
/// <remarks>2026-11-19: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds/ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230. Supporting crash/concurrency design, not a public wire DTO.</remarks>
internal sealed record Phase0SafetyAllocation(string RequestId, string Project, string Tag, string Kind, long Sequence, string Id);

/// <summary>Independent durable allocator row.</summary>
/// <param name="Project">Project.</param><param name="Tag">Creator.</param><param name="Kind">Kind.</param><param name="HighWater">High water.</param>
/// <remarks>2026-11-19: TR-MCP-FEDERATION-009; branch-independent allocation design.</remarks>
internal sealed record Phase0SafetyCounter(string Project, string Tag, string Kind, long HighWater);

/// <summary>Complete readback, independent of an allocation response.</summary>
/// <param name="Safe">Whether old-tag authority was established.</param><param name="Counters">All fixture counters.</param>
/// <param name="Receipts">All durable allocation receipts.</param><param name="Content">All project rows.</param>
/// <param name="History">Byte-exact historical reference text.</param>
/// <remarks>2026-11-19: FR-MCP-182 ac-LegacyIdsRemainValid; TR-MCP-FEDERATION-009/011; TEST-MCP-230/232.</remarks>
internal sealed record Phase0SafetyState(bool Safe, IReadOnlyList<Phase0SafetyCounter>? Counters,
    IReadOnlyList<Phase0SafetyAllocation>? Receipts, IReadOnlyList<string>? Content, string History);

/// <summary>Normalized local observation. Refused means no identity was issued; it assigns no HTTP code.</summary>
/// <param name="Outcome">Issued, ReplyLost, Refused, ContentRejected or Applied.</param><param name="Allocation">Issued receipt only.</param>
/// <remarks>2026-11-19: TASK-FEDPH0-004 B4; later public mapping remains with the existing typed-contract owner.</remarks>
internal sealed record Phase0SafetyReply(string Outcome, Phase0SafetyAllocation? Allocation);

/// <summary>Exact test-owned command input, not a new product endpoint.</summary>
/// <param name="Action">Fixture action.</param><param name="RequestId">Stable request.</param><param name="Tag">Creator.</param>
/// <param name="HighWater">Authoritative recovery evidence, when applicable.</param>
/// <param name="Project">Explicit immutable project scope.</param><param name="Kind">Explicit allocator entity kind.</param>
/// <remarks>2026-11-19: TR-MCP-FEDERATION-009; inputs retain allocator key Atlas/Todo explicitly in the adapter contract.</remarks>
internal sealed record Phase0SafetyCommand(string Action, string RequestId, string Tag = "LA", long HighWater = 0,
    string Project = "Atlas", string Kind = "Todo");

/// <summary>Disposable control/project adapter boundary; no implementation ships in this mock slice.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-004; FR-MCP-182; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
internal interface IPhase0AllocatorSafetyProbe
{
    /// <summary>Seeds Atlas/Todo plus an unrelated Other/LA/Todo counter and legacy history.</summary>
    /// <param name="scenario">Concurrent, LostContent, Restore or Exhausted.</param>
    void Prepare(string scenario);
    /// <summary>Executes one exact test-owned command; concurrent initial allocations must overlap.</summary>
    /// <param name="command">Captured input.</param><returns>Actual observation; no fabricated public status.</returns>
    Task<Phase0SafetyReply?> ExecuteAsync(Phase0SafetyCommand command);
    /// <summary>Reads complete fixture counters, receipts, project content and history through a separate connection.</summary>
    /// <returns>Actual durable state.</returns>
    Phase0SafetyState? ReadState();
    /// <summary>Reopens control and project readers without resetting either store.</summary>
    void Reopen();
}

/// <summary>Requirement-derived assertions shared by scripted observations and later disposable native bindings.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-004 B4; FR-MCP-182 ac-TwoNodesCreateDistinctIds/ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009; TEST-MCP-230. No new public code, contiguous-sequence requirement or cross-store atomicity.</remarks>
internal static class Phase0AllocatorSafetyContract
{
    private const string Historical = "commit IMPL-UNITGREEN-001\nPR TODO-7\nsession/memory/document TODO-7 café 雪";

    /// <summary>Checks uniqueness, atomic receipt/high-water visibility and durability with concurrent requests.</summary>
    /// <param name="probe">Independent adapter.</param><returns>Completion after reopen readback.</returns>
    internal static async Task AssertConcurrentAsync(IPhase0AllocatorSafetyProbe probe)
    {
        probe.Prepare("Concurrent"); CheckState(probe.ReadState(), true, 42, []);
        var a = probe.ExecuteAsync(new("Allocate", "a"));
        var b = probe.ExecuteAsync(new("Allocate", "b"));
        var replies = await Task.WhenAll(a, b);
        var first = Issued(replies[0], "a", "LA", 42);
        var second = Issued(replies[1], "b", "LA", 42);
        Assert.NotEqual(first.Sequence, second.Sequence); Assert.NotEqual(first.Id, second.Id);
        var receipts = new[] { first, second };
        CheckState(probe.ReadState(), true, Math.Max(first.Sequence, second.Sequence), receipts);
        probe.Reopen(); CheckState(probe.ReadState(), true, Math.Max(first.Sequence, second.Sequence), receipts);
    }

    /// <summary>Lost reply retries reuse the durable allocation; a failed content write consumes its number.</summary>
    /// <param name="probe">Separate control/project boundary.</param><returns>Completion.</returns>
    internal static async Task AssertLostContentAsync(IPhase0AllocatorSafetyProbe probe)
    {
        probe.Prepare("LostContent"); CheckState(probe.ReadState(), true, 42, []);
        Reply(await probe.ExecuteAsync(new("AllocateLoseReply", "a")), "ReplyLost");
        var captured = Assert.IsType<Phase0SafetyState>(probe.ReadState());
        var stored = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<Phase0SafetyAllocation>>(captured.Receipts));
        Allocation(stored, "a", "LA", 42); CheckState(captured, true, stored.Sequence, [stored]);
        var retry = Issued(await probe.ExecuteAsync(new("Allocate", "a")), "a", "LA", 42);
        Assert.Equal(stored, retry); CheckState(probe.ReadState(), true, stored.Sequence, [stored]);
        Reply(await probe.ExecuteAsync(new("FailProjectContent", "a")), "ContentRejected");
        CheckState(probe.ReadState(), true, stored.Sequence, [stored]);
        var next = Issued(await probe.ExecuteAsync(new("Allocate", "b")), "b", "LA", stored.Sequence);
        Assert.NotEqual(stored.Id, next.Id);
        CheckState(probe.ReadState(), true, next.Sequence, [stored, next]);
        probe.Reopen(); CheckState(probe.ReadState(), true, next.Sequence, [stored, next]);
    }

    /// <summary>Unsafe restored old tag refuses issuance; authoritative high water restores safe creation.</summary>
    /// <param name="probe">Restored control/project fixture.</param><returns>Completion.</returns>
    internal static async Task AssertRestoreAsync(IPhase0AllocatorSafetyProbe probe)
    {
        probe.Prepare("Restore"); CheckState(probe.ReadState(), false, 42, []);
        Reply(await probe.ExecuteAsync(new("Allocate", "blocked")), "Refused");
        CheckState(probe.ReadState(), false, 42, []);
        Reply(await probe.ExecuteAsync(new("EstablishAuthoritativeHighWater", "recover", HighWater: 100)), "Applied");
        CheckState(probe.ReadState(), true, 100, []);
        var row = Issued(await probe.ExecuteAsync(new("Allocate", "a")), "a", "LA", 100);
        CheckState(probe.ReadState(), true, row.Sequence, [row]);
        probe.Reopen(); CheckState(probe.ReadState(), true, row.Sequence, [row]);
    }

    /// <summary>Int64 exhaustion cannot wrap; a fresh never-reused tag starts independently without rewriting originals.</summary>
    /// <param name="probe">Exhausted old-tag fixture.</param><returns>Completion.</returns>
    internal static async Task AssertExhaustedAsync(IPhase0AllocatorSafetyProbe probe)
    {
        probe.Prepare("Exhausted"); CheckState(probe.ReadState(), true, long.MaxValue, []);
        Reply(await probe.ExecuteAsync(new("Allocate", "blocked")), "Refused");
        CheckState(probe.ReadState(), true, long.MaxValue, []);
        Reply(await probe.ExecuteAsync(new("EnrollFreshNeverReusedTag", "enroll", "LG")), "Applied");
        CheckState(probe.ReadState(), true, long.MaxValue, [], 0);
        var row = Issued(await probe.ExecuteAsync(new("Allocate", "a", "LG")), "a", "LG", 0);
        Assert.Equal(1, row.Sequence);
        CheckState(probe.ReadState(), true, long.MaxValue, [row], 1);
        probe.Reopen(); CheckState(probe.ReadState(), true, long.MaxValue, [row], 1);
    }

    private static void Reply(Phase0SafetyReply? reply, string outcome)
    { Assert.NotNull(reply); Assert.Equal(outcome, reply.Outcome); Assert.Null(reply.Allocation); }

    private static Phase0SafetyAllocation Issued(Phase0SafetyReply? reply, string request, string tag, long previous)
    {
        Assert.NotNull(reply); Assert.Equal("Issued", reply.Outcome);
        var row = Assert.IsType<Phase0SafetyAllocation>(reply.Allocation); Allocation(row, request, tag, previous); return row;
    }

    private static void Allocation(Phase0SafetyAllocation row, string request, string tag, long previous)
    {
        Assert.Equal(request, row.RequestId); Assert.Equal("Atlas", row.Project); Assert.Equal("Todo", row.Kind);
        Assert.Equal(tag, row.Tag); Assert.True(row.Sequence > previous);
        Assert.Equal("EXEC-TODO-" + tag + "-" + row.Sequence.ToString("D3", System.Globalization.CultureInfo.InvariantCulture), row.Id);
    }

    private static void CheckState(Phase0SafetyState? state, bool safe, long oldHighWater,
        IReadOnlyList<Phase0SafetyAllocation> expected, long? freshHighWater = null)
    {
        Assert.NotNull(state); Assert.Equal(safe, state.Safe); Assert.Equal(Historical, state.History);
        Assert.Equal(new[] { "legacy|IMPL-UNITGREEN-001|TODO-7|café 雪" }, Assert.IsAssignableFrom<IReadOnlyList<string>>(state.Content));
        var counters = Assert.IsAssignableFrom<IReadOnlyList<Phase0SafetyCounter>>(state.Counters);
        var required = new List<Phase0SafetyCounter> { new("Atlas", "LA", "Todo", oldHighWater), new("Other", "LA", "Todo", 9) };
        if (freshHighWater.HasValue) required.Add(new("Atlas", "LG", "Todo", freshHighWater.Value));
        Assert.Equal(required.OrderBy(Key).ToArray(), counters.OrderBy(Key).ToArray());
        var rows = Assert.IsAssignableFrom<IReadOnlyList<Phase0SafetyAllocation>>(state.Receipts);
        Assert.Equal(expected.OrderBy(row => row.RequestId, StringComparer.Ordinal).ToArray(), rows.OrderBy(row => row.RequestId, StringComparer.Ordinal).ToArray());
    }

    private static string Key(Phase0SafetyCounter counter) => counter.Project + "/" + counter.Tag + "/" + counter.Kind;
}
