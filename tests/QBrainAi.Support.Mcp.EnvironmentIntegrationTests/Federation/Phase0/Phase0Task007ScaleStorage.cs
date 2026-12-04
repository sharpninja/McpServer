using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Uses the Task002 EF provider and run-owned stores for the Windows B10 measurements.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007, plan section 5 B10, TR-MCP-FEDERATION-006/013,
/// TEST-MCP-227/234 and ac-StartIsolatedDoltTestInstance. The SQL commits and readbacks are native.</remarks>
internal sealed class Phase0Task007ScaleStorage(Phase0Task004NativeStateStore node, Phase0Task004NativeStateStore hub)
{
    private const string Project = "atlas";
    private const string Control = "subscriptions";
    private const string CreateSubscription = """
        CREATE TABLE subscriptions (
            node TEXT NOT NULL, project TEXT NOT NULL, branch TEXT NOT NULL, epoch TEXT NOT NULL,
            published INTEGER NOT NULL, desired INTEGER NOT NULL, reported INTEGER NOT NULL,
            worker INTEGER NOT NULL, published_head TEXT NOT NULL, accepted_head TEXT NOT NULL,
            outcome TEXT NOT NULL, observed_utc TEXT NOT NULL, PRIMARY KEY (node, project, branch)
        ) STRICT
        """;
    private static readonly DateTimeOffset ObservedAt = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);
    private string? controlFile;

    /// <summary>The exact subscriber and peer roles exercised by the run.</summary>
    internal static IReadOnlyList<string> Peers { get; } = ["FED-ATLAS-H", "FED-ATLAS-A", "FED-ATLAS-B"];

    /// <summary>Reads the schema and fixture identity from fixed inputs before the benchmark runs.</summary>
    internal static string WorkloadHash() => Digest(string.Join('\n', Enumerable.Range(0, 8)
        .SelectMany(version => Enumerable.Range(1, 100).Select(row => $"{Key(row)}:{Payload(row, version)}"))));

    /// <summary>Creates the measured relation and retains the unchanged Task003 publication witness.</summary>
    internal void Prepare()
    {
        node.CreateDoltDatabase(Project);
        using (var context = OpenContext())
        {
            context.Database.Migrate();
            context.Rows.AddRange(Enumerable.Range(1, 100).Select(index => new Phase0Task002NativeRow
            {
                Id = Key(index), Title = Key(index), Amount = index, RecordedAt = ObservedAt, Notes = Payload(index, 0)
            }));
            Assert.Equal(100, context.SaveChanges());
        }

        using (var database = node.OpenDolt(Project))
        {
            Phase0Task004NativeStateStore.Execute(database, "CREATE TABLE fixture (id INT PRIMARY KEY, val VARCHAR(40) NOT NULL)");
            Phase0Task004NativeStateStore.Execute(database, "INSERT INTO fixture (id,val) VALUES (1,'base'),(2,'branch'),(3,'main')");
            Commit("B10 baseline schema and rows");
            Phase0Task004NativeStateStore.Execute(database, "CALL DOLT_BRANCH('feature')");
        }

        // Main has its initial commit, the baseline, four warmup commits, three measured commits,
        // and one later commit created by the unchanged Task003 private-staging runner.
        foreach (var version in Enumerable.Range(1, 4))
        {
            Save(version);
            Commit($"B10 warmup {version}");
        }

        using var control = hub.OpenLocal(Control, create: true);
        controlFile = control.DataSource;
        Phase0Task004NativeStateStore.Execute(control, CreateSubscription);
        var initialHead = ReadHead();
        var epoch = Guid.Parse("11700000-0000-0000-0000-000000000007");
        foreach (var peer in Peers)
        {
            Phase0Task004NativeStateStore.Execute(control, """
                INSERT INTO subscriptions VALUES (@p0,'Atlas','main',@p1,7,7,6,4,@p2,@p2,'pending',@p3)
                """, peer, epoch.ToString(), initialHead, ObservedAt.ToString("O", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Writes all 100 actual tracked rows through the pinned Task002 provider.</summary>
    /// <param name="version">Data version used to generate a distinct 128-byte payload per row.</param>
    internal void Save(int version)
    {
        using var context = OpenContext();
        var rows = context.Rows.OrderBy(row => row.Id).ToArray();
        Assert.Equal(100, rows.Length);
        for (var index = 0; index < rows.Length; index++)
        {
            rows[index].Notes = Payload(index + 1, version);
        }
        Assert.Equal(100, context.SaveChanges());
    }

    /// <summary>Reads actual serialized rows and checks the expected identities, timestamps and payloads.</summary>
    /// <param name="version">Expected data fixture version.</param>
    /// <returns>Ordered retained typed row digest.</returns>
    internal string Query(int version)
    {
        using var context = OpenContext();
        var rows = context.Rows.AsNoTracking().OrderBy(row => row.Id).ToArray();
        Assert.Equal(100, rows.Length);
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            var identity = Key(index + 1);
            Assert.Equal(identity, row.Id);
            Assert.Equal(identity, row.Title);
            Assert.Equal((decimal)(index + 1), row.Amount);
            Assert.Equal(ObservedAt, row.RecordedAt);
            Assert.Equal(Payload(index + 1, version), row.Notes);
            Assert.Equal(128, Encoding.UTF8.GetByteCount(row.Notes!));
        }
        return Digest(string.Join('\n', rows.Select(row => $"{row.Id}:{row.Notes}")));
    }

    /// <summary>Creates and independently observes a single native history commit.</summary>
    /// <param name="name">Nonsecret fixture commit description.</param>
    internal void Commit(string name)
    {
        var head = ReadHead();
        var count = CountHistory();
        using (var database = node.OpenDolt(Project))
        {
            Phase0Task004NativeStateStore.Execute(database, "CALL DOLT_COMMIT('-A','-m',@p0,'--author=Phase 0 Fixture <fixture@example.invalid>')", name);
        }
        Assert.NotEqual(head, ReadHead());
        Assert.Equal(count + 1, CountHistory());
    }

    /// <summary>Reads the actual branch head without the SQL writer's connection.</summary>
    internal string ReadHead() => Assert.IsType<string>(ReadScalar("SELECT DOLT_HASHOF('HEAD')"));

    /// <summary>Counts actual main history including the database's initial commit.</summary>
    internal int CountHistory() => Convert.ToInt32(ReadScalar("SELECT COUNT(*) FROM dolt_log"), CultureInfo.InvariantCulture);

    /// <summary>Reads the exact native database name checked by the SQL fixture owner.</summary>
    internal string ReadDatabaseName()
    {
        using var connection = node.OpenDolt(Project);
        return connection.Database;
    }

    /// <summary>Reads the SQLite file path used for independent storage size observations.</summary>
    internal string ReadControlFile() => controlFile ?? throw new InvalidOperationException("Prepare the B10 fixture first.");

    /// <summary>Copies the observed native database using Dolt's consistent backup boundary.</summary>
    /// <param name="backup">Empty run-owned directory on the measurement volume.</param>
    internal void ExportBaseline(DirectoryInfo backup)
    {
        using var connection = node.OpenDolt(Project);
        using var sync = Phase0Task004NativeStateStore.Command(connection, "CALL DOLT_BACKUP('sync-url', @p0)",
            new Uri(backup.FullName).AbsoluteUri);
        Assert.Equal(0, Convert.ToInt32(sync.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    /// <summary>Reads a real subscriber tuple through a reopened read-only SQLite connection.</summary>
    /// <param name="subscriber">Exact subscriber key in the frozen workload.</param>
    /// <returns>Canonical tuple with desired and reported generations kept independent.</returns>
    internal string Poll(string subscriber)
    {
        var settings = new SqliteConnectionStringBuilder { DataSource = ReadControlFile(), Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var connection = new SqliteConnection(settings.ToString());
        connection.Open();
        using var command = Phase0Task004NativeStateStore.Command(connection, """
            SELECT node, project, branch, epoch, published, desired, reported, worker,
                published_head, accepted_head, outcome, observed_utc
            FROM subscriptions WHERE node=@p0 AND project='Atlas' AND branch='main'
            """, subscriber);
        using var row = command.ExecuteReader();
        Assert.True(row.Read());
        Assert.Equal(subscriber, row.GetString(0));
        Assert.Equal(7, row.GetInt64(5));
        Assert.Equal(6, row.GetInt64(6));
        var tuple = string.Join('\t', Enumerable.Range(0, row.FieldCount).Select(index =>
            Convert.ToString(row.GetValue(index), CultureInfo.InvariantCulture)));
        Assert.False(row.Read());
        return tuple;
    }

    /// <summary>Opens the previously verified Task002 provider over the owned project connection.</summary>
    private Phase0Task002NativeContext OpenContext()
    {
        using var connection = node.OpenDolt(Project);
        return new Phase0Task002NativeContext(connection.ConnectionString);
    }

    /// <summary>Reads one independently materialized value from the selected owned store.</summary>
    private object? ReadScalar(string query)
    {
        using var connection = node.OpenDolt(Project);
        using var command = new MySqlCommand(query, connection);
        return command.ExecuteScalar();
    }

    /// <summary>Produces invariant fixture IDs with an ordinal SQL sort order.</summary>
    private static string Key(int row) => $"row-{row.ToString("D3", CultureInfo.InvariantCulture)}";

    /// <summary>Produces exactly 128 ASCII bytes per row and data version.</summary>
    private static string Payload(int row, int version)
    {
        var versionTag = version.ToString(CultureInfo.InvariantCulture);
        return Digest($"B10/{Key(row)}/{versionTag}/first") + Digest($"B10/{Key(row)}/{versionTag}/second");
    }

    /// <summary>Hashes stable UTF-8 inputs or observations without including connection details.</summary>
    internal static string Digest(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
