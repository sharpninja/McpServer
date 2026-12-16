using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Verifies the shared seed planning service against the real legacy schema and project model.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected and ac-ThreeSourceProviderRoundTrip;
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. Exercises the complete deployed SQLite migration chain.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase3SeedPlanningServiceTests
{
    /// <summary>Plans a modeled frozen source without opening the future Dolt target or changing the preserved file.</summary>
    [Fact]
    public async Task PlansMigratedSqliteWithInstalledLegacyAndProjectModels()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("qbrain-phase3-service-");
        try
        {
            var path = Path.Combine(directory.FullName, "legacy #snapshot.sqlite");
            var connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;
            var options = McpDatabaseProviderFactory.CreateOptions("sqlite", connectionString);
            var contextOptions = new DbContextOptionsBuilder<McpDbContext>();
            McpDatabaseProviderFactory.Configure(contextOptions, options);
            const string workspace = "F:/Fixture/Atlas";
            var workspaceId = WorkspaceIdentity.GetStorageKey(workspace);
            var installed = await CreateSourceAsync(contextOptions.Options, workspace, "TODO-7", "Reviewed legacy fixture",
                cancellationToken);
            var before = await ReadFingerprintAsync(path, cancellationToken);
            var projectId = Guid.Parse("be523c80-5c55-4543-8a2b-de38db0150cb");
            var route = new FederationProjectRoute(projectId, "LG", "fixture-owner", workspace, "phase2", "main",
                "Server=127.0.0.1;Port=1;Database=fixture;User ID=fixture;Connection Timeout=1");
            var input = new FederationMigrationPlanInput(
                Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d"), projectId, workspaceId, McpDatabaseProviderKind.Sqlite,
                "", "phase2", before, "fixture-v1", [], [], ImmutableDictionary<string, FederationMigrationPolicy>.Empty,
                ImmutableDictionary<string, FederationMigrationPolicy>.Empty, [], [])
            {
                SourceOriginNodeId = "LG",
                IsPortableMemoryValue = static (_, _) => true,
            };

            var first = await FederationSeedPlanningService.PlanAsync(options, route, input, [], cancellationToken);
            var second = await FederationSeedPlanningService.PlanAsync(options, route, input, [], cancellationToken);
            Assert.Equal(first.ManifestHash, second.ManifestHash);
            Assert.Equal(installed, first.SourceSchema);
            Assert.Equal(before, first.SourceFingerprint);
            Assert.Equal("LG", first.SourceOriginNodeId);
            Assert.Equal(24, first.Tables.Count(table => table.Policy.Disposition == FederationMigrationDisposition.Project));
            Assert.Equal(2, first.Tables.Count(table => table.Policy.Disposition == FederationMigrationDisposition.Audit));
            Assert.DoesNotContain(first.Tables, table => table.Table.Name == "HostileReviewArtifactLinks");
            var sqliteLock = Assert.Single(first.Tables, table => table.Table.Name == "__EFMigrationsLock");
            Assert.Equal(FederationMigrationDisposition.Operational, sqliteLock.Policy.Disposition);
            Assert.Equal(0L, sqliteLock.Table.Rows);
            var workspaceTable = Assert.Single(first.Tables, table => table.Table.Name == "Workspaces");
            Assert.Equal(0L, workspaceTable.Table.ProjectRows);
            Assert.Equal(before, await ReadFingerprintAsync(path, cancellationToken));
            var reviewed = input with { Aliases = [new("LG", "EXEC-TODO", "TODO-7", "EXEC-TODO-LG-007", "fixture-review")] };
            var approved = await FederationSeedPlanningService.PlanAsync(options, route, reviewed, [], cancellationToken);
            var count = await FederationSeedPlanningService.WithVerifiedProjectAsync(options, route, reviewed, [],
                approved.ManifestHash, ReadMappedProjectAsync, cancellationToken);
            Assert.Equal(2, count);

            await AssertLocalCommandAsync(directory.FullName, connectionString, path, input, route, cancellationToken);

            var missingWorkspace = input with { SourceWorkspaceId = "missing-workspace" };
            var rejection = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationSeedPlanningService.PlanAsync(options, route, missingWorkspace, [], cancellationToken));
            Assert.Equal("The registered workspace is missing or ambiguous in the frozen source.", rejection.Message);

            var wrongProject = input with { ProjectId = Guid.Parse("95e0572d-cf88-407a-b286-b5c73378cf4d") };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                FederationSeedPlanningService.PlanAsync(options, route, wrongProject, [], cancellationToken));

            await using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(cancellationToken);
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO "__EFMigrationsLock" ("Id", "Timestamp") VALUES (1, '2026-12-08 09:00:00')
                    """;
                Assert.Equal(1, await command.ExecuteNonQueryAsync(cancellationToken));
            }

            var locked = await ReadFingerprintAsync(path, cancellationToken);
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() => FederationSeedPlanningService.PlanAsync(
                options, route, input with { SourceFingerprint = locked }, [], cancellationToken));
            Assert.Equal("Frozen source has an active writer in '__EFMigrationsLock'.", busy.Message);
            Assert.Equal(locked, await ReadFingerprintAsync(path, cancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Checks mapped project ownership, parent order, legacy links and retained historical text.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; FR-MCP-187 ac-ThreeSourceProviderRoundTrip;
    /// TR-MCP-FEDERATION-009/014; TEST-MCP-230/235.</remarks>
    private static async Task<int> ReadMappedProjectAsync(FederationMigrationManifest manifest,
        FederationSeedProjectReader reader, CancellationToken cancellationToken)
    {
        var labels = reader.Tables.Select(table => table.Target.Name).ToList();
        Assert.Equal(24, labels.Count);
        Assert.True(labels.IndexOf("TodoItems") < labels.IndexOf("TodoItemListItems"));
        Assert.True(labels.IndexOf("Memories") < labels.IndexOf("MemoryVersions"));
        var count = 0;
        foreach (var table in reader.Tables)
        {
            await foreach (var page in reader.ReadBatchesAsync(table, 1, cancellationToken))
            {
                var cells = page.Projection.Columns.Zip(Assert.Single(page.Rows))
                    .ToDictionary(pair => pair.First.Name, pair => pair.Second, StringComparer.Ordinal);
                Assert.Equal(manifest.ProjectId.ToString("D"), cells["WorkspaceId"]);
                if (page.Table == "TodoItems")
                    Assert.Equal("EXEC-TODO-LG-007", cells["Id"]);
                else
                {
                    Assert.Equal("TodoItemListItems", page.Table);
                    Assert.Equal("EXEC-TODO-LG-007", cells["TodoId"]);
                    Assert.Equal("Preserve the approved scope for TODO-7", cells["Value"]);
                }

                count++;
            }
        }

        return count;
    }

    /// <summary>Creates fixture data through the provider-owned migrations and original EF model.</summary>
    internal static async Task<string> CreateSourceAsync(
        DbContextOptions<McpDbContext> options, string workspace, string todoId, string title, CancellationToken cancellationToken)
    {
        var workspaceId = WorkspaceIdentity.GetStorageKey(workspace);
        await using var db = new McpDbContext(options);
        await db.Database.MigrateAsync(cancellationToken);
        var installed = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Last();
        db.Workspaces.Add(new WorkspaceEntity { WorkspaceId = workspaceId, WorkspacePath = workspace, Name = "Atlas" });
        await db.SaveChangesAsync(cancellationToken);
        db.TodoItems.Add(new TodoItemEntity
        {
            WorkspaceId = workspaceId, Id = todoId, Title = title, Section = "fixture", Priority = "medium",
        });
        await db.SaveChangesAsync(cancellationToken);
        db.TodoItemListItems.Add(new TodoItemListItemEntity
        {
            WorkspaceId = workspaceId, TodoId = todoId, ListType = "Description", Value = "Preserve the approved scope for TODO-7",
        });
        await db.SaveChangesAsync(cancellationToken);
        return installed;
    }

    private static async Task AssertLocalCommandAsync(
        string directory, string sourceConnection, string snapshot, FederationMigrationPlanInput input, FederationProjectRoute route,
        CancellationToken cancellationToken)
    {
        const string enrollment = "Mcp:Federation:Projects:0:";
        const string source = "Mcp:Federation:Migration:Sources:legacy:";
        const string peer = "Mcp:Federation:Migration:Sources:peer:";
        const string peerWorkspace = "/home/fixture/atlas";
        var peerPath = Path.Combine(directory, "peer.sqlite");
        var peerConnection = new SqliteConnectionStringBuilder { DataSource = peerPath, Pooling = false }.ConnectionString;
        var peerContext = new DbContextOptionsBuilder<McpDbContext>();
        McpDatabaseProviderFactory.Configure(peerContext, McpDatabaseProviderFactory.CreateOptions("sqlite", peerConnection));
        await CreateSourceAsync(peerContext.Options, peerWorkspace, "TODO-91", " reviewed LEGACY fixture ", cancellationToken);
        var peerHash = await ReadFingerprintAsync(peerPath, cancellationToken);
        const string fixtureDolt = "Server=127.0.0.1;Port=1;Database=fixture;User ID=fixture;Connection Timeout=1";
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [$"{enrollment}ProjectId"] = route.ProjectId.ToString("D"),
            [$"{enrollment}LocalPath"] = route.LocalPath,
            [$"{enrollment}NodeId"] = route.NodeId,
            [$"{enrollment}OwnerSubjectId"] = route.OwnerSubjectId,
            [$"{enrollment}SchemaVersion"] = route.SchemaVersion,
            [$"{enrollment}Branch"] = route.Branch,
            [$"{enrollment}Provider"] = "dolt",
            [$"{enrollment}ConnectionName"] = "target-fixture",
            ["ConnectionStrings:target-fixture"] = fixtureDolt,
            ["ConnectionStrings:source-fixture"] = sourceConnection,
            ["ConnectionStrings:peer-fixture"] = peerConnection,
            [$"{source}ProjectId"] = route.ProjectId.ToString("D"),
            [$"{source}WorkspaceId"] = input.SourceWorkspaceId,
            [$"{source}OriginNodeId"] = route.NodeId,
            [$"{source}Provider"] = "sqlite",
            [$"{source}ConnectionName"] = "source-fixture",
            [$"{source}BackupPath"] = snapshot,
            [$"{source}BackupFingerprint"] = input.SourceFingerprint,
            [$"{source}TransformationRevision"] = input.TransformationRevision,
            [$"{source}WriterInventory:0"] = "McpDbContext.SaveChanges",
            [$"{source}WriterPolicies:0:Writer"] = "McpDbContext.SaveChanges",
            [$"{source}WriterPolicies:0:Disposition"] = "Operational",
            [$"{source}WriterPolicies:0:Reason"] = "Original writer remains on the retained source",
            [$"{source}PeerSources:0"] = "peer",
            [$"{peer}ProjectId"] = route.ProjectId.ToString("D"),
            [$"{peer}WorkspaceId"] = WorkspaceIdentity.GetStorageKey(peerWorkspace),
            [$"{peer}OriginNodeId"] = "LB",
            [$"{peer}Provider"] = "sqlite",
            [$"{peer}ConnectionName"] = "peer-fixture",
            [$"{peer}BackupPath"] = peerPath,
            [$"{peer}BackupFingerprint"] = peerHash,
            [$"{peer}TransformationRevision"] = input.TransformationRevision,
            [$"{peer}WriterInventory:0"] = "McpDbContext.SaveChanges",
            [$"{peer}WriterPolicies:0:Writer"] = "McpDbContext.SaveChanges",
            [$"{peer}WriterPolicies:0:Disposition"] = "Operational",
            [$"{peer}WriterPolicies:0:Reason"] = "Original writer remains on the retained source",
        };
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var request = new FederationMigrationPlanRequest(input.MigrationId, route.ProjectId, "legacy");
        var expected = await FederationMigrationAdministration.PlanAsync(request, route, configuration, cancellationToken);
        var result = await RunMigrationCommandAsync(directory, settings,
            ["plan", "--project-id", route.ProjectId.ToString("D"), "--workspace", route.LocalPath, "--source", "legacy",
                "--migration-id", input.MigrationId.ToString("D")], cancellationToken);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Empty(result.Error);
        var json = result.Output;
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected.ManifestHash, document.RootElement.GetProperty("manifestHash").GetString());
        Assert.Equal(input.SourceFingerprint, document.RootElement.GetProperty("sourceBackupFingerprint").GetString());
        Assert.DoesNotContain(sourceConnection, json, StringComparison.Ordinal);
        Assert.DoesNotContain(fixtureDolt, json, StringComparison.Ordinal);
        Assert.DoesNotContain(peerConnection, json, StringComparison.Ordinal);
        var candidate = Assert.Single(document.RootElement.GetProperty("duplicates").EnumerateArray());
        Assert.Equal("TODO-91", candidate.GetProperty("firstId").GetString());
        Assert.Equal("TODO-7", candidate.GetProperty("secondId").GetString());
        var observedPeer = Assert.Single(document.RootElement.GetProperty("peerSnapshots").EnumerateArray());
        Assert.Equal("LB", observedPeer.GetProperty("originNodeId").GetString());
        Assert.Equal(peerHash, observedPeer.GetProperty("backupFingerprint").GetString());
        Assert.Empty(document.RootElement.GetProperty("aliases").EnumerateArray());
        Assert.Equal(input.SourceFingerprint, await ReadFingerprintAsync(snapshot, cancellationToken));
        Assert.Equal(peerHash, await ReadFingerprintAsync(peerPath, cancellationToken));
        await AssertHostedPlanAsync(directory, settings, route, request, expected.ManifestHash, cancellationToken);
        Assert.Equal(input.SourceFingerprint, await ReadFingerprintAsync(snapshot, cancellationToken));
        Assert.Equal(peerHash, await ReadFingerprintAsync(peerPath, cancellationToken));
    }

    /// <summary>Runs the actual maintenance entry point with fixture-only trusted registrations.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ResumeAfterBatchCommit and ac-SeedPhaseRejectsJoin;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<(int ExitCode, string Output, string Error)> RunMigrationCommandAsync(
        string directory, Dictionary<string, string?> settings, string[] arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("Mcp__", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("QBrainAi__", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);

        foreach (var (key, value) in settings)
            start.Environment[key.Replace(":", "__", StringComparison.Ordinal)] = value;

        foreach (var argument in new[] { typeof(FederationMigrationPlanRequest).Assembly.Location, "database", "migrate" }.Concat(arguments))
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the migration command.");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await stdout, await stderr);
    }

    /// <summary>Exercises the actual administration route and JWT authorization against the same frozen sources.</summary>
    internal static async Task AssertHostedPlanAsync(
        string directory, Dictionary<string, string?> settings, FederationProjectRoute route,
        FederationMigrationPlanRequest request, string expectedHash, CancellationToken cancellationToken,
        Func<Func<string, object, string, string, Task<HttpResponseMessage>>, Task>? exerciseOperations = null)
    {
        settings[HostDefaults.EnvironmentKey] = "Test";
        settings[HostDefaults.ContentRootKey] = directory;
        settings["DataFolder"] = directory;
        settings["Mcp:RepoRoot"] = directory;
        settings["Mcp:DataDirectory"] = directory;
        // 2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.
        settings["Mcp:UseInMemoryDatabaseForTests"] = (exerciseOperations is null).ToString();
        settings["Mcp:Database:Sqlite:ConnectionString"] = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "admin-control.sqlite"), Pooling = false,
        }.ConnectionString;
        settings["Mcp:Database:Provider"] = "sqlite";
        settings["Mcp:Database:Role"] = "control";
        settings["Mcp:GraphRag:Enabled"] = "false";
        settings["Mcp:Auth:Authority"] = SeedPlanningHost.Authority;
        settings["Mcp:Auth:Audience"] = SeedPlanningHost.Audience;
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        await using var host = new SeedPlanningHost(settings, key);
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            await control.Database.EnsureCreatedAsync(cancellationToken);
            control.Workspaces.Add(new WorkspaceEntity
            {
                WorkspaceId = WorkspaceIdentity.GetStorageKey(route.LocalPath), WorkspacePath = route.LocalPath,
                Name = "Fixture", IsPrimary = true,
            });
            await control.SaveChangesAsync(cancellationToken);
        }

        Task<HttpResponseMessage> SendAsync(FederationMigrationPlanRequest plan, string subject, string role) =>
            SendOperationAsync("plan", plan, subject, role);

        async Task<HttpResponseMessage> SendOperationAsync(string operation, object body, string subject, string role)
        {
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = SeedPlanningHost.Authority, Audience = SeedPlanningHost.Audience,
                Subject = new ClaimsIdentity([new Claim("sub", subject), new Claim("realm_roles", role)]),
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            });
            var isQuery = operation.StartsWith("status?", StringComparison.Ordinal);
            using var message = new HttpRequestMessage(isQuery ? HttpMethod.Get : HttpMethod.Post, "/mcpserver/federation/migration/" + operation);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            message.Headers.Add("X-Workspace-Path", route.LocalPath);
            if (!isQuery)
                message.Content = JsonContent.Create(body);
            return await client.SendAsync(message, cancellationToken);
        }

        using var successful = await SendAsync(request, route.OwnerSubjectId, "admin");
        var body = await successful.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(successful.IsSuccessStatusCode, body);
        using var manifest = JsonDocument.Parse(body);
        Assert.Equal(expectedHash, manifest.RootElement.GetProperty("manifestHash").GetString());

        using var nonAdmin = await SendAsync(request, route.OwnerSubjectId, "member");
        Assert.Equal(HttpStatusCode.Forbidden, nonAdmin.StatusCode);
        using var otherOwner = await SendAsync(request, "another-owner", "admin");
        Assert.Equal(HttpStatusCode.Forbidden, otherOwner.StatusCode);
        using var join = await SendAsync(request with { Mode = "join" }, route.OwnerSubjectId, "admin");
        Assert.Equal(HttpStatusCode.NotImplemented, join.StatusCode);
        Assert.Contains("unsupported_capability", await join.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
        if (exerciseOperations is not null)
            await exerciseOperations(SendOperationAsync);
    }

    /// <summary>Starts normal HTTP routing with local fixture JWT discovery and an isolated control database.</summary>
    /// <remarks>2026-12-15: FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade. Reuse for hosted maintenance JWT validation.
    /// </remarks>
    internal sealed class SeedPlanningHost(Dictionary<string, string?> settings, SymmetricSecurityKey key)
        : WebApplicationFactory<McpApiEntryPoint>
    {
        internal const string Authority = "https://fixture-identity.invalid";
        internal const string Audience = "mcp-server-api";

        /// <inheritdoc />
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(settings));
            return base.CreateHost(builder);
        }

        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureTestServices(services =>
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    var configuration = new OpenIdConnectConfiguration { Issuer = Authority };
                    configuration.SigningKeys.Add(key);
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                }));
        }
    }

    private static async Task<string> ReadFingerprintAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }
}
