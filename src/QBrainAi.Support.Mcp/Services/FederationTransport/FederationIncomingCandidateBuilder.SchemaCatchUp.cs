using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.Services;

internal static partial class FederationIncomingCandidateBuilder
{
    /// <summary>Checks the precise schema release already present in the live branch's native ancestry and ledger.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-FeatureBranchSchemaCatchUp and TEST-MCP-234. Ancestry alone is not
    /// enough because compatible data-only synchronization may have omitted the release from the local ledger.</remarks>
    internal static async Task<bool> HasAdoptedSchemaAsync(MySqlConnection connection, string localHead, string schemaHead,
        CancellationToken cancellationToken)
    {
        var known = await ScalarAsync(connection, "SELECT 1 FROM dolt_commits WHERE commit_hash = @schema", cancellationToken,
            ("@schema", schemaHead)).ConfigureAwait(false);
        return known is not null &&
            await ReadMergeBaseAsync(connection, localHead, schemaHead, cancellationToken).ConfigureAwait(false) == schemaHead &&
            !await FederationSchemaReleaseProof.HasMigrationHistoryChangeAsync(connection, schemaHead, localHead,
                cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Verifies the exact release in a pinned hub clone and checks the running binary's installed migration manifest.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    /// The release is a single authored history step; routine public commits after it are excluded from the schema operation.</remarks>
    internal static async Task<FederationSchemaRelease> VerifySchemaSourceAsync(FederationProjectRoute source,
        string sourceConnection, string version, string schemaHead, CancellationToken cancellationToken)
    {
        await using var database = source.CreateUntrackedContext();
        var migrations = database.Database.GetMigrations();
        await using var connection = new MySqlConnection(sourceConnection);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var state = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        var parent = await ScalarAsync(connection, """
            SELECT MIN(parent_hash) FROM dolt_commit_ancestors WHERE commit_hash = @schema HAVING COUNT(*) = 1
            """, cancellationToken, ("@schema", schemaHead)).ConfigureAwait(false) as string;
        if (state.Dirty || !FederationHistorySql.IsHash(parent) ||
            await ReadMergeBaseAsync(connection, state.Head, schemaHead, cancellationToken).ConfigureAwait(false) != schemaHead)
            throw new FederationHistoryException("incompatible_schema");

        var migration = await ScalarAsync(connection, """
            SELECT MAX(to_MigrationId) FROM DOLT_DIFF(@parent, @schema, '__EFMigrationsHistory')
            HAVING COUNT(*) = 1 AND SUM(diff_type = 'added') = 1
            """, cancellationToken, ("@parent", parent!), ("@schema", schemaHead)).ConfigureAwait(false) as string;
        if (migration is null || !migrations.Contains(migration, StringComparer.Ordinal))
            throw new FederationHistoryException("incompatible_schema");

        var release = new FederationSchemaRelease(source.ProjectId, source.Branch, Guid.Empty, schemaHead, version,
            schemaHead, migration);
        if (!await FederationSchemaReleaseProof.MatchesTargetAsync(connection, release, cancellationToken).ConfigureAwait(false))
            throw new FederationHistoryException("incompatible_schema");

        await FederationMixedSchemaProof.VerifySchemaPreservesRowsAsync(connection, parent!, schemaHead, cancellationToken)
            .ConfigureAwait(false);
        return release;
    }

    /// <summary>Merges the approved schema object in an isolated branch and exports only a fully verified descendant.</summary>
    /// <remarks>2026-12-16: FR-MCP-186 ac-OldSchemaUnpublishedCommitMergesAfterUpgrade and ac-FeatureBranchSchemaCatchUp,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. No local migrator runs; both native histories are retained.</remarks>
    internal static async Task<(string Branch, string Head)> BuildSchemaCatchUpAsync(FederationProjectRoute owner,
        string sourceBranch, string stageConnection, DirectoryInfo ownerArchive, string localHead,
        FederationSchemaRelease release, DirectoryInfo output, CancellationToken cancellationToken)
    {
        var branch = CandidatePrefix + Guid.NewGuid().ToString("N");
        var isolated = owner.ForIsolatedSeed(stageConnection);
        await using (var sourceDatabase = isolated.ForBranch(sourceBranch).CreateUntrackedContext())
        {
            await sourceDatabase.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var source = (MySqlConnection)sourceDatabase.Database.GetDbConnection();
            await using var transfer = new FederationDetachedRefTransfer(source, ownerArchive, ownsSnapshot: false);
            await transfer.FetchAsync(owner.Branch, localHead, cancellationToken).ConfigureAwait(false);
            await ScalarAsync(source, "CALL DOLT_BRANCH(@branch, @head)", cancellationToken,
                ("@branch", branch), ("@head", localHead)).ConfigureAwait(false);
        }

        await using var database = isolated.ForBranch(branch).CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var candidate = (MySqlConnection)database.Database.GetDbConnection();
        var initial = await FederationHistorySql.ReadStateAsync(candidate, cancellationToken).ConfigureAwait(false);
        if (initial.Head != localHead || initial.Dirty)
            throw new FederationHistoryException("head_changed");

        var common = await ReadMergeBaseAsync(candidate, localHead, release.Commit, cancellationToken).ConfigureAwait(false);
        if (!FederationHistorySql.IsHash(common))
            throw new FederationHistoryException("incompatible_schema");

        if (common == release.Commit)
        {
            // Routine compatible synchronization can retain S1 ancestry while omitting its schema rollout.
            // Replay that exact native change in the private stage, then validate the resulting ledger and rows.
            await ScalarAsync(candidate, "CALL DOLT_CHERRY_PICK(@schema)", cancellationToken,
                ("@schema", release.Commit)).ConfigureAwait(false);
        }
        else
        {
            var message = FederationCommitTrailer.CreateIncoming(owner.Scope, localHead, release.Commit)
                .AppendTo("Integrate authorized federation schema");
            if (common == localHead)
                await ScalarAsync(candidate, "CALL DOLT_MERGE('--ff-only', @schema)", cancellationToken,
                    ("@schema", release.Commit)).ConfigureAwait(false);
            else
                await MergeDivergentAsync(candidate, localHead, release.Commit, message, [], null, cancellationToken)
                    .ConfigureAwait(false);
        }

        return await FinishAsync(database, candidate, localHead, release.Commit, branch, output, [], cancellationToken,
            authorizedSchema: release.Commit).ConfigureAwait(false);
    }
}
