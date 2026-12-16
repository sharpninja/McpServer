using System.Collections.Immutable;
using System.Globalization;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>One stable page of already mapped rows for an isolated project seed.</summary>
/// <param name="Table">Authored Dolt table verified against the enrolled project model.</param>
/// <param name="Projection">Exact ordered logical columns carried by each row.</param>
/// <param name="FirstKey">Canonical first original key in the source page.</param>
/// <param name="LastKey">Canonical last original key in the source page.</param>
/// <param name="Rows">Mapped target values in the source's stable key order.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationSeedBatch(
    string Table, FederationMigrationProjection Projection, string FirstKey, string LastKey, ImmutableArray<object?[]> Rows)
{
    /// <summary>Target columns stored by the Dolt DateTime converter with a UTC Z suffix.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal ImmutableHashSet<string> DateTimeColumns { get; init; } = ImmutableHashSet<string>.Empty;

    /// <summary>Exact authored primary-key positions for a reviewed join page.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal ImmutableArray<int> KeyIndexes { get; init; } = [];

    /// <summary>Identifies rows in this page that replace an existing, explicitly reviewed primary key.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal ImmutableHashSet<int> UpdateIndexes { get; init; } = ImmutableHashSet<int>.Empty;
}

/// <summary>Atomically stores approved pages and their resume journal in one isolated Dolt working set.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit, ac-ChangedSnapshotRejected,
/// ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235. Journal tables stay out of seed history.</remarks>
internal sealed class FederationSeedBatchStore(MySqlConnection connection, FederationSeedAttemptIdentity plan)
{
    /// <summary>Binds the target journal to an independently verified manifest.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal FederationSeedBatchStore(MySqlConnection connection, FederationMigrationManifest manifest)
        : this(connection, FederationSeedAttemptIdentity.FromManifest(manifest))
    {
    }

    private readonly string _project = plan.ProjectId.ToString("D");
    private readonly string _migration = plan.MigrationId.ToString("D");

