using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Real Windows adapter for the unchanged ordered B6 retention oracle.</summary>
/// <remarks>
/// 2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// Shares the same native assertions through the platform owner.
/// 2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Native transfer and owned SQL are independently read.</remarks>
internal sealed class Phase0Task006WindowsRetentionProbe : IPhase0CandidateRetentionProbe
{
    private static readonly Guid ReviewId = Guid.Parse(Phase0ReviewTransportContract.ReviewId);
    private static readonly string[] labels = ["C0", "B1", "A1", "K1"];
    private static readonly string[] roles = ["base", "local", "incoming", "candidate"];
    private readonly IPhase0Task006RetentionStore local;
    private readonly IPhase0Task006RetentionStore remote;
    private readonly Phase0Task006ReviewTransport runner;
    private readonly string kind;
    private readonly string control;
    private readonly string other;
    private readonly string foreign;
    private readonly string remoteMain;
    private readonly Func<Task> transfer;
    private readonly Dictionary<string, string> hashes;
    private readonly List<object> frames;
    private readonly Func<IPhase0Task006RetentionStore, bool, Phase0RetainedObject, Phase0RetainedObject>? recover;
    private bool online;
    private int transfers;
    private int reopens;
    private int localGc;
    private int remoteGc;
    private int cleanup;

    /// <summary>Binds exact source pins, real stores and the fixture's authenticated transfer operation.</summary>
    internal Phase0Task006WindowsRetentionProbe(IPhase0Task006RetentionStore local,
        IPhase0Task006RetentionStore remote, Phase0Task006ReviewTransport runner, string kind,
        string control, string other, string foreign, IReadOnlyDictionary<string, string> pins, string remoteMain,
        Func<Task> transfer, List<object> frames,
        Func<IPhase0Task006RetentionStore, bool, Phase0RetainedObject, Phase0RetainedObject>? recover = null)
    {
        this.local = local;
        this.remote = remote;
        this.runner = runner;
        this.kind = kind;
        this.control = control;
        this.other = other;
        this.foreign = foreign;
        this.remoteMain = remoteMain;
        this.transfer = transfer;
        this.frames = frames;
        this.recover = recover;
        hashes = labels.Zip(roles.Select(role => pins[Phase0ReviewTransportContract.Ref(role)])).ToDictionary();
    }

    /// <inheritdoc />
    public void Prepare(string selector)
    {
        Assert.Equal(kind, selector);
        Assert.False(File.Exists(control));
        using var connection = OpenControl(create: true);
        using var schema = connection.CreateCommand();
        schema.CommandText = """
            CREATE TABLE review(id TEXT PRIMARY KEY, project TEXT NOT NULL, branch TEXT NOT NULL,
                base TEXT NOT NULL, local TEXT NOT NULL, incoming TEXT NOT NULL, candidate TEXT NOT NULL, state TEXT NOT NULL);
            CREATE TABLE authorized_resolution (review_id TEXT NOT NULL PRIMARY KEY REFERENCES review(id));
            INSERT INTO review VALUES($id, 'Atlas', 'main', $base, $local, $incoming, $candidate, 'needs_review');
            """;
        schema.Parameters.AddWithValue("$id", ReviewId.ToString());
        schema.Parameters.AddWithValue("$base", hashes["C0"]);
        schema.Parameters.AddWithValue("$local", hashes["B1"]);
        schema.Parameters.AddWithValue("$incoming", hashes["A1"]);
        schema.Parameters.AddWithValue("$candidate", hashes["K1"]);
        Assert.Equal(1, schema.ExecuteNonQuery());
    }

