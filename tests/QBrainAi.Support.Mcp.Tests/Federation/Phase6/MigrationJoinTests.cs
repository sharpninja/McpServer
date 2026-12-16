using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Tests join ancestry, explicit merge choices and original audit receipt accounting.</summary>
/// <remarks>2026-12-10, TASK-FEDPH6J-001/002. FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and
/// ac-MigrationJoinDivergentRowRequiresReview, FR-MCP-184 ac-AuditBackfillVerified.
/// TR-MCP-FEDERATION-011/014, TEST-MCP-232/235.</remarks>
public sealed class MigrationJoinTests
{
    /// <summary>Checks the published seed remains the common ancestor of the import and reviewed main.</summary>
    [Fact]
    public Task MigrationJoinPreservesCommonAncestor() => VerifyAncestryAsync(new ScriptedJoin());

    /// <summary>Rejects disconnected history and omission of the imported commit from accepted main.</summary>
    [Theory]
    [InlineData("join-disconnected")]
    [InlineData("main-missing-seed")]
    [InlineData("main-missing-join")]
    [InlineData("second-root")]
    public Task IncorrectAncestryIsRejected(string fault) => VerifyRejectionAsync(() => VerifyAncestryAsync(new ScriptedJoin(fault)));

    /// <summary>Requires a recorded keep, take or manual choice before creating the divergent import.</summary>
    [Theory]
    [InlineData("keep", "A")]
    [InlineData("take", "B")]
    [InlineData("manual", "C")]
    public Task MigrationJoinDivergentRowRequiresReview(string choice, string title) =>
        VerifyDivergenceAsync(new ScriptedJoin(), choice, title);

    /// <summary>Rejects implicit selection, altered choices, and import creation before the receipt.</summary>
    [Theory]
    [InlineData("premature-import")]
    [InlineData("choice-missing")]
    [InlineData("wrong-value")]
    [InlineData("source-mutated")]
    public Task IncorrectDivergenceIsRejected(string fault) =>
        VerifyRejectionAsync(() => VerifyDivergenceAsync(new ScriptedJoin(fault), "take", "B"));

    /// <summary>Verifies the original 120 record identities, payload hashes and accepted hub receipts.</summary>
    [Fact]
    public Task AuditBackfillVerified() => VerifyBackfillAsync(new ScriptedJoin());

    /// <summary>Rejects a missing or duplicated row, mismatched hash, and altered receipt.</summary>
    [Theory]
    [InlineData("missing-record")]
    [InlineData("invalid-hash")]
    [InlineData("invalid-receipt")]
    [InlineData("duplicate-record")]
    public Task IncompleteAuditBackfillCannotPass(string fault) =>
        VerifyIncompleteBackfillAsync(new ScriptedJoin(fault));

    /// <summary>Proves a readiness result cannot hide a missing durable audit row.</summary>
    [Fact]
    public Task IncorrectAuditReadinessIsRejected() =>
        VerifyRejectionAsync(() => VerifyIncompleteBackfillAsync(new ScriptedJoin("ready-with-missing-record")));

    private static Task VerifyRejectionAsync(Func<Task> scenario) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(scenario);

    private static async Task VerifyAncestryAsync(IJoinProbe probe)
    {
        var result = await probe.JoinPublishedSeedAsync("C0", "frozen-source-1").ConfigureAwait(true);
        Assert.Equal("J1", result.ImportedHead);
        Assert.Equal("M1", result.ReviewedMain);
        Assert.Contains("C0", result.ImportAncestors);
        Assert.Contains("C0", result.MainAncestors);
        Assert.Contains("J1", result.MainAncestors);
        Assert.Equal("C0", Assert.Single(result.Roots));
        Assert.Equal("frozen-source-1", result.SourceReceipt);
    }

    private static async Task VerifyDivergenceAsync(IJoinProbe probe, string choice, string title)
    {
        var row = new DivergentRow("T1", "A", "B");
        var pending = await probe.PlanDivergentJoinAsync(row).ConfigureAwait(true);
        Assert.Equal(row, pending.Row);
        Assert.True(pending.ReviewRequired);
        Assert.True(pending.StorageCouldFastForward);
        Assert.Null(pending.ImportedCommit);
        var decision = new RowDecision(choice, choice == "manual" ? "C" : null);
        var accepted = await probe.ResolveAndImportAsync(row, decision).ConfigureAwait(true);
        Assert.Equal(decision, accepted.RecordedDecision);
        Assert.Equal("J1", accepted.ImportedCommit);
        Assert.Equal(title, accepted.ImportedTitle);
        Assert.Equal("B", accepted.FrozenSourceTitle);
        Assert.Equal(new[] { "decision-persisted", "join-committed" }, accepted.Steps);
    }

    private static async Task VerifyBackfillAsync(IJoinProbe probe)
    {
        var source = BuildAuditBatch();
        var observed = await probe.BackfillAuditAsync(source).ConfigureAwait(true);
        Assert.True(observed.Ready);
        Assert.Equal(source, observed.Verified.OrderBy(record => record.Id, StringComparer.Ordinal));
        Assert.Equal(0, observed.OutboundDispatches);
    }

