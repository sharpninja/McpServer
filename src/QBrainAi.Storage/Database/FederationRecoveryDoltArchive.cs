using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Native Dolt ref and roots observed at a recovery boundary.</summary>
/// <param name="Branch">The exact local ref name.</param>
/// <param name="Head">The immutable commit hash.</param>
/// <param name="CommittedRoot">Committed database root at the head.</param>
/// <param name="StagedRoot">Staged database root at capture.</param>
/// <param name="WorkingRoot">Database root including dirty working rows.</param>
/// <param name="Parents">Ordered parent commit hashes.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationArchiveBranch(string Branch, string Head, string CommittedRoot, string StagedRoot,
    string WorkingRoot, ImmutableArray<string> Parents);

/// <summary>Immutable native archive and restored ref evidence.</summary>
/// <param name="Path">Local file archive directory.</param>
/// <param name="Sha256">Canonical digest of the archive's relative file paths and bytes.</param>
/// <param name="Branches">The branch and ancestry measurements from the independent restored database.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record FederationRecoveryArchiveReceipt(string Path, string Sha256, ImmutableArray<FederationArchiveBranch> Branches);

/// <summary>Captures native Dolt objects without committing and verifies a fresh independent restoration.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.
/// Reuses the Phase 0 native backup procedure and rejects unexplained ref or working-set drift.</remarks>
internal static class FederationRecoveryDoltArchive
{
    /// <summary>Reads every local branch and its committed, staged and working roots.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    internal static async Task<ImmutableArray<FederationArchiveBranch>> InspectAsync(
        FederationProjectRoute route, CancellationToken cancellationToken)
    {
        var names = new List<(string Name, string Head)>();
        await using (var owner = route.CreateUntrackedContext())
        {
            await owner.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var listing = owner.Database.GetDbConnection().CreateCommand();
            listing.CommandText = "SELECT name, hash FROM dolt_branches";
            await using var branches = await listing.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await branches.ReadAsync(cancellationToken).ConfigureAwait(false))
                names.Add((branches.GetString(0), branches.GetString(1)));
        }

        if (names.Count == 0 || names.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != names.Count)
            throw new InvalidOperationException("migration_verification_failed");

        var result = ImmutableArray.CreateBuilder<FederationArchiveBranch>(names.Count);
        foreach (var (branch, head) in names.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            await using var context = route.ForBranch(branch).CreateUntrackedContext();
            await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var query = (MySqlCommand)context.Database.GetDbConnection().CreateCommand();
            query.CommandText = """
                SELECT DOLT_HASHOF('HEAD'), DOLT_HASHOF_DB('HEAD'), DOLT_HASHOF_DB('STAGED'), DOLT_HASHOF_DB('WORKING')
                """;
            string committed;
            string staged;
            string working;
            await using (var roots = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await roots.ReadAsync(cancellationToken).ConfigureAwait(false) || roots.GetString(0) != head)
                    throw new InvalidOperationException("migration_source_changed");

                committed = roots.GetString(1);
                staged = roots.GetString(2);
                working = roots.GetString(3);
            }

            query.CommandText = """
                SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash = @head ORDER BY parent_index
                """;
            query.Parameters.AddWithValue("@head", head);
            await using var rows = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var parents = ImmutableArray.CreateBuilder<string>();
            while (await rows.ReadAsync(cancellationToken).ConfigureAwait(false))
                parents.Add(rows.GetString(0));

            result.Add(new(branch, head, committed, staged, working, parents.ToImmutable()));
        }
        return result.MoveToImmutable();
    }

    /// <summary>Exports the native project and requires an independently restored copy to match the captured roots.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static async Task<FederationRecoveryArchiveReceipt> CaptureAsync(FederationProjectRoute route, string path,
        string restoreConnectionString, ImmutableArray<FederationArchiveBranch> expected, CancellationToken cancellationToken)
    {
        await using var source = route.CreateUntrackedContext();
        await source.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var sourceConnection = (MySqlConnection)source.Database.GetDbConnection();
        await using var restoreOwner = new MySqlConnection(restoreConnectionString);
        await restoreOwner.OpenAsync(cancellationToken).ConfigureAwait(false);
        var sourceServer = new MySqlConnectionStringBuilder(sourceConnection.ConnectionString);
        var restoreServer = new MySqlConnectionStringBuilder(restoreConnectionString);
        if (sourceServer.Port == restoreServer.Port &&
            string.Equals(sourceServer.Server, restoreServer.Server, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("invalid_migration_scope");
        }

        if (Directory.Exists(path) || File.Exists(path))
            throw new InvalidOperationException("export_destination_exists");

        Directory.CreateDirectory(path);
        var archiveUrl = new Uri(Path.GetFullPath(path)).AbsoluteUri;
        await using (var backup = sourceConnection.CreateCommand())
        {
            backup.CommandText = "CALL DOLT_BACKUP('sync-url', @url)";
            backup.Parameters.AddWithValue("@url", archiveUrl);
            await VerifyResultAsync(backup, cancellationToken).ConfigureAwait(false);
        }

        var digest = await ArchiveDigestAsync(path, cancellationToken).ConfigureAwait(false);
        var ownedName = "qbrain_recovery_" + Guid.NewGuid().ToString("N");
        await using var restore = restoreOwner.CreateCommand();
        restore.CommandText = "CALL DOLT_BACKUP('restore', @url, @database)";
        restore.Parameters.AddWithValue("@url", archiveUrl);
        restore.Parameters.AddWithValue("@database", ownedName);
        await VerifyResultAsync(restore, cancellationToken).ConfigureAwait(false);
        try
        {
            var settings = new MySqlConnectionStringBuilder(restoreConnectionString) { Database = ownedName };
            var copied = new FederationProjectRoute(route.ProjectId, route.NodeId, route.OwnerSubjectId, route.LocalPath,
                route.SchemaVersion, route.Branch, settings.ConnectionString, route.CreatorTag);
            var observed = await InspectAsync(copied, cancellationToken).ConfigureAwait(false);
            if (!Matches(expected, observed) ||
                !string.Equals(digest, await ArchiveDigestAsync(path, cancellationToken).ConfigureAwait(false), StringComparison.Ordinal))
            {
                throw new InvalidOperationException("migration_verification_failed");
            }

            return new(path, digest, observed);
        }
        finally
        {
            // Only the temporary catalog created by this invocation is eligible for cleanup.
            restore.CommandText = "DROP DATABASE " + FederationSeedBatchStore.Quote(ownedName);
            await restore.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Compares the full ordered ref inventory including each branch's dirty and staged roots.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    internal static bool Matches(ImmutableArray<FederationArchiveBranch> expected, ImmutableArray<FederationArchiveBranch> observed) =>
        expected.Length == observed.Length && expected.Zip(observed).All(pair =>
            pair.First.Branch == pair.Second.Branch && pair.First.Head == pair.Second.Head &&
            pair.First.CommittedRoot == pair.Second.CommittedRoot && pair.First.StagedRoot == pair.Second.StagedRoot &&
            pair.First.WorkingRoot == pair.Second.WorkingRoot &&
            pair.First.Parents.SequenceEqual(pair.Second.Parents, StringComparer.Ordinal));

    /// <summary>Requires a successful native backup procedure result.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task VerifyResultAsync(MySqlCommand command, CancellationToken cancellationToken)
    {
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is null or DBNull || Convert.ToInt32(result, CultureInfo.InvariantCulture) != 0)
            throw new InvalidOperationException("migration_verification_failed");
    }

    /// <summary>Hashes the complete physical archive file inventory without following paths outside the output.</summary>
    /// <remarks>2026-12-08: FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains; TEST-MCP-235.</remarks>
    private static async Task<string> ArchiveDigestAsync(string root, CancellationToken cancellationToken)
    {
        var entries = new List<string>();
        var files = Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false,
        });
        foreach (var path in files)
        {
            await using var file = File.OpenRead(path);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false));
            entries.Add(FederationMigrationRowDigest.HashRow("phase3-dolt-archive-file-v1",
                [Path.GetRelativePath(root, path).Replace('\\', '/'), file.Length, hash]));
        }

        if (entries.Count == 0)
            throw new InvalidOperationException("migration_verification_failed");

        return FederationMigrationRowDigest.HashTable(entries);
    }
}