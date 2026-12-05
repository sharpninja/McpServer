using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySqlConnector;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase1;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Binds correction evidence to fresh native Dolt catalogs and the standard domain save path.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected and ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationMigrations")]
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class DoltPhase1CorrectionBindingTests
{
    /// <summary>Uses normal tracked saves and the application error classifier on the production EF model.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
    /// Tests semantic foreign-key equivalence and the generated key of a real Products update.</remarks>
    [Theory]
    [InlineData("compatible")]
    [InlineData("changed-foreign-key-action")]
    [InlineData("extra-unique-index")]
    [InlineData("missing-mapped-unique-index")]
    [InlineData("renamed-equivalent-foreign-key")]
    [InlineData("generated-unique-key-missing")]
    [InlineData("generated-unique-key-compatible")]
    [InlineData("generated-unique-key-unrelated-update")]
    public async Task DomainWritesRequireFaithfulConstraintEffects(string condition)
    {
        using var probe = new DoltNativeMigrationProbe();
        probe.SeedCorrectionDomain(condition);
        var before = probe.ReadCorrectionState();
        var errorCode = await probe.WriteCorrectionDomainAsync(condition);
        var after = probe.ReadCorrectionState();

        if (DoltPhase1CorrectionContract.ExpectedDomainRows(condition) is { } expected)
            DoltPhase1CorrectionContract.AssertCompatibleDomainWrite(before, after, errorCode, expected);
        else
        {
            DoltPhase1CorrectionContract.AssertDomainWriteRefused(before, after, errorCode);
        }
    }

}

/// <summary>Serializes cases that create and drop catalogs on the same native Dolt fixture.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected and ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DoltNativeCatalogCollection
{
    /// <summary>Names the shared native Dolt catalog fixture collection.</summary>
    internal const string Name = "Phase 1 native Dolt catalogs";
}

/// <summary>Binds baseline interruption and new migration drift cases to the production startup coordinator.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-DoltBaselineAndUpgrade, ac-UnsupportedSchemaRejected;
/// TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationMigrations")]
public sealed class DoltMigrationCorrectionBindingTests
{
    /// <summary>Cuts the real first migration after DDL and restarts through a new context.</summary>
    [Fact]
    public void InterruptedBaselineRetriesOrRefusesAnUnownedPartialCatalog()
    {
        using var probe = new DoltNativeMigrationProbe();
        var empty = probe.ReadCorrectionState();
        var initial = probe.StartInterruptedBaseline();
        var interrupted = probe.ReadCorrectionState();
        var retry = probe.Start("http", "standalone", autoMigrate: true).Outcome;
        DoltPhase1CorrectionContract.AssertInterruptedBaseline(empty, interrupted, probe.ReadCorrectionState(), initial, retry);
    }

    /// <summary>Changes a real catalog CHECK or default without changing the recorded migration prefix.</summary>
    [Theory]
    [InlineData("check", "Check constraint SessionLogs.CK_Phase1_Title")]
    [InlineData("column-default", "Default for Dolt column SessionLogs.Title")]
    public void MigrationRefusesConstraintDrift(string change, string expectedDiagnostic)
    {
        using var probe = new DoltNativeMigrationProbe();
        DoltMigrationContract.PrepareStartupWitness(probe);
        probe.ChangeMigrationConstraint(change);
        var before = probe.ReadCorrectionState();
        var outcome = probe.Start("http", "standalone", autoMigrate: true).Outcome;
        DoltPhase1CorrectionContract.AssertConstraintDriftRefused(before, probe.ReadCorrectionState(), outcome);
        Assert.Contains(expectedDiagnostic, probe.LastDriftReason, StringComparison.Ordinal);
    }
}

