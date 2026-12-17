using System.Data.Common;
using System.Text;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Identifies the immutable Dolt head and three native row roots on the selected branch.</summary>
/// <remarks>2026-12-08: FR-MCP-175 ac-SaveDoesNotPublish and FR-MCP-189 ac-PreviewChangeRequiresReview.</remarks>
public sealed record FederationHistoryState(string Head, string CommittedRoot, string WorkingSet, string StagedRoot)
{
    /// <summary>Reports whether either native row root differs from the committed root.</summary>
    public bool Dirty => !string.Equals(CommittedRoot, WorkingSet, StringComparison.Ordinal) ||
        !string.Equals(CommittedRoot, StagedRoot, StringComparison.Ordinal);
}

/// <summary>One native row change for a versioned project table.</summary>
/// <remarks>2026-12-08: FR-MCP-184 ac-CommitPreviewBlocksSecret and FR-MCP-189 ac-PreviewChangeRequiresReview.</remarks>
public sealed record FederationHistoryChange(
    string Table, string Kind, IReadOnlyDictionary<string, object?> Before, IReadOnlyDictionary<string, object?> After);

/// <summary>One branch-bound native commit, after sanitization and internal metadata removal.</summary>
/// <remarks>2026-12-08: FR-MCP-175 ac-VersionCommitTriggersSync and TEST-MCP-223.</remarks>
public sealed record FederationHistoryEntry(string Hash, string? Parent, string Author, DateTime CommittedAt, string Message);

/// <summary>Reads Dolt status, ancestry and typed changes from an already branch-verified connection.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, TR-MCP-FEDERATION-002/011/016. Uses the native hash and Diff table functions.</remarks>
internal static class FederationHistorySql
{
    /// <summary>Recognizes Dolt's lowercase, unpadded base-32 hash representation.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, TR-MCP-FEDERATION-004 and TEST-MCP-225.</remarks>
    internal static bool IsHash(string? value) =>
        value is { Length: 32 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'v');

    /// <summary>Reads head and native committed, working and staged roots in one observation.</summary>
    internal static async Task<FederationHistoryState> ReadStateAsync(
        DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT DOLT_HASHOF('HEAD'), DOLT_HASHOF_DB('HEAD'), DOLT_HASHOF_DB('WORKING'), DOLT_HASHOF_DB('STAGED')";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            throw new FederationHistoryException("not_found");

        return new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
    }

    /// <summary>Enumerates changed rows for the selected revisions and refuses unapproved table or schema changes.</summary>
    /// <remarks>2026-12-11: FR-MCP-182 ac-OfflineHumanIdPublicationDenied, FR-MCP-186
    /// ac-UnsupportedSchemaRejected, TEST-MCP-230/234. Dolt's summary can flag a table after a data-only
    /// insert into an auto-increment table. The dedicated schema diff verifies the actual definitions.</remarks>
    internal static async Task<IReadOnlyList<FederationHistoryChange>> ReadChangesAsync(
        DbConnection connection, string from, string to, IReadOnlySet<string> projectTables,
        Func<string?, string?> sanitize, CancellationToken cancellationToken, bool verifySchema = false)
    {
        var tables = new List<string>();
        var checkNativeSchema = verifySchema;
        await using (var summary = connection.CreateCommand())
        {
            summary.CommandText = """
                SELECT from_table_name, to_table_name, schema_change
                FROM DOLT_DIFF_SUMMARY(@fromRevision, @toRevision)
                ORDER BY to_table_name
                """;
            Parameter(summary, "@fromRevision", from);
            Parameter(summary, "@toRevision", to);
            await using var reader = await summary.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var fromTable = reader.IsDBNull(0) ? null : reader.GetString(0);
                var toTable = reader.IsDBNull(1) ? null : reader.GetString(1);
                if (toTable is null || !string.Equals(fromTable, toTable, StringComparison.Ordinal) ||
                    !projectTables.Contains(toTable))
                    throw new FederationHistoryException("incompatible_schema");

                checkNativeSchema |= reader.GetBoolean(2);
                tables.Add(toTable);
            }
        }

        if (checkNativeSchema)
            await RequireUnchangedSchemaAsync(connection, from, to, cancellationToken).ConfigureAwait(false);

