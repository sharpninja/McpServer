using QBrainAi.Client;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Runs the initial native clone for an exact locally enrolled project.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-CloneRefusesNonemptyTarget and ac-UnauthorizedProjectDenied,
/// FR-MCP-185 ac-ForeignProjectCloneDenied, TR-MCP-FEDERATION-003/012, TEST-MCP-224/233.
/// The operator invokes the local command and delivers the already issued read grant through redirected input.</remarks>
internal static class FederationCloneCommand
{
    internal const string Usage =
        "database clone --project-id <id> --workspace <absolute path> < redirected reference-token input";

    /// <summary>Identifies the exact locally provisioned project and workspace requested by the operator.</summary>
    internal sealed record Invocation(Guid ProjectId, string Workspace);

    /// <summary>Claims only the database clone command and rejects ambiguous or incomplete arguments.</summary>
    internal static bool TryParse(string[] arguments, out Invocation? invocation)
    {
        invocation = null;
        if (arguments is not ["database", "clone", ..])
            return false;
        if (arguments.Length != 6)
            return true;

        var (id, path) = arguments[2] switch
        {
            "--project-id" when arguments[4] == "--workspace" => (arguments[3], arguments[5]),
            "--workspace" when arguments[4] == "--project-id" => (arguments[5], arguments[3]),
            _ => ("", ""),
        };
        if (Guid.TryParse(id, out var project) && project != Guid.Empty && Path.IsPathFullyQualified(path))
            invocation = new(project, path);

        return true;
    }

    /// <summary>Uses the same project catalog and host-local gates as the server without starting normal writers.</summary>
    internal static async Task<int> RunAsync(Invocation command, IConfiguration configuration,
        string? instanceName, CancellationToken cancellationToken)
    {
        try
        {
            var options = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>() ?? new();
            var route = new FederationProjectCatalog(options, configuration, WorkspacePathNormalizer.Process).Find(command.Workspace);
            if (!options.Enabled || route is null || route.ProjectId != command.ProjectId)
                throw new FederationHistoryException("unauthorized_project");

            var source = configuration.GetSection($"{FederationOptions.SectionName}:InitialClone:{route.ProjectId:D}");
            if (!Uri.TryCreate(source["Endpoint"], UriKind.Absolute, out var endpoint))
                throw new FederationHistoryException("remote_unavailable");

            var remote = new FederationNativeCloneRemote(endpoint, source["ExecutablePath"] ?? "",
                source["ExecutableSha256"] ?? "", source["TransportPolicyPath"] ?? "");
            await using var services = new ServiceCollection().BuildServiceProvider();
            var directory = McpInstanceResolver.ResolveDataPath(configuration, instanceName, "federation-branch-gates");
            var gates = new FederationBranchEditLeaseStore(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, directory);
            await new FederationInitialCloneService(gates).CloneAsync(route, remote, ReadReferenceAsync, cancellationToken)
                .ConfigureAwait(false);
            return 0;
        }
        catch (FederationHistoryException exception)
        {
            Console.Error.WriteLine(exception.Code);
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("credential_helper_cancelled");
            return 1;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("remote_unavailable");
            return 1;
        }
    }

    /// <summary>Reads the opaque reference grant from an invocation's private input after destination preflight.</summary>
    private static ValueTask<string?> ReadReferenceAsync(CancellationToken cancellationToken) =>
        Console.IsInputRedirected ? Console.In.ReadLineAsync(cancellationToken) : ValueTask.FromResult<string?>(null);
}
