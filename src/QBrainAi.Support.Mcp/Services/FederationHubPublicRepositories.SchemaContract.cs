using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

internal sealed partial class FederationHubPublicRepositories
{
    /// <summary>Applies one installed migration on the protected hub schema ref after the contract gate admits it.</summary>
    /// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-ContractBlockedUntilLocalBranchesAttested,
    /// TR-MCP-FEDERATION-013 and TEST-MCP-234. The ref starts at the designated expand commit. Both schema
    /// and migration history are committed together. A verified same-operation commit can be read back after interruption.</remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification =
        "The federation server ships the retained McpDbContext and authored Dolt migrations.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification =
        "The federation server uses EF Core relational migrations on the JIT host.")]
    internal async Task<string> ApplySchemaContractAsync(FederationSchemaContractTarget target, CancellationToken cancellationToken)
    {
        if (!_schemaReleases.TryGetValue(target.ProjectId, out var expand) || expand.Head != target.ExpandHead ||
            !FederationSchemaReleaseProof.IsIdentity(target.TargetSchemaVersion, target.ExpandHead, target.MigrationId) ||
            target.TargetSchemaVersion == expand.Version)
            throw new FederationHistoryException("maintenance_not_ready");

        const string main = "main";
        var branch = FederationBranchLifecycleService.SchemaMaintenanceRefPrefix + target.TargetSchemaVersion;
        await using var authority = CreatePublicConnection(target.ProjectId, main);
        await authority.OpenAsync(cancellationToken).ConfigureAwait(false);
        var expandRef = FederationBranchLifecycleService.SchemaMaintenanceRefPrefix + expand.Version;
        if (await ContractScalarAsync(authority, "SELECT hash FROM dolt_branches WHERE name = @name", "@name", expandRef,
                cancellationToken).ConfigureAwait(false) is not string pin || pin != target.ExpandHead)
            throw new FederationHistoryException("maintenance_not_ready");

        var options = new DbContextOptionsBuilder<McpDbContext>();
        var connection = new MySqlConnectionStringBuilder(authority.ConnectionString) { Database = authority.Database.Split('/')[0] + "/" + branch };
        McpDatabaseProviderFactory.Configure(options, McpDatabaseProviderFactory.CreateOptions("dolt", connection.ConnectionString));
        await using var database = new McpDbContext(options.Options);
        if (!database.Database.GetMigrations().Contains(target.MigrationId, StringComparer.Ordinal))
            throw new FederationHistoryException("maintenance_not_ready");

        if (await ContractScalarAsync(authority, "SELECT hash FROM dolt_branches WHERE name = @name", "@name", branch,
                cancellationToken).ConfigureAwait(false) is null)
        {
            await using var create = authority.CreateCommand();
            create.CommandText = "CALL DOLT_BRANCH(@name, @pin)";
            create.Parameters.AddWithValue("@name", branch);
            create.Parameters.AddWithValue("@pin", target.ExpandHead);
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await database.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var native = (MySqlConnection)database.Database.GetDbConnection();
        var state = await FederationHistorySql.ReadStateAsync(native, cancellationToken).ConfigureAwait(false);
        var message = $"federation contract {target.HubEpoch:N}/{target.MaintenanceEpoch:N}";
        if (state.Dirty)
            throw new FederationHistoryException("maintenance_not_ready");

        if (state.Head == target.ExpandHead)
        {
            var pending = (await database.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault();
            if (pending != target.MigrationId)
                throw new FederationHistoryException("maintenance_not_ready");

            await database.Database.MigrateAsync(target.MigrationId, cancellationToken).ConfigureAwait(false);
            await ContractScalarAsync(native, "CALL DOLT_COMMIT('-Am', @message)", "@message", message, cancellationToken)
                .ConfigureAwait(false);
            state = await FederationHistorySql.ReadStateAsync(native, cancellationToken).ConfigureAwait(false);
        }

        var committedMessage = await ContractScalarAsync(native, "SELECT message FROM dolt_commits WHERE commit_hash = @head",
            "@head", state.Head, cancellationToken).ConfigureAwait(false);
        var parent = await ContractScalarAsync(native,
            "SELECT MIN(parent_hash) FROM dolt_commit_ancestors WHERE commit_hash = @head HAVING COUNT(*) = 1",
            "@head", state.Head, cancellationToken).ConfigureAwait(false);
        var release = new FederationSchemaRelease(target.ProjectId, branch, target.HubEpoch, state.Head,
            target.TargetSchemaVersion, state.Head, target.MigrationId);
        if (state.Dirty || !Equals(committedMessage, message) || !Equals(parent, target.ExpandHead) ||
            !await FederationSchemaReleaseProof.MatchesTargetAsync(native, release, cancellationToken).ConfigureAwait(false))
            throw new FederationHistoryException("maintenance_not_ready");

        return state.Head;
    }

    /// <summary>Runs a parameterized Dolt metadata read or a controlled native commit.</summary>
    private static async Task<object?> ContractScalarAsync(MySqlConnection connection, string sql, string parameter, string value,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue(parameter, value);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }
}
