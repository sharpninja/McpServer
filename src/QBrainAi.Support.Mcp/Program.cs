// TR-PLANNED-CORE-013 / FR-SUPPORT-010: MCP Context Unification - local MCP server for Cursor and Copilot.

using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using QBrainAi.Common.AgentCli;
using QBrainAi.Common.AgentCli.Extensions;
using QBrainAi.Cqrs;
using QBrainAi.GraphRag;
using QBrainAi.Support.Mcp.UseCases;
using QBrainAi.Support.Mcp.Products;
using QBrainAi.SessionLog.Transcripts;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Ingestion;
using QBrainAi.Support.Mcp.Indexing;
using QBrainAi.Support.Mcp.Logging;
using QBrainAi.Support.Mcp.McpStdio;
using QBrainAi.Support.Mcp.Middleware;
using QBrainAi.Support.Mcp.Notifications;
using QBrainAi.Support.Mcp.Identity;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Requirements;
using QBrainAi.Support.Mcp.Controllers;
using QBrainAi.Support.Mcp.Extensions;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.TransactionSecurity.Services;
using QBrainAi.Support.Mcp.Services.FederationAdapters;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Web;
using QBrainAi.TransactionSecurity.Options;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Http.Resilience;
using NetEscapades.Configuration.Yaml;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.AspNetCore;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.File;

if (WorkspacePathRekeyCommand.TryParse(args, out var rekeyCommand, out var rekeyError))
{
    if (rekeyCommand is null)
    {
        Console.Error.WriteLine(rekeyError ?? WorkspacePathRekeyCommand.Usage);
        Environment.ExitCode = 1;
        return;
    }
    Environment.ExitCode = await WorkspacePathRekeyCommand.RunAsync(rekeyCommand, default).ConfigureAwait(false);
    return;
}

if (IsStdioTransportRequested(args))
{
    await McpStdioHost.RunAsync(args, default).ConfigureAwait(false);
    return;
}

if (McpDatabaseEncryptionTransitionCommand.TryParse(args, out var transitionCommand, out var transitionParseError))
{
    if (transitionCommand is null)
    {
        Console.Error.WriteLine(transitionParseError ?? McpDatabaseEncryptionTransitionCommand.GetUsageText());
        Environment.ExitCode = 1;
        return;
    }

    var exitCode = await McpDatabaseEncryptionTransitionCommand
        .RunAsync(transitionCommand, default)
        .ConfigureAwait(false);
    Environment.ExitCode = exitCode;
    return;
}

var serverStartupUtc = DateTimeOffset.UtcNow;

bool IsStdioTransportRequested(string[] a)
{
    for (var i = 0; i < a.Length; i++)
    {
        if (a[i].StartsWith("--transport=", StringComparison.OrdinalIgnoreCase))
            return a[i].AsSpan("--transport=".Length).Equals("stdio", StringComparison.OrdinalIgnoreCase);
        if (string.Equals(a[i], "--transport", StringComparison.OrdinalIgnoreCase) && i + 1 < a.Length)
            return string.Equals(a[i + 1], "stdio", StringComparison.OrdinalIgnoreCase);
    }
    return false;
}

static string ResolveWindowsServiceName(string[] a)
{
    for (var i = 0; i < a.Length; i++)
    {
        const string prefix = "--service-name=";
        if (a[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && a[i].Length > prefix.Length)
            return a[i][prefix.Length..];
        if (string.Equals(a[i], "--service-name", StringComparison.OrdinalIgnoreCase)
            && i + 1 < a.Length
            && !string.IsNullOrWhiteSpace(a[i + 1]))
        {
            return a[i + 1];
        }
    }

    return "QBrainAi";
}

// When launched by Windows Service Control Manager, the process starts with
// CurrentDirectory=System32. Host.UseWindowsService() fixes ContentRootPath
// later, but AddYamlFile below resolves against the ConfigurationBuilder's
// initial FileProvider (CurrentDirectory), so without this bump the service
// silently skips appsettings.yaml and TR-MCP-CFG-007 validation fires.
if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
{
    Directory.SetCurrentDirectory(AppContext.BaseDirectory);
}

// 2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.
// A local migration command uses effective server configuration without starting normal writers.
var migrationSelected = FederationMigrationCommand.TryParse(args, out var migrationCommand, out var migrationError);
var cloneSelected = FederationCloneCommand.TryParse(args, out var cloneCommand);
var restoreSelected = FederationRestoreEpochCommand.Selects(args);
var serverArguments = migrationSelected || cloneSelected || restoreSelected ? [] : args;
var builder = WebApplication.CreateBuilder(serverArguments);
EnsureApprovedWindowsServiceDeployment();
DisableEnvironmentSpecificJsonConfigForWindowsService(builder);

builder.Configuration.AddYamlFile("appsettings.yaml", optional: true, reloadOnChange: true);
builder.Configuration.AddYamlFile($"appsettings.{builder.Environment.EnvironmentName}.yaml", optional: true, reloadOnChange: true);
// Re-apply operational overrides after YAML so env vars and CLI args beat repo defaults.
builder.Configuration.AddEnvironmentVariables();
builder.Configuration.AddCommandLine(serverArguments);
McpInstanceResolver.ProjectCanonicalSectionOverLegacy(builder.Configuration);

// 2026-12-11: FR-MCP-179 ac-HubRestoreFromOlderBackup, TR-MCP-FEDERATION-006, TEST-MCP-227.
if (restoreSelected)
{
    if (!FederationRestoreEpochCommand.IsValid(args))
    {
        Console.Error.WriteLine(FederationRestoreEpochCommand.Usage);
        Environment.ExitCode = 2;
        return;
    }

    Environment.ExitCode = await FederationRestoreEpochCommand.RunAsync(builder.Configuration,
        McpInstanceResolver.GetRequestedInstanceName(args), default).ConfigureAwait(false);
    return;
}

// 2026-12-11: FR-MCP-176 ac-CloneRefusesNonemptyTarget, TR-MCP-FEDERATION-003, TEST-MCP-224.
if (cloneSelected)
{
    if (cloneCommand is null)
    {
        Console.Error.WriteLine(FederationCloneCommand.Usage);
        Environment.ExitCode = 2;
        return;
    }

    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += CancelClone;
    try
    {
        Environment.ExitCode = await FederationCloneCommand.RunAsync(cloneCommand, builder.Configuration,
            McpInstanceResolver.GetRequestedInstanceName(args), cancellation.Token).ConfigureAwait(false);
    }
    finally
    {
        Console.CancelKeyPress -= CancelClone;
    }

    return;

    void CancelClone(object? _, ConsoleCancelEventArgs signal)
    {
        signal.Cancel = true;
        cancellation.Cancel();
    }
}

if (migrationSelected)
{
    if (migrationCommand is null)
    {
        Console.Error.WriteLine(migrationError ?? FederationMigrationCommand.Usage);
        Environment.ExitCode = 2;
        return;
    }

    // 2026-12-08: FR-MCP-FED-BACKFILL-001 review20261110-2; TEST-MCP-FED-BACKFILL-001.
    var maintenanceInstance = McpInstanceResolver.GetRequestedInstanceName(args);
    Environment.ExitCode = await FederationMigrationCommand.RunAsync(migrationCommand, builder.Configuration, maintenanceInstance, default)
        .ConfigureAwait(false);
    return;
}

if (OperatingSystem.IsWindows())
{
    builder.Host.UseWindowsService(options =>
    {
        options.ServiceName = ResolveWindowsServiceName(args);
    });
}

var instanceName = McpInstanceResolver.GetRequestedInstanceName(args);
McpInstanceResolver.ValidateInstances(builder.Configuration);
McpInstanceResolver.ValidateTodoStorage(builder.Configuration, instanceName);


builder.Host.UseSerilog((context, _, config) =>
{
    config.ReadFrom.Configuration(context.Configuration)
        .Enrich.FromLogContext()
        .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture);

    var parseable = context.Configuration.GetSection(McpParseableOptions.SectionName).Get<McpParseableOptions>()
        ?? new McpParseableOptions();
    if (!context.HostingEnvironment.IsEnvironment("Test"))
    {
        var fileLogPath = ResolveSerilogFilePath(parseable.FallbackLogPath);
        EnsureSerilogFileDirectory(fileLogPath);
        config.WriteTo.File(
            path: fileLogPath,
            rollingInterval: RollingInterval.Day,
            formatProvider: CultureInfo.InvariantCulture,
            shared: true);
    }

    // if (parseable.Enabled && !string.IsNullOrWhiteSpace(parseable.Url) && !context.HostingEnvironment.IsEnvironment("Test"))
    // {
    //     var ingestUri = $"{parseable.Url!.TrimEnd('/')}/api/v1/ingest";
    //     var httpClient = new ParseableHttpClient(parseable.StreamName, parseable.Username, parseable.Password);
    //     config.WriteTo.Logger(lc => lc
    //         .Filter.ByExcluding(e => e.Properties.TryGetValue(ParseableHttpClient.ParseableMetaPropertyName, out var v) && v is ScalarValue s && (s.Value is true or "True"))
    //         .WriteTo.Http(requestUri: ingestUri, queueLimitBytes: null, textFormatter: new ParseableEventFormatter(), batchFormatter: new ParseableBatchFormatter(), httpClient: httpClient, restrictedToMinimumLevel: LogEventLevel.Verbose));
    // }
}, writeToProviders: true);

