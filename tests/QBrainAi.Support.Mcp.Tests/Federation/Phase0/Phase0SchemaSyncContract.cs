namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Exact disposable direct-sync operation and the incoming fields it actually writes.</summary>
/// <remarks>2026-11-26: Task006 B7, FR-MCP-181/TR-MCP-FEDERATION-008/TEST-MCP-229,
/// ac-CompatibleSchemaDifferenceDoesNotBlockSync and ac-IncompatibleSchemaDoesNotApply. This is a test observation seam.</remarks>
internal sealed record Phase0SchemaSyncChange(string Request, string Project, string Branch, string Source,
    string CandidateHead, int SourceSchema, int RequiredSchema, long Fence, int HubEpoch,
    string IntendedTitle, decimal IntendedAmount, string? AddedValue, string? PersistedDefault, string? ProposedLink);

/// <summary>Observed target identity tied to the exact data-effect verification and write gate.</summary>
/// <remarks>2026-11-26: TEST-MCP-229 mixed-version sync additionally checks schema and ref revalidation.</remarks>
internal sealed record Phase0SchemaSyncTarget(int Schema, string SchemaFingerprint, string Head, long Fence, int DecimalScale, string? NoteDefault);

/// <summary>Per-operation compatibility result bound to the destination observed during evaluation.</summary>
/// <remarks>2026-11-26: TEST-MCP-229, the later adapter must retain the independent evidence for each step.</remarks>
internal sealed record Phase0SchemaSyncAssessment(Phase0SchemaSyncTarget Target, string? Result);

/// <summary>Exact fixed receipt scope, result, causal inputs and verification disposition.</summary>
/// <remarks>2026-11-26: TEST-MCP-229. A fixture receipt cannot establish product HTTP behavior.</remarks>
internal sealed record Phase0SchemaSyncReceipt(string Request, string Project, string Branch, string Source,
    string CandidateHead, string ResultHead, string PreviousHead, int HubEpoch, string Outcome);

/// <summary>Independent rows, links, refs, target metadata and local protection at a stationary boundary.</summary>
/// <remarks>2026-11-26: TEST-MCP-229 mixed-version sync. Reopen observes a distinct reader and the complete protected state.</remarks>
internal sealed record Phase0SchemaSyncSnapshot(Phase0SchemaSyncTarget Target, string WorkingHash, string OtherProjectHash,
    string ProtectedFeatureHead, string ProtectedDraft, string CandidateHead, Phase0SchemaEvolutionRow[] Rows,
    string[] Links, string[] Parents, Phase0SchemaSyncReceipt? Receipt, int Migrations, int BinaryReplacements, string Reader,
    Phase0SchemaEvolutionRow? WorkingDraft, Phase0SchemaEvolutionRow SourceRow, Phase0SchemaSyncReview? Review);

/// <summary>Retained domain review scoped to the validated target and exact incoming dependency.</summary>
/// <remarks>2026-11-26: TEST-MCP-229; a compatible schema difference cannot bypass the existing domain guard.</remarks>
internal sealed record Phase0SchemaSyncReview(string Head, string Candidate, string ProposedLink, string ValidationError);

/// <summary>Command outcome and diagnostic, separate from observed target state.</summary>
/// <remarks>2026-11-26: TEST-MCP-229 mixed-version sync. Uses the existing disposition codes.</remarks>
internal sealed record Phase0SchemaSyncReply(int Status, string Outcome, int? RequiredSchema);

/// <summary>Disposable direct-sync verification seam independent of guarded publication.</summary>
/// <remarks>2026-11-26: Task006 B7, FR-MCP-181/TR-MCP-FEDERATION-008/TEST-MCP-229. Mock then native.</remarks>
internal interface IPhase0SchemaSyncProbe
{
    /// <summary>Prepares one independent case with exact source and destination data.</summary>
    void Prepare(string fixture);

    /// <summary>Attempts the concrete incoming change through the normal write gate.</summary>
    Phase0SchemaSyncReply? Apply(Phase0SchemaSyncChange change);

