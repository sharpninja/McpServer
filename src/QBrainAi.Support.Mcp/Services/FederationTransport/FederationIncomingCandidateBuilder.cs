using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Services.FederationDetachedRefTransfer;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Builds and verifies an incoming Dolt merge in a disposable inspection catalog.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence,
/// FR-MCP-180 ac-CleanMergeCanFailDomainValidation, FR-MCP-189 ac-IncomingMergeCannotRaceAdmittedEdit,
/// TR-MCP-FEDERATION-005/007/016 and TEST-MCP-226/228/237. The output contains only the validated commit and its history.</remarks>
internal static partial class FederationIncomingCandidateBuilder
{
    private const string CandidatePrefix = "integration/incoming-";

    /// <summary>Accepts only the reserved ref form generated for an incoming candidate.</summary>
    internal static bool IsCandidateRef(string branch) =>
        branch.StartsWith(CandidatePrefix, StringComparison.Ordinal) &&
        Guid.TryParseExact(branch.AsSpan(CandidatePrefix.Length), "N", out _);

    /// <summary>Imports the captured owner hash into an isolated clone of the incoming branch and validates the merged root.</summary>
    /// <param name="owner">The enrollment whose branch and project schema are in scope.</param>
    /// <param name="isolatedConnectionString">The independently provisioned, disposable incoming clone catalog.</param>
    /// <param name="ownerArchive">A detached copy of the captured owner branch.</param>
    /// <param name="localHead">The captured committed owner hash.</param>
    /// <param name="incomingHead">The exact incoming hash requested by the subscription.</param>
    /// <param name="outputArchive">A new detached directory owned by the caller, published to only after validation.</param>
    /// <param name="cancellationToken">Cancellation for the private operation.</param>
    /// <param name="epoch">The authenticated subscription epoch.</param>
    /// <param name="release">Hub release provenance for this exact incoming target, if supplied.</param>
    /// <returns>The private ref and verified native commit hash in the detached output.</returns>
    internal static async Task<(string Branch, string Head)> BuildAsync(FederationProjectRoute owner,
        string isolatedConnectionString, DirectoryInfo ownerArchive, string localHead, string incomingHead,
        DirectoryInfo outputArchive, CancellationToken cancellationToken, Guid epoch = default,
        FederationSchemaRelease? release = null)
    {
        var branch = CandidatePrefix + Guid.NewGuid().ToString("N");
        var isolated = await PrepareBranchAsync(owner, isolatedConnectionString, ownerArchive, branch, localHead,
            incomingHead, cancellationToken).ConfigureAwait(false);

        await using var candidateDatabase = isolated.ForBranch(branch).CreateUntrackedContext();
        await candidateDatabase.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var candidate = (MySqlConnection)candidateDatabase.Database.GetDbConnection();
        var initial = await FederationHistorySql.ReadStateAsync(candidate, cancellationToken).ConfigureAwait(false);
        if (initial.Head != localHead || initial.Dirty)
            throw new FederationHistoryException("head_changed");

        var common = await ReadMergeBaseAsync(candidate, localHead, incomingHead, cancellationToken).ConfigureAwait(false);
        if (common is null || !FederationHistorySql.IsHash(common))
            throw new FederationHistoryException("incompatible_schema");

        if (common == incomingHead)
            return await FinishAsync(candidateDatabase, candidate, localHead, incomingHead, branch, outputArchive, [], cancellationToken)
                .ConfigureAwait(false);

        // 2026-12-13: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and ac-IncompatibleSchemaDoesNotApply.
        var projections = await FederationMixedSchemaProof.CaptureAsync(candidate, common, localHead,
            incomingHead, cancellationToken).ConfigureAwait(false);
        // 2026-12-15: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and TEST-MCP-229.
        var preserveLedger = await FederationSchemaReleaseProof.HasMigrationHistoryChangeAsync(candidate, localHead,
            incomingHead, cancellationToken).ConfigureAwait(false) &&
            await FederationSchemaReleaseProof.HasMigrationHistoryChangeAsync(candidate, common, incomingHead,
                cancellationToken).ConfigureAwait(false);
        if (preserveLedger &&
            (!projections.Any(table => table.DropColumns.Length != 0) ||
             !await FederationSchemaReleaseProof.CanPreserveDestinationLedgerAsync(candidate, owner.Scope, epoch,
                 common, incomingHead, release, cancellationToken).ConfigureAwait(false)))
            throw new FederationHistoryException("incompatible_schema");

        if (common == localHead && projections.Count == 0)
        {
            await ScalarAsync(candidate, "CALL DOLT_MERGE('--ff-only', @incoming)", cancellationToken,
                ("@incoming", incomingHead)).ConfigureAwait(false);
        }
        else
        {
            var message = FederationCommitTrailer.CreateIncoming(owner.Scope, localHead, incomingHead)
                .AppendTo("Integrate federation history");
            await MergeDivergentAsync(candidate, localHead, incomingHead, message, projections,
                preserveLedger ? release!.MigrationId : null, cancellationToken).ConfigureAwait(false);
        }

        return await FinishAsync(candidateDatabase, candidate, localHead, incomingHead, branch, outputArchive, projections, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Exports only a clean verified native descendant of the two captured input heads.</summary>
    /// <remarks>2026-12-13: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync and ac-IncompatibleSchemaDoesNotApply,
    /// TR-MCP-FEDERATION-008, TEST-MCP-229. The exact merged rows and destination schema are verified before transfer.</remarks>
    private static async Task<(string Branch, string Head)> FinishAsync(McpDbContext candidateDatabase, MySqlConnection candidate,
        string localHead, string incomingHead, string branch, DirectoryInfo outputArchive,
        IReadOnlyList<FederationMixedSchemaProof.TableProjection> projections, CancellationToken cancellationToken,
        string? authorizedSchema = null)
    {
        var merged = await FederationHistorySql.ReadStateAsync(candidate, cancellationToken).ConfigureAwait(false);
        if (merged.Dirty)
            throw new FederationHistoryException("needs_review");

        if (await ReadMergeBaseAsync(candidate, localHead, merged.Head, cancellationToken).ConfigureAwait(false) != localHead ||
            await ReadMergeBaseAsync(candidate, incomingHead, merged.Head, cancellationToken).ConfigureAwait(false) != incomingHead)
            throw new FederationHistoryException("head_changed");

        var expectedLedger = authorizedSchema ?? localHead;
        if (await FederationSchemaReleaseProof.HasMigrationHistoryChangeAsync(candidate, expectedLedger, merged.Head,
                cancellationToken).ConfigureAwait(false) ||
            authorizedSchema is not null && await FederationMixedSchemaProof.HasSchemaDifferenceAsync(candidate,
                authorizedSchema, merged.Head, cancellationToken).ConfigureAwait(false))
            throw new FederationHistoryException("incompatible_schema");

        if (authorizedSchema is not null)
            await FederationMixedSchemaProof.VerifySchemaPreservesRowsAsync(candidate, localHead, merged.Head,
                cancellationToken).ConfigureAwait(false);

        if (projections.Count != 0)
            await FederationMixedSchemaProof.VerifyResultAsync(candidate, localHead, merged.Head, projections, cancellationToken)
                .ConfigureAwait(false);

        var constraints = await ScalarAsync(candidate, "CALL DOLT_VERIFY_CONSTRAINTS('--all','--output-only')",
            cancellationToken).ConfigureAwait(false);
        if (constraints is null || Convert.ToInt64(constraints, CultureInfo.InvariantCulture) != 0)
            throw new FederationHistoryException("incompatible_schema");

        await FederationHubCandidateValidator.VerifyDependenciesAsync(candidateDatabase, cancellationToken).ConfigureAwait(false);
        await using var output = new FederationDetachedRefTransfer(candidate, outputArchive, ownsSnapshot: false);
        await output.PushAsync(candidate, branch, cancellationToken).ConfigureAwait(false);
        return (branch, merged.Head);
    }

    /// <summary>Inspects a divergent candidate within its private SQL transaction before creating an ordinary merge commit.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228. Default autocommit would turn native conflicts into rolled-back SQL errors.
    /// 2026-12-15: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync, TR-MCP-FEDERATION-008 and TEST-MCP-229.
    /// Stage only the exact verified migration omission, retaining the receiver's ledger and the original source commit.</remarks>
    private static async Task MergeDivergentAsync(MySqlConnection candidate, string localHead, string incomingHead, string message,
        IReadOnlyList<FederationMixedSchemaProof.TableProjection> projections, string? projectedMigrationId,
        CancellationToken cancellationToken)
    {
        await ScalarAsync(candidate, "START TRANSACTION", cancellationToken).ConfigureAwait(false);
        try
        {
            await ScalarAsync(candidate, "CALL DOLT_MERGE('--no-commit','--no-ff', @incoming)", cancellationToken,
                ("@incoming", incomingHead)).ConfigureAwait(false);
            const string conflictCount = """
                SELECT (SELECT COUNT(*) FROM dolt_conflicts) + (SELECT COUNT(*) FROM dolt_schema_conflicts)
                    + (SELECT COUNT(*) FROM dolt_constraint_violations)
                """;
            var count = await ScalarAsync(candidate, conflictCount, cancellationToken).ConfigureAwait(false);
            if (count is null || Convert.ToInt64(count, CultureInfo.InvariantCulture) != 0)
                throw new FederationHistoryException("needs_review");

            await FederationMixedSchemaProof.ProjectWorkingSchemaAsync(candidate, projections, cancellationToken).ConfigureAwait(false);
            if (projectedMigrationId is not null)
            {
                await ScalarAsync(candidate, """
                    DELETE FROM __EFMigrationsHistory
                    WHERE BINARY MigrationId = BINARY @migration
                      AND NOT EXISTS (
                          SELECT 1 FROM __EFMigrationsHistory AS OF @local
                          WHERE BINARY MigrationId = BINARY @migration
                      )
                    """, cancellationToken, ("@migration", projectedMigrationId), ("@local", localHead)).ConfigureAwait(false);
                await ScalarAsync(candidate, "CALL DOLT_ADD('__EFMigrationsHistory')", cancellationToken).ConfigureAwait(false);
            }

            await ScalarAsync(candidate, """
                CALL DOLT_COMMIT('-a', '-m', @message, '--author', 'QBrain Federation <federation@project.invalid>')
                """, cancellationToken, ("@message", message)).ConfigureAwait(false);
            await ScalarAsync(candidate, "COMMIT", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await ScalarAsync(candidate, "ROLLBACK", CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Materializes disputed data in a private archive with all three input refs and the exact candidate.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228. Uses the Phase 0 explicit private conflict persistence sequence. The caller
    /// supplies a disposable unpooled catalog and an unpublished destination. The result cannot pass the owner apply ref check.</remarks>
    internal static async Task<FederationArchivedConflict> ArchiveConflictAsync(FederationProjectRoute owner,
        string isolatedConnectionString, DirectoryInfo ownerArchive, string localHead, string incomingHead,
        DirectoryInfo reviewArchive, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var prefix = "review/" + id.ToString("D") + "/";
        var branch = prefix + "candidate";
        var isolated = await PrepareBranchAsync(owner, isolatedConnectionString, ownerArchive, branch, localHead,
            incomingHead, cancellationToken).ConfigureAwait(false);
        await using var database = isolated.ForBranch(branch).CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var candidate = (MySqlConnection)database.Database.GetDbConnection();

        var common = await ReadMergeBaseAsync(candidate, localHead, incomingHead, cancellationToken).ConfigureAwait(false);
        if (common is null || !FederationHistorySql.IsHash(common) || common == incomingHead)
            throw new FederationHistoryException("head_changed");

        string? validationError = null;
        IReadOnlyList<FederationReviewSchemaConflict>? schemaConflicts;
        IReadOnlyList<FederationReviewRow>? conflictRows;
        await ScalarAsync(candidate, "SET SESSION dolt_allow_commit_conflicts=1", cancellationToken).ConfigureAwait(false);
        try
        {
            await ScalarAsync(candidate, "START TRANSACTION", cancellationToken).ConfigureAwait(false);
            await ScalarAsync(candidate, "CALL DOLT_MERGE('--no-commit','--no-ff', @incoming)", cancellationToken,
                ("@incoming", incomingHead)).ConfigureAwait(false);
            schemaConflicts = await ReadSchemaConflictsAsync(candidate, cancellationToken).ConfigureAwait(false);
            conflictRows = await FederationNativeReviewCells.ReadAsync(candidate, cancellationToken).ConfigureAwait(false);
            const string nativeDisagreements = """
                SELECT (SELECT COUNT(*) FROM dolt_conflicts) + (SELECT COUNT(*) FROM dolt_constraint_violations)
                """;
            var count = await ScalarAsync(candidate, nativeDisagreements, cancellationToken)
                .ConfigureAwait(false);
            if (count is null)
                throw new FederationHistoryException("remote_unavailable");
            if (schemaConflicts is null && Convert.ToInt64(count, CultureInfo.InvariantCulture) == 0)
                validationError = await VerifyReviewableDomainErrorAsync(database, cancellationToken).ConfigureAwait(false);

            const string description = "Retain private federation review candidate";
            const string author = "QBrain Federation <federation@project.invalid>";
            var statement = validationError is null
                ? "CALL DOLT_COMMIT('-a', '--force', '-m', @description, '--author', @author)"
                : "CALL DOLT_COMMIT('-a', '-m', @description, '--author', @author)";
            await ScalarAsync(candidate, statement, cancellationToken, ("@description", description), ("@author", author))
                .ConfigureAwait(false);
            await ScalarAsync(candidate, "COMMIT", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await ScalarAsync(candidate, "ROLLBACK", CancellationToken.None).ConfigureAwait(false);
            await ScalarAsync(candidate, "SET SESSION dolt_allow_commit_conflicts=0, SESSION dolt_force_transaction_commit=0",
                CancellationToken.None).ConfigureAwait(false);
        }

        var state = await FederationHistorySql.ReadStateAsync(candidate, cancellationToken).ConfigureAwait(false);
        if (state.Head == localHead || state.Head == incomingHead ||
            await ReadMergeBaseAsync(candidate, localHead, state.Head, cancellationToken).ConfigureAwait(false) != localHead ||
            await ReadMergeBaseAsync(candidate, incomingHead, state.Head, cancellationToken).ConfigureAwait(false) != incomingHead)
            throw new FederationHistoryException("head_changed");

        var pins = new (string Ref, string Head)[] { (prefix + "base", common), (prefix + "local", localHead), (prefix + "incoming", incomingHead) };
        await using var archive = new FederationDetachedRefTransfer(candidate, reviewArchive, ownsSnapshot: false);
        foreach (var (pin, hash) in pins)
        {
            await ScalarAsync(candidate, "CALL DOLT_BRANCH(@branch, @head)", cancellationToken,
                ("@branch", pin), ("@head", hash)).ConfigureAwait(false);
            await archive.PushAsync(candidate, pin, cancellationToken).ConfigureAwait(false);
        }

        await archive.PushAsync(candidate, branch, cancellationToken).ConfigureAwait(false);
        return new(id, common, localHead, incomingHead, branch, state.Head, validationError, schemaConflicts,
            ConflictRows: conflictRows);
    }

    /// <summary>Creates a validated two-parent commit from an explicit review choice in an isolated catalog.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected and ac-SameCellConflictNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228. No forced commit can leave this path.</remarks>
    internal static async Task<(string Branch, string Head)> BuildReviewedAsync(FederationProjectRoute owner,
        string stageConnection, DirectoryInfo ownerSnapshot, FederationArchivedConflict review, DirectoryInfo handoff,
        FederationCommitTrailer trailer, string choice, string actor, FederationLocalHistoryService history,
        CancellationToken cancellationToken)
    {
        var branch = CandidatePrefix + Guid.NewGuid().ToString("N");
        var isolated = await PrepareBranchAsync(owner, stageConnection, ownerSnapshot, branch, review.LocalHead,
            review.IncomingHead, cancellationToken).ConfigureAwait(false);
        await using var database = isolated.ForBranch(branch).CreateUntrackedContext();
        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnection)database.Database.GetDbConnection();
        if (await ReadMergeBaseAsync(connection, review.LocalHead, review.IncomingHead, cancellationToken).ConfigureAwait(false) != review.BaseHead)
            throw new FederationHistoryException("stale_review");

        await ScalarAsync(connection, "START TRANSACTION", cancellationToken).ConfigureAwait(false);
        try
        {
            await ScalarAsync(connection, "CALL DOLT_MERGE('--no-commit','--no-ff', @incoming)", cancellationToken,
                ("@incoming", review.IncomingHead)).ConfigureAwait(false);
            var conflicts = await FederationNativeReviewCells.ReadAsync(connection, cancellationToken).ConfigureAwait(false);
            if (conflicts is null || await ReadSchemaConflictsAsync(connection, cancellationToken).ConfigureAwait(false) is not null)
                throw new FederationHistoryException("incompatible_schema");

            var flag = choice == "keep_local" ? "--ours" : "--theirs";
            foreach (var table in conflicts.Select(row => row.Table).Distinct(StringComparer.Ordinal))
                await ScalarAsync(connection, "CALL DOLT_CONFLICTS_RESOLVE(@choice,@table)", cancellationToken,
                    ("@choice", flag), ("@table", table)).ConfigureAwait(false);

            var open = await ScalarAsync(connection, "SELECT COUNT(*) FROM dolt_conflicts", cancellationToken).ConfigureAwait(false);
            var violations = await ScalarAsync(connection, "CALL DOLT_VERIFY_CONSTRAINTS('--all','--output-only')",
                cancellationToken).ConfigureAwait(false);
            if (open is null || Convert.ToInt64(open, CultureInfo.InvariantCulture) != 0 ||
                violations is null || Convert.ToInt64(violations, CultureInfo.InvariantCulture) != 0)
                throw new FederationHistoryException("needs_review");

            await FederationHubCandidateValidator.VerifyDependenciesAsync(database, cancellationToken).ConfigureAwait(false);
            const string message = "Resolve federation review";
            await history.ValidateMergeAsync(database, connection, review.LocalHead, "WORKING", actor, message, cancellationToken)
                .ConfigureAwait(false);
            await ScalarAsync(connection, "CALL DOLT_COMMIT('-a','--allow-empty','-m', @message, '--author', @author)",
                cancellationToken, ("@message", trailer.AppendTo(message)),
                ("@author", actor + " <federation@project.invalid>")).ConfigureAwait(false);
            await ScalarAsync(connection, "COMMIT", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await ScalarAsync(connection, "ROLLBACK", CancellationToken.None).ConfigureAwait(false);
        }

        var state = await FederationHistorySql.ReadStateAsync(connection, cancellationToken).ConfigureAwait(false);
        const string parents = """
            SELECT COUNT(*)=2 AND COALESCE(SUM(parent_hash IN (@local, @incoming)),0)=2
            FROM dolt_commit_ancestors WHERE commit_hash=@candidate
            """;
        var ancestry = await ScalarAsync(connection, parents, cancellationToken,
            ("@local", review.LocalHead), ("@incoming", review.IncomingHead), ("@candidate", state.Head)).ConfigureAwait(false);
        if (state.Dirty || ancestry is null || !Convert.ToBoolean(ancestry, CultureInfo.InvariantCulture))
            throw new FederationHistoryException("head_changed");

        await using var transfer = new FederationDetachedRefTransfer(connection, handoff, ownsSnapshot: false);
        await transfer.PushAsync(connection, branch, cancellationToken).ConfigureAwait(false);
        return (branch, state.Head);
    }

    /// <summary>Captures the exact schema alternatives before Dolt commits the private candidate.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.
    /// Phase 0 B6 showed schema alternatives require reconstruction from retained source refs after commit.</remarks>
    private static async Task<IReadOnlyList<FederationReviewSchemaConflict>?> ReadSchemaConflictsAsync(
        MySqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT table_name, base_schema, our_schema, their_schema, description
            FROM dolt_schema_conflicts ORDER BY table_name
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var conflicts = new List<FederationReviewSchemaConflict>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            conflicts.Add(new(reader.GetString(0), SchemaAt(1), SchemaAt(2), SchemaAt(3), reader.GetString(4)));
        }

        return conflicts.Count == 0 ? null : conflicts;

        string? SchemaAt(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
    }

    /// <summary>Admits an engine-clean private review only when the real domain graph rejects the root.</summary>
    /// <remarks>2026-12-13: FR-MCP-180 ac-CleanMergeCanFailDomainValidation and TEST-MCP-228.</remarks>
    private static async Task<string> VerifyReviewableDomainErrorAsync(McpDbContext database, CancellationToken cancellationToken)
    {
        try
        {
            await FederationHubCandidateValidator.VerifyDependenciesAsync(database, cancellationToken).ConfigureAwait(false);
        }
        catch (FederationHistoryException error) when (error.Code == "dependency_cycle")
        {
            return error.Code;
        }

        throw new FederationHistoryException("invalid_request");
    }

    /// <summary>Verifies the cloned source head and imports the captured owner object into the isolated stage.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001/002, TEST-MCP-226/228. Both candidate paths start with the same exact parents.</remarks>
    private static async Task<FederationProjectRoute> PrepareBranchAsync(FederationProjectRoute owner,
        string isolatedConnectionString, DirectoryInfo ownerArchive, string branch, string localHead, string incomingHead,
        CancellationToken cancellationToken)
    {
        if (!FederationHistorySql.IsHash(localHead) || !FederationHistorySql.IsHash(incomingHead))
            throw new FederationHistoryException("invalid_request");

        var isolated = owner.ForIsolatedSeed(isolatedConnectionString);
        await using var incomingDatabase = isolated.ForBranch(owner.Branch).CreateUntrackedContext();
        await incomingDatabase.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var incoming = (MySqlConnection)incomingDatabase.Database.GetDbConnection();
        var original = await FederationHistorySql.ReadStateAsync(incoming, cancellationToken).ConfigureAwait(false);
        if (original.Head != incomingHead || original.Dirty)
            throw new FederationHistoryException("head_changed");

        await using var transfer = new FederationDetachedRefTransfer(incoming, ownerArchive, ownsSnapshot: false);
        await transfer.FetchAsync(owner.Branch, localHead, cancellationToken).ConfigureAwait(false);
        await ScalarAsync(incoming, "CALL DOLT_BRANCH(@branch, @head)", cancellationToken,
            ("@branch", branch), ("@head", localHead)).ConfigureAwait(false);
        return isolated;
    }

    /// <summary>Returns the independently observed common ancestor of the two exact native objects.</summary>
    private static async Task<string?> ReadMergeBaseAsync(MySqlConnection candidate,
        string left, string right, CancellationToken cancellationToken) =>
        await ScalarAsync(candidate, "SELECT DOLT_MERGE_BASE(@left, @right)", cancellationToken,
            ("@left", left), ("@right", right)).ConfigureAwait(false) as string;
}

/// <summary>Exact native review binding. The candidate is valid only for private evidence retention.</summary>
/// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
/// <param name="Id">Review identity used in every retained ref.</param>
/// <param name="BaseHead">Common commit before either side changed.</param>
/// <param name="LocalHead">Captured valid owner commit.</param>
/// <param name="IncomingHead">Exact observed incoming commit.</param>
/// <param name="CandidateRef">Private ref storing the disputed merge artifact.</param>
/// <param name="CandidateHead">Commit storing the private candidate and any native conflict metadata.</param>
/// <param name="ValidationError">Stable rejection code for an engine-clean candidate that fails domain validation.</param>
/// <param name="SchemaConflicts">Schema alternatives measured before private candidate commit, when present.</param>
/// <param name="HubReceiptId">The verified hub retention receipt, available when the review is open.</param>
/// <param name="ConflictRows">Native row alternatives as captured from the isolated merge.</param>
internal sealed record FederationArchivedConflict(Guid Id, string BaseHead, string LocalHead,
    string IncomingHead, string CandidateRef, string CandidateHead, string? ValidationError = null,
    IReadOnlyList<FederationReviewSchemaConflict>? SchemaConflicts = null, Guid? HubReceiptId = null,
    IReadOnlyList<FederationReviewRow>? ConflictRows = null)
{
    /// <summary>Returns the only allowed refs and exact native objects for this review, with candidate written last.</summary>
    /// <remarks>2026-12-13: FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal (string Branch, string Head)[] ReadPins()
    {
        var prefix = $"review/{Id:D}/";
        var pins = new (string Branch, string Head)[]
        {
            (prefix + "base", BaseHead), (prefix + "local", LocalHead),
            (prefix + "incoming", IncomingHead), (prefix + "candidate", CandidateHead),
        };
        if (Id == Guid.Empty || CandidateRef != pins[^1].Branch ||
            pins.Any(pin => !FederationHistorySql.IsHash(pin.Head)))
            throw new FederationHistoryException("invalid_request");

        return pins;
    }
}

/// <summary>Native Dolt schema alternatives tied to the three immutable review inputs.</summary>
/// <remarks>2026-12-13: FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228. Missing schemas may represent deleted tables.</remarks>
/// <param name="Table">Exact name of the table in disagreement.</param>
/// <param name="BaseSchema">DDL of the shared ancestor, when present.</param>
/// <param name="LocalSchema">DDL of the captured local table, when present.</param>
/// <param name="IncomingSchema">DDL of the exact incoming table, when present.</param>
/// <param name="Description">Native diagnostic describing the disagreement.</param>
internal sealed record FederationReviewSchemaConflict(string Table, string? BaseSchema, string? LocalSchema,
    string? IncomingSchema, string Description);