if (OperatingSystem.IsWindows())
{
    ConfigureWindowsEventLogSource(builder);
}

var portFromEnv = Environment.GetEnvironmentVariable("PORT");
var configuredPort = McpInstanceResolver.GetEffectiveMcpInt(builder.Configuration, instanceName, "Port", 7147);
var listenPort = int.TryParse(portFromEnv, out var envPort) ? envPort : configuredPort;

if (builder.Environment.IsDevelopment())
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenLocalhost(listenPort);
    });
}
else
{
    builder.WebHost.UseUrls($"http://+:{listenPort}");
}

builder.AddServiceDefaults();
var databaseRuntime = builder.Services.AddConfiguredMcpDbContext(
    builder.Configuration, instanceName, builder.Environment.IsEnvironment("Test"));
// 2026-12-05: FR-MCP-186 ac-VersionedProjectNotMigratedAtStartup, TR-MCP-FEDERATION-013, TEST-MCP-234.
// The same role gates the migration coordinator and all composition-owned writers.
var startupOwnsStorage = databaseRuntime?.StartupOwnsSchema != false;

if (McpInstanceResolver.CanonicalAndLegacySectionsBothPresent(builder.Configuration))
{
    Console.Error.WriteLine("Both QBrainAi and Mcp configuration sections are present. Command line overrides environment, which overrides file QBrainAi, which overrides file Mcp. The Mcp section remains a 1.x alias.");
}

builder.Services.Configure<IngestionOptions>(builder.Configuration.GetSection("Mcp"));
builder.Services.Configure<GraphRagOptions>(builder.Configuration.GetSection(GraphRagOptions.SectionName));
builder.Services.Configure<MarkerPromptOptions>(builder.Configuration.GetSection(MarkerPromptOptions.SectionName));
builder.Services.Configure<McpParseableOptions>(builder.Configuration.GetSection(McpParseableOptions.SectionName));
builder.Services.Configure<McpInteractionLoggingOptions>(builder.Configuration.GetSection(McpInteractionLoggingOptions.SectionName));
builder.Services.Configure<TodoStorageOptions>(builder.Configuration.GetSection(TodoStorageOptions.SectionName));
builder.Services.Configure<GitHubIntegrationOptions>(builder.Configuration.GetSection(GitHubIntegrationOptions.SectionName));
builder.Services.Configure<AgentPoolOptions>(builder.Configuration.GetSection(AgentPoolOptions.SectionName));
builder.Services.Configure<VoiceConversationOptions>(builder.Configuration.GetSection(VoiceConversationOptions.SectionName));
builder.Services.AddOptions<SessionLogSubmitOptions>()
    .Bind(builder.Configuration.GetSection(SessionLogSubmitOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddOptions<SessionLogSanitizationOptions>()
    .Bind(builder.Configuration.GetSection(SessionLogSanitizationOptions.SectionName))
    .ValidateOnStart();
builder.Services.Configure<RequirementsOptions>(builder.Configuration.GetSection(RequirementsOptions.SectionName));
builder.Services.Configure<AgentProcessManagerOptions>(builder.Configuration.GetSection(AgentProcessManagerOptions.SectionName));
builder.Services.Configure<TriageOptions>(builder.Configuration.GetSection(TriageOptions.SectionName));
builder.Services.AddInProcessTransactionSecurity(builder.Configuration);
builder.Services.AddSingleton<IValidateOptions<AgentPoolOptions>, AgentPoolOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<VoiceConversationOptions>, VoiceConversationOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<SessionLogSubmitOptions>, SessionLogSubmitOptionsValidator>();
builder.Services.AddSingleton<IValidateOptions<SessionLogSanitizationOptions>, SessionLogSanitizationOptionsValidator>();
builder.Services.AddSingleton<AppSettingsFileService>();
var requiredRepoAllowlistPatterns = new[]
{
    "src/QBrainAi.Cqrs/**/*.cs",
    "src/QBrainAi.Cqrs.Mvvm/**/*.cs",
    "docs/README.md",
    "docs/MCP-SERVER.md",
    "docs/USER-GUIDE.md",
    "docs/FAQ.md",
    "docs/CLIENT-INTEGRATION.md",
    "docs/RELEASE-CHECKLIST.md",
    "docs/Operations/**/*.md",
};
builder.Services.PostConfigure<VectorIndexOptions>(options =>
{
    var instanceIndexPath = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "IndexPath");
    if (!string.IsNullOrWhiteSpace(instanceIndexPath))
        options.IndexPath = instanceIndexPath;

    if (!Path.IsPathRooted(options.IndexPath))
    {
        var repoRoot = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "RepoRoot") ?? ".";
        options.IndexPath = Path.GetFullPath(Path.Combine(repoRoot, options.IndexPath));
    }
});
builder.Services.PostConfigure<IngestionOptions>(options =>
{
    options.RepoRoot = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "RepoRoot") ?? options.RepoRoot;
    options.TodoFilePath = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "TodoFilePath") ?? options.TodoFilePath;
    options.SessionsPath = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "SessionsPath") ?? options.SessionsPath;
    options.UnifiedModelSchemaPath = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "UnifiedModelSchemaPath") ?? options.UnifiedModelSchemaPath;
    options.ExternalDocsPath = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "ExternalDocsPath") ?? options.ExternalDocsPath;

    options.TodoFilePath = McpInstanceResolver.ResolveDataPath(builder.Configuration, instanceName, options.TodoFilePath);
    options.SessionsPath = McpInstanceResolver.ResolveDataPath(builder.Configuration, instanceName, options.SessionsPath);
    options.UnifiedModelSchemaPath = McpInstanceResolver.ResolveDataPath(builder.Configuration, instanceName, options.UnifiedModelSchemaPath);

    var allowlist = options.RepoAllowlist?.ToList() ?? [];
    foreach (var pattern in requiredRepoAllowlistPatterns)
    {
        if (!allowlist.Contains(pattern, StringComparer.OrdinalIgnoreCase))
            allowlist.Add(pattern);
    }

    options.RepoAllowlist = allowlist;
});
builder.Services.PostConfigure<TodoStorageOptions>(options =>
{
    options.Provider = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "TodoStorage:Provider") ?? options.Provider;
    // Normalize deprecated TodoStorage.Provider=sqlite alias to canonical database.
    if (string.Equals(options.Provider, TodoStorageOptions.LegacySqliteAlias, StringComparison.OrdinalIgnoreCase))
        options.Provider = TodoStorageOptions.DatabaseProvider;
    options.SqliteDataSource = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "TodoStorage:SqliteDataSource") ?? options.SqliteDataSource;
    options.SqliteDataSource = McpInstanceResolver.ResolveDataPath(builder.Configuration, instanceName, options.SqliteDataSource);
});
builder.Services.PostConfigure<GitHubIntegrationOptions>(options =>
{
    options.TokenStorePath = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "GitHub:TokenStorePath")
        ?? options.TokenStorePath;
    options.TokenStorePath = McpInstanceResolver.ResolveDataPath(builder.Configuration, instanceName, options.TokenStorePath);
});
builder.Services.AddSingleton<IPostConfigureOptions<TemplateStorageOptions>>(_ =>
    new TemplateStorageOptionsPostConfigure(builder.Configuration, instanceName));
