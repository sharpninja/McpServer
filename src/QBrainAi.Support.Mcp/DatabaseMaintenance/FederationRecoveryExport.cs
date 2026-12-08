using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Requests a fresh local recovery directory for the explicitly enrolled project.</summary>
/// <param name="ProjectId">Exact registered project identifier.</param>
/// <param name="OutputDirectory">New absolute directory on the owning server.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
public sealed record FederationRecoveryExportRequest(Guid ProjectId, string OutputDirectory);

/// <summary>Correlates the verified artifacts and retained source for one write admission boundary.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationRecoveryManifest(Guid ProjectId, string Mode, string Boundary,
    string SchemaVersion, string RetainedSourceSha256, ImmutableArray<FederationRecoveryBranchReceipt> Branches,
    FederationRecoveryArchiveReceipt? Archive, FederationRecoveryOperationalReceipt? Operational);

/// <summary>Serializes branch and operational capture and emits a manifest only after independent verification.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. The branch gates use the same admission paths as ordinary project writes.</remarks>
internal static class FederationRecoveryExport
{
    /// <summary>Captures the selected branch for TODO recovery or the entire locally owned project.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains;
    /// TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<FederationRecoveryManifest> ExportAsync(FederationProjectRoute project, string fullOutputPath,
        string retainedPath, string retainedHash, bool todosOnly, IConfiguration configuration,
        IServiceScopeFactory scopes, FederationBranchEditLeaseStore leases, string? archiveVerifierConnection,
        CancellationToken cancellationToken)
    {
        var initial = await InspectSelectedAsync(project, todosOnly, cancellationToken).ConfigureAwait(false);
        var gates = new List<FileStream>(initial.Length);
        try
        {
            foreach (var branch in initial)
                gates.Add(await leases.EnterAsync(project.ForBranch(branch.Branch).Scope, cancellationToken).ConfigureAwait(false));

            var captured = await InspectSelectedAsync(project, todosOnly, cancellationToken).ConfigureAwait(false);
            if (!FederationRecoveryDoltArchive.Matches(initial, captured))
                throw new InvalidOperationException("migration_source_changed");

            if (Directory.Exists(fullOutputPath) || File.Exists(fullOutputPath))
                throw new InvalidOperationException("export_destination_exists");

            Directory.CreateDirectory(fullOutputPath);
            // The create-new marker also serializes unrelated projects whose operators selected the same fresh path.
            await using var reservation = new FileStream(Path.Combine(fullOutputPath, ".capture"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var boundary = Guid.NewGuid().ToString("N");
            await using var scope = scopes.CreateAsyncScope();
            var control = scope.ServiceProvider.GetRequiredService<McpDbContext>();
            var snapshots = ImmutableArray.CreateBuilder<FederationRecoveryBranchReceipt>(captured.Length);
            FederationRecoveryArchiveReceipt? archive = null;
            FederationRecoveryOperationalReceipt? operational = null;
            if (todosOnly)
                await CaptureProjectAsync(cancellationToken).ConfigureAwait(false);
            else
                operational = await FederationRecoveryOperationalBackup.CaptureAsync(control, configuration, fullOutputPath,
                    boundary, CaptureProjectAsync, cancellationToken).ConfigureAwait(false);

            var manifest = new FederationRecoveryManifest(project.ProjectId, todosOnly ? "todos" : "project", boundary,
                project.SchemaVersion, retainedHash, snapshots.MoveToImmutable(), archive, operational);
            await using var receipt = new FileStream(Path.Combine(fullOutputPath, "manifest.json"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await JsonSerializer.SerializeAsync(receipt, manifest, JsonSerializerOptions.Web, cancellationToken).ConfigureAwait(false);
            receipt.Flush(flushToDisk: true);
            return manifest;

            async Task CaptureProjectAsync(CancellationToken ct)
            {
                var aliases = await FederationIdentityStore.ReadRecoveryAliasesAsync(control, project.ProjectId, todosOnly, ct)
                    .ConfigureAwait(false);
                foreach (var branch in captured)
                {
                    var name = "branch-" + (snapshots.Count + 1).ToString("D4", CultureInfo.InvariantCulture) + ".sqlite";
                    var path = Path.Combine(fullOutputPath, name);
                    var snapshot = await FederationRecoverySqlite.ExportAsync(project.ForBranch(branch.Branch), path, todosOnly,
                        aliases, ct).ConfigureAwait(false);
                    if (snapshot.Head != branch.Head || snapshot.WorkingRoot != branch.WorkingRoot)
                        throw new InvalidOperationException("migration_source_changed");

                    snapshots.Add(snapshot);
                }

                if (!todosOnly)
                {
                    archive = await FederationRecoveryDoltArchive.CaptureAsync(project, Path.Combine(fullOutputPath, "dolt-archive"),
                        archiveVerifierConnection!, captured, ct).ConfigureAwait(false);
                }

                var current = await InspectSelectedAsync(project, todosOnly, ct).ConfigureAwait(false);
                if (!FederationRecoveryDoltArchive.Matches(captured, current))
                    throw new InvalidOperationException("migration_source_changed");

                var readback = await FederationMigrationAdministration.ReadFileHashAsync(retainedPath, ct).ConfigureAwait(false);
                if (!string.Equals(readback, retainedHash, StringComparison.Ordinal))
                    throw new InvalidOperationException("migration_source_changed");
            }
        }
        finally
        {
            for (var index = gates.Count - 1; index >= 0; index--)
                await gates[index].DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Reads the local ref inventory or only the route branch for a compatible TODO subset.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-DoltTodoExportPreservesNewWrites and ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task<ImmutableArray<FederationArchiveBranch>> InspectSelectedAsync(FederationProjectRoute project,
        bool todosOnly, CancellationToken cancellationToken)
    {
        if (!todosOnly)
            return await FederationRecoveryDoltArchive.InspectAsync(project, cancellationToken).ConfigureAwait(false);

        await using var context = project.CreateUntrackedContext();
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var connection = (MySqlConnector.MySqlConnection)context.Database.GetDbConnection();
        var (head, root) = await FederationRecoverySqlite.ReadBoundaryAsync(connection, cancellationToken).ConfigureAwait(false);
        return [new(project.Branch, head, string.Empty, string.Empty, root, [])];
    }
}