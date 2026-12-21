using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using YamlDotNet.RepresentationModel;

/// <summary>Coordinates the operator-authenticated federation preflight around a service update.</summary>
/// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade; TR-MCP-FEDERATION-013 and TEST-MCP-234.
/// The protected operation cannot start when a local enrolled project has no matching readiness fence.</remarks>
internal sealed class FederationDeploymentMaintenance : IDisposable
{
    private const string MaintenanceRoute = "/qbrainai/federation/maintenance/";
    private readonly HttpClient _client;
    private readonly Mutex _updateLock;
    private readonly IReadOnlyList<ProjectRequest> _projects;

    /// <summary>Creates a deployment client for the exact loopback host and verified request set.</summary>
    private FederationDeploymentMaintenance(HttpClient client, Mutex updateLock, IReadOnlyList<ProjectRequest> projects)
    {
        _client = client;
        _updateLock = updateLock;
        _projects = projects;
    }

    /// <summary>Validates the staged artifact, inventories the installed host and reserves every exact attestation.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade. The JWT is read only from the operator's environment.
    /// 2026-12-21: TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch.
    /// An existing staged artifact can be checked before elevation using reserve=false. The deployment target reserves after elevation.</remarks>
    internal static FederationDeploymentMaintenance Begin(string installPath, string stagedBinary, int port, string requestFile,
        bool reserve = true) =>
        Begin(installPath, stagedBinary, port, requestFile,
            new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false },
            Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_MAINTENANCE_JWT"), reserve);

    /// <summary>Runs the actual deployment preflight with a caller-supplied HTTP transport and operator credential.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and TEST-MCP-234.</remarks>
    internal static FederationDeploymentMaintenance Begin(string installPath, string stagedBinary, int port, string requestFile,
        HttpMessageHandler transport, string? operatorToken, bool reserve = true)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var discoveryAddress = new Uri($"http://127.0.0.1:{port}");
        var updateLock = AcquireUpdateLock(installPath);
        var client = new HttpClient(transport)
        {
            BaseAddress = discoveryAddress,
            Timeout = TimeSpan.FromSeconds(30),
        };
        try
        {
            var document = string.IsNullOrWhiteSpace(requestFile)
                ? null : JsonSerializer.Deserialize<DeploymentRequest>(File.ReadAllText(requestFile), JsonSerializerOptions.Web);
            using var scope = client.GetAsync("/health/federation-maintenance").GetAwaiter().GetResult();
            var configured = HasLocalProjects(Path.Combine(installPath, "appsettings.yaml"));
            if (scope.StatusCode == HttpStatusCode.NotFound && !configured && document is null)
                return new(client, updateLock, []);
            if (!scope.IsSuccessStatusCode)
                throw new InvalidOperationException("Federation maintenance discovery failed before service replacement.");

            var projectCount = scope.Content.ReadFromJsonAsync<int>().GetAwaiter().GetResult();
            if (projectCount == 0 && !configured && document is null)
                return new(client, updateLock, []);
            var projects = document?.Projects;
            if (projects is null || projects.Length != projectCount || projectCount == 0 ||
                projects.Select(project => project.Request.ProjectId).Distinct().Count() != projectCount ||
                projects.Any(project => project.Request.Operation != "binary" || !Path.IsPathFullyQualified(project.WorkspacePath)) ||
                projects.Select(project => project.Request.MaintenanceEpoch).Distinct().Count() != 1 ||
                projects.Select(project => project.Request.TargetBinaryVersion).Distinct(StringComparer.Ordinal).Count() != 1)
                throw new InvalidOperationException("Federation maintenance requires an exact request for every enrolled project.");

            using var binary = File.OpenRead(stagedBinary);
            var actual = Convert.ToHexString(SHA256.HashData(binary));
            if (!string.Equals(actual, document!.ArtifactSha256, StringComparison.OrdinalIgnoreCase) ||
                projects.Any(project => !string.Equals(actual, project.Request.TargetBinarySha256, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The staged executable differs from the approved federation maintenance artifact.");

            if (string.IsNullOrWhiteSpace(operatorToken))
                throw new InvalidOperationException("Federation maintenance requires the existing operator credential.");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", operatorToken);
            var maintenance = new FederationDeploymentMaintenance(client, updateLock, projects);
            foreach (var project in projects)
                maintenance.Send(project, "preflight");
            if (reserve)
                maintenance.Reserve();
            return maintenance;
        }
        catch
        {
            client.Dispose();
            updateLock.ReleaseMutex();
            updateLock.Dispose();
            throw;
        }
    }

    /// <summary>Reserves the exact project snapshots after elevation and before installation changes begin.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch.</remarks>
    internal void Reserve()
    {
        foreach (var project in _projects)
            Send(project, "begin");
    }

    /// <summary>Releases the reservations after the replacement host verifies the exact running binary.</summary>
    internal void Complete()
    {
        foreach (var project in _projects)
            Send(project, "complete");
    }

    /// <summary>Disposes the credential-bearing client. The service retains unresolved maintenance fences.</summary>
    public void Dispose()
    {
        _client.Dispose();
        _updateLock.ReleaseMutex();
        _updateLock.Dispose();
    }

    /// <summary>Excludes concurrent updates of the same installation across the readiness and replacement steps.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade. The deployment target owns the mutex on its calling thread.</remarks>
    private static Mutex AcquireUpdateLock(string installPath)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installPath));
        if (OperatingSystem.IsWindows())
            path = path.ToUpperInvariant();

