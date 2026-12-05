using Microsoft.EntityFrameworkCore;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase1;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase1;

/// <summary>Observes real Dolt key equality and startup behavior through the application entry points.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected and ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Independent SQL witnesses verify fixture shape before operations.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationMigrations")]
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class DoltPhase1KeyDriftBindingTests
{
    /// <summary>Uses a case-insensitive generated key to distinguish a guard refusal from a database duplicate.</summary>
    [Fact]
    public Task DoltDomainWrite_ChangedApplicableKeyCollationRefusesBeforeDml()
        => CheckProductWriteAsync(caseInsensitive: true, changesKey: true);

    /// <summary>Proves the equivalent case-distinct write and an unrelated edit on the drifted key.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public Task DoltDomainWrite_CompatibleKeyEffectsPersist(bool caseInsensitive, bool changesKey)
        => CheckProductWriteAsync(caseInsensitive, changesKey);

    /// <summary>Runs the same product key cases and assertions established against the scripted test store.</summary>
    private static async Task CheckProductWriteAsync(bool caseInsensitive, bool changesKey)
    {
        using var probe = new DoltNativeMigrationProbe();
        probe.PrepareProductCollationWitness(caseInsensitive);
        var before = probe.ReadCorrectionState();
        var collation = probe.ReadProductKeyCollation();
        var attemptedWrites = probe.AttemptedKeyDriftWrites;
        var code = await probe.WriteProductCollationWitnessAsync(changesKey);
        DoltPhase1CorrectionContract.AssertProductKeyCollation(
            before, probe.ReadCorrectionState(), code, collation, caseInsensitive, changesKey);
        if (caseInsensitive && changesKey)
            Assert.Equal(attemptedWrites, probe.AttemptedKeyDriftWrites);
    }
}

/// <summary>Proves that native Dolt startup verifies owned baseline keys before schema2.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
[Trait("Category", "Integration")]
[Trait("Category", "FederationMigrations")]
[Collection(DoltNativeCatalogCollection.Name)]
public sealed class DoltPhase1StartupKeyDriftBindingTests
{
    /// <summary>Proves the original generated column stays present while startup refuses its missing index.</summary>
    [Fact]
    public void DoltStandaloneStartup_MissingGeneratedIndexRefusesBeforeSchema2()
    {
        using var probe = new DoltNativeMigrationProbe();
        DoltMigrationContract.PrepareStartupWitness(probe);
        probe.RemoveBaselineProductIndex();
        var schema = probe.ReadBaselineKeySchema();
        Assert.Contains("__Phase0ActiveKey", schema[0], StringComparison.Ordinal);
        Assert.DoesNotContain("IX_Products_Key", schema[0], StringComparison.Ordinal);
        CheckStartupRefusal(probe, schema, "mapped unique key");
    }

    /// <summary>Proves standalone startup refuses a real changed foreign-key action before schema2.</summary>
    [Fact]
    public void DoltStandaloneStartup_ChangedBaselineForeignKeyActionRefusesBeforeSchema2()
    {
        using var probe = new DoltNativeMigrationProbe();
        DoltMigrationContract.PrepareStartupWitness(probe);
        probe.ReplaceBaselineSessionReference(cascade: true);
        var schema = probe.ReadBaselineKeySchema();
        Assert.Contains("FK_EquivalentSessionCorrection", schema[1], StringComparison.Ordinal);
        Assert.Contains("ON DELETE CASCADE", schema[1], StringComparison.Ordinal);
        CheckStartupRefusal(probe, schema, "Foreign key SessionLogTurns");
    }

    /// <summary>Observes schema2 on normal ownership and a historically renamed but equivalent baseline FK.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DoltStandaloneStartup_EquivalentBaselineKeysAllowSchema2(bool renamed)
    {
        using var probe = new DoltNativeMigrationProbe();
        DoltMigrationContract.PrepareStartupWitness(probe);
        if (renamed)
        {
            probe.ReplaceBaselineSessionReference(cascade: false);
            Assert.Contains("FK_EquivalentSessionCorrection", probe.ReadBaselineKeySchema()[1], StringComparison.Ordinal);
        }

        var before = probe.ReadCorrectionState();
        var outcome = probe.Start("http", "standalone", autoMigrate: true).Outcome;
        DoltPhase1CorrectionContract.AssertBaselineKeyUpgrade(before, probe.ReadCorrectionState(), outcome);
    }

    /// <summary>Compares the production startup outcome and independently read migration side effects.</summary>
    private static void CheckStartupRefusal(DoltNativeMigrationProbe probe, string[] schemaBefore, string diagnostic)
    {
        var before = probe.ReadCorrectionState();
        var attemptedWrites = probe.AttemptedKeyDriftWrites;
        var outcome = probe.Start("http", "standalone", autoMigrate: true).Outcome;
        DoltPhase1CorrectionContract.AssertBaselineKeyRefusal(before, probe.ReadCorrectionState(), outcome,
            probe.LastDriftReason ?? string.Empty, diagnostic, schemaBefore, probe.ReadBaselineKeySchema(),
            probe.AttemptedKeyDriftWrites - attemptedWrites);
    }
}

/// <summary>Adds independent baseline key fixtures and write observations to the disposable native catalog.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected and ac-DoltBaselineAndUpgrade;
/// TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal sealed partial class DoltNativeMigrationProbe
{
    /// <summary>Records submitted commands independently of the existing executed migration write counter.</summary>
    internal int AttemptedKeyDriftWrites => _observer.AttemptedWrites;

    /// <summary>Seeds the original row and case-distinct witness before independently changing key collation.</summary>
    internal void PrepareProductCollationWitness(bool caseInsensitive)
    {
        Assert.Equal(DoltMigrationOutcome.Succeeded, Apply(1));
        using (var context = OpenContext())
        {
            context.Workspaces.Add(new WorkspaceEntity
            {
                WorkspaceId = Workspace, WorkspacePath = Workspace,
                DateTimeCreated = DateTimeOffset.UnixEpoch, DateTimeModified = DateTimeOffset.UnixEpoch,
            });
            context.SaveChanges();
            context.Products.Add(new ProductEntity { Key = "original", Name = "Original name", OwnerWorkspaceId = Workspace });
            context.SaveChanges();
            context.Products.Add(new ProductEntity { Key = "Collision", Name = "Existing name", OwnerWorkspaceId = Workspace });
            context.SaveChanges();
        }

        using var connection = Open(ConnectionString);
        if (caseInsensitive)
        {
            Execute(connection, "DROP INDEX IX_Products_Key ON Products");
            Execute(connection, "ALTER TABLE Products DROP COLUMN __Phase0ActiveKey");
            Execute(connection, """
                ALTER TABLE Products ADD COLUMN __Phase0ActiveKey VARCHAR(128)
                    CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci
                    GENERATED ALWAYS AS (CASE WHEN IsDeleted = 0 THEN `Key` ELSE NULL END) STORED
                """);
            Execute(connection, "CREATE UNIQUE INDEX IX_Products_Key ON Products (__Phase0ActiveKey)");
        }

        Execute(connection, "CALL DOLT_COMMIT('-Am', 'phase1 product collation witness')");
    }

    /// <summary>Reads the collation from the actual unique index column in the selected catalog.</summary>
    internal string ReadProductKeyCollation()
    {
        using var connection = Open(ConnectionString);
        return Assert.IsType<string>(Scalar(connection, """
            SELECT c.COLLATION_NAME
            FROM information_schema.COLUMNS c
            INNER JOIN information_schema.STATISTICS i ON i.TABLE_SCHEMA = c.TABLE_SCHEMA
                AND i.TABLE_NAME = c.TABLE_NAME AND i.COLUMN_NAME = c.COLUMN_NAME
            WHERE c.TABLE_SCHEMA = DATABASE() AND c.TABLE_NAME = 'Products' AND c.COLUMN_NAME = '__Phase0ActiveKey'
                AND i.INDEX_NAME = 'IX_Products_Key' AND i.NON_UNIQUE = 0
            """));
    }

    /// <summary>Attempts the ordinary application save of either the competing key or the unrelated name.</summary>
    internal async Task<string?> WriteProductCollationWitnessAsync(bool changesKey)
    {
        await using var context = OpenContext(observe: true);
        var token = TestContext.Current.CancellationToken;
        var product = await context.Products.SingleAsync(row => row.Key == "original", token);
        if (changesKey)
            product.Key = "collision";
        else
            product.Name = "Updated name";

        var error = await Record.ExceptionAsync(() => context.SaveChangesAsync(token));
        return error is null ? null : McpErrorClassifier.Classify(error).Code;
    }

    /// <summary>Removes only the generated uniqueness index from the owned schema1 catalog.</summary>
    internal void RemoveBaselineProductIndex()
    {
        using var connection = Open(ConnectionString);
        Execute(connection, "DROP INDEX IX_Products_Key ON Products");
    }

    /// <summary>Rebinds the exact columns under a different name with a selected referential action.</summary>
    internal void ReplaceBaselineSessionReference(bool cascade)
    {
        using var connection = Open(ConnectionString);
        Execute(connection, "ALTER TABLE SessionLogTurns DROP FOREIGN KEY FK_SessionLogTurns_SessionLogs_SessionLogId");
        var action = cascade ? "CASCADE" : "RESTRICT";
        Execute(connection, $"""
            ALTER TABLE SessionLogTurns ADD CONSTRAINT FK_EquivalentSessionCorrection
                FOREIGN KEY (SessionLogId) REFERENCES SessionLogs (Id) ON DELETE {action}
            """);
    }

    /// <summary>Reads the actual SQL definitions for the baseline keys and the schema2 index target.</summary>
    internal string[] ReadBaselineKeySchema()
    {
        using var connection = Open(ConnectionString);
        return [ReadDefinition("Products"), ReadDefinition("SessionLogTurns"), ReadDefinition("SessionLogs")];

        string ReadDefinition(string table)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SHOW CREATE TABLE " + table;
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            return reader.GetString(1);
        }
    }
}
