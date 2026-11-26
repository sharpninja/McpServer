using System.Globalization;
using System.Text.Json;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the existing archive restore success and omission shapes over the full classified fixture.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains,
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. This is the classified archive leg of recovery; the original
/// engine continues running while a separate owned engine restores a separate repository.
/// 2026-11-26: Bind the same Q1 scope to actual control, outbox and node identity database copies and
/// an independent fixture receipt store before interpreting recovery verification.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeClassifiedArchiveTests(ITestOutputHelper output)
{
    /// <summary>Checks the intact restored repository or the selected destructive control against the frozen original.</summary>
    /// <param name="omission">The exact negative boundary, applied only to the restored repository.</param>
    [Theory]
    [InlineData("none")]
    [InlineData("missing-memory")]
    [InlineData("missing-branch")]
    public void NativeArchiveRestoresClassifiedBranches(string omission) =>
        new Phase0Task006NativeClassifiedProjectionTests(output).VerifyClassifiedArchive(omission);
}

public sealed partial class Phase0Task006NativeClassifiedProjectionTests
{
    /// <summary>Reuses the independently populated classified migration fixture for an archive restore.</summary>
    /// <param name="omission">The selected restored-copy-only omission.</param>
    internal void VerifyClassifiedArchive(string omission)
    {
        var restore = Phase0Task006NativeSql.OpenOwnedStores("QBRAIN_PHASE0_TASK006_DOLT_RESTORE_OWNERSHIP");
        new MigrationSupplementProbe(this).ExecuteClassifiedArchive(restore, omission);
    }

    private sealed partial class MigrationSupplementProbe
    {
        /// <summary>Archives exact native source history and verifies the independently opened restored copy.</summary>
        /// <param name="restore">The separately owned stock engine that hosts the restore.</param>
        /// <param name="omission">The fixture omission, applied only to the copy.</param>
        public void ExecuteClassifiedArchive(Phase0Task004NativeStateStore restore, string omission)
        {
            var command = new Phase0Task006Command("b8-classified-archive-" + omission, "Atlas", "main",
                Guid.Parse("733477c8-974b-4877-9356-3a8b2ddcb948"));
            InitializeFixture(command);
            SeedTarget(initialJoinRoot: true);
            var (main, feature) = PrepareArchiveBranches();

            var original = ReadArchiveBranches(_stores, Target);
            Assert.Equal(new[] { Feature, "main" }, original.Select(branch => branch.Name));
            var originalFeature = original[0];
            Assert.Equal(feature, originalFeature.Head);
            Assert.Equal(main, original[1].Head);
            Assert.All(original, branch => Assert.Equal(new[] { _seed }, branch.Parents));
            Assert.Equal(originalFeature.CommittedRoot, originalFeature.StagedRoot);
            Assert.NotEqual(originalFeature.CommittedRoot, originalFeature.WorkingRoot);
            Assert.Equal(original[1].CommittedRoot, original[1].WorkingRoot);
            Assert.Equal("feature F1", ArchiveTitle(originalFeature.Committed.Raw, "canonical-B"));
            Assert.Equal("draft", ArchiveTitle(originalFeature.Working.Raw, "canonical-B"));

            var q1 = CaptureQ1(original);
            restore.CreateDoltDatabase("restoreroute");
            var archive = Directory.CreateDirectory(Path.Combine(_directory!, "dolt-archive"));
            var archiveUrl = new Uri(archive.FullName).AbsoluteUri;
            var restoredName = "task006_classified_restore_" + Guid.NewGuid().ToString("N");
            string originalName;
            uint sourcePort;
            uint restorePort;
            using (var source = _stores.OpenDolt(Target))
            using (var destination = restore.OpenDolt("restoreroute"))
            {
                originalName = source.Database;
                sourcePort = new MySqlConnectionStringBuilder(source.ConnectionString).Port;
                restorePort = new MySqlConnectionStringBuilder(destination.ConnectionString).Port;
                Assert.NotEqual(sourcePort, restorePort);
                Assert.Equal("0", BackupResult(source, "CALL DOLT_BACKUP('sync-url', @p0)", archiveUrl));
                Assert.Equal("0", BackupResult(destination, "CALL DOLT_BACKUP('restore', @p0, @p1)", archiveUrl, restoredName));
            }
            var files = Directory.GetFiles(archive.FullName, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal).ToDictionary(path => path, FileHash, StringComparer.Ordinal);
            Assert.NotEmpty(files);

            var archiveScope = ObserveArchiveScope(restore, restoredName);
            if (omission != "none")
            {
                using var damaged = restore.OpenDolt(null);
                damaged.ChangeDatabase(restoredName);
                if (omission == "missing-memory")
                {
                    Host._sql.Read(damaged, "CALL DOLT_CHECKOUT('feature/unpublished')");
                    Host._sql.Read(damaged, "DELETE FROM Memories WHERE Id='W1'");
                }
                else
                {
                    Assert.Equal("missing-branch", omission);
                    Host._sql.Read(damaged, "CALL DOLT_BRANCH('-D', 'feature/unpublished')");
                }
            }

            var restored = ReadArchiveBranches(restore, restoredName, literalName: true,
                allowMissingMemory: omission == "missing-memory");
            var expectedProjection = JsonSerializer.Serialize(original);
            var verified = expectedProjection == JsonSerializer.Serialize(restored);
            Assert.Equal(omission == "none", verified);
            Assert.Equal(JsonSerializer.Serialize(original[1]), JsonSerializer.Serialize(restored[^1]));
            if (omission == "missing-memory")
            {
                Assert.Equal(new[] { Feature, "main" }, restored.Select(branch => branch.Name));
                var missing = restored[0];
                Assert.NotEqual(originalFeature.WorkingRoot, missing.WorkingRoot);
                var originalRows = originalFeature.Working.Raw.TypedRows;
                Assert.Single(originalRows.Single(table => table.Name == "Memories").Rows);
                Assert.Empty(missing.Working.Raw.TypedRows.Single(table => table.Name == "Memories").Rows);
                var expected = originalFeature.Working.Raw with
                {
                    TypedRows = originalRows.Select(table => table.Name == "Memories" ? table with { Rows = [] } : table).ToArray()
                };
                Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(missing.Working.Raw));
                var unaffected = missing with { Working = originalFeature.Working, WorkingRoot = originalFeature.WorkingRoot };
                Assert.Equal(JsonSerializer.Serialize(originalFeature), JsonSerializer.Serialize(unaffected));
            }
            else if (omission == "missing-branch")
            {
                Assert.Equal("main", Assert.Single(restored).Name);
            }
            var originalAgain = ReadArchiveBranches(_stores, Target);
            Assert.Equal(expectedProjection, JsonSerializer.Serialize(originalAgain));
            var newSourceCommits = originalAgain.SelectMany(branch => branch.History)
                .Except(original.SelectMany(branch => branch.History), StringComparer.Ordinal).LongCount();
            Assert.Equal(_original, ObserveInputs());
            Assert.All(files, file => Assert.Equal(file.Value, FileHash(file.Key)));

