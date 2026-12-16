using System.Collections.Immutable;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Returns an immutable and credential-free join dry run with exact source and seed accounting.</summary>
/// <param name="Source">Frozen legacy manifest and complete source classification.</param>
/// <param name="Baseline">The authenticated project, common seed and observed published main.</param>
/// <param name="Rows">Ordered mapped source identities and typed digests, including every divergence.</param>
/// <param name="ManifestHash">Fingerprint of the exact frozen manifest, seed, and row accounting.</param>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationMigrationJoinPlan(FederationMigrationManifest Source, FederationJoinBase Baseline,
    ImmutableArray<FederationJoinRow> Rows, string ManifestHash)
{
    /// <summary>Identifies this manifest as source reconciliation against previously published history.</summary>
    public string Mode => "join";

    /// <summary>Reports whether any mapped legacy identity requires a recorded choice before import.</summary>
    public bool ReviewRequired => Rows.Any(row => row.RequiresReview && row.ReviewId is null);

    /// <summary>Derives the immutable source and seed digest using the canonical typed migration format.</summary>
    internal static FederationMigrationJoinPlan Create(FederationMigrationManifest source, FederationJoinBase baseline,
        ImmutableArray<FederationJoinRow> inventory)
    {
        var rowHash = FederationMigrationRowDigest.HashTable(inventory.Select(row =>
            FederationMigrationRowDigest.HashRow("join-inventory-row-v2",
                [row.Table, row.KeyHash, row.SourceHash, row.SeedHash, row.ReviewId?.ToString("D"), row.Choice, row.SelectedHash])));
        var hash = FederationMigrationRowDigest.HashRow("join-inventory-v1",
            [source.ProjectId.ToString("D"), source.MigrationId.ToString("D"), source.ManifestHash, baseline.SeedHead, rowHash]);
        return new(source, baseline, inventory, hash);
    }
}
