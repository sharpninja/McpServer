using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Checks complete migration-audit payload and receipt membership on durable isolated stores.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B8, FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains,
/// TR-MCP-FEDERATION-014 and TEST-MCP-235. Exercises 100 TODO audit entries and 20 generic entries.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task006NativeAuditBackfillTests(ITestOutputHelper output)
{
    /// <summary>Requires each original event and payload hash, and resends unchanged IDs without duplicate data.</summary>
    /// <param name="missingReceipt">Whether the first exchange omits one of the 120 required receipts.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeMigrationAuditVerificationRequiresEveryExactReceipt(bool missingReceipt)
    {
        var stores = Phase0Task006NativeSql.OpenOwnedStores();
        string originalPath;
        using (var legacy = stores.OpenLocal("legacyaudit", create: true))
        {
            originalPath = legacy.DataSource;
            CreateEventTable(legacy);
            using var transaction = legacy.BeginTransaction();
            for (var sequence = 1; sequence <= 120; sequence++)
            {
                var domain = sequence <= 100 ? "todo" : "generic";
                var identity = $"LA/audit/{sequence.ToString("D3", CultureInfo.InvariantCulture)}";
                var payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    eventId = identity, domain, sequence, text = "Historical form café 文", source = "legacy-snapshot"
                });
                InsertEvent(legacy, transaction, new AuditEvent(identity, domain, payload, Hash(payload)));
            }

            transaction.Commit();
        }

        using var original = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = originalPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ConnectionString);
        original.Open();
        var required = ReadEvents(original);
        Assert.Equal(100, required.Count(item => item.Domain == "todo"));
        Assert.Equal(20, required.Count(item => item.Domain == "generic"));
        Assert.Equal(120, required.Select(item => (item.Identity, item.PayloadSha256)).Distinct().Count());
        Assert.All(required, item => Assert.Equal(item.PayloadSha256, Hash(item.Payload)));

        string outboxPath;
        using (var outbox = stores.OpenLocal("auditoutbox", create: true))
        {
            outboxPath = outbox.DataSource;
            CreateEventTable(outbox);
            CopyEvents(outbox, required);
        }

        var pending = ReadByName(stores, "auditoutbox");
        Assert.Equal(Serialize(required), Serialize(pending));
        string hubPath;
        using (var hub = stores.OpenLocal("audithub", create: true))
        {
            hubPath = hub.DataSource;
            CreateEventTable(hub);
            Phase0Task004NativeStateStore.Execute(hub, "CREATE TABLE command_replay (event_id TEXT PRIMARY KEY)");
            CopyEvents(hub, missingReceipt ? pending[..^1] : pending);
        }

        var initial = ReadByName(stores, "audithub");
        Assert.Equal(missingReceipt ? 119 : 120, initial.Length);
        Assert.Equal(!missingReceipt, Verify(required, initial));
        if (missingReceipt)
        {
            var absent = Assert.Single(required, candidate => !initial.Any(item =>
                item.Identity == candidate.Identity && item.PayloadSha256 == candidate.PayloadSha256));
            Assert.Equal("LA/audit/120", absent.Identity);
            Assert.Equal("generic", absent.Domain);
        }

        using (var hub = stores.OpenLocal("audithub"))
        {
            CopyEvents(hub, pending);
            CopyEvents(hub, pending);
        }

        var received = ReadByName(stores, "audithub");
        Assert.True(Verify(required, received));
        Assert.Equal(120, received.Length);
        Assert.Equal(Serialize(required), Serialize(received));
        Assert.Equal(Serialize(required), Serialize(ReadEvents(original)));
        long replayedCommands;
        using (var observer = stores.OpenLocal("audithub"))
        using (var replay = Phase0Task004NativeStateStore.Command(observer, "SELECT COUNT(*) FROM command_replay"))
        {
            replayedCommands = Assert.IsType<long>(replay.ExecuteScalar());
            Assert.Equal(0L, replayedCommands);
        }

        original.Close();
        var receiptRoot = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK006_EVIDENCE_ROOT");
        Assert.False(string.IsNullOrWhiteSpace(receiptRoot));
        Assert.True(Path.IsPathFullyQualified(receiptRoot));
        var evidence = Directory.CreateDirectory(Path.Combine(receiptRoot, "b8-audit-" + Guid.NewGuid().ToString("N")));
        var copies = new[] { Retain(originalPath, evidence.FullName, "original.sqlite"),
            Retain(outboxPath, evidence.FullName, "outbox.sqlite"), Retain(hubPath, evidence.FullName, "hub.sqlite") };
        output.WriteLine(JsonSerializer.Serialize(new { original = required, firstReceipt = initial.Select(x => new { x.Identity, x.PayloadSha256 }),
            reopened = received.Select(x => new { x.Identity, x.PayloadSha256 }), files = copies, replayedCommands }));
    }

    /// <summary>Creates an exact identity, domain, payload and hash envelope.</summary>
    /// <param name="connection">The owned source, outbox or hub database.</param>
    private static void CreateEventTable(SqliteConnection connection) =>
        Phase0Task004NativeStateStore.Execute(connection, """
            CREATE TABLE audit_event (id TEXT PRIMARY KEY, domain TEXT NOT NULL, payload BLOB NOT NULL, payload_sha256 TEXT NOT NULL);
            """);

    /// <summary>Copies the original immutable envelopes with their original identities.</summary>
    /// <param name="destination">The isolated destination store.</param>
    /// <param name="events">The actual ordered source envelopes to deliver.</param>
    private static void CopyEvents(SqliteConnection destination, IEnumerable<AuditEvent> events)
    {
        using var transaction = destination.BeginTransaction();
        foreach (var item in events)
        {
            InsertEvent(destination, transaction, item);
        }

        transaction.Commit();
    }

    /// <summary>Writes an original envelope without replacing any existing receipt.</summary>
    /// <param name="destination">The isolated destination store.</param>
    /// <param name="transaction">The destination's current transaction.</param>
    /// <param name="item">The original exact identity and typed payload.</param>
    private static void InsertEvent(SqliteConnection destination, SqliteTransaction transaction, AuditEvent item)
    {
        using var command = destination.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO audit_event (id,domain,payload,payload_sha256) VALUES ($id,$domain,$payload,$sha)
            ON CONFLICT(id) DO NOTHING
            """;
        command.Parameters.AddWithValue("$id", item.Identity);
        command.Parameters.AddWithValue("$domain", item.Domain);
        command.Parameters.AddWithValue("$payload", item.Payload);
        command.Parameters.AddWithValue("$sha", item.PayloadSha256);
        command.ExecuteNonQuery();
    }

    /// <summary>Opens a separate reader after the copying connection has closed.</summary>
    /// <param name="stores">The isolated fixture store factory.</param>
    /// <param name="name">The captured source, outbox or hub database suffix.</param>
    /// <returns>Complete exact native observations.</returns>
    private static AuditEvent[] ReadByName(Phase0Task004NativeStateStore stores, string name)
    {
        using var connection = stores.OpenLocal(name);
        return ReadEvents(connection);
    }

    /// <summary>Reads all original or delivered typed rows in native ordinal order.</summary>
    /// <param name="connection">The independent SQLite connection.</param>
    /// <returns>Actual identifiers, domains, bytes and receipt hashes.</returns>
    private static AuditEvent[] ReadEvents(SqliteConnection connection)
    {
        using var command = Phase0Task004NativeStateStore.Command(connection,
            "SELECT id,domain,payload,payload_sha256 FROM audit_event ORDER BY id");
        using var data = command.ExecuteReader();
        var result = new List<AuditEvent>();
        while (data.Read())
        {
            result.Add(new AuditEvent(data.GetString(0), data.GetString(1), data.GetFieldValue<byte[]>(2), data.GetString(3)));
        }

        return result.ToArray();
    }

    /// <summary>Verifies every required member by original ID, hash, domain and complete typed bytes.</summary>
    /// <param name="original">The independently read immutable source set.</param>
    /// <param name="receipts">The separately read complete destination set.</param>
    /// <returns>Whether the exact set and payload bytes match.</returns>
    private static bool Verify(AuditEvent[] original, AuditEvent[] receipts) =>
        original.Length == receipts.Length && Serialize(original) == Serialize(receipts);

    /// <summary>Encodes exact ordered typed envelopes and preserves binary payloads in Base64.</summary>
    /// <param name="events">The ordered observed native set.</param>
    /// <returns>Canonical test encoding.</returns>
    private static string Serialize(AuditEvent[] events) => JsonSerializer.Serialize(events);

    /// <summary>Copies and verifies a closed native store for independent review.</summary>
    /// <param name="source">The retained original database file.</param>
    /// <param name="directory">The isolated evidence directory.</param>
    /// <param name="name">The copy filename.</param>
    /// <returns>Copy path and verified byte digest.</returns>
    private static RetainedFile Retain(string source, string directory, string name)
    {
        var path = Path.Combine(directory, name);
        File.Copy(source, path);
        var hash = Hash(File.ReadAllBytes(source));
        Assert.Equal(hash, Hash(File.ReadAllBytes(path)));
        return new RetainedFile(path, hash);
    }

    /// <summary>Hashes the exact source payload or database bytes.</summary>
    /// <param name="bytes">The unaltered byte sequence.</param>
    /// <returns>Canonical uppercase SHA-256 hex.</returns>
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>Verified native evidence file and its exact digest.</summary>
    /// <param name="Path">Retained path.</param>
    /// <param name="Sha256">Verified SHA-256.</param>
    private sealed record RetainedFile(string Path, string Sha256);

    /// <summary>Exact historical audit envelope.</summary>
    /// <param name="Identity">Globally distinct original event identity.</param>
    /// <param name="Domain">Legacy TODO or generic audit domain.</param>
    /// <param name="Payload">Original historical payload bytes.</param>
    /// <param name="PayloadSha256">SHA-256 of the exact payload.</param>
    private sealed record AuditEvent(string Identity, string Domain, byte[] Payload, string PayloadSha256);
}