using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using MySqlConnector;
using QBrainAi.Support.Mcp.Services;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Independently measured typed target evidence for one authored project table.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationSeedTableVerification(string Table, long Rows, string TypedHash);

/// <summary>Durable target data and operation result for a scoped seed request.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-FailedVerifyCannotCutover;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationSeedExecutionReceipt(
    Guid ProjectId, Guid MigrationId, string ManifestHash, string State, long AppliedBatches, long RecognizedBatches,
    long Rows, string? TargetHead, string? VerificationHash, ImmutableArray<FederationSeedTableVerification> Tables)
{
    /// <summary>Local historical audit accounting measured during verification.</summary>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.</remarks>
    public FederationHistoricalAuditPreparation? HistoricalAudit { get; init; }
}

/// <summary>Copies and verifies a reviewed project seed in an isolated, explicitly selected Dolt database.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip, ac-ResumeAfterBatchCommit,
/// ac-FailedVerifyCannotCutover, ac-SourceRetainedAfterCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class FederationSeedExecutor
{
    private const int BatchSize = 128;
    private const string AttemptTable = "qbrain_seed_attempt";

    /// <summary>Copies missing stable pages and records whether each target batch was new or previously committed.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static Task<FederationSeedExecutionReceipt> CopyAsync(
        FederationProjectRoute isolatedRoute, FederationMigrationManifest manifest, FederationSeedProjectReader source,
        bool resume, CancellationToken cancellationToken) =>
        WithTargetAsync(isolatedRoute, FederationSeedAttemptIdentity.FromManifest(manifest), async (context, connection, journal, token) =>
        {
            var authored = source.Tables.Select(table => table.Target.Name).ToHashSet(StringComparer.Ordinal);
            var catalog = await ReadCatalogAsync(connection, token).ConfigureAwait(false);
            if (!catalog.Contains(AttemptTable))
            {
                if (resume)
                    throw new InvalidOperationException("migration_attempt_conflict");
                var headRows = await ScalarAsync(connection, "SELECT COUNT(*) FROM dolt_log", token).ConfigureAwait(false);
                if (Convert.ToInt64(headRows, CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("target_not_empty");
                if (catalog.Count == 0)
                    await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(token).ConfigureAwait(false);

                await VerifyCatalogAsync(connection, source, false, token).ConfigureAwait(false);
                foreach (var table in authored)
                {
                    var rows = await ScalarAsync(connection,
                        "SELECT COUNT(*) FROM " + FederationSeedBatchStore.Quote(table), token).ConfigureAwait(false);
                    if (Convert.ToInt64(rows, CultureInfo.InvariantCulture) != 0)
                        throw new InvalidOperationException("target_not_empty");
                }
            }

            await journal.ReserveAsync(token).ConfigureAwait(false);
            await VerifyCatalogAsync(connection, source, true, token).ConfigureAwait(false);
            var state = await RequireStatusAsync(journal, token).ConfigureAwait(false);
            if (state.Attempt.State is "copied" or "verifying" or "verified")
                return ToReceipt(FederationSeedAttemptIdentity.FromManifest(manifest), state, 0, state.Batches, []);
            if (state.Attempt.State != "running")
                throw new InvalidOperationException("migration_attempt_closed");

            long applied = 0;
            long recognized = 0;
            foreach (var table in source.Tables)
            {
                await foreach (var batch in source.ReadBatchesAsync(table, BatchSize, token).ConfigureAwait(false))
                {
                    if (await journal.ApplyAsync(batch, token).ConfigureAwait(false))
                        applied++;
                    else
                        recognized++;
                }
            }

            await journal.ChangeStateAsync("running", "copied", null, null, token).ConfigureAwait(false);
            return ToReceipt(FederationSeedAttemptIdentity.FromManifest(manifest), await RequireStatusAsync(journal, token).ConfigureAwait(false),
                applied, recognized, []);
        }, cancellationToken);

    /// <summary>Reads the actual Dolt values and creates or confirms the one seed commit when they match.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-FailedVerifyCannotCutover;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// 2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract and FR-MCP-184 ac-AuditReachesHub;
    /// TEST-MCP-231/232. Verification retries reconcile the operator audit under the same target lock.</remarks>
    /// <param name="isolatedRoute">Registered isolated Dolt target.</param>
    /// <param name="manifest">Approved frozen source manifest.</param>
    /// <param name="source">Read transaction over that exact source.</param>
    /// <param name="cancellationToken">Cancels a verification or preparation attempt.</param>
    /// <param name="prepareHistoricalAudit">Prepares inert local audit records before the seed commit.</param>
    /// <param name="recordOperatorVerification">Records the validated immutable head and digest before marking the attempt verified.</param>
    /// <returns>Verified target and local audit evidence for the invocation.</returns>
    internal static Task<FederationSeedExecutionReceipt> VerifyAsync(
        FederationProjectRoute isolatedRoute, FederationMigrationManifest manifest, FederationSeedProjectReader source,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<FederationHistoricalAuditPreparation>>? prepareHistoricalAudit = null,
        Func<string, string, CancellationToken, Task>? recordOperatorVerification = null) =>
        WithTargetAsync(isolatedRoute, FederationSeedAttemptIdentity.FromManifest(manifest), async (_, connection, journal, token) =>
        {
            var state = await RequireStatusAsync(journal, token).ConfigureAwait(false);
            if (state.Attempt.State is not ("copied" or "verifying" or "verified"))
                throw new InvalidOperationException("migration_attempt_closed");

            await VerifyCatalogAsync(connection, source, true, token).ConfigureAwait(false);
            var measurements = ImmutableArray.CreateBuilder<FederationSeedTableVerification>(source.Tables.Length);
            foreach (var table in source.Tables)
            {
                var expected = new List<string>();
                var projection = table.Plan.Table.Projection!;
                await foreach (var page in source.ReadBatchesAsync(table, BatchSize, token).ConfigureAwait(false))
                    expected.AddRange(page.Rows.Select(row => FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, row)));

                var reference = FederationMigrationRowDigest.HashTable(expected);
                var actual = await MeasureTableAsync(connection, table, null, token).ConfigureAwait(false);
                if (expected.Count != table.Plan.Table.ProjectRows || actual.Rows != expected.Count || reference != actual.TypedHash)
                    throw new InvalidOperationException("migration_verification_failed");

                measurements.Add(actual);
            }

            var tables = measurements.MoveToImmutable();
            if (tables.Sum(table => table.Rows) != state.Rows)
                throw new InvalidOperationException("migration_verification_failed");

            var digest = FederationMigrationRowDigest.HashTable(tables.Select(table =>
                FederationMigrationRowDigest.HashRow("seed-verified-table-v1", [table.Table, table.Rows, table.TypedHash])));
            var head = await ReadHeadAsync(connection, token).ConfigureAwait(false);
            if ((state.Attempt.State != "copied" && digest != state.Attempt.VerificationHash) ||
                (state.Attempt.State == "verified" && head != state.Attempt.TargetHead))
                throw new InvalidOperationException("migration_verification_failed");

            var audit = prepareHistoricalAudit is null ? null : await prepareHistoricalAudit(token).ConfigureAwait(false);
            if (state.Attempt.State == "verified")
            {
                if (recordOperatorVerification is not null)
                    await recordOperatorVerification(head, digest, token).ConfigureAwait(false);
                return ToReceipt(FederationSeedAttemptIdentity.FromManifest(manifest), state, 0, state.Batches, tables)
                    with { HistoricalAudit = audit };
            }

            var initialHead = state.Attempt.TargetHead;
            if (state.Attempt.State == "copied")
            {
                initialHead = head;
                await journal.ChangeStateAsync("copied", "verifying", initialHead, digest, token).ConfigureAwait(false);
            }

            var message = $"Seed project {manifest.ProjectId:D} using manifest {manifest.ManifestHash}";
            if (head == initialHead)
                head = await CommitSeedAsync(connection, source.Tables, message, token).ConfigureAwait(false);

            var messageAtHead = await ScalarAsync(connection,
                "SELECT message FROM dolt_log WHERE commit_hash = @head", token, ("@head", head)).ConfigureAwait(false);
            var parentAtHead = await ScalarAsync(connection,
                "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash = @head AND parent_index = 0",
                token, ("@head", head)).ConfigureAwait(false);
            if (!Equals(messageAtHead, message) || !Equals(parentAtHead, initialHead))
                throw new InvalidOperationException("migration_verification_failed");

            foreach (var table in source.Tables)
            {
                var committed = await MeasureTableAsync(connection, table, head, token).ConfigureAwait(false);
                if (committed != tables.Single(item => item.Table == table.Target.Name))
                    throw new InvalidOperationException("migration_verification_failed");
            }

            if (recordOperatorVerification is not null)
                await recordOperatorVerification(head, digest, token).ConfigureAwait(false);
            await journal.ChangeStateAsync("verifying", "verified", head, digest, token).ConfigureAwait(false);
            return ToReceipt(FederationSeedAttemptIdentity.FromManifest(manifest), await RequireStatusAsync(journal, token).ConfigureAwait(false),
                0, state.Batches, tables) with { HistoricalAudit = audit };
        }, cancellationToken);

    /// <summary>Reads the durable seed status without opening a source or rewriting the target.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static Task<FederationSeedExecutionReceipt> StatusAsync(
        FederationProjectRoute isolatedRoute, FederationSeedAttemptIdentity identity, CancellationToken cancellationToken) =>
        WithTargetAsync(isolatedRoute, identity, async (_, _, journal, token) =>
            ToReceipt(identity, await RequireStatusAsync(journal, token).ConfigureAwait(false), 0, 0, []), cancellationToken);

    /// <summary>Closes an attempt before any routing change and retains its journal and staged data.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover and ac-SourceRetainedAfterCutover;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static Task<FederationSeedExecutionReceipt> AbortAsync(
        FederationProjectRoute isolatedRoute, FederationSeedAttemptIdentity identity, CancellationToken cancellationToken) =>
        WithTargetAsync(isolatedRoute, identity, async (_, _, journal, token) =>
        {
            var existing = await RequireStatusAsync(journal, token).ConfigureAwait(false);
            if (existing.Attempt.State != "aborted")
                await journal.ChangeStateAsync(existing.Attempt.State, "aborted", existing.Attempt.TargetHead,
                    existing.Attempt.VerificationHash, token).ConfigureAwait(false);

            return ToReceipt(identity, await RequireStatusAsync(journal, token).ConfigureAwait(false), 0, 0, []);
        }, cancellationToken);

    /// <summary>Runs one seed command on an exact branch connection while holding its server-local project mutex.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-FailedVerifyCannotCutover;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task<FederationSeedExecutionReceipt> WithTargetAsync(
        FederationProjectRoute route, FederationSeedAttemptIdentity manifest,
        Func<McpDbContext, MySqlConnection, FederationSeedBatchStore, CancellationToken, Task<FederationSeedExecutionReceipt>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(manifest);
        if (route.ProjectId != manifest.ProjectId || route.SchemaVersion != manifest.TargetSchema || route.Branch != "main")
            throw new InvalidOperationException("invalid_migration_scope");

        var workspace = new WorkspaceContext();
        workspace.BindProject(route);
        var options = new DbContextOptionsBuilder<McpDbContext>();
        route.ConfigureDatabase(options);
        await using var context = new McpDbContext(options.Options, workspace);
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnection)context.Database.GetDbConnection();
        var name = "qbrain-seed:" + manifest.ProjectId.ToString("N");
        var held = await ScalarAsync(connection, "SELECT GET_LOCK(@name, 0)", cancellationToken, ("@name", name))
            .ConfigureAwait(false);
        if (Convert.ToInt64(held, CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException("migration_attempt_conflict");

        try
        {
            return await operation(context, connection, new FederationSeedBatchStore(connection, manifest), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (connection.State == System.Data.ConnectionState.Open)
                await ScalarAsync(connection, "SELECT RELEASE_LOCK(@name)", CancellationToken.None, ("@name", name))
                    .ConfigureAwait(false);
        }
    }

    /// <summary>Verifies the exact authored catalog and its primary, unique and foreign constraints.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task VerifyCatalogAsync(
        MySqlConnection connection, FederationSeedProjectReader source, bool journalExists, CancellationToken cancellationToken)
    {
        var expected = source.Tables.Select(table => table.Target.Name).ToHashSet(StringComparer.Ordinal);
        if (journalExists)
            expected.UnionWith([AttemptTable, "qbrain_seed_batch"]);

        var actual = await ReadCatalogAsync(connection, cancellationToken).ConfigureAwait(false);
        if (!expected.SetEquals(actual))
            throw new InvalidOperationException("incompatible_schema");

        // 2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.
        var mapped = source.Tables.Select(table => table.Target).ToArray();
        await DoltMigrationSchema.VerifyProjectColumnsAsync(connection, mapped, cancellationToken).ConfigureAwait(false);
        await DoltSchemaKeys.VerifyInstalledAsync(connection, mapped, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads base table names from the exact connected Dolt database.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<HashSet<string>> ReadCatalogAsync(MySqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT table_name FROM information_schema.tables
            WHERE table_schema = DATABASE() AND table_type = 'BASE TABLE' AND table_name NOT LIKE 'dolt\_%'
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var tables = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            tables.Add(reader.GetString(0));

        return tables;
    }

    /// <summary>Measures canonical target rows without constructing the hash from provider-specific values.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-FailedVerifyCannotCutover;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview. Shares the canonical target read with join inventory.</remarks>
    internal static async Task<FederationSeedTableVerification> MeasureTableAsync(
        MySqlConnection connection, FederationSeedProjectTable table, string? head, CancellationToken cancellationToken)
    {
        var hashes = new List<string>();
        var projection = table.Plan.Table.Projection!;
        await foreach (var values in ReadTargetRowsAsync(connection, table, head, cancellationToken).ConfigureAwait(false))
            hashes.Add(FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, values));

        return new(table.Target.Name, hashes.Count, FederationMigrationRowDigest.HashTable(hashes));
    }

    /// <summary>Reads canonical target rows from the working set or one immutable Dolt commit.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.
    /// Uses the same projection and type conversion as seed verification.</remarks>
    internal static async IAsyncEnumerable<object?[]> ReadTargetRowsAsync(
        MySqlConnection connection, FederationSeedProjectTable table, string? head,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var projection = table.Plan.Table.Projection!;
        var columns = string.Join(", ", projection.Columns.Select(column =>
        {
            var name = FederationSeedBatchStore.Quote(column.Name);
            return column.ValueKind == FederationMigrationValueKind.Boolean ? $"CAST({name} AS SIGNED)" : name;
        }));
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {columns} FROM {FederationSeedBatchStore.Quote(table.Target.Name)}";
        if (head is not null)
        {
            command.CommandText += " AS OF @head";
            command.Parameters.AddWithValue("@head", head);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var values = new object?[projection.Columns.Length];
            try
            {
                for (var index = 0; index < values.Length; index++)
                    values[index] = FederationMigrationRowDigest.ReadProviderValue(reader.GetValue(index),
                        projection.Columns[index], McpDatabaseProviderKind.Dolt);
            }
            catch (InvalidOperationException exception)
            {
                throw new InvalidOperationException("migration_verification_failed", exception);
            }

            yield return values;
        }
    }

    /// <summary>Stages only authored tables and returns the resulting initial project commit.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<string> CommitSeedAsync(MySqlConnection connection,
        ImmutableArray<FederationSeedProjectTable> tables, string message, CancellationToken cancellationToken, bool allowEmpty = false)
    {
        await using var stage = connection.CreateCommand();
        var names = tables.Select((_, index) => "@table" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
        stage.CommandText = $"CALL DOLT_ADD({string.Join(", ", names)})";
        for (var index = 0; index < names.Length; index++)
            stage.Parameters.AddWithValue(names[index], tables[index].Target.Name);

        await stage.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        var allowed = tables.Select(table => table.Target.Name).ToHashSet(StringComparer.Ordinal);
        await using (var staged = connection.CreateCommand())
        {
            staged.CommandText = "SELECT table_name FROM dolt_status WHERE staged = 1";
            await using var reader = await staged.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!allowed.Contains(reader.GetString(0)))
                    throw new InvalidOperationException("migration_verification_failed");
            }
        }

        var commit = allowEmpty
            ? "CALL DOLT_COMMIT('--allow-empty', '-m', @message, '--author', 'QBrain Migration <migration@localhost>')"
            : "CALL DOLT_COMMIT('-m', @message, '--author', 'QBrain Seed <seed@localhost>')";
        var result = await ScalarAsync(connection, commit,
            cancellationToken, ("@message", message)).ConfigureAwait(false);
        var head = await ReadHeadAsync(connection, cancellationToken).ConfigureAwait(false);
        if (!Equals(result, head))
            throw new InvalidOperationException("migration_verification_failed");

        return head;
    }

    /// <summary>Reads the current project history ref without modifying the working set.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<string> ReadHeadAsync(MySqlConnection connection, CancellationToken cancellationToken) =>
        await ScalarAsync(connection, "SELECT DOLT_HASHOF('HEAD')", cancellationToken).ConfigureAwait(false) as string
        ?? throw new InvalidOperationException("migration_verification_failed");

    /// <summary>Reads a single native result with explicitly bound SQL values.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<object?> ScalarAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken,
        params (string Name, object Value)[] values)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value);

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Finds the exact previously reserved seed and rejects a missing attempt.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task<(FederationSeedAttempt Attempt, long Batches, long Rows)> RequireStatusAsync(
        FederationSeedBatchStore journal, CancellationToken cancellationToken) =>
        await journal.ReadStatusAsync(cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("migration_attempt_conflict");

    /// <summary>Formats scoped evidence without credentials or legacy source paths.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static FederationSeedExecutionReceipt ToReceipt(FederationSeedAttemptIdentity manifest,
        (FederationSeedAttempt Attempt, long Batches, long Rows) status,
        long applied, long recognized, ImmutableArray<FederationSeedTableVerification> tables) =>
        new(manifest.ProjectId, manifest.MigrationId, manifest.ManifestHash, status.Attempt.State, applied, recognized,
            status.Rows, status.Attempt.TargetHead, status.Attempt.VerificationHash, tables);
}