    /// <summary>Reads persisted state using an independent observer.</summary>
    Phase0SchemaSyncSnapshot? Read();

    /// <summary>Reads the latest attempt's original check and any actual check against a changed target.</summary>
    Phase0SchemaSyncAssessment[] ReadAssessments();

    /// <summary>Reads the destination identity observed under the actual apply gate.</summary>
    Phase0SchemaSyncTarget? ReadTargetAtGate();

    /// <summary>Reopens the stores and reads them using a new observer.</summary>
    Phase0SchemaSyncSnapshot? ReopenAndRead();
}

/// <summary>Proves the selected operation can preserve its complete typed data effect across schema versions.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B7, FR-MCP-181/TR-MCP-FEDERATION-008/TEST-MCP-229,
/// ac-CompatibleSchemaDifferenceDoesNotBlockSync and ac-IncompatibleSchemaDoesNotApply.</remarks>
internal static class Phase0SchemaSyncContract
{
    /// <summary>Checks the independent values, graph, guards, receipt and reopen for one fixed case.</summary>
    /// <param name="fixture">Approved fixed schema mismatch condition.</param><param name="probe">Mock or later independent native probe.</param>
    internal static void AssertSync(string fixture, IPhase0SchemaSyncProbe probe)
    {
        var olderSource = fixture is "older-source" or "schema-revalidated" or "dirty" or "fence" or "head";
        var applies = fixture is "older-source" or "newer-source-unused" or "schema-revalidated";
        var stamp = olderSource ? new Phase0SchemaSyncTarget(2, "schema-v2", "D0", 4, 4, null) : new(1, "schema-v1", "D0", 4, fixture == "changed-schema" ? 4 : 2, fixture == "default" ? "destination-persisted-default" : null);
        var latest = fixture switch
        {
            "changed-schema" => stamp with { SchemaFingerprint = "v1-narrowed", Head = "D-new", DecimalScale = 2 },
            "stale" => stamp with { SchemaFingerprint = "v1-evidence-withdrawn" },
            "schema-revalidated" => stamp with { SchemaFingerprint = "v2-unrelated-metadata" },
            "head" => stamp with { Head = "D-new" },
            "fence" => stamp with { Fence = 5 },
            _ => stamp,
        };
        var change = new Phase0SchemaSyncChange("733477c8-974b-4877-9356-3a8b2ddcb948", "Atlas", "main", "node-source", "A1",
            olderSource ? 1 : 2, fixture == "newer-source-value" ? 2 : 1, 4, 9, "actual-κ", fixture is "precision" or "changed-schema" ? 12.3456m : 12.34m,
            fixture == "newer-source-value" ? "source-only-value" : null, fixture == "default" ? "source-persisted-default" : null,
            fixture == "domain" ? "TODO-008->TODO-007" : null);
        probe.Prepare(fixture);
        CheckSnapshot(probe.Read(), stamp, change, olderSource, "reader-1", fixture == "dirty", applied: false, review: false);

        var reply = probe.Apply(change);
        var expectedReply = fixture switch
        {
            "older-source" or "newer-source-unused" or "schema-revalidated" => new Phase0SchemaSyncReply(200, "applied", null),
            "dirty" => new Phase0SchemaSyncReply(409, "waiting_local_work", null),
            "fence" => new Phase0SchemaSyncReply(409, "lease_lost", null),
            "head" or "changed-schema" => new Phase0SchemaSyncReply(409, "head_changed", null),
            "domain" => new Phase0SchemaSyncReply(202, "needs_review", null),
            _ => new Phase0SchemaSyncReply(409, "incompatible_schema", fixture == "newer-source-value" ? 2 : null),
        };
        Assert.Equal(expectedReply, reply);
        Assert.Equal(latest, probe.ReadTargetAtGate());

        var check = fixture switch
        {
            "newer-source-value" or "precision" or "default" => "unrepresentable",
            "unknown" => null,
            _ => "equivalent",
        };
        Phase0SchemaSyncAssessment[] assessed = fixture switch
        {
            "changed-schema" => [new(stamp, "equivalent"), new(latest, "unrepresentable")],
            "head" or "schema-revalidated" => [new(stamp, "equivalent"), new(latest, "equivalent")],
            "stale" => [new(stamp, "equivalent"), new(latest, null)],
            _ => [new(stamp, check)],
        };
        Assert.Equal(assessed, probe.ReadAssessments());

        CheckSnapshot(probe.Read(), latest, change, olderSource, "reader-1", fixture == "dirty", applies, fixture == "domain");
        if (fixture == "changed-schema")
        {
            // A physical Dolt DDL commit changes the expected head. A distinct request at that head must also reject data loss.
            var fresh = change with { Request = "c9f1e809-03f3-4247-b504-9014b8f35631" };
            Assert.Equal(new Phase0SchemaSyncReply(409, "incompatible_schema", null), probe.Apply(fresh));
            Assert.Equal(latest, probe.ReadTargetAtGate());
            Assert.Equal(new[] { new Phase0SchemaSyncAssessment(latest, "unrepresentable") }, probe.ReadAssessments());
            CheckSnapshot(probe.Read(), latest, fresh, olderSource, "reader-1", dirty: false, applied: false, review: false);
        }

        CheckSnapshot(probe.ReopenAndRead(), latest, change, olderSource, "reader-2", fixture == "dirty", applies, fixture == "domain");
    }

