using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>
/// Verifies the local-execution and authorization contract independently of host and database adapters.
/// </summary>
/// <remarks>
/// 2026-12-06: TASK-FEDPH2-001 and TASK-FEDPH2-005, FR-MCP-174, FR-MCP-176, FR-MCP-185,
/// TR-MCP-FEDERATION-001/003/012, TEST-MCP-222/224/233. The contract runs the same cases against
/// the test-owned script and the native host adapter.
/// </remarks>
internal static class FederationLocalExecutionContract
{
    internal static readonly Guid Atlas = Guid.Parse("ca71e1c2-a74e-4988-a0c7-a14e61d9de25");
    internal static readonly Guid SecretProject = Guid.Parse("491206ac-3afa-40bb-bb9d-b70941eac850");
    internal const string WindowsPath = "F:/GitHub/McpServer";
    internal const string LinuxPath = "/home/sharpninja/github/McpServer";
    internal const string TodoId = "T1";
    internal const string AuthorizedOwner = "atlas-owner";
    internal const string ForeignUser = "different-owner";
    internal const string InitialHead = "C0";

    /// <summary>Applies a local edit with the hub unavailable and independently observes the saved row, transport and refs.</summary>
    internal static async Task AssertLocalEditAsync(ILocalExecutionProbe probe, string node, bool restart)
    {
        var request = new LocalEdit(node, Atlas, "main", AuthorizedOwner, TodoId, "local");
        Assert.Equal("old", await probe.ReadTitleAsync(request));
        Assert.Equal(200, await probe.EditAsync(request));

        Assert.Equal("local", await probe.ReadTitleAsync(request));
        if (restart)
        {
            await probe.RestartAsync(node);
            Assert.Equal("local", await probe.ReadTitleAsync(request));
        }

        await AssertNoPublicationAsync(probe, node);
    }

    /// <summary>Resolves the same immutable project using each host's own registered path.</summary>
    internal static async Task AssertEnrollmentAsync(ILocalExecutionProbe probe)
    {
        var windows = await probe.FindEnrollmentAsync("LG", WindowsPath);
        var linux = await probe.FindEnrollmentAsync("LA", LinuxPath);
        Assert.Equal(new ProjectEnrollment(Atlas, "LG", WindowsPath, "dolt"), windows);
        Assert.Equal(new ProjectEnrollment(Atlas, "LA", LinuxPath, "dolt"), linux);
        Assert.Null(await probe.FindEnrollmentAsync("LG", LinuxPath));
        Assert.Null(await probe.FindEnrollmentAsync("LA", WindowsPath));
    }

    /// <summary>Checks the owner and an unauthorized actor through the same offline local request path.</summary>
    internal static async Task AssertOfflineAuthorizationAsync(ILocalExecutionProbe probe)
    {
        var denied = new LocalEdit("LG", Atlas, "main", ForeignUser, TodoId, "forbidden");
        var authorized = denied with { Actor = AuthorizedOwner, Title = "local" };

        Assert.Equal(403, await probe.EditAsync(denied));
        Assert.Equal("old", await probe.ReadTitleAsync(authorized));
        Assert.Equal(200, await probe.EditAsync(authorized));
        Assert.Equal("local", await probe.ReadTitleAsync(authorized));
        await AssertNoPublicationAsync(probe, authorized.Node);
    }

    /// <summary>Checks status mapping and object transfer observations for a token scoped to another project.</summary>
    internal static async Task AssertForeignCloneDeniedAsync(IFederationLocalAuthorizationProbe probe)
    {
        AssertForeignCloneDenied(await probe.FetchProjectAsync(Atlas, SecretProject));
    }

    /// <summary>Applies the same denial and zero-transfer oracle to the measured real wire receipt.</summary>
    internal static void AssertForeignCloneDenied(CloneObservation observation) =>
        Assert.Equal(new CloneObservation("unauthorized_project", 403, "PermissionDenied", 0), observation);

    /// <summary>Preserves the pre-existing forwarding behavior for a separately configured legacy instance.</summary>
    internal static async Task AssertExplicitDirectProxyAsync(ILocalExecutionProbe probe)
    {
        var request = new LocalEdit("LEGACY", Atlas, "main", AuthorizedOwner, TodoId, "legacy");
        Assert.Equal(200, await probe.EditAsync(request));
        Assert.Equal(new LocalExecutionObservation(InitialHead, InitialHead, 1, 0),
            await probe.ObserveAsync("LEGACY"));
    }

    /// <summary>Checks that local persistence did not change refs, contact the hub, or enqueue publication.</summary>
    private static async Task AssertNoPublicationAsync(ILocalExecutionProbe probe, string node)
    {
        Assert.Equal(new LocalExecutionObservation(InitialHead, InitialHead, 0, 0), await probe.ObserveAsync(node));
    }
}

/// <summary>Readbacks used by the scripted tests and native application binding.</summary>
internal interface ILocalExecutionProbe
{
    /// <summary>Resolves a host-local enrollment by exact registered path.</summary>
    Task<ProjectEnrollment?> FindEnrollmentAsync(string node, string path);

    /// <summary>Submits an ordinary local edit through the host's request boundary.</summary>
    Task<int> EditAsync(LocalEdit request);

    /// <summary>Independently reads a TODO title through the authorized query path.</summary>
    Task<string> ReadTitleAsync(LocalEdit request);

    /// <summary>Reopens the app and project store without reconnecting the hub.</summary>
    Task RestartAsync(string node);

    /// <summary>Reads authoritative local and remote refs and counts observed external requests and publication intent.</summary>
    Task<LocalExecutionObservation> ObserveAsync(string node);

}

/// <summary>Binds the project authorization proof to the same local routing observations.</summary>
/// <remarks>2026-12-06: FR-MCP-185 ac-ForeignProjectCloneDenied; TEST-MCP-233.</remarks>
internal interface IFederationLocalAuthorizationProbe : ILocalExecutionProbe
{
    /// <summary>Requests the target's objects using the read scope for the first project.</summary>
    Task<CloneObservation> FetchProjectAsync(Guid scopedProject, Guid targetProject);
}

/// <summary>Stable logical project routing bound to a host's own provider configuration.</summary>
internal sealed record ProjectEnrollment(Guid Project, string Node, string NormalizedPath, string Provider);

/// <summary>A normal local TODO edit with explicit project, branch, and authenticated actor.</summary>
internal sealed record LocalEdit(string Node, Guid Project, string Branch, string Actor, string Id, string Title);

/// <summary>Local and remote head readbacks with independently recorded delivery counts.</summary>
internal sealed record LocalExecutionObservation(string LocalHead, string RemoteHead, int HubRequests, int PublicationIntents);

/// <summary>Clone denial mapping and recorded count of objects exposed to the request.</summary>
internal sealed record CloneObservation(string Code, int HttpStatus, string GrpcStatus, int Objects);