            var q1Evidence = VerifyQ1(q1, archiveScope, verified, newSourceCommits, omission);
            var ownership = new[] { "QBRAIN_PHASE0_TASK006_DOLT_OWNERSHIP", "QBRAIN_PHASE0_TASK006_DOLT_RESTORE_OWNERSHIP" }
                .Select(variable => Environment.GetEnvironmentVariable(variable)!).Select(path =>
                    new { path, sha256 = FileHash(path) }).ToArray();
            Retain("classified-archive.json", new
            {
                command, omission, quiescentBoundary = "Q1", originalRepository = originalName, restoredRepository = restoredName,
                sourcePort, restorePort, ownership, files, sourceSnapshot = _sourceCopy, sourceSnapshotSha256 = _sourceHash,
                original, restored, verified, operationalOutcome = q1Evidence.Outcome, nativeOriginalServerRestarted = false,
                fullRecoveryOrchestrationExercised = false
            });
        }

        /// <summary>Builds original main A1 and unpublished feature F1 plus the out-of-history working draft.</summary>
        /// <returns>Independently identified main and feature commit hashes.</returns>
        private (string Main, string Feature) PrepareArchiveBranches()
        {
            string main;
            using (var writer = _stores.OpenDolt(Target))
            {
                Host._sql.Read(writer, "UPDATE Memories SET Id='W1'");
                Host._sql.Read(writer, "UPDATE MemoryVersions SET MemoryId='W1'");
                Host.AssertLinks(writer, _plan!);
                Host._sql.Read(writer, "UPDATE TodoItems SET Title='main A1' WHERE Id='canonical-A'");
                main = Host._sql.Commit(writer, "A1 classified main");
                Host._sql.Read(writer, "CALL DOLT_BRANCH('feature/unpublished', @p0)", _seed);
            }

            using var author = _stores.OpenDolt(Target);
            Host._sql.Read(author, "CALL DOLT_CHECKOUT('feature/unpublished')");
            Host._sql.Read(author, "UPDATE Memories SET Id='W1'");
            Host._sql.Read(author, "UPDATE MemoryVersions SET MemoryId='W1'");
            Host._sql.Read(author, "UPDATE TodoItems SET Title='feature F1' WHERE Id='canonical-B'");
            var feature = Host._sql.Commit(author, "F1 classified feature");
            Host._sql.Read(author, "UPDATE TodoItems SET Title='draft' WHERE Id='canonical-B'");
            Host._sql.Read(author, "UPDATE Workspaces SET PlanPrompt=NULL, ImplementPrompt=''");
            return (main, feature);
        }

