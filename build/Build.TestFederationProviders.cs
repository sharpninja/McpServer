using System.Text.Json;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.Tools.DotNet;
using Nuke.Common.Tooling;
using Serilog;
using static Nuke.Common.Tools.DotNet.DotNetTasks;

/// <summary>The maintained Phase 1 provider fixture and federation assertion target.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
partial class Build
{
    /// <summary>The complete roster of required providers for the dedicated integration target.</summary>
    [Parameter("TestFederationProviders: sqlite,postgresql,sqlserver,dolt", Name = "providers")]
    readonly string? FederationProviders = null;

    /// <summary>Preflights real SQL fixtures, discovers the exact supported cases and verifies the resulting TRX.</summary>
    public Target TestFederationProviders => _ => _
        .Description("Test the maintained federation contracts against pinned SQLite, PostgreSQL, SQL Server and Dolt fixtures")
        .Executes(() =>
        {
            var runId = TestGroupExecution.RequireRunId(TestRunId);
            FederationProviderLaneSelection.RequireProviders(FederationProviders);
            using var fixtures = FederationProviderFixtures.Start();
            var project = Solution.GetAllProjects("*").Single(candidate =>
                candidate.Name == FederationProviderLaneSelection.Project);
            const string lane = "federation-providers";
            var directory = SessionLifeUnitGateReports.LaneProjectDirectory(RootDirectory, runId, lane, project.Name);
            Directory.CreateDirectory(directory);
            var report = Path.Combine(directory, "fixtures.json");
            var serializer = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(report, JsonSerializer.Serialize(new
            {
                Host = Environment.MachineName,
                RunId = runId,
                Timestamp = DateTimeOffset.Now,
                Fixtures = fixtures.Evidence,
            }, serializer));

            var migrationFilter = new IntegrationLaneFilter().Compose(IntegrationLaneFilter.CurrentHost());
            const string filter = "Category=" + FederationProviderLaneSelection.Category;
            var discovery = new DotNetListTestDiscoverySource(Configuration.ToString(), _ => true);
            var path = project.Path.ToString();
            var cases = FederationProviderLaneSelection.CheckDiscovery(
                discovery.Discover(path, null),
                discovery.Discover(path, filter),
                discovery.Discover(path, UnitTestFilter.Filter),
                discovery.Discover(path, migrationFilter));
            SessionLifeUnitGateReports.WriteInventory(RootDirectory, runId, lane,
                [(project.Name, SessionLifeUnitGateReports.RelativePath(RootDirectory, project.Path))]);
            File.WriteAllText(Path.Combine(directory, "cases.json"), JsonSerializer.Serialize(cases, serializer));

            var environment = fixtures.CreateTestProcessEnvironment();
            // 2026-12-05: FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
            // Keep fresh live publication witnesses alongside this run's canonical TRX.
            environment["QBRAIN_FEDERATION_PUBLICATION_RESULTS"] = Path.Combine(directory, "publication");
            var trxName = project.Name + ".trx";
            Log.Information("Federation provider lane running {Count} cases in {Project}, filter {Filter}, fixture evidence {Report}",
                cases.Length, project.Name, filter, report);
            DotNetTest(settings => settings
                .SetProjectFile((AbsolutePath)path)
                .SetConfiguration(Configuration)
                .SetNoBuild(true)
                .SetNoRestore(true)
                .SetFilter(filter)
                .SetVerbosity(DotNetVerbosity.minimal)
                .SetResultsDirectory(directory)
                .SetLoggers($"trx;LogFileName={trxName}")
                .SetProcessEnvironmentVariables(environment));
            SessionLifeUnitGateReports.EnsureCanonicalTrx(directory, trxName);
            FederationProviderLaneSelection.CheckResults(cases, File.ReadAllText(Path.Combine(directory, trxName)));
        });
}
