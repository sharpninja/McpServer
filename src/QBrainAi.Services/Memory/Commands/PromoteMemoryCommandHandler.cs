using QBrainAi.Cqrs;
using QBrainAi.Support.Mcp.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>
/// FR-MCP-MEMORY-015 / TEST-MCP-MEMORY-015: Handles <see cref="PromoteMemoryCommand"/>.
/// </summary>
/// <remarks>2026-12-07: TASK-FEDPH2-011, TR-MCP-FEDERATION-011. Preserve local provenance
/// when an existing promote command creates a portable memory.</remarks>
public sealed class PromoteMemoryCommandHandler(DbContextOptions<McpDbContext> options, IServiceScopeFactory? scopes = null)
    : ICommandHandler<PromoteMemoryCommand, MemoryPromoteResult>
{
    /// <inheritdoc />
    public async Task<Result<MemoryPromoteResult>> HandleAsync(PromoteMemoryCommand command, CallContext context)
    {
        await using var db = new McpDbContext(options, new WorkspaceContext { WorkspacePath = command.WorkspacePath });
        var operations = new MemoryPromoteOperations(db, command.WorkspacePath);
        var result = await operations.PromoteAsync(command.Request, command.ReadOnlyCaller, context.CancellationToken, scopes)
            .ConfigureAwait(false);
        return Result<MemoryPromoteResult>.Success(result);
    }
}
