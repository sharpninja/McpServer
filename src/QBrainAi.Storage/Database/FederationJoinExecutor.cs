using System.Collections.Immutable;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Writes one exact reviewed legacy import on a separately registered migration branch.</summary>
/// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor, ac-MigrationJoinDivergentRowRequiresReview,
/// and ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235. This creates J1 before merge or publication.</remarks>
internal static class FederationJoinExecutor
{
    /// <summary>Applies reviewed pages, persists the decision record, and verifies the direct native descendant of C0.</summary>
    /// <param name="connection">Open connection scoped to the registered isolated migration branch.</param>
    /// <param name="branch">Exact migration branch derived from the enrolled creator tag and migration identifier.</param>
    /// <param name="seedHead">Immutable C0 pin from the authorized hub.</param>
    /// <param name="identity">Exact project, frozen source and approved reviewed manifest.</param>
    /// <param name="source">Verified frozen source for checking the target schema.</param>
    /// <param name="import">Prepared reviewed pages and expected catalog derived from that source and C0.</param>
    /// <param name="recordDecisions">Persists or verifies the same durable inert review record before any commit.</param>
    /// <param name="cancellationToken">Cancels the call. Retrying recognizes prior native commits by their exact manifest.</param>
    /// <returns>The independently read-back native import commit hash.</returns>
    internal static async Task<string> ExecuteAsync(MySqlConnection connection, string branch, string seedHead,
        FederationSeedAttemptIdentity identity, FederationSeedProjectReader source, FederationJoinPreparation import,
        Func<CancellationToken, Task> recordDecisions, CancellationToken cancellationToken)
    {
        if (!FederationHistorySql.IsHash(seedHead) || !branch.StartsWith("migration/", StringComparison.Ordinal) ||
            !branch.EndsWith("/" + identity.MigrationId.ToString("D"), StringComparison.Ordinal) ||
            !Equals(await FederationSeedExecutor.ScalarAsync(connection, "SELECT ACTIVE_BRANCH()", cancellationToken)
                .ConfigureAwait(false), branch) || import.Inventory.Any(row => row.SelectedHash is null))
            throw new InvalidOperationException("invalid_migration_scope");

        var lockName = "qbrain-join:" + identity.ProjectId.ToString("N");
        var held = await FederationSeedExecutor.ScalarAsync(connection, "SELECT GET_LOCK(@name, 0)", cancellationToken,
            ("@name", lockName)).ConfigureAwait(false);
        if (!Equals(Convert.ToInt64(held, System.Globalization.CultureInfo.InvariantCulture), 1L))
            throw new InvalidOperationException("migration_attempt_conflict");

        try
        {
            return await ExecuteLockedAsync(connection, seedHead, identity, source, import, recordDecisions, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (connection.State == System.Data.ConnectionState.Open)
                await FederationSeedExecutor.ScalarAsync(connection, "SELECT RELEASE_LOCK(@name)", CancellationToken.None,
                    ("@name", lockName)).ConfigureAwait(false);
        }
    }

    /// <summary>Serializes staging and native commit reconciliation under the project lock.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-ResumeAfterBatchCommit.</remarks>
    private static async Task<string> ExecuteLockedAsync(MySqlConnection connection, string seedHead,
        FederationSeedAttemptIdentity identity, FederationSeedProjectReader source, FederationJoinPreparation import,
        Func<CancellationToken, Task> recordDecisions, CancellationToken cancellationToken)
    {
        var head = await FederationSeedExecutor.ReadHeadAsync(connection, cancellationToken).ConfigureAwait(false);
        var catalog = await FederationSeedExecutor.ReadCatalogAsync(connection, cancellationToken).ConfigureAwait(false);
        var initialized = catalog.Contains("qbrain_seed_attempt");
        if (!initialized)
        {
            await FederationSeedExecutor.VerifyCatalogAsync(connection, source, false, cancellationToken).ConfigureAwait(false);
            if (head != seedHead || (await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false)).Dirty)
                throw new InvalidOperationException("migration_verification_failed");
        }

        var journal = new FederationSeedBatchStore(connection, identity);
        await journal.ReserveAsync(cancellationToken).ConfigureAwait(false);
        await FederationSeedExecutor.VerifyCatalogAsync(connection, source, true, cancellationToken).ConfigureAwait(false);
        var state = await journal.ReadStatusAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("migration_verification_failed");
        var digest = HashCatalog(import);
        var message = CommitMessage(identity);
        if (state.Attempt.State == "running")
        {
            if (head != seedHead)
                throw new InvalidOperationException("migration_verification_failed");

            foreach (var page in import.Pages)
                await journal.ApplyAsync(page, cancellationToken).ConfigureAwait(false);

            await VerifyTablesAsync(connection, source, import.ExpectedTables, null, cancellationToken).ConfigureAwait(false);
            await recordDecisions(cancellationToken).ConfigureAwait(false);
            await journal.ChangeStateAsync("running", "verifying", seedHead, digest, cancellationToken).ConfigureAwait(false);
        }
        else if (state.Attempt.State is "verifying" or "verified" && state.Attempt.VerificationHash == digest &&
            state.Attempt.TargetHead == (state.Attempt.State == "verifying" ? seedHead : head))
        {
            await recordDecisions(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException("migration_verification_failed");
        }

        await VerifyTablesAsync(connection, source, import.ExpectedTables, null, cancellationToken).ConfigureAwait(false);
        if (head == seedHead && state.Attempt.State != "verified")
            head = await FederationSeedExecutor.CommitSeedAsync(connection, source.Tables, message, cancellationToken,
                allowEmpty: true).ConfigureAwait(false);
        await VerifyCommitAsync(connection, head, seedHead, message, cancellationToken).ConfigureAwait(false);
        await VerifyTablesAsync(connection, source, import.ExpectedTables, head, cancellationToken).ConfigureAwait(false);
        if (state.Attempt.State != "verified")
            await journal.ChangeStateAsync("verifying", "verified", head, digest, cancellationToken).ConfigureAwait(false);
        return head;
    }

    /// <summary>Independently rechecks the exact immutable J1 and verified attempt without opening a write path.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor and ac-JoinCutoverRequiresReviewedMain;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<string> VerifyAsync(MySqlConnection connection, string branch, string seedHead,
        FederationSeedAttemptIdentity identity, FederationSeedProjectReader source, FederationJoinPreparation import,
        CancellationToken cancellationToken)
    {
        if (!FederationHistorySql.IsHash(seedHead) ||
            !Equals(await FederationSeedExecutor.ScalarAsync(connection, "SELECT ACTIVE_BRANCH()", cancellationToken)
                .ConfigureAwait(false), branch))
            throw new InvalidOperationException("invalid_migration_scope");

        await FederationSeedExecutor.VerifyCatalogAsync(connection, source, true, cancellationToken).ConfigureAwait(false);
        var journal = new FederationSeedBatchStore(connection, identity);
        var status = await journal.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
        var head = await FederationSeedExecutor.ReadHeadAsync(connection, cancellationToken).ConfigureAwait(false);
        if (status is null || status.Value.Attempt.State != "verified" || status.Value.Attempt.TargetHead != head ||
            status.Value.Attempt.VerificationHash != HashCatalog(import))
            throw new InvalidOperationException("migration_verification_failed");

        await VerifyCommitAsync(connection, head, seedHead, CommitMessage(identity), cancellationToken).ConfigureAwait(false);
        await VerifyTablesAsync(connection, source, import.ExpectedTables, head, cancellationToken).ConfigureAwait(false);
        if (await FederationSeedExecutor.ReadHeadAsync(connection, cancellationToken).ConfigureAwait(false) != head)
            throw new InvalidOperationException("migration_verification_failed");
        return head;
    }

