using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MySqlConnector;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Runs native SQL rollback, SQL commit and Dolt history checks and verifies retained publication captures.</summary>
/// <remarks>2026-11-26: FR-MCP-175 ac-SaveDoesNotPublish and FR-MCP-186 ac-DoltBaselineAndUpgrade,
/// TR-MCP-FEDERATION-002/013, TEST-MCP-223/234. 2026-12-04: Enroll the same disposable-fixture assertions on Windows and Linux under the existing criteria.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationProviders")]
public sealed partial class DoltCommitBoundaryTests(ITestOutputHelper output)
{
    /// <summary>Checks that ordinary EF SaveChanges preserves both history heads and the publication-intent store.</summary>
    [Fact]
    public void SaveChangesDoesNotCreateHistoryOrPublish()
    {
        using var probe = new Phase0Task002CommitProbe(output);
        Phase0StorageBoundaryContract.AssertSaveDoesNotPublish(probe);
    }

    /// <summary>Runs a fresh native database through one specified SQL and history boundary.</summary>
    [Theory]
    [InlineData("rollback")]
    [InlineData("sql-commit")]
    [InlineData("dolt-commit")]
    public void SqlAndDoltCommitsRemainSeparate(string outcome)
    {
        using var probe = new Phase0Task002CommitProbe(output);
        Phase0QueryTransactionContract.AssertTransaction(probe, outcome);
    }
}

/// <summary>Observes EF transaction state, native commit ancestry and an independent disposable publication peer.</summary>
/// <remarks>2026-11-26: FR-MCP-175 ac-SaveDoesNotPublish, FR-MCP-186 ac-DoltBaselineAndUpgrade,
/// TR-MCP-FEDERATION-002/013, TEST-MCP-223/234. No network remote is configured or contacted.
/// The peer is restored locally at the real measured C0 and is read only after seeding.</remarks>
internal sealed class Phase0Task002CommitProbe(ITestOutputHelper output) : IPhase0SaveProbe, IPhase0TransactionProbe, IDisposable
{
    private readonly FederationDoltContractStore store = new();
    private const string Peer = "published";
    private const string Ledger = "control";
    private string? database;
    private Phase0Task002NativeContext? transactionContext;
    private IDbContextTransaction? transaction;
    private SqliteConnection? controlAnchor;

    /// <inheritdoc/>
    public Phase0SaveObservation SaveDraft(string rowId, string title)
    {
        var when = new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.Zero).AddTicks(1234567);
        Seed([new Phase0FixtureRow(rowId, "seed", 12.3400m, when, null)]);
        var before = Observe();
        Assert.Equal(before.MainHead, before.RemoteHead);
        using (var context = store.OpenContext(Database()))
        {
            context.Rows.Single(row => row.Id == rowId).Title = title;
            context.SaveChanges();
        }