        /// <summary>Rereads each native branch's refs, history, staged/working roots, schema and all classified data.</summary>
        /// <param name="stores">The bound original or restore-only stock engine.</param>
        /// <param name="database">The relative fixture suffix or the unique restore-created database name.</param>
        /// <param name="literalName">Whether the database was created by the native restore procedure.</param>
        /// <param name="allowMissingMemory">Whether to observe the intentional single-branch memory loss.</param>
        /// <returns>Full independently observed branches, sorted in native ref order.</returns>
        private ArchiveBranch[] ReadArchiveBranches(Phase0Task004NativeStateStore stores, string database,
            bool literalName = false, bool allowMissingMemory = false)
        {
            using var connection = stores.OpenDolt(literalName ? null : database);
            if (literalName)
            {
                connection.ChangeDatabase(database);
            }
            var refs = ReadRows(connection, "SELECT name,hash FROM dolt_branches ORDER BY name");
            return refs.Select(reference =>
            {
                var name = (string)reference[0]!;
                Host._sql.Read(connection, "CALL DOLT_CHECKOUT(@p0)", name);
                var head = Host._sql.Cell(connection, "SELECT HASHOF('HEAD')");
                Assert.Equal(reference[1], head);
                if (!allowMissingMemory || name != Feature)
                {
                    Host.AssertLinks(connection, _plan!);
                }
                var history = ReadRows(connection, "SELECT commit_hash FROM dolt_log ORDER BY commit_hash")
                    .Select(row => Assert.IsType<string>(Assert.Single(row))).ToArray();
                return new ArchiveBranch(name, head, Parents(connection, head), history,
                    Host._sql.Cell(connection, "SELECT DOLT_HASHOF_DB('HEAD')"),
                    Host._sql.Cell(connection, "SELECT DOLT_HASHOF_DB('STAGED')"),
                    Host._sql.Cell(connection, "SELECT DOLT_HASHOF_DB('WORKING')"),
                    TargetProjection(connection, true), TargetProjection(connection, false));
            }).ToArray();
        }

        /// <summary>Reads the named canonical TODO's title from a typed committed or working projection.</summary>
        /// <param name="data">The independently read classified project data.</param>
        /// <param name="id">The canonical fixture TODO identity.</param>
        /// <returns>The exact stored title.</returns>
        private object? ArchiveTitle(TargetData data, string id)
        {
            var todo = _plan!.Tables.Single(table => table.Name == "TodoItems");
            var identity = Array.FindIndex(todo.Columns, field => field.Name == "Id");
            var title = Array.FindIndex(todo.Columns, field => field.Name == "Title");
            return Assert.Single(data.TypedRows.Single(table => table.Name == "TodoItems").Rows,
                row => Equals(id, row[identity]))[title];
        }

        /// <summary>Reads the actual status returned by a pinned backup operation.</summary>
        /// <param name="connection">The owning source or restored database connection.</param>
        /// <param name="sql">The fixed checked-in native command spelling.</param>
        /// <param name="values">The archive URI and optional restored database name.</param>
        /// <returns>Invariant status encoded by the native procedure.</returns>
        private string? BackupResult(MySqlConnection connection, string sql, params object?[] values) =>
            Convert.ToString(Assert.Single(Assert.Single(Host._sql.Read(connection, sql, values).Single())),
                CultureInfo.InvariantCulture);

        /// <summary>Retains the actual independent branch identities and complete typed data at Q1 or restore.</summary>
        private sealed record ArchiveBranch(string Name, string Head, string[] Parents, string[] History, string CommittedRoot,
            string StagedRoot, string WorkingRoot, TargetCapture Committed, TargetCapture Working);
    }
}
