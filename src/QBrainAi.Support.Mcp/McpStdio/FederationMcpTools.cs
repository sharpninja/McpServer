using System.ComponentModel;
using System.Data.Common;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using ModelContextProtocol.Server;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.McpStdio;

/// <summary>Exposes versioned federation branch operations through the authenticated MCP transport.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-010 and TEST-MCP-231.</remarks>
/// <param name="services">The MCP request service provider.</param>
[McpServerToolType]
public sealed class FederationMcpTools(IServiceProvider services)
{
    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);

    /// <summary>Reads the caller's available rights for the authorized project.</summary>
    /// <remarks>2026-12-16: FR-MCP-185 ac-PluginLeastPrivilegeDenial and TEST-MCP-233.</remarks>
    /// <param name="workspacePath">Workspace path that the transport must authorize.</param>
    /// <param name="projectId">Exact project whose capabilities are requested.</param>
    /// <returns>Capabilities for the authorized binding or a scoped denial.</returns>
    [McpServerTool(Name = "federation_capabilities", ReadOnly = true)]
    [Description("Read the available federation capabilities for an authorized workspace project.")]
    public Task<string> CapabilitiesAsync(string workspacePath, Guid projectId) =>
        InvokeAuthorizedAsync(workspacePath, projectId, null, null, (binding, _) =>
            Task.FromResult(FederationCapabilityReport.ForAuthorizedRead(binding.Actor is not null && binding.CanPublish)));

    /// <summary>Reads the same branch status as the versioned REST endpoint.</summary>
    /// <param name="workspacePath">Workspace that the MCP binding must authorize.</param>
    /// <param name="projectId">Exact immutable project identifier.</param>
    /// <param name="branch">Exact branch name, or the authorized session's selected branch when omitted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Serialized branch status or a stable federation failure envelope.</returns>
    [McpServerTool(Name = "federation_status", ReadOnly = true)]
    [Description("Read local and published federation status for an authorized workspace project and branch.")]
    public Task<string> StatusAsync(
        [Description("Workspace path")] string workspacePath,
        [Description("Federation project identifier")] Guid projectId,
        [Description("Specific branch, or the selected branch if omitted")] string? branch = null,
        CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, branch, route =>
            services.GetRequiredService<FederationBranchStatusReader>().ReadAsync(route, cancellationToken));

    /// <summary>Reads the same local audit delivery evidence as the versioned REST endpoint.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-184 ac-AuditReachesHub and ac-AuditRetryIdempotent,
    /// TR-MCP-AUDIT-004, TR-MCP-FEDERATION-010 and TEST-MCP-231/232.</remarks>
    /// <param name="workspacePath">Exact workspace the MCP transport must authorize.</param>
    /// <param name="projectId">The exact project authorized for this workspace.</param>
    /// <param name="cancellationToken">Cancels the ledger inspection.</param>
    /// <returns>Local pending and acknowledged counts or a scoped denial.</returns>
    [McpServerTool(Name = "federation_audit_delivery_status", ReadOnly = true)]
    [Description("Read locally pending and acknowledged audit delivery counts for the exact workspace project.")]
    public Task<string> AuditDeliveryStatusAsync(string workspacePath, Guid projectId,
        CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, null, route =>
            services.GetRequiredService<FederationAuditLedger>()
                .ReadDeliveryStatusAsync(route.ProjectId, route.NodeId, cancellationToken));

    /// <summary>Discovers the project already authorized for the workspace and selected branch.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics; TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
    /// <param name="workspacePath">Exact workspace the MCP transport must authorize.</param>
    /// <returns>Authorized local project selection or a scoped denial.</returns>
    [McpServerTool(Name = "federation_enrollment", ReadOnly = true)]
    [Description("Discover the federation project for the exact authorized workspace and selected branch.")]
    public Task<string> WorkspaceEnrollmentAsync(string workspacePath)
    {
        var projectId = FederationProjectRequest.Current?.Route.ProjectId;
        return projectId is null
            ? Task.FromResult(Failure("unauthorized_project", Guid.Empty, null, null))
            : ReadAuthorizedAsync(workspacePath, projectId.Value, null,
                route => Task.FromResult(FederationLocalEnrollment.Read(route)));
    }

    /// <summary>Clones a branch into the exact already enrolled destination.</summary>
    /// <remarks>2026-12-16: FR-MCP-176 ac-PluginEnrollmentDiagnostics and ac-CloneRefusesNonemptyTarget;
    /// TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
    /// <param name="workspacePath">Exact workspace the MCP transport must authorize.</param>
    /// <param name="projectId">Exact project being cloned.</param>
    /// <param name="branch">Selected project branch.</param>
    /// <param name="requestId">Invocation correlation identifier.</param>
    /// <param name="cancellationToken">Cancels the clone.</param>
    /// <returns>Clone outcome or a scoped actionable refusal.</returns>
    [McpServerTool(Name = "federation_clone", ReadOnly = false)]
    [Description("Clone a federation project branch into its configured empty destination.")]
    public Task<string> CloneAsync(string workspacePath, Guid projectId, string branch, Guid requestId,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, requestId, (_, route) =>
            services.GetRequiredService<FederationLocalEnrollment>().CloneAsync(route, requestId, cancellationToken));

    /// <summary>Resolves a permanent legacy alias through the authenticated MCP project binding.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-PluginIdentityDiagnostics,
    /// TR-MCP-FEDERATION-009/010 and TEST-MCP-229/231.</remarks>
    [McpServerTool(Name = "federation_alias_resolve", ReadOnly = true)]
    [Description("Look up a permanent Federation alias in the authorized project.")]
    public Task<string> ResolveAliasAsync(string workspacePath, Guid projectId, string entityKind, string legacyId,
        string? originNodeId = null, CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, null, route =>
            FederationAliasReader.ReadAsync(services.GetRequiredService<FederationIdentityStore>(), route.ProjectId,
                entityKind, legacyId, originNodeId, cancellationToken));

    /// <summary>Reserves a human ID with the authenticated caller's project publish scope.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-182 ac-SimultaneousHumanIdReservation,
    /// TR-MCP-FEDERATION-009/010 and TEST-MCP-230/231.</remarks>
    [McpServerTool(Name = "federation_human_id_reserve", ReadOnly = false)]
    [Description("Reserve a human ID for the authorized Federation project using a stable request ID.")]
    public Task<string> ReserveHumanIdAsync(string workspacePath, Guid projectId, Guid requestId, string entityKind,
        string humanId, CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, null, requestId, (binding, route) =>
        {
            if (binding.Actor is null)
                throw new FederationHistoryException("invalid_token");
            if (!binding.CanPublish)
                throw new FederationHistoryException("unauthorized_project");
            return services.GetRequiredService<FederationNodeControlClient>()
                .ReserveHumanIdAsync(route, requestId, entityKind, humanId, cancellationToken);
        });

    /// <summary>Executes a protected owner operation for an authenticated local Federation operator.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// TR-MCP-FEDERATION-010/012 and TEST-MCP-231/233.</remarks>
    [McpServerTool(Name = "federation_owner_manage", ReadOnly = false)]
    [Description("Apply a preapproved Federation owner or node identity operation as an authenticated operator.")]
    public Task<string> ManageOwnerAsync(string workspacePath, string operation, FederationOwnerManagementRequest request,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, request.ProjectId, null, null, (binding, _) =>
        {
            if (!binding.CanReviewEditTakeover || binding.Actor is null)
                throw new FederationHistoryException("unauthorized_project");

            return FederationOwnerManagement.ExecuteAsync(services, operation, request, cancellationToken);
        });

    /// <summary>Plans the exact enrolled operator's migration against the registered frozen source.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-187 ac-ChangedSnapshotRejected, TR-MCP-FEDERATION-010/012/014 and TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">The workspace to authorize before reading a frozen source.</param>
    /// <param name="request">The exact project, migration, mode and registered source.</param>
    /// <param name="cancellationToken">Cancels migration planning.</param>
    /// <returns>The same frozen manifest as the operator REST planning route.</returns>
    [McpServerTool(Name = "federation_migration_plan", ReadOnly = true)]
    [Description("Read a frozen seed or join migration plan as the enrolled administrator.")]
    public Task<string> PlanMigrationAsync(string workspacePath, FederationMigrationPlanRequest request,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, request.ProjectId, null, null, async (_, route) =>
        {
            await RequireLocalOperatorAsync(route).ConfigureAwait(false);
            try
            {
                var receipt = await FederationMigrationAdministration.PlanForModeAsync(request, route,
                    services.GetRequiredService<IConfiguration>(), cancellationToken).ConfigureAwait(false);
                var wireOptions = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>();
                return JsonSerializer.SerializeToElement(receipt, wireOptions.Value.JsonSerializerOptions);
            }
            catch (Exception exception) when (exception is ArgumentException or DbException or HttpRequestException or IOException
                                              or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new FederationHistoryException(FederationMigrationAdministration.GetFailureCode(exception));
            }
        });

    /// <summary>Reads the same frozen manifest through the operator dry-run command.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187 ac-ChangedSnapshotRejected,
    /// TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235.</remarks>
    /// <param name="workspacePath">The authorized workspace.</param>
    /// <param name="request">The exact registered source and target migration.</param>
    /// <param name="cancellationToken">Cancels the read-only dry run.</param>
    /// <returns>The read-only plan or the same scoped refusal as migration planning.</returns>
    [McpServerTool(Name = "federation_migration_dry_run", ReadOnly = true)]
    [Description("Dry-run an exact seed or join migration as the enrolled administrator.")]
    public Task<string> DryRunMigrationAsync(string workspacePath, FederationMigrationPlanRequest request,
        CancellationToken cancellationToken = default) => PlanMigrationAsync(workspacePath, request, cancellationToken);

    /// <summary>Reads the receipt for an exact isolated seed migration as its enrolled administrator.</summary>
    /// <param name="workspacePath">Workspace to authorize before reading the receipt.</param>
    /// <param name="request">Exact project, attempt, source and approved fingerprints.</param>
    /// <param name="cancellationToken">Cancels the read and closes its isolated provider connection.</param>
    /// <returns>The same isolated receipt or scoped diagnostic as the operator REST route.</returns>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-010/012, TEST-MCP-231/233.</remarks>
    [McpServerTool(Name = "federation_seed_migration_status", ReadOnly = true)]
    [Description("Read one isolated seed migration receipt as the authenticated project administrator.")]
    public Task<string> ReadSeedMigrationStatusAsync(string workspacePath, FederationMigrationExecutionRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteSeedMigrationAsync(workspacePath, "status", request, cancellationToken);

    /// <summary>Verifies the exact isolated seed and records the authenticated operator outcome.</summary>
    /// <param name="workspacePath">Workspace to authorize before reading or mutating the isolated seed.</param>
    /// <param name="request">Exact project, attempt, source and approved fingerprints.</param>
    /// <param name="cancellationToken">Cancels the operation and releases the isolated seed lock.</param>
    /// <returns>The verified receipt or the canonical migration refusal.</returns>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-010/012, TEST-MCP-231/233.</remarks>
    [McpServerTool(Name = "federation_seed_migration_verify", ReadOnly = false)]
    [Description("Verify and audit one isolated seed migration as the authenticated project administrator.")]
    public Task<string> VerifySeedMigrationAsync(string workspacePath, FederationMigrationExecutionRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteSeedMigrationAsync(workspacePath, "verify", request, cancellationToken);

    /// <summary>Starts or replays the exact isolated seed attempt as its enrolled administrator.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-185 ac-PluginLeastPrivilegeDenial, FR-MCP-187 ac-ResumeAfterBatchCommit,
    /// TR-MCP-FEDERATION-010/012/014, TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">Workspace to authorize before opening the isolated target.</param>
    /// <param name="request">Exact project, attempt, source and approved fingerprints.</param>
    /// <param name="cancellationToken">Cancels the operation and releases the isolated seed lock.</param>
    /// <returns>The durable seed receipt or the canonical migration refusal.</returns>
    [McpServerTool(Name = "federation_seed_migration_run", ReadOnly = false)]
    [Description("Start or replay the exact isolated seed for the approved source and manifest.")]
    public Task<string> RunSeedMigrationAsync(string workspacePath, FederationMigrationExecutionRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteSeedMigrationAsync(workspacePath, "run", request, cancellationToken);

    /// <summary>Resumes the exact isolated seed attempt as its enrolled administrator.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-185 ac-PluginLeastPrivilegeDenial, FR-MCP-187 ac-ResumeAfterBatchCommit,
    /// TR-MCP-FEDERATION-010/012/014, TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">Workspace to authorize before opening the isolated target.</param>
    /// <param name="request">Exact project, attempt, source and approved fingerprints.</param>
    /// <param name="cancellationToken">Cancels the operation and releases the isolated seed lock.</param>
    /// <returns>The durable seed receipt or the canonical migration refusal.</returns>
    [McpServerTool(Name = "federation_seed_migration_resume", ReadOnly = false)]
    [Description("Resume the exact isolated seed from its durable batch journal.")]
    public Task<string> ResumeSeedMigrationAsync(string workspacePath, FederationMigrationExecutionRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteSeedMigrationAsync(workspacePath, "resume", request, cancellationToken);

    /// <summary>Aborts the exact isolated seed attempt as its enrolled administrator.</summary>
    /// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// FR-MCP-185 ac-PluginLeastPrivilegeDenial, FR-MCP-187 ac-ResumeAfterBatchCommit,
    /// TR-MCP-FEDERATION-010/012/014, TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">Workspace to authorize before opening the isolated target.</param>
    /// <param name="request">Exact project, attempt, source and approved fingerprints.</param>
    /// <param name="cancellationToken">Cancels the operation and releases the isolated seed lock.</param>
    /// <returns>The durable seed receipt or the canonical migration refusal.</returns>
    [McpServerTool(Name = "federation_seed_migration_abort", ReadOnly = false)]
    [Description("Close the exact isolated seed attempt while retaining its recorded head.")]
    public Task<string> AbortSeedMigrationAsync(string workspacePath, FederationMigrationExecutionRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteSeedMigrationAsync(workspacePath, "abort", request, cancellationToken);

    /// <summary>Uses the same enrolled bearer authority for isolated seed operations as the operator REST channel.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract and FR-MCP-185 ac-PluginLeastPrivilegeDenial.</remarks>
    private Task<string> ExecuteSeedMigrationAsync(string workspacePath, string operation,
        FederationMigrationExecutionRequest request, CancellationToken cancellationToken) =>
        InvokeAuthorizedAsync(workspacePath, request.ProjectId, null, null, async (_, route) =>
        {
            var http = await RequireLocalOperatorAsync(route).ConfigureAwait(false);

            if (request.Mode != "seed" || request.JoinReview is not null)
                throw new FederationHistoryException("unsupported_capability");

            try
            {
                var isVerification = operation == "verify";
                var ledger = isVerification ? services.GetRequiredService<FederationAuditLedger>() : null;
                var verifiedOperator = isVerification
                    ? FederationSeedOperator.FromRequest(route.OwnerSubjectId, http.Request.Headers["X-Federation-Agent"])
                    : null;
                return await FederationMigrationAdministration.ExecuteAsync(operation, request, route,
                    services.GetRequiredService<IConfiguration>(), ledger, cancellationToken, verifiedOperator).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ArgumentException or DbException or HttpRequestException or IOException
                                              or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new FederationHistoryException(FederationMigrationAdministration.GetFailureCode(exception));
            }
        });

    /// <summary>Run the exact reviewed migration join as its enrolled administrator.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-187 ac-JoinCutoverRequiresReviewedMain, TR-MCP-FEDERATION-010/012/014 and TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">The exact enrolled workspace.</param>
    /// <param name="request">The reviewed migration identity, manifest, source fingerprint and exact decisions.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The shared join receipt or the scoped refusal.</returns>
    [McpServerTool(Name = "federation_join_migration_run", ReadOnly = false)]
    [Description("Run the exact reviewed migration join as its enrolled administrator.")]
    public Task<string> RunJoinMigrationAsync(string workspacePath,
        FederationMigrationExecutionRequest request, CancellationToken cancellationToken = default) =>
        ExecuteJoinMigrationAsync(workspacePath, "run", request, cancellationToken);

    /// <summary>Resume the exact reviewed migration join as its enrolled administrator.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-187 ac-JoinCutoverRequiresReviewedMain, TR-MCP-FEDERATION-010/012/014 and TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">The exact enrolled workspace.</param>
    /// <param name="request">The reviewed migration identity, manifest, source fingerprint and exact decisions.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The shared join receipt or the scoped refusal.</returns>
    [McpServerTool(Name = "federation_join_migration_resume", ReadOnly = false)]
    [Description("Resume the exact reviewed migration join as its enrolled administrator.")]
    public Task<string> ResumeJoinMigrationAsync(string workspacePath,
        FederationMigrationExecutionRequest request, CancellationToken cancellationToken = default) =>
        ExecuteJoinMigrationAsync(workspacePath, "resume", request, cancellationToken);

    /// <summary>Verify the exact imported join and review evidence as its enrolled administrator.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-187 ac-JoinCutoverRequiresReviewedMain, TR-MCP-FEDERATION-010/012/014 and TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">The exact enrolled workspace.</param>
    /// <param name="request">The reviewed migration identity, manifest, source fingerprint and exact decisions.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The shared join receipt or the scoped refusal.</returns>
    [McpServerTool(Name = "federation_join_migration_verify", ReadOnly = true)]
    [Description("Verify the exact imported join and review evidence as its enrolled administrator.")]
    public Task<string> VerifyJoinMigrationAsync(string workspacePath,
        FederationMigrationExecutionRequest request, CancellationToken cancellationToken = default) =>
        ExecuteJoinMigrationAsync(workspacePath, "verify", request, cancellationToken);

    /// <summary>Check the exact reviewed join and hub audit receipts for cutover readiness.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-187 ac-JoinCutoverRequiresReviewedMain, TR-MCP-FEDERATION-010/012/014 and TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">The exact enrolled workspace.</param>
    /// <param name="request">The reviewed migration identity, manifest, source fingerprint and exact decisions.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The shared join receipt or the scoped refusal.</returns>
    [McpServerTool(Name = "federation_join_migration_cutover_readiness", ReadOnly = true)]
    [Description("Check the exact reviewed join and hub audit receipts for cutover readiness.")]
    public Task<string> CheckJoinMigrationReadinessAsync(string workspacePath,
        FederationMigrationExecutionRequest request, CancellationToken cancellationToken = default) =>
        ExecuteJoinMigrationAsync(workspacePath, "cutover", request, cancellationToken);


    /// <summary>Uses the same reviewed join operation as REST after exact project and operator authorization.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187 ac-JoinCutoverRequiresReviewedMain,
    /// TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235.</remarks>
    private Task<string> ExecuteJoinMigrationAsync(string workspacePath, string operation,
        FederationMigrationExecutionRequest request, CancellationToken cancellationToken) =>
        InvokeAuthorizedAsync(workspacePath, request.ProjectId, null, null, async (_, route) =>
        {
            await RequireLocalOperatorAsync(route).ConfigureAwait(false);
            if (request.Mode != "join")
                throw new FederationHistoryException("unsupported_capability");

            try
            {
                return await FederationMigrationAdministration.ExecuteJoinAsync(operation, request, route,
                    services.GetRequiredService<IConfiguration>(), services.GetRequiredService<FederationAuditLedger>(),
                    services.GetService<FederationJoinIntegration>(), route.OwnerSubjectId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ArgumentException or DbException or HttpRequestException or IOException
                                              or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new FederationHistoryException(FederationMigrationAdministration.GetFailureCode(exception));
            }
        });

    /// <summary>Exports an independently verifiable archive of the enrolled project and its local branches.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains, TR-MCP-FEDERATION-010/012/014, TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">The exact enrolled workspace.</param>
    /// <param name="request">The authorized project and a fresh absolute output directory on the owner node.</param>
    /// <param name="cancellationToken">Cancels the archive creation and verification.</param>
    /// <returns>The verified manifest or the scoped export refusal.</returns>
    [McpServerTool(Name = "federation_migration_export_project", ReadOnly = false)]
    [Description("Export the enrolled project's recoverable archive as the authenticated operator.")]
    public Task<string> ExportMigrationProjectAsync(string workspacePath, FederationRecoveryExportRequest request,
        CancellationToken cancellationToken = default) =>
        ExportMigrationAsync(workspacePath, request, todosOnly: false, cancellationToken);

    /// <summary>Exports the selected branch's TODO graph to a fresh recovery directory.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-187 ac-DoltTodoExportPreservesNewWrites, TR-MCP-FEDERATION-010/012/014, TEST-MCP-231/233/235.</remarks>
    /// <param name="workspacePath">The exact enrolled workspace.</param>
    /// <param name="request">The authorized project and a fresh absolute output directory on the owner node.</param>
    /// <param name="cancellationToken">Cancels the export and integrity checks.</param>
    /// <returns>The verified selected-branch manifest or the scoped export refusal.</returns>
    [McpServerTool(Name = "federation_migration_export_todos", ReadOnly = false)]
    [Description("Export the selected branch's recoverable TODO graph as the authenticated operator.")]
    public Task<string> ExportMigrationTodosAsync(string workspacePath, FederationRecoveryExportRequest request,
        CancellationToken cancellationToken = default) =>
        ExportMigrationAsync(workspacePath, request, todosOnly: true, cancellationToken);

    /// <summary>Uses the existing export service after authenticating the exact enrolled operator.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains.</remarks>
    private Task<string> ExportMigrationAsync(string workspacePath, FederationRecoveryExportRequest request, bool todosOnly,
        CancellationToken cancellationToken) =>
        InvokeAuthorizedAsync(workspacePath, request.ProjectId, null, null, async (_, route) =>
        {
            await RequireLocalOperatorAsync(route).ConfigureAwait(false);
            try
            {
                return await FederationMigrationAdministration.ExportAsync(request, route, todosOnly,
                    services.GetRequiredService<IConfiguration>(), services.GetRequiredService<IServiceScopeFactory>(),
                    services.GetRequiredService<FederationBranchEditLeaseStore>(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ArgumentException or DbException or IOException or InvalidDataException
                                              or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new FederationHistoryException(FederationMigrationAdministration.GetFailureCode(exception));
            }
        });

    /// <summary>Reads the exact enrolled project's native branch inventory as the local operator.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade, TR-MCP-FEDERATION-010/012/013, TEST-MCP-231/233/234.</remarks>
    /// <param name="workspacePath">The authorized workspace of the enrolled project.</param>
    /// <param name="projectId">The exact project to inspect.</param>
    /// <param name="cancellationToken">Cancels the native read.</param>
    /// <returns>The inventory or a scoped refusal.</returns>
    [McpServerTool(Name = "federation_maintenance_status", ReadOnly = true)]
    [Description("Read the exact local maintenance inventory as the authenticated project operator.")]
    public Task<string> ReadMaintenanceStatusAsync(string workspacePath, Guid projectId,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, null, null, async (_, route) =>
        {
            await RequireLocalOperatorAsync(route).ConfigureAwait(false);
            return await services.GetRequiredService<FederationMaintenanceReadiness>()
                .ReadInventoryAsync(route, cancellationToken).ConfigureAwait(false);
        });

    /// <summary>Checks an exact retained local maintenance attestation as the enrolled operator.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade,
    /// TR-MCP-FEDERATION-010/013 and TEST-MCP-231/234.</remarks>
    /// <param name="workspacePath">The authorized workspace of the enrolled project.</param>
    /// <param name="request">The exact request, maintenance target and inventory fingerprint.</param>
    /// <param name="cancellationToken">Cancels the native and control-store reads.</param>
    /// <returns>The retained attestation or the branch and reason blocking the operation.</returns>
    [McpServerTool(Name = "federation_maintenance_preflight", ReadOnly = true)]
    [Description("Check one exact maintenance target as the authenticated project operator.")]
    public Task<string> PreflightMaintenanceAsync(string workspacePath, FederationMaintenanceRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteMaintenanceCheckAsync(workspacePath, request,
            (service, route) => service.PreflightAsync(route, request, cancellationToken));

    /// <summary>Records the exact local maintenance attestation as the enrolled operator.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
    /// FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-010/012/013, TEST-MCP-231/233/234.</remarks>
    /// <param name="workspacePath">The authorized workspace of the enrolled project.</param>
    /// <param name="request">The reviewed native inventory fingerprint and exact maintenance target.</param>
    /// <param name="cancellationToken">Cancels the native check and durable recording.</param>
    /// <returns>The immutable attestation or the scoped refusal.</returns>
    [McpServerTool(Name = "federation_maintenance_attest", ReadOnly = false)]
    [Description("Attest one exact local maintenance inventory as the authenticated project operator.")]
    public Task<string> AttestMaintenanceAsync(string workspacePath, FederationMaintenanceRequest request,
        CancellationToken cancellationToken = default) =>
        ExecuteMaintenanceCheckAsync(workspacePath, request,
            (service, route) => service.AttestAsync(route, request, route.OwnerSubjectId, cancellationToken));

    /// <summary>Runs a scoped check against the same service as the maintenance controller.</summary>
    /// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade.</remarks>
    private Task<string> ExecuteMaintenanceCheckAsync(string workspacePath, FederationMaintenanceRequest request,
        Func<FederationMaintenanceReadiness, FederationProjectRoute, Task<FederationMaintenanceCheck>> check) =>
        InvokeAuthorizedAsync<object?>(workspacePath, request.ProjectId, null, request.RequestId, async (_, route) =>
        {
            await RequireLocalOperatorAsync(route).ConfigureAwait(false);
            var readiness = services.GetRequiredService<FederationMaintenanceReadiness>();
            var result = await check(readiness, route).ConfigureAwait(false);
            return result.Code is null ? result.Attestation : new
            {
                contractVersion = 1,
                code = result.Code,
                message = result.Code,
                requestId = request.RequestId,
                projectId = request.ProjectId,
                branch = result.BlockedBranch,
                retryable = result.Code is "maintenance_not_ready" or "remote_unavailable" or "branch_busy",
                details = result.BlockedBranch is null ? null : new { blockedBranch = result.BlockedBranch },
            };
        });

    /// <summary>Requires an authenticated administrator JWT for the exact enrolled owner.</summary>
    /// <remarks>2026-12-17: FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-012 and TEST-MCP-233.</remarks>
    private async Task<HttpContext> RequireLocalOperatorAsync(FederationProjectRoute route)
    {
        var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
        if (http is null)
            throw new FederationHistoryException("invalid_token");

        var authentication = await http.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme).ConfigureAwait(false);
        if (!authentication.Succeeded || authentication.Principal is not { } operatorPrincipal)
            throw new FederationHistoryException("invalid_token");

        if (!operatorPrincipal.IsInRole("admin") ||
            !FederationProjectAuthorization.CanAccessLocal(route, operatorPrincipal, fullWorkspaceKey: false))
            throw new FederationHistoryException("unauthorized_project");

        return http;
    }

    /// <summary>Reads the same frozen identity evidence as the authorized project REST route.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics, FR-MCP-185 ac-PluginLeastPrivilegeDenial;
    /// TR-MCP-FEDERATION-009/012 and TEST-MCP-230/233.</remarks>
    /// <param name="workspacePath">Workspace that the MCP transport must authorize.</param>
    /// <param name="projectId">Exact enrolled project.</param>
    /// <param name="migrationId">Exact frozen migration plan identifier.</param>
    /// <param name="source">Server-registered source name.</param>
    /// <param name="manifestHash">Expected frozen plan digest.</param>
    /// <param name="cancellationToken">Cancels the identity read.</param>
    /// <returns>Serialized identity evidence or a stable federation refusal.</returns>
    [McpServerTool(Name = "federation_identity_review", ReadOnly = true)]
    [Description("Read the identity evidence for an exact frozen migration plan in the authorized project.")]
    public Task<string> IdentityReviewAsync(string workspacePath, Guid projectId, Guid migrationId, string source,
        string manifestHash, CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, null, route =>
            FederationMigrationAdministration.ReadProjectIdentityReviewAsync(
                new(migrationId, projectId, source, manifestHash), route, services, cancellationToken));

    /// <summary>Reads the same safe revision diff as the versioned REST endpoint.</summary>
    /// <param name="workspacePath">Workspace that the transport must authorize.</param>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="from">Starting revision.</param>
    /// <param name="to">Ending revision.</param>
    /// <param name="branch">Exact branch name, or the session selection when omitted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Scoped revision diff or stable error envelope.</returns>
    [McpServerTool(Name = "federation_diff", ReadOnly = true)]
    [Description("Read a sanitized diff between two federation branch revisions.")]
    public Task<string> DiffAsync(
        string workspacePath, Guid projectId, string from, string to, string? branch = null,
        CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, branch, route =>
            services.GetRequiredService<FederationBranchHistoryReader>().DiffAsync(route, from, to, cancellationToken));

    /// <summary>Reads the same sanitized branch history as the versioned REST endpoint.</summary>
    /// <param name="workspacePath">Workspace that the transport must authorize.</param>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="branch">Exact branch name, or the session selection when omitted.</param>
    /// <param name="count">Number of commits to read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Scoped native history or stable error envelope.</returns>
    [McpServerTool(Name = "federation_history", ReadOnly = true)]
    [Description("Read a sanitized page of federation branch history.")]
    public Task<string> HistoryAsync(
        string workspacePath, Guid projectId, string? branch = null, int count = 100,
        CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, branch, route =>
            services.GetRequiredService<FederationBranchHistoryReader>().HistoryAsync(route, count, cancellationToken));

    /// <summary>Reads the exact head and working set covered by a successful commit preview.</summary>
    /// <param name="workspacePath">Workspace that the transport must authorize.</param>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="branch">Exact branch name, or the session selection when omitted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Scoped commit preview or stable error envelope.</returns>
    [McpServerTool(Name = "federation_commit_preview", ReadOnly = true)]
    [Description("Inspect the local branch changes and reviewed working set for an explicit federation commit.")]
    public Task<string> PreviewAsync(
        string workspacePath, Guid projectId, string? branch = null, CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, branch, route =>
            services.GetRequiredService<FederationBranchHistoryReader>().PreviewAsync(route, cancellationToken));

    /// <summary>Lists archived conflict reviews over the same branch reader used by REST.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-SameCellConflictNeedsReview and TEST-MCP-228.</remarks>
    [McpServerTool(Name = "federation_review_list", ReadOnly = true)]
    [Description("List conflict reviews for an authorized federation branch.")]
    public Task<string> ListReviewsAsync(string workspacePath, Guid projectId, string branch,
        CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, branch, route =>
            services.GetRequiredService<FederationBranchReviewReader>().ListAsync(route, cancellationToken));

    /// <summary>Reads the scoped durable operator inbox without acknowledging notices.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
    [McpServerTool(Name = "federation_review_inbox", ReadOnly = true)]
    [Description("Read durable conflict and waiting notices for the selected branch.")]
    public Task<string> ReadReviewInboxAsync(string workspacePath, Guid projectId, string branch,
        CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, branch, route =>
            services.GetRequiredService<FederationBranchReviewReader>().ReadInboxAsync(route, cancellationToken));

    /// <summary>Reads the archived alternatives for the exact scoped review.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228.</remarks>
    [McpServerTool(Name = "federation_review_read", ReadOnly = true)]
    [Description("Read the archived alternatives for an exact federation conflict review.")]
    public Task<string> ReadReviewAsync(string workspacePath, Guid projectId, string branch, Guid reviewId,
        CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, branch, route =>
            services.GetRequiredService<FederationBranchReviewReader>().ReadAsync(route, reviewId, preview: false, cancellationToken));

    /// <summary>Verifies the archived alternatives against the current local and incoming heads.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-StaleReviewRejected and TEST-MCP-228.</remarks>
    [McpServerTool(Name = "federation_review_preview", ReadOnly = true)]
    [Description("Preview the exact conflict review after verifying its current heads.")]
    public Task<string> PreviewReviewAsync(string workspacePath, Guid projectId, string branch, Guid reviewId,
        CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, branch, route =>
            services.GetRequiredService<FederationBranchReviewReader>().ReadAsync(route, reviewId, preview: true, cancellationToken));

    /// <summary>Resolves a review through the same current-head and edit-lease checks as REST.</summary>
    /// <remarks>2026-12-16: FR-MCP-180 ac-StaleReviewRejected and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-228/231.</remarks>
    [McpServerTool(Name = "federation_review_resolve", ReadOnly = false)]
    [Description("Resolve a federation conflict using the reviewed heads, explicit choice and current edit lease.")]
    public Task<string> ResolveReviewAsync(string workspacePath, Guid projectId, string branch, Guid reviewId,
        FederationReviewResolveRequest request, CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, request.RequestId, async (binding, route) =>
        {
            var actor = binding.Actor ?? throw new FederationHistoryException("invalid_token");
            if (!binding.CanPublish)
                throw new FederationHistoryException("unauthorized_project");
            var token = binding.Token ?? throw new FederationHistoryException("lease_lost");
            var resolution = services.GetService<FederationReviewResolution>()
                ?? throw new FederationHistoryException("remote_unavailable");
            // 2026-12-19: TEST-MCP-231, ac-EveryPluginUsesSameContract. Audit the admitted invocation independently.
            var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
            if (http is not null)
                await FederationHistoryInvocationAudit.RecordAsync(services, route, actor,
                    http.Request.Headers["X-Federation-Agent"], request.RequestId, reviewId, cancellationToken).ConfigureAwait(false);
            var result = await resolution.ResolveAsync(route, reviewId, token, actor, request, cancellationToken).ConfigureAwait(false);
            return new { contractVersion = 1, projectId, branch = route.Branch, reviewId, result.CommitHash, result.PublicationState };
        });

    /// <summary>Reads the current-epoch publication receipt for an exact authored request.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and TEST-MCP-229.</remarks>
    [McpServerTool(Name = "federation_publication_status", ReadOnly = true)]
    [Description("Read the confirmed or unconfirmed publication outcome of an exact branch request.")]
    public Task<string> ReadPublicationAsync(string workspacePath, Guid projectId, string branch, Guid requestId,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, requestId, (_, route) =>
        {
            var operations = services.GetService<FederationPublicationOperations>()
                ?? throw new FederationHistoryException("remote_unavailable");
            return operations.ReadAsync(route, requestId, cancellationToken);
        });

    /// <summary>Resumes an exact authored publication without creating a new commit.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and TEST-MCP-229.</remarks>
    [McpServerTool(Name = "federation_publication_resume", ReadOnly = false)]
    [Description("Resume delivery of an exact authored publication request.")]
    public Task<string> ResumePublicationAsync(string workspacePath, Guid projectId, string branch, Guid requestId,
        CancellationToken cancellationToken = default) =>
        MutatePublicationAsync(workspacePath, projectId, branch, requestId, (operations, route, _) =>
            operations.ResumeAsync(route, requestId, cancellationToken));

    /// <summary>Cancels remaining delivery for an exact, confirmed authored publication.</summary>
    /// <remarks>2026-12-16: FR-MCP-181 ac-PluginRecoveryControls and TEST-MCP-229.</remarks>
    [McpServerTool(Name = "federation_publication_cancel", ReadOnly = false)]
    [Description("Cancel remaining local delivery and return the durable outcome for an exact confirmed publication.")]
    public Task<string> CancelPublicationAsync(string workspacePath, Guid projectId, string branch, Guid requestId,
        CancellationToken cancellationToken = default) =>
        MutatePublicationAsync(workspacePath, projectId, branch, requestId, (operations, route, actor) =>
            operations.CancelRemainingAsync(route, requestId, actor, cancellationToken));

    /// <summary>Checks the authenticated publisher before invoking the shared operation service.</summary>
    private Task<string> MutatePublicationAsync(string workspacePath, Guid projectId, string branch, Guid requestId,
        Func<FederationPublicationOperations, FederationProjectRoute, string, Task<FederationPublicationOperationStatus>> mutate) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, requestId, (binding, route) =>
        {
            var actor = binding.Actor ?? throw new FederationHistoryException("invalid_token");
            if (!binding.CanPublish)
                throw new FederationHistoryException("unauthorized_project");
            var operations = services.GetService<FederationPublicationOperations>()
                ?? throw new FederationHistoryException("remote_unavailable");
            return mutate(operations, route, actor);
        });

    /// <summary>Queues synchronization through the authorized node for the exact requested branch.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-AckOldGenerationPreservesNewRequest, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply,
    /// and FR-MCP-183 ac-EveryPluginUsesSameContract. TEST-MCP-227/229/231.</remarks>
    [McpServerTool(Name = "federation_sync_request", ReadOnly = false)]
    [Description("Request synchronization for a federation branch using a stable request ID.")]
    public Task<string> RequestSyncAsync(string workspacePath, Guid projectId, Guid requestId, string branch,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, requestId, (binding, route) =>
        {
            if (requestId == Guid.Empty)
                throw new FederationHistoryException("invalid_request");
            if (binding.Actor is null)
                throw new FederationHistoryException("invalid_token");
            var demand = services.GetService<FederationSyncDemand>() ?? throw new FederationHistoryException("remote_unavailable");
            return demand.RequestAsync(route, requestId, cancellationToken);
        });

    /// <summary>Lists retained local and published branch observations for the authorized project.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-StaleBranchReportedNotDeleted and ac-EveryPluginUsesSameContract, TEST-MCP-231.</remarks>
    [McpServerTool(Name = "federation_branch_list", ReadOnly = true)]
    [Description("List federation branches for this project, including stale published observations.")]
    public Task<string> ListBranchesAsync(string workspacePath, Guid projectId, CancellationToken cancellationToken = default) =>
        ReadAuthorizedAsync(workspacePath, projectId, null, route =>
            services.GetRequiredService<FederationBranchStatusReader>().ListAsync(route, cancellationToken));

    /// <summary>Creates a local branch from the exact reviewed source and head.</summary>
    /// <remarks>2026-12-16: FR-MCP-177 and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-225/231.</remarks>
    [McpServerTool(Name = "federation_branch_create", ReadOnly = false)]
    [Description("Create a local federation branch from an explicitly reviewed source head.")]
    public Task<string> CreateBranchAsync(string workspacePath, Guid projectId, FederationBranchCreateRequest request,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, null, request.RequestId, async (binding, route) =>
        {
            if (binding.Actor is null)
                throw new FederationHistoryException("invalid_token");
            var head = await services.GetRequiredService<FederationBranchLifecycleService>()
                .CreateAsync(route, request, cancellationToken).ConfigureAwait(false);
            return new { contractVersion = 1, projectId, request.Branch, head };
        });

    /// <summary>Merges two exact reviewed heads using the authenticated publish grant and target editing lease.</summary>
    /// <remarks>2026-12-16: FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and FR-MCP-183 ac-EveryPluginUsesSameContract,
    /// TR-MCP-FEDERATION-004/010 and TEST-MCP-225/231.</remarks>
    [McpServerTool(Name = "federation_branch_merge", ReadOnly = false)]
    [Description("Merge the reviewed source into the target federation branch using its current editing lease.")]
    public Task<string> MergeBranchesAsync(string workspacePath, Guid projectId, FederationBranchMergeRequest request,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, request.TargetBranch, request.RequestId, async (binding, route) =>
        {
            var actor = binding.Actor ?? throw new FederationHistoryException("invalid_token");
            if (!binding.CanPublish)
                throw new FederationHistoryException("unauthorized_project");
            var token = binding.Token ?? throw new FederationHistoryException("lease_lost");
            var result = await services.GetRequiredService<FederationBranchLifecycleService>()
                .MergeAsync(route, token, actor, request, cancellationToken).ConfigureAwait(false);
            return new { contractVersion = 1, projectId, branch = route.Branch, result.CommitHash, result.PublicationState };
        });

    /// <summary>Selects an ordinary branch for a verified actor holding its current session lease.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.
    /// Reuses the REST selection service and its lease validation.</remarks>
    /// <param name="workspacePath">Workspace authorized by the transport.</param>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="request">Exact branch, session, fence and request identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Versioned selection or a stable federation error.</returns>
    [McpServerTool(Name = "federation_branch_select", ReadOnly = false)]
    [Description("Select a federation branch for the editing session after validating its current lease.")]
    public Task<string> SelectAsync(
        string workspacePath, Guid projectId, FederationBranchSelectRequest request,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, null, request.RequestId, async (binding, route) =>
        {
            var actor = binding.Actor ?? throw new FederationHistoryException("invalid_token");
            var head = await services.GetRequiredService<FederationBranchLifecycleService>()
                .SelectAsync(route, actor, request, cancellationToken).ConfigureAwait(false);
            return new { contractVersion = 1, projectId, request.SessionId, request.Branch, head };
        });

    /// <summary>Requests an ordinary edit lease for the bound editing subject.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    /// <param name="workspacePath">Workspace authorized by the transport.</param>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="request">Editing session and request identifier.</param>
    /// <param name="branch">Exact branch, or the session selection when omitted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Owned lease receipt or a stable federation error.</returns>
    [McpServerTool(Name = "federation_edit_lease_request", ReadOnly = false)]
    [Description("Request an ordinary federation branch editing lease for the authenticated editor.")]
    public Task<string> RequestEditLeaseAsync(
        string workspacePath, Guid projectId, FederationBranchLeaseRequest request, string? branch = null,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, request.RequestId, (binding, route) =>
        {
            var actor = binding.Actor ?? throw new FederationHistoryException("invalid_token");
            return services.GetRequiredService<FederationBranchLifecycleService>()
                .RequestLeaseAsync(route, actor, request, cancellationToken);
        });

    /// <summary>Releases the authenticated caller's exact branch edit lease.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    /// <param name="workspacePath">Workspace authorized by the transport.</param>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="request">Stable release correlation identifier.</param>
    /// <param name="branch">Exact branch, or the session selection when omitted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Durable release receipt or a stable federation error.</returns>
    [McpServerTool(Name = "federation_edit_lease_release", ReadOnly = false)]
    [Description("Release the authenticated editor's federation branch lease while preserving the working set.")]
    public Task<string> ReleaseEditLeaseAsync(
        string workspacePath, Guid projectId, FederationBranchLeaseReleaseRequest request, string? branch = null,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, request.RequestId, (binding, route) =>
        {
            if (binding.Actor is null)
                throw new FederationHistoryException("invalid_token");
            var token = binding.Token ?? throw new FederationHistoryException("lease_lost");
            return services.GetRequiredService<FederationBranchLifecycleService>()
                .ReleaseLeaseAsync(route, token, request.RequestId, cancellationToken);
        });

    /// <summary>Reads the exact fence and native roots for an authorized takeover review.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [McpServerTool(Name = "federation_edit_takeover_preview", ReadOnly = true)]
    [Description("Read the exact branch state for an authorized federation edit lease takeover.")]
    public Task<string> PreviewEditTakeoverAsync(string workspacePath, Guid projectId, string? branch = null,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, null, (binding, route) =>
        {
            if (!binding.CanReviewEditTakeover)
                throw new FederationHistoryException("unauthorized_project");
            return services.GetRequiredService<FederationBranchLifecycleService>()
                .PreviewTakeoverAsync(route, cancellationToken);
        });

    /// <summary>Transfers the inactive incumbent lease after confirming the branch state still matches the review.</summary>
    /// <remarks>2026-12-16: FR-MCP-189 ac-PluginEditingOwnership, TR-MCP-FEDERATION-016 and TEST-MCP-237.</remarks>
    [McpServerTool(Name = "federation_edit_lease_takeover", ReadOnly = false)]
    [Description("Apply an authorized federation lease takeover of the exact reviewed branch state.")]
    public Task<string> TakeoverEditLeaseAsync(string workspacePath, Guid projectId, FederationBranchTakeoverRequest request,
        string? branch = null, CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, request.RequestId, (binding, route) =>
        {
            var actor = binding.Actor ?? throw new FederationHistoryException("invalid_token");
            if (!binding.CanReviewEditTakeover)
                throw new FederationHistoryException("unauthorized_project");
            return services.GetRequiredService<FederationBranchLifecycleService>()
                .TakeoverLeaseAsync(route, actor, request, cancellationToken);
        });

    /// <summary>Commits the reviewed working set using the transport's authenticated edit lease.</summary>
    /// <remarks>2026-12-16: FR-MCP-183 ac-EveryPluginUsesSameContract, TR-MCP-FEDERATION-010 and TEST-MCP-231.
    /// Reuses the REST history service for admission, expected state and replay.</remarks>
    /// <param name="workspacePath">Workspace authorized by the transport.</param>
    /// <param name="projectId">Immutable federation project identifier.</param>
    /// <param name="request">Reviewed head and working set, fence, and commit metadata.</param>
    /// <param name="branch">Exact branch, or the session selection when omitted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Versioned commit receipt or a stable federation error.</returns>
    [McpServerTool(Name = "federation_commit", ReadOnly = false)]
    [Description("Explicitly commit the previously reviewed working set to a federation branch.")]
    public Task<string> CommitAsync(
        string workspacePath, Guid projectId, FederationLocalCommitRequest request, string? branch = null,
        CancellationToken cancellationToken = default) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, request.RequestId, async (binding, route) =>
        {
            var actor = binding.Actor ?? throw new FederationHistoryException("invalid_token");
            var token = binding.Token ?? throw new FederationHistoryException("lease_lost");
            // 2026-12-19: TEST-MCP-231, ac-EveryPluginUsesSameContract. Audit the admitted invocation independently.
            var http = services.GetService<IHttpContextAccessor>()?.HttpContext;
            if (http is not null)
                await FederationHistoryInvocationAudit.RecordAsync(services, route, actor,
                    http.Request.Headers["X-Federation-Agent"], request.RequestId, null, cancellationToken).ConfigureAwait(false);
            var result = await services.GetRequiredService<FederationLocalHistoryService>()
                .CommitAsync(route, token, actor, request, cancellationToken).ConfigureAwait(false);
            return new
            {
                contractVersion = 1, projectId, branch = route.Branch, result.CommitHash, result.PublicationState,
                result.AlreadyApplied,
            };
        });

    /// <summary>Routes a read through the current authenticated branch without a mutation request identifier.</summary>
    private Task<string> ReadAuthorizedAsync<TResult>(
        string workspacePath, Guid projectId, string? branch, Func<FederationProjectRoute, Task<TResult>> read) =>
        InvokeAuthorizedAsync(workspacePath, projectId, branch, null, (_, route) => read(route));

    /// <summary>Resolves an authorized route and retains diagnostics for the exact command request.</summary>
    private async Task<string> InvokeAuthorizedAsync<TResult>(
        string workspacePath, Guid projectId, string? branch, Guid? requestId,
        Func<FederationProjectRequest, FederationProjectRoute, Task<TResult>> operation)
    {
        if (projectId == Guid.Empty)
            return Failure("invalid_request", projectId, branch, requestId);

        // FederationMcpProjectBinding supplies this route only after the transport authorizes the workspace.
        var binding = FederationProjectRequest.Current;
        if (binding is null || binding.Route.ProjectId != projectId)
            return Failure("unauthorized_project", projectId, branch, requestId);

        var catalog = services.GetRequiredService<FederationProjectCatalog>();
        var enrolled = catalog.Find(workspacePath);
        if (enrolled is null || FederationProjectRequest.SelectFor(enrolled) != binding.Route)
            return Failure("unauthorized_project", projectId, branch, requestId);

        var selected = branch ?? binding.Route.Branch;
        if (!FederationBranchLifecycleService.IsOrdinaryBranch(selected))
            return Failure("invalid_request", projectId, null, requestId);

        try
        {
            var result = await operation(binding, binding.Route.ForBranch(selected)).ConfigureAwait(false);
            return JsonSerializer.Serialize(result, s_json);
        }
        catch (FederationBranchEditException exception)
        {
            return Failure(exception.Code, projectId, selected, requestId);
        }
        catch (FederationSyncSchemaRefusalException refusal)
        {
            return Failure("incompatible_schema", projectId, selected, requestId, refusal.Details);
        }
        catch (FederationHistoryException exception)
        {
            return Failure(exception.Code, projectId, selected, requestId);
        }
        catch (DbException)
        {
            return Failure("remote_unavailable", projectId, selected, requestId);
        }
    }

    /// <summary>Reports a normalized diagnostic without exposing database details.</summary>
    private static string Failure(string code, Guid projectId, string? branch, Guid? requestId, object? details = null) =>
        JsonSerializer.Serialize(new
        {
            contractVersion = 1, code, message = "The federation history operation could not complete.",
            requestId, projectId, branch, retryable = code == "remote_unavailable", details,
        }, s_json);
}