builder.Services.PostConfigure<RequirementsOptions>(options =>
{
    var repoRoot = McpInstanceResolver.GetEffectiveMcpValue(builder.Configuration, instanceName, "RepoRoot")
                  ?? builder.Environment.ContentRootPath;
    repoRoot = Path.GetFullPath(repoRoot);

    static string ResolvePath(string repoRootPath, string path) =>
        Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(repoRootPath, path));

    options.FunctionalRequirementsPath = ResolvePath(repoRoot, options.FunctionalRequirementsPath);
    options.TechnicalRequirementsPath = ResolvePath(repoRoot, options.TechnicalRequirementsPath);
    options.TestingRequirementsPath = ResolvePath(repoRoot, options.TestingRequirementsPath);
    options.MappingPath = ResolvePath(repoRoot, options.MappingPath);
});
builder.Services.Configure<EmbeddingOptions>(builder.Configuration.GetSection("Embedding"));
builder.Services.Configure<VectorIndexOptions>(builder.Configuration.GetSection("VectorIndex"));
builder.Services.AddSingleton<IInteractionLogSubmissionChannel, InteractionLogSubmissionChannel>();
// builder.Services.AddHostedService<InteractionLogSubmissionService>();
builder.Services.AddHttpClient("InteractionLogSubmission");
builder.Services.AddHttpClient(WebsiteIngestor.HttpClientName, (sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<IngestionOptions>>().Value;
    var timeoutSeconds = Math.Clamp(options.WebsiteRequestTimeoutSeconds, 5, 600);
    client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("QBrainAi-WebsiteIngestor/1.0");
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false
});
builder.Services.Configure<HttpStandardResilienceOptions>(WebsiteIngestor.HttpClientName, options =>
{
    options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(180);
    options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(180);
});
builder.Services.AddSingleton<ISyncStatusStore, SyncStatusStore>();
builder.Services.AddSingleton<IWriteAuditLog, WriteAuditLog>();
builder.Services.AddSingleton<IChangeEventBus, ChannelChangeEventBus>();
builder.Services.AddSingleton<Chunker>();
builder.Services.AddDataProtection();
builder.Services.AddSingleton<IProcessRunner, ProcessRunner>();
builder.Services.AddSingleton<IRequirementsDocFxWorkflowRunner, RequirementsDocFxWorkflowRunner>();
builder.Services.AddSingleton<IRequirementsWikiExportOrchestrator>(sp =>
    new RequirementsWikiExportOrchestrator(
        sp.GetRequiredService<IRequirementsDocFxWorkflowRunner>(),
        sp.GetRequiredService<IServiceScopeFactory>()));
builder.Services.AddSingleton<IAgentProcessManager, AgentProcessManager>();
builder.Services.AddSingleton<IAgentIsolationStrategy, NoneAgentIsolationStrategy>();
builder.Services.AddSingleton<IAgentIsolationStrategy, WorktreeAgentIsolationStrategy>();
builder.Services.AddSingleton<IAgentIsolationStrategy, CloneAgentIsolationStrategy>();
builder.Services.AddSingleton<AgentIsolationStrategyResolver>();
builder.Services.AddSingleton<IAgentBranchStrategy, DirectAgentBranchStrategy>();
builder.Services.AddSingleton<IAgentBranchStrategy, FeatureAgentBranchStrategy>();
builder.Services.AddSingleton<IAgentBranchStrategy, WorktreeAgentBranchStrategy>();
builder.Services.AddSingleton<AgentBranchStrategyResolver>();
builder.Services.AddHostedService<AgentHealthMonitorService>();
builder.Services.AddSingleton<FileGitHubWorkspaceTokenStore>();
builder.Services.AddSingleton<IGitHubWorkspaceTokenStore>(sp =>
    new TransactionGatedGitHubWorkspaceTokenStore(
        sp.GetRequiredService<FileGitHubWorkspaceTokenStore>(),
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>()));
builder.Services.AddSingleton<IEmbeddingService, EmbeddingService>();
builder.Services.AddSingleton<IVectorIndexService, VectorIndexService>();
builder.Services.AddScoped<RepoIngestor>();
builder.Services.AddScoped<SessionLogIngestor>();
builder.Services.AddScoped<ITranscriptSessionPersister, TranscriptSessionLogPersister>();
builder.Services.AddScoped<ITranscriptIngestionService>(sp => TranscriptIngestionService.CreateDefault(sp.GetRequiredService<ITranscriptSessionPersister>()));
builder.Services.AddScoped<ExternalDocsIngestor>();
builder.Services.AddScoped<GitHubIngestor>();
builder.Services.AddScoped<IssueIngestor>();
builder.Services.AddScoped<IWebsiteIngestor, WebsiteIngestor>();
builder.Services.AddScoped<IngestionCoordinator>();
builder.Services.AddScoped<RepoFileService>();
builder.Services.AddScoped<IRepoFileService>(sp =>
{
    var service = sp.GetRequiredService<RepoFileService>();
    return new TransactionGatedRepoFileService(
        service,
        service,
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>());
});
builder.Services.AddScoped<DesktopLaunchService>();
builder.Services.AddScoped<IDesktopLaunchService>(sp => sp.GetRequiredService<DesktopLaunchService>());
builder.Services.AddSingleton<GitHubCliService>();
builder.Services.AddSingleton<IGitHubCliService>(sp =>
    new TransactionGatedGitHubCliService(
        sp.GetRequiredService<GitHubCliService>(),
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>()));
builder.Services.AddSingleton<ITodoServiceFactory, TodoServiceFactory>();
builder.Services.AddSingleton<ITodoService>(sp => sp.GetRequiredService<ITodoServiceFactory>().CreatePrimary());
builder.Services.AddSingleton<TodoServiceResolver>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<WorkspaceServiceAccessor>();
builder.Services.AddSingleton<TodoCreationService>();
builder.Services.AddSingleton<IssueTodoSyncService>();
builder.Services.AddSingleton<IIssueTodoSyncService>(sp =>
    new TransactionGatedIssueTodoSyncService(
        sp.GetRequiredService<IssueTodoSyncService>(),
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>()));
builder.Services.AddSingleton<TodoUpdateService>();
builder.Services.AddScoped<ITransactionGatedTodoMutationService, TransactionGatedTodoMutationService>();
builder.Services.AddScoped<ITriageTodoCreator, TransactionGatedTriageTodoCreator>();
builder.Services.AddScoped<TodoExecutionService>();
builder.Services.AddScoped<ITodoExecutionService>(sp =>
{
    var service = sp.GetRequiredService<TodoExecutionService>();
    return new TransactionGatedTodoExecutionService(
        service,
        service,
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>());
});
builder.Services.AddSingleton<RequirementsService>();
builder.Services.AddSingleton<IRequirementsService>(sp =>
    new TransactionGatedRequirementsAnalysisService(
        sp.GetRequiredService<RequirementsService>(),
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>()));
builder.Services.AddSingleton<RequirementsDatabaseDocumentService>();
builder.Services.AddSingleton<IRequirementsDocumentService>(sp =>
{
    var service = sp.GetRequiredService<RequirementsDatabaseDocumentService>();
    return new TransactionGatedRequirementsDocumentService(
        service,
        service,
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>());
});
builder.Services.AddSingleton<IRequirementsRepository>(sp => sp.GetRequiredService<IRequirementsDocumentService>());
builder.Services.AddScoped<QBrainAi.Support.Mcp.Requirements.IRequirementsRecoveryService, QBrainAi.Support.Mcp.Requirements.RequirementsRecoveryService>();
builder.Services.AddSingleton<ITodoPromptService, TodoPromptService>();
builder.Services.AddAgentExecutionStrategies();
builder.Services.AddAgentHelpServices(builder.Configuration);
builder.Services.AddTriageServices();
builder.Services.AddHandoffServices();
builder.Services.AddHostileReviewServices();
builder.Services.AddWorkspaceValidationServices();
builder.Services.AddScoped<IWikiDumpService, WikiDumpService>();
builder.Services.AddSingleton<VoiceConversationService>();
builder.Services.AddSingleton<IVoiceConversationService>(sp =>
    new TransactionGatedVoiceConversationService(
        sp.GetRequiredService<VoiceConversationService>(),
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>()));
builder.Services.AddSingleton<AgentPoolService>();
builder.Services.AddSingleton<IAgentPoolService>(sp =>
    new TransactionGatedAgentPoolService(
        sp.GetRequiredService<AgentPoolService>(),
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>()));
builder.Services.AddSingleton<PromptTemplateRenderer>();
builder.Services.Configure<TemplateStorageOptions>(builder.Configuration.GetSection(TemplateStorageOptions.SectionName));
builder.Services.AddSingleton<PromptTemplateService>();
builder.Services.AddSingleton<IPromptTemplateService>(sp =>
{
    var service = sp.GetRequiredService<PromptTemplateService>();
    return new TransactionGatedPromptTemplateService(
        service,
        service,
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>());
});
builder.Services.AddSingleton<IMarkerPromptProvider, FileMarkerPromptProvider>();
builder.Services.AddSingleton<ITodoPromptProvider, TodoPromptProvider>();
builder.Services.AddSingleton<PairingHtmlRenderer>();
builder.Services.AddOptions<TodoPromptOptions>()
    .Configure<IWorkspaceService>((options, svc) =>
    {
        var items = svc.ListAsync().GetAwaiter().GetResult().Items;
        var primary = items.FirstOrDefault(w => w.IsPrimary && w.IsEnabled)
                   ?? items.FirstOrDefault(w => w.IsEnabled);
        if (primary is not null)
        {
            options.StatusPrompt = string.IsNullOrWhiteSpace(primary.StatusPrompt) ? null : primary.StatusPrompt;
            options.ImplementPrompt = string.IsNullOrWhiteSpace(primary.ImplementPrompt) ? null : primary.ImplementPrompt;
            options.PlanPrompt = string.IsNullOrWhiteSpace(primary.PlanPrompt) ? null : primary.PlanPrompt;
            options.BaseUrl = $"http://{System.Net.Dns.GetHostName()}:{listenPort}";
            options.RunAs = primary.RunAs;
            options.AgentPath = primary.AgentPath;
        }
    });
