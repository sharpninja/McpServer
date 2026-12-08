namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>One executable manifest receipt as read across repeated dry-run planning calls.</summary>
/// <param name="MigrationId">Stable migration identity for the same plan request.</param>
/// <param name="Project">The only project the proposed seed may import.</param>
/// <param name="SourceSchema">Source schema identified in the frozen provider.</param>
/// <param name="TargetSchema">Dolt project schema selected by compatibility validation.</param>
/// <param name="SourceFingerprint">Immutable binding to the input snapshot.</param>
/// <param name="TransformationRevision">Revision binding the enumerated rules and approvals.</param>
/// <param name="WriterDispositions">Every source writer's explicit handling in bulk migration.</param>
/// <param name="ProjectRowKeys">Only eligible keys from the selected project.</param>
/// <param name="ExcludedRowKeys">Independently accounted rows excluded from the target project.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-187 ac-ChangedSnapshotRejected;
/// FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FEDERATION-014 and TR-MCP-FED-BACKFILL-001;
/// TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal sealed record SeedManifestReadback(
    string MigrationId,
    string Project,
    int SourceSchema,
    int TargetSchema,
    string SourceFingerprint,
    string TransformationRevision,
    IReadOnlyDictionary<string, string> WriterDispositions,
    IReadOnlyList<string> ProjectRowKeys,
    IReadOnlyList<string> ExcludedRowKeys);

/// <summary>Dry-run invocation and readback from the fixed mock or a frozen native source.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-FED-BACKFILL-001 review20261110-1;
/// TR-MCP-FED-BACKFILL-001 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal interface ISeedManifestProbe
{
    /// <summary>Runs dry-run planning and reads the retained immutable manifest if accepted.</summary>
    /// <returns>The retained manifest or null when a source writer has no accepted disposition.</returns>
    SeedManifestReadback? DryRun();

    /// <summary>Reads the source writer inventory from fixtures independent of the manifest.</summary>
    /// <returns>Every known or newly discovered writer.</returns>
    IReadOnlyList<string> ReadWriterInventory();

    /// <summary>Reads the unknown writer identities through the plan refusal.</summary>
    /// <returns>Exact unclassified writer identifiers.</returns>
    IReadOnlyList<string> ReadUnclassifiedWriters();

    /// <summary>Reads the isolated target keys and active source route before any production seed.</summary>
    /// <returns>Actual target seed rows and the original workspace provider route.</returns>
    (IReadOnlyList<string> TargetKeys, string Route) ReadMutationState();
}

/// <summary>Verifies explicit source-writer disposition, project scoping and immutable dry-run identity.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-187 ac-ChangedSnapshotRejected;
/// FR-MCP-FED-BACKFILL-001 review20261110-1; TR-MCP-FED-BACKFILL-001; TEST-MCP-FED-BACKFILL-001.</remarks>
internal static class SeedManifestContract
{
    /// <summary>Checks independently observed inputs and confirms two dry-runs have no seed effects.</summary>
    /// <param name="probe">Observer for the approved fixed seed fixture.</param>
    internal static void AssertDryRun(ISeedManifestProbe probe)
    {
        var first = probe.DryRun();
        var second = probe.DryRun();
        AssertManifest(first, probe.ReadWriterInventory());
        AssertManifest(second, probe.ReadWriterInventory());
        Assert.Empty(probe.ReadUnclassifiedWriters());
        AssertSourceRouting(probe);
    }

    /// <summary>Checks that discovery of a new writer fails closed with explicit evidence.</summary>
    /// <param name="probe">Observer for the fixture with an unclassified writer.</param>
    internal static void AssertRefusesUnknownWriter(ISeedManifestProbe probe)
    {
        Assert.Contains("NewDirectSqlWriter", probe.ReadWriterInventory());
        Assert.Null(probe.DryRun());
        Assert.Equal("NewDirectSqlWriter", Assert.Single(probe.ReadUnclassifiedWriters()));
        AssertSourceRouting(probe);
    }

    private static void AssertManifest(SeedManifestReadback? manifest, IReadOnlyList<string> sourceWriters)
    {
        Assert.NotNull(manifest);
        Assert.Equal("migration-1", manifest.MigrationId);
        Assert.Equal("Atlas", manifest.Project);
        Assert.Equal(1, manifest.SourceSchema);
        Assert.Equal(2, manifest.TargetSchema);
        Assert.Equal("S0", manifest.SourceFingerprint);
        Assert.Equal("M0", manifest.TransformationRevision);
        Assert.Equal(sourceWriters.Order(StringComparer.Ordinal), manifest.WriterDispositions.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("project-data-only", manifest.WriterDispositions["McpDbContext.SaveChanges"]);
        Assert.Equal("operational-evidence-only", manifest.WriterDispositions["SessionCapture"]);
        Assert.Equal("rebuild-after-verified-switch", manifest.WriterDispositions["MemoryIndex"]);
        Assert.Equal("archive-without-command-dispatch", manifest.WriterDispositions["LegacyFederationOutbox"]);
        Assert.Equal(new[] { "Atlas/T1", "Atlas/T2" }, manifest.ProjectRowKeys.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "Borealis/T1" }, manifest.ExcludedRowKeys);
    }

    private static void AssertSourceRouting(ISeedManifestProbe probe)
    {
        var (keys, route) = probe.ReadMutationState();
        Assert.Empty(keys);
        Assert.Equal("sqlite", route);
    }
}
