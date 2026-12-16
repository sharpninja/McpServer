using System.Collections.Immutable;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Accounts for a mapped source row against the same primary key at the published seed.</summary>
/// <param name="Table">Exact authored Dolt table.</param>
/// <param name="KeyHash">Canonical digest of its mapped primary key.</param>
/// <param name="SourceHash">Canonical digest of the mapped frozen source row.</param>
/// <param name="SeedHash">Canonical digest at the seed, or null for a new identity.</param>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationJoinRow(string Table, string KeyHash, string SourceHash, string? SeedHash)
{
    /// <summary>Requires a review only when the same mapped identity already has different seed content.</summary>
    internal bool RequiresReview => SeedHash is not null && !string.Equals(SeedHash, SourceHash, StringComparison.Ordinal);
}

/// <summary>Builds the immutable per-row work inventory before a join can write an import commit.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. The frozen source reader applies the same classified projection and aliases as seed.</remarks>
internal static class FederationJoinInventory
{
    /// <summary>Compares mapped source rows against the exact common seed commit in an isolated clone.</summary>
    /// <param name="connection">An open native connection to the private clone of public main.</param>
    /// <param name="publishedMain">Main head from the authorized hub control observation.</param>
    /// <param name="seedHead">The immutable published seed pin for this migration.</param>
    /// <param name="source">Frozen project reader with reviewed identity mappings.</param>
    /// <param name="cancellationToken">Cancels the read-only native and source operations.</param>
    /// <returns>One row per mapped legacy source identity ordered by authored table and canonical key digest.</returns>
    internal static async Task<ImmutableArray<FederationJoinRow>> ReadAsync(MySqlConnection connection, string publishedMain,
        string seedHead, FederationSeedProjectReader source, CancellationToken cancellationToken)
    {
        await VerifySeedAsync(connection, publishedMain, seedHead, cancellationToken).ConfigureAwait(false);
        var inventory = ImmutableArray.CreateBuilder<FederationJoinRow>();
        foreach (var table in source.Tables)
        {
            var projection = table.Plan.Table.Projection!;
            var seed = new Dictionary<string, string>(StringComparer.Ordinal);
            await foreach (var row in FederationSeedExecutor.ReadTargetRowsAsync(connection, table, seedHead, cancellationToken)
                .ConfigureAwait(false))
            {
                var key = HashKey(table, row);
                if (!seed.TryAdd(key, FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, row)))
                    throw new InvalidOperationException("migration_verification_failed");
            }

            var mapped = new Dictionary<string, FederationJoinRow>(StringComparer.Ordinal);
            await foreach (var batch in source.ReadBatchesAsync(table, 128, cancellationToken).ConfigureAwait(false))
            {
                foreach (var row in batch.Rows)
                {
                    var key = HashKey(table, row);
                    var digest = FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, row);
                    if (!mapped.TryAdd(key, new(table.Target.Name, key, digest, seed.GetValueOrDefault(key))))
                        throw new InvalidOperationException("ambiguous_legacy_id");
                }
            }

            // Only the frozen source contributes dispositions. Its omissions never remove seed rows.
            inventory.AddRange(mapped.Values.OrderBy(row => row.KeyHash, StringComparer.Ordinal));
        }

        return inventory.ToImmutable();
    }

    /// <summary>Requires the native clone to contain the authorized published main and its exact seed ancestor.</summary>
    private static async Task VerifySeedAsync(MySqlConnection connection, string publishedMain, string seedHead,
        CancellationToken cancellationToken)
    {
        if (!FederationHistorySql.IsHash(publishedMain) || !FederationHistorySql.IsHash(seedHead))
            throw new InvalidOperationException("invalid_migration_scope");

        var state = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        if (state.Dirty || !string.Equals(state.Head, publishedMain, StringComparison.Ordinal))
            throw new InvalidOperationException("migration_verification_failed");

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DOLT_MERGE_BASE(@seed, @published)";
        command.Parameters.AddWithValue("@seed", seedHead);
        command.Parameters.AddWithValue("@published", publishedMain);
        var ancestor = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (ancestor is not string hash || !string.Equals(hash, seedHead, StringComparison.Ordinal))
            throw new InvalidOperationException("migration_verification_failed");
    }

    /// <summary>Hashes the mapped primary key with the versioned table projection identity.</summary>
    private static string HashKey(FederationSeedProjectTable table, object?[] row) =>
        FederationMigrationRowDigest.HashRow(table.Plan.Table.Projection!.SchemaIdentity,
            table.KeyIndexes.Select(index => row[index]));
}