builder.Services.AddSingleton<IProcessSpawner, DesktopProcessSpawner>();
builder.Services.AddAgentCliClient();
builder.Services.RemoveAll<IAgentCliClient>();
builder.Services.AddSingleton<IAgentCliClient>(sp =>
    new AuditedAgentCliClient(
        sp.GetRequiredService<AgentCliClient>(),
        sp.GetRequiredService<IServiceScopeFactory>(),
        sp.GetRequiredService<IHttpContextAccessor>(),
        sp.GetRequiredService<IOptions<IngestionOptions>>(),
        sp.GetRequiredService<ILogger<AuditedAgentCliClient>>()));
builder.Services.AddScoped<ISessionLogService, SessionLogService>();
builder.Services.AddSingleton<SessionLogTurnContextExtractor>();
builder.Services.AddScoped<ISessionLogTurnContextBackfill, SessionLogTurnContextBackfill>();
builder.Services.AddScoped<ISessionLogSanitizer, SessionLogSanitizer>();
builder.Services.AddScoped<IMemoryService, MemoryService>();
builder.Services.AddScoped<ITransactionGatedMemoryService, TransactionGatedMemoryService>();
builder.Services.AddScoped<Fts5SearchService>();
builder.Services.AddScoped<IContextSearchService, HybridSearchService>();
builder.Services.AddMcpGraphRag();
// TR-MCP-USECASE-002 / TR-MCP-CQRS-001: Dispatcher required by UseCasesController and handlers.
builder.Services.AddCqrsDispatcher();
builder.Services.AddCqrsHandlers(typeof(RememberMemoryCommand).Assembly);
builder.Services.AddUseCaseCqrs();
builder.Services.AddProductCqrs();
builder.Services.AddScoped<IWorkspaceProjectionWriter, WorkspaceProjectionWriter>();
// TR-MCP-FED-PATH-001: request-supplied workspace paths are interpreted by their own syntax.
builder.Services.AddSingleton<QBrainAi.Client.IWorkspaceHostEnvironment>(QBrainAi.Client.SystemWorkspaceHostEnvironment.Instance);
builder.Services.AddSingleton<QBrainAi.Client.IWorkspacePathNormalizer>(QBrainAi.Client.WorkspacePathNormalizer.Process);
builder.Services.AddScoped<IWorkspaceService, WorkspaceService>();
builder.Services.AddScoped<IWorkspacePolicyDirectiveParser, WorkspacePolicyDirectiveParser>();
builder.Services.AddScoped<IWorkspacePolicyService, WorkspacePolicyService>();
builder.Services.AddScoped<ToolRegistryService>();
builder.Services.AddScoped<IToolRegistryService>(sp =>
{
    var service = sp.GetRequiredService<ToolRegistryService>();
    return new TransactionGatedToolRegistryService(
        service,
        sp.GetRequiredService<McpDbContext>(),
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>());
});
builder.Services.AddScoped<ToolBucketService>();
builder.Services.AddScoped<IToolBucketService>(sp =>
{
    var service = sp.GetRequiredService<ToolBucketService>();
    return new TransactionGatedToolBucketService(
        service,
        sp.GetService<ITurnTransactionCoordinator>(),
        sp.GetService<IOptions<TurnTransactionOptions>>());
});
builder.Services.AddScoped<IAgentService, AgentService>();
builder.Services.AddSingleton<WorkspaceTokenService>();
builder.Services.AddSingleton<ApiKeyIssuanceGuard>();
builder.Services.AddScoped<WorkspaceContext>();
builder.Services.AddSingleton(new ServerRuntimeInfo(serverStartupUtc, listenPort));
builder.Services.AddSingleton<IWorkspaceProcessManager, WorkspaceProcessManager>();
builder.Services.Configure<DesktopLaunchOptions>(builder.Configuration.GetSection(DesktopLaunchOptions.SectionName));
builder.Services.Configure<PairingOptions>(builder.Configuration.GetSection(PairingOptions.SectionName));
builder.Services.Configure<OidcAuthOptions>(builder.Configuration.GetSection(OidcAuthOptions.SectionName));
builder.Services.Configure<IdentityServerOptions>(builder.Configuration.GetSection(IdentityServerOptions.SectionName));
builder.Services.Configure<ToolRegistryOptions>(builder.Configuration.GetSection(ToolRegistryOptions.SectionName));
builder.Services.Configure<BrainSlotOptions>(builder.Configuration.GetSection(BrainSlotOptions.SectionName));
builder.Services.AddSingleton<CliBrainSlotSessionStore>();
builder.Services.AddScoped<IBrainSlotCredentialResolver, BrainSlotCredentialResolver>();
builder.Services.AddScoped<IBrainSlotChatClientFactory, BrainSlotChatClientFactory>();
builder.Services.AddScoped<IBrainSlotRegistryService, BrainSlotRegistryService>();
builder.Services.AddScoped<IBrainSlotContextAdmissionService, BrainSlotContextAdmissionService>();
builder.Services.AddScoped<IBrainSlotInvocationService, BrainSlotInvocationService>();
// FR-MCP-QBEXEC-003: full-fidelity inter-brain session logging (full prompt+output text, secret-redacted).
builder.Services.AddScoped<IBrainInteractionSessionLogger, BrainInteractionSessionLogger>();
builder.Services.AddScoped<IQuadBrainOrchestrationService, QuadBrainOrchestrationService>();
// FR-MCP-QBEXEC-002: concrete internal-tool executor routes QuadBrain's MCP-internal mutations through the
// transaction-gated services; it is injected into the chat service's optional executor parameter, replacing the
// NoopInternalToolExecutor fallback.
builder.Services.AddScoped<IQuadBrainPowerShellSessions, InMemoryQuadBrainPowerShellSessions>();
builder.Services.AddScoped<IQuadBrainInternalToolExecutor, QuadBrainInternalToolExecutor>();
builder.Services.AddScoped<IQuadBrainOpenAiChatService, QuadBrainOpenAiChatService>();
builder.Services.AddSingleton<PairingLoginAttemptGuard>();
builder.Services.AddSingleton<PairingSessionService>();

// Embedded IdentityServer (when enabled, acts as the local OIDC authority)
var identityServerOptions = builder.Configuration.GetSection(IdentityServerOptions.SectionName).Get<IdentityServerOptions>()
    ?? new IdentityServerOptions();
builder.Services.AddMcpIdentityServer(builder.Configuration);

var oidcAuthBootstrap = builder.Configuration.GetSection(OidcAuthOptions.SectionName).Get<OidcAuthOptions>()
    ?? new OidcAuthOptions();

