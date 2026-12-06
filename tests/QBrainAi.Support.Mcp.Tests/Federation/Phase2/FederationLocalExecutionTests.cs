using Xunit;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Proves the Phase 2 routing and owner checks against independent test scripts.</summary>
/// <remarks>
/// 2026-12-06: TASK-FEDPH2-001 and TASK-FEDPH2-005, FR-MCP-174, FR-MCP-176, FR-MCP-185;
/// TR-MCP-FEDERATION-001/003/012; TEST-MCP-222/224/233.
/// </remarks>
public sealed class FederationLocalExecutionTests
{
    /// <summary>Runs the same ordinary request on the disconnected hub and node, including restart.</summary>
    [Theory]
    [InlineData("LG", false)]
    [InlineData("LA", false)]
    [InlineData("LG", true)]
    public async Task LocalEditPersistsWithoutHubOrCommit(string node, bool restart)
    {
        var probe = new ScriptedLocalHost();
        await FederationLocalExecutionContract.AssertLocalEditAsync(probe, node, restart);
        Assert.Equal(restart ? 1 : 0, probe.Restarts);
        Assert.Equal(restart ? 3 : 2, probe.QueryCount);
    }

    /// <summary>Proves the same logical project resolves correctly under different local paths.</summary>
    [Fact]
    public Task DifferentHostPathsSameProject() =>
        FederationLocalExecutionContract.AssertEnrollmentAsync(new ScriptedLocalHost());

    /// <summary>Proves a local request still requires local authorization with the hub unavailable.</summary>
    [Fact]
    public Task OfflineLocalAuthorizationStillApplies() =>
        FederationLocalExecutionContract.AssertOfflineAuthorizationAsync(new ScriptedLocalHost());

    /// <summary>Proves wrong audit or application scope cannot be substituted for project read scope.</summary>
    [Fact]
    public Task ForeignProjectCloneDenied() =>
        FederationLocalExecutionContract.AssertForeignCloneDeniedAsync(new ScriptedLocalHost());

    /// <summary>Proves the explicit legacy option remains a functioning forwarding path.</summary>
    [Fact]
    public Task ExplicitDirectProxyRetainsForwarding() =>
        FederationLocalExecutionContract.AssertExplicitDirectProxyAsync(new ScriptedLocalHost());