        var result = new List<FederationHistoryChange>();
        foreach (var table in tables)
        {
            await using var diff = connection.CreateCommand();
            diff.CommandText = "SELECT * FROM DOLT_DIFF(@fromRevision, @toRevision, @tableName)";
            Parameter(diff, "@fromRevision", from);
            Parameter(diff, "@toRevision", to);
            Parameter(diff, "@tableName", table);
            await using var rows = await diff.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
                result.Add(ReadChange(rows, table, sanitize));
        }

        return result;
    }

    /// <summary>Rejects every native structural difference between the exact revisions.</summary>
    /// <remarks>2026-12-11: FR-MCP-186 ac-UnsupportedSchemaRejected, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    /// <remarks>2026-12-15: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence and TEST-MCP-226. Reuse the guard for private incoming candidates.</remarks>
    internal static async Task RequireUnchangedSchemaAsync(DbConnection connection, string from, string to,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM DOLT_SCHEMA_DIFF(@fromRevision, @toRevision) LIMIT 1";
        Parameter(command, "@fromRevision", from);
        Parameter(command, "@toRevision", to);
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
            throw new FederationHistoryException("incompatible_schema");
    }

    /// <summary>Checks native history for one exact UUID and binds any matching trailer to its direct parent.</summary>
    internal static async Task<FederationHistoryEntry?> FindRequestAsync(
        DbConnection connection, FederationCommitTrailer expected, CancellationToken cancellationToken)
    {
        await using var lookup = connection.CreateCommand();
        lookup.CommandText = """
            SELECT log.commit_hash, ancestor.parent_hash, log.committer, log.date, log.message
            FROM dolt_log AS log
            LEFT JOIN dolt_commit_ancestors AS ancestor
              ON log.commit_hash = ancestor.commit_hash AND ancestor.parent_index = 0
            WHERE log.message LIKE @requestPattern
            """;
        Parameter(lookup, "@requestPattern", $"%{expected.RequestId:D}%");

        FederationHistoryEntry? hit = null;
        await using var reader = await lookup.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var entry = ReadEntry(reader);
            var trailer = FederationCommitTrailer.Read(entry.Message);
            if (trailer is null || trailer.RequestId != expected.RequestId ||
                !trailer.BelongsTo(new FederationBranchScope(expected.ProjectId, expected.NodeId, expected.Branch)))
                continue;

            if (hit is not null || trailer != expected || !string.Equals(entry.Parent, expected.Parent, StringComparison.Ordinal))
                throw new FederationHistoryException("request_id_conflict");

            hit = entry;
        }

        return hit;
    }

    /// <summary>Finds recoverable intents for branch-owned commits in native history order, oldest first.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-003, FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart,
    /// TR-MCP-FEDERATION-002 and TEST-MCP-223. Imported commit metadata cannot select another scope.
    /// 2026-12-17: Phase 7 branch status can limit the lookup to its exact local head (FR-MCP-183, TEST-MCP-231).</remarks>
    internal static async Task<IReadOnlyList<FederationPublicationIntent>> ReadAuthoredIntentsAsync(
        DbConnection connection, FederationBranchScope scope, CancellationToken cancellationToken, string? head = null)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT log.commit_hash, ancestor.parent_hash, log.committer, log.message
            FROM dolt_log AS log
            JOIN dolt_commit_ancestors AS ancestor
              ON log.commit_hash = ancestor.commit_hash AND ancestor.parent_index = 0
            WHERE log.email = 'federation@project.invalid' AND log.message LIKE '%MCP-Federation:%'
            """;

        if (head is not null)
        {
            command.CommandText += " AND log.commit_hash = @head";
            Parameter(command, "@head", head);
        }

        var intents = new List<FederationPublicationIntent>();
        await using var rows = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var trailer = FederationCommitTrailer.Read(rows.GetString(3));
            if (trailer is not null && trailer.BelongsTo(scope) &&
                string.Equals(trailer.Parent, rows.GetString(1), StringComparison.Ordinal))
                intents.Add(new(scope, rows.GetString(0), trailer.RequestId, rows.GetString(2))
                {
                    IncomingIntegration = trailer.IncomingIntegration,
                });
        }

        intents.Reverse();
        return intents;
    }

    /// <summary>Reads the exact native commits reachable from a validated local integration head.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence and TEST-MCP-226.</remarks>
    internal static async Task<IReadOnlySet<string>> ReadReachableCommitsAsync(DbConnection connection,
        string head, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT commit_hash FROM DOLT_LOG(@head)";
        Parameter(command, "@head", head);
        await using var rows = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
            reachable.Add(rows.GetString(0));
        return reachable;
    }

    /// <summary>Counts commits reachable from only one of the exact heads using local Dolt history.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.
    /// An observation can name a head whose history has yet to arrive on this node.</remarks>
    internal static async Task<(int Ahead, int Behind)?> ReadDivergenceAsync(
        DbConnection connection, string localHead, string publishedHead, CancellationToken cancellationToken)
    {
        if (string.Equals(localHead, publishedHead, StringComparison.Ordinal))
            return (0, 0);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM dolt_commits WHERE commit_hash = @published";
        Parameter(command, "@published", publishedHead);
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
            return null;

        var local = await ReadReachableCommitsAsync(connection, localHead, cancellationToken).ConfigureAwait(false);
        var published = await ReadReachableCommitsAsync(connection, publishedHead, cancellationToken).ConfigureAwait(false);
        return (local.Count(commit => !published.Contains(commit)), published.Count(commit => !local.Contains(commit)));
    }

    /// <summary>Reads branch history in Dolt's order without writing metadata or disclosing internal trailers.</summary>
    internal static async Task<IReadOnlyList<FederationHistoryEntry>> ReadHistoryAsync(
        DbConnection connection, int count, Func<string?, string?> sanitize, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT log.commit_hash, ancestor.parent_hash, log.committer, log.date, log.message
            FROM dolt_log AS log
            LEFT JOIN dolt_commit_ancestors AS ancestor
              ON log.commit_hash = ancestor.commit_hash AND ancestor.parent_index = 0
            LIMIT @count
            """;
        Parameter(command, "@count", count);

        var result = new List<FederationHistoryEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = ReadEntry(reader);
            var message = row.Message;
            if (FederationCommitTrailer.Read(message) is not null)
                message = message[..message.LastIndexOf("\n\nMCP-Federation: ", StringComparison.Ordinal)];

            result.Add(row with { Message = sanitize(message) ?? "", Author = sanitize(row.Author) ?? "" });
        }

        return result;
    }

    /// <summary>Creates the explicit local commit without any remote operation.</summary>
    internal static async Task<string> CommitAsync(
        DbConnection connection, string message, string author, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "CALL DOLT_COMMIT('-A', '-m', @message, '--author', @author)";
        Parameter(command, "@message", message);
        Parameter(command, "@author", author);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string
            ?? throw new FederationHistoryException("commit_failed");
    }

    /// <summary>Adds provider parameters without using input in SQL text.</summary>
    private static void Parameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    /// <summary>Extracts the visible Dolt columns and rejects any sanitized value before returning the diff.</summary>
    private static FederationHistoryChange ReadChange(
        DbDataReader row, string table, Func<string?, string?> sanitize)
    {
        var before = new Dictionary<string, object?>(StringComparer.Ordinal);
        var after = new Dictionary<string, object?>(StringComparer.Ordinal);
        var kind = row.GetString(row.GetOrdinal("diff_type"));
        for (var index = 0; index < row.FieldCount; index++)
        {
            var column = row.GetName(index);
            if (column is "from_commit" or "to_commit" or "from_commit_date" or "to_commit_date")
                continue;

            var side = column.StartsWith("from_", StringComparison.Ordinal) ? before :
                column.StartsWith("to_", StringComparison.Ordinal) ? after : null;
            if (side is null)
                continue;

            var value = row.IsDBNull(index) ? null : row.GetValue(index);
            if (value is string text && !string.Equals(text, sanitize(text), StringComparison.Ordinal))
                throw new FederationHistoryException("secret_detected");
            if (value is byte[] bytes)
            {
                var decoded = Encoding.UTF8.GetString(bytes);
                if (!string.Equals(decoded, sanitize(decoded), StringComparison.Ordinal))
                    throw new FederationHistoryException("secret_detected");
            }

            side.Add(column[(side == before ? 5 : 3)..], value);
        }

        return new(table, kind, before, after);
    }

    /// <summary>Reads the common history projection without exposing provider errors or parameters.</summary>
    private static FederationHistoryEntry ReadEntry(DbDataReader reader) =>
        new(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetString(2), reader.GetDateTime(3), reader.GetString(4));
}
