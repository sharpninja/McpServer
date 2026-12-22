using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MySqlConnector;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Checks the isolated native staging repository before importing and fast-forwarding an accepted ref.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories,
/// FR-MCP-184 ac-CloneOmitsSecrets and FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy,
/// TR-MCP-FEDERATION-005/011/012, TEST-MCP-226/232/233.</remarks>
internal sealed class FederationHubCandidateValidator(FederationHubEnrollmentStore enrollment,
    ISessionLogSanitizer sanitizer, IOptions<SessionLogSanitizationOptions> sanitization)
{
    private const string CandidateBranch = "main";

    /// <summary>Validates ancestry, physical schema, constraints and project invariants before public object import.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006 and TEST-MCP-227.
    /// Apply the same validation to regular uploads and automatically allocated recovery archives.</remarks>
    internal async Task VerifyAsync(FederationHubPublicRepositories.Candidate source, FederationPublicationRequest request,
        FederationAuthenticatedNode node, CancellationToken cancellationToken)
    {
        if (!sanitization.Value.Enabled)
            throw new FederationHistoryException("unsupported_capability");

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
        var root = RequireUploadArchive(archive);
        var local = await FederationHistorySql.ReadStateAsync(inspection, cancellationToken).ConfigureAwait(false);
        if (local.Dirty)
            throw new FederationHistoryException("remote_unavailable");

        await using var transfer = new FederationDetachedRefTransfer(inspection, root, ownsSnapshot: false);
        await transfer.FetchAsync(CandidateBranch, candidate, cancellationToken).ConfigureAwait(false);
        if (local.Head != candidate)
            await ScalarAsync(inspection, "CALL DOLT_MERGE('--ff-only', @candidate)", cancellationToken,
                ("@candidate", candidate)).ConfigureAwait(false);
    }

    /// <summary>Reads the committed head from this request's private archive without merging it into any branch.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker. The caller holds the upload gate.</remarks>
    internal static async Task<string> ReadStagedUploadHeadAsync(FederationHubPublicRepositories.Candidate source,
        CancellationToken cancellationToken)
    {
        var root = RequireUploadArchive(source.UploadArchiveDirectory ?? throw new FederationHistoryException("remote_unavailable"));
        await using var inspection = new MySqlConnection(source.ConnectionString);
        await inspection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transfer = new FederationDetachedRefTransfer(inspection, root, ownsSnapshot: false);
        return await transfer.FetchHeadAsync(CandidateBranch, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Requires an existing private upload archive with no linked path components.</summary>
    /// <remarks>2026-12-22: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    private static DirectoryInfo RequireUploadArchive(string archive)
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

        return root;
    }

    /// <summary>Transfers only the validated candidate's committed main through a private detached native remote.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote,
    /// FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy, TR-MCP-FEDERATION-005/012, TEST-MCP-226/233.
    /// The target is a new, hub-owned directory. Neither SQL-served repository is accessible through this file remote.
    /// 2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006 and TEST-MCP-227.
    /// Import from the authorized detached recovery archive using the same committed-main transfer as regular publication.</remarks>
    internal async Task<FederationDetachedRefTransfer> ImportAsync(MySqlConnection publicConnection, FederationHubPublicRepositories.Candidate source,
        FederationPublicationRequest request, CancellationToken cancellationToken)
    {
        var transfer = new FederationDetachedRefTransfer(publicConnection, Directory.CreateTempSubdirectory("qbrain-publication-"));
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
        var revisions = new List<(string Parent, string Head, int ParentIndex)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT log.commit_hash, ancestor.parent_hash, log.committer, log.email, log.message, ancestor.parent_index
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
                revisions.Add((reader.GetString(1), reader.GetString(0), reader.GetInt32(5)));
            }
        }

        if (!revisions.Any(revision => revision.Head == request.CandidateHead))
            throw new FederationHistoryException("remote_unavailable");
        var terminalParents = revisions.Where(revision => revision.Head == request.CandidateHead)
            .OrderBy(revision => revision.ParentIndex).ToArray();
        foreach (var revision in revisions)
        {
            // 2026-12-13: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync, TEST-MCP-229.
            // The primary edge and the raw source lineage scan the stored values and commit metadata.
            // For this one cross-schema edge, verify the exact three-way result without interpreting old rows as new DDL.
            if (revision.Head == request.CandidateHead && revision.ParentIndex == 1 &&
                terminalParents.Length == 2 && terminalParents[0].ParentIndex == 0 &&
                terminalParents[0].Parent == request.ExpectedPublishedHead &&
                await FederationMixedSchemaProof.HasSchemaDifferenceAsync(connection,
                    request.ExpectedPublishedHead, revision.Parent, cancellationToken).ConfigureAwait(false))
            {
                await VerifyMixedSchemaMergeAsync(connection, request, revision.Parent, tables, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            await FederationHistorySql.ReadChangesAsync(connection, revision.Parent, revision.Head, tables,
                sanitizer.SanitizeString, cancellationToken, verifySchema: true).ConfigureAwait(false);
        }
    }

    /// <summary>Proves the exact terminal merge against the pinned public and source parent commits.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync,
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229. Each accepted raw source edge remains subject to the ordinary publication policy.</remarks>
    private static async Task VerifyMixedSchemaMergeAsync(MySqlConnection connection, FederationPublicationRequest request,
        string source, IReadOnlySet<string> tables, CancellationToken cancellationToken)
    {
        var destination = request.ExpectedPublishedHead;
        var result = request.CandidateHead;
        if (await FederationMixedSchemaProof.HasSchemaDifferenceAsync(connection, destination, result, cancellationToken)
                .ConfigureAwait(false))
            throw new FederationHistoryException("incompatible_schema");

        var baseline = await ScalarAsync(connection, "SELECT DOLT_MERGE_BASE(@destination, @source)", cancellationToken,
            ("@destination", destination), ("@source", source)).ConfigureAwait(false) as string;
        if (!FederationHistorySql.IsHash(baseline) || baseline == destination || baseline == source)
            throw new FederationHistoryException("incompatible_schema");

        var projections = await FederationMixedSchemaProof.CaptureAsync(connection, baseline!, destination, source,
            cancellationToken, new(result, tables)).ConfigureAwait(false);
        await FederationMixedSchemaProof.VerifyResultAsync(connection, destination, result, projections, cancellationToken)
            .ConfigureAwait(false);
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
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-180 ac-CleanMergeCanFailDomainValidation,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228. The node uses the same graph validation before owner apply.</remarks>
    internal static async Task VerifyDependenciesAsync(McpDbContext database, CancellationToken cancellationToken)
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
}
