using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace NukeBuild.IntegrationTests;

/// <summary>Exercises the Nuke replacement preflight over the actual HTTP request and staging-file boundary.</summary>
/// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade; TR-MCP-FEDERATION-013 and TEST-MCP-234.
/// The HTTP transport returns independent fixture outcomes and no live service is deployed.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationDeploymentMaintenanceTests
{
    /// <summary>Requires a dirty refusal before the replacement callback and proves the successful ordering.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreflightOwnsTheReplacementBoundary(bool dirty)
    {
        var root = Directory.CreateTempSubdirectory("mcp-maintenance-nuke-");
        try
        {
            var artifact = Path.Join(root.FullName, "service.fixture");
            File.WriteAllBytes(artifact, [1, 8, 9, 2]);
            var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(artifact)));
            var projectId = Guid.NewGuid();
            var payload = new
            {
                artifactSha256 = sha,
                projects = new[]
                {
                    new
                    {
                        workspacePath = root.FullName,
                        request = new
                        {
                            projectId, requestId = Guid.NewGuid(), maintenanceEpoch = Guid.NewGuid(),
                            operation = "binary", targetBinaryVersion = "2.0.0", targetBinarySha256 = sha,
                            targetSchemaVersion = "schema2", inventoryFingerprint = new string('a', 64)
                        }
                    }
                }
            };
            var plan = Path.Join(root.FullName, "maintenance.json");
            File.WriteAllText(plan, JsonSerializer.Serialize(payload));
            var operations = new List<string>();
            using var transport = new ScriptedMaintenanceTransport(root.FullName, projectId, dirty, operations);

            void Replace()
            {
                using var maintenance = FederationDeploymentMaintenance.Begin(root.FullName, artifact, 7147, plan, transport, "fixture-token");
                operations.Add("replace");
                maintenance.Complete();
            }

            if (dirty)
            {
                var blocked = Assert.Throws<InvalidOperationException>(Replace);
                Assert.Contains("409 maintenance_not_ready", blocked.Message);
                Assert.Equal(["discover", "preflight"], operations);
                Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(artifact))));
            }
            else
            {
                Replace();
                Assert.Equal(["discover", "preflight", "begin", "replace", "complete"], operations);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Verifies the deployment backup and stale-file cleanup retain a live maintenance fence.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and TEST-MCP-234.
    /// Uses independent disposable staged and installed roots.</remarks>
    [Fact]
    public void ActiveFenceSurvivesServiceInstallCleanup()
    {
        var root = Directory.CreateTempSubdirectory("mcp-maintenance-preserve-");
        try
        {
            var install = root.CreateSubdirectory("installed");
            var staged = root.CreateSubdirectory("stage");
            var state = install.CreateSubdirectory("federation-branch-gates");
            var active = Path.Join(state.FullName, "fixture.fence");
            var disposable = Path.Join(install.FullName, "old.fixture");
            File.WriteAllText(active, "exact-maintenance-binding");
            File.WriteAllText(disposable, "previous binary");
            Assert.Contains(state.FullName, WindowsServiceHelper.GetPreservedStatePaths(install.FullName));
            WindowsServiceHelper.RemoveStaleInstallContent(install.FullName, staged.FullName);
            Assert.False(File.Exists(disposable));
            Assert.Equal("exact-maintenance-binding", File.ReadAllText(active));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Supplies a discriminating loopback maintenance script without a service or production credential.</summary>
    private sealed class ScriptedMaintenanceTransport(string workspacePath, Guid projectId, bool dirty, List<string> operations)
        : HttpMessageHandler
    {
        /// <summary>Asserts the request's exact scope and returns the fixture's independent response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = Assert.IsType<Uri>(request.RequestUri);
            Assert.Equal("127.0.0.1", address.Host);
            if (address.AbsolutePath == "/health/federation-maintenance")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Null(request.Headers.Authorization);
                operations.Add("discover");
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(1) };
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("fixture-token", request.Headers.Authorization?.Parameter);
            Assert.Equal(workspacePath, Assert.Single(request.Headers.GetValues("X-Workspace-Path")));
            var content = Assert.IsAssignableFrom<HttpContent>(request.Content);
            var body = await content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            Assert.Equal(projectId, body.GetProperty("projectId").GetGuid());
            var operation = address.Segments[^1];
            operations.Add(operation);
            return new(dirty && operation == "preflight" ? HttpStatusCode.Conflict : HttpStatusCode.OK);
        }
    }
}