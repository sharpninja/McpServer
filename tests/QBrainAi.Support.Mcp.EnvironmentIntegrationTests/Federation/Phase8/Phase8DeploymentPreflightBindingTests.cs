using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase8.Phase8DeploymentPreflightContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Runs the real Nuke update target against the fixture's live operator-authenticated readiness endpoint.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-234 ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch and ac-Phase8DirtyDraftRefusedBeforeBinarySwap.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8DeploymentPreflightBindingTests
{
    private const string Feature = "feature/unpublished";
    private const string MaintenanceRoute = "/qbrainai/federation/maintenance/";
    private const string Owner = "owner-b";
    private const string Enrollment = "Mcp:Federation:Projects:0:";

    /// <summary>Runs dirty, unattested and ready controls under a standard account with disposable branch data.</summary>
    [Fact]
    public async Task NukeDeploymentRefusesDirtyOrUnattestedFixtureBeforeAnyMutation()
    {
        var token = TestContext.Current.CancellationToken;
        await RequireStandardAccountAsync(token);
        var root = Directory.CreateTempSubdirectory("qbrain-phase8-nuke-preflight-");
        try
        {
            using var native = new LocalProjectDoltFixture(root.FullName);
            var project = Guid.NewGuid();
            await native.PrepareAsync(token, project, schema: FederationProjectRoute.SeedRecoverySchema);
            var feature = new MySqlConnectionStringBuilder(native.ProjectConnection);
            feature.Database += "/" + Feature;
            await RunSqlAsync(native.ProjectConnection, "CALL DOLT_BRANCH('feature/unpublished')", token);
            await RunSqlAsync(feature.ConnectionString, "UPDATE TodoItems SET Title='unpublished' WHERE Id='T1'", token);
            await RunSqlAsync(feature.ConnectionString, "CALL DOLT_COMMIT('-Am', 'private publication fixture')", token);
            await RunFixtureAsync(root, project, native.ProjectConnection, feature.ConnectionString, token);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Hosts the existing federation controller and compares independent binary, service, schema and branch observations.</summary>
    private static async Task RunFixtureAsync(DirectoryInfo root, Guid project, string main, string feature, CancellationToken token)
    {
        var timing = new ConcurrentQueue<(string Path, int Status)>();
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [HostDefaults.EnvironmentKey] = "Test",
            [HostDefaults.ContentRootKey] = root.FullName,
            ["DataFolder"] = root.FullName,
            ["Mcp:RepoRoot"] = root.FullName,
            ["Mcp:DataDirectory"] = root.FullName,
            ["Mcp:UseInMemoryDatabaseForTests"] = "false",
            ["Mcp:Database:Sqlite:ConnectionString"] = $"Data Source={Path.Join(root.FullName, "maintenance.db")};Pooling=False",
            ["Mcp:Database:Provider"] = "sqlite",
            ["Mcp:Database:Role"] = "control",
            ["Mcp:GraphRag:Enabled"] = "false",
            ["Mcp:Auth:Authority"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority,
            ["Mcp:Auth:Audience"] = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience,
            [Enrollment + "ProjectId"] = project.ToString("D"),
            [Enrollment + "LocalPath"] = root.FullName,
            [Enrollment + "NodeId"] = "node-b",
            [Enrollment + "OwnerSubjectId"] = Owner,
            [Enrollment + "SchemaVersion"] = FederationProjectRoute.SeedRecoverySchema,
            [Enrollment + "Branch"] = "main",
            [Enrollment + "Provider"] = "dolt",
            [Enrollment + "ConnectionName"] = "maintenance-fixture",
            ["ConnectionStrings:maintenance-fixture"] = main,
        };
        await using var host = new Phase3SeedPlanningServiceTests.SeedPlanningHost(settings, key,
            testServices: services => services.AddSingleton<IStartupFilter>(new RequestObservation(timing)));
        host.UseKestrel(0);
        using var http = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        http.BaseAddress = InstalledDiagnosticWrapper.GetSocketOrigin(host.Services);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            await control.Database.EnsureCreatedAsync(token);
            control.Workspaces.Add(new WorkspaceEntity
            {
                WorkspaceId = WorkspaceIdentity.GetStorageKey(root.FullName),
                WorkspacePath = root.FullName,
                Name = "Phase 8 maintenance fixture",
                IsPrimary = true,
            });
            await control.SaveChangesAsync(token);
        }

        var bearer = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Phase3SeedPlanningServiceTests.SeedPlanningHost.Authority,
            Audience = Phase3SeedPlanningServiceTests.SeedPlanningHost.Audience,
            Subject = new ClaimsIdentity([new Claim("sub", Owner), new Claim("realm_roles", "admin")]),
            Expires = DateTime.UtcNow.AddMinutes(15),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });
        var installed = root.CreateSubdirectory("installed");
        var stage = root.CreateSubdirectory("stage");
        var isolatedBuild = root.CreateSubdirectory("build-invocation");
        isolatedBuild.CreateSubdirectory(".nuke");
        var executable = OperatingSystem.IsWindows() ? "QBrainAi.Support.Mcp.exe" : "QBrainAi.Support.Mcp";
        var installedBinary = Path.Join(installed.FullName, executable);
        var stagedBinary = Path.Join(stage.FullName, executable);
        await File.WriteAllBytesAsync(installedBinary, new byte[] { 1, 8, 9, 2 }, token);
        await File.WriteAllBytesAsync(stagedBinary, new byte[] { 2, 8, 9, 2 }, token);
        var stagedHash = Hash(stagedBinary);
        var plan = Path.Join(root.FullName, "deployment-request.json");

        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string address, object? body = null)
        {
            using var request = new HttpRequestMessage(method, address);
            request.Headers.Add("X-Workspace-Path", root.FullName);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            if (body is not null)
                request.Content = JsonContent.Create(body);
            return await http.SendAsync(request, token);
        }

        using var status = await SendAsync(HttpMethod.Get, MaintenanceRoute + "status?projectId=" + project);
        status.EnsureSuccessStatusCode();
        var inventory = Assert.IsType<FederationMaintenanceInventory>(
            await status.Content.ReadFromJsonAsync<FederationMaintenanceInventory>(token));
        Assert.Contains(inventory.Branches, branch => branch.Branch == Feature);
        var readyRequest = new FederationMaintenanceRequest(project, Guid.NewGuid(), Guid.NewGuid(), "binary",
            "2.0.0", inventory.SchemaVersion, null, inventory.Fingerprint, stagedHash);
        using var attestation = await SendAsync(HttpMethod.Post, MaintenanceRoute + "attest", readyRequest);
        Assert.Equal(HttpStatusCode.OK, attestation.StatusCode);

        async Task<Contract.Snapshot> ObserveAsync()
        {
            using var health = await http.GetAsync("/health/federation-maintenance", token);
            health.EnsureSuccessStatusCode();
            Assert.Equal(1, await health.Content.ReadFromJsonAsync<int>(token));
            var schema = Assert.IsType<string>(await RunSqlAsync(feature, "SHOW CREATE TABLE TodoItems", token, column: 1));
            return new(Hash(installedBinary), Hash(stagedBinary), http.BaseAddress!.AbsoluteUri,
                schema, Assert.IsType<string>(await RunSqlAsync(main, "SELECT DOLT_HASHOF('HEAD')", token)),
                Assert.IsType<string>(await RunSqlAsync(feature, "SELECT DOLT_HASHOF('HEAD')", token)),
                Assert.IsType<string>(await RunSqlAsync(feature, "SELECT DOLT_HASHOF_DB('WORKING')", token)),
                Assert.IsType<string>(await RunSqlAsync(feature, "SELECT Title FROM TodoItems WHERE Id='T1'", token)));
        }

        foreach (var scenario in new[] { "ready", "unattested", "dirty" })
        {
            if (scenario == "dirty")
                await RunSqlAsync(feature, "UPDATE TodoItems SET Title='protected draft' WHERE Id='T1'", token);
            var candidate = scenario == "unattested" ? readyRequest with { RequestId = Guid.NewGuid() } : readyRequest;
            var requestBody = new { artifactSha256 = stagedHash, projects = new[] { new { workspacePath = root.FullName, request = candidate } } };
            await File.WriteAllTextAsync(plan, JsonSerializer.Serialize(requestBody, JsonSerializerOptions.Web), token);
            var before = await ObserveAsync();
            timing.Clear();
            var result = await RunUpdateTargetAsync(isolatedBuild.FullName, installed.FullName, stage.FullName,
                http.BaseAddress!.Port, plan, bearer, token);
            var requests = timing.ToArray();
            var preflights = requests.Where(request => request.Path == MaintenanceRoute + "preflight").ToArray();
            Assert.Single(preflights);
            var after = await ObserveAsync();
            Contract.AssertPreflight(scenario, new(scenario, result.ExitCode, preflights[0].Status,
                requests.Any(request => request.Path == MaintenanceRoute + "begin"),
                result.Output.Contains("Stopping service", StringComparison.OrdinalIgnoreCase) ||
                result.Output.Contains("Backing up config", StringComparison.OrdinalIgnoreCase), before, after));
            Assert.Contains(scenario == "ready" ? "elevat" : "409 maintenance_not_ready", result.Output,
                StringComparison.OrdinalIgnoreCase);
            TestContext.Current.TestOutputHelper?.WriteLine(
                "UpdateService {0}: exit {1}, native readiness {2}, install binary {3}, staged binary {4}, main {5}, feature {6}, work {7}",
                scenario, result.ExitCode, preflights[0].Status, after.BinaryHash, after.StagedHash, after.MainHead,
                after.FeatureHead, after.FeatureRoot);
        }
    }

    /// <summary>Invokes the real built target from a separate Nuke run directory to isolate its log and state.</summary>
    private static async Task<(int ExitCode, string Output)> RunUpdateTargetAsync(string execution, string installed,
        string staged, int port, string plan, string bearer, CancellationToken token)
    {
        var metadata = typeof(Phase8DeploymentPreflightBindingTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        var repository = Assert.Single(metadata, item => item.Key == "McpRepositoryRoot").Value!;
        var builtTarget = Path.Join(repository, "build", "bin", "Debug", "_build.dll");
        Assert.True(File.Exists(builtTarget), "The running Nuke test lane must have built the update target.");
        var process = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = execution, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { builtTarget, "UpdateService", "--skip-build", "--publish-source", staged,
                     "--install-path", installed, "--service-name", "QBrainAiPhase8Disposable", "--port",
                     port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--federation-maintenance-request-file", plan })
        {
            process.ArgumentList.Add(argument);
        }
        process.Environment["QBRAIN_FEDERATION_MAINTENANCE_JWT"] = bearer;
        using var child = Assert.IsType<Process>(Process.Start(process));
        var stdout = child.StandardOutput.ReadToEndAsync(token);
        var stderr = child.StandardError.ReadToEndAsync(token);
        try
        {
            await child.WaitForExitAsync(token);
        }
        finally
        {
            if (!child.HasExited)
                child.Kill(entireProcessTree: true);
        }
        var output = (await stdout + await stderr).Replace(bearer, "[redacted]", StringComparison.Ordinal);
        TestContext.Current.TestOutputHelper?.WriteLine(output);
        return (child.ExitCode, output);
    }

    /// <summary>Ensures the ready control reaches an elevation check on an ordinary account.</summary>
    private static async Task RequireStandardAccountAsync(CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            Assert.False(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
            return;
        }

        var start = new ProcessStartInfo("id") { UseShellExecute = false, RedirectStandardOutput = true };
        start.ArgumentList.Add("-u");
        using var child = Assert.IsType<Process>(Process.Start(start));
        var uid = await child.StandardOutput.ReadToEndAsync(token);
        await child.WaitForExitAsync(token);
        Assert.Equal(0, child.ExitCode);
        Assert.NotEqual("0", uid.Trim());
    }

    /// <summary>Reads exact tested artifact bytes independent of the staged package and readiness implementation.</summary>
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>Runs known SQL only against a fixture-owned project or ref.</summary>
    private static async Task<object?> RunSqlAsync(string connectionString, string sql, CancellationToken token, int column = 0)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new MySqlCommand(sql, connection);
        if (column == 0)
            return await command.ExecuteScalarAsync(token);

        await using var reader = await command.ExecuteReaderAsync(token);
        Assert.True(await reader.ReadAsync(token));
        return reader.GetValue(column);
    }

    /// <summary>Records actual maintenance endpoint result codes without retaining headers, bodies or credentials.</summary>
    private sealed class RequestObservation(ConcurrentQueue<(string Path, int Status)> receipts) : IStartupFilter
    {
        /// <inheritdoc />
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(nextRequest => async context =>
                {
                    await nextRequest(context);
                    var path = context.Request.Path.Value;
                    if (path?.StartsWith(MaintenanceRoute, StringComparison.Ordinal) == true)
                        receipts.Enqueue((path, context.Response.StatusCode));
                });
                next(app);
            };
    }
}
