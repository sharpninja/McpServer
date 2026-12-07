using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Cqrs;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.UseCases;

/// <summary>Resolves an authored use-case handler in the invocation's verified project scope.</summary>
/// <remarks>2026-12-07: F1-R, FR-MCP-174 ac-OfflineLocalReadAfterWrite, FR-MCP-189 ac-ExpiredLeaseFenced,
/// TR-MCP-FEDERATION-011 and TR-MCP-USECASE-002. The host scope remains available for operational services.</remarks>
internal static class UseCaseHandlerScope
{
    /// <summary>Invokes the handler with project options bound before resolving any database dependencies.</summary>
    internal static async Task<Result<TResult>> RunAsync<THandler, TResult>(
        IServiceProvider services, Func<THandler, Task<Result<TResult>>> invoke) where THandler : notnull
    {
        var project = FederationProjectRequest.Current;
        if (project is null)
            return await invoke(services.GetRequiredService<THandler>()).ConfigureAwait(false);

        await using var scope = services.CreateAsyncScope();
        project.Bind(scope.ServiceProvider.GetRequiredService<WorkspaceContext>());
        return await invoke(scope.ServiceProvider.GetRequiredService<THandler>()).ConfigureAwait(false);
    }
}

/// <summary>Routes use-case commands through the project-aware domain scope.</summary>
/// <remarks>2026-12-07: F1-R, FR-MCP-189 ac-ExpiredLeaseFenced and TR-MCP-USECASE-002.</remarks>
internal sealed class ScopedUseCaseCommand<TCommand, TResult, THandler>(IServiceProvider services)
    : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
    where THandler : class, ICommandHandler<TCommand, TResult>
{
    /// <inheritdoc />
    public Task<Result<TResult>> HandleAsync(TCommand command, CallContext context) =>
        UseCaseHandlerScope.RunAsync<THandler, TResult>(services, handler => handler.HandleAsync(command, context));
}

/// <summary>Routes use-case queries through the same domain scope and branch selection as commands.</summary>
/// <remarks>2026-12-07: F1-R, FR-MCP-174 ac-OfflineLocalReadAfterWrite and TR-MCP-USECASE-002.</remarks>
internal sealed class ScopedUseCaseQuery<TQuery, TResult, THandler>(IServiceProvider services)
    : IQueryHandler<TQuery, TResult>
    where TQuery : IQuery<TResult>
    where THandler : class, IQueryHandler<TQuery, TResult>
{
    /// <inheritdoc />
    public Task<Result<TResult>> HandleAsync(TQuery query, CallContext context) =>
        UseCaseHandlerScope.RunAsync<THandler, TResult>(services, handler => handler.HandleAsync(query, context));
}