    /// <summary>Hashes the independently accounted typed table measurements in the verified attempt.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static string HashCatalog(FederationJoinPreparation import) =>
        FederationMigrationRowDigest.HashTable(import.ExpectedTables.Select(table =>
            FederationMigrationRowDigest.HashRow("join-verified-table-v1", [table.Table, table.Rows, table.TypedHash])));

    /// <summary>Builds the native immutable marker for this exact migration and approved manifest.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static string CommitMessage(FederationSeedAttemptIdentity identity) =>
        $"Join migration {identity.MigrationId:D} using manifest {identity.ManifestHash}";

    /// <summary>Verifies all canonical project rows against the independently computed C0-plus-approved-rows result.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task VerifyTablesAsync(MySqlConnection connection, FederationSeedProjectReader source,
        ImmutableArray<FederationSeedTableVerification> expected, string? head, CancellationToken cancellationToken)
    {
        foreach (var table in source.Tables)
        {
            var actual = await FederationSeedExecutor.MeasureTableAsync(connection, table, head, cancellationToken)
                .ConfigureAwait(false);
            if (actual != expected.Single(item => item.Table == table.Target.Name))
                throw new InvalidOperationException("migration_verification_failed");
        }
    }

    /// <summary>Accepts exactly one J1 parent, the C0 pin, with the persisted manifest in Dolt history.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task VerifyCommitAsync(MySqlConnection connection, string head, string seedHead, string message,
        CancellationToken cancellationToken)
    {
        var actual = await FederationSeedExecutor.ScalarAsync(connection,
            "SELECT message FROM dolt_log WHERE commit_hash = @head", cancellationToken, ("@head", head)).ConfigureAwait(false);
        var parent = await FederationSeedExecutor.ScalarAsync(connection,
            "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash = @head AND parent_index = 0",
            cancellationToken, ("@head", head)).ConfigureAwait(false);
        var parentCount = await FederationSeedExecutor.ScalarAsync(connection,
            "SELECT COUNT(*) FROM dolt_commit_ancestors WHERE commit_hash = @head", cancellationToken,
            ("@head", head)).ConfigureAwait(false);
        if (!Equals(actual, message) || !Equals(parent, seedHead) ||
            Convert.ToInt64(parentCount, System.Globalization.CultureInfo.InvariantCulture) != 1L)
            throw new InvalidOperationException("migration_verification_failed");

        await FederationHistorySql.RequireUnchangedSchemaAsync(connection, seedHead, head, cancellationToken).ConfigureAwait(false);
    }
}