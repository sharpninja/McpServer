using QBrainAi.Client;
using QBrainAi.Repl.Core;

namespace QBrainAi.Repl.Host;

/// <summary>Routes explicitly authorized federation commands through the signed-in session without changing the workspace client.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187,
/// TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235. The server retains administrator and project authorization.
/// 2026-12-18: FR-MCP-181 ac-PluginRecoveryControls, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// FR-MCP-189 ac-PluginEditingOwnership, FR-MCP-183 ac-ReconnectRevalidatesContext, TEST-MCP-229/231/233/237.
/// Publication recovery and editing ownership use the existing exact-origin signed-in identity.
/// The server still enforces project membership, publish scope, role and lease fences.
/// 2026-12-18: FR-MCP-180 ac-StaleReviewRejected and FR-MCP-183 ac-EveryPluginUsesSameContract, TEST-MCP-228/231.
/// Reviewed conflict submission and authored commit already require a verified actor and current branch lease.</remarks>
internal sealed class OperatorMigrationPassthrough(
    IGenericClientPassthrough ordinary, Func<IGenericClientPassthrough?> getSignedInClient) : IGenericClientPassthrough
{
    private static readonly HttpClient OperatorHttp = new(new HttpClientHandler { AllowAutoRedirect = false });

    private static readonly HashSet<string> OperatorMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(FederationClient.PlanSeedMigrationAsync),
        nameof(FederationClient.PlanJoinMigrationAsync),
        nameof(FederationClient.ReadMigrationIdentityReviewAsync),
        nameof(FederationClient.ExecuteMigrationAsync),
        nameof(FederationClient.GetSeedMigrationStatusAsync),
        nameof(FederationClient.CheckJoinCutoverReadinessAsync),
        nameof(FederationClient.ExportMigrationProjectAsync),
        nameof(FederationClient.ExportMigrationTodosAsync),
    };

    /// <summary>Typed publication recovery and editing ownership commands that need a verified project subject.</summary>
    private static readonly HashSet<string> ProjectIdentityMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(FederationClient.ShareAuthoredPublicationAsync),
        nameof(FederationClient.ResumeAuthoredPublicationAsync),
        nameof(FederationClient.CancelAuthoredPublicationAsync),
        nameof(FederationClient.RequestEditLeaseAsync),
        nameof(FederationClient.ReleaseEditLeaseAsync),
        nameof(FederationClient.PreviewEditTakeoverAsync),
        nameof(FederationClient.TakeoverEditLeaseAsync),
        nameof(FederationClient.RevalidateBranchSessionAsync),
        nameof(FederationClient.CommitBranchAsync),
        nameof(FederationClient.ResolveProjectReviewAsync),
    };

    /// <summary>Creates a command-local view of the verified signed-in session without changing the workspace client.</summary>
    internal static IGenericClientPassthrough? CreateOperatorClient(QBrainAiClientOptions workspace,
        Func<Uri, string?> readOperatorToken, IClientMutationPolicy policy, HttpClient? transport = null)
    {
        if (workspace.CredentialDiagnostic is not null || string.IsNullOrWhiteSpace(workspace.WorkspacePath))
            return null;

        var token = readOperatorToken(workspace.BaseUrl);
        if (token is null)
            return null;

        var options = new QBrainAiClientOptions
        {
            BaseUrl = workspace.BaseUrl,
            WorkspacePath = workspace.WorkspacePath,
            FederationAgent = workspace.FederationAgent,
            BearerToken = token,
        };
        return new GenericClientPassthrough(new QBrainAiClient(transport ?? OperatorHttp, options), policy);
    }

    /// <inheritdoc />
    public async Task<object?> InvokeAsync(string clientName, string methodName, Dictionary<string, object?> arguments,
        CancellationToken cancellationToken = default)
    {
        var target = ordinary;
        if (string.Equals(clientName, "federation", StringComparison.OrdinalIgnoreCase))
        {
            if (OperatorMethods.Contains(methodName))
                target = getSignedInClient() ?? throw new McpUnauthorizedException(
                    "A current operator session for this server is required. Sign in with the operator client.", "invalid_token");
            else if (ProjectIdentityMethods.Contains(methodName))
                target = getSignedInClient() ?? throw new McpUnauthorizedException(
                    "A current signed-in project identity for this server is required.", "invalid_token");
        }

        return await target.InvokeAsync(clientName, methodName, arguments, cancellationToken).ConfigureAwait(false);
    }
}