        var after = Observe();
        var stored = Assert.Single(after.Rows);
        // The unchanged storage assertion names the starting commit C0. Keep real hashes in the receipt.
        return new Phase0SaveObservation(
            after.MainHead == before.MainHead ? "C0" : after.MainHead,
            after.RemoteHead == before.MainHead ? "C0" : after.RemoteHead,
            stored.Id, stored.Title, after.PublicationIntents, after.History.Count - before.History.Count);
    }

    /// <inheritdoc/>
    public Phase0TransactionState Begin(IReadOnlyList<Phase0FixtureRow> seed)
    {
        Seed(seed);
        transactionContext = store.OpenContext(Database());
        transaction = transactionContext.Database.BeginTransaction();
        return Observe(transactionContext);
    }

    /// <inheritdoc/>
    public Phase0TransactionState Mutate()
    {
        var context = transactionContext ?? throw new InvalidOperationException("No open EF transaction.");
        context.Rows.Single(row => row.Id == "T1").Title = "edited";
        var removed = context.Rows.Single(row => row.Id == "T3");
        context.Rows.Remove(removed);
        context.Rows.Add(Phase0Task002NativeRow.FromFixture(removed.Observe() with { Id = "TX1", Title = "inserted" }));
        context.SaveChanges();
        return Observe(context);
    }

    /// <inheritdoc/>
    public Phase0TransactionState CompleteSql(bool commit)
    {
        var active = transaction ?? throw new InvalidOperationException("No open EF transaction.");
        if (commit)
            active.Commit();
        else
            active.Rollback();

        CloseTransaction();
        return Observe();
    }

    /// <inheritdoc/>
    public Phase0TransactionState CommitHistory()
    {
        using var connection = store.OpenDolt(Database());
        Phase0Task002BranchProbe.Commit(connection, "Explicit test history commit");
        return Observe();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        CloseTransaction();
        controlAnchor?.Dispose();
        controlAnchor = null;
    }

    /// <summary>Ends the EF transaction without closing the independent control witness.</summary>
    private void CloseTransaction()
    {
        transaction?.Dispose();
        transaction = null;
        transactionContext?.Dispose();
        transactionContext = null;
    }

    /// <summary>Creates independent durable stores, persists the seed via EF and clones its exact history.</summary>
    private void Seed(IReadOnlyList<Phase0FixtureRow> seed)
    {
        database = store.Create();
        using (var context = store.OpenContext(database))
        {
            context.Database.EnsureCreated();
            context.Rows.AddRange(seed.Select(Phase0Task002NativeRow.FromFixture));
            context.SaveChanges();
        }

        using (var connection = store.OpenDolt(database))
            Phase0Task002BranchProbe.Commit(connection, "C0");

        store.CloneDoltDatabase(database, Peer);
        controlAnchor = store.OpenLocal(Ledger);
        FederationDoltContractStore.Execute(controlAnchor, "CREATE TABLE publication_intents (id TEXT PRIMARY KEY NOT NULL)");
    }

    /// <summary>Reads tracked transaction-visible rows or independent working rows and all durable side effects.</summary>
    private Phase0TransactionState Observe(Phase0Task002NativeContext? current = null)
    {
        using var reopened = current is null ? store.OpenContext(Database()) : null;
        var context = current ?? reopened!;
        var rows = context.Rows.AsNoTracking().OrderBy(row => row.Id).AsEnumerable().Select(row => row.Observe()).ToArray();

        using var local = store.OpenDolt(Database());
        using var peer = store.OpenDolt(Peer);
        using var control = store.OpenLocal(Ledger);
        using var command = FederationDoltContractStore.Command(control, "SELECT id FROM publication_intents ORDER BY id");
        using var reader = command.ExecuteReader();
        var intents = new List<string>();
        while (reader.Read())
            intents.Add(reader.GetString(0));

        var observation = new Phase0TransactionState(rows, ReadHead(local), ReadHead(peer), ReadHistory(local), intents);
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(observation));
        return observation;
    }

    /// <summary>Reads every reachable commit and its ordered native parents from independent Dolt system tables.</summary>
    private static Phase0HistoryPoint[] ReadHistory(MySqlConnection local)
    {
        const string query = """
            SELECT l.commit_hash, a.parent_hash
            FROM dolt_log l LEFT JOIN dolt_commit_ancestors a ON l.commit_hash = a.commit_hash
            ORDER BY l.commit_hash, a.parent_index
            """;
        using var command = new MySqlCommand(query, local);
        using var reader = command.ExecuteReader();
        var parentsByCommit = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var hash = reader.GetString(0);
            if (!parentsByCommit.TryGetValue(hash, out var parents))
            {
                parents = [];
                parentsByCommit.Add(hash, parents);
            }

            if (!reader.IsDBNull(1) && !string.IsNullOrEmpty(reader.GetString(1)))
                parents.Add(reader.GetString(1));
        }

        return parentsByCommit.Select(pair => new Phase0HistoryPoint(pair.Key, pair.Value)).ToArray();
    }

    /// <summary>Gets the actual main ref from an independent SQL session.</summary>
    private static string ReadHead(MySqlConnection connection)
        => (string?)FederationDoltContractStore.Scalar(connection, "SELECT DOLT_HASHOF('main')")
            ?? throw new InvalidOperationException("The Dolt fixture main ref was not found.");

    /// <summary>Requires the native setup before any mutation or observation.</summary>
    private string Database() => database ?? throw new InvalidOperationException("The seeded database has not been opened.");
}