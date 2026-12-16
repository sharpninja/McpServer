using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

using static MigrationJoinContract;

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