// Select the OIDC provider strategy from configuration.
// Priority: embedded IdentityServer > external authority > disabled.
var oidcStrategyLogger = LoggerFactory.Create(lb => lb.AddConsole()).CreateLogger("OidcProviderStrategyFactory");
var oidcStrategy = OidcProviderStrategyFactory.Create(identityServerOptions, oidcAuthBootstrap, listenPort, oidcStrategyLogger);
builder.Services.AddSingleton<IOidcProviderStrategy>(oidcStrategy);

if (oidcStrategy.IsEnabled)
{
    var authBuilder = builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme);
    oidcStrategy.ConfigureAuthentication(authBuilder);
}
else
{
    builder.Services.AddAuthentication();
}

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AgentManager", policy =>
    {
        if (!oidcStrategy.IsEnabled)
        {
            policy.RequireAssertion(_ => true);
            return;
        }

        policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireAssertion(ctx => AgentManagerRoleAuthorization.HasAnyRole(ctx.User, "agent-manager", "admin"));
    });
});

builder.Services.Configure<FederationOptions>(
    builder.Configuration.GetSection(FederationOptions.SectionName));
builder.Services.AddSingleton<FederationRegistry>();
builder.Services.AddSingleton<FederationProxyService>();
builder.Services.AddFederationStateAdapters();
builder.Services.AddSingleton<IFederationTopologyService, FederationTopologyService>();
builder.Services.AddSingleton<FederationStateAdapterRegistry>();
builder.Services.AddSingleton<IFederationEnvelopeSigner, FederationEnvelopeSigner>();
builder.Services.AddSingleton<FederationOperationApplyService>();
builder.Services.AddSingleton<IFederationOperationApplyService, TurnTransactionFederationOperationApplyService>();
builder.Services.AddSingleton<IFederationLocalExecutionService, FederationLocalExecutionService>();
builder.Services.AddHttpClient(FederationProxyService.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
    });
builder.Services.AddHealthChecks()
    .AddCheck<FederationUpstreamHealthCheck>("upstream", tags: ["live"])
    .AddCheck<WorkspaceReadinessHealthCheck>("workspace-ready", tags: ["ready"])
    // TR-MCP-HEALTH-003 (BUG-TRIAGE-096): storage reachability is a ready-tagged check surfaced
    // as the explicit "storage" field on the health payload. NOT tagged "live": /health keeps
    // liveness semantics (Healthy + exact nonce echo) during a storage-only outage so marker
    // trust bootstrap never flips agents to MCP_UNTRUSTED when the server itself is up.
    .AddCheck<StorageConnectivityHealthCheck>(
        StorageConnectivityHealthCheck.Name,
        tags: ["ready", StorageConnectivityHealthCheck.StorageTag]);

// TR-MCP-HEALTH-003: single typed backend-unavailable mapping used by the shared
// GlobalExceptionHandlerMiddleware (HTTP 503 {"error":"backend_unavailable"}).
builder.Services.AddSingleton<IBackendUnavailabilityDetector, StorageBackendUnavailabilityDetector>();
builder.Services.AddSingleton<IMcpErrorClassifier, McpErrorClassifierAdapter>();

// FR-MCP-082/083/084/085: Federation Phase 2 — federated read-merge and push.
// Register the HTTP client and data client used by federation decorators.
builder.Services.AddHttpClient(QBrainAi.Support.Mcp.FederationDataClient.HttpClientName);
builder.Services.AddSingleton<QBrainAi.Support.Mcp.FederationDataClient>();
builder.Services.AddSingleton<IFederationDataClient>(sp => sp.GetRequiredService<QBrainAi.Support.Mcp.FederationDataClient>());
builder.Services.AddSingleton<QBrainAi.Support.Mcp.GraphRag.IGraphRagFederationClient>(sp => sp.GetRequiredService<QBrainAi.Support.Mcp.FederationDataClient>());

// Decorate ITodoService with federated merge.
{
    var innerTodo = builder.Services.Single(d => d.ServiceType == typeof(ITodoService));
    builder.Services.Remove(innerTodo);
    builder.Services.AddSingleton<ITodoService>(sp =>
    {
        var factory = sp.GetRequiredService<ITodoServiceFactory>();
        var inner = factory.CreatePrimary();
        return new FederatedTodoService(
            inner,
            sp.GetRequiredService<FederationRegistry>(),
            sp.GetRequiredService<IFederationDataClient>(),
            sp.GetRequiredService<ILogger<FederatedTodoService>>());
    });
}

// Decorate ISessionLogService with federated merge.
{
    var innerSession = builder.Services.Single(d => d.ServiceType == typeof(ISessionLogService));
    builder.Services.Remove(innerSession);
    builder.Services.AddScoped<ISessionLogService>(sp =>
    {
        var local = ActivatorUtilities.CreateInstance<SessionLogService>(sp);
        var inner = new TransactionGatedSessionLogService(
            local,
            sp.GetRequiredService<McpDbContext>(),
            sp.GetService<ITurnTransactionCoordinator>(),
            sp.GetService<WorkspaceContext>(),
            sp.GetService<IOptions<TurnTransactionOptions>>());
        var federated = new FederatedSessionLogService(
            inner,
            sp.GetRequiredService<FederationRegistry>(),
            sp.GetRequiredService<IFederationDataClient>(),
            sp.GetRequiredService<ILogger<FederatedSessionLogService>>());
        return new SessionLogSanitizingService(
            federated,
            sp.GetRequiredService<ISessionLogSanitizer>());
    });
}

// Decorate IGraphRagService with federated merge.
// GraphRagService is internal to QBrainAi.GraphRag, so we capture the type from the descriptor.
{
    var innerGraphRag = builder.Services.Single(d => d.ServiceType == typeof(IGraphRagService));
    var innerType = innerGraphRag.ImplementationType!;
    builder.Services.Remove(innerGraphRag);
    builder.Services.AddScoped<IGraphRagService>(sp =>
    {
        var inner = (IGraphRagService)ActivatorUtilities.CreateInstance(sp, innerType);
        var federated = new QBrainAi.Support.Mcp.GraphRag.FederatedGraphRagService(
            inner,
            sp.GetRequiredService<FederationRegistry>(),
            sp.GetRequiredService<QBrainAi.Support.Mcp.GraphRag.IGraphRagFederationClient>(),
            sp.GetRequiredService<ILogger<QBrainAi.Support.Mcp.GraphRag.FederatedGraphRagService>>());
        return new TransactionGatedGraphRagService(
            federated,
            sp.GetService<ITurnTransactionCoordinator>(),
            sp.GetService<IOptions<TurnTransactionOptions>>());
    });
}

// Push service for explicit federation data push.
builder.Services.AddScoped<IFederationPushService, FederationPushService>();

builder.Services.Configure<TunnelOptions>(
    builder.Configuration.GetSection(TunnelOptions.SectionName));
builder.Services.AddSingleton<NgrokTunnelProvider>();
builder.Services.AddSingleton<ITunnelProvider>(sp => sp.GetRequiredService<NgrokTunnelProvider>());
builder.Services.AddSingleton<CloudflareTunnelProvider>();
builder.Services.AddSingleton<ITunnelProvider>(sp => sp.GetRequiredService<CloudflareTunnelProvider>());
builder.Services.AddSingleton<FrpTunnelProvider>();
builder.Services.AddSingleton<ITunnelProvider>(sp => sp.GetRequiredService<FrpTunnelProvider>());
builder.Services.AddSingleton<TunnelRegistry>();

if (!builder.Environment.IsEnvironment("Test"))
{
    if (startupOwnsStorage)
        builder.Services.AddHostedService<SessionLogFileWatcher>();
    builder.Services.AddHostedService<VectorIndexStartupService>();
    builder.Services.AddHostedService(sp => (WorkspaceProcessManager)sp.GetRequiredService<IWorkspaceProcessManager>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<TunnelRegistry>());
    if (startupOwnsStorage)
    {
        builder.Services.AddHostedService<AgentPoolSeedService>();
        builder.Services.AddHostedService<FederationLocalProxyEnrollmentService>();
        builder.Services.AddHostedService<FederationQueuedOperationReplayService>();
        builder.Services.AddHostedService<FederationFanoutSyncService>();
        builder.Services.AddHostedService<TransactionPubSubReplayWorker>();
        builder.Services.AddHostedService<TriageQueueWorker>();
        // TR-MCP-TODO-007: one-shot import from legacy mcp.db into the configured authoritative DB.
        builder.Services.AddHostedService<LegacyTodoSqliteMigrator>();
    }
}

