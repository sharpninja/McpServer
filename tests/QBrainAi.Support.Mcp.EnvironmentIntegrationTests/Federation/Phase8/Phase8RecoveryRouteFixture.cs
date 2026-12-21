using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Storage.Database;
using Contract = QBrainAi.Support.Mcp.Tests.Federation.Phase8.Phase8FullProjectRecoveryContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Hosts the durable route and write boundary of the isolated Phase 8 recovery rehearsal.</summary>
/// <remarks>2026-12-21: FR-MCP-187, TR-MCP-FEDERATION-014 and TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains.
/// Both controls use the real native archive verification before the isolated route switch.</remarks>
internal sealed class Phase8RecoveryRouteFixture(string catalogPath, FederationProjectRoute source, FederationProjectRoute restored)
{
    /// <summary>Sets up an independent durable route pointing to the original admitted fixture.</summary>
    internal async Task InitializeAsync(string sourceHead, CancellationToken token)
    {
        await using var catalog = await OpenAsync(token);
        await using var command = catalog.CreateCommand();
        command.CommandText = """
            CREATE TABLE fixture_route (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                destination TEXT NOT NULL,
                head TEXT NOT NULL,
                generation INTEGER NOT NULL);
            INSERT INTO fixture_route VALUES (1, 'source', $head, 1);
            """;
        command.Parameters.AddWithValue("$head", sourceHead);
        await command.ExecuteNonQueryAsync(token);
    }

    /// <summary>Runs native verification and then atomically switches only the original fixture route.</summary>
    internal async Task AdmitAsync(Func<Task<FederationRecoveryArchiveReceipt>> verify, CancellationToken token)
    {
        var initial = await ReadRouteAsync(token);
        var verified = await verify();
        var restoredHead = Assert.Single(verified.Branches, branch => branch.Branch == restored.Branch).Head;
        await using var catalog = await OpenAsync(token);
        await using var change = catalog.CreateCommand();
        change.CommandText = """
            UPDATE fixture_route SET destination = 'restored', head = $verified, generation = generation + 1
            WHERE id = 1 AND destination = 'source' AND head = $head AND generation = $generation;
            """;
        change.Parameters.AddWithValue("$verified", restoredHead);
        change.Parameters.AddWithValue("$head", initial.Head);
        change.Parameters.AddWithValue("$generation", initial.Generation);
        Assert.Equal(1, await change.ExecuteNonQueryAsync(token));
    }

    /// <summary>Reopens the separate catalog and observes the persisted route rather than retaining the attempted value.</summary>
    internal async Task<(string Destination, string Head, long Generation)> ReadRouteAsync(CancellationToken token)
    {
        await using var catalog = await OpenAsync(token);
        await using var command = catalog.CreateCommand();
        command.CommandText = "SELECT destination, head, generation FROM fixture_route WHERE id = 1";
        await using var row = await command.ExecuteReaderAsync(token);
        Assert.True(await row.ReadAsync(token));
        return (row.GetString(0), row.GetString(1), row.GetInt64(2));
    }

    /// <summary>Reads the active fixture and attempts writes through both named routes.</summary>
    internal async Task<Contract.RoutingBoundary> ObserveAsync(CancellationToken token)
    {
        var route = await ReadRouteAsync(token);
        await using var context = Resolve(route.Destination).CreateUntrackedContext();
        await context.Database.OpenConnectionAsync(token);
        await using var read = context.Database.GetDbConnection().CreateCommand();
        read.CommandText = "SELECT Title FROM TodoItems WHERE Id = 'TODO-7'";
        var value = Assert.IsType<string>(await read.ExecuteScalarAsync(token));
        return new(FormattableString.Invariant($"{route.Destination}:{route.Head}:{route.Generation}"), value,
            await TryWriteAsync("source", token), await TryWriteAsync("restored", token));
    }

    /// <summary>Attempts a genuine provider write only through the named route admitted by the durable fixture catalog.</summary>
    internal async Task<bool> TryWriteAsync(string destination, CancellationToken token)
    {
        var current = await ReadRouteAsync(token);
        if (current.Destination != destination)
            return false;

        await using var context = Resolve(destination).CreateUntrackedContext();
        await context.Database.OpenConnectionAsync(token);
        var database = context.Database.GetDbConnection();
        await using var rollback = await database.BeginTransactionAsync(token);
        await using var probe = database.CreateCommand();
        probe.Transaction = rollback;
        probe.CommandText = "UPDATE TodoItems SET Title = 'phase8 routing write probe' WHERE Id = 'TODO-7'";
        Assert.Equal(1, await probe.ExecuteNonQueryAsync(token));
        probe.CommandText = "SELECT Title FROM TodoItems WHERE Id = 'TODO-7'";
        Assert.Equal("phase8 routing write probe", await probe.ExecuteScalarAsync(token));
        await rollback.RollbackAsync(token);
        return true;
    }

    /// <summary>Resolves only the two known scratch routes in the rehearsal.</summary>
    private FederationProjectRoute Resolve(string destination) => destination switch
    {
        "source" => source,
        "restored" => restored,
        _ => throw new InvalidOperationException("Unknown fixture route."),
    };

    /// <summary>Opens the test-owned control catalog anew for each observation.</summary>
    private async Task<SqliteConnection> OpenAsync(CancellationToken token)
    {
        var options = new SqliteConnectionStringBuilder { DataSource = catalogPath, Pooling = false };
        var catalog = new SqliteConnection(options.ConnectionString);
        try
        {
            await catalog.OpenAsync(token);
            return catalog;
        }
        catch
        {
            await catalog.DisposeAsync();
            throw;
        }
    }
}
