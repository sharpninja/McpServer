using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Checks reviewed main separately from the imported-source accounting at J1.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-JoinCutoverRequiresReviewedMain;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. Only the authenticated public observation can satisfy publication.</remarks>
internal static class FederationJoinReviewedMain
{
    /// <summary>Returns the exact clean and published M1 produced by the normal branch review, or null while it is unresolved.</summary>
    internal static async Task<string?> ReadAsync(FederationProjectRoute main, FederationJoinBase baseline, string importedHead,
        CancellationToken cancellationToken)
    {
        if (main.Branch != "main" || main.ProjectId != baseline.ProjectId || baseline.Branch != "main" ||
            baseline.HubEpoch == Guid.Empty || !FederationHistorySql.IsHash(importedHead))
            throw new InvalidOperationException("invalid_migration_scope");

        await using var context = main.CreateUntrackedContext();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnection)context.Database.GetDbConnection();
        var state = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        if (state.Dirty || state.Head != baseline.PublishedHead || state.Head == baseline.SeedHead || state.Head == importedHead)
            return null;

        var imported = await FederationSeedExecutor.ScalarAsync(connection,
            "SELECT DOLT_MERGE_BASE(@import, @main)", cancellationToken, ("@import", importedHead), ("@main", state.Head))
            .ConfigureAwait(false);
        if (!Equals(imported, importedHead))
            return null;

        var review = await ReadMergeAsync(connection, main.Scope, state.Head, importedHead, cancellationToken).ConfigureAwait(false);
        if (!review)
            return null;

        var violations = await FederationSeedExecutor.ScalarAsync(connection,
            "CALL DOLT_VERIFY_CONSTRAINTS('--all', '--output-only')", cancellationToken).ConfigureAwait(false);
        if (Convert.ToInt64(violations, CultureInfo.InvariantCulture) != 0)
            throw new InvalidOperationException("migration_verification_failed");

        await FederationHubCandidateValidator.VerifyDependenciesAsync(context, cancellationToken).ConfigureAwait(false);
        var after = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        return after == state ? state.Head : null;
    }

    /// <summary>Reads the scoped authored review marker and checks both native parents at the exact M1 hash.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<bool> ReadMergeAsync(MySqlConnection connection, FederationBranchScope scope,
        string main, string imported, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.message, parents.parent_hash, parents.parent_index
            FROM dolt_log m INNER JOIN dolt_commit_ancestors parents ON m.commit_hash = parents.commit_hash
            WHERE m.commit_hash = @main ORDER BY parents.parent_index
            """;
        command.Parameters.AddWithValue("@main", main);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return false;

        var trailer = FederationCommitTrailer.Read(reader.GetString(0));
        if (trailer is null || !trailer.BelongsTo(scope) || trailer.Parent != reader.GetString(1) || reader.GetInt32(2) != 0)
            return false;

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) &&
            reader.GetInt32(2) == 1 && reader.GetString(1) == imported &&
            !await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
    }
}