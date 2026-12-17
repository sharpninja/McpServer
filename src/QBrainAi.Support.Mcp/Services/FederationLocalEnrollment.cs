using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Provides project selection and initial clone for an already authorized workspace.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-002/003, FR-MCP-176 ac-PluginEnrollmentDiagnostics and ac-CloneRefusesNonemptyTarget;
/// TR-MCP-FEDERATION-003/010 and TEST-MCP-224/231.</remarks>
internal sealed class FederationLocalEnrollment(FederationBranchEditLeaseStore gates, IConfiguration configuration)
{
    /// <summary>Reads only the project and branch admitted by the caller's workspace binding.</summary>
    /// <param name="route">Exact authorized project and selected branch.</param>
    /// <returns>The accessible local enrollment without connection or credential data.</returns>
    internal static FederationLocalEnrollmentSelection Read(FederationProjectRoute route) =>
        new(1, route.ProjectId, route.Branch, route.SchemaVersion);

    /// <summary>Clones into the exact configured destination and explains an occupied target.</summary>
    /// <param name="route">Exact authorized project and requested ordinary branch.</param>
    /// <param name="requestId">Correlation identifier for the invocation.</param>
    /// <param name="cancellationToken">Cancels the owned clone operation.</param>
    /// <returns>Scoped clone outcome. An occupied target is a refusal before remote work.</returns>
    internal async Task<FederationLocalCloneOutcome> CloneAsync(FederationProjectRoute route, Guid requestId,
        CancellationToken cancellationToken)
    {
        if (requestId == Guid.Empty)
            throw new FederationHistoryException("invalid_request");

        var options = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>() ?? new();
        using var transport = new FederationNodeControlClient(options, configuration);
        try
        {
            await new FederationInitialCloneService(gates).CloneConfiguredAsync(route,
                () => options.Enabled ? transport.ReadInitialCloneRemote(route.ProjectId) :
                    throw new FederationHistoryException("unsupported_capability"),
                async token => await transport.IssueInitialCloneGrantAsync(route, token).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);
        }
        catch (FederationHistoryException exception) when (exception.Code == "target_not_empty")
        {
            var details = new FederationCloneTargetDiagnostic(route.ProjectId, route.Branch,
                "Select an empty clone destination for this project and retry.");
            return new(1, route.ProjectId, route.Branch, requestId, "refused", exception.Code, false, details);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or UnauthorizedAccessException ||
            exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new FederationHistoryException("remote_unavailable");
        }

        return new(1, route.ProjectId, route.Branch, requestId, "cloned", null, false, null);
    }
}

/// <summary>Identifies the exact project selected by the workspace before clone.</summary>
internal sealed record FederationLocalEnrollmentSelection(int ContractVersion, Guid ProjectId, string Branch, string SchemaVersion);

/// <summary>Reports the stable refusal and remediation for the same project and branch.</summary>
internal sealed record FederationCloneTargetDiagnostic(Guid ProjectId, string Branch, string Remediation);

/// <summary>Reports the result of a clone attempt without disclosing host paths.</summary>
internal sealed record FederationLocalCloneOutcome(int ContractVersion, Guid ProjectId, string Branch, Guid RequestId,
    string Outcome, string? Code, bool Retryable, FederationCloneTargetDiagnostic? Details)
{
    /// <summary>Retains the operator remedy in the human-facing refusal text.</summary>
    public string? Message => Details?.Remediation;

    /// <summary>Preserves the same status for tool callers without an HTTP envelope.</summary>
    public int HttpStatus => Details is null ? StatusCodes.Status200OK : StatusCodes.Status409Conflict;
}