    /// <summary>Establishes the project reservation and binds it to the approved source and manifest.</summary>
    /// <param name="cancellationToken">Cancels target preparation before the reservation is recorded.</param>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal async Task ReserveAsync(CancellationToken cancellationToken)
    {
        await ExecuteAsync(null,
            "SET @@SESSION.dolt_transaction_commit = 0, @@SESSION.dolt_allow_commit_conflicts = 0, @@SESSION.dolt_force_transaction_commit = 0",
            cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(null, """
            INSERT INTO dolt_ignore (pattern, ignored) VALUES ('qbrain_seed_attempt', 1), ('qbrain_seed_batch', 1)
            ON DUPLICATE KEY UPDATE ignored = 1
            """, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(null, """
            CREATE TABLE IF NOT EXISTS qbrain_seed_attempt (
                project_id VARCHAR(36) PRIMARY KEY, migration_id VARCHAR(36) NOT NULL, source_hash CHAR(64) NOT NULL,
                manifest_hash CHAR(64) NOT NULL, state VARCHAR(24) NOT NULL, version BIGINT NOT NULL,
                target_head VARCHAR(64) NULL, verification_hash CHAR(64) NULL, write_fence CHAR(32) NULL)
            """, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(null, """
            CREATE TABLE IF NOT EXISTS qbrain_seed_batch (
                project_id VARCHAR(36) NOT NULL, migration_id VARCHAR(36) NOT NULL, batch_id CHAR(64) NOT NULL,
                table_name VARCHAR(128) NOT NULL, first_key CHAR(64) NOT NULL, last_key CHAR(64) NOT NULL,
                rows_copied BIGINT NOT NULL, typed_hash CHAR(64) NOT NULL,
                PRIMARY KEY (project_id, migration_id, batch_id))
            """, cancellationToken).ConfigureAwait(false);

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var previous = await ReadAttemptAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (previous is not null)
        {
            RequireAttempt(previous);
            return;
        }

        await ExecuteAsync(transaction, """
            INSERT INTO qbrain_seed_attempt
                (project_id, migration_id, source_hash, manifest_hash, state, version)
            VALUES (@project, @migration, @source, @manifest, 'running', 0)
            """, cancellationToken, ("@project", _project), ("@migration", _migration),
            ("@source", plan.SourceFingerprint), ("@manifest", plan.ManifestHash)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Commits a verified page or recognizes that the same page was already committed.</summary>
    /// <param name="batch">Deterministic page from the already verified frozen source.</param>
    /// <param name="cancellationToken">Cancels the SQL transaction before its commit.</param>
    /// <returns>True only when this call committed project rows.</returns>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ChangedSnapshotRejected;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal async Task<bool> ApplyAsync(FederationSeedBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Rows.IsDefaultOrEmpty || batch.Rows.Any(row => row.Length != batch.Projection.Columns.Length))
            throw new InvalidOperationException("migration_verification_failed");

        var id = FederationMigrationRowDigest.HashRow("seed-batch-v1", [batch.Table, batch.FirstKey, batch.LastKey]);
        var digest = FederationMigrationRowDigest.HashTable(batch.Rows.Select((row, index) =>
        {
            var hash = FederationMigrationRowDigest.HashRow(batch.Projection.SchemaIdentity, row);
            return batch.UpdateIndexes.Count == 0 ? hash
                : FederationMigrationRowDigest.HashRow("join-page-row-v1", [index, batch.UpdateIndexes.Contains(index), hash]);
        }));
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var attempt = await ReadAttemptAsync(transaction, cancellationToken).ConfigureAwait(false);
        RequireAttempt(attempt);
        if (attempt!.State != "running")
            throw new InvalidOperationException("migration_attempt_closed");

        await using (var check = CreateCommand(transaction, """
                SELECT rows_copied, typed_hash FROM qbrain_seed_batch
                WHERE project_id = @project AND migration_id = @migration AND batch_id = @id
                """, ("@project", _project), ("@migration", _migration), ("@id", id)))
        {
            await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.GetInt64(0) != batch.Rows.Length || reader.GetString(1) != digest)
                    throw new InvalidOperationException("migration_verification_failed");

                return false;
            }
        }

        await WriteRowsAsync(transaction, batch, cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(transaction, """
            INSERT INTO qbrain_seed_batch
                (project_id, migration_id, batch_id, table_name, first_key, last_key, rows_copied, typed_hash)
            VALUES (@project, @migration, @id, @table, @first, @last, @rows, @hash)
            """, cancellationToken, ("@project", _project), ("@migration", _migration), ("@id", id),
            ("@table", batch.Table), ("@first", batch.FirstKey), ("@last", batch.LastKey),
            ("@rows", batch.Rows.Length), ("@hash", digest)).ConfigureAwait(false);
        await TransitionAsync(transaction, attempt, "running", null, null, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Applies inserts and explicit primary-key updates inside the same transaction as the page journal.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// A uniqueness conflict on a non-key field can never choose a destination row.</remarks>
    private async Task WriteRowsAsync(MySqlTransaction transaction, FederationSeedBatch batch, CancellationToken cancellationToken)
    {
        var columns = batch.Projection.Columns.Select(column => Quote(column.Name)).ToArray();
        var parameters = Enumerable.Range(0, batch.Projection.Columns.Length)
            .Select(index => "@value" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
        var table = Quote(batch.Table);
        await using var insert = CreateCommand(transaction,
            $"INSERT INTO {table} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", parameters)})");
        await using var update = batch.UpdateIndexes.Count == 0 ? null : CreateCommand(transaction,
            BuildUpdateSql(batch, table, columns, parameters));
        foreach (var parameter in parameters)
        {
            insert.Parameters.AddWithValue(parameter, DBNull.Value);
            update?.Parameters.AddWithValue(parameter, DBNull.Value);
        }

        for (var rowIndex = 0; rowIndex < batch.Rows.Length; rowIndex++)
        {
            var row = batch.Rows[rowIndex];
            var command = batch.UpdateIndexes.Contains(rowIndex) ? update! : insert;
            for (var index = 0; index < row.Length; index++)
                command.Parameters[index].Value = row[index] switch
                {
                    DateTimeOffset instant when batch.DateTimeColumns.Contains(batch.Projection.Columns[index].Name) =>
                        instant.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                    DateTimeOffset instant => instant.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    null => DBNull.Value,
                    var value => value,
                };

            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("migration_verification_failed");
        }
    }

    /// <summary>Builds a reviewed update with all authored primary-key columns fixed in the predicate.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static string BuildUpdateSql(FederationSeedBatch batch, string table, string[] columns, string[] parameters)
    {
        if (batch.KeyIndexes.IsDefaultOrEmpty || batch.KeyIndexes.Length >= columns.Length ||
            batch.KeyIndexes.Any(index => index < 0 || index >= columns.Length) ||
            batch.UpdateIndexes.Any(index => index < 0 || index >= batch.Rows.Length))
            throw new InvalidOperationException("migration_verification_failed");

        var changes = Enumerable.Range(0, columns.Length).Where(index => !batch.KeyIndexes.Contains(index))
            .Select(index => $"{columns[index]} = {parameters[index]}");
        var keys = batch.KeyIndexes.Select(index => $"{columns[index]} = {parameters[index]}");
        return $"UPDATE {table} SET {string.Join(", ", changes)} WHERE {string.Join(" AND ", keys)}";
    }

    /// <summary>Reads the durable status after transport interruption or process restart.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The attempt record and accumulated row totals, or null before reservation.</returns>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal async Task<(FederationSeedAttempt Attempt, long Batches, long Rows)?> ReadStatusAsync(CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var attempt = await ReadAttemptAsync(transaction, cancellationToken).ConfigureAwait(false);
        if (attempt is null)
            return null;

        RequireAttempt(attempt);
        await using var command = CreateCommand(transaction, """
            SELECT COUNT(*), CAST(SUM(CAST(rows_copied AS DECIMAL(38, 0))) AS SIGNED) FROM qbrain_seed_batch
            WHERE project_id = @project AND migration_id = @migration
            """, ("@project", _project), ("@migration", _migration));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("migration_verification_failed");

        return (attempt, reader.GetInt64(0), reader.IsDBNull(1) ? 0 : reader.GetInt64(1));
    }

    /// <summary>Persists a lifecycle transition only while the expected previous state still holds.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal async Task ChangeStateAsync(
        string from, string to, string? head, string? verification, CancellationToken cancellationToken)
    {
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var attempt = await ReadAttemptAsync(transaction, cancellationToken).ConfigureAwait(false);
        RequireAttempt(attempt);
        if (attempt!.State != from)
            throw new InvalidOperationException("migration_attempt_closed");

        await TransitionAsync(transaction, attempt, to, head, verification, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes the shared attempt version so competing transactions conflict at the same reservation.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private async Task TransitionAsync(
        MySqlTransaction transaction, FederationSeedAttempt attempt, string state, string? head,
        string? verification, CancellationToken cancellationToken)
    {
        var changed = await ExecuteAsync(transaction, """
            UPDATE qbrain_seed_attempt
            SET state = @state, version = version + 1, target_head = @head, verification_hash = @verification, write_fence = @fence
            WHERE project_id = @project AND migration_id = @migration AND version = @version
            """, cancellationToken, ("@state", state), ("@head", head), ("@verification", verification),
            ("@project", _project), ("@migration", _migration), ("@version", attempt.Version),
            ("@fence", Guid.NewGuid().ToString("N"))).ConfigureAwait(false);
        if (changed != 1)
            throw new InvalidOperationException("migration_attempt_conflict");
    }

    /// <summary>Reads the project reservation in the caller's SQL transaction.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private async Task<FederationSeedAttempt?> ReadAttemptAsync(MySqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var query = CreateCommand(transaction, """
            SELECT migration_id, source_hash, manifest_hash, state, version, target_head, verification_hash
            FROM qbrain_seed_attempt WHERE project_id = @project
            """, ("@project", _project));
        await using var reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        return new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetInt64(4), reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    /// <summary>Refuses a foreign reservation, replaced source or revised transform before target writes.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private void RequireAttempt(FederationSeedAttempt? attempt)
    {
        if (attempt is null || attempt.MigrationId != _migration)
            throw new InvalidOperationException("migration_attempt_conflict");
        if (attempt.SourceHash != plan.SourceFingerprint)
            throw new InvalidOperationException("migration_source_changed");
        if (attempt.ManifestHash != plan.ManifestHash)
            throw new InvalidOperationException("migration_verification_failed");
    }

    /// <summary>Executes parameterized SQL on the target connection and optional attempt transaction.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private async Task<int> ExecuteAsync(MySqlTransaction? transaction, string sql, CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = CreateCommand(transaction, sql, parameters);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Builds target SQL with bound values on the selected connection.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private MySqlCommand CreateCommand(
        MySqlTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);

        return command;
    }

    /// <summary>Escapes identifiers supplied by the reviewed project table model.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static string Quote(string identifier) =>
        "`" + identifier.Replace("`", "``", StringComparison.Ordinal) + "`";
}

/// <summary>Exact scope and source evidence used to address a durable seed attempt.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ChangedSnapshotRejected;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationSeedAttemptIdentity(
    Guid ProjectId, Guid MigrationId, string TargetSchema, string ManifestHash, string SourceFingerprint)
{
    /// <summary>Extracts the fields also available to status and abort when the source is offline.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static FederationSeedAttemptIdentity FromManifest(FederationMigrationManifest manifest) =>
        new(manifest.ProjectId, manifest.MigrationId, manifest.TargetSchema, manifest.ManifestHash, manifest.SourceFingerprint);
}

/// <summary>Immutable readback of the target's local seed reservation.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationSeedAttempt(
    string MigrationId, string SourceHash, string ManifestHash, string State, long Version,
    string? TargetHead, string? VerificationHash);