if (startupOwnsStorage)
{
    // TR-MCP-TODO-008 Phase 4: run YAML bootstrap for the default Test store as well as persistent stores owned by startup.
    builder.Services.AddHostedService<TodoBootstrapImporter>();

    // FR-MCP-QBSEED-001: seed after TODO bootstrap so database and workspace registrations are ready.
    builder.Services.AddHostedService<BrainSlotStartupSeeder>();
    builder.Services.AddHostedService<GraphRagGlobalCorpusStartupSeeder>();
}

var mvcBuilder = builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.Converters.Insert(
        0,
        new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
});
#if !DEBUG
if (!builder.Environment.IsStaging())
    mvcBuilder.ConfigureApplicationPartManager(mgr =>
        mgr.FeatureProviders.Add(new ExcludeControllerFeatureProvider(typeof(DiagnosticController))));
#endif

// FR-SUPPORT-012 / TR-PLANNED-CORE-014: Replace ASP.NET's default invalid-model-state
// response shape ({"errors":{"dto":["..."]}}) with RFC 7807 ProblemDetails that
// cites the actual offending JSON path. The "dto" key is the action parameter
// name; surfacing it confuses callers into thinking a wrapper field is required.
mvcBuilder.ConfigureApiBehaviorOptions(options =>
{
    options.InvalidModelStateResponseFactory = ctx =>
    {
        var errors = ctx.ModelState
            .Where(kvp => kvp.Value is { Errors.Count: > 0 })
            .ToDictionary(
                kvp => string.IsNullOrEmpty(kvp.Key) || kvp.Key == "dto" || kvp.Key == "body" || kvp.Key == "turn"
                    ? "$"
                    : kvp.Key,
                kvp => kvp.Value!.Errors.Select(e => e.ErrorMessage).ToArray());

        var problem = new Microsoft.AspNetCore.Mvc.ValidationProblemDetails(errors)
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "Invalid request body.",
            Detail = "Body must conform to the documented schema. Accepted top-level shape for session log POST: { \"sourceType\": string, \"sessionId\": string, optional \"workspace\": { project, targetFramework, repository, branch } }. No outer wrapper is required.",
            Type = "https://docs.mcpserver/errors/invalid-body",
        };
        problem.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;

        return new Microsoft.AspNetCore.Mvc.ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentTypes = { "application/problem+json" },
        };
    };
});
builder.Services.AddEndpointsApiExplorer();

builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithLocalProjectBinding(localProcess: false)
    .WithToolsFromAssembly(typeof(FwhMcpTools).Assembly);
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new() { Title = "MCP Context API", Version = "v1" });
});

// 2026-12-11: FR-MCP-179 ac-MissedNotificationReconciles/ac-HubRestoreFromOlderBackup, TEST-MCP-227.
if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(FederationHubRecovery)))
    builder.Services.AddHostedService<FederationHubReconciliationWorker>();

var app = builder.Build();
using var hubStartupDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
await using var hubLifetime = app.Services.GetService<FederationHubRecovery>() is null ? null :
    await app.Services.GetRequiredService<FederationBranchEditLeaseStore>()
        .EnterAsync(FederationHubRecovery.LifetimeScope, hubStartupDeadline.Token).ConfigureAwait(false);

var serverProcessId = Environment.ProcessId;
var serverCommandLine = Environment.CommandLine;

app.LogApplicationVersion();
app.Logger.LogInformation(
    "Server startup event: PID={ProcessId}; Command={CommandLine}",
    serverProcessId,
    serverCommandLine);

if (!app.Environment.IsEnvironment("Test"))
{
    var parseableOpts = app.Configuration.GetSection(McpParseableOptions.SectionName).Get<McpParseableOptions>() ?? new McpParseableOptions();
    Log.Information("[Serilog] File sink enabled, path: {Path}", ResolveSerilogFilePath(parseableOpts.FallbackLogPath));
    if (parseableOpts.Enabled && !string.IsNullOrWhiteSpace(parseableOpts.Url))
        Log.Information("[Parseable] Sink enabled, ingestion URL: {Url}/api/v1/ingest (X-P-Stream: {Stream})", parseableOpts.Url.TrimEnd('/'), parseableOpts.StreamName);
    else
        Log.Information("[Parseable] Sink disabled (Enabled={Enabled}, Url configured: {HasUrl}).", parseableOpts.Enabled, !string.IsNullOrWhiteSpace(parseableOpts.Url));
}

if (!app.Environment.IsEnvironment("Test"))
{
    var storageReady = await StartupStorageBootstrap.TryInitializeDatabaseAsync(
        app.Services,
        async (services, db, ct) =>
        {
            if (!SessionLogSchemaGuard.Probe(db))
                Log.Error("{Message}", SessionLogSchemaGuard.PendingMigrationMessage);
            await McpDatabaseEncryptionCoordinator.ValidateAsync(
                db, services.GetRequiredService<McpDatabaseRuntimeOptions>()).ConfigureAwait(false);
            await SessionLogTurnContextBackfillStartup.TryRunAsync(
                db,
                services.GetRequiredService<SessionLogTurnContextExtractor>(),
                services.GetRequiredService<ILogger<SessionLogTurnContextBackfill>>(),
                ct).ConfigureAwait(false);
        },
        app.Logger).ConfigureAwait(false);

    if (storageReady)
    {
        using (var scope = app.Services.CreateScope())
        {
            var agentService = scope.ServiceProvider.GetRequiredService<IAgentService>();
            var seededCount = await agentService.SeedBuiltInDefaultsAsync().ConfigureAwait(false);
            if (seededCount > 0)
                Log.Information("[Agents] Seeded {Count} built-in agent definitions", seededCount);
        }

        using (var scope = app.Services.CreateScope())
        {
            var bucketService = scope.ServiceProvider.GetRequiredService<ToolBucketService>();
            var toolRegistryOpts = scope.ServiceProvider.GetRequiredService<IOptions<ToolRegistryOptions>>().Value;
            foreach (var entry in toolRegistryOpts.DefaultBuckets)
            {
                if (string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.Owner) || string.IsNullOrWhiteSpace(entry.Repo))
                    continue;

                var result = await bucketService.AddBucketAsync(
                    new BucketAddRequest(entry.Name, entry.Owner, entry.Repo, entry.Branch, entry.ManifestPath),
                    default).ConfigureAwait(false);

                if (result.Success)
                    Log.Information("[ToolRegistry] Seeded default bucket '{Name}' ({Owner}/{Repo})", entry.Name, entry.Owner, entry.Repo);
                else
                    Log.Debug("[ToolRegistry] Default bucket '{Name}' already exists, skipping.", entry.Name);
            }
        }
    }
}

{
    var primaryRepoRoot = McpInstanceResolver.GetEffectiveMcpValue(app.Configuration, instanceName, "RepoRoot") ?? ".";
    var primaryWorkspacePath = Path.IsPathRooted(primaryRepoRoot)
        ? Path.GetFullPath(primaryRepoRoot)
        : Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, primaryRepoRoot));

    app.Lifetime.ApplicationStopping.Register(() =>
    {
        app.Logger.LogInformation(
            "Graceful shutdown initiated: PID={ProcessId}; Command={CommandLine}",
            serverProcessId,
            serverCommandLine);
        MarkerFileService.RemoveMarker(primaryWorkspacePath);
    });

    app.Lifetime.ApplicationStopped.Register(() =>
    {
        app.Logger.LogInformation(
            "Graceful shutdown completed: PID={ProcessId}; Command={CommandLine}",
            serverProcessId,
            serverCommandLine);
    });
}

{
    var apiKeyWorkspacePath = ResolvePrimaryApiKeyWorkspacePath(app.Configuration, app.Environment, instanceName, app.Services);
    if (!string.IsNullOrWhiteSpace(apiKeyWorkspacePath))
    {
        var tokenService = app.Services.GetRequiredService<WorkspaceTokenService>();
        var fullTokenExisted = tokenService.GetToken(apiKeyWorkspacePath) is not null;
        var defaultTokenExisted = tokenService.GetDefaultToken(apiKeyWorkspacePath) is not null;

        _ = tokenService.GetToken(apiKeyWorkspacePath) ?? tokenService.GenerateToken(apiKeyWorkspacePath);
        _ = tokenService.GetDefaultToken(apiKeyWorkspacePath) ?? tokenService.GenerateDefaultToken(apiKeyWorkspacePath);

        if (!fullTokenExisted || !defaultTokenExisted)
        {
            app.Logger.LogInformation(
                "Primary host API tokens seeded: Workspace={WorkspacePath}; FullTokenExisted={FullTokenExisted}; DefaultTokenExisted={DefaultTokenExisted}",
                apiKeyWorkspacePath,
                fullTokenExisted,
                defaultTokenExisted);
        }
    }
}

