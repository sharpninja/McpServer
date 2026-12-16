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

    /// <summary>Identifies the explicit review applied to this divergence, when present.</summary>
    public Guid? ReviewId { get; init; }

    /// <summary>Retains the exact authorized keep, take or manual operation.</summary>
    public string? Choice { get; init; }

    /// <summary>Identifies the exact typed outcome, or null while a divergence awaits review.</summary>
    public string? SelectedHash { get; init; }
}

/// <summary>Contains each reviewed disposition, its native write pages, and the expected full catalog.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-MigrationJoinDivergentRowRequiresReview;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. The catalog includes seed-only rows.</remarks>
internal sealed record FederationJoinPreparation(ImmutableArray<FederationJoinRow> Inventory,
    ImmutableArray<FederationSeedBatch> Pages, ImmutableArray<FederationSeedTableVerification> ExpectedTables);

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
    /// <param name="decisions">Explicit version-bound choices scoped to this inventory.</param>
    /// <returns>One row per mapped legacy source identity ordered by authored table and canonical key digest.</returns>
    internal static async Task<ImmutableArray<FederationJoinRow>> ReadAsync(MySqlConnection connection, string publishedMain,
        string seedHead, FederationSeedProjectReader source, CancellationToken cancellationToken,
        IReadOnlyList<FederationJoinDecision>? decisions = null)
    {
        await VerifySeedAsync(connection, publishedMain, seedHead, cancellationToken).ConfigureAwait(false);
        var prepared = await PrepareAsync(connection, seedHead, source, decisions, false, cancellationToken).ConfigureAwait(false);
        return prepared.Inventory;
    }

    /// <summary>Builds reviewed writes against immutable C0, including on a resumed isolated migration branch.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview and ac-MigrationJoinPreservesCommonAncestor;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235. The caller verifies branch ownership and the exact head before writing.</remarks>
    internal static async Task<FederationJoinPreparation> PrepareAsync(MySqlConnection connection, string seedHead,
        FederationSeedProjectReader source, IReadOnlyList<FederationJoinDecision>? decisions, bool includeWrites,
        CancellationToken cancellationToken)
    {
        if (!FederationHistorySql.IsHash(seedHead))
            throw new InvalidOperationException("invalid_migration_scope");

        var pages = ImmutableArray.CreateBuilder<FederationSeedBatch>();
        var tables = ImmutableArray.CreateBuilder<FederationSeedTableVerification>();
        var choices = new Dictionary<(string Table, string KeyHash), FederationJoinDecision>();
        foreach (var decision in decisions ?? [])
        {
            if (decision is null || !choices.TryAdd((decision.Table, decision.KeyHash), decision))
                throw new InvalidOperationException("invalid_migration_review");
        }

        var inventory = ImmutableArray.CreateBuilder<FederationJoinRow>();
        foreach (var table in source.Tables)
        {
            var projection = table.Plan.Table.Projection!;
            var seed = new Dictionary<string, object?[]>(StringComparer.Ordinal);
            await foreach (var row in FederationSeedExecutor.ReadTargetRowsAsync(connection, table, seedHead, cancellationToken)
                .ConfigureAwait(false))
            {
                var key = HashKey(table, row);
                if (!seed.TryAdd(key, row))
                    throw new InvalidOperationException("migration_verification_failed");
            }

            var expected = includeWrites
                ? seed.ToDictionary(pair => pair.Key,
                    pair => FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, pair.Value), StringComparer.Ordinal)
                : null;
            var mapped = new Dictionary<string, FederationJoinRow>(StringComparer.Ordinal);
            await foreach (var batch in source.ReadBatchesAsync(table, 128, cancellationToken).ConfigureAwait(false))
            {
                var changed = ImmutableArray.CreateBuilder<object?[]>();
                var updates = ImmutableHashSet.CreateBuilder<int>();
                foreach (var row in batch.Rows)
                {
                    var selected = row;
                    var key = HashKey(table, row);
                    var digest = FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, row);
                    var baseline = seed.GetValueOrDefault(key);
                    var seedDigest = baseline is null ? null :
                        FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, baseline);
                    var item = new FederationJoinRow(table.Target.Name, key, digest, seedDigest);
                    if (choices.Remove((item.Table, item.KeyHash), out var decision))
                    {
                        if (baseline is null)
                            throw new InvalidOperationException("migration_review_changed");

                        selected = FederationJoinDecisions.Select(decision, item, table, baseline, row);
                        item = item with
                        {
                            ReviewId = decision.ReviewId,
                            Choice = decision.Choice,
                            SelectedHash = FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, selected),
                        };
                    }
                    else if (!item.RequiresReview)
                    {
                        item = item with { SelectedHash = item.SourceHash };
                    }

                    if (!mapped.TryAdd(key, item))
                        throw new InvalidOperationException("ambiguous_legacy_id");

                    if (expected is null)
                        continue;

                    if (item.SelectedHash is not { } selectedHash)
                        throw new InvalidOperationException("migration_review_required");

                    expected[key] = selectedHash;
                    if (selectedHash == seedDigest)
                        continue;

                    if (baseline is not null)
                        updates.Add(changed.Count);
                    changed.Add(selected);
                }

                if (changed.Count != 0)
                    pages.Add(batch with { Rows = changed.ToImmutable(), KeyIndexes = table.KeyIndexes,
                        UpdateIndexes = updates.ToImmutable() });
            }

            if (expected is not null)
                tables.Add(new(table.Target.Name, expected.Count, FederationMigrationRowDigest.HashTable(expected.Values)));

            // Only the frozen source contributes dispositions. Its omissions never remove seed rows.
            inventory.AddRange(mapped.Values.OrderBy(row => row.KeyHash, StringComparer.Ordinal));
        }

        if (choices.Count != 0)
            throw new InvalidOperationException("migration_review_changed");

        return new(inventory.ToImmutable(), pages.ToImmutable(), tables.ToImmutable());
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