        var key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)));
        var mutex = new Mutex(initiallyOwned: false, (OperatingSystem.IsWindows() ? "Global\\" : "") + "McpServiceUpdate-" + key);
        try
        {
            if (!mutex.WaitOne(TimeSpan.Zero))
                throw new InvalidOperationException("A service update is already running for the same installation.");

            return mutex;
        }
        catch (AbandonedMutexException)
        {
            // The prior process is gone and this thread now owns the mutex. The durable project fence is rechecked.
            return mutex;
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    /// <summary>Sends an exact scoped request without including credentials or a raw body in build logs.</summary>
    private void Send(ProjectRequest project, string operation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, MaintenanceRoute + operation);
        request.Headers.Add("X-Workspace-Path", project.WorkspacePath);
        request.Content = JsonContent.Create(project.Request);
        using var response = _client.SendAsync(request).GetAwaiter().GetResult();
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new InvalidOperationException($"Federation {operation} returned 409 maintenance_not_ready for project {project.Request.ProjectId:D}.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Federation {operation} returned {(int)response.StatusCode} for project {project.Request.ProjectId:D}.");
    }

    /// <summary>Recognizes configured local enrollments when an older running service lacks the discovery endpoint.</summary>
    private static bool HasLocalProjects(string settingsFile)
    {
        if (!File.Exists(settingsFile))
            return false;
        var yaml = new YamlStream();
        using var reader = File.OpenText(settingsFile);
        yaml.Load(reader);
        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
            throw new InvalidDataException("The installed appsettings.yaml is not a single mapping.");
        foreach (var sectionName in new[] { "QBrainAi", "Mcp" })
        {
            if (Child(root, sectionName) is YamlMappingNode section &&
                Child(section, "Federation") is YamlMappingNode federation &&
                Child(federation, "Projects") is YamlSequenceNode { Children.Count: > 0 })
                return true;
        }
        return false;
    }

    /// <summary>Reads an installed YAML key with the configuration provider's case-insensitive semantics.</summary>
    private static YamlNode? Child(YamlMappingNode parent, string key) =>
        parent.Children.FirstOrDefault(pair => string.Equals((pair.Key as YamlScalarNode)?.Value,
            key, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>Binds all local maintenance requests to the exact staged executable.</summary>
    private sealed record DeploymentRequest(string ArtifactSha256, ProjectRequest[] Projects);

    /// <summary>Associates a typed maintenance request with its local registered workspace address.</summary>
    private sealed record ProjectRequest(string WorkspacePath, MaintenanceRequest Request);

    /// <summary>Mirrors the typed maintenance request at the operator-authenticated service boundary.</summary>
    private sealed record MaintenanceRequest(Guid ProjectId, Guid RequestId, Guid MaintenanceEpoch, string Operation,
        string TargetBinaryVersion, string TargetSchemaVersion, string? ExpandHead, string InventoryFingerprint,
        string TargetBinarySha256);
}