    /// <summary>Each independent mutation of the node or hub readback is rejected by the contract.</summary>
    [Theory]
    [InlineData("hub request")]
    [InlineData("local commit")]
    [InlineData("remote move")]
    [InlineData("intent")]
    [InlineData("write lost")]
    [InlineData("restart lost")]
    [InlineData("refuse approved edit")]
    public Task WrongLocalObservationIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() =>
            FederationLocalExecutionContract.AssertLocalEditAsync(new ScriptedLocalHost(fault), "LG", restart: true));

    /// <summary>Wrong logical, physical, or provider scope cannot pass enrollment checks.</summary>
    [Theory]
    [InlineData("different project")]
    [InlineData("unscoped path")]
    [InlineData("wrong provider")]
    public Task WrongEnrollmentIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() =>
            FederationLocalExecutionContract.AssertEnrollmentAsync(new ScriptedLocalHost(fault)));

    /// <summary>Success and side effects under a forbidden identity are independently rejected.</summary>
    [Theory]
    [InlineData("allow other owner")]
    [InlineData("forbidden mutation")]
    public Task WrongAuthorizationIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() =>
            FederationLocalExecutionContract.AssertOfflineAuthorizationAsync(new ScriptedLocalHost(fault)));

    /// <summary>Denial must have both specified protocol codes and zero exposed data.</summary>
    [Theory]
    [InlineData("wrong clone code")]
    [InlineData("wrong http")]
    [InlineData("wrong grpc")]
    [InlineData("object leaked")]
    public Task WrongCloneDenialIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<XunitException>(() =>
            FederationLocalExecutionContract.AssertForeignCloneDeniedAsync(new ScriptedLocalHost(fault)));

    /// <summary>Legacy requests with unsupported local routing are detected by the regression assertion.</summary>
    [Fact]
    public Task LegacyRequestWithoutForwardingIsRejected() =>
        Assert.ThrowsAnyAsync<XunitException>(() =>
            FederationLocalExecutionContract.AssertExplicitDirectProxyAsync(new ScriptedLocalHost("no legacy request")));

    /// <summary>Scripted requests and independent observations for the fixed Phase 2 fixtures.</summary>
    private sealed class ScriptedLocalHost(string fault = "") : IFederationLocalAuthorizationProbe
    {
        private const string FixtureOwner = "atlas-owner";
        private static readonly Guid FixtureAtlas = Guid.Parse("ca71e1c2-a74e-4988-a0c7-a14e61d9de25");
        private static readonly Guid FixtureSecretProject = Guid.Parse("491206ac-3afa-40bb-bb9d-b70941eac850");
        private readonly Dictionary<(string Node, Guid Project, string Branch, string Id), string> titles = new()
        {
            [("LA", FixtureAtlas, "main", "T1")] = "old",
            [("LG", FixtureAtlas, "main", "T1")] = "old",
        };
        private int legacyRequests;

        internal int Restarts { get; private set; }
        internal int QueryCount { get; private set; }

        /// <inheritdoc />
        public Task<ProjectEnrollment?> FindEnrollmentAsync(string node, string path)
        {
            var expectedPath = node switch
            {
                "LG" => "F:/GitHub/McpServer",
                "LA" => "/home/sharpninja/github/McpServer",
                _ => throw new ArgumentOutOfRangeException(nameof(node)),
            };
            if (path != expectedPath && fault != "unscoped path")
                return Task.FromResult<ProjectEnrollment?>(null);

            var enrollment = new ProjectEnrollment(
                fault == "different project" && node == "LA" ? FixtureSecretProject : FixtureAtlas,
                node, expectedPath, fault == "wrong provider" ? "sqlite" : "dolt");
            return Task.FromResult<ProjectEnrollment?>(enrollment);
        }

        /// <inheritdoc />
        public Task<int> EditAsync(LocalEdit request)
        {
            var key = (request.Node, request.Project, request.Branch, request.Id);
            if (request.Node == "LEGACY")
            {
                if (fault != "no legacy request")
                    legacyRequests++;
                return Task.FromResult(200);
            }

            if (request.Actor != FixtureOwner)
            {
                if (fault == "forbidden mutation")
                    titles[key] = request.Title;
                return Task.FromResult(fault == "allow other owner" ? 200 : 403);
            }

            if (fault == "refuse approved edit")
                return Task.FromResult(403);
            if (fault != "write lost")
                titles[key] = request.Title;
            return Task.FromResult(200);
        }

        /// <inheritdoc />
        public Task<string> ReadTitleAsync(LocalEdit request)
        {
            Assert.Equal(FixtureOwner, request.Actor);
            QueryCount++;
            return Task.FromResult(titles[(request.Node, request.Project, request.Branch, request.Id)]);
        }

        /// <inheritdoc />
        public Task RestartAsync(string node)
        {
            Restarts++;
            if (fault == "restart lost")
                titles[(node, FixtureAtlas, "main", "T1")] = "old";
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<LocalExecutionObservation> ObserveAsync(string node) =>
            Task.FromResult(new LocalExecutionObservation(
                fault == "local commit" ? "LG1" : "C0",
                fault == "remote move" ? "LG1" : "C0",
                node == "LEGACY" ? legacyRequests : fault == "hub request" ? 1 : 0,
                fault == "intent" ? 1 : 0));

        /// <inheritdoc />
        public Task<CloneObservation> FetchProjectAsync(Guid scopedProject, Guid targetProject)
        {
            Assert.Equal(FixtureAtlas, scopedProject);
            Assert.Equal(FixtureSecretProject, targetProject);
            return Task.FromResult(new CloneObservation(
                fault == "wrong clone code" ? "invalid_request" : "unauthorized_project",
                fault == "wrong http" ? 400 : 403,
                fault == "wrong grpc" ? "InvalidArgument" : "PermissionDenied",
                fault == "object leaked" ? 1 : 0));
        }
    }
}