app.UseGlobalExceptionHandler();
app.UseMiddleware<InteractionLoggingMiddleware>();

// FR-MCP-USECASE-007: serve first-party Use Case UI from wwwroot (/usecases/, /usecases/index.html).
// FR-MCP-MEMORY-016 / TR-MCP-MEMORY-UI-002: serve first-party Memory UI from wwwroot (/memory/, /memory/index.html).
// Static assets are not under /qbrainai/* so WorkspaceAuthMiddleware leaves them open; API stays protected
// behind the same API-key auth as other /mcpserver pages (X-Api-Key), matching /usecases/.
// Content-Security / no inline-eval policy matches sibling Use Case Manager static UIs.
// Missing /memory/unknown-asset and hashed bundles return Results.NotFound (404), not a false 200 index.
// Deep link /memory/{id} opens detail or fail-closed.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseMcpIdentityServer();
app.UseAuthentication();
app.UseMiddleware<WorkspaceResolutionMiddleware>();
app.UseMiddleware<FederationMiddleware>();
app.UseMiddleware<WorkspaceAuthMiddleware>();
// 2026-12-06: FR-MCP-189 ac-ExpiredLeaseFenced; TR-MCP-FEDERATION-016.
app.UseMiddleware<FederationBranchEditMiddleware>();
app.UseAuthorization();

// 2026-12-11: FR-MCP-176/185, TR-MCP-FEDERATION-003/010/012, TEST-MCP-224/233.
if (app.Services.GetService<FederationHubPublicRepositories>() is not null)
    FederationEnrollmentEndpoint.Map(app);

// 2026-12-11: FR-MCP-185 ac-ForeignProjectCloneDenied, TR-MCP-FEDERATION-012, TEST-MCP-233.
if (app.Services.GetService<FederationNativeRemoteCatalog>() is not null)
{
    FederationNativeRemoteGateway.Map(app);
    FederationPublicationEndpoint.Map(app);
    FederationSyncEndpoint.Map(app);
    // 2026-12-13: FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228.
    if (app.Services.GetService<FederationHubReviewReceiptStore>() is not null)
        FederationReviewRetentionEndpoint.Map(app);
    FederationAuditEndpoint.Map(app);
    FederationHumanIdEndpoint.Map(app);
}

app.MapDefaultEndpoints();
MemoryUiEndpoints.Map(app);

app.UseSwagger();
app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "MCP Context API v1"));

app.MapGet("/", () => Results.Redirect("/swagger"))
    .ExcludeFromDescription();

app.MapGet("/server-startup-utc", (ServerRuntimeInfo runtimeInfo) =>
    MarkerDiagnosticsEndpointHelper.GetServerStartupResult(runtimeInfo))
    .ExcludeFromDescription();

app.MapGet("/marker-file-timestamp", async (string? repoPath, IConfiguration configuration, IWorkspaceService workspaceSvc) =>
{
    var workspacePaths = (await workspaceSvc.ListAsync()).Items.Select(w => w.WorkspacePath);
    return MarkerDiagnosticsEndpointHelper.GetMarkerFileTimestampResult(
        repoPath,
        configuration,
        app.Environment.ContentRootPath,
        workspacePaths,
        restrictToCurrentRepoRoot: false);
})
    .ExcludeFromDescription();

app.MapGet("/api-key", (HttpContext context, WorkspaceTokenService tokenService, ApiKeyIssuanceGuard apiKeyIssuanceGuard) =>
{
    if (!IsLoopbackRequest(context))
    {
        app.Logger.LogWarning(
            "Rejected non-loopback /api-key request: RemoteIp={RemoteIp}",
            context.Connection.RemoteIpAddress?.ToString() ?? "(none)");
        return Results.NotFound();
    }

    context.Response.Headers.CacheControl = "no-store, no-cache";
    context.Response.Headers.Pragma = "no-cache";

    var workspacePath = ResolvePrimaryApiKeyWorkspacePath(app.Configuration, app.Environment, instanceName, app.Services) ?? string.Empty;
    if (string.IsNullOrWhiteSpace(workspacePath))
        return Results.Problem("No workspace configured.", statusCode: 503);

    var defaultToken = tokenService.GetDefaultToken(workspacePath);
    if (defaultToken is null)
    {
        app.Logger.LogError(
            "Default API token unavailable during /api-key request: Workspace={WorkspacePath}",
            workspacePath);
        return Results.Problem("Default API token unavailable.", statusCode: 503);
    }

    if (!apiKeyIssuanceGuard.TryAcquire(context.Connection.RemoteIpAddress, out var retryAfter))
    {
        var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        context.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        app.Logger.LogWarning(
            "Default API token issuance throttled: RemoteIp={RemoteIp}; Workspace={WorkspacePath}; RetryAfterSeconds={RetryAfterSeconds}",
            context.Connection.RemoteIpAddress?.ToString() ?? "loopback",
            workspacePath,
            retryAfterSeconds);
        return Results.Problem("Default API token issuance is temporarily rate-limited.", statusCode: 429);
    }

    app.Logger.LogInformation(
        "Default API token issued: RemoteIp={RemoteIp}; Workspace={WorkspacePath}",
        context.Connection.RemoteIpAddress?.ToString() ?? "loopback",
        workspacePath);
    return Results.Ok(new { apiKey = defaultToken, workspacePath });
}).ExcludeFromDescription();

app.MapMcp("/mcp-transport");
app.UseWebSockets();
app.MapControllers();

app.MapGet("/pair", async (IOptions<PairingOptions> opts, PairingHtmlRenderer pairingRenderer) =>
{
    var o = opts.Value;
    if (o.PairingUsers.Count == 0 || string.IsNullOrEmpty(o.ApiKey))
        return Results.Content(await pairingRenderer.RenderNotConfiguredPageAsync().ConfigureAwait(false), "text/html");
    return Results.Content(await pairingRenderer.RenderLoginPageAsync().ConfigureAwait(false), "text/html");
}).ExcludeFromDescription();

app.MapPost("/pair", async (HttpContext context, IOptions<PairingOptions> opts, PairingSessionService sessions, PairingLoginAttemptGuard attemptGuard, PairingHtmlRenderer pairingRenderer) =>
{
    var o = opts.Value;
    if (o.PairingUsers.Count == 0 || string.IsNullOrEmpty(o.ApiKey))
        return Results.Content(await pairingRenderer.RenderNotConfiguredPageAsync().ConfigureAwait(false), "text/html");

    var form = await context.Request.ReadFormAsync().ConfigureAwait(false);
    var username = form["username"].ToString().Trim();
    var password = form["password"].ToString();
    var remoteIp = context.Connection.RemoteIpAddress;

    if (!attemptGuard.TryAcquire(username, remoteIp, out var retryAfter))
    {
        var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        context.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        app.Logger.LogWarning(
            "Pairing sign-in blocked after repeated failures: RemoteIp={RemoteIp}; Username={Username}; RetryAfterSeconds={RetryAfterSeconds}",
            remoteIp?.ToString() ?? "loopback",
            username,
            retryAfterSeconds);
        return Results.Content(
            await pairingRenderer.RenderLoginPageAsync("Too many failed sign-in attempts. Please wait and try again.").ConfigureAwait(false),
            "text/html",
            Encoding.UTF8,
            StatusCodes.Status429TooManyRequests);
    }

    var user = o.PairingUsers.Find(u =>
        string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase));

    if (user is null || !VerifyPairingPassword(password, user.PasswordHash))
    {
        attemptGuard.RecordFailure(username, remoteIp);
        app.Logger.LogWarning(
            "Pairing sign-in failed: RemoteIp={RemoteIp}; Username={Username}",
            remoteIp?.ToString() ?? "loopback",
            username);
        return Results.Content(
            await pairingRenderer.RenderLoginPageAsync("Invalid username or password.").ConfigureAwait(false),
            "text/html");
    }

    attemptGuard.RecordSuccess(username, remoteIp);
    app.Logger.LogInformation(
        "Pairing sign-in succeeded: RemoteIp={RemoteIp}; Username={Username}",
        remoteIp?.ToString() ?? "loopback",
        username);
    var token = sessions.CreateToken();
    context.Response.Cookies.Append("mcp_pair", token, new CookieOptions
    {
        HttpOnly = true,
        Secure = context.Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Expires = DateTimeOffset.UtcNow.AddHours(1),
    });
    return Results.Redirect("/pair/key");
}).ExcludeFromDescription();

