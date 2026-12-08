using System.Collections.Immutable;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Approved portable fields on a project workspace root.</summary>
/// <remarks>2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-1/2/3; FR-MCP-187
/// ac-FullProjectRecoveryPreservesAllDomains; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed class FederationPortableWorkspace
{
    /// <summary>Canonical workspace table in the two role-specific models.</summary>
    internal const string TableName = "Workspaces";

    /// <summary>Immutable project discriminator in authored storage.</summary>
    public string WorkspaceId { get; set; } = string.Empty;

    /// <summary>Sanitized display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Sanitized marker prompt template.</summary>
    public string? PromptTemplate { get; set; }

    /// <summary>Sanitized status prompt override.</summary>
    public string? StatusPrompt { get; set; }

    /// <summary>Sanitized implementation prompt override.</summary>
    public string? ImplementPrompt { get; set; }

    /// <summary>Sanitized planning prompt override.</summary>
    public string? PlanPrompt { get; set; }

    /// <summary>Reads and sanitizes the exact approved projection inside the frozen snapshot.</summary>
    /// <param name="source">Frozen legacy provider.</param>
    /// <param name="table">Physical workspace table.</param>
    /// <param name="projection">Approved ordered columns.</param>
    /// <param name="workspaceId">Legacy scope discriminator.</param>
    /// <param name="sanitize">Configured text sanitizer.</param>
    /// <param name="cancellationToken">Cancels physical source reads.</param>
    /// <returns>A one-row portable projection with its original legacy routing key for seed mapping.</returns>
    /// <exception cref="InvalidOperationException">The workspace is missing, ambiguous or its sanitizer is unavailable.</exception>
    /// <remarks>2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-3; TEST-MCP-235.</remarks>
    internal static async Task<ImmutableArray<object?[]>> ReadAsync(
        FederationFrozenMigrationSource source, FederationMigrationTableName table,
        FederationMigrationProjection projection, string workspaceId, Func<string?, string?>? sanitize,
        CancellationToken cancellationToken)
    {
        if (sanitize is null)
            throw new InvalidOperationException("migration_verification_failed");
        var scope = new FederationMigrationSourceScope(nameof(WorkspaceId), workspaceId);
        object?[]? selected = null;
        await foreach (var row in source.ReadRowsAsync(table, projection.Columns, scope, cancellationToken).ConfigureAwait(false))
        {
            if (selected is not null)
                throw new InvalidOperationException("migration_verification_failed");

            for (var index = 0; index < row.Length; index++)
            {
                if (projection.Columns[index].Name != nameof(WorkspaceId) && row[index] is string text)
                    row[index] = sanitize(text);
            }
            selected = row;
        }

        return selected is null ? throw new InvalidOperationException("migration_verification_failed") : [selected];
    }
}