/// <summary>Extends the existing disposable fixture with independent constraint and working-set observations.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected, ac-DoltBaselineAndUpgrade,
/// ac-VersionedProjectNotMigratedAtStartup; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal sealed partial class DoltNativeMigrationProbe
{
    /// <summary>Prepares a committed production-model session with a dependent turn and an unrelated session.</summary>
    internal void SeedCorrectionDomain(string condition)
    {
        Assert.Equal(DoltMigrationOutcome.Succeeded, Apply(1));
        using var seed = OpenContext();
        seed.SessionLogs.AddRange(
            new SessionLogEntity { WorkspaceId = Workspace, SourceType = "CodeFixture", SessionId = "seed", Title = "original" },
            new SessionLogEntity { WorkspaceId = Workspace, SourceType = "CodeFixture", SessionId = "untouched", Title = "linked" });
        seed.SaveChanges();
        var session = seed.SessionLogs.Single(row => row.SessionId == "seed");
        seed.Set<SessionLogTurnEntity>().Add(new SessionLogTurnEntity
            { WorkspaceId = Workspace, SessionLogId = session.Id, RequestId = "turn" });
        seed.SaveChanges();

        if (condition.StartsWith("generated-unique-key-", StringComparison.Ordinal))
        {
            seed.Products.Add(new ProductEntity { Key = "original-key", Name = "Original name", OwnerWorkspaceId = Workspace });
            seed.SaveChanges();
        }

        using var connection = Open(ConnectionString);
        switch (condition)
        {
            case "renamed-equivalent-foreign-key":
                Execute(connection, "ALTER TABLE SessionLogTurns DROP FOREIGN KEY FK_SessionLogTurns_SessionLogs_SessionLogId");
                Execute(connection, """
                    ALTER TABLE SessionLogTurns ADD FOREIGN KEY (SessionLogId) REFERENCES SessionLogs(Id) ON DELETE RESTRICT
                    """);
                break;
            case "generated-unique-key-missing":
            case "generated-unique-key-unrelated-update":
                Execute(connection, "DROP INDEX IX_Products_Key ON Products");
                break;
            case "changed-foreign-key-action":
                Execute(connection, "ALTER TABLE SessionLogTurns DROP FOREIGN KEY FK_SessionLogTurns_SessionLogs_SessionLogId");
                Execute(connection, """
                    ALTER TABLE SessionLogTurns ADD CONSTRAINT FK_SessionLogTurns_SessionLogs_SessionLogId
                        FOREIGN KEY (SessionLogId) REFERENCES SessionLogs(Id) ON DELETE CASCADE
                    """);
                break;
            case "extra-unique-index":
                Execute(connection, "CREATE UNIQUE INDEX UX_Phase1Title ON SessionLogs(Title)");
                break;
            case "missing-mapped-unique-index":
                Execute(connection, "DROP INDEX IX_SessionLogs_WorkspaceId_SourceType_SessionId ON SessionLogs");
                break;
        }

        Execute(connection, "CALL DOLT_COMMIT('-Am', 'phase1 correction domain witness')");
    }

    /// <summary>Executes a normal async application context save, returning its shared service classification.</summary>
    internal async Task<string?> WriteCorrectionDomainAsync(string condition)
    {
        await using var context = OpenContext(observe: true);
        var token = TestContext.Current.CancellationToken;
        if (condition is "changed-foreign-key-action" or "renamed-equivalent-foreign-key")
        {
            var target = await context.SessionLogs.SingleAsync(row => row.SessionId == "untouched", token);
            var turn = await context.Set<SessionLogTurnEntity>().SingleAsync(row => row.RequestId == "turn", token);
            turn.SessionLogId = target.Id;
        }
        else if (condition.StartsWith("generated-unique-key-", StringComparison.Ordinal))
        {
            var product = await context.Products.SingleAsync(token);
            if (condition == "generated-unique-key-unrelated-update")
                product.Name = "Updated name";
            else
                product.Key = "updated-key";
        }
        else
        {
            var session = await context.SessionLogs.SingleAsync(row => row.SessionId == "seed", token);
            if (condition == "missing-mapped-unique-index")
                session.SourceType = "RenamedFixture";
            else
                session.Title = "updated";
        }

        var error = await Record.ExceptionAsync(() => context.SaveChangesAsync(token));
        return error is null ? null : McpErrorClassifier.Classify(error).Code;
    }

    /// <summary>Returns ordered physical rows and independent committed and working Dolt observations.</summary>
    internal DoltCorrectionState ReadCorrectionState()
    {
        using var connection = Open(ConnectionString);
        var tables = ReadStrings(connection, "SHOW FULL TABLES WHERE Table_type = 'BASE TABLE'")
            .Order(StringComparer.Ordinal).ToArray();
        var head = Assert.IsType<string>(Scalar(connection, "SELECT DOLT_HASHOF('HEAD')"));
        var working = Assert.IsType<string>(Scalar(connection, "SELECT DOLT_HASHOF_DB('WORKING')"));
        using var context = OpenContext();
        var history = context.Database.GetAppliedMigrations().Select(SchemaSuffix).ToArray();
        var rows = new List<string>();
        if (tables.Contains("SessionLogs", StringComparer.Ordinal))
        {
            rows.AddRange(ReadStrings(connection, "SELECT CONCAT(SessionId, '|', COALESCE(Title, '')) FROM SessionLogs ORDER BY SessionId"));
        }

        if (tables.Contains("SessionLogTurns", StringComparer.Ordinal))
        {
            rows.AddRange(ReadStrings(connection, """
                SELECT CONCAT(t.RequestId, '|', l.SessionId) FROM SessionLogTurns t
                INNER JOIN SessionLogs l ON l.Id = t.SessionLogId ORDER BY t.RequestId
                """));
        }

        if (tables.Contains("TodoItems", StringComparer.Ordinal))
            rows.AddRange(ReadStrings(connection, "SELECT CONCAT(Id, '|', Title) FROM TodoItems ORDER BY Id"));

        if (tables.Contains("Products", StringComparer.Ordinal))
            rows.AddRange(ReadStrings(connection, "SELECT CONCAT('product|', `Key`, '|', Name) FROM Products ORDER BY ProductId"));

        return new DoltCorrectionState(head, working, tables, history, [.. rows], _observer.Writes);
    }

    /// <summary>Cuts baseline SQL after successful DDL and before the executed history write.</summary>
    internal DoltMigrationOutcome StartInterruptedBaseline()
    {
        _observer.InterruptBaseline = true;
        return Start("http", "standalone", autoMigrate: true).Outcome;
    }

    /// <summary>Applies drift independently of EF on a known schema1 catalog.</summary>
    internal void ChangeMigrationConstraint(string change)
    {
        using var connection = Open(ConnectionString);
        Execute(connection, change switch
        {
            "check" => "ALTER TABLE SessionLogs ADD CONSTRAINT CK_Phase1_Title CHECK (Title IS NOT NULL)",
            "column-default" => "ALTER TABLE SessionLogs ALTER COLUMN Title SET DEFAULT 'unapproved'",
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        });
    }

    /// <summary>Executes a fixture-owned read-only statement returning a single ordered text column.</summary>
    private static string[] ReadStrings(MySqlConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
            values.Add(reader.GetString(0));

        return [.. values];
    }
}