app.MapGet("/pair/key", async (HttpContext context, IOptions<PairingOptions> opts, PairingSessionService sessions, PairingHtmlRenderer pairingRenderer) =>
{
    var token = context.Request.Cookies["mcp_pair"];
    if (!sessions.Validate(token))
        return Results.Redirect("/pair");

    var o = opts.Value;
    var request = context.Request;
    var serverUrl = $"{request.Scheme}://{request.Host}";
    return Results.Content(await pairingRenderer.RenderKeyPageAsync(o.ApiKey, serverUrl).ConfigureAwait(false), "text/html");
}).ExcludeFromDescription();

app.MapGet("/pair/qr", async (HttpContext context, IOptions<PairingOptions> opts, PairingSessionService sessions,
    TunnelRegistry tunnelRegistry, IOidcProviderStrategy oidcProvider) =>
{
    var token = context.Request.Cookies["mcp_pair"];
    if (!sessions.Validate(token))
        return Results.Redirect("/pair");

    // Prefer the tunnel public URL so mobile devices can reach the server externally
    string? baseUrl = null;
    var tunnels = await tunnelRegistry.ListAsync(context.RequestAborted).ConfigureAwait(false);
    var activeTunnel = tunnels.FirstOrDefault(t => t.IsRunning && !string.IsNullOrEmpty(t.PublicUrl));
    if (activeTunnel is not null)
    {
        baseUrl = activeTunnel.PublicUrl!.TrimEnd('/');
    }

    baseUrl ??= $"{context.Request.Scheme}://{context.Request.Host}";

    var loginUrl = activeTunnel is not null && oidcProvider.IsEnabled
        ? oidcProvider.GetPairingLoginUrl(baseUrl)
        : $"{baseUrl}/pair";

    var svg = PairingQrCode.GenerateSvg(loginUrl);
    return Results.Content(svg, "image/svg+xml");
}).ExcludeFromDescription();

// 2026-12-11: FR-MCP-185 ac-RevokedCredentialFailsFetchAndPublish, TR-MCP-FEDERATION-012, TEST-MCP-233.
if (app.Services.GetService<FederationIdentityStores>() is { } federationIdentity)
    await StartupStorageBootstrap.TryInitializeAsync(
        token => federationIdentity.InitializeAsync(app.Services, token), app.Logger).ConfigureAwait(false);

// Seed IdentityServer defaults (admin user, roles) on first run
if (identityServerOptions is { Enabled: true, SeedDefaults: true })
{
    await IdentityServerSeeder.SeedAsync(app.Services, identityServerOptions);
}

try
{
    await app.RunAsync().ConfigureAwait(false);
}
finally
{
    await Log.CloseAndFlushAsync().ConfigureAwait(false);
}

static bool VerifyPairingPassword(string plaintext, string expectedHash)
{
    var computed = SHA256.HashData(Encoding.UTF8.GetBytes(plaintext));
    var expected = Convert.FromHexString(expectedHash);
    return CryptographicOperations.FixedTimeEquals(computed, expected);
}

static bool IsLoopbackRequest(HttpContext context)
{
    var remoteIp = context.Connection.RemoteIpAddress;
    return remoteIp is null || IPAddress.IsLoopback(remoteIp);
}

static void DisableEnvironmentSpecificJsonConfigForWindowsService(WebApplicationBuilder builder)
{
    if (!OperatingSystem.IsWindows() || !WindowsServiceHelpers.IsWindowsService())
        return;

    var environmentFileName = $"appsettings.{builder.Environment.EnvironmentName}.json";
    var toRemove = builder.Configuration.Sources
        .OfType<JsonConfigurationSource>()
        .Where(source =>
            string.Equals(
                Path.GetFileName(source.Path ?? string.Empty),
                environmentFileName,
                StringComparison.OrdinalIgnoreCase))
        .ToList();

    if (toRemove.Count == 0)
        return;

    foreach (var source in toRemove)
        builder.Configuration.Sources.Remove(source);

    if (builder.Configuration is IConfigurationRoot configurationRoot)
        configurationRoot.Reload();
}

static void EnsureApprovedWindowsServiceDeployment()
{
    if (!OperatingSystem.IsWindows())
        return;

    if (!WindowsServiceHelpers.IsWindowsService() &&
        !WindowsServiceDeploymentGuard.HasDeploymentManifest(AppContext.BaseDirectory))
        return;
    WindowsServiceDeploymentGuard.EnsureApprovedDeployment(AppContext.BaseDirectory, WriteWindowsServiceDeploymentFailure);
}

[SupportedOSPlatform("windows")]
static void WriteWindowsServiceDeploymentFailure(string message)
{
    try
    {
#pragma warning disable CA1416
        if (!System.Diagnostics.EventLog.SourceExists("QBrainAi"))
        {
            System.Diagnostics.EventLog.CreateEventSource("QBrainAi", "Application");
        }

        System.Diagnostics.EventLog.WriteEntry(
            "QBrainAi",
            message,
            System.Diagnostics.EventLogEntryType.Error,
            1001);
#pragma warning restore CA1416
    }
    catch
    {
        Console.Error.WriteLine(message);
    }
}

[SupportedOSPlatform("windows")]
static void ConfigureWindowsEventLogSource(WebApplicationBuilder builder)
{
#pragma warning disable CA1416
    builder.Logging.AddEventLog(settings =>
    {
        settings.SourceName = "QBrainAi";
        settings.LogName = "Application";
        settings.Filter = (_, level) => level >= LogLevel.Information;
    });
#pragma warning restore CA1416
}

static string ResolveSerilogFilePath(string? configuredPath)
{
    var rawPath = !string.IsNullOrWhiteSpace(configuredPath) ? configuredPath.Trim() : "logs/mcp-.log";
    return Path.IsPathRooted(rawPath)
        ? rawPath
        : Path.GetFullPath(rawPath, AppContext.BaseDirectory);
}

static void EnsureSerilogFileDirectory(string filePath)
{
    var directory = Path.GetDirectoryName(filePath);
    if (!string.IsNullOrWhiteSpace(directory))
        Directory.CreateDirectory(directory);
}

static string? ResolvePrimaryApiKeyWorkspacePath(IConfiguration configuration, IHostEnvironment environment, string? instanceName, IServiceProvider? services = null)
{
    // Prefer the DB-registered primary workspace (workspaces live in the DB now, not appsettings).
    if (services is not null)
    {
        try
        {
            using var scope = services.CreateScope();
            var svc = scope.ServiceProvider.GetRequiredService<IWorkspaceService>();
            var items = svc.ListAsync().GetAwaiter().GetResult().Items;
            var primary = items.FirstOrDefault(w => w.IsPrimary && w.IsEnabled)
                       ?? items.FirstOrDefault(w => w.IsEnabled);
            if (!string.IsNullOrWhiteSpace(primary?.WorkspacePath))
                return NormalizeWorkspacePathForToken(primary.WorkspacePath, environment.ContentRootPath);
        }
        catch when (environment.IsEnvironment("Test"))
        {
            // Test hosts create their isolated schema after Program startup.
            // Fall through to RepoRoot so auth-token seeding stays hermetic.
        }
    }

    // Legacy fallback: Mcp:RepoRoot config value (used by integration tests and bare deployments).
    var effectiveRepoRoot = McpInstanceResolver.GetEffectiveMcpValue(configuration, instanceName, "RepoRoot");
    if (!string.IsNullOrWhiteSpace(effectiveRepoRoot))
        return NormalizeWorkspacePathForToken(effectiveRepoRoot, environment.ContentRootPath);

    return null;
}

static string NormalizeWorkspacePathForToken(string workspacePath, string contentRootPath)
{
    var trimmed = workspacePath.Trim();
    var absolute = Path.IsPathRooted(trimmed)
        ? Path.GetFullPath(trimmed)
        : Path.GetFullPath(Path.Combine(contentRootPath, trimmed));

    return absolute.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
