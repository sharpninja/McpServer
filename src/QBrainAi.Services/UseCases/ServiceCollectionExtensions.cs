using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QBrainAi.Cqrs;
using QBrainAi.Support.Mcp.UseCases.Commands;
using QBrainAi.Support.Mcp.UseCases.Models;
using QBrainAi.Support.Mcp.UseCases.Queries;

namespace QBrainAi.Support.Mcp.UseCases;

/// <summary>
/// TR-MCP-USECASE-002: DI registration for use case CQRS handlers and diagram service.
/// </summary>
public static class UseCaseServiceCollectionExtensions
{
    /// <summary>
    /// Registers use case CQRS handlers, diagram service, and related infrastructure.
    /// Call from both HTTP host (<c>Program.cs</c>) and STDIO host (<c>McpStdioHost.cs</c>).
    /// </summary>
    /// <remarks>2026-12-07: F1-R, FR-MCP-174 ac-OfflineLocalReadAfterWrite and TR-MCP-FEDERATION-011.
    /// Every use-case handler uses the same verified project scope when an enrolled route is active.</remarks>
    /// <param name="services">Service collection.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddUseCaseCqrs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IUseCaseDiagramService, MermaidUseCaseDiagramService>();
        services.AddSingleton<IUseCaseUmlSerializationService, UseCaseUmlSerializationService>();

        AddCommand<CreateUseCaseCommand, UseCaseDetailDto, CreateUseCaseCommandHandler>(services);
        AddCommand<UpdateUseCaseCommand, UseCaseDetailDto, UpdateUseCaseCommandHandler>(services);
        AddCommand<DeleteUseCaseCommand, bool, DeleteUseCaseCommandHandler>(services);
        AddCommand<AddUseCaseFlowCommand, UseCaseFlowDto, AddUseCaseFlowCommandHandler>(services);
        AddCommand<UpdateUseCaseFlowCommand, UseCaseFlowDto, UpdateUseCaseFlowCommandHandler>(services);
        AddCommand<AddUseCaseStepCommand, UseCaseStepDto, AddUseCaseStepCommandHandler>(services);
        AddCommand<UpdateUseCaseStepCommand, UseCaseStepDto, UpdateUseCaseStepCommandHandler>(services);
        AddCommand<AttachUseCaseActorCommand, UseCaseActorDto, AttachUseCaseActorCommandHandler>(services);
        AddCommand<UpdateUseCaseActorCommand, UseCaseActorDto, UpdateUseCaseActorCommandHandler>(services);
        AddCommand<LinkUseCaseToFrCommand, UseCaseFrLinkDto, LinkUseCaseToFrCommandHandler>(services);
        AddCommand<UnlinkUseCaseFromFrCommand, bool, UnlinkUseCaseFromFrCommandHandler>(services);
        AddCommand<CreateUseCaseFromFrCommand, UseCaseDetailDto, CreateUseCaseFromFrCommandHandler>(services);
        AddCommand<SetUseCaseApprovalStatusCommand, UseCaseDetailDto, SetUseCaseApprovalStatusCommandHandler>(services);
        AddCommand<SetUseCaseProductKeyCommand, UseCaseDetailDto, SetUseCaseProductKeyCommandHandler>(services);
        AddCommand<PutUseCaseDiagramGraphCommand, UseCaseDiagramGraphDto, PutUseCaseDiagramGraphCommandHandler>(services);

        AddQuery<GetUseCaseQuery, UseCaseDetailDto, GetUseCaseQueryHandler>(services);
        AddQuery<ListUseCasesQuery, IReadOnlyList<UseCaseSummaryDto>, ListUseCasesQueryHandler>(services);
        AddQuery<ListUseCasesByProductQuery, IReadOnlyList<UseCaseSummaryDto>, ListUseCasesByProductQueryHandler>(services);
        AddQuery<GetUseCaseDiagramQuery, UseCaseDiagramDto, GetUseCaseDiagramQueryHandler>(services);
        AddQuery<GetUseCaseDiagramGraphQuery, UseCaseDiagramGraphDto, GetUseCaseDiagramGraphQueryHandler>(services);
        AddQuery<GetUseCasesForFrQuery, IReadOnlyList<LinkedUseCaseDto>, GetUseCasesForFrQueryHandler>(services);
        AddQuery<GetUseCaseFrCoverageQuery, UseCaseFrCoverageDto, GetUseCaseFrCoverageQueryHandler>(services);

        return services;
    }

    /// <summary>Replaces the assembly-scanned command registration with the use-case scope binding.</summary>
    /// <remarks>2026-12-07: F1-R, FR-MCP-189 ac-ExpiredLeaseFenced and TR-MCP-USECASE-002.</remarks>
    private static void AddCommand<TCommand, TResult, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        IServiceCollection services)
        where TCommand : ICommand<TResult>
        where THandler : class, ICommandHandler<TCommand, TResult>
    {
        services.RemoveAll<ICommandHandler<TCommand, TResult>>();
        services.TryAddTransient<THandler>();
        services.AddTransient<ICommandHandler<TCommand, TResult>, ScopedUseCaseCommand<TCommand, TResult, THandler>>();
    }

    /// <summary>Replaces the assembly-scanned query registration with the use-case scope binding.</summary>
    /// <remarks>2026-12-07: F1-R, FR-MCP-174 ac-OfflineLocalReadAfterWrite and TR-MCP-USECASE-002.</remarks>
    private static void AddQuery<TQuery, TResult, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(
        IServiceCollection services)
        where TQuery : IQuery<TResult>
        where THandler : class, IQueryHandler<TQuery, TResult>
    {
        services.RemoveAll<IQueryHandler<TQuery, TResult>>();
        services.TryAddTransient<THandler>();
        services.AddTransient<IQueryHandler<TQuery, TResult>, ScopedUseCaseQuery<TQuery, TResult, THandler>>();
    }
}
