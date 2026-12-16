using System.Globalization;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Checks the native schema release metadata before it can describe an incompatible operation.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
/// TR-MCP-FEDERATION-008 and TEST-MCP-229. Matching metadata does not authorize an owner ref update.</remarks>
internal static class FederationSchemaReleaseProof
{
    /// <summary>Validates the protected ref suffix and pinned native and migration identifiers.</summary>
    internal static bool IsIdentity(string version, string commit, string migrationId) =>
        version is { Length: > 0 and <= 64 } && char.IsAsciiLetterOrDigit(version[0]) &&
        version.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-') &&
        FederationHistorySql.IsHash(commit) && migrationId is { Length: > 0 and <= 150 } &&
        migrationId.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    /// <summary>Proves physical release ancestry and the new versioned history row at the pinned schema commit.</summary>
    internal static async Task<bool> MatchesTargetAsync(MySqlConnection connection, FederationSchemaRelease release,
        CancellationToken cancellationToken)
    {
        if (!IsIdentity(release.Version, release.Commit, release.MigrationId) ||
            !FederationHistorySql.IsHash(release.Target))
            return false;

        var common = await ScalarAsync(connection, "SELECT DOLT_MERGE_BASE(@release, @target)", cancellationToken,
            ("@release", release.Commit), ("@target", release.Target)).ConfigureAwait(false) as string;
        if (common != release.Commit || await FederationMixedSchemaProof.HasSchemaDifferenceAsync(connection,
                release.Commit, release.Target, cancellationToken).ConfigureAwait(false))
            return false;

        var parent = await ScalarAsync(connection, """
            SELECT MIN(parent_hash) FROM dolt_commit_ancestors WHERE commit_hash = @release HAVING COUNT(*) = 1
            """, cancellationToken, ("@release", release.Commit)).ConfigureAwait(false) as string;
        if (!FederationHistorySql.IsHash(parent))
            return false;

        var schemaChanges = await ScalarAsync(connection, """
            SELECT COUNT(*) FROM DOLT_SCHEMA_DIFF(@parent, @release)
            WHERE COALESCE(to_table_name, from_table_name) <> '__EFMigrationsHistory'
            """, cancellationToken, ("@parent", parent!), ("@release", release.Commit)).ConfigureAwait(false);
        if (Convert.ToInt64(schemaChanges, CultureInfo.InvariantCulture) == 0)
            return false;

        var historyChanged = await ScalarAsync(connection, """
            SELECT COUNT(*) FROM DOLT_DIFF_SUMMARY(@parent, @release) WHERE to_table_name = '__EFMigrationsHistory'
            """, cancellationToken, ("@parent", parent!), ("@release", release.Commit)).ConfigureAwait(false);
        if (Convert.ToInt64(historyChanged, CultureInfo.InvariantCulture) != 1)
            return false;

        var history = await ScalarAsync(connection, """
            SELECT to_MigrationId FROM DOLT_DIFF(@parent, @release, '__EFMigrationsHistory')
            WHERE to_MigrationId = @migration AND diff_type = 'added'
            """, cancellationToken, ("@parent", parent!), ("@release", release.Commit),
            ("@migration", release.MigrationId)).ConfigureAwait(false);
        return string.Equals(history as string, release.MigrationId, StringComparison.Ordinal);
    }

    /// <summary>Detects any EF migration-ledger change between two pinned immutable commits.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync,
    /// TR-MCP-FEDERATION-008, TEST-MCP-229. Ordinary synchronization preserves the receiver's installed migrations.</remarks>
    internal static async Task<bool> HasMigrationHistoryChangeAsync(MySqlConnection connection, string from, string to,
        CancellationToken cancellationToken) =>
        await ScalarAsync(connection, """
            SELECT 1 FROM DOLT_DIFF_SUMMARY(@from, @to)
            WHERE COALESCE(to_table_name, from_table_name) = '__EFMigrationsHistory' LIMIT 1
            """, cancellationToken, ("@from", from), ("@to", to)).ConfigureAwait(false) is not null;

    /// <summary>Allows a proven source release's ledger addition to be omitted from a compatible receiver projection.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and
    /// ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008, TEST-MCP-229. The source commit and its release
    /// history remain in the merge ancestry. The receiver keeps its own installed ledger.</remarks>
    internal static async Task<bool> CanPreserveDestinationLedgerAsync(MySqlConnection connection, FederationBranchScope scope,
        Guid epoch, string baseline, string incoming, FederationSchemaRelease? release, CancellationToken cancellationToken)
    {
        if (epoch == Guid.Empty || release is null || release.ProjectId != scope.ProjectId ||
            release.Branch != scope.Branch || release.HubEpoch != epoch || release.Target != incoming ||
            !await MatchesTargetAsync(connection, release, cancellationToken).ConfigureAwait(false) ||
            await HasMigrationHistoryChangeAsync(connection, release.Commit, incoming, cancellationToken).ConfigureAwait(false))
            return false;

        var count = await ScalarAsync(connection, """
            SELECT 1 FROM DOLT_DIFF(@baseline, @incoming, '__EFMigrationsHistory')
            HAVING COUNT(*) = 1 AND SUM(diff_type = 'added' AND BINARY to_MigrationId = BINARY @migration) = 1
            """, cancellationToken, ("@baseline", baseline), ("@incoming", incoming),
            ("@migration", release.MigrationId)).ConfigureAwait(false);
        return count is not null;
    }

    /// <summary>Returns provenance only for the exact node operation that independently verifies the required history.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TEST-MCP-229.</remarks>
    internal static async Task<FederationSchemaRelease?> ResolveRequiredAsync(MySqlConnection connection, FederationBranchScope scope,
        string incoming, Guid epoch, string local, FederationSchemaRelease? release, CancellationToken cancellationToken)
    {
        if (release is null || release.ProjectId != scope.ProjectId || release.Branch != scope.Branch ||
            release.HubEpoch != epoch || release.Target != incoming)
            return null;

        var native = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        if (native.Dirty || native.Head != incoming ||
            !await MatchesTargetAsync(connection, release, cancellationToken).ConfigureAwait(false))
            return null;

        var common = await ScalarAsync(connection, "SELECT DOLT_MERGE_BASE(@release, @local)", cancellationToken,
            ("@release", release.Commit), ("@local", local)).ConfigureAwait(false) as string;
        return FederationHistorySql.IsHash(common) && common != release.Commit ? release : null;
    }
}
