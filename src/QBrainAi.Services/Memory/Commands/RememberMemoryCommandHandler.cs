using QBrainAi.Cqrs;
using QBrainAi.Support.Mcp.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>
/// FR-MCP-MEMORY-010 / TR-MCP-MEMORY-API-002: Handles <see cref="RememberMemoryCommand"/>.
/// </summary>
/// <remarks>2026-12-07: TASK-FEDPH2-011, TR-MCP-FEDERATION-011. Pass the project scope factory
/// through the existing authored-memory command.</remarks>
public sealed class RememberMemoryCommandHandler(DbContextOptions<McpDbContext> options, IServiceScopeFactory? scopes = null)
    : ICommandHandler<RememberMemoryCommand, MemoryRememberResult>
{
    /// <inheritdoc />
    public async Task<Result<MemoryRememberResult>> HandleAsync(RememberMemoryCommand command, CallContext context)
    {
        await using var db = new McpDbContext(options, new WorkspaceContext { WorkspacePath = command.WorkspacePath });
        var operations = new MemoryCompetitiveOperations(db);
        var result = await operations.RememberAsync(command.Request, command.ReadOnlyCaller, context.CancellationToken, scopes)
            .ConfigureAwait(false);
        return Result<MemoryRememberResult>.Success(result);
    }
}
