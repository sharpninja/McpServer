using System.Data.Common;
using System.Text.Json;
using QBrainAi.Client;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Parses and executes the local database migration maintenance command.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-SeedPhaseRejectsJoin;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class FederationMigrationCommand
{
    internal const string Usage =
        "database migrate <plan|dry-run|run|resume|verify|status|abort|cutover> --project-id <id> --workspace <path> --source <name> --migration-id <id> [--mode seed]"
        + " (join supports plan, dry-run, run, resume, verify and read-only cutover readiness with optional --review-file <path>. Operations after plan require --manifest-hash <sha256> --source-fingerprint <sha256>)"
        + "\n   or database migrate <export-project|export-todos> --project-id <id> --workspace <path> --output-directory <new directory>";

    /// <summary>A parsed local migration command with only operator-facing references.</summary>
    /// <param name="Workspace">Host-local path used by the project catalog.</param>
    /// <param name="Request">Shared planning identifiers.</param>
    /// <param name="Operation">Selected seed operation.</param>
    /// <param name="Execution">Approved seed identity for operations after planning.</param>
    /// <param name="Export">Recovery target for an export operation.</param>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal sealed record Invocation(string Workspace, FederationMigrationPlanRequest? Request,
        string Operation, FederationMigrationExecutionRequest? Execution, FederationRecoveryExportRequest? Export = null)
    {
        /// <summary>Path to the operator's explicit row decisions for a join.</summary>
        /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
        internal string? ReviewPath { get; init; }
    }

    /// <summary>Claims the database migrate command family and validates the supported plan arguments.</summary>
    /// <param name="arguments">The original process arguments.</param>
    /// <param name="invocation">The bound command when parsing succeeds.</param>
    /// <param name="error">Stable failure reason or argument usage.</param>
    /// <returns>Whether the arguments select the migration command family.</returns>
    internal static bool TryParse(string[] arguments, out Invocation? invocation, out string? error)
    {
        invocation = null;
        error = null;
        if (arguments.Length < 2 || arguments[0] != "database" || arguments[1] != "migrate")
            return false;

        if (arguments.Length < 3 || arguments[2] is not ("plan" or "dry-run" or "run" or "resume" or "verify" or "status" or "abort" or "cutover" or "export-project" or "export-todos"))
        {
            error = "unsupported_capability";
            return true;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 3; index < arguments.Length; index += 2)
        {
            var option = arguments[index];
            if (option is not ("--project-id" or "--workspace" or "--source" or "--migration-id" or "--mode" or "--manifest-hash" or "--source-fingerprint" or "--output-directory" or "--review-file") ||
                index + 1 == arguments.Length || arguments[index + 1].StartsWith("--", StringComparison.Ordinal) ||
                !values.TryAdd(option, arguments[index + 1]))
            {
                error = Usage;
                return true;
            }
        }

        var operation = arguments[2];
        var isExport = operation is "export-project" or "export-todos";
        if (!Guid.TryParse(values.GetValueOrDefault("--project-id"), out var projectId) || projectId == Guid.Empty ||
            string.IsNullOrWhiteSpace(values.GetValueOrDefault("--workspace")))
        {
            error = Usage;
            return true;
        }

        if (isExport)
        {
            if (values.Count != 3 || !values.TryGetValue("--output-directory", out var output) ||
                string.IsNullOrWhiteSpace(output) || !Path.IsPathFullyQualified(output))
            {
                error = Usage;
                return true;
            }

            invocation = new(values["--workspace"], null, operation, null, new(projectId, output));
            return true;
        }

        if (values.ContainsKey("--output-directory") ||
            !Guid.TryParse(values.GetValueOrDefault("--migration-id"), out var migrationId) || migrationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(values.GetValueOrDefault("--source")))
        {
            error = Usage;
            return true;
        }
        var plan = new FederationMigrationPlanRequest(migrationId, projectId, values["--source"], values.GetValueOrDefault("--mode", "seed"));
        var hasManifest = values.TryGetValue("--manifest-hash", out var manifest);
        var hasFingerprint = values.TryGetValue("--source-fingerprint", out var fingerprint);
        var isPlan = operation is "plan" or "dry-run";
        var reviewPath = values.GetValueOrDefault("--review-file");
        if ((isPlan ? hasManifest || hasFingerprint : !hasManifest || !hasFingerprint) ||
            (reviewPath is not null && (plan.Mode != "join" || string.IsNullOrWhiteSpace(reviewPath))))
        {
            error = Usage;
            return true;
        }

        var execution = isPlan ? null :
            new FederationMigrationExecutionRequest(migrationId, projectId, plan.Source, manifest!, fingerprint!, plan.Mode);
        invocation = new(values["--workspace"], plan, operation, execution) { ReviewPath = reviewPath };
        return true;
    }

    /// <summary>Reads explicit semantic review decisions without putting their values on the command line.</summary>
    /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinDivergentRowRequiresReview; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task<FederationJoinDecision[]?> ReadReviewAsync(string? path, CancellationToken cancellationToken)
    {
        if (path is null)
            return null;

        await using var file = File.OpenRead(path);
        try
        {
            return await JsonSerializer.DeserializeAsync<FederationJoinDecision[]>(file, JsonSerializerOptions.Web, cancellationToken)
                .ConfigureAwait(false) ?? throw new InvalidOperationException("invalid_migration_review");
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("invalid_migration_review", exception);
        }
    }

    /// <summary>Executes a local administrative plan and writes its credential-free manifest to stdout.</summary>
    /// <param name="invocation">The selected workspace and source registration.</param>
    /// <param name="configuration">The server's effective configuration.</param>
    /// <param name="instanceName">Instance used to resolve the permanent control store.</param>
    /// <param name="cancellationToken">Cancels source inspection.</param>
    /// <returns>Zero on success or a nonzero maintenance command failure.</returns>
    /// <remarks>2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.</remarks>
    internal static async Task<int> RunAsync(
        Invocation invocation, IConfiguration configuration, string? instanceName, CancellationToken cancellationToken)
    {
        // 2026-12-16: FR-MCP-187 ac-JoinCutoverRequiresReviewedMain; TR-MCP-FEDERATION-014; TEST-MCP-235.
        if (invocation.Request is { } request &&
            (request.Mode == "seed" ? invocation.Operation == "cutover" :
                request.Mode != "join" || invocation.Operation is not ("plan" or "dry-run" or "run" or "resume" or "verify" or "cutover")))
        {
            Console.Error.WriteLine("unsupported_capability");
            return 2;
        }

        try
        {
            var options = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>() ?? new();
            var route = new FederationProjectCatalog(options, configuration, WorkspacePathNormalizer.Process)
                .Find(invocation.Workspace);
            if (route is null)
            {
                Console.Error.WriteLine("invalid_migration_scope");
                return 1;
            }

            // 2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.
            // Resolve the same unversioned control store as the hosted route without running startup writers.
            var services = new ServiceCollection();
            if (invocation.Operation == "verify" || invocation.Execution?.Mode == "join" || invocation.Export is not null)
                services.AddConfiguredMcpDbContext(configuration, instanceName, isTestEnvironment: false);
            await using var dependencies = services.BuildServiceProvider();
            var ledger = dependencies.GetService<FederationAuditLedger>();

            var decisions = await ReadReviewAsync(invocation.ReviewPath, cancellationToken).ConfigureAwait(false);
            object result;
            if (invocation.Export is { } export)
            {
                result = await FederationMigrationAdministration.ExportAsync(export, route, invocation.Operation == "export-todos",
                    configuration, dependencies.GetRequiredService<IServiceScopeFactory>(),
                    dependencies.GetRequiredService<FederationBranchEditLeaseStore>(), cancellationToken).ConfigureAwait(false);
            }
            else if (invocation.Execution is { } execution)
            {
                result = execution.Mode == "join"
                    ? await FederationMigrationAdministration.ExecuteJoinAsync(invocation.Operation, execution with { JoinReview = decisions },
                        route, configuration, ledger, dependencies.GetService<FederationJoinIntegration>(), "local-migration-command", cancellationToken).ConfigureAwait(false)
                    : await FederationMigrationAdministration.ExecuteAsync(invocation.Operation, execution, route, configuration,
                        ledger, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var plan = invocation.Request!;
                result = plan.Mode == "join"
                    ? await FederationMigrationAdministration.PlanJoinAsync(plan with { JoinReview = decisions }, route, configuration, cancellationToken).ConfigureAwait(false)
                    : await FederationMigrationAdministration.PlanAsync(plan, route, configuration, cancellationToken).ConfigureAwait(false);
            }
            Console.WriteLine(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or DbException or HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(FederationMigrationAdministration.GetFailureCode(exception));
            return 1;
        }
    }
}