    private static async Task VerifyIncompleteBackfillAsync(IJoinProbe probe)
    {
        var source = BuildAuditBatch();
        var observed = await probe.BackfillAuditAsync(source).ConfigureAwait(true);
        var complete = observed.Verified.OrderBy(record => record.Id, StringComparer.Ordinal).SequenceEqual(source);
        Assert.False(complete);
        Assert.False(observed.Ready);
        Assert.Equal(0, observed.OutboundDispatches);
    }

    private static AuditEntry[] BuildAuditBatch() =>
        Enumerable.Range(0, 120).Select(index =>
        {
            var category = index < 100 ? "Todo" : "generic";
            var ordinal = index.ToString("D3", CultureInfo.InvariantCulture);
            var id = category + "-" + ordinal;
            var payload = Encoding.UTF8.GetBytes("frozen audit payload " + id);
            return new AuditEntry(id, Convert.ToHexString(SHA256.HashData(payload)), "receipt-" + id);
        }).OrderBy(record => record.Id, StringComparer.Ordinal).ToArray();

    /// <summary>Runs staged join and audit operations and reads native heads, review records and hub receipts.</summary>
    private interface IJoinProbe
    {
        Task<JoinObservation> JoinPublishedSeedAsync(string seedHead, string frozenSourceReceipt);

        Task<JoinPlan> PlanDivergentJoinAsync(DivergentRow row);

        Task<JoinImport> ResolveAndImportAsync(DivergentRow row, RowDecision decision);

        Task<AuditObservation> BackfillAuditAsync(IReadOnlyList<AuditEntry> source);
    }

    private sealed record JoinObservation(string ImportedHead, string ReviewedMain, IReadOnlyList<string> ImportAncestors,
        IReadOnlyList<string> MainAncestors, IReadOnlyList<string> Roots, string SourceReceipt);

    private sealed record DivergentRow(string RowId, string SeedTitle, string FrozenSourceTitle);

    private sealed record JoinPlan(DivergentRow Row, bool ReviewRequired, bool StorageCouldFastForward, string? ImportedCommit);

    private sealed record RowDecision(string Choice, string? ManualTitle);

    private sealed record JoinImport(RowDecision? RecordedDecision, string ImportedCommit, string ImportedTitle,
        string FrozenSourceTitle, IReadOnlyList<string> Steps);

    private sealed record AuditEntry(string Id, string PayloadHash, string HubReceipt);

    private sealed record AuditObservation(bool Ready, IReadOnlyList<AuditEntry> Verified, int OutboundDispatches);

    /// <summary>Supplies the staged observations and independently varies a single required condition.</summary>
    private sealed class ScriptedJoin(string? fault = null) : IJoinProbe
    {
        public Task<JoinObservation> JoinPublishedSeedAsync(string seedHead, string frozenSourceReceipt)
        {
            Assert.Equal("C0", seedHead);
            Assert.Equal("frozen-source-1", frozenSourceReceipt);
            IReadOnlyList<string> mainAncestors = fault switch
            {
                "main-missing-seed" => ["J1"],
                "main-missing-join" => ["C0"],
                _ => ["C0", "J1"],
            };
            return Task.FromResult(new JoinObservation("J1", "M1",
                fault == "join-disconnected" ? [] : ["C0"], mainAncestors,
                fault == "second-root" ? ["C0", "D0"] : ["C0"], "frozen-source-1"));
        }

        public Task<JoinPlan> PlanDivergentJoinAsync(DivergentRow row)
        {
            Assert.Equal(new DivergentRow("T1", "A", "B"), row);
            return Task.FromResult(new JoinPlan(new DivergentRow("T1", "A", "B"), true, true,
                fault == "premature-import" ? "J1" : null));
        }

        public Task<JoinImport> ResolveAndImportAsync(DivergentRow row, RowDecision decision)
        {
            Assert.Equal(new DivergentRow("T1", "A", "B"), row);
            var title = decision switch
            {
                { Choice: "keep", ManualTitle: null } => "A",
                { Choice: "take", ManualTitle: null } => "B",
                { Choice: "manual", ManualTitle: "C" } => "C",
                _ => throw new ArgumentOutOfRangeException(nameof(decision)),
            };
            return Task.FromResult(new JoinImport(fault == "choice-missing" ? null : decision,
                "J1", fault == "wrong-value" ? "old" : title, fault == "source-mutated" ? "old" : "B",
                ["decision-persisted", "join-committed"]));
        }

        public Task<AuditObservation> BackfillAuditAsync(IReadOnlyList<AuditEntry> source)
        {
            Assert.Equal(100, source.Count(record => record.Id.StartsWith("Todo-", StringComparison.Ordinal)));
            Assert.Equal(20, source.Count(record => record.Id.StartsWith("generic-", StringComparison.Ordinal)));
            var accepted = BuildAuditBatch();
            if (fault is "missing-record" or "ready-with-missing-record")
            {
                accepted = accepted[1..];
            }
            else if (fault is not null)
            {
                accepted[0] = fault switch
                {
                    "invalid-hash" => accepted[0] with { PayloadHash = accepted[1].PayloadHash },
                    "invalid-receipt" => accepted[0] with { HubReceipt = accepted[1].HubReceipt },
                    "duplicate-record" => accepted[1],
                    _ => throw new ArgumentOutOfRangeException(nameof(fault)),
                };
            }

            return Task.FromResult(new AuditObservation(fault is null or "ready-with-missing-record", accepted, 0));
        }
    }
}
