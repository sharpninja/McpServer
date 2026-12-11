using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Runs the mock-proven nonempty clone case against the real local filesystem boundary.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-001, FR-MCP-176 ac-CloneRefusesNonemptyTarget,
/// TR-MCP-FEDERATION-003, TEST-MCP-224. The before and after observations independently read the same owned files.</remarks>
[Trait("Category", "Integration")]
public sealed class FederationInitialCloneBindingTests
{
    /// <summary>Verifies the live clone boundary refuses the original files before initializing native transport.</summary>
    [Fact]
    public async Task NonemptyTargetRefusesWithoutReplacingFiles()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("mcp-federation-clone-");
        try
        {
            var target = root.CreateSubdirectory("target");
            await File.WriteAllTextAsync(Path.Combine(target.FullName, "todos"), "X", cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(target.FullName, "hold-note"), "retain", cancellationToken);
            await using var services = new ServiceCollection().BuildServiceProvider();
            var gateRoot = Path.Combine(root.FullName, "gates");
            var gates = new FederationBranchEditLeaseStore(
                services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, gateRoot);
            var service = new FederationInitialCloneService(gates);
            var route = new FederationProjectRoute(Atlas, "node-a", "owner-a", target.FullName,
                "schema1", "feature/search", "Server=127.0.0.1;Database=clone_local;User ID=fixture");
            var remote = new FederationNativeCloneRemote(new Uri("https://localhost:48101/projects/atlas"),
                Path.Combine(root.FullName, "absent-dolt"), "", Path.Combine(root.FullName, "absent-policy"));

            await AssertScenarioAsync(EnrollmentScenario.NonemptyClone,
                new CloneProbe(service, route, remote, cancellationToken));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Uses the product clone service and reads the fixture's real filesystem state.</summary>
    private sealed class CloneProbe(FederationInitialCloneService service, FederationProjectRoute route,
        FederationNativeCloneRemote remote, CancellationToken cancellationToken) : IEnrollmentProbe
    {
        /// <inheritdoc />
        public async Task<EnrollmentResponse> CloneAsync(Guid project)
        {
            Assert.Equal(route.ProjectId, project);
            var rejection = await Assert.ThrowsAsync<FederationHistoryException>(
                () => service.CloneAsync(route, remote,
                    _ => throw new InvalidOperationException("An occupied target must be refused before credential access."),
                    cancellationToken));
            return new(rejection.Code == "target_not_empty" ? 409 : 503, rejection.Code, null, 0, []);
        }

        /// <inheritdoc />
        public async Task<EnrollmentState> ReadAsync()
        {
            var manifest = new List<string>();
            foreach (var path in Directory.EnumerateFileSystemEntries(route.LocalPath))
            {
                var name = Path.GetFileName(path);
                if (name == "todos")
                {
                    var todo = await File.ReadAllTextAsync(path, cancellationToken);
                    manifest.Add("Todo:" + todo);
                }
                else
                {
                    if (name == "hold-note")
                        Assert.Equal("retain", await File.ReadAllTextAsync(path, cancellationToken));

                    manifest.Add("file:" + name);
                }
            }

            manifest.Sort(StringComparer.Ordinal);
            return new(manifest, "C0", [], [], 0);
        }

        /// <inheritdoc />
        public Task<EnrollmentResponse> EnrollAsync(EnrollmentRequest request) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<EnrollmentResponse> FetchAsync(Guid project, bool native) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task RevokeNodeAsync(string node) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<EnrollmentResponse> PublishAsync(Guid project, string branch, string expectedHead, string candidate) =>
            throw new NotSupportedException();
    }
}