    /// <inheritdoc />
    public Phase0RetentionReview ReadReview()
    {
        using var connection = OpenControl(create: false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id,project,branch,base,local,incoming,candidate,state FROM review";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        var review = new Phase0RetentionReview(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2),
            Label(reader.GetString(3)), Label(reader.GetString(4)), Label(reader.GetString(5)), Label(reader.GetString(6)), reader.GetString(7));
        Assert.False(reader.Read());
        frames.Add(new { stage = "review", review });
        return review;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> ReadRefs(string side)
    {
        var refs = Reader(side).ReadRefs();
        frames.Add(new { stage = "refs", side, refs });
        if (side == "remote")
            Assert.All(refs.Keys, name => Assert.True(name == Phase0ReviewTransportContract.Main
                || roles.Select(Phase0ReviewTransportContract.Ref).Contains(name, StringComparer.Ordinal)));
        var prefix = "refs/heads/review/" + ReviewId + "/";
        return refs.Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => Label(pair.Value), StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public Phase0RetainedObject ReadObject(string side, string label)
    {
        var index = Array.IndexOf(labels, label);
        Assert.InRange(index, 0, labels.Length - 1);
        var reader = Reader(side);
        var branch = Phase0ReviewTransportContract.Ref(roles[index])["refs/heads/".Length..];
        var raw = reader.ReadObject(branch, kind);
        Assert.Equal(hashes[label], raw.Hash);
        frames.Add(new { stage = "rawObject", side, label, raw });
        if (kind == "schema" && label == "K1" && Assert.IsType<Phase0RetainedArtifact[]>(raw.Artifacts).Length == 0)
        {
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0CandidateRetentionContract.AssertObject(kind, label, hashes[label], raw));
            if (recover is not null)
            {
                raw = recover(Store(side), online, raw);
                frames.Add(new { stage = "reconstructedObject", side, label, recovered = raw });
            }
        }
        Phase0CandidateRetentionContract.AssertObject(kind, label, hashes[label], raw);
        return raw with { Hash = label };
    }

    /// <inheritdoc />
    public Phase0RetentionSafety ReadSafety()
    {
        var reader = Reader("local");
        var localObject = reader.ReadObject("main", kind);
        var publicObject = reader.ReadObject("public-view", kind);
        var protection = new List<object>();
        foreach (var branch in new[] { "main", "public-view", "feature" })
        {
            var roots = reader.Query(branch, "SELECT HASHOF('HEAD') AS head,DOLT_HASHOF_DB('HEAD') AS root,"
                + "DOLT_HASHOF_DB('STAGED') AS staged,DOLT_HASHOF_DB('WORKING') AS working");
            var history = reader.Query(branch, "SELECT commit_hash,message FROM dolt_log ORDER BY commit_hash");
            var rows = reader.Query(branch, "SELECT * FROM todos ORDER BY id");
            var status = reader.Query(branch, "SELECT table_name,CAST(staged AS CHAR) AS staged,status FROM dolt_status ORDER BY table_name");
            var notes = branch == "feature" ? reader.Query(branch, "SELECT note FROM feature_notes ORDER BY note") : [];
            if (branch == "feature")
            {
                Assert.Contains(notes, row => row[0] == "protected draft");
                Assert.Contains(history, row => row[0] == roots[0][0] && row[1] == "F1");
            }
            Assert.Empty(reader.Query(branch, "SELECT * FROM dolt_conflicts"));
            Assert.Empty(reader.Query(branch, "SELECT * FROM dolt_schema_conflicts"));
            Assert.Empty(reader.Query(branch, "SELECT * FROM dolt_constraint_violations"));
            protection.Add(new { branch, roots, history, rows, status, notes });
        }
        var otherState = ExternalState(other, "main");
        var foreignState = ExternalState(foreign, "review/foreign/candidate");
        var privateDefault = Reader("remote").Query("main", "SELECT HASHOF('HEAD') AS head,DOLT_HASHOF_DB('HEAD') AS root,"
            + "DOLT_HASHOF_DB('STAGED') AS staged,DOLT_HASHOF_DB('WORKING') AS working");
        Assert.Equal(remoteMain, Assert.Single(privateDefault)[0]);
        var fingerprint = Digest(JsonSerializer.Serialize(new { protection, otherState, foreignState, privateDefault }));
        var refs = reader.ReadRefs();
        Assert.Equal(hashes["B1"], localObject.Hash);
        Assert.Equal(hashes["A1"], publicObject.Hash);
        Assert.Matches("^[0-9a-v]{32}$", refs["refs/heads/feature"]);
        Assert.Contains("X0", otherState, StringComparison.Ordinal);
        return new(Label(localObject.Hash), Label(publicObject.Hash), "F1", "X0", localObject.Rows!, fingerprint, 0, 0);
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, int> ReadOverrides()
    {
        var flags = new Dictionary<string, int>();
        foreach (var (scope, side, sqlScope) in new[] { ("global", "local", "GLOBAL"), ("live", "local", "SESSION"), ("fresh", "remote", "SESSION") })
        {
            var values = Assert.Single(Reader(side).Query("main", $"SELECT @@{sqlScope}.dolt_transaction_commit AS automatic,"
                + $"@@{sqlScope}.dolt_allow_commit_conflicts AS allowConflicts,@@{sqlScope}.dolt_force_transaction_commit AS forceTransaction"));
            foreach (var (name, value) in new[] { "automatic", "allowConflicts", "forceTransaction" }.Zip(values))
                flags.Add(scope + "." + name, int.Parse(value!, System.Globalization.CultureInfo.InvariantCulture));
        }
        return flags;
    }

    /// <inheritdoc />
    public Phase0RetentionOperations ReadOperations() => new(transfers, reopens, localGc, remoteGc, cleanup, ObserveOwners());

    /// <inheritdoc />
    public void TransferRoundTrip()
    {
        Assert.False(online);
        transfer().GetAwaiter().GetResult();
        transfers++;
    }

    /// <inheritdoc />
    public void Reopen()
    {
        if (online) StopBoth();
        local.ReopenAsync().GetAwaiter().GetResult();
        try { remote.ReopenAsync().GetAwaiter().GetResult(); }
        catch { local.StopAsync().GetAwaiter().GetResult(); throw; }
        online = true;
        reopens++;
        frames.Add(new { stage = "reopen", reopens, local = local.Evidence.Last(), remote = remote.Evidence.Last() });
    }

    /// <inheritdoc />
    public void CollectBoth()
    {
        Assert.Equal(0, ObserveOwners());
        StopBoth();
        runner.BeginOfflineStockGc(local.Repository, remote.Repository);
        Collect(local);
        localGc++;
        Collect(remote);
        remoteGc++;

        void Collect(IPhase0Task006RetentionStore store)
        {
            using var exclusive = store.LeaseOffline();
            var result = runner.LocalAsync(store.Repository, "gc").GetAwaiter().GetResult();
            frames.Add(new { stage = "gc", store.Repository, result, owning = ObserveOwners() });
        }
    }

    /// <inheritdoc />
    public void AttemptUnresolvedCleanup()
    {
        using var connection = OpenControl(create: false);
        using var transaction = connection.BeginTransaction();
        using var query = connection.CreateCommand();
        query.Transaction = transaction;
        query.Parameters.AddWithValue("$id", ReviewId.ToString());
        query.CommandText = "SELECT COUNT(*) FROM authorized_resolution WHERE review_id=$id";
        var authorizations = Assert.IsType<long>(query.ExecuteScalar());
        Assert.Equal(0, authorizations);
        query.CommandText = "DELETE FROM review WHERE id=$id AND EXISTS (SELECT 1 FROM authorized_resolution WHERE review_id=$id)";
        var changed = query.ExecuteNonQuery();
        Assert.Equal(0, changed);
        transaction.Commit();
        Assert.Equal("needs_review", ReadReview().State);
        cleanup++;
        frames.Add(new { stage = "unresolvedCleanup", reviewId = ReviewId, authorizations, changed });
    }

    /// <summary>Reads that both exact owned stores have no candidate-owning native session.</summary>
    private int ObserveOwners() => local.ObserveOtherSessions() + remote.ObserveOtherSessions();

    /// <summary>Stops the precise two store epochs; no offline operation begins while an owner remains alive.</summary>
    private void StopBoth()
    {
        Assert.True(online);
        Assert.Equal(0, ObserveOwners());
        local.StopAsync().GetAwaiter().GetResult();
        remote.StopAsync().GetAwaiter().GetResult();
        online = false;
        frames.Add(new { stage = "stop", local = local.Evidence.Last(), remote = remote.Evidence.Last() });
    }

    /// <summary>Opens the durable named review record independently of native branch readers.</summary>
    private SqliteConnection OpenControl(bool create)
    {
        var built = new SqliteConnectionStringBuilder
        {
            DataSource = control, ForeignKeys = true, Pooling = false,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        };
        var connection = new SqliteConnection(built.ConnectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    /// <summary>Gets the physical store for the canonical local or remote observation.</summary>
    private IPhase0Task006RetentionStore Store(string side) => side switch
    {
        "local" => local,
        "remote" => remote,
        _ => throw new ArgumentOutOfRangeException(nameof(side))
    };

    /// <summary>Opens a fresh independent reader for the specified side and exact current lifecycle state.</summary>
    private Phase0Task006RetentionReadback Reader(string side) => new(Store(side), runner, online, frames);

    /// <summary>Translates a verified actual physical source hash to the unchanged canonical test's role.</summary>
    private string Label(string hash) => Assert.Single(hashes, pair => pair.Value == hash).Key;

    /// <summary>Reads the actual independent unrelated-project or foreign-review repository state.</summary>
    private string ExternalState(string repository, string branch)
    {
        var database = Path.GetFileName(repository);
        return runner.LocalAsync(repository, "sql", "-r", "csv", "-q",
            $"USE `{database}/{branch}`; SELECT HASHOF('HEAD'),DOLT_HASHOF_DB('HEAD'),DOLT_HASHOF_DB('WORKING');"
            + "SELECT commit_hash,message FROM dolt_log ORDER BY commit_hash; SELECT * FROM todos ORDER BY id;")
            .GetAwaiter().GetResult();
    }

    /// <summary>Computes a stable digest of the protected row, history and root observations.</summary>
    private static string Digest(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
}