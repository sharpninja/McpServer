using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MySqlConnector;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Checks the isolated native staging repository before importing and fast-forwarding an accepted ref.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories,
/// FR-MCP-184 ac-CloneOmitsSecrets and FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy,
/// TR-MCP-FEDERATION-005/011/012, TEST-MCP-226/232/233.</remarks>
internal sealed class FederationHubCandidateValidator(FederationHubPublicRepositories repositories,
    FederationHubEnrollmentStore enrollment,
    ISessionLogSanitizer sanitizer, IOptions<SessionLogSanitizationOptions> sanitization)
{
    private const string CandidateBranch = "main";

    /// <summary>Validates ancestry, physical schema, constraints and project invariants before public object import.</summary>
    internal async Task VerifyAsync(FederationNativeRemoteCatalog.UploadKey key, FederationPublicationRequest request,
        FederationAuthenticatedNode node, CancellationToken cancellationToken)
    {
        if (!sanitization.Value.Enabled)
            throw new FederationHistoryException("unsupported_capability");

        var source = repositories.ResolveCandidate(key);
        var route = new FederationProjectRoute(request.ProjectId, node.NodeId, node.OwnerSubjectId, AppContext.BaseDirectory,
            FederationProjectRoute.SeedRecoverySchema, CandidateBranch, source.ConnectionString);
        await using var database = route.CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnection)database.Database.GetDbConnection();
        if (source.UploadArchiveDirectory is { } archive)
            await ImportUploadArchiveAsync(connection, archive, request.CandidateHead, cancellationToken).ConfigureAwait(false);
        var native = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        if (native.Head != request.CandidateHead)
            throw new FederationHistoryException("head_changed");
        if (native.Dirty)
            throw new FederationHistoryException("remote_unavailable");

        var mergeBase = await ScalarAsync(connection, "SELECT DOLT_MERGE_BASE(@expected, @candidate)",
            cancellationToken, ("@expected", request.ExpectedPublishedHead), ("@candidate", request.CandidateHead))
            .ConfigureAwait(false);
        if (!string.Equals(request.ExpectedPublishedHead, mergeBase as string, StringComparison.Ordinal))
            throw new FederationHistoryException("head_changed");

        var violations = await ScalarAsync(connection, "CALL DOLT_VERIFY_CONSTRAINTS('--all', '--output-only')",
            cancellationToken).ConfigureAwait(false);
        if (Convert.ToInt64(violations, CultureInfo.InvariantCulture) != 0)
            throw new FederationHistoryException("incompatible_schema");

        await VerifyHistoryAsync(connection, database, request, cancellationToken).ConfigureAwait(false);
        await VerifyDependenciesAsync(database, cancellationToken).ConfigureAwait(false);
        await VerifyNewTodoIdsAsync(connection, database, request, node, cancellationToken).ConfigureAwait(false);
        await VerifyProvisionalHumanIdsAsync(connection, database, request, node, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fetches the exact uploaded object into the isolated inspection catalog while gateway writes are fenced.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote, TR-MCP-FEDERATION-005 and TEST-MCP-226.</remarks>
    private static async Task ImportUploadArchiveAsync(MySqlConnection inspection, string archive, string candidate,
        CancellationToken cancellationToken)
    {
        var root = new DirectoryInfo(archive);
        for (DirectoryInfo? path = root; path is not null; path = path.Parent)
        {
            if (!path.Exists || (path.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new FederationHistoryException("remote_unavailable");
        }

        var manifest = new FileInfo(Path.Combine(root.FullName, "manifest"));
        if (!manifest.Exists || (manifest.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new FederationHistoryException("remote_unavailable");

        var local = await FederationHistorySql.ReadStateAsync(inspection, cancellationToken).ConfigureAwait(false);
        if (local.Dirty)
            throw new FederationHistoryException("remote_unavailable");

        await using var transfer = new CandidateImport(inspection, root, ownsSnapshot: false);
        await transfer.FetchAsync(CandidateBranch, candidate, cancellationToken).ConfigureAwait(false);
        if (local.Head != candidate)
            await ScalarAsync(inspection, "CALL DOLT_MERGE('--ff-only', @candidate)", cancellationToken,
                ("@candidate", candidate)).ConfigureAwait(false);
    }

    /// <summary>Transfers only the validated candidate's committed main through a private detached native remote.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote,
    /// FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy, TR-MCP-FEDERATION-005/012, TEST-MCP-226/233.
    /// The target is a new, hub-owned directory. Neither SQL-served repository is accessible through this file remote.</remarks>
    internal async Task<CandidateImport> ImportAsync(MySqlConnection publicConnection, FederationNativeRemoteCatalog.Backend upload,
        FederationPublicationRequest request, CancellationToken cancellationToken)
    {
        var key = upload.Upload ?? throw new FederationHistoryException("unauthorized_project");
        var source = repositories.ResolveCandidate(key);
        var transfer = new CandidateImport(publicConnection, Directory.CreateTempSubdirectory("qbrain-publication-"));
        try
        {
            var candidateCatalog = new MySqlConnectionStringBuilder(source.ConnectionString) { Pooling = false };
            candidateCatalog.Database += "/" + CandidateBranch;
            await using var candidate = new MySqlConnection(candidateCatalog.ConnectionString);
            await candidate.OpenAsync(cancellationToken).ConfigureAwait(false);
            var state = await FederationHistorySql.ReadStateAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (state.Head != request.CandidateHead)
                throw new FederationHistoryException("head_changed");
            if (state.Dirty)
                throw new FederationHistoryException("remote_unavailable");

            await transfer.PushAsync(candidate, CandidateBranch, cancellationToken).ConfigureAwait(false);
            await transfer.FetchAsync(CandidateBranch, request.CandidateHead, cancellationToken).ConfigureAwait(false);
            return transfer;
        }
        catch
        {
            await transfer.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Keeps the exact imported native tracking ref alive until the guarded public move finishes.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, TEST-MCP-229.</remarks>
    internal sealed class CandidateImport(MySqlConnection publicConnection, DirectoryInfo snapshot, bool ownsSnapshot = true) : IAsyncDisposable
    {
        private readonly string _alias = "fed-publish-" + Guid.NewGuid().ToString("N");
        private readonly string _remoteUrl = new Uri(snapshot.FullName).AbsoluteUri;
        private bool _publicAttached;

        /// <summary>Writes one ref without force from the isolated candidate catalog to the detached directory.</summary>
        internal async Task PushAsync(MySqlConnection candidate, string branch, CancellationToken cancellationToken)
        {
            await AttachAsync(candidate, cancellationToken).ConfigureAwait(false);
            try
            {
                await RunAsync(candidate, "CALL DOLT_PUSH(@remote, @branch)", cancellationToken,
                    ("@branch", branch)).ConfigureAwait(false);
            }
            finally
            {
                await RemoveAsync(candidate).ConfigureAwait(false);
            }
        }

        /// <summary>Imports that ref into native tracking state and verifies the exact committed object identity.</summary>
        internal async Task FetchAsync(string branch, string candidateHead, CancellationToken cancellationToken)
        {
            await AttachAsync(publicConnection, cancellationToken).ConfigureAwait(false);
            _publicAttached = true;
            await RunAsync(publicConnection, "CALL DOLT_FETCH(@remote, @branch)", cancellationToken,
                ("@branch", branch)).ConfigureAwait(false);
            var imported = await ScalarAsync(publicConnection, "SELECT DOLT_HASHOF(@ref)", cancellationToken,
                ("@ref", _alias + "/" + branch)).ConfigureAwait(false);
            if (!string.Equals(candidateHead, imported as string, StringComparison.Ordinal))
                throw new FederationHistoryException("head_changed");
        }

        /// <summary>Retires the temporary tracking ref and removes only the directory created for this operation.</summary>
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_publicAttached)
                    await RemoveAsync(publicConnection).ConfigureAwait(false);
            }
            finally
            {
                if (ownsSnapshot)
                    snapshot.Delete(recursive: true);
            }
        }

        /// <summary>Registers the freshly created hub-only native remote with the provided SQL session.</summary>
        private Task AttachAsync(MySqlConnection connection, CancellationToken cancellationToken) =>
            RunAsync(connection, "CALL DOLT_REMOTE('add', @remote, @url)", cancellationToken, ("@url", _remoteUrl));

        /// <summary>Removes only the remote created for the current import.</summary>
        private Task RemoveAsync(MySqlConnection connection) =>
            RunAsync(connection, "CALL DOLT_REMOTE('remove', @remote)", CancellationToken.None);

        /// <summary>Runs a private Dolt procedure and checks its native status column.</summary>
        private async Task RunAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken,
            params (string Name, string Value)[] arguments)
        {
            var result = await ScalarAsync(connection, sql, cancellationToken, [("@remote", _alias), .. arguments])
                .ConfigureAwait(false);
            if (result is null || Convert.ToInt64(result, CultureInfo.InvariantCulture) != 0)
                throw new FederationHistoryException("remote_unavailable");
        }
    }

    /// <summary>Rechecks the clean public working set before Dolt applies a fast-forward-only merge.</summary>
    internal async Task AdvanceAsync(MySqlConnection connection, FederationPublicationRequest request,
        CancellationToken cancellationToken)
    {
        var state = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        if (state.Head != request.ExpectedPublishedHead)
            throw new FederationHistoryException("head_changed");
        if (state.Dirty)
            throw new FederationHistoryException("remote_unavailable");

        await ScalarAsync(connection, "CALL DOLT_MERGE('--ff-only', @candidate)", cancellationToken,
            ("@candidate", request.CandidateHead)).ConfigureAwait(false);
    }

    /// <summary>Checks every new commit and its parents, including intermediate changes preserved in the clone.</summary>
    private async Task VerifyHistoryAsync(MySqlConnection connection, McpDbContext database,
        FederationPublicationRequest request, CancellationToken cancellationToken)
    {
        var tables = database.Model.GetRelationalModel().Tables.Select(table => table.Name).ToHashSet(StringComparer.Ordinal);
        var revisions = new List<(string Parent, string Head)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT log.commit_hash, ancestor.parent_hash, log.committer, log.email, log.message
                FROM DOLT_LOG(@range) AS log
                LEFT JOIN dolt_commit_ancestors AS ancestor ON ancestor.commit_hash = log.commit_hash
                """;
            command.Parameters.AddWithValue("@range", request.ExpectedPublishedHead + ".." + request.CandidateHead);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.IsDBNull(1))
                    throw new FederationHistoryException("incompatible_schema");
                for (var column = 2; column < 5; column++)
                {
                    var value = reader.GetString(column);
                    if (!string.Equals(value, sanitizer.SanitizeString(value), StringComparison.Ordinal))
                        throw new FederationHistoryException("secret_detected");
                }
                revisions.Add((reader.GetString(1), reader.GetString(0)));
            }
        }

        if (!revisions.Any(revision => revision.Head == request.CandidateHead))
            throw new FederationHistoryException("remote_unavailable");
        foreach (var revision in revisions)
        {
            await FederationHistorySql.ReadChangesAsync(connection, revision.Parent, revision.Head, tables,
                sanitizer.SanitizeString, cancellationToken, verifySchema: true).ConfigureAwait(false);
        }
    }

    /// <summary>Requires a reservation for newly introduced human TODO IDs while retaining legacy identities already published.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-OfflineHumanIdPublicationDenied, TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
    private async Task VerifyNewTodoIdsAsync(MySqlConnection connection, McpDbContext database,
        FederationPublicationRequest request, FederationAuthenticatedNode node, CancellationToken cancellationToken)
    {
        var todoTable = database.Model.FindEntityType(typeof(TodoItemEntity))?.GetTableName()
            ?? throw new FederationHistoryException("incompatible_schema");
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT to_Id
            FROM DOLT_DIFF(@expected, @candidate, @todoTable)
            WHERE diff_type = 'added'
            """;
        command.Parameters.AddWithValue("@expected", request.ExpectedPublishedHead);
        command.Parameters.AddWithValue("@candidate", request.CandidateHead);
        command.Parameters.AddWithValue("@todoTable", todoTable);
        await using var rows = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = rows.GetString(0);
            if (!FederationGeneratedIdentity.TryParse(id, out _) &&
                !await enrollment.HasHumanIdReservationAsync(request.ProjectId, "Todo", id, node.NodeId, cancellationToken)
                    .ConfigureAwait(false))
                throw new FederationHistoryException("human_id_unreserved");
        }
    }

    /// <summary>Verifies that every newly requested human TODO label is reserved before the public ref advances.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-OfflineHumanIdPublicationDenied,
    /// TR-MCP-FEDERATION-009 and TEST-MCP-230. The canonical TODO retains its generated identity.</remarks>
    private async Task VerifyProvisionalHumanIdsAsync(MySqlConnection connection, McpDbContext database,
        FederationPublicationRequest request, FederationAuthenticatedNode node, CancellationToken cancellationToken)
    {
        var table = database.Model.FindEntityType(typeof(TodoItemListItemEntity))?.GetTableName()
            ?? throw new FederationHistoryException("incompatible_schema");
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT to_TodoId, to_Value
            FROM DOLT_DIFF(@expected, @candidate, @table)
            WHERE to_ListType = @kind AND diff_type IN ('added', 'modified')
            """;
        command.Parameters.AddWithValue("@expected", request.ExpectedPublishedHead);
        command.Parameters.AddWithValue("@candidate", request.CandidateHead);
        command.Parameters.AddWithValue("@table", table);
        command.Parameters.AddWithValue("@kind", TodoItemListItemEntity.FederationHumanIdListType);
        var labels = new HashSet<string>(StringComparer.Ordinal);
        var canonicalIds = new HashSet<string>(StringComparer.Ordinal);
        await using var rows = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var canonicalId = rows.GetString(0);
            var label = rows.GetString(1);
            if (!FederationGeneratedIdentity.TryParse(canonicalId, out _) ||
                TodoValidator.ValidateTodoId(label) is not null ||
                !labels.Add(label) || !canonicalIds.Add(canonicalId) ||
                !await enrollment.HasHumanIdReservationAsync(request.ProjectId, "Todo", label, node.NodeId, cancellationToken)
                    .ConfigureAwait(false))
                throw new FederationHistoryException("human_id_unreserved");
        }
    }

    /// <summary>Validates the committed TODO graph at the exact candidate working root.</summary>
    private static async Task VerifyDependenciesAsync(McpDbContext database, CancellationToken cancellationToken)
    {
        var edges = await database.TodoItemListItems.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.ListType == "DependsOn").ToListAsync(cancellationToken).ConfigureAwait(false);
        if (edges.Count == 0)
            return;

        var items = await database.TodoItems.IgnoreQueryFilters().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var byWorkspace = items.ToLookup(row => row.WorkspaceId, StringComparer.Ordinal);
        foreach (var space in edges.GroupBy(row => row.WorkspaceId, StringComparer.Ordinal))
        {
            var dependencies = space.ToLookup(row => row.TodoId, row => row.Value, StringComparer.OrdinalIgnoreCase);
            var flattened = byWorkspace[space.Key].Select(row => new TodoFlatItem
            {
                Id = row.Id,
                Title = row.Title,
                Section = row.Section,
                Priority = row.Priority,
                Done = row.Done,
                DependsOn = dependencies[row.Id].ToArray(),
            }).ToList();
            foreach (var item in flattened.Where(row => row.DependsOn is { Count: > 0 }))
            {
                if (TodoValidator.ValidateDependencies(item.Id, item.DependsOn!.ToList(), flattened) is not null)
                    throw new FederationHistoryException("dependency_cycle");
            }
        }
    }

    /// <summary>Runs a parameterized native query against the configuration-bound database.</summary>
    private static async Task<object?> ScalarAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken,
        params (string Name, string Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters)
            command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }
}
