using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Validates independently restored representative rows from every project recovery domain.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains,
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. The fixture covers seven domains and does not claim the complete B2 physical projection.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeRecoveryDomainsTests(ITestOutputHelper output)
{
    private const string Source = "recovery";
    private const string Destination = "recoverdst";
    private const string Feature = "feature/unpublished";
    private static readonly string[] Domains =
        ["TodoItems", "Requirements", "UseCases", "Memories", "Workspaces", "SessionLogs", "PermanentAliases"];
    private readonly Phase0Task006NativeSql _sql = new(output);

    /// <summary>Restores the archived independent databases and refuses the selected data omission.</summary>
    /// <param name="omission">The missing branch or memory deliberately removed only from the restored copy.</param>
    [Theory]
    [InlineData("none")]
    [InlineData("missing-memory")]
    [InlineData("missing-branch")]
    public void NativeRecoveryVerifiesEveryFixtureDomainAndBlocksOmissions(string omission)
    {
        var original = Phase0Task006NativeSql.OpenOwnedStores();
        var target = Phase0Task006NativeSql.OpenOwnedStores("QBRAIN_PHASE0_TASK006_DOLT_RESTORE_OWNERSHIP");
        var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
        Assert.False(string.IsNullOrWhiteSpace(root));
        Assert.True(Path.IsPathFullyQualified(root));
        var evidence = Directory.CreateDirectory(Path.Combine(root, "b8-domains-" + Guid.NewGuid().ToString("N")));
        var archive = Directory.CreateDirectory(Path.Combine(evidence.FullName, "dolt-archive"));
        var archiveUrl = new Uri(archive.FullName).AbsoluteUri;

        original.CreateDoltDatabase(Source);
        target.CreateDoltDatabase(Destination);
        PrepareProject(original);
        var expected = Inspect(original, Source);
        Assert.Equal(new[] { Feature, "main" }, expected.Select(item => item.Branch));
        Assert.Equal(7, expected[0].Tables.Length);
        Assert.Equal(7, expected[1].Tables.Length);
        Assert.NotEqual(expected[0].Committed, expected[0].Working);
        Assert.Equal(expected[1].Committed, expected[1].Working);
        AssertKnownValues(expected);

        // All project writers have closed. Copy the three independent operational snapshots at the
        // same fixture quiescence boundary before invoking the native archive.
        var ancillary = new[]
        {
            SnapshotLocal(original, "recoverctl", "maintenance-state", evidence.FullName),
            SnapshotLocal(original, "recoveraudit", "pending-Audit-A1", evidence.FullName),
            SnapshotLocal(original, "recoverid", "LA", evidence.FullName)
        };
        using (var backup = original.OpenDolt(Source))
        {
            using var restoreOwner = target.OpenDolt(Destination);
            Assert.NotEqual(new MySqlConnectionStringBuilder(backup.ConnectionString).Port,
                new MySqlConnectionStringBuilder(restoreOwner.ConnectionString).Port);
            Assert.Equal("0", ScalarResult(_sql.Read(backup, "CALL DOLT_BACKUP('sync-url', @p0)", archiveUrl)));
            var restoredName = "task006_domains_" + Guid.NewGuid().ToString("N");
            Assert.Equal("0", ScalarResult(_sql.Read(restoreOwner,
                "CALL DOLT_BACKUP('restore', @p0, @p1)", archiveUrl, restoredName)));
            if (omission == "missing-memory")
            {
                using var damaged = target.OpenDolt(null);
                damaged.ChangeDatabase(restoredName);
                _sql.Read(damaged, "CALL DOLT_CHECKOUT('feature/unpublished')");
                _sql.Read(damaged, "DELETE FROM Memories WHERE Id='W1'");
            }
            else if (omission == "missing-branch")
            {
                using var damaged = target.OpenDolt(null);
                damaged.ChangeDatabase(restoredName);
                _sql.Read(damaged, "CALL DOLT_BRANCH('-D', 'feature/unpublished')");
            }

            var observed = Inspect(target, restoredName, literalName: true);
            var matches = ExactProjection(expected) == ExactProjection(observed);
            Assert.Equal(omission == "none", matches);
            if (omission == "missing-memory")
            {
                Assert.Equal(2, observed.Length);
                Assert.Equal("[]", observed[0].Tables.Single(item => item.Name == "Memories").WorkingRows);
                Assert.Equal(expected[0].Tables.Single(item => item.Name == "Memories").CommittedRows,
                    observed[0].Tables.Single(item => item.Name == "Memories").CommittedRows);
            }
            else if (omission == "missing-branch")
            {
                Assert.Equal("main", Assert.Single(observed).Branch);
            }

            Assert.Equal(ExactProjection(expected), ExactProjection(Inspect(original, Source)));
            output.WriteLine(JsonSerializer.Serialize(new { boundary = "Q1", omission, archiveUrl,
                verified = matches, source = expected, restored = observed }));
        }

        foreach (var asset in ancillary)
        {
            Assert.Equal(asset.Sha256, FileHash(asset.Path));
            using var reopened = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = asset.Path, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ConnectionString);
            reopened.Open();
            using var observation = Phase0Task004NativeStateStore.Command(reopened, "SELECT value FROM snapshot WHERE boundary='Q1'");
            Assert.Equal(asset.Value, observation.ExecuteScalar());
        }

        var nativeFiles = Directory.EnumerateFiles(archive.FullName, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(path => new { path, sha256 = FileHash(path) }).ToArray();
        Assert.NotEmpty(nativeFiles);
        output.WriteLine(JsonSerializer.Serialize(new { boundary = "Q1", ancillary, nativeFiles }));
    }

    /// <summary>Prepares real branch commits, an unpublished owner draft, and typed samples for every named domain.</summary>
    /// <param name="stores">The disposable native source and control stores.</param>
    private void PrepareProject(Phase0Task004NativeStateStore stores)
    {
        using var writer = stores.OpenDolt(Source);
        _sql.Read(writer, "CREATE TABLE TodoItems (Id varchar(64) PRIMARY KEY, Title varchar(256) NOT NULL, IsDeleted boolean NOT NULL)");
        _sql.Read(writer, "CREATE TABLE Requirements (Id varchar(64) PRIMARY KEY, Kind varchar(8) NOT NULL, Body text NOT NULL, IsDeleted boolean NOT NULL)");
        _sql.Read(writer, "CREATE TABLE UseCases (Id varchar(64) PRIMARY KEY, BriefDescription varchar(256) NOT NULL, RequirementId varchar(64) NOT NULL)");
        _sql.Read(writer, "CREATE TABLE Memories (Id varchar(64) PRIMARY KEY, Scope varchar(16) NOT NULL, Content varbinary(128) NOT NULL, Confidence decimal(10,4) NOT NULL, IsDeleted boolean NOT NULL)");
        _sql.Read(writer, "CREATE TABLE Workspaces (Id varchar(64) PRIMARY KEY, Name varchar(256) NOT NULL, ImplementPrompt text NULL, PlanPrompt text NULL, PromptTemplate text NULL, StatusPrompt text NULL)");
        _sql.Read(writer, "CREATE TABLE SessionLogs (Id varchar(64) PRIMARY KEY, Branch varchar(64) NOT NULL, ContentHash char(64) NOT NULL, SanitizedSnapshot varbinary(256) NOT NULL)");
        _sql.Read(writer, "CREATE TABLE PermanentAliases (Id varchar(64) PRIMARY KEY, OriginNode char(2) NOT NULL, LegacyId varchar(64) NOT NULL, CanonicalId varchar(64) NOT NULL)");
        _sql.Read(writer, "INSERT INTO TodoItems VALUES ('T1','base',0),('T2','base feature',0),('T-del','tombstone',1)");
        _sql.Read(writer, "INSERT INTO Requirements VALUES ('FR-1','FR','legacy requirement',0)");
        _sql.Read(writer, "INSERT INTO UseCases VALUES ('UC-1','café recovery','FR-1')");
        _sql.Read(writer, "INSERT INTO Memories VALUES ('W1','Workspace',X'01007FFF',0.9876,0)");
        _sql.Read(writer, "INSERT INTO Workspaces VALUES ('Atlas','Atlas','',NULL,'portable template',NULL)");
        _sql.Read(writer, "INSERT INTO SessionLogs VALUES ('S-local','main',SHA2(X'0100FF',256),X'0100FF')");
        _sql.Read(writer, "INSERT INTO PermanentAliases VALUES ('LA/TODO-7','LA','TODO-7','T1'),('LG/TODO-7','LG','TODO-7','T2')");
        var common = _sql.Commit(writer, "C0");
        _sql.Read(writer, "CALL DOLT_BRANCH('feature/unpublished', 'main')");
        _sql.Read(writer, "UPDATE TodoItems SET Title='main A1' WHERE Id='T1'");
        var main = _sql.Commit(writer, "A1");
        _sql.Read(writer, "CALL DOLT_CHECKOUT('feature/unpublished')");
        _sql.Read(writer, "UPDATE TodoItems SET Title='feature F1' WHERE Id='T2'");
        var feature = _sql.Commit(writer, "F1");
        _sql.Read(writer, "UPDATE TodoItems SET Title='draft' WHERE Id='T2'");
        Assert.Equal(3, new[] { common, main, feature }.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>Reads all selected branch roots, native ancestry and exact schemas and typed rows through fresh connections.</summary>
    /// <param name="stores">The verified independent Dolt fixture owner.</param>
    /// <param name="database">Factory suffix or the literal restored database name.</param>
    /// <param name="literalName">Whether the restore operation chose a native database name.</param>
    /// <returns>Stable complete fixture projections from each observed branch.</returns>
    private BranchProjection[] Inspect(Phase0Task004NativeStateStore stores, string database, bool literalName = false)
    {
        using var observer = stores.OpenDolt(literalName ? null : database);
        if (literalName)
        {
            observer.ChangeDatabase(database);
        }

        var refs = _sql.Read(observer, "SELECT name,hash FROM dolt_branches ORDER BY name").Single();
        var observations = new List<BranchProjection>();
        foreach (var reference in refs)
        {
            var branch = Assert.IsType<string>(reference[0]);
            _sql.Read(observer, "CALL DOLT_CHECKOUT(@p0)", branch);
            var head = _sql.Cell(observer, "SELECT HASHOF('HEAD')");
            Assert.Equal(reference[1], head);
            var parents = JsonSerializer.Serialize(_sql.Read(observer,
                "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash=@p0 ORDER BY parent_hash", head).Single());
            var tables = Domains.Select(table => new DomainProjection(table,
                JsonSerializer.Serialize(_sql.Read(observer, $"SHOW COLUMNS FROM {table}").Single()),
                JsonSerializer.Serialize(_sql.Read(observer, $"SELECT * FROM {table} AS OF 'HEAD' ORDER BY Id").Single()),
                JsonSerializer.Serialize(_sql.Read(observer, $"SELECT * FROM {table} ORDER BY Id").Single()))).ToArray();
            observations.Add(new BranchProjection(branch, head, parents,
                _sql.Cell(observer, "SELECT DOLT_HASHOF_DB('HEAD')"), _sql.Cell(observer, "SELECT DOLT_HASHOF_DB('STAGED')"),
                _sql.Cell(observer, "SELECT DOLT_HASHOF_DB('WORKING')"), tables));
        }

        return observations.ToArray();
    }

    /// <summary>Checks the expected representative values before measuring any recovery effects.</summary>
    /// <param name="source">The independent source projection in branch order.</param>
    private static void AssertKnownValues(BranchProjection[] source)
    {
        var featureTodos = source[0].Tables.Single(table => table.Name == "TodoItems");
        Assert.Equal("""[["T-del","tombstone",1],["T1","base",0],["T2","draft",0]]""", featureTodos.WorkingRows);
        Assert.Equal("""[["T-del","tombstone",1],["T1","base",0],["T2","feature F1",0]]""", featureTodos.CommittedRows);
        Assert.Equal("""[["T-del","tombstone",1],["T1","main A1",0],["T2","base feature",0]]""",
            source[1].Tables.Single(table => table.Name == "TodoItems").WorkingRows);
        foreach (var branch in source)
        {
            Assert.Contains("\"FR-1\"", branch.Tables.Single(table => table.Name == "Requirements").CommittedRows);
            Assert.Contains("\"UC-1\"", branch.Tables.Single(table => table.Name == "UseCases").CommittedRows);
            Assert.Contains("\"W1\"", branch.Tables.Single(table => table.Name == "Memories").CommittedRows);
            Assert.Contains("\"portable template\"", branch.Tables.Single(table => table.Name == "Workspaces").CommittedRows);
            Assert.Contains("\"S-local\"", branch.Tables.Single(table => table.Name == "SessionLogs").CommittedRows);
            Assert.Contains("\"LG/TODO-7\"", branch.Tables.Single(table => table.Name == "PermanentAliases").CommittedRows);
        }
    }

    /// <summary>Persists and retains one typed operational snapshot from the same quiescence boundary.</summary>
    /// <param name="stores">The run-private original store factory.</param>
    /// <param name="name">The fixed operational source name.</param>
    /// <param name="value">The immutable fixture value captured at Q1.</param>
    /// <param name="directory">The retained fixture directory.</param>
    /// <returns>Byte-verified output and its stable typed expected payload.</returns>
    private static LocalSnapshot SnapshotLocal(Phase0Task004NativeStateStore stores, string name, string value, string directory)
    {
        string original;
        using (var control = stores.OpenLocal(name, create: true))
        {
            original = control.DataSource;
            Phase0Task004NativeStateStore.Execute(control, "CREATE TABLE snapshot (boundary TEXT PRIMARY KEY, value TEXT NOT NULL)");
            Phase0Task004NativeStateStore.Execute(control, "INSERT INTO snapshot VALUES ('Q1',@p0)", value);
        }

        var path = Path.Combine(directory, name + ".sqlite");
        File.Copy(original, path);
        var sha = FileHash(original);
        Assert.Equal(sha, FileHash(path));
        return new LocalSnapshot(path, sha, value);
    }

    /// <summary>Produces the ordered byte-exact projection for comparison.</summary>
    /// <param name="projection">Independent native rows and branch data.</param>
    /// <returns>Canonical fixture encoding.</returns>
    private static string ExactProjection(BranchProjection[] projection) => JsonSerializer.Serialize(projection);

    /// <summary>Reads the actual scalar status returned by a Dolt backup procedure.</summary>
    /// <param name="sets">Result sets from the native command.</param>
    /// <returns>The invariant status string.</returns>
    private static string? ScalarResult(IReadOnlyList<List<object?[]>> sets) =>
        Convert.ToString(Assert.Single(Assert.Single(sets.Single())), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Hashes an exact retained file without changing its contents.</summary>
    /// <param name="path">The absolute fixture file path.</param>
    /// <returns>Actual uppercase SHA-256.</returns>
    private static string FileHash(string path)
    {
        using var data = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(data));
    }

    /// <summary>The retained independently readable local operational witness.</summary>
    /// <param name="Path">Exact retained copy.</param>
    /// <param name="Sha256">Verified file digest.</param>
    /// <param name="Value">Typed witness captured at quiescence.</param>
    private sealed record LocalSnapshot(string Path, string Sha256, string Value);

    /// <summary>Exact fixture schema, committed and current typed content for one domain.</summary>
    /// <param name="Name">The physical fixture table.</param>
    /// <param name="Schema">Ordered observed columns and types.</param>
    /// <param name="CommittedRows">Exact rows at the active branch head.</param>
    /// <param name="WorkingRows">Exact current branch rows.</param>
    private sealed record DomainProjection(string Name, string Schema, string CommittedRows, string WorkingRows);

    /// <summary>Independent physical branch roots, graph witness and domain projections.</summary>
    /// <param name="Branch">The exact native branch name.</param>
    /// <param name="Head">The native commit hash.</param>
    /// <param name="Parents">Exact direct parent commit hashes.</param>
    /// <param name="Committed">The committed root.</param>
    /// <param name="Staged">The staged root.</param>
    /// <param name="Working">The working root.</param>
    /// <param name="Tables">Ordered independently observed schema and typed rows.</param>
    private sealed record BranchProjection(string Branch, string Head, string Parents, string Committed,
        string Staged, string Working, DomainProjection[] Tables);
}