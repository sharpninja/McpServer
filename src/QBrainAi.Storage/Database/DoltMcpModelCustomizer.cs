using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Applies Dolt-only model mappings proven by the native Phase 0 provider compatibility gate.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Preserve canonical values and the B1 index and temporal representations. Source: de7e5ab9 DoltFullModelBinding.</remarks>
internal class DoltMcpModelCustomizer(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
{
    /// <summary>Stores the slot role only when it participates in the active uniqueness constraint.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    internal const string EnabledRoleExpression = "CASE WHEN Enabled = 1 AND IsDeleted = 0 THEN Role ELSE NULL END";

    /// <summary>Stores the product key only when it participates in the active uniqueness constraint.</summary>
    /// <remarks>2026-12-05: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    internal const string ActiveProductKeyExpression = "CASE WHEN IsDeleted = 0 THEN `Key` ELSE NULL END";

    /// <inheritdoc/>
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        modelBuilder.Model.SetMaxIdentifierLength(128);
        base.Customize(modelBuilder, context);
        modelBuilder.HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_bin");
        // 2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.
        SelectEntities(modelBuilder);
        if (modelBuilder.Model.FindEntityType(typeof(SessionLogEntity)) is not null)
        {
            ApplyConditionalUniqueness(modelBuilder);
            // 2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
            // Schema2 adds the session-history lookup index without rewriting any stored row.
            modelBuilder.Entity<SessionLogEntity>().HasIndex(row => new { row.WorkspaceId, row.LastUpdated });
        }
        RenameLongIndexes(modelBuilder.Model);
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties()))
        {
            var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            var storeType = Type.GetTypeCode(type) switch
            {
                TypeCode.String => MapText(property),
                TypeCode.Boolean => "tinyint(1)",
                TypeCode.Int32 => "int",
                TypeCode.Int64 => "bigint",
                TypeCode.Double => "double",
                TypeCode.DateTime => "varchar(33)",
                _ when type == typeof(DateTimeOffset) => "varchar(33)",
                _ when type == typeof(byte[]) => "longblob",
                _ => throw new InvalidOperationException($"No approved Dolt mapping for {property.DeclaringType.Name}.{property.Name} ({type}).")
            };
            property.SetColumnType(storeType);
            if (type == typeof(DateTime))
                property.SetValueConverter(new DoltDateTimeConverter());
            if (type == typeof(DateTimeOffset))
                property.SetValueConverter(new DoltDateTimeOffsetConverter());
        }
    }

    /// <summary>Selects the entities belonging to this storage model before applying physical mappings.</summary>
    /// <remarks>2026-12-06: FR-MCP-184 ac-CloneOmitsSecrets; TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
    protected virtual void SelectEntities(ModelBuilder modelBuilder) { }

    /// <summary>Preserves the B1 filtered uniqueness behavior with Dolt's stored generated columns.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
    /// <param name="modelBuilder">The standalone Dolt model undergoing provider customization.</param>
    private static void ApplyConditionalUniqueness(ModelBuilder modelBuilder)
    {
        var slots = modelBuilder.Entity<BrainSlotDefinitionEntity>();
        var slotKey = slots.HasIndex(nameof(BrainSlotDefinitionEntity.WorkspaceId), nameof(BrainSlotDefinitionEntity.Role));
        slots.Metadata.RemoveIndex(slotKey.Metadata.Properties);
        slots.Property<string>("__Phase0EnabledRole").HasMaxLength(64)
            .HasComputedColumnSql(EnabledRoleExpression, stored: true);
        slots.HasIndex(nameof(BrainSlotDefinitionEntity.WorkspaceId), "__Phase0EnabledRole")
            .IsUnique().HasDatabaseName("IX_BrainSlotDefinitions_WorkspaceId_Role");

        var products = modelBuilder.Entity<ProductEntity>();
        var productKey = products.HasIndex(nameof(ProductEntity.Key));
        products.Metadata.RemoveIndex(productKey.Metadata.Properties);
        products.Property<string>("__Phase0ActiveKey").HasMaxLength(128)
            .HasComputedColumnSql(ActiveProductKeyExpression, stored: true);
        products.HasIndex("__Phase0ActiveKey").IsUnique().HasDatabaseName("IX_Products_Key");

        // A Dolt unique index already ignores the SQL NULL values excluded by the original filter.
        modelBuilder.Entity<TriageReportEntity>()
            .HasIndex(row => new { row.WorkspaceId, row.IdempotencyKey })
            .HasFilter(null);
    }

    /// <summary>Applies the approved 64-character identifier rule to the model's long index names.</summary>
    /// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
    private static void RenameLongIndexes(IMutableModel model)
    {
        foreach (var index in model.GetEntityTypes().SelectMany(entity => entity.GetDeclaredIndexes()))
        {
            var name = index.GetDatabaseName();
            if (name is null || name.Length <= 64)
                continue;

            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
            index.SetDatabaseName(name[..47] + "_" + digest[..16]);
        }
    }

    /// <summary>Applies the indexed-identity capacities using the actual EF property and its original index membership.</summary>
    private static string MapText(IMutableProperty property)
    {
        if (property.GetMaxLength() is { } limit)
            return $"varchar({limit})";
        if (property.DeclaringType is not IMutableEntityType entity ||
            !entity.GetIndexes().Any(index => index.Properties.Contains(property)))
            return "longtext";

        return (entity.GetTableName(), property.GetColumnName()) switch
        {
            (_, "WorkspaceId") => "varchar(1024)",
            ("AgentDefinitionModels", "AgentDefinitionId") => "varchar(64)",
            _ => "longtext"
        };
    }
}

/// <summary>Retains all seven fractional digits and DateTime Kind in the Dolt text column.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class DoltDateTimeConverter() : ValueConverter<DateTime, string>(
    value => value.ToString("O", CultureInfo.InvariantCulture),
    value => DateTime.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

/// <summary>Retains all seven fractional digits and the original offset in the Dolt text column.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class DoltDateTimeOffsetConverter() : ValueConverter<DateTimeOffset, string>(
    value => value.ToString("O", CultureInfo.InvariantCulture),
    value => DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None));
