using QBrainAi.Client;
using QBrainAi.Repl.Core;

namespace QBrainAi.Repl.Host;

/// <summary>Routes explicit operator migration commands without adding operator credentials to the workspace client.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-187,
/// TR-MCP-FEDERATION-010/014 and TEST-MCP-231/235. The server retains administrator and project authorization.</remarks>
internal sealed class OperatorMigrationPassthrough(
    IGenericClientPassthrough ordinary, Func<IGenericClientPassthrough?> getOperatorClient) : IGenericClientPassthrough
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

    /// <summary>Creates a command-local view of the verified operator session without changing the workspace client.</summary>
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
        if (string.Equals(clientName, "federation", StringComparison.OrdinalIgnoreCase) && OperatorMethods.Contains(methodName))
        {
            target = getOperatorClient() ?? throw new McpUnauthorizedException(
                "A current operator session for this server is required. Sign in with the operator client.", "invalid_token");
        }

        return await target.InvokeAsync(clientName, methodName, arguments, cancellationToken).ConfigureAwait(false);
    }
}