    /// <summary>Checks complete typed values and unchanged side effects on the selected destination.</summary>
    private static void CheckSnapshot(Phase0SchemaSyncSnapshot? actual, Phase0SchemaSyncTarget target,
        Phase0SchemaSyncChange change, bool newerDestination, string reader, bool dirty, bool applied, bool review)
    {
        Assert.NotNull(actual);
        var expectedHead = applied ? "D1" : target.Head;
        Assert.Equal(target with { Head = expectedHead }, actual.Target);
        Assert.Equal(applied ? "working-D1" : dirty ? "working-draft" : "working-" + target.Head, actual.WorkingHash);
        Assert.Equal("other-project-exact", actual.OtherProjectHash);
        Assert.Equal("feature-unpublished-F1", actual.ProtectedFeatureHead);
        Assert.Equal("protected-draft-β", actual.ProtectedDraft);
        Assert.Equal("A1", actual.CandidateHead);
        Assert.Equal(reader, actual.Reader);
        Assert.Equal(0, actual.Migrations);
        Assert.Equal(0, actual.BinaryReplacements);

        var moment = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234567);
        Phase0SchemaEvolutionRow[] rows = [
            new("TODO-007", applied ? "actual-κ" : "original", 12.34m, moment, null, newerDestination ? "populated-local-v2" : null),
            new("TODO-008", "unrelated-π", 99.98m, moment, "résumé", newerDestination ? "neighbor" : null),
        ];
        Assert.Equal(rows, actual.Rows.OrderBy(row => row.Id, StringComparer.Ordinal));
        Assert.Equal(dirty ? rows[0] with { Title = "local unsynced draft" } : null, actual.WorkingDraft);
        Assert.Equal(new("TODO-007", change.IntendedTitle, change.IntendedAmount, moment, change.PersistedDefault, change.AddedValue), actual.SourceRow);
        Assert.Equal(new[] { "TODO-007->TODO-008" }, actual.Links);
        Assert.Equal(applied ? new[] { "D0", "A1" } : target.Head == "D-new" ? ["D0"] : ["C0"], actual.Parents);
        var receipt = applied
            ? new Phase0SchemaSyncReceipt(change.Request, "Atlas", "main", "node-source", "A1", "D1", "D0", 9, "applied")
            : null;
        Assert.Equal(receipt, actual.Receipt);
        Assert.Equal(review ? new("D0", "A1", "TODO-008->TODO-007", "dependency_cycle") : null, actual.Review);
    }
}