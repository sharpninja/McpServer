using System.Security.Claims;
using Duende.IdentityServer.Validation;

namespace QBrainAi.Support.Mcp.Identity;

/// <summary>Binds a client-credentials reference grant to one registered native upload request.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-ConcurrentPublishPreservesBothHistories and
/// FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy, TR-MCP-FEDERATION-005/012, TEST-MCP-226/233.
/// The confirmed project and request travel in the persisted reference grant without changing the native client's credential channel.</remarks>
internal sealed class FederationUploadTokenRequestValidator : ICustomTokenRequestValidator
{
    internal const string Parameter = "federation_publication";
    internal const string Claim = "qbrain_federation_publication";

    /// <inheritdoc />
    public Task ValidateAsync(CustomTokenRequestValidationContext context)
    {
        var result = context.Result;
        var request = result?.ValidatedRequest;
        var values = request?.Raw?.GetValues(Parameter);
        if (result is null || request is null || values is null)
            return Task.CompletedTask;

        if (request.GrantType != "client_credentials" ||
            !request.Client.ClientId.StartsWith(FederationReferenceTokenAdmission.ClientPrefix, StringComparison.Ordinal) ||
            values is not [var value] || value.Split('/') is not [var project, var publication] ||
            !Guid.TryParseExact(project, "D", out var projectId) || projectId == Guid.Empty ||
            !Guid.TryParseExact(publication, "D", out var requestId) || requestId == Guid.Empty ||
            request.RequestedScopes?.Contains($"fed.project.{projectId:D}.publish", StringComparer.Ordinal) != true)
        {
            result.IsError = true;
            result.Error = "invalid_request";
            return Task.CompletedTask;
        }

        request.ClientClaims = [.. request.ClientClaims, new Claim(Claim, Binding(projectId, requestId))];
        return Task.CompletedTask;
    }

    /// <summary>Formats the exact project/request binding validated by the gateway.</summary>
    internal static string Binding(Guid projectId, Guid requestId) => $"{projectId:D}/{requestId:D}";
}
