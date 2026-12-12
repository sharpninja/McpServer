# Testing Requirements (QBrain.AI)

## Requirement groups

- [TEST-GRAPHRAG-ADHOC](Testing-Requirements--TEST-GRAPHRAG-ADHOC)
- [TEST-HANDOFF](Testing-Requirements--TEST-HANDOFF)
- [TEST-MCP](Testing-Requirements--TEST-MCP)
- [TEST-MCP-ACID](Testing-Requirements--TEST-MCP-ACID)
- [TEST-MCP-AIUNIT](Testing-Requirements--TEST-MCP-AIUNIT)
- [TEST-MCP-AUDIT](Testing-Requirements--TEST-MCP-AUDIT)
- [TEST-MCP-AUTH](Testing-Requirements--TEST-MCP-AUTH)
- [TEST-MCP-BUGTRIAGE](Testing-Requirements--TEST-MCP-BUGTRIAGE)
- [TEST-MCP-HEALTH](Testing-Requirements--TEST-MCP-HEALTH)
- [TEST-MCP-HELP](Testing-Requirements--TEST-MCP-HELP)
- [TEST-MCP-HELP-SEC](Testing-Requirements--TEST-MCP-HELP-SEC)
- [TEST-MCP-HOSTILEREVIEW](Testing-Requirements--TEST-MCP-HOSTILEREVIEW)
- [TEST-MCP-HVPIPE](Testing-Requirements--TEST-MCP-HVPIPE)
- [TEST-MCP-HYGIENE](Testing-Requirements--TEST-MCP-HYGIENE)
- [TEST-MCP-MEMORY](Testing-Requirements--TEST-MCP-MEMORY)
- [TEST-MCP-PLUGIN](Testing-Requirements--TEST-MCP-PLUGIN)
- [TEST-MCP-PLUGIN-HEADER](Testing-Requirements--TEST-MCP-PLUGIN-HEADER)
- [TEST-MCP-PLUGINCORE](Testing-Requirements--TEST-MCP-PLUGINCORE)
- [TEST-MCP-PRODUCT](Testing-Requirements--TEST-MCP-PRODUCT)
- [TEST-MCP-QBEXEC](Testing-Requirements--TEST-MCP-QBEXEC)
- [TEST-MCP-QBOLLAMA](Testing-Requirements--TEST-MCP-QBOLLAMA)
- [TEST-MCP-QBRAIN](Testing-Requirements--TEST-MCP-QBRAIN)
- [TEST-MCP-QBSKILLS](Testing-Requirements--TEST-MCP-QBSKILLS)
- [TEST-MCP-QBTOOLS](Testing-Requirements--TEST-MCP-QBTOOLS)
- [TEST-MCP-REPL](Testing-Requirements--TEST-MCP-REPL)
- [TEST-MCP-REQAC](Testing-Requirements--TEST-MCP-REQAC)
- [TEST-MCP-REQACPLUGIN](Testing-Requirements--TEST-MCP-REQACPLUGIN)
- [TEST-MCP-REQEXPORT](Testing-Requirements--TEST-MCP-REQEXPORT)
- [TEST-MCP-SESSIONLIFE](Testing-Requirements--TEST-MCP-SESSIONLIFE)
- [TEST-MCP-SESSIONLOG](Testing-Requirements--TEST-MCP-SESSIONLOG)
- [TEST-MCP-SESSIONLOGSAN](Testing-Requirements--TEST-MCP-SESSIONLOGSAN)
- [TEST-MCP-TRACE-LEGACY](Testing-Requirements--TEST-MCP-TRACE-LEGACY)
- [TEST-MCP-TRANSCRIPT](Testing-Requirements--TEST-MCP-TRANSCRIPT)
- [TEST-MCP-TRIAGE](Testing-Requirements--TEST-MCP-TRIAGE)
- [TEST-MCP-TRIAGEPLUGIN](Testing-Requirements--TEST-MCP-TRIAGEPLUGIN)
- [TEST-MCP-TRIAGESTORE](Testing-Requirements--TEST-MCP-TRIAGESTORE)
- [TEST-MCP-TRIAGETODO](Testing-Requirements--TEST-MCP-TRIAGETODO)
- [TEST-MCP-USECASE](Testing-Requirements--TEST-MCP-USECASE)
- [TEST-MCP-WIKIEXPORT](Testing-Requirements--TEST-MCP-WIKIEXPORT)
- [TEST-QB](Testing-Requirements--TEST-QB)
- [TEST-SUPPORT](Testing-Requirements--TEST-SUPPORT)
- [TEST-TRIAGE](Testing-Requirements--TEST-TRIAGE)
- [TEST-WEB](Testing-Requirements--TEST-WEB)

## TEST-GRAPHRAG-ADHOC

### TEST-GRAPHRAG-ADHOC-001

GraphEntityEntity/GraphRelationshipEntity persist with all fields, workspace isolation, cascade delete, FK validation, and RemoveVector correctness.


### TEST-GRAPHRAG-ADHOC-002

IngestTextAsync creates document + chunks, generates embeddings, registers vectors, handles empty content, defaults SourceType/SourceKey, and optionally triggers reindex.


### TEST-GRAPHRAG-ADHOC-003

ListDocumentsAsync pagination and filtering, GetDocumentChunksAsync ordering, DeleteDocumentAsync cascade and vector cleanup.


### TEST-GRAPHRAG-ADHOC-004

Create/Get/Update/List/Delete for entities and relationships with ID generation, timestamp management, FK validation, cascade behavior.


### TEST-GRAPHRAG-ADHOC-005

All CQRS command and query handlers delegate to IGraphRagService and wrap results in Result<T>.


### TEST-GRAPHRAG-ADHOC-006

All 14 controller actions return correct HTTP status codes, content types, and error responses.


### TEST-GRAPHRAG-ADHOC-007

MCP tools serialize correctly, REPL workflow delegates to ContextClient, McpAgent tool adapter exposes all 14 tools.



## TEST-HANDOFF

### TEST-HANDOFF-001

Cover documented request, result, draft, provenance, and diagnostic contracts, including typed-client serialization.

**Acceptance Criteria:**
- [x] All public handoff contract types round-trip through the typed client JSON context. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Required contract types exist with complete XMLDocs and the documented enum values. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-HANDOFF-002

Cover bounded readers, workspace containment, and rejection of missing, unsupported, oversized, traversal, external, and reparse-escaping sources.

**Acceptance Criteria:**
- [x] Missing, unsupported, oversized, traversal, external, and reparse-escaping paths fail with diagnostics and no TODO. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Markdown, text, JSON, and YAML inputs are accepted when contained and within 8 MiB. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-HANDOFF-003

Cover versioned HandoffTodoDraft extraction and strict JSON parsing, including malformed AI output.

**Acceptance Criteria:**
- [x] Extraction is invoked with AgentPoolOneShotContext.HandoffTodoDraft and a versioned prompt. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Malformed or compatibility JSON produces diagnostics and never creates a TODO. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-HANDOFF-004

Cover draft validation, field-specific diagnostics, DraftOnly, RequireReview, CreateWhenConfident, low confidence, and ambiguous handoffs.

**Acceptance Criteria:**
- [x] Invalid or conflicting draft fields produce field-specific diagnostics. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] DraftOnly never mutates TODOs, RequireReview persists an approvable run, and CreateWhenConfident honors the 0.75 confidence and no-error gates. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-HANDOFF-005

Cover exclusive TODO-service persistence, exact-one creation, deterministic replay, ID collisions, approval races, and TODO-service failure.

**Acceptance Criteria:**
- [x] Successful creation produces exactly one TODO through ITodoService. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Replay of the same workspace, content hash, and prompt version returns the existing receipt unless force=true. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] ID collisions require review and are never silently renamed. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-HANDOFF-006

Cover API, client, REPL, Director, MCP-tool, and plugin-skill inventory and invocation parity, including workspace isolation.

**Acceptance Criteria:**
- [x] Ingest, get, and approve exist on API, client, REPL, Director, MCP tools, and plugin skill. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Every surface delegates to IHandoffIngestionService and applies workspace isolation. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-HANDOFF-007

Cover normalized run storage, diagnostic persistence, cancellation, and the prohibition on logging credentials or raw source content.

**Acceptance Criteria:**
- [x] Persisted runs retain run ID, source kind and locator, SHA-256 hash, extraction time, prompt version, agent, model, confidence, mode, review state, diagnostics, and created TODO ID. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Persisted runs and logs do not contain raw credentials or source content. (evidence: tests/McpServer.Client.Tests/HandoffClientTests.cs; tests/Build.Tests/HandoffD3D5OverlayTests.cs; overlay G3 D5 AGREE + G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)


## TEST-MCP

### TEST-MCP-001

Given configurable RepoRoot/Todo paths, when service starts, then path resolution is correct.


### TEST-MCP-002

Given TODO API operations, when create/update/delete/query run, then contracts remain stable.


### TEST-MCP-003

Given multi-tenant workspace configuration, when requests are made with different `X-Workspace-Path` headers, then data remains isolated per workspace on the single shared port.


### TEST-MCP-004

Given vector + FTS data, when context search executes, then hybrid results are returned.


### TEST-MCP-005

Given GitHub sync enabled, when issue sync runs, then ISSUE-* mapping is consistent.


### TEST-MCP-006

Given STDIO mode, when tool requests are sent, then parity with HTTP behavior is preserved.


### TEST-MCP-007

Given workspace registration, when a workspace is created, then its directory scaffold is created and an `AGENTS-README-FIRST.yaml` marker file is written to its root pointing to the shared host port.


### TEST-MCP-008

Given tool registry with tags, when keyword search runs with a singular or plural term, then matching tools from both global and workspace scopes are returned. Given default buckets in config, when the server starts for the first time, then buckets are seeded and idempotent on subsequent starts.


### TEST-MCP-009

Given per-workspace auth tokens and `X-Workspace-Path` header resolution, when a request to any `/mcpserver/*` endpoint lacks `X-Api-Key`, then the server returns 401. When a valid token is provided, workspace resolution uses the three-tier chain: `X-Workspace-Path` header → API key reverse lookup → default workspace.


### TEST-MCP-010

Given valid pairing credentials, when the `/pair` login flow completes, then an HttpOnly session cookie is issued and the API key is returned. Given constant-time comparison, when two passwords of the same length differ by one character, then timing side-channel is not exploitable.


### TEST-MCP-011

Given a configured tunnel provider, when the hosted service starts, then the tunnel process launches and `GetStatusAsync` returns a public URL. When the service stops, the process is terminated within 5 s.


### TEST-MCP-012

Given an MCP client connecting to `/mcp-transport`, when a tool call is made, then the response is semantically equivalent to the corresponding REST endpoint result. Given a request without the required `Accept` header, then the endpoint returns 406.


### TEST-MCP-013

Given a workspace, when `StartAsync` completes, then `AGENTS-README-FIRST.yaml` exists at the workspace root with the shared host port, endpoint paths, and auth token. When `StopAsync` completes, then the marker file is removed.


### TEST-MCP-014

Given a TODO item with a title and description, when `RequirementsService.AnalyzeAsync` is called, then `ExtractRequirementIds` correctly parses both JSON-block and regex-fallback response formats and returns distinct, non-empty FR/TR ID lists.


### TEST-MCP-015

Given a Markdown file with a `# Session Log - {title}` header, when `MarkdownSessionLogParser.TryParse` is called, then it returns a `UnifiedSessionLogDto` with matching title, model, status, and at least one entry. Given a file without the header, then `TryParse` returns null.


### TEST-MCP-026

Given a CQRS Dispatcher with a registered command handler, when `SendAsync` is called with a valid command, then the handler is invoked and `Result<T>.IsSuccess` is true with the expected value.


### TEST-MCP-027

Given a CQRS command handler that returns `Result.Failure(error)`, when the Dispatcher processes the result, then it logs at Warning level with the error message and correlation context.


### TEST-MCP-028

Given a CQRS command handler that throws an exception, when the Dispatcher catches it, then `Result<T>.IsFailure` is true, `Result<T>.Exception` is set, and the Dispatcher logs at Error level with exception details.


### TEST-MCP-029

Given a new `CorrelationId`, when `Next()` is called multiple times, then the base ID remains stable and the counter increments sequentially. Given a correlation string `"12345678.3"`, when `CorrelationId.Parse` is called, then `BaseId` is `12345678` and the counter is `3`.


### TEST-MCP-030

Given a `CallContext` used as `ILogger`, when `LogInformation` is called, then the log entry is captured in `CallContext.LogEntries` with the correct level, message, and timestamp. Given the Dispatcher's `ILoggerProvider`, when a `DispatcherLogger` emits a log with a correlation scope, then the structured output includes `correlationBaseId` and `correlationStep` as separate fields.


### TEST-MCP-031

Given two pipeline behaviors registered in order, when a command is dispatched, then the first behavior's pre-processing runs before the second, and the second's post-processing runs before the first's. Given a behavior that returns `Result.Failure` without calling `next`, then the handler is never invoked.


### TEST-MCP-032

Given an empty database, when `AgentService.SeedBuiltInDefaultsAsync` is called, then 7 built-in agent definitions are created. Given a database already containing built-in agents, when `SeedBuiltInDefaultsAsync` is called again, then no duplicates are created (idempotent).


### TEST-MCP-033

Given the AgentService, when `UpsertDefinitionAsync` creates a new definition and `GetDefinitionAsync` retrieves it, then all fields match. When `DeleteDefinitionAsync` is called on a non-built-in definition, then it succeeds. When called on a built-in definition, then it returns `IsFailure` with an appropriate error.


### TEST-MCP-034

Given a workspace with an agent configured, when `BanAgentAsync` is called with `Global = false`, then only that workspace's agent is banned. When called with `Global = true`, then all workspaces with that agent are banned. When `UnbanAgentAsync` is called, then the agent is re-enabled.


### TEST-MCP-035

Given a Director `LoginHandler`, when the device authorization flow completes successfully, then `Result<LoginResult>.IsSuccess` is true and the token is cached. When the flow times out, then `Result<LoginResult>.IsFailure` with an appropriate error.


### TEST-MCP-036

Given a Director `LaunchAgentHandler`, when the agent is enabled and not banned, then the agent process is spawned and `Result<LaunchResult>.IsSuccess`. When the agent is banned, then `Result<LaunchResult>.IsFailure` with a ban reason.


### TEST-MCP-037

Given a Director `InitWorkspaceHandler`, when called on a valid workspace path, then `agents.yaml` is created and agents are registered via the MCP Server API. When the workspace path doesn't exist, then `Result.IsFailure`.


### TEST-MCP-038

Given a Director `BanAgentHandler`, when called with a valid agent ID and reason, then the MCP Server API is called to ban the agent and a Ban event is logged. When the agent doesn't exist, then `Result.IsFailure`.


### TEST-MCP-039

Given seeded canonical requirements docs, when `RequirementsDocumentService` loads them, then FR/TR/TEST/mapping entries are parsed correctly and generated Markdown preserves the canonical header and entry formats.


### TEST-MCP-040

Given `/mcpserver/requirements` CRUD endpoints, when an FR entry is created, generated via `/mcpserver/requirements/generate?doc=functional`, and deleted, then the generated document reflects each mutation and the deleted entry is no longer returned.


### TEST-MCP-041

Given /mcpserver/requirements/generate?doc=all, when the endpoint is called, then it writes Functional-Requirements.md, Technical-Requirements.md, Testing-Requirements.md, TR-per-FR-Mapping.md, and Requirements-Matrix.md to the workspace, preserves existing matrix rows, appends missing FR/TR/TEST IDs, and returns export metadata.


### TEST-MCP-042

Given concurrent requirement mutations, when `RequirementsDocumentService` persists updates, then writes remain atomic and the resulting Markdown files remain parseable without temp-file residue.


### TEST-MCP-043

Given MCP STDIO requirements tools (`requirements_list`, `requirements_generate`, `requirements_create`, `requirements_update`, `requirements_delete`), when agents invoke them, then results are semantically equivalent to the corresponding REST requirements endpoints.


### TEST-MCP-044

Given the three-tier workspace resolution chain, when `X-Workspace-Path` header is present, then it takes priority over API key reverse lookup; when absent, API key resolves workspace; when neither is present, the default workspace is used.


### TEST-MCP-045

Given EF Core global query filter on `WorkspaceId`, when entities are inserted for workspace A and queried from workspace B context, then workspace A's entities are not visible from workspace B.


### TEST-MCP-046

Given the Director client with `WorkspacePath` set, when API calls are made, then the `X-Workspace-Path` header is sent on all requests and workspace switching only changes the header, not the base URL.


### TEST-MCP-047

Given the typed client library with `McpServerClientOptions.WorkspacePath` set, when requests are sent, then the `X-Workspace-Path` header is present alongside `X-Api-Key`.


### TEST-MCP-048

Given a TODO item in workspace A, when `POST /mcpserver/todo/{id}/move` is called with `targetWorkspacePath` pointing to workspace B, then the item is created in workspace B with all fields preserved and deleted from workspace A. Given an invalid target workspace path, then the endpoint returns 400.


### TEST-MCP-049

Given voice conversation endpoints, when a session is created with a `DeviceId`, then `GET /mcpserver/voice/session?deviceId=` returns the active session. When `DELETE` is called, then the session is destroyed and subsequent status queries return 404.


### TEST-MCP-050

Given an active voice session, when `POST /mcpserver/voice/session/{id}/turn` is called with transcript text, then a `VoiceTurnResponse` is returned with assistant text. When `POST /mcpserver/voice/session/{id}/turn/stream` is called, then SSE events are streamed with `type` values of `chunk`, `tool_status`, `done`, or `error`.


### TEST-MCP-051

Given a voice session with `SessionIdleTimeoutMinutes` configured, when the session is idle beyond the timeout, then the `IdleShutdownCommand` is sent and the session is terminated. Given a device with an active session, when a new session is requested for the same device, then the existing session is returned (one-per-device enforcement).


### TEST-MCP-052

Given a Windows service running as LocalSystem, when `DesktopProcessLauncher.LaunchWithStdio` is called, then a process is created on the interactive desktop with redirected stdio pipes via `CreateProcessAsUser`. Given `LaunchVisible`, then a visible console window is created.


### TEST-MCP-053

Given an `appsettings.yaml` file with configuration overrides, when the server starts, then YAML values override `appsettings.json` values for matching keys. Given the YAML file is absent, then startup succeeds using JSON configuration only.


### TEST-MCP-054

Given the template service with a YAML file, when `GET /mcpserver/templates` is called with optional `category`, `tag`, and `keyword` query parameters, then a filtered list of `PromptTemplate` items is returned. When no filters are provided, all templates are returned.


### TEST-MCP-055

Given a valid `PromptTemplateCreateRequest`, when `POST /mcpserver/templates` is called, then a new template is persisted to YAML and returned with 201 Created. When a duplicate ID is submitted, then 409 Conflict is returned. When `PUT /mcpserver/templates/{id}` is called with partial update fields, only specified fields are changed. When `DELETE /mcpserver/templates/{id}` is called, the template is removed.


### TEST-MCP-056

Given a stored template with Handlebars content and declared variables, when `POST /mcpserver/templates/{id}/test` is called with variable values, then `PromptTemplateTestResult` contains the rendered content. When required variables are missing, then `MissingVariables` is populated and `Success` is false. When `POST /mcpserver/templates/test` is called with inline template content, the inline content is rendered without requiring a stored template.


### TEST-MCP-057

Given the Director TUI with a Templates tab, when `TemplateListViewModel.RefreshCommand` executes, then the CQRS `ListTemplatesQuery` flows through `ListTemplatesQueryHandler` → `ITemplateApiClient` → `TemplateClient` → REST API and populates the table view. When a template is selected and the test action is invoked via `TemplateDetailViewModel`, then `TestTemplateQuery` renders the template and displays output.


### TEST-MCP-058

Given `FileMarkerPromptProvider` with a valid `templates/default-marker-prompt.hbs.yaml` file, when `GetGlobalPromptTemplateAsync` is called, then the template content is returned and cached. When the file is missing, then `null` is returned and `MarkerFileService.DefaultPromptTemplate` is used as fallback.


### TEST-MCP-059

Given `TodoPromptProvider` with todo prompt templates stored in `IPromptTemplateService` by well-known IDs (`todo-status-prompt`, `todo-implement-prompt`, `todo-plan-prompt`), when the provider is queried, then file-loaded content is returned. When templates are missing from the store, then `TodoPromptDefaults` built-in constants are returned as fallback.


### TEST-MCP-060

Given `PairingHtmlRenderer` with pairing HTML templates stored in `IPromptTemplateService` by well-known IDs (`pairing-login-page`, `pairing-key-page`, `pairing-not-configured-page`), when rendering methods are called with substitution parameters, then `{errorBanner}`, `{apiKey}`, and `{serverUrl}` tokens are replaced. When templates are missing, then `PairingHtml` static method output is returned as fallback.


### TEST-MCP-061

Given `Mcp:AgentPool:Agents` configuration, when options bind and validate, then each definition accepts `AgentName`, `AgentPath`, `AgentModel`, `AgentSeed`, `AgentParameters`, `IsInteractiveDefault`, `IsTodoPlanDefault`, `IsTodoStatusDefault`, and `IsTodoImplementDefault`. Duplicate `AgentName` values (case-insensitive) or ambiguous defaults fail validation.


### TEST-MCP-062

Given one-shot or interactive requests with no `AgentName`, when context is `Plan`, `Status`, `Implement`, or `AdHoc`, then the default agent mapped for that intent is selected. Given an explicit `AgentName`, explicit assignment overrides default routing.


### TEST-MCP-063

Given one-shot request payloads, when both `promptTemplateId` and ad-hoc `promptText` are supplied or both are missing without resolvable context template, then the API returns 400. Given template-resolved mode, missing `id` returns 400.


### TEST-MCP-064

Given one-shot context without template ID, when context is `Plan`, `Status`, or `Implement`, then existing context-based template resolution is used. Given context `AdHoc` without template ID and no ad-hoc prompt text, then the API returns 400.


### TEST-MCP-065

Given prompt resolution requests with template ID, caller values, workspace-context values, and `id`, when rendering executes, then output includes `{id}` substitution and caller values override workspace-context values on key conflicts.


### TEST-MCP-066

Given no eligible pooled agent is idle, when one-shot requests are enqueued, then requests remain `queued` and transition to `processing` once an eligible agent becomes available, followed by terminal states (`completed`, `failed`, or `canceled`).


### TEST-MCP-067

Given queue operations, when move up/down is requested for queued items, then order changes correctly; when requested for the currently processing item, the operation is rejected. Cancel/remove semantics correctly update queue state and persisted metadata.


### TEST-MCP-068

Given pool lifecycle transitions, when queued/processing/completed/failed events occur, then notification SSE emits events in order with payload fields `AgentName`, `LastRequestPrompt`, and `SessionId`.


### TEST-MCP-069

Given multiple clients connected to a read-only response stream, when one client disconnects, then remaining subscribers continue receiving stream data and active pooled work is unaffected.


### TEST-MCP-070

Given a pooled agent processing a one-shot request, when an interactive voice connection targets that agent, then interactive linkage is established without canceling or reassigning the one-shot operation.


### TEST-MCP-071

Given an interactive stream connection, when the client disconnects, then `User is AFK.` is sent to the agent. When the client reconnects and stream establishment completes, then `User is here.` is sent. These messages are not sent for one-shot sessions.


### TEST-MCP-072

Given Director Agent Pool tab actions (connect, recycle, stop/start, queue move up/down, cancel/remove, free-form enqueue), when invoked from UI commands, then the correct REST endpoints are called and UI state refreshes from server snapshots and notifications.


### TEST-MCP-073

Given `McpServer.Support.Mcp` stateful services and registries, when architecture validation runs, then each authoritative data source is DI-owned (`singleton`/`scoped`), no stateful service is created outside DI, change notifications use `INotifyPropertyChanged`, and consumers pull current state from the source-of-truth service.


### TEST-MCP-074

Given TODO create/update and session log submit/append requests, when IDs violate canonical naming formats (`TODO persisted ids: ^[A-Z][A-Z0-9]*(?:-[A-Z0-9]+)+-\d{3}$ or ^ISSUE-\d+$`, `sessionId: <Agent>-<yyyyMMddTHHmmssZ>-<suffix>`, `requestId: req-<yyyyMMddTHHmmssZ>-<slugOrOrdinal>`), then APIs reject with validation errors and no data mutation occurs; valid IDs are accepted across YAML and SQLite TODO backends.


### TEST-MCP-075

Given `ChannelChangeEventBus`, when events are published with zero, one, or multiple subscribers, then publish does not throw and each active subscriber receives events independently; canceled subscriptions stop enumeration.


### TEST-MCP-076

Given TODO, session log, and repo mutation services, when create/update/delete-style operations succeed, then each service publishes one change event with the expected category/action/entityId values.


### TEST-MCP-077

Given extended mutation services (`ToolRegistryService`, `WorkspaceService`, `AgentService`), when representative create/update operations succeed, then each service publishes the expected category/action event.


### TEST-MCP-078

Given `GET /mcpserver/events`, when a client subscribes, then the response content type is `text/event-stream`.


### TEST-MCP-079

Given `GET /mcpserver/events?category=todo`, when a TODO change event is published, then the stream includes an `event: todo` payload containing the matching entity ID.


### TEST-MCP-080

Given category filtering on `/mcpserver/events`, when non-matching categories are published, then filtered subscribers do not receive those non-matching domain events.


### TEST-MCP-081

Given workspace-scoped GitHub auth endpoints, when a token is set via `PUT /mcpserver/gh/auth/token`, then `GET /mcpserver/gh/auth/status` reports `hasStoredToken=true`; when `DELETE /mcpserver/gh/auth/token` is called, the token is removed.


### TEST-MCP-082

Given GitHub OAuth bootstrap endpoints, when `GET /mcpserver/gh/oauth/config` is called, then effective configuration fields are returned; when OAuth is not fully configured, `GET /mcpserver/gh/oauth/authorize-url` returns 400 with a clear error.


### TEST-MCP-083

Given `GitHubCliService` with a stored workspace token, when GitHub commands are executed, then `IProcessRunner` receives a `ProcessRunRequest` containing `GitHubTokenOverride`; when no token exists and fallback is enabled, standard CLI execution is used.


### TEST-MCP-084

Given GitHub Actions workflow operations, when list/detail/rerun/cancel paths are invoked, then gh CLI commands and REST/client contracts for `/mcpserver/gh/actions/runs*` remain consistent and parse expected run/job/step metadata.


### TEST-MCP-085

Given natural-language workspace policy directives, when `POST /mcpserver/workspace/policy` or `workspace_policy_apply` is invoked with valid directives, then targeted workspace ban lists are mutated and invalid directives return structured 400 errors.


### TEST-MCP-086

Given audited copilot decoration, when invoke and streaming operations execute, then session-log submissions include `copilot_invocation` actions and completed status records.


### TEST-MCP-087

Given ingestion options and marker prompt generation for this repository, when host configuration post-processing runs, then repo-local src/McpServer.Cqrs and src/McpServer.Cqrs.Mvvm glob patterns are enforced, and marker output includes the Available Capabilities section without McpServer.UI.Core or McpServer.Director entries.


### TEST-MCP-088

Given direct website URL ingestion requests, when `POST /mcpserver/context/ingest-website` or `context_ingest_website` runs, then valid HTTP/HTTPS pages ingest as `external-web` sources, URL outcomes are returned, SSRF/private/link-local targets are blocked, redirects are bounded, and source dedup/update behavior is preserved by source key.


### TEST-MCP-089

Given a .NET 9 host application that registers the hosted Microsoft Agent Framework library against an MCP Server workspace, when the built-in agent workflow runs, then session log turns are created/updated through canonical identifiers, TODO plan/status/implementation operations execute through the existing MCP Server contracts, repository read/list/write tools browse repo-relative paths without host-specific glue code, local desktop process launch reuses the authenticated workspace desktop-launch contract, `mcp_powershell_session_*` tools execute commands inside a persistent in-process PowerShell session hosted by the agent itself, and host applications can drive the same local runspace interactively through `IMcpHostedAgent.PowerShellSessions`.


### TEST-MCP-090

Given representative controller and middleware failure paths across the server, when an unhandled exception produces HTTP 500, then the response body contains a non-empty detailed error description for the failed operation, excludes secrets and raw stack traces, and remains consistent across endpoints through the shared error-handling path.


### TEST-MCP-091

Given the admin configuration management surface, when configuration values are read or patched through the configuration controller and YAML helper, then effective settings are exposed as flattened key-value pairs, submitted YAML-backed keys are persisted and reloaded, and standard JWT Bearer admin authorization keeps the endpoints unavailable when OIDC is disabled.


### TEST-MCP-092

Given a TODO create request with id `ISSUE-NEW`, when GitHub issue creation succeeds, then the server persists the TODO using the canonical `ISSUE-{number}` id returned by GitHub, includes GitHub correlation metadata in the TODO note, and returns the canonical id from the create surface instead of the temporary alias.


### TEST-MCP-093

Given workspace-scoped GitHub CLI execution, when gh commands run with either a stored workspace token or fallback authentication, then the process runner receives the resolved workspace root as the working directory.


### TEST-MCP-094

Given an existing `ISSUE-{number}` TODO updated through any server TODO update surface, when the local update succeeds, then the server preserves the existing description, syncs title/state/priority metadata back to GitHub using canonical `priority: HIGH|MEDIUM|LOW` labels, and posts a GitHub issue comment describing the applied change set.


### TEST-MCP-095

Given an `ISSUE-NEW` TODO created through the HTTP API, when GitHub-origin comments are added and GitHub-to-TODO sync runs, then the TODO note gains the generated GitHub comment section without altering the TODO description. When the TODO priority changes and a TODO-authored note comment is appended, then the GitHub issue receives the canonical updated priority label and a GitHub comment containing the appended note text. When the GitHub issue is later closed externally and GitHub-to-TODO sync runs again, then the TODO is marked done.


### TEST-MCP-096

Given an empty authoritative SQLite TODO store and an existing `TODO.yaml`, when initialization runs and later authoritative mutations project back to YAML, then bootstrap import, deterministic projection ordering, projection-only YAML behavior, and preservation of `notes`, `completed`, and `code-review-remediation` metadata are all verified by automated tests.


### TEST-MCP-097

Given a TODO item mutated through create/update/delete and queried through storage, REST, typed client, and integration surfaces, when audit history is requested, then append-only ordered states, delete-history retention, not-found behavior, and explicit projection-failure classification are all verified by automated tests.


### TEST-MCP-098

Given a Parseable-bound log event with more than 250 structured properties and user properties that collide with reserved Parseable field names, when `ParseableEventFormatter` serializes the event, then the payload contains at most 250 top-level fields, canonical reserved metadata is preserved, and overflow non-reserved properties are deterministically omitted.


### TEST-MCP-099

Given the repository Azure DevOps pipeline definition, when tracked paths change on `main` or `develop` or through a pull request, then `azure-pipelines.yml` triggers the core CI workflow, runs config validation/build/test/docs/MSIX/package jobs with the documented branch and variable gates, and skips optional feed/docs publication safely when the required Azure DevOps variables are absent.


### TEST-MCP-100

Given a PowerShell `McpSession` workspace with an active session cached in `.mcpSession/current-session.json`, when the legacy `.mcpServer/session.yaml` wrapper is missing and the module is reinitialized or resolves a session without an explicit `Session` argument, then it reuses the cached current session object and session ID. When the session is completed, both cache files are removed.


### TEST-MCP-101

Given trust-bootstrap marker rendering and the public PowerShell bootstrap modules, when the marker signature is valid and `/health` echoes the submitted nonce exactly, then `McpSession`, `McpTodo`, and `McpContext` initialize successfully and proceed with MCP usage. When the signature is invalid or the nonce does not match, then each bootstrap module emits `MCP_UNTRUSTED`, does not probe additional endpoints, and aborts MCP usage before session-log or TODO traffic continues.


### TEST-MCP-102

Given the provider-factory, native encryption, and maintenance-command workstreams, when SQLite, PostgreSQL, and SQL Server are configured for clean-database integration runs, then provider-specific migrations apply successfully and the live encryption state matches the configured state. When encryption is enabled or disabled on an existing database, then the provider-specific transition workflow shall expose a no-data-loss maintenance procedure and dry-run plan before mutation, with automated dry-run tests covering SQLite SEE, PostgreSQL `pg_tde`, and SQL Server TDE command generation. SQL Server provider and migration integration coverage shall use self-managed SQL Server LocalDB instances that are created and torn down by the test harness, while SQL Server TDE validation shall run against a separate non-LocalDB SQL Server target because LocalDB cannot validate TDE.


### TEST-MCP-103

Given a Byrd execution TODO, when unit tests are not defined, then the service rejects transition to `Implementing`; when unit tests are defined through the test-plan API, then the TODO advances to `TestReady`.


### TEST-MCP-104

Given a Byrd execution TODO linked to requirements, session turns, and modified files, when bounded execution context or checkpoint delta context is requested, then the server returns only concise snippets, recent turn summaries, relevant files, artifacts, commits, and updated next action for that TODO.


### TEST-MCP-105

Given the Byrd execution REST controller, STDIO MCP tools, typed client, and `adb_step` surface, when representative phase creation, active TODO lookup, status progression, and screenshot validation calls are executed, then structured contracts remain stable and Android validation results are returned without arbitrary shell passthrough.


### TEST-MCP-106

Given requirements export with doc=all and format=wiki, when generation runs, then docs/Project/wiki contains both azure/ and github/ folders, each manifest includes generatedAtUtc, Azure includes `.order`, and GitHub includes `_Sidebar.md` and `_Footer.md`.


### TEST-MCP-107

Given wiki ingest with Azure and GitHub document folders, when manifest and file modified timestamps identify a newer source, then import selects that source; when the two checks disagree, import fails unless preferredWikiFormat is supplied.


### TEST-MCP-108

Given the REPL requirements workflow, when wiki export or import is invoked, then export returns format, docType, generatedAtUtc, outputRoot, and written file metadata, and import accepts path-keyed documents with per-document timestamps.


### TEST-MCP-109

Given Codex, Claude Code, Copilot, and Cline agent plugins, when requirements wiki workflows are used, then each plugin exposes the wiki requirements contract and routes generate/ingest envelopes without expecting archive bytes.


### TEST-MCP-110

Question CRUD (happy, validation, 404).


### TEST-MCP-111

Answer CRUD (orphan rejection on deleted question, cascade delete).


### TEST-MCP-112

Accept-answer flow (single-accept invariant, un-accept clears).


### TEST-MCP-113

Tag filter AND-semantics + empty-result case.


### TEST-MCP-114

Vote increment / decrement on Question and Answer; concurrency atomicity.


### TEST-MCP-115

Comment thread create / list / delete with depth-cap enforcement.


### TEST-MCP-116

FAQ endpoint projection shape, ordering, deeplink format.


### TEST-MCP-117

Search: created question/answer text is found via `IContextSearchService`; removed on delete.


### TEST-MCP-118

Author resolution precedence (body > API key > JWT > anonymous-rejected).


### TEST-MCP-119

Workspace isolation (mirror `EfTodoService_WorkspaceIsolationTests`).


### TEST-MCP-120

MCP STDIO tool parity for each REST endpoint.


### TEST-MCP-121

`QaClient` end-to-end against `CustomWebApplicationFactory`.


### TEST-MCP-122

`QaWorkflow` unit tests in `tests/McpServer.Repl.Core.Tests` (NSubstitute over `QaClient`); REPL agent-stdio integration test in `tests/McpServer.Repl.IntegrationTests` that spawns the host with `ReplChildProcessHelper`, sends a `workflow.qa.*` YAML envelope, asserts the response shape.


### TEST-MCP-123

PowerShell module Pester tests (if a `tools/powershell/tests/` pattern exists, otherwise smoke-script invoked from `./build.ps1 Test` or a new `ValidatePowerShell` target).


### TEST-MCP-124

Skill smoke test: each new `qa/SKILL.md` is loaded by the plugin packager and its frontmatter passes the standard skill validation script in each plugin repo.


### TEST-MCP-125

Audit emission tests: one audit row per mutation, correct `Action`, `Version` monotonic per `(EntityKind, EntityId)`, `Actor` populated via `IQaAuthorResolver`, `SnapshotJson` round-trips.


### TEST-MCP-126

Audit query tests: paging contract, filter combinations, empty-result case, workspace isolation (audits from workspace A invisible to workspace B).


### TEST-MCP-127

Vote audit: an `UPDATE ... SET VoteCount = VoteCount + @delta` plus an audit row are emitted in a single transaction (both succeed or both rollback). Audit row's `Actor` is populated from `IQaAuthorResolver`, so voter identity is captured per event.


### TEST-MCP-128

Answer-with-sources: round-trip `CreateAnswerRequest.Sources` -> `AnswerEntity.SourcesJson` -> `AnswerDto.Sources`; FAQ projection includes the sources array; deletion of an answer hard-deletes the sources via the existing cascade.


### TEST-MCP-129

Skill mandate text test: each sibling-plugin `skills/qa/SKILL.md` contains the exact mandatory rule block (regex match on the callout) and the `sources[]` schema example. Validation is a small PowerShell or `dotnet test` content-check (`tests/McpServer.Qa.Validation/SkillMandateTests.cs` or a `tools/plugin-skill-check.ps1` invoked from `./build.ps1 Test`).


### TEST-MCP-130

Close / duplicate flow tests: close-with-reason, reopen, mark-as-duplicate (canonical link both ways), FAQ excludes closed by default, FAQ surfaces duplicate redirect when requested with `?includeClosed=true`, audit rows captured per transition.


### TEST-MCP-131

Sanitization test corpus: XSS-payload corpus validates that every common attack vector is stripped on Question/Answer/Comment write; `bodyHtml` contains only allow-listed tags/attributes; raw `body` is preserved verbatim; round-trip Markdown -> HTML matches snapshot.


### TEST-MCP-132

FAQ wiki page generation test: build target produces deterministic Markdown matching the snapshot fixture, wiki index files updated, generated page renders cleanly in both Azure DevOps and GitHub wiki conventions (e.g., `_Sidebar.md` / `.order` references present).


### TEST-MCP-133

Voter-history endpoint: posting N votes from M distinct actors produces N audit rows; `GET /questions/{id}/voters` returns exactly those rows projected to `{ actor, action, createdAt }`; same for answers; workspace isolation enforced.


### TEST-MCP-134

One-vote-per-user enforcement: same actor posts vote_up twice -> second call is no-op (no counter change, no second audit row); actor posts vote_up then vote_down -> counter delta is -2, audit row recorded with action `vote_change`; actor revokes vote -> counter delta is -1, audit row `vote_revoke`; unique index prevents duplicate `QaVoteEntity` rows under concurrent calls (test with parallel writes against in-memory SQLite using `Task.WhenAll`).


### TEST-MCP-135

Current vote state endpoint: `GET /questions/{id}/votes` returns one row per active voter from `QaVoteEntity` after a sequence of apply / change / revoke calls; revoked voters do not appear; workspace isolation enforced.


### TEST-MCP-136

Test local read/write/restart during outage, version commit publication, project isolation and reviewed convergence using TEST-MCP-222..237. Retain explicit DirectProxy loop-protection and route tests. Replace LocalProxy hub-authority, queued-write and read-switch assertions for Dolt mode.

**Acceptance Criteria:**
- [ ] Given a local commit during outage, when reconnect runs, then history is exchanged without replaying the original command.

### TEST-MCP-137

Given templates/prompt-templates.yaml, when the marker-template contract tests run, then default-marker-prompt contains the frontier-to-implementation planning guidance, explicit requirements capture guidance, and TDD unit-test planning guidance.


### TEST-MCP-138

Unit and provider tests must fail red until WorkspaceService is database-authoritative and DbFkContractTests prove every WorkspaceId entity has a canonical Workspaces FK with non-cascade delete behavior. Non-memory FKs are required; MemoryEntity and MemoryIndexEntity use optional FKs because Global scope stores null WorkspaceId. Provider tests must prove the same physical constraints.

**Acceptance Criteria:**
- [ ] DbFkContractTests fails when a non-memory WorkspaceId entity lacks a required non-cascade Workspaces FK.
- [ ] Memory relationship tests prove optional Workspaces FKs accept Global null, reject orphan non-null workspace IDs, and preserve parent/index ownership consistency.
- [ ] SQLite, PostgreSQL, and SQL Server migrated physical schemas expose the expected FK nullability and delete action with existing rows preserved.

### TEST-MCP-139

Unit tests must fail red until persistent delete paths preserve rows through soft-delete metadata and every mutable entity writes DataAuditLog rows for create, update, and soft-delete operations.

**Acceptance Criteria:**
- [ ] A negative-control model with Cascade fails the memory relationship contract; the real EF model uses Restrict or NoAction.
- [ ] Provider tests soft-delete a memory and prove its version and index rows remain queryable for audit and recovery.
- [ ] Migrated SQLite, PostgreSQL, and SQL Server schemas have non-cascade MemoryId FKs and preserve seeded row counts.

### TEST-MCP-140

Unit and provider tests must fail red until TODO requirement links and requirement traceability links enforce FKs, missing requirements are backfilled, and SQLite, SQL Server, and PostgreSQL migrations preserve data.

**Acceptance Criteria:**
- [ ] Unit tests fail when TODO requirement links omit a durable TODO or Requirements FK.
- [ ] Unit tests fail when FR/TR/TEST traceability links omit source or target Requirements FKs.
- [ ] Provider migrations backfill missing requirement anchors and preserve existing TODO, requirement, and traceability rows.
- [ ] SQLite, SQL Server, and PostgreSQL migrations enforce the physical FKs without data loss.

### TEST-MCP-141

Add or update a documentation contract test proving docs/Development-Process-draft-v3.md captures the plan creation requirements for decision-complete frontier-model handoff plans, FR/TR/TEST traceability, TDD-first red/green behavior, and zero-failure zero-skip Byrd gates.


### TEST-MCP-142

Bats coverage must prove workflow.requirements.updateFr, updateTr, and updateTest accept priority changes and do not fail inside the Codex plugin wrapper.


### TEST-MCP-143

Validate that outstanding-session consolidation creates MCP-backed requirements and TODO traceability, inventories dirty workspaces, preserves unrelated changes, blocks unsafe deploys, and records zero-failure zero-skip validation gates before completion.

**Acceptance Criteria:**
- [ ] Build.Tests red cases verify a fresh run with a unique run ID accepts exactly the Nuke-emitted selected-project inventory and one fresh per-project TRX for every expected unit and provider project.
- [ ] Build.Tests red cases independently reject a missing expected project report and a duplicate project report.
- [ ] Build.Tests red cases reject stale reports from a prior run and reports whose run-start, source-file manifest, tool-version manifest, or candidate-source hashes do not match the current candidate.
- [ ] Build.Tests red cases reject total zero, zero discovery, executed less than total, failed greater than zero, skipped greater than zero, and notExecuted greater than zero.
- [ ] Build.Tests red cases reject Pester failed blocks or containers even when individual test counters appear green.
- [ ] Build.Tests red cases prove an earlier Pester, Nuke Test, or Build.Tests command failure blocks the gate even when a later command exits zero.
- [ ] Proposed concrete cases include SessionLifeUnitGateTests.Validator_AcceptsFreshRunInventoryAndCompleteReports, RejectsMissingExpectedProjectReport, RejectsDuplicateProjectReport, RejectsStaleReportFromPriorRun, RejectsZeroDiscoveryOrEmptyReport, RejectsSkippedOrNotExecutedTests, RejectsPesterFailedBlocksOrContainers, RejectsCandidateSourceManifestDrift, and RejectsEarlierCommandFailureEvenWhenLaterCommandSucceeds; names remain proposed until the P1 red-test review accepts them.

### TEST-MCP-144

Given a TODO description containing Markdown headings, lists, code fences, blank lines, leading indentation, and trailing content, create, update, read, audit, and projection paths preserve the exact meaningful formatting with zero failures and zero skips.


### TEST-MCP-145

Automated tests shall verify client request serialization, controller mixed-batch acceptance and whole-batch rejection, repository transaction rollback, and REPL schema validation for requirements batch commands.


### TEST-MCP-146

Plugin validation shall include shell syntax checks, Cline bridge JSON-stdio tests, Cline schema preflight tests, and JSON Schema parse checks for the published REPL request schema.


### TEST-MCP-147

Given agent-facing documentation, marker templates, pipeline references, and generated requirements wiki outputs, automated tests shall verify single-line JSON stdio guidance, current plugin registry guidance, existing pipeline file references, and Azure/GitHub wiki output file parity.


### TEST-MCP-148

Build.Tests SHALL verify build.ps1 relaunches through a PowerShell host with -NoLogo, -NoProfile, and -NonInteractive, Build.Tests pwsh.exe helpers include those flags, and live deployment guidance examples include those flags.


### TEST-MCP-149

Bats validation covers AC-SKILLS-001 through AC-SKILLS-006 for mcpserver-codex-plugin, mcpserver-claude-code-plugin, mcpserver-claude-cowork-plugin, mcpserver-copilot-plugin, and mcpserver-grok-plugin.

**Acceptance Criteria:**
- [x] Every target plugin contains non-empty SKILL.md files for sync-logs, commit-sync, and wrap-up. (evidence: Codex manifest Bats, Copilot skills Bats, and full Claude Code, Cowork, and Grok skills Bats passed.)
- [x] Every new skill has YAML frontmatter with name and description. (evidence: Shell Bats workflow skill frontmatter assertions passed.)
- [x] sync-logs documents status check, session/turn handling, dialog/action appends, background-session discovery, factual summary, and no raw REST. (evidence: Shell Bats sync-logs AC-SKILLS-003 assertions passed.)
- [x] commit-sync documents pause, repo-scope report, explicit acknowledgement, full dirty-tree staging, commit SHA capture, push result, and no force/rewrite behavior. (evidence: Shell Bats commit-sync AC-SKILLS-004 assertions passed.)
- [x] wrap-up documents marker trust, requirement reconciliation, wiki export, validation, commit/push, session-log reconciliation, and turn completion/failure. (evidence: Shell Bats wrap-up AC-SKILLS-005 assertions passed.)
- [x] Manifests or package files expose/package the new skills using each plugin's existing convention. (evidence: Codex/Claude/Grok skillsPath, Copilot skill entries, and Cowork skills directory convention validated.)

### TEST-MCP-150

Jest validation covers AC-SKILLS-001 through AC-SKILLS-006 for mcpserver-cline-plugin, mcpserver-cline-v2-plugin, and mcpserver-opencode-plugin.

**Acceptance Criteria:**
- [x] Every target plugin contains non-empty SKILL.md files for sync-logs, commit-sync, and wrap-up. (evidence: Cline, Cline v2, and OpenCode skills Jest tests passed.)
- [x] Every new skill has YAML frontmatter with name and description. (evidence: TypeScript skills Jest frontmatter assertions passed.)
- [x] sync-logs documents status check, session/turn handling, dialog/action appends, background-session discovery, factual summary, and no raw REST. (evidence: TypeScript sync-logs AC-SKILLS-003 assertions passed.)
- [x] commit-sync documents pause, repo-scope report, explicit acknowledgement, full dirty-tree staging, commit SHA capture, push result, and no force/rewrite behavior. (evidence: TypeScript commit-sync AC-SKILLS-004 assertions passed.)
- [x] wrap-up documents marker trust, requirement reconciliation, wiki export, validation, commit/push, session-log reconciliation, and turn completion/failure. (evidence: TypeScript wrap-up AC-SKILLS-005 assertions passed.)
- [x] package.json exposes or packages the skills directory using the plugin's existing distribution convention. (evidence: package.json files include skills/ and npm build/test passed for all TypeScript plugins.)

### TEST-MCP-151

Process validation covers red/green/final evidence and the zero-failure zero-skip focused validation gate for the workflow-skill rollout.

**Acceptance Criteria:**
- [x] Validation tests fail before the skills/manifest changes and pass after implementation, with red and green command output captured in session-log actions. (evidence: Red gate failures and green/final passing commands were run and recorded in session-log actions.)
- [x] Final validation has zero failures and zero skips in the executed focused scope. (evidence: Final Bats/Jest output reported all ok/pass and no skipped tests; git diff --check passed across all modified repos.)

### TEST-MCP-152

Unit and integration validation shall prove generated requirements exports render TEST descriptions readably and display acceptance criteria as a bulleted list for both GitHub and Azure wiki outputs.

**Acceptance Criteria:**
- [x] Focused tests fail before the renderer change because wiki testing output still uses dense table rows for descriptions. (evidence: Red run of RequirementsDocumentServiceTests failed on missing TEST-MCP-001 subsection before renderer update.)
- [x] Focused tests pass after the renderer change and assert AC bullets in both GitHub and Azure wiki outputs. (evidence: Focused service test run passed 10 of 10; combined requirements service and AC run passed 15 of 15.)
- [x] Final validation has zero failures and zero skips in the executed scope. (evidence: build Compile succeeded; focused RequirementsDocumentService and RequirementAcceptanceCriteria tests passed 15 of 15; RequirementsControllerTests passed 7 of 7; no skipped tests were reported.)

### TEST-MCP-153

Regression tests SHALL verify all plugin batch requirement methods accept unindented YAML records, indented YAML records, and inline JSON-array records while preserving nested acceptanceCriteria arrays and boolean isSatisfied fields.


### TEST-MCP-154

Given a TODO update payload that changes implementationTasks[].done and omits top-level done, when the plugin wrapper builds the TODO update HTTP body, then the body preserves nested task done values and omits parent done so the server cannot accidentally complete the TODO.

**Acceptance Criteria:**
- [x] Regression test fails if nested implementation task completion is promoted to top-level done. (evidence: Bats output reported ok 1 TODO HTTP body does not promote implementation task done to parent done in all five plugin repositories.)

### TEST-MCP-155

Given mocked successful and failed session/compact hook dependencies, when SessionStart, SessionEnd, PreCompact, and PostCompact scripts run, then each status-only path emits {} and PostCompact emits no additionalContext.

**Acceptance Criteria:**
- [x] Hook regression tests assert exact {} output for session-start, session-end, pre-compact, and post-compact. (evidence: tests/hooks.bats passed in the affected plugin repositories with exact-output assertions.)
- [x] Copilot has hook regression coverage equivalent to the affected script surface. (evidence: Added F:\GitHub\mcpserver-copilot-plugin\tests\hooks.bats and passed 6/6.)

### TEST-MCP-156

Verify GitHubCliService passes command-scoped safe.directory environment variables for workspace-scoped calls and uses gh --repo without workspace cwd when a repository is configured.


### TEST-MCP-157

Verify the PowerShell wrapper returns a non-zero result with a timeout diagnostic when a plugin helper command hangs beyond TimeoutSeconds, while normal helper wrapper tests still pass.


### TEST-MCP-158

Keyserver trust and audit tests SHALL verify party registration, manifest signing, manifest verification, replay nonce rejection, stale sequence rejection, expiry rejection, disabled/unknown party or key rejection, key rotation descriptor preservation, signed manifest trace lookup/reporting, and audit persistence.

**Acceptance Criteria:**
- [x] `TransactionSecurityControllerTests`, `TransactionSecurityClientTests`, `DurableTransactionSecurityStorageTests`, and `SeparateTransactionServiceIntegrationTests` cover keyserver trust and audit behavior with zero skipped tests in the executed scope.

### TEST-MCP-159

Subscriber commit and abort tests SHALL verify manifest trust, protected diffgram decrypt/hash validation, idempotent duplicate commit, conflict rejection, abort semantics, transaction status reporting, key-ring rotation, durable status, and concurrent commit/replay behavior.

**Acceptance Criteria:**
- [x] `TransactionSecurityControllerTests`, `DurableTransactionSecurityStorageTests`, `SeparateTransactionServiceIntegrationTests`, and subscriber-focused transaction tests cover accepted, rejected, pending, committed, and aborted status paths.

### TEST-MCP-160

Real keyserver/subscriber integration tests SHALL validate the separate keyserver and subscriber hosts without mocks, including valid commit, tampered manifest, stale sequence, encrypted-body mismatch, subscriber key-ring configuration, and file-backed key provisioning.

**Acceptance Criteria:**
- [x] `SeparateTransactionServiceIntegrationTests` and durable transaction-security integration coverage pass with zero failures and zero skips.

### TEST-MCP-161

MCP transaction gating tests SHALL verify coordinator commit, degraded, rollback, durable timeout cancellation, and pub-sub handoff/replay/retention for QuadBrain brain-slot.invoke and brain-slot.weight-update (and other RequiresKeyserver operations). Generic REPL client protected-namespace policy remains in this TEST. First-party non-QuadBrain mutations (TODO, requirements, session-log including QBAgent, memory, repo, prompt templates, tool registry, GitHub, GraphRAG, voice, agent pool, ingest, context, federation apply/control) are governed by FR-MCP-173 / TEST-MCP-221 and SHALL persist without coordinator/keyserver; they are not fail-closed under this TEST. Covered by TurnTransactionCoordinatorTests, BrainSlotInvocationTransactionTests, QuadBrainOrchestrationServiceTests, and remaining TEST-MCP-168 pub-sub tests. Zero failures and zero skips in the executed QuadBrain/coordinator scope.

**Acceptance Criteria:**
- [ ] TurnTransactionCoordinatorTests prove ExecuteAsync signs and commits for brain-slot.invoke when Enabled and RequiredForMutations are true, and bypasses SignManifestAsync for todo.update.
- [ ] BrainSlotInvocationTransactionTests and QuadBrainOrchestrationServiceTests prove brain-slot.invoke and brain-slot.weight-update still hit ITurnTransactionCoordinator.
- [ ] Generic REPL client protected-namespace policy tests remain in this TEST. Non-QuadBrain TransactionGated adapter persist/bypass is TEST-MCP-221, not this TEST.

### TEST-MCP-162

Transaction traceability/import tests SHALL prove FR-MCP-118 through FR-MCP-128, transaction TR records, TEST-MCP-158 through TEST-MCP-173, and live TODO references resolve without placeholder transaction-plan entries.

**Acceptance Criteria:**
- [x] `TurnTransactionPlanArtifactTests.TransactionPlanRequirements_AreConcreteAndMapped` fails if transaction FR/TR/TEST records regress to placeholder backfills or lose matrix/mapping rows.

### TEST-MCP-163

Deferred-scope documentation tests SHALL prove remaining future autonomous Quad-Model branches, direct agent execution, desktop launch, tunnels, workspace/auth/server configuration, full remote/runtime compensation, complete delayed-rollback isolation, bucket/GitHub compensation, quarantine/fine-tuning automation, implicit fallback behavior, and full key-rotation lifecycle automation remain explicit future work rather than silently reported as complete.

**Acceptance Criteria:**
- [x] TurnTransactionPlanArtifactTests.PlanArtifacts_PreserveDeferredScopeAndDesignRounds validates deferred scope and design artifacts while distinguishing authorized Quad-Brain branches from remaining future scope. (evidence: tests/McpServer.Support.Mcp.Tests/Documentation/TurnTransactionPlanArtifactTests.cs)

### TEST-MCP-164

aiUnit plan review tests SHALL validate committed aiUnit run-log evidence for PLAN-TURNTRANSACTIONS-001 and fail on critical/high findings.

**Acceptance Criteria:**
- [x] PlanTransactionReviewTests validates the original committed aiUnit JSON run log for PLAN-TURNTRANSACTIONS-001, its reviewed scope, pass status, and absence of critical or high findings. (evidence: Git commit dd502e001f4ea9c4b7c175cee9d8c0b27b7b56cf blob 8f046a33caf8c0e04d74ac7f67628df5e86145e1; tests/McpServer.PlanReview.Tests/TestResults/original-runlog-green.trx (1 passed, 0 failed, 0 skipped))
- [x] The byte-identical original run log is copied as a test resource and read from test output; running the test does not use a repository path or write docs/reviews. (evidence: tests/McpServer.PlanReview.Tests/Fixtures/README.md; SHA-256 D826A458802C3252EEE88D898D633E610331506D186350D54E71573686B51878; original-runlog-green.trx)

### TEST-MCP-165

Imported diagram preservation tests SHALL validate all six imported Mermaid diagrams, stable IDs, imported source references, and repo annotations.

**Acceptance Criteria:**
- [x] `TurnTransactionPlanArtifactTests.ImportedPlan_PreservesAllSixMermaidDiagramIds` covers AD-TXN-001, AD-CURIOSITY-001, SD-DIFFGRAM-001, AD-AOT-001, AD-WEIGHT-001, and ARCH-QUAD-001.

### TEST-MCP-166

Keyserver manifest diagram tests SHALL derive coverage from SD-DIFFGRAM-001 signing, verification, invalid, and valid branches.

**Acceptance Criteria:**
- [x] Keyserver tests cover manifest sign/verify, hash validation, replay/sequence rejection, and signed manifest trace behavior.

### TEST-MCP-167

Subscriber diagram tests SHALL derive coverage from SD-DIFFGRAM-001 subscriber decrypt, hash, commit, reject, duplicate, abort, and status branches.

**Acceptance Criteria:**
- [x] Subscriber tests cover protected-envelope commit, old-key decrypt, rotated-key decrypt, abort, and status lifecycle behavior.

### TEST-MCP-168

End-to-end turn transaction diagram tests SHALL derive coverage from AD-TXN-001 commit, subscriber unavailable, degraded, and no-success-before-ack branches.

**Acceptance Criteria:**
- [x] Coordinator and transaction pub-sub tests cover signed manifest handoff, subscriber commit acknowledgement, timeout, degraded status, and durable replay.

### TEST-MCP-169

Degraded rollback reconciliation tests SHALL validate AD-TXN-001 and AD-AOT-001 in-scope rollback/audit behavior while requiring AoT execution to use the authorized ArbiterOfTruth transaction path.

**Acceptance Criteria:**
- [x] Transaction-gated services and pub-sub tests verify rollback compensation, rollback failure reporting, durable pending-commit cancellation, additive audit evidence, and authorized AoT transaction routing. (evidence: BrainSlotInvocationTransactionTests and TurnTransactionPlanArtifactTests)

### TEST-MCP-170

Quad scope enforcement tests SHALL prove Curiosity admission, weight updates, AoT execution, and quad orchestration execute only through FR-MCP-129 through FR-MCP-135 authorization gates, while unrelated autonomous branches remain fail-closed.

**Acceptance Criteria:**
- [x] Plan artifact tests validate the implemented/deferred split and reject stale claims that authorized AoT, weight update, or full orchestration branches remain disabled. (evidence: TurnTransactionPlanArtifactTests.PlanArtifacts_PreserveDeferredScopeAndDesignRounds)

### TEST-MCP-171

Quad architecture conformance tests SHALL validate ARCH-QUAD-001 component mapping, trust boundaries, authorized quad branches, and remaining future branches.

**Acceptance Criteria:**
- [x] Plan artifact tests validate architecture/design artifacts, repo component references, authorized branch routing, and remaining future branch documentation. (evidence: TurnTransactionPlanArtifactTests.PlanArtifacts_PreserveDeferredScopeAndDesignRounds)

### TEST-MCP-172

Architecture Round 1 conformance tests SHALL validate trust model, component boundaries, storage boundaries, threat model, rollback/audit decisions, and gap analysis.

**Acceptance Criteria:**
- [x] `TurnTransactions-Architecture-Round1.md` is covered by `TurnTransactionPlanArtifactTests`.

### TEST-MCP-173

Design Round 2 conformance tests SHALL validate DTOs, entities, options, interfaces, endpoint contracts, reason codes, audit payloads, XMLDoc obligations, and AC-to-test mapping.

**Acceptance Criteria:**
- [x] `TurnTransactions-Design-Round2.md`, `TurnTransactions-Mutation-Endpoint-Audit.md`, requirements docs, matrix, and mappings are covered by `TurnTransactionPlanArtifactTests`.

### TEST-MCP-174

Brain slot documentation and plan artifact coverage SHALL prove FR-MCP-129 through FR-MCP-135, TR-MCP-QUAD-001 through TR-MCP-QUAD-007, TEST-MCP-174 through TEST-MCP-185, diagram annotations, and the AD-CURIOSITY-001-BR-EXTERNAL, AD-AOT-001, AD-WEIGHT-001, and full quad orchestration implementation split are present.

**Acceptance Criteria:**
- [x] TurnTransactionPlanArtifactTests fails if brain-slot requirement IDs, diagram annotations, mapping rows, or matrix rows are missing. (evidence: TurnTransactionPlanArtifactTests)

### TEST-MCP-175

Brain slot durable registry coverage SHALL prove workspace-scoped CRUD, role validation, one enabled slot per workspace and role, replaceExisting replacement audit, soft delete/disable semantics, credentialReference-only persistence, status projection, and workspace isolation.

**Acceptance Criteria:**
- [x] BrainSlotRegistryServiceTests covers create, update, enable, disable, delete, replacement, audit, readiness, and workspace isolation. (evidence: BrainSlotRegistryServiceTests)

### TEST-MCP-176

Brain slot REST, client, and STDIO contract coverage SHALL prove list/get/upsert/delete/enable/disable/status/invoke/orchestrate/aot-reconcile/weight-update routes serialize the public DTOs correctly, hide raw credentials, enforce AgentManager policy behavior, and preserve workspace/auth propagation.

**Acceptance Criteria:**
- [x] BrainSlotsControllerTests, BrainSlotClientTests, BrainSlotContractArtifactTests, and plugin tests cover every public brain-slot operation. (evidence: BrainSlotsControllerTests; BrainSlotClientTests; BrainSlotContractArtifactTests; brain-slots.test.ts)

### TEST-MCP-177

Brain slot provider and credential coverage SHALL prove env:, config:, and file: credential references resolve without persistence or response leakage; OpenAI and OpenAI-compatible client creation validates endpoint policy; disallowed hosts, loopback without explicit allowance, timeout, and cancellation fail closed without live network dependency.

**Acceptance Criteria:**
- [x] BrainSlotCredentialResolverTests and fake invocation/provider tests never require live network credentials. (evidence: BrainSlotCredentialResolverTests and fake provider coverage)

### TEST-MCP-178

Brain slot transaction admission coverage SHALL prove execution is rejected unless brain-slot execution and required turn transactions are enabled, no output is returned before subscriber commit, commit failure/timeout/degradation discards output, and diffgrams contain slot metadata and hashes.

**Acceptance Criteria:**
- [x] BrainSlotInvocationTransactionTests covers disabled gates, failed commits, delayed commits, and committed output return. (evidence: BrainSlotInvocationTransactionTests)

### TEST-MCP-179

Curiosity admission coverage SHALL prove only CuriosityEngine can request GraphRAG/context admission, admission happens only after committed subscriber acknowledgement, failed commits do not inject model output into cache/GraphRAG, and Left/Right/Arbiter invocations never mutate cache.

**Acceptance Criteria:**
- [x] BrainSlotInvocationTransactionTests and BrainSlotContainmentTests cover committed Curiosity admission and rejected non-Curiosity admission. (evidence: BrainSlotInvocationTransactionTests; BrainSlotContainmentTests)

### TEST-MCP-180

Quad containment coverage SHALL prove AoT reconciliation execution, weight update execution, and full automatic quad orchestration are available only through explicit FR-MCP-134/FR-MCP-135 gates, while non-Curiosity GraphRAG mutation and implicit fallback model behavior remain fail-closed.

**Acceptance Criteria:**
- [x] QuadBrainOrchestrationServiceTests covers the authorized quad branches and BrainSlotContainmentTests covers the remaining cache-mutation boundary. (evidence: QuadBrainOrchestrationServiceTests; BrainSlotContainmentTests)

### TEST-MCP-181

Quad orchestration service coverage SHALL prove full Quad-Brain orchestration rejects non-ready workspaces, invokes roles through transaction-gated slots in the required order, and returns final committed AoT output with role transaction metadata.

**Acceptance Criteria:**
- [x] QuadBrainOrchestrationServiceTests covers ready and non-ready orchestration paths. (evidence: QuadBrainOrchestrationServiceTests)

### TEST-MCP-182

AoT reconciliation execution coverage SHALL prove AoT reconciliation executes through the ArbiterOfTruth slot, includes Left/Right/Curiosity evidence, returns committed output only after subscriber acknowledgement, and fails closed without fallback.

**Acceptance Criteria:**
- [x] QuadBrainOrchestrationServiceTests covers Arbiter invocation and committed final output. (evidence: QuadBrainOrchestrationServiceTests)

### TEST-MCP-183

Quad weight update coverage SHALL prove approved weight updates persist weights and versions with audits, while missing approvals, stale versions, invalid roles, disabled slots, and invalid weights are rejected without mutation.

**Acceptance Criteria:**
- [x] QuadBrainOrchestrationServiceTests covers approved persistence/audit and missing-approval rejection. (evidence: QuadBrainOrchestrationServiceTests)

### TEST-MCP-184

Quad public contract parity coverage SHALL prove REST, client, STDIO, and Node plugin surfaces expose orchestration, AoT reconciliation, and weight update contracts consistently.

**Acceptance Criteria:**
- [x] BrainSlotsControllerTests, BrainSlotClientTests, BrainSlotContractArtifactTests, and brain-slots.test.ts cover public parity. (evidence: BrainSlotsControllerTests; BrainSlotClientTests; BrainSlotContractArtifactTests; brain-slots.test.ts)

### TEST-MCP-185

Quad traceability closure coverage SHALL prove FR-MCP-134 through FR-MCP-135, TR-MCP-QUAD-005 through TR-MCP-QUAD-007, TEST-MCP-181 through TEST-MCP-185, and the imported diagrams no longer describe AoT, weight updates, or full quad orchestration as deferred once implemented.

**Acceptance Criteria:**
- [x] TurnTransactionPlanArtifactTests covers the implemented/deferred split and matrix rows. (evidence: TurnTransactionPlanArtifactTests)

### TEST-MCP-186

Tests SHALL verify the ACID tightly coupled Microsoft Agent Framework profile metadata, strict option defaults, filtered model-visible tools, serialized function invocation settings, DI compatibility, and backward compatibility for default hosted-agent registration.

**Acceptance Criteria:**
- [x] A red test fails until the ACID profile metadata and option defaults are implemented.
- [x] A red test fails until ACID run options filter unsafe tools and preserve serialized function invocation.
- [x] A regression test proves default non-ACID hosted-agent registration still exposes the existing tool surface.
- [x] Executed ACID profile tests finish with zero failed and zero skipped tests.

### TEST-MCP-187

RETIRED 2026-07-20 by FR-MCP-142 and TR-MCP-QB-001. This test covered the hosted coding agent reaching QuadBrain orchestration through the mcp_quadbrain_coding_execute tool. That tool has been removed from the shared hosted-agent catalog because it exposed a QuadBrain capability to every McpServer.McpAgent host rather than to QBAgent alone, and it was already dead for QBAgent since QuadBrainInternalToolExecutor had no case for it. Its coverage is replaced by absence assertions under TEST-MCP-193: McpHostedAgentAdapterTests.AcidRuntime_ExposesNoQuadBrainSurface, HostedAgentQuadBrainAbsenceTests (registration functions, attached run-option tools, and QBAgentDefinition tool-name lists), and HostedAgentWorkflowIntegrationTests.AddMcpServerMcpAgent_SharedToolCatalog_ContainsNoQuadBrainTool. QuadBrain coding work continues to run server-side through POST /v1/chat/completions, which QBAgent invokes as an OpenAI-compatible model; that path keeps its own integration coverage.

**Acceptance Criteria:**
- [x] A prompt-array integration test invokes `mcp_quadbrain_coding_execute` for multiple coding-task prompts and asserts the request path, payload, metadata, and committed response shape.
- [x] An ACID profile test proves the Quad Brain coding tool is exposed while unsafe tools remain blocked.
- [x] Tests use an in-memory MCP HTTP handler and do not require live external model credentials or network calls.
- [x] Executed ACID profile tests finish with zero failed and zero skipped tests.

### TEST-MCP-188

Registered 2026-07-20 to close a pre-existing traceability drift: this id was cited at tests/Build.Tests/DocumentationGuidanceTests.cs:35 but existed in neither the MCP requirements store nor docs/Project/Testing-Requirements.md, so a naive next-free-id calculation would have collided with live code. The test verifies that the workspace marker template pins the PowerShell and Node runtime guidance agents depend on: DocumentationGuidanceTests asserts the generated marker prompt instructs agents to invoke PowerShell as pwsh.exe from PATH rather than hard-coding an absolute install path, and that Node usage guidance is present, so that agents on hosts with WindowsApps or MSIX PowerShell layouts still resolve a working runtime. Fixture: the rendered marker prompt template read from the repository. This entry documents existing coverage; no behavior changed when it was registered.


### TEST-MCP-189

Validates FR-MCP-140 and TR-MCP-SEC-005. Unit: the emitted AGENTS-README-FIRST.yaml signature block contains a fields array and a format string, and the fields array lists exactly the canonical marker-v1 payload field names in the order BuildSignaturePayload emits them. Unit, byte-compatibility gate: the HMAC-SHA256 signature value computed for a fixed known marker is unchanged by the refactor, proving the six existing independent verifiers (McpSession.psm1, plugins lib-ps and lib-sh marker resolvers, lib-node and mcp-repl-ts TypeScript resolvers, mcpserver-agent-core marker-trust.ts, MarkerFileClientOptionsResolver.cs) continue to validate. Unit, conditional tail: a marker written with an agentPlugins contract emits the agentPlugins.policy and agentPlugins.contractDigest names in fields, and a marker written without one does not. Unit, drift guard: the canonical key order documented in docs/REPL-AGENT-GUIDE.md matches SignaturePayloadFields exactly, so the prose specification cannot drift from the code.


### TEST-MCP-190

Validates FR-MCP-141 and TR-MCP-SVC-002. Unit: ResolveExecutable skips a PATH entry under Microsoft\WindowsApps that contains a zero-byte alias stub of the requested name, and returns a real executable from a later PATH entry instead. Unit, false-positive guard: a PATH entry under C:\Program Files\WindowsApps, the genuine MSIX install root, is NOT skipped, so packaged executables such as the Store PowerShell remain resolvable; the guard matches only the Microsoft\WindowsApps alias directory. Unit: when the only candidate lies under Microsoft\WindowsApps, resolution reports not-found rather than returning the unusable stub path.


### TEST-MCP-191

Validates FR-MCP-141 and TR-MCP-TUN-004. Unit: NgrokTunnelProvider constructed with an IProcessEnvironmentService applies the interactive user's USERPROFILE, HOME, APPDATA, and PATH to the child ProcessStartInfo it builds for the ngrok process. Unit: the provider resolves the ngrok binary through ResolveExecutable against that enriched PATH rather than passing the literal string ngrok as the file name. Unit: when the binary cannot be resolved the provider logs at Warning rather than Error, and the emitted message names both the Windows-service or Store-alias cause and the remedies. Note that these paths are dormant under the shipped configuration (Tunnel Provider empty, Ngrok.Enabled false), so the coverage is unit-level rather than end to end.


### TEST-MCP-192

Validates TR-MCP-SEC-006 under FR-MCP-129 and FR-MCP-134. Unit: a brain slot whose party id was renamed to brain-slot:creativity, with an active signing key still registered only under the legacy brain-slot:left-hemisphere party, becomes ready after reconciliation, and the key material under the new key id brain-slot:creativity:signing:1 is byte-identical to the legacy key material. Unit, preservation: the legacy party row and legacy key row still exist and remain active after reconciliation, so historical diffgram signatures that reference the legacy key id stay verifiable; the operation is a copy, never a move. Unit, idempotence: running reconciliation twice performs no second write and leaves exactly one key per party id. Unit, no-op paths: reconciliation does nothing when the new party already has an active signing key, and does nothing when no legacy party or key exists, and it never generates new key material in either case. Unit: the same mapping holds for Logic from the legacy brain-slot:right-hemisphere party, while CuriosityEngine and ArbiterOfTruth are untouched.


### TEST-MCP-193

Validates FR-MCP-142 and TR-MCP-QB-001. Absence tests, each written to fail if the surface returns. Node: the shared plugin core exports no brainSlotTools symbol and allToolDescriptors contains no descriptor whose name starts with brain_slot, asserted over the built package rather than the source. Node: dispatching a brain_slot name through the host context throws Unknown tool. Server: the MCP tool surface assembled from the Support.Mcp assembly contains no tool named brain_slot_ anything, asserted by scanning the registered McpServerTool names so the test survives a future file reappearing under a different name. Repl: resolving the client passthrough name BRAINSLOTS fails to resolve rather than returning BrainSlotClient. Agent framework: the shared hosted-agent tool catalog contains no tool name containing quadbrain. Registry: no file matching brain_slot_*.json exists under mcps. Positive control that the server path survives: POST /v1/chat/completions still reaches QuadBrain orchestration and QBAgentChatClientFactory still targets model id QuadBrain at the marker baseUrl, so the removal cannot be satisfied by breaking QBAgent.


### TEST-MCP-194

Validates TR-MCP-SYNC-001. Build.Tests source-convention checks over build/Build.SyncAgentPlugins.cs, following the existing BuildTargetTests read-the-source idiom: (1) the source names the version-less stable vendor file sharpninja-mcpserver-plugin-core.tgz; (2) the source contains no versioned tarball literal matching sharpninja-mcpserver-plugin-core-digits.digits.digits.tgz, so a future hard-coded version cannot return; (3) the source asserts the packed tarball version against plugins/core/lib-node/package.json, pinned by requiring the assertion code to reference the package.json version read. Red state before the fix: the versioned constant sharpninja-mcpserver-plugin-core-0.1.0.tgz is present and the stable name is absent.


### TEST-MCP-195

Pester in plugins/core covering FR-MCP-170/171/172: (1) Invoke-WorkflowAppendDialog for an existing current-turn does not call client.SessionLog.SubmitAsync and does call AppendDialogAsync or POST dialog. (2) Invoke-ReplPersistTurn on HTTP 503 backend_unavailable returns false, sets degraded/queued details, leaves failsafe, does not throw. (3) Failsafe drain on SubmitAsync timeout/503 aborts without drainAttempts increment, without ReplFailsafeDrainCompleted latch, without Failsafe queue drain failed on stderr, and a later drain replays. (4) getFr EXIT 0 with body before 30s when a queued session_submit 503s.

**Acceptance Criteria:**
- [x] Invoke-WorkflowAppendDialog for an existing current-turn does not call client.SessionLog.SubmitAsync and does call AppendDialogAsync or POST dialog. (evidence: plugins/core test-fixtures; tests/McpServer.Repl.Core.Tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Invoke-ReplPersistTurn on HTTP 503 backend_unavailable returns false, sets degraded/queued details, leaves failsafe, does not throw. (evidence: plugins/core test-fixtures; tests/McpServer.Repl.Core.Tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Failsafe drain on SubmitAsync timeout/503 aborts without drainAttempts increment, without ReplFailsafeDrainCompleted latch, without Failsafe queue drain failed on stderr, and a later drain replays. (evidence: plugins/core test-fixtures; tests/McpServer.Repl.Core.Tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] getFr EXIT 0 with body before 30s when a queued session_submit 503s. (evidence: plugins/core test-fixtures; tests/McpServer.Repl.Core.Tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Get-ReplMethodTimeoutSeconds during drain for client.SessionLog.SubmitAsync returns REPL_FAILSAFE_DRAIN_TIMEOUT default 120 or REPL_TIMEOUT when that is greater, never 2. (evidence: plugins/core test-fixtures; tests/McpServer.Repl.Core.Tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] A failsafe SubmitAsync that succeeds within that budget is replayed and the yaml is removed. (evidence: plugins/core test-fixtures; tests/McpServer.Repl.Core.Tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Nested drain while ReplRawInFlight is set is deferred; getFr still EXIT 0 with body before 30s when a queued session_submit 503s. (evidence: plugins/core test-fixtures; tests/McpServer.Repl.Core.Tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-MCP-196

C# tests covering FR-MCP-170 and TR-MCP-PERSIST-004: AppendProcessingDialogAsync appends items and GET returns them. Missing turn is 404 classified not-found retryable false. Concurrent TODO query during SubmitAsync does not yield backend_unavailable when the SQLite file is valid. GET /health?nonce= still echoes nonce.


### TEST-MCP-221

Unit tests SHALL prove: (1) TurnTransactionKeyserverScope.RequiresKeyserver is true only for brain-slot:/brain-slot./quadbrain. and false for todo.update, requirements.fr.update, sessionlog.submit, memory.add, repo.write, github.cli, workflow.todo.update, federation.control, context.mutate, and requirements.ingest; (2) TransactionGated adapters and TransactionalTodoWorkflow persist/succeed while CapturingCoordinator.Request stays null even when TurnTransactions.Enabled and RequiredForMutations are true and the coordinator would reject or is degraded; (3) brain-slot.invoke still hits the coordinator; (4) TurnTransactionCoordinator.ExecuteAsync bypasses SignManifestAsync for todo.update. Covered by TurnTransactionKeyserverScopeTests, TransactionGated*Tests, TransactionalTodoWorkflowTests, TurnTransactionCoordinatorTests, BrainSlotInvocationTransactionTests. Zero failures and zero skips in those classes.


### TEST-MCP-222

Verify FR-MCP-174 and TR-MCP-FEDERATION-001 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given A/main=C0 and the hub link is down, when A changes TODO T1.title from old to local, then the local API succeeds, a local reread returns local, and no hub request or history commit occurs. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case EditRunsOnLocalDolt.*LG. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given H/main=C0 and the gateway is stopped, when H edits T1.title, then H persists it locally while remote/main remains C0. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case EditRunsOnLocalDolt.*HUB. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given the prior offline edit, when the application and Dolt restart, then T1.title remains local and main remains C0 until an explicit version commit. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case EditRunsOnLocalDolt.*restart: True. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)

### TEST-MCP-223

Verify FR-MCP-175 and TR-MCP-FEDERATION-002 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given main=C0 and remote=C0, when SaveChanges persists T1.title=draft, then main and remote stay C0 and no publication intent is emitted. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text: given main=C0 and remote=C0, SaveChanges of T1.title=draft leaves both heads at C0 and emits no publication intent. AssertSaveAsync saves draft and AssertDraft requires dirty, local C0, published C0, empty authored history, and empty publication intents. The native probe reads DOLT heads and the TodoItems title through a separate MySQL connection, and labels the baseline C0. CommitContractUsesRealStores scenario draft save Passed on PAYTON-LEGION2 and LAB-OMARCHY at this head. Phase 0 tasks 002 and 009 only bind the disposable harness and are not this acceptance. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)
- [x] Given that draft and a valid preview, when commit request R1 succeeds, then main=A1, the reply says committed_locally, and one recoverable publication intent targets A1. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text: after the draft and a valid preview, commit R1 succeeds with main=A1, committed_locally, and one recoverable publication intent targeting A1. AssertCommitAsync requires preview head C0 and working set W1, then reply 201 committed_locally A1, one authored commit A1 parent C0 for request 733477c8-974b-4877-9356-3a8b2ddcb948, and publication intents exactly A1. The published head stays C0 because the intent is recoverable and not yet a remote publication. Scenario explicit commit Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)
- [x] Given B has a draft and desired head A1, when B polls, then outcome=waiting_local_work, B/main=C0 and the draft value is unchanged. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text: B with a draft and desired head A1 polls to waiting_local_work, B/main stays C0, and the draft is unchanged. AssertPollAsync requires that outcome and AssertDraft keeps the draft value, both heads at C0, and no commit or intent. The probe creates an incoming candidate and calls AssessIncomingAsync. Scenario incoming poll Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)
- [x] Given A1 committed while disconnected and a crash before intent persistence, when A restarts, then history scanning rediscovers A1 exactly once and publishes it after reconnect. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text matches the live FR text. The contract commits offline, stops before intent persistence, requires local history A1 with empty pending and published, restarts and scans twice without a second intent, then reconnects, imports unrelated B1, and publishes A1 exactly once. PublicationIntentRecoveryBindingTests.OfflineCommitDiscoveredAfterRestart Passed on both hosts. Live FR-MCP-175 already has isSatisfied true from the prior C4 record, so the FR row is existing evidence and is not a writeback. The paired TR and TEST copies were still unsatisfied on the live read and may be written back. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | Live FR evidence cites GrokCode-20261211T055638Z-plugin-session req-20261211T060457Z-001-phase4-hostile-validation. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)

### TEST-MCP-224

Verify FR-MCP-176 and TR-MCP-FEDERATION-003 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given LAB path /home/sharpninja/github/McpServer and LEGION path F:/github/McpServer, when both enroll as ProjectId Atlas, then both reference Atlas and retain their distinct local paths. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case ResolvesEnrollmentByHostPath. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given target has TODO X, when clone is requested, then409 target_not_empty leaves X and all target files unchanged. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: a target that has TODO X refuses clone with 409 target_not_empty and leaves X and all target files unchanged. NonemptyClone asserts the manifest Todo:X and file:hold-note, the 409 code, and an unchanged manifest and published head after the refusal. FederationInitialCloneBindingTests.NonemptyTargetRefusesWithoutReplacingFiles calls that scenario and Passed on both hosts in the phase 5 migration TRX. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase5/FederationEnrollmentContract.cs NonemptyClone | FederationInitialCloneBindingTests.NonemptyTargetRefusesWithoutReplacingFiles | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T131934-p5w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\linux-cache-repair-29740a20\migration-native\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [x] Given node A has only Atlas membership, when it enrolls or clones SecretProject, then403 unauthorized_project returns no rows, objects or project existence details. (evidence: Phase 5 independent acceptance AGREE 99/99 on 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Tasks TASK-FEDPH5-001, TASK-FEDPH5-006, TASK-FEDPH5-007. EnrollmentRequiresAnActiveDurableProjectReferenceToken enrolls Secret and a foreign owner with the Atlas token. AssertDenialAsync requires HTTP 403, code unauthorized_project, and null error details. The same test denies foreign and conflicting native roots with PermissionDenied unauthorized_project before any upload witness call. No project-existence payload is accepted by the denial helper. Sources C:/Users/kingd/p5-gate-repair-20261211/TestResults/20261211T113633-p5w-federation/federation-providers/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase5-20261208/phase5-29740a20-review-drafts/lab-portable-delta/terminal-federation/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase5/FederationHubIdentityBindingTests.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase5-pass.json (SHA256 04BEE1141A5E788E9D37FC3D20FE7BB6E5BAC5126FFC16C327B6EECE7B318E46). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [ ] Given Atlas is discoverable but A has a nonempty destination, when each plugin selects Atlas and attempts enrollment/clone, then it displays ProjectId, selected branch and409 target_not_empty with remediation; no database is overwritten and no different project is selected.

### TEST-MCP-225

Verify FR-MCP-177 and TR-MCP-FEDERATION-004 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given main T1.title=main and feature/search T1.title=feature, when alternating pooled reads run100 times, then each returns only its selected value. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case ProjectBranchContextBindingTests\.PooledConnectionDoesNotLeakBranch. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given main=C0 and feature/search=F1, when F1 publishes, then remote feature=F1 and all main heads remain C0. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text: main=C0 and feature/search=F1, and publishing F1 leaves remote feature=F1 and all main heads at C0. FederationBranchContract publish asserts Main C0, PublishedMain C0, Feature F1, and PublishedFeature F1. The native probe reads the feature and main refs, including the remote feature ref. BranchLifecycleUsesRealStores scenario publish Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)
- [x] Given a preview for main=C0 and feature=F1 but feature advances to F2, when merge submits the old preview, then409 head_changed creates no commit and changes no ref. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text: preview main=C0 and feature=F1, feature then advances to F2, and submitting the old preview returns 409 head_changed with no commit and no further ref change. The merge case asserts the preview heads, the 409, main and published main still C0, feature F2, and zero merge commits. The advance to F2 is the given change; the refused merge adds no commit. Scenario merge Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)

### TEST-MCP-226

Verify FR-MCP-178 and TR-MCP-FEDERATION-005 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] Given C0 contains T1.title=old,T1.description=old,T2.priority=low, when A1 changes title=A, B1 changes description=B and H1 changes T2.priority=high, then merges M1(A1,B1), M2(M1,H1) converge all heads to M2 with values A,B,high and all three commits in ancestry.
- [x] Given H has an uncommitted title draft at C0, when A publishes A1, then remote=A1, H remains C0 with its draft, and B can accept A1. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: H has an uncommitted title draft at C0, A publishes A1, remote becomes A1, H stays C0 with its draft, and B can accept A1. HubDraft asserts hub local C0 and title:hub-draft, an accepted A1 receipt, hub local and draft unchanged, and peer accepted head A1. PublicationAcceptMovesOnlyThePublicRefAndReplaysAnIdenticalReceipt case HubDraft Passed on both hosts. The method is declared on partial class FederationHubIdentityBindingTests in FederationHubPublicationBindingTests.cs and calls AssertAcceptanceAsync. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationPublicationContract.cs PublicationCase.HubDraft | FederationHubPublicationBindingTests.cs PublicationAcceptMovesOnlyThePublicRefAndReplaysAnIdenticalReceipt | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [x] Given A1 and B1 descend from C0, when both accept requests expect C0, then one succeeds and the other receives409 head_changed; after merge M1 publishes, both A1 and B1 remain ancestors. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: A1 and B1 descend from C0, both accepts expect C0, one succeeds and the other is 409 head_changed, and after M1 publishes both remain ancestors. ConcurrentCandidates asserts one 200 and one 409 head_changed, the loser candidate retained, then merge M1, and published ancestors containing both A1 and B1. The same theory case ConcurrentCandidates Passed on both hosts. This is the current publication sentence. Later phase re-execution is not accepted by this row. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationPublicationContract.cs PublicationCase.ConcurrentCandidates | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)

### TEST-MCP-227

Verify FR-MCP-179 and TR-MCP-FEDERATION-006 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given desired=7 and reported=6, when poll runs twice, then both responses request7 and stored reported remains6. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: desired=7 and reported=6, two polls both request 7, and stored reported stays 6. RepeatedRead asserts both polls equal PollReply 200 generation 7 and the stored subscription is unchanged. Case RepeatedRead Passed on both hosts through Polling.AssertScenarioAsync. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationPollingContract.cs PollingCase.RepeatedRead | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [x] Given desired becomes8 while report7 is in flight, when report7 arrives, then reported=7, desired=8 and the subscription remains pending. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: desired becomes 8 while report 7 is in flight, and report 7 leaves reported=7, desired=8, and the subscription pending. DelayedReport advances the expected generation to 8, accepts the in-flight generation 7 report, and reads desired 8 with reported 7. Case DelayedReport Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationPollingContract.cs PollingCase.DelayedReport | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [x] Given remote=A1 but control still names C0 after a crash, when reconciliation runs, then it records A1 and advances desired generation without producing another commit. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: remote=A1 while control still names C0 after a crash, reconciliation records A1 and advances desired generation without another commit. Reconciliation asserts public ref A1 against desired head C0, then desired head A1, desired generation plus one, reported generation unchanged, and published commit count unchanged. A second reconcile does not change the row. Case Reconciliation Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationPollingContract.cs PollingCase.Reconciliation | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [x] Given a node remembers epoch E1 generation90 and the hub restores a backup at generation40, when the hub reopens, then epoch E2 differs from E1; E1 reports fail409 hub_epoch_changed and no head is force-reset. Node A1 is retained until verified ancestry recovery republishes missing history. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: the node remembers epoch E1 generation 90, the hub restores a backup at generation 40, the reopened hub has epoch E2 different from E1, an E1 report fails 409 hub_epoch_changed, no head is force-reset, and node A1 is retained until verified ancestry recovery republishes missing history. Restore asserts generation 90 then 40, a new nonempty epoch, node head remaining A1, the stale report 409 hub_epoch_changed, and no mutation after that report. The until clause is the retention of A1, not a phase 6 or phase 8 re-execution. Case Restore Passed on both hosts. Those later executions remain out of this row. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationPollingContract.cs PollingCase.Restore | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)

### TEST-MCP-228

Verify FR-MCP-180 and TR-MCP-FEDERATION-007 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] Given base priority=low, A1 priority=high and B1 priority=medium, when B integrates A1, then needs_review shows low/medium/high, B/main remains B1 and no public ref is overwritten.
- [ ] Given A1 deletes T1 and B1 edits T1.title, when histories merge, then needs_review retains B1 and the deleted/edited alternatives for review.
- [ ] Given separate commits add T1 dependsOn T2 and T2 dependsOn T1, when Dolt merges without cell conflicts, then domain validation records dependency_cycle and leaves the prior valid live head unchanged.
- [ ] Given a resolution preview binds local=B1 and incoming=A1, when incoming advances to A2, then resolve returns409 stale_review with no merge commit.
- [ ] Given unresolved needs_review at12:00, when the clock reaches12:15, then plugins/status and the operator inbox show warning with ReviewId and age900s; at24h severity is critical, with at most one repeat per hour.
- [ ] Given Atlas/main is blocked by review R1, when Atlas/feature publishes F2 and another project publishes X1, then both succeed while Atlas/main remains unchanged.
- [ ] Given A changes title and B changes description with no domain violation, when merge runs, then both values survive; competing priority or completion edits produce needs_review instead of choosing a timestamp winner.

### TEST-MCP-229

Verify FR-MCP-181 and TR-MCP-FEDERATION-008 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given remote accepted A1 and reply was lost, when request R1 retries, then it returns A1 and the existing receipt; no A2 commit is created. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: remote accepted A1, the reply was lost, and retry of R1 returns A1 and the existing receipt with no A2. LostAcknowledgment drops the reply, observes published A1 and one receipt, rejects a changed candidate as 409 request_id_conflict, and an exact replay returns the same receipt without another commit. Case LostAcknowledgment Passed on both hosts. Shared later-phase tasks may re-execute this sentence; this row accepts only the current text. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationPublicationContract.cs PublicationCase.LostAcknowledgment | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [x] Given worker epoch changes4 to5, when epoch4 reports success, then409 stale_worker_epoch leaves current receipt and desired state unchanged. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: worker epoch changes from 4 to 5, and an epoch 4 success report returns 409 stale_worker_epoch without changing the current receipt or desired state. OldWorker asserts worker epoch 5 and that 409, then AssertNoMutation. Case OldWorker Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationPollingContract.cs PollingCase.OldWorker | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [ ] Given B/main=C0 with title=draft, when A1 is fetched, then outcome=waiting_local_work, main stays C0 and title remains draft; at15min status/inbox shows the age warning.
- [ ] Given B supports schema1 and incoming S1 requires schema2, when sync runs, then409 incompatible_schema leaves B's live data/head unchanged and records the required version.
- [ ] Given source and destination have different schema versions and an incoming change has a verified equivalent data effect on the destination, when synchronization applies that change, then the destination stores the intended typed values, preserves unrelated stored values and relationships, and advances the permitted ref with the expected ancestry and receipt. Applying the operation requires no schema migration or binary replacement solely to match version numbers.
- [ ] Given operation R1 published A1 but its local reply was lost, when a plugin resumes, reads status and requests cancellation, then it shows publishedHead=A1 and a durable cancellation outcome for remaining work; it never claims A1 was rolled back or creates a second commit.

### TEST-MCP-230

Verify FR-MCP-182 and TR-MCP-FEDERATION-009 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given tags LA and LG and both counters start1, when both create a TODO, then generated IDs differ and both records survive reconciliation. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case NodeTaggedIdsSurviveRevertAndRestart. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given LA allocated sequence42, when main reverts and another branch creates a record, then its sequence is greater than42. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case NodeTaggedIdsSurviveRevertAndRestart. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given LAB and LEGION have different entities named TODO-7, when migration resolves the collision, then scoped aliases resolve each original identity and every relational reference follows its reviewed canonical mapping; historical text remains byte-identical. (evidence: Phase 3 independent acceptance AGREE 99/99 on 6e313f9aecfacc943e19995d836a630696324a30. Tasks TASK-FEDPH3-001, TASK-FEDPH3-005, TASK-FEDPH3-006. ReviewedAliasesArePermanentAndCutoverConflictWritesNoPartialBatch resolves LAB and LEGION rows that share legacy TODO-7 to different canonical ids, keeps an unscoped node on Legacy, and a conflict plan throws legacy_alias_conflict without replacing the LAB mapping. NativeLegacyTodoGraphsProduceOnePendingDuplicateAfterDependencyMapping compares the original file bytes before and after, maps dependencies to the reviewed canonical id, and keeps the historical title and description. Sources F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T150300-w-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T143835-p3l-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase3/Phase3MigrationAliasBindingTests.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase3-pass.json (SHA256 4954F5E3DA76271EFB37F3E2FCAC11BB9970C8A6BE0BAAB7FD0BEC0ABF93B95F). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [x] Given existing IMPL-UNITGREEN-001 and old TODO references, when imported and read by their original IDs, then they resolve through permanent aliases without rewriting commits, PR text, session logs, memories or documents. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case LegacyTodoAliasSurvivesRestart. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given LAB TODO-7 and LEGION TODO-91 share normalized title Fix login, description and dependency set, when migration plan runs, then it emits a duplicate candidate with both IDs and evidence; until explicit review, neither is merged or deleted. (evidence: Phase 3 original task HV AGREE 99/99 at 6e313f9aecfacc943e19995d836a630696324a30. Independent supplemental criterion PASS eligible for writeback: Current text: LAB TODO-7 and LEGION TODO-91 share normalized title Fix login, description, and dependency set, and the plan emits a duplicate candidate with both IDs and evidence without merging or deleting either before review. MigrationIdentityMappingTests.PlannerKeepsDuplicateEvidenceSeparateFromReviewedAliases asserts one duplicate with those origin IDs and a 64-hex evidence hash, and keeps reviewed aliases on TODO-7. NativeLegacyTodoGraphsProduceOnePendingDuplicateAfterDependencyMapping reads LAB TODO-7 and LEGION TODO-91 and asserts that pair. Both tests Passed on Windows and Linux at the phase 3 head. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase3/MigrationIdentityMappingTests.cs | Phase3MigrationAliasBindingTests.NativeLegacyTodoGraphsProduceOnePendingDuplicateAfterDependencyMapping | F:\GitHub\McpServer\.worktrees\p\TestResults\20261208T133939-w-u\unit\QBrainAi.Support.Mcp.Tests\QBrainAi.Support.Mcp.Tests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase3-20261208\linux-native-6e313f9a-TestResults\TestResults\20261208T134606-p3l-u\unit\QBrainAi.Support.Mcp.Tests\QBrainAi.Support.Mcp.Tests.trx | F:\GitHub\McpServer\.worktrees\p\TestResults\20261208T150300-w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase3-20261208\linux-native-6e313f9a-TestResults\TestResults\20261208T143835-p3l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-3-20261212T051621.json.)
- [x] Given human ID IMPL-UNITGREEN-001 is unreserved, when two nodes reserve it concurrently, then exactly one receives201 and the other409 human_id_reserved; retry by the winning requestId returns the same reservation. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: unreserved human ID IMPL-UNITGREEN-001, two concurrent reserves, exactly one 201 and the other 409 human_id_reserved, and the winner retry returns the same reservation. ConcurrentReservation asserts those two replies, one stored reservation, and a 200 replay of the winning request with the same record. controlCase ConcurrentReservation Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationControlTableContract.cs ControlCase.ConcurrentReservation | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [x] Given an offline-created provisional TODO requesting an unreserved human ID, when it reconnects and publishes, then409 human_id_unreserved retains the local record until reservation or reviewed alias resolution. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: an offline provisional TODO requests an unreserved human ID, reconnect and publish return 409 human_id_unreserved, and the local record is retained. UnreservedOfflineId creates the provisional record, restores connectivity, requires that 409, and requires the provisional todos, empty reservations, and heads to stay unchanged. Case UnreservedOfflineId Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationControlTableContract.cs ControlCase.UnreservedOfflineId | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [ ] Given LAB TODO-7 and LEGION TODO-91 are a duplicate candidate, when each plugin opens identity review, then both origin IDs, canonical/provisional IDs, similarity evidence and reservation outcome are visible; no alias or row changes before an authorized decision.

### TEST-MCP-231

Verify FR-MCP-183 and TR-MCP-FEDERATION-010 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] Given one fixture for commit R1, conflict R2 and migration R3, when each installed first-party plugin calls its wrapper, then normalized IDs, heads, error codes and audit agent identity match the typed client result.
- [ ] Given server lacks federation contract1, when a plugin invokes commit, then unsupported_contract is shown and no raw SQL or shell fallback executes.
- [ ] Given a cached leaseFence4 and session branch feature, when reconnect discovers fence5, then the plugin retains visible context but refuses writes with lease_lost until reacquired.
- [x] Given a branch observation is older than24h, when status is displayed, then stale=true and observedUtc are visible; the branch, drafts and refs are not deleted. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text: an observation older than 24h displays stale=true and observedUtc, and does not delete the branch, drafts, or refs. The stale case uses observedUtc 2026-12-06T12:00:00Z against cutoff 2026-12-07T12:01:00Z, requires stale true and that timestamp, and requires feature ref F1 and draft text offline feature draft to remain. The probe reads the native feature ref. Scenario stale Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)

### TEST-MCP-232

Verify FR-MCP-184 and TR-MCP-FEDERATION-011 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given credentials and local machine paths exist in operational storage, when a project is cloned, then none appears in its versioned tables or history. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case CloneOmitsSecretsAndOperationalState. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given A performs an offline TODO edit and creates audit E1, when connectivity returns without a Dolt commit, then hub audit contains exactly E1, A retains E1, and main/remote remain C0. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case OfflineTodoAuditReachesRealHubLedger. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given E1 was stored but its receipt was lost, when the same batch retries, then exactly one E1 exists and the same hash receipt returns; changed payload under E1 returns409 audit_id_conflict. (evidence: Phase 5 original task HV AGREE 100/100 at 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Independent supplemental criterion PASS eligible for writeback: Current text: E1 was stored but its receipt was lost, the same batch retry leaves exactly one E1 and returns the same hash receipt, and a changed payload under E1 returns 409 audit_id_conflict. AuditReplay stores and drops the receipt, requires one hub E1, returns the original hash with outcome already_received, and rejects the changed payload with that 409. EnrollmentRequiresAnActiveDurableProjectReferenceToken controlCase AuditReplay Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: FederationControlTableContract.cs ControlCase.AuditReplay | FederationHubIdentityBindingTests.EnrollmentRequiresAnActiveDurableProjectReferenceToken | C:\Users\kingd\p5-gate-repair-20261211\TestResults\20261211T113633-p5w-federation\federation-providers\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\lab-portable-delta\terminal-federation\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-5-20261212T051621.json.)
- [ ] Given source has100 TODO audit and20 generic audit rows, when seed/join audit backfill verifies, then all120 records have matching payload hashes and hub receipts; missing one blocks cutover.
- [x] Given an explicitly promoted sanitized session with turns, actions, dialog, commits/files, PlanFile and TodoId, when cloned, then every promoted child and relationship matches the source snapshot; automatic capture still uses the audit channel. (evidence: Phase 3 independent acceptance AGREE 99/99 on 6e313f9aecfacc943e19995d836a630696324a30. Tasks TASK-FEDPH3-003, TASK-FEDPH3-005, TASK-FEDPH3-006. FullProjectSessionGraphPreserved calls SessionPromotionContract.AssertPromoted for plan-a, TODO-7, versioned session S1, automatic session auto-1, and the nine children action, commit, commit-file, context, dialog, string-list, tag, turn, and turn-tag. Negative controls reject a lost tag, lost plan, lost todo, wrong commit parent, an automatic session copied into the versioned set, and unsanitized dialog. AdministrativeEntryPointsShareTheIsolatedSeedAndRefuseInvalidVerification calls AssertPromotedSnapshotAsync, which reads the Dolt payload and calls AssertPromoted with those children. Sources F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T133939-w-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T134606-p3l-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T150300-w-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T143835-p3l-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase3/SessionPromotionContract.cs | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase3/Phase3SeedExecutorTests.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase3-pass.json (SHA256 4954F5E3DA76271EFB37F3E2FCAC11BB9970C8A6BE0BAAB7FD0BEC0ABF93B95F). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [ ] Given accepted head changes C0 to A1, when the derived index rebuild completes, then queries read A1 values and no C0 cache is served under the A1 key.
- [x] Given main=C0 is clean, when heartbeat, audit and automatic session capture run, then Dolt working-set fingerprint remains unchanged. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case BackgroundWritersDoNotDirtyVersionedBranch. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given agent1 owns the editing lease, when agent2 logs a session action, then its local audit persists without acquiring or changing agent1's lease. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case BackgroundWritersDoNotDirtyVersionedBranch. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given a promoted snapshot contains a fixture secret detected by the configured detector, when commit preview runs, then422 secret_detected creates no commit and outputs no secret value. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text: a promoted snapshot contains the configured fixture secret, preview returns 422 secret_detected, no commit is created, and the output contains no secret value. AssertSecretPreviewAsync promotes federation-phase4-synthetic-secret-fixture, requires 422 secret_detected and empty changes, requires no authored commit, and requires the secret to be absent from the preview diagnostic and audit diagnostics. Scenario secret preview Passed on both hosts. The stored draft still holds the value; the prohibition is on output. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)
- [ ] Given unique fixture canaries are injected through protected secret references, when commands, retries and failures execute on both hosts, then scans of argv, receipts, logs, chat/audit payloads, memory stores, generated files, Git staged blobs/new commits and Dolt working sets/new history find zero canary values. Scanner diagnostics and rejected commit previews also contain zero values; no secret is added to history to test the detector.

### TEST-MCP-233

Verify FR-MCP-185 and TR-MCP-FEDERATION-012 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given A has a valid Atlas token, private-backend access across the lab link fails. A read-only token attempting a public-main mutation receives unauthorized_project. A publish-authorized token attempting a raw public-ref update outside publication.accept receives publication_required. HTTP endpoints return HTTP 403 and 409, respectively. Native remotesapi gRPC returns PermissionDenied and FailedPrecondition, respectively. All three cases leave remote/main at C0. (evidence: Phase 5 independent acceptance AGREE 99/99 on 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Tasks TASK-FEDPH0-003, TASK-FEDPH0-009, TASK-FEDPH5-002, TASK-FEDPH5-006, TASK-FEDPH5-007. The 20261211T080622 observation from PAYTON-LEGION2 Ethernet 3 at 10.42.0.143 to 10.42.0.214:33157 is TimedOut. Before and after RemoteHead stay C0, with 0 transferred and 0 published objects. EnrollmentRequiresAnActiveDurableProjectReferenceToken, through FederationNativeRemoteGateway, denies a read-only token Commit on atlas/public with gRPC PermissionDenied unauthorized_project and a publish-authorized token Commit outside publication acceptance with FailedPrecondition publication_required. The same method denies the HTTP object calls with 403 unauthorized_project and 409 publication_required. Typed fences remain. The operator removal was limited to the remotesapi loopback bind. Sources C:/Users/kingd/.codex/receipts/McpServer/phase5-20261208/20261211T080622-private-backend-observation.json | C:/Users/kingd/.codex/receipts/McpServer/phase5-20261208/20261211T080622-private-backend.trx | C:/Users/kingd/p5-gate-repair-20261211/TestResults/20261211T113633-p5w-federation/federation-providers/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase5-20261208/phase5-29740a20-review-drafts/lab-portable-delta/terminal-federation/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase5/FederationHubIdentityBindingTests.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase5-pass.json (SHA256 04BEE1141A5E788E9D37FC3D20FE7BB6E5BAC5126FFC16C327B6EECE7B318E46). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [x] Given a token has Atlas.read and lacks SecretProject scope, a remote fetch for SecretProject returns unauthorized_project and sends zero objects. HTTP endpoints return HTTP 403 and native remotesapi gRPC returns PermissionDenied. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux provider Dolt TRX case DoltRemoteAuthorizationTests\.TypedDenialsAndStreamTerminationPreserveProtectedRefs. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given A holds a reference token, when IdentityServer disables A and revokes its grants before acceptance, then accept returns401 invalid_token and remote/main is unchanged. (evidence: Phase 5 independent Grok 4.7 xhigh HV AGREE 99/99 on PAYTON-LEGION2. Criterion TEST-MCP-233/ac-RevokedNodeCannotPublish independently PASS 99/99. Scoped tasks TASK-FEDPH5-001, TASK-FEDPH5-006, TASK-FEDPH5-007. Production-binding test RevokedNodeCannotAcceptOrMoveRemoteMain at test-only commit 0fd5720da055f67bcd0d61410524435f0515038c on approved product head 29740a202c22178ece4cda9e0ec62fd2d03f64aa. prepare=200; accept=401 invalid_token; remote/main before=solbr0jr9nbrp5960k1h9e3nkb8ar49p, after=solbr0jr9nbrp5960k1h9e3nkb8ar49p; candidate=m9jfqa5uoba8g3aritr994hbv2lbkrrh. Binding TRX C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\criterion-proof-20261212T065444\20261212T070637-p5-revoked-binding.trx, SHA256 B73ADB84C1B971FC68EC5B9D173810AD9437076875FB859AB855D1EFB4A8A1B9. Reviewer GrokCode-20261212T131252Z-plugin-session / req-20261212T132544Z-prompt-bb7f. Verdict C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\criterion-proof-20261212T065444\phase5-revoked-publication.verdict.json, SHA256 EC27F953160E80DA007741E8C12C81DB1AAE69CDFDBFE4B29BEB761CAFAB86C8. Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\criterion-proof-20261212T065444\phase5-revoked-publication.request.jsonl, SHA256 A3C312FD5C203CCDE567C925C23918DB4045C800066184B0B5EB911F94023A82. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\criterion-proof-20261212T065444\phase5-revoked-publication.response.jsonl, SHA256 530388DDF844CF68EE14EA54E59DCD12CB4EB8F668A9443433C1E7CC961A7AC0. Resumed reviewer request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\criterion-proof-20261212T065444\phase5-revoked-publication-resume.request.jsonl, SHA256 C1E599C62E5A232C6CBCAEB4FEC9B2EB197B9BF0598243254D12BB524CF332E3. Resumed reviewer response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\criterion-proof-20261212T065444\phase5-revoked-publication-resume.response.jsonl, SHA256 A834E340375FE3C7CDB494AABDAFCFCD995E21D717A9AA9FE0428DFB0F9133AE.)
- [x] Given hub/IdentityServer is unreachable and a valid authorized local user, when a local TODO edit is requested, then it succeeds; an unauthorized local user still receives403. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case OfflineProjectAuthorizationStillApplies. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given ordinary editing SQL credentials, when remote administrative procedures or public-ref writes are attempted, then permission is denied and no object publication occurs. (evidence: Phase 5 independent acceptance AGREE 99/99 on 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Tasks TASK-FEDPH0-005, TASK-FEDPH0-009, TASK-FEDPH5-002, TASK-FEDPH5-006, TASK-FEDPH5-007. NativeWorkerPermissionPasses runs OrdinaryEditor against RemoteFetch, RemotePush, RemotePull, WritePublicRef, WriteLiveRef, and WriteIntegrationRef. Phase0WorkerPermissionContract expects NativeAuthorizationDenied for the ordinary editor, public head C0, and 0 published objects. IsOrdinaryExecuteDenial requires MySQL error 1142, SQLSTATE 42000, and command denied to ordinary_editor at 127.0.0.1. Those rows are in the 14 Passed results of the sql3306 contract TRX. The approved scope is the ordinary editing SQL credential, not a UI session. Sources C:/Users/kingd/.codex/receipts/McpServer/phase5-20261208/20261211T071524-ph5-sql3306-linux-contract.trx | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase0/Phase0IdentityNativeBindingTests.cs | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase0/Phase0WorkerPermissionContract.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase5-pass.json (SHA256 04BEE1141A5E788E9D37FC3D20FE7BB6E5BAC5126FFC16C327B6EECE7B318E46). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [x] Given IdentityServer revocation completes, new fetch and publish requests with the old token both return invalid_token before transfer or ref mutation. HTTP endpoints return HTTP 401 and native remotesapi gRPC returns Unauthenticated. (evidence: Phase 5 independent acceptance AGREE 99/99 on 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Tasks TASK-FEDPH5-002, TASK-FEDPH5-006, TASK-FEDPH5-007. RevokeAsync disables the Duende client and removes its reference grants. EnrollmentRequiresAnActiveDurableProjectReferenceToken then asserts enroll HTTP 401 invalid_token, Root fetch gRPC Unauthenticated invalid_token, and Commit publish gRPC Unauthenticated invalid_token. backend.ReadCount stays 2, so the old token causes no further transfer. The authorized upload success assertion is earlier and is not repeated after revocation. Sources C:/Users/kingd/p5-gate-repair-20261211/TestResults/20261211T113633-p5w-federation/federation-providers/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase5-20261208/phase5-29740a20-review-drafts/lab-portable-delta/terminal-federation/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase5/FederationHubIdentityBindingTests.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase5-pass.json (SHA256 04BEE1141A5E788E9D37FC3D20FE7BB6E5BAC5126FFC16C327B6EECE7B318E46). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [x] Given both services run, when LAB probes10.42.0.143:3306 and LEGION probes10.42.0.214:3306, then both connections fail; local127.0.0.1:3306 health succeeds. (evidence: Phase 5 independent HV AGREE 100/100, claims live-test-233 and sql-3306 PASS, on 29740a202c22178ece4cda9e0ec62fd2d03f64aa. The two 20261211T071524-ph5-sql3306 host logs each show local SELECT 1 on 127.0.0.1:3306 with both link refusals tied to the healthy owned SQL processes. ReciprocalLabLinkRefusalsReferenceBothHealthyOwnedSqlInstances passed in 20261211T071524-ph5-sql3306-linux-contract.trx. GrokCode-20261211T201532Z-plugin-session / req-20261211T203233Z-001-phase5-hostile-validation. Response JSONL: C:\Users\kingd\.codex\receipts\McpServer\phase5-20261208\phase5-29740a20-review-drafts\20261211T141526-federation-phase5-group-hv.response.jsonl.)
- [x] Given the peer uses an unapproved SPKI or wrong SAN, when control/remote TLS connects, then tls_peer_untrusted occurs before bearer transmission. (evidence: Phase 5 independent acceptance AGREE 99/99 on 29740a202c22178ece4cda9e0ec62fd2d03f64aa. Tasks TASK-FEDPH0-007, TASK-FEDPH0-009, TASK-FEDPH5-002, TASK-FEDPH5-006, TASK-FEDPH5-007. ApprovedNativeClientClonesThroughTheCurrentUserBroker replaces the SPKI pin with the hash of an unapproved value and CloneAsync throws FederationHistoryException code tls_peer_untrusted. The refused directory has no .dolt folder. FederationInitialCloneService recognizes tls_peer_untrusted as a native public code, and its clone configuration remark states that the configuration holds no bearer credentials. The test passed in the private-backend TRX on LAB-OMARCHY. Sources C:/Users/kingd/.codex/receipts/McpServer/phase5-20261208/20261211T080622-private-backend.trx | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase5/FederationPinnedCloneBindingTests.cs | src/QBrainAi.Support.Mcp/Services/FederationInitialCloneService.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase5-pass.json (SHA256 04BEE1141A5E788E9D37FC3D20FE7BB6E5BAC5126FFC16C327B6EECE7B318E46). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [ ] Given a plugin session has Atlas.read but lacks publish, when capabilities load and a publication is nevertheless attempted, then publish is unavailable in the capability display, the request returns403 unauthorized_project, the denial is explicit and no SQL/CLI fallback or head change occurs.

### TEST-MCP-234

Verify FR-MCP-186 and TR-MCP-FEDERATION-013 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips. Task 008 acquires any Windows SCM mutations during separate operator-run operational evidence collection. Standard-account integration verification reads exact native observations without running SCM mutations or elevated test children, under the approved Phase 0 standard-account integration amendment.

**Acceptance Criteria:**
- [x] Given keys sqlite,postgresql,sqlserver,dolt, when runtime and design-time factories resolve them, then each selects its own strategy/migration history; unknown key returns unsupported_provider. (evidence: Phase 1 Task Group GRP-FEDPH1-001 AGREE 99/99 at 17ed1e8f3ebd8d85d7374b90d3b362bd70e66886. 90 indexed resolver and factory unit cases and 53 native provider cases per host. Full evidence in Codex-20261206T020632Z-plugin-session/req-20261206T020644Z-grp-fedph1-001-17ed1e8f, receipt 20261205T200328-grp-fedph1-001-17ed1e8f.)
- [x] Given empty standalone Dolt then baseline schema1, when baseline and additive schema2 apply, then CRUD succeeds, data remains intact and repeated apply makes no further changes. (evidence: Phase 1 Task Group GRP-FEDPH1-001 AGREE 99/99 at 17ed1e8f3ebd8d85d7374b90d3b362bd70e66886. Seven indexed native Dolt baseline, upgrade, retry, and compatibility witnesses per host. Full evidence in Codex-20261206T020632Z-plugin-session/req-20261206T020644Z-grp-fedph1-001-17ed1e8f, receipt 20261205T200328-grp-fedph1-001-17ed1e8f.)
- [x] Given recorded hashes of the three original migration chains, when Dolt support is added, then those hashes match and all three real-provider upgrade fixtures pass. (evidence: Phase 1 Task Group GRP-FEDPH1-001 AGREE 99/99 at 17ed1e8f3ebd8d85d7374b90d3b362bd70e66886. Three original-provider native upgrade and record preservation cases per host with unchanged migration source trees. Full evidence in Codex-20261206T020632Z-plugin-session/req-20261206T020644Z-grp-fedph1-001-17ed1e8f, receipt 20261205T200328-grp-fedph1-001-17ed1e8f.)
- [x] Given application and project schema versions differ, when a domain operation requires storage behavior that the current combination cannot verify or represent faithfully, then it returns incompatible_schema before mutation. A verified compatible operation on the same project schema can proceed and preserves exact stored data outside its intended changes. (evidence: Phase 1 Task Group GRP-FEDPH1-001 AGREE 99/99 at 17ed1e8f3ebd8d85d7374b90d3b362bd70e66886. 16 indexed operation witnesses, eight native constraint cases, and three native collation cases per host. Full evidence in Codex-20261206T020632Z-plugin-session/req-20261206T020644Z-grp-fedph1-001-17ed1e8f, receipt 20261205T200328-grp-fedph1-001-17ed1e8f.)
- [x] Given a versioned project at schema1, when application starts, then no EF migration executes and its Dolt head/schema remain unchanged. (evidence: Phase 1 Task Group GRP-FEDPH1-001 AGREE 99/99 at 17ed1e8f3ebd8d85d7374b90d3b362bd70e66886. 12 native HTTP and stdio role and AutoMigrate cases per host, same-host coexistence, and Windows invalid startup rejection receipts. Full evidence in Codex-20261206T020632Z-plugin-session/req-20261206T020644Z-grp-fedph1-001-17ed1e8f, receipt 20261205T200328-grp-fedph1-001-17ed1e8f.)
- [ ] Given B1 is unpublished on schema1 and hub S1 adds schema2 from C0, when preflight/upgrade and merge succeed, then B/main=M1 with both B1 and S1 ancestors and B1 row values preserved.
- [ ] Given main has accepted the hub's schema update S1 and an unpublished feature has not merged S1, when a feature write can be applied faithfully under its current schema, then it can proceed under the normal branch guards. A write that needs S1 remains closed until that feature's own merge with S1 validates. The catch-up preserves the feature history, committed rows, and any protected draft.
- [ ] Given any local branch has a draft, when Nuke preflight runs, then409 maintenance_not_ready prevents binary replacement and preserves the draft.
- [ ] Given unpublished feature lacks an expand-schema attestation, when contract migration is requested, then it is refused even if all public remote branches are current.
- [ ] Given a ready public main but an unattested local feature, when deployment runs, then no binary/service/schema change occurs; explicit branch attestation is required.
- [ ] Given one Windows worker owns Atlas, when a second process starts or the owner crashes, then concurrent ownership is denied and restart recovers only after the OS releases its lock; committed rows and unpublished heads survive.
- [ ] Given isolated disposable Atlas stores on LAB and LEGION and FED-ATLAS-H/A/B fixtures, when Ph8 partitions/reconnects each control, publication/history, audit and identity path and restarts each application/worker, Dolt, gateway, identity and control/audit component at commit/publication/report boundaries, then every matrix row records exact heads/ancestor sets/rows/drafts/refs/epoch and audit receipts matching the workflow outcome, with zero missing provider/migration/recovery rows. Missing any component/path row fails acceptance; unrelated live projects retain their provider mappings and data.
- [x] Given an unavailable port, exited process, or unmet SQL readiness deadline, when startup cannot establish a verified instance within its bounded retry policy, it exits nonzero with safe diagnostics and without a successful instance result. It stops any exact child it started and retains diagnostics and data in the run-owned directory. (evidence: Phase 0 independent HV F55 PASS, AGREE 100/100 on de7e5ab91d5ba85955ada9364e0809895081684b. F29 and F55 accepted the operator-approved 107-case Windows defensive contract and separate native cleanup and ownership receipts. The historical output-deadline 1/2 remains a failure. The combined proof covers the verified cleanup outcomes. Receipts 16-19 and native lifecycle TRXs. Reviewer Codex-20261204T182048Z-plugin-session / req-20261204T144218Z-phase0-implementer-validation. Response JSONL: C:\Users\kingd\.codex\receipts\McpServer\fedph0-windows-final-bde3a3f5\hv\20261204T121809-grp-fedph0-001-de7e5ab9\20261204T121809-grp-fedph0-001-de7e5ab9.response.jsonl.)
- [x] Given the checksum-pinned Dolt executable and a non-elevated caller, when Nuke StartDoltTestInstance is invoked concurrently, each successful invocation starts and retains a distinct run-owned Dolt process and data directory on a distinct OS-selected loopback port, verifies SQL readiness, and exits zero with a machine-readable result containing the listening port and actual process ID. Routine startup creates no service and requests no elevation. (evidence: Phase 0 independent HV F55 PASS, AGREE 100/100 on de7e5ab91d5ba85955ada9364e0809895081684b. The retained non-elevated native lifecycle start proves distinct owned processes, directories and OS-selected ports with readiness and structured process IDs. Receipts 16-19 and native lifecycle TRXs. Reviewer Codex-20261204T182048Z-plugin-session / req-20261204T144218Z-phase0-implementer-validation. Response JSONL: C:\Users\kingd\.codex\receipts\McpServer\fedph0-windows-final-bde3a3f5\hv\20261204T121809-grp-fedph0-001-de7e5ab9\20261204T121809-grp-fedph0-001-de7e5ab9.response.jsonl.)
- [x] Given a successfully started instance, when Nuke StopDoltTestInstance receives exactly one of its port or process ID, it verifies current process ownership, stops only that process tree, verifies that its listener and process have exited, and retains the instance data and diagnostics. An ambiguous, unowned, or stale selector must never stop another process. Other running instances remain available. (evidence: Phase 0 independent HV F55 PASS, AGREE 100/100 on de7e5ab91d5ba85955ada9364e0809895081684b. The retained native lifecycle stop and ownership controls verify exact-process/listener exit, foreign and stale selector refusal, and retained diagnostics. Receipts 16-19 and native lifecycle TRXs. Reviewer Codex-20261204T182048Z-plugin-session / req-20261204T144218Z-phase0-implementer-validation. Response JSONL: C:\Users\kingd\.codex\receipts\McpServer\fedph0-windows-final-bde3a3f5\hv\20261204T121809-grp-fedph0-001-de7e5ab9\20261204T121809-grp-fedph0-001-de7e5ab9.response.jsonl.)

### TEST-MCP-235

Verify FR-MCP-187 and TR-MCP-FEDERATION-014 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given the same fixture in SQLite,PostgreSQL,SQL Server, when seed migration runs, then counts, typed hashes, IDs, nulls, Unicode, decimals, UTC precision and FK relationships match in Dolt. (evidence: Phase 3 independent acceptance AGREE 99/99 on 6e313f9aecfacc943e19995d836a630696324a30. Tasks TASK-FEDPH3-002, TASK-FEDPH3-005, TASK-FEDPH3-006. ThreeSourceProviderRoundTrip(sqlite|postgresql|sqlserver) calls ThreeProviderSeedContract.AssertRoundTrip. The contract requires count 1, item T1, parent P1, title resume with Greek, null notes, decimal 123.450, the pinned UTC ticks, payload bytes 0,255,1, and the frozen FixtureItems and FixtureParents hashes. Phase3FrozenServerSourceTests.VerifyTypedFixtureAsync calls AssertRoundTrip with the provider rows measured from the real fixture. Sources F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T133939-w-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T134606-p3l-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T150300-w-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T143835-p3l-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase3/ThreeProviderSeedContract.cs | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase3/Phase3FrozenServerSourceTests.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase3-pass.json (SHA256 4954F5E3DA76271EFB37F3E2FCAC11BB9970C8A6BE0BAAB7FD0BEC0ABF93B95F). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [x] Given target batch1 committed before a crash but its acknowledgement was lost, when resume runs, then batch1 is recognized by journal and no duplicate rows appear. (evidence: Phase 3 independent acceptance AGREE 99/99 on 6e313f9aecfacc943e19995d836a630696324a30. Tasks TASK-FEDPH3-002, TASK-FEDPH3-005, TASK-FEDPH3-006. ResumeRecognizesCommittedBatchWithoutReapplyingIt calls AssertResumed. The contract requires protected source S0, routing sqlite, status 200, null error, target keys T1 and T2, journal batch1 and batch2, AlreadyAppliedBatches 1, and NewlyAppliedBatches 1. NativeTransactionCouplesRowsAndJournalAcrossConnectionLoss reads those counts from ApplyAsync after the lost acknowledgement and passes the SQL rows into AssertResumed. Negative controls reject a reapplied first batch. Sources F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T133939-w-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T134606-p3l-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T150300-w-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T143835-p3l-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase3/MigrationResumeContract.cs | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase3/Phase3SeedBatchStoreTests.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase3-pass.json (SHA256 4954F5E3DA76271EFB37F3E2FCAC11BB9970C8A6BE0BAAB7FD0BEC0ABF93B95F). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [x] Given manifest source hash S0, when source is replaced by S1 before resume, then409 migration_source_changed writes no additional target rows. (evidence: Phase 3 independent acceptance AGREE 99/99 on 6e313f9aecfacc943e19995d836a630696324a30. Tasks TASK-FEDPH3-001, TASK-FEDPH3-005, TASK-FEDPH3-006. ChangedSourceRefusesResumeWithoutAdditionalRows calls MigrationResumeContract.AssertChangedSource with status 409, error migration_source_changed, selected fingerprint S1, retained source S0, routing sqlite, target keys only T1, journal only batch1, and 0 newly applied batches. NativeTransactionCouplesRowsAndJournalAcrossConnectionLoss measures the post-crash S1 refusal and feeds the SQL ids and journal into that contract. NativeSqliteInventoryBindsExactFrozenSnapshot, PostgreSqlRejectsChangedFrozenSnapshot, and SqlServerRejectsChangedFrozenSnapshot refuse a changed frozen snapshot with migration_source_changed. VerifySourceAsync updates T2 and CreatePlanAsync throws migration_source_changed. Sources F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T133939-w-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T134606-p3l-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T150300-w-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T143835-p3l-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase3/MigrationResumeContract.cs | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase3/Phase3SeedBatchStoreTests.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase3-pass.json (SHA256 4954F5E3DA76271EFB37F3E2FCAC11BB9970C8A6BE0BAAB7FD0BEC0ABF93B95F). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [x] Given one row hash differs, when cutover is requested, then409 migration_verification_failed leaves source routing active and writes closed on the target. (evidence: Phase 3 independent acceptance AGREE 99/99 on 6e313f9aecfacc943e19995d836a630696324a30. Tasks TASK-FEDPH3-002, TASK-FEDPH3-005, TASK-FEDPH3-006. AdministrativeEntryPointsShareTheIsolatedSeedAndRefuseInvalidVerification sets TodoItems.Done to 2 for TODO-7, posts verify, and asserts HTTP 409 with migration_verification_failed while dolt_log stays at 1. FederationSeedExecutor.VerifyAsync throws migration_verification_failed when the measured typed hash differs, before CommitSeedAsync. FederationMigrationController.ExecuteAsync maps that exception to Conflict and contains no routing assignment. FailedVerificationCannotSwitchRouting calls AssertRefused, which requires active provider sqlite, target writes closed, 0 new rows, and 0 new commits. Sources F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T133939-w-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T134606-p3l-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T150300-w-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T143835-p3l-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | src/QBrainAi.Storage/Database/FederationSeedExecutor.cs | src/QBrainAi.Support.Mcp/Controllers/FederationMigrationController.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase3-pass.json (SHA256 4954F5E3DA76271EFB37F3E2FCAC11BB9970C8A6BE0BAAB7FD0BEC0ABF93B95F). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [x] Given verified cutover completes, when target receives a new TODO, then source backup remains present, read-only and byte-identical; the new TODO exists only in Dolt until an explicit recovery export. (evidence: Phase 3 independent acceptance AGREE 99/99 on 6e313f9aecfacc943e19995d836a630696324a30. Tasks TASK-FEDPH3-002, TASK-FEDPH3-005, TASK-FEDPH3-006. ProviderSwitchRecoversBothProcessDeaths records the source fingerprint before the dolt-only todo, opens the source read-only, observes SQLite error 8, and shows the fingerprint unchanged after export. The new todo is read from the dolt route and from the explicit recovery sqlite, then checked by AssertExport. The original source bytes stay the pre-cutover digest. Sources F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T150300-w-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T143835-p3l-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase3/Phase3DisposableCutoverTests.cs | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase3/TodoRecoveryExportContract.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase3-pass.json (SHA256 4954F5E3DA76271EFB37F3E2FCAC11BB9970C8A6BE0BAAB7FD0BEC0ABF93B95F). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [ ] Given seed C0 is published and join imports J1, when join completes in Ph6, then C0 is an ancestor of J1 and reviewed main M1; no second root is created.
- [ ] Given seed T1.title=A and frozen join T1.title=B, when join planning runs, then an explicit keep/take/manual decision is required before J1 even if Dolt would fast-forward.
- [ ] Given J1 is verified but main integration is unresolved, when cutover runs, then409 migration_verification_failed preserves source routing; only verified reviewed M1 permits cutover.
- [x] Given A1 adds TODO T2 after cutover, when export-sqlite targets A1, then the new SQLite DB contains T2 and all TODO children/aliases with matching hashes, while the original source remains unchanged. (evidence: Phase 3 independent acceptance AGREE 99/99 on 6e313f9aecfacc943e19995d836a630696324a30. Tasks TASK-FEDPH3-004, TASK-FEDPH3-005, TASK-FEDPH3-006. ProviderSwitchRecoversBothProcessDeaths creates the post-cutover todo only on the dolt route, calls FederationMigrationAdministration.ExportAsync, and passes the measured source fingerprints, SQLITE_READONLY, fresh sqlite path, child row, and alias into TodoRecoveryExportContract.AssertExport. The contract requires the new todo id, child and alias foreign keys, equal nonblank digests, original read-only, fresh sqlite, and matching typed hashes. DoltTodoExportPreservesNewWrites passes the same contract for T2. Sources F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T133939-w-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T134606-p3l-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T150300-w-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T143835-p3l-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase3/TodoRecoveryExportContract.cs | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase3/Phase3DisposableCutoverTests.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase3-pass.json (SHA256 4954F5E3DA76271EFB37F3E2FCAC11BB9970C8A6BE0BAAB7FD0BEC0ABF93B95F). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [x] Given only Ph3 is implemented, when mode=join is requested, then501 unsupported_capability creates no target commit or routing change. (evidence: Phase 3 independent acceptance AGREE 99/99 on 6e313f9aecfacc943e19995d836a630696324a30. Tasks TASK-FEDPH3-002, TASK-FEDPH3-005, TASK-FEDPH3-006, TASK-FEDPH0-006, TASK-FEDPH0-009. FederationMigrationController.PlanAsync and ExecuteAsync return HTTP 501 unsupported_capability when mode is not seed, before project lookup or a write. ValidateScope throws unsupported_capability for any mode other than seed before a provider connection. The environment test sends run with Mode join and asserts NotImplemented. SeedPhaseRejectsJoin calls AssertRefused for 501, sqlite routing, writes closed, 0 new rows, and 0 new commits. Sources F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T133939-w-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T134606-p3l-u/unit/QBrainAi.Support.Mcp.Tests/QBrainAi.Support.Mcp.Tests.trx | F:/GitHub/McpServer/.worktrees/p/TestResults/20261208T150300-w-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:/Users/kingd/.codex/receipts/McpServer/phase3-20261208/linux-native-6e313f9a-TestResults/TestResults/20261208T143835-p3l-migration/provider/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | src/QBrainAi.Support.Mcp/Controllers/FederationMigrationController.cs | src/QBrainAi.Support.Mcp/DatabaseMaintenance/FederationMigrationAdministration.cs. Reviewer GrokCode-20261212T104255Z-plugin-session / req-20261212T112810Z-001-federation-evidence-followup. Accept receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence-partial-phase3-pass.json (SHA256 4954F5E3DA76271EFB37F3E2FCAC11BB9970C8A6BE0BAAB7FD0BEC0ABF93B95F). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\evidence-followup-20261212T052216\acceptance-evidence.response.jsonl.)
- [ ] Given Atlas has main=A1 with post-cutover TODO T1, requirement R1/mapping, use case U1/actor/flow/step, memory W1, portable setting K1 and promoted session S1/turn/action, plus unpublished feature=F1 and draft T2.title=draft, when export-project freezes both branches and verifies fresh SQLite snapshots plus operational backup, then all IDs/typed values/links/soft deletes match each captured working set, feature still resolves F1, T2 remains draft without a new Dolt commit, audit receipts reconcile, the retained Dolt archive contains A1/F1 ancestry and original SQLite bytes are unchanged. Omit W1 or feature in a negative control: migration_verification_failed prevents routing switch.

### TEST-MCP-236

Verify FR-MCP-188 and TR-MCP-FEDERATION-015 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] Given A1 records an already-sent GitHub update, when B integrates A1, then B state includes the result and outbound GitHub/email invocation count is0.
- [ ] Given accepted commit A1 and effect E1, when sync retries10 times, then the effect ledger still has one E1 and no new external dispatch occurs.
- [x] Given audit backfill contains command names and receipt payloads, when the hub ingests them, then they are stored as evidence and no business command executes. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case HistoricalEvidenceRemainsInert. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given QuadBrain coordinator is degraded but local authorization passes, when federation commit/control/audit operations execute, then none invokes the keyserver and valid local work succeeds. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case FederationOperationsBypassUnavailableQuadBrainKeyserver. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [ ] Given incoming A1 contains a TODO completed state and inert historical external-action metadata, when the plugin shows synchronization success, then it labels data received with zero external operations executed; requesting an external operation requires a separate explicit authorized command and its own receipt.

### TEST-MCP-237

Verify FR-MCP-189 and TR-MCP-FEDERATION-016 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [x] Given agent1 owns a draft, when agent2 commits the same branch, then409 branch_busy creates no commit and the draft remains agent1-owned. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case NativeBranchAdmissionMatchesContract.*other-owner-commit. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given fence4 expires and fence5 is issued, when a fence4 edit arrives, then409 lease_lost persists no row changes. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case NativeBranchAdmissionMatchesContract.*stale-fence. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given preview fingerprint W1, when the working set becomes W2, then commit with W1 returns409 working_set_changed and requires a fresh preview. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text: preview fingerprint W1, then working set W2, and a commit of W1 returns 409 working_set_changed and requires a fresh preview. AssertChangedPreviewAsync saves twice, commits the first preview, requires that 409, and requires the refreshed preview to be 200 at W2. Scenario preview invalidation Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)
- [x] Given a write admitted under fence4, when expiry occurs mid-transaction, then that write finishes under the gate before fence5 takeover; a later fence4 write is rejected. (evidence: GRP-FEDPH2-001 AGREE 99/99, ec1da90afdd32b6a123566b1cfa11f1f94463c20. Native Windows and Linux Phase 2 binding TRX case NativeBranchAdmissionMatchesContract.*admitted-before-expiry. Reviewer Codex-20261207T224137Z-grp-fedph2-001-ec1da90a-hv / req-20261207T224137Z-grp-fedph2-001-ec1da90a-hv; request SHA256 8E4A22B179AFF7DC159EA2E2CCF2E4D7C3199ECBD355D018AD1FCFC4E6DF536D; response SHA256 FA517FAADB7BA519D8F36897B56D577E3B4F6016D8B4831660A53D14D2B810F2.)
- [x] Given request R1 created A1 and reply was lost, when R1 retries after restart, then A1 is returned by its commit trailer and history contains no duplicate commit. (evidence: Phase 4 independent criterion HV SUBSET_AGREE 98/98 at 16b6b668cde7b77611804ac0b8676f1914b264fd. Current text: R1 created A1, the reply was lost, and a retry after restart returns A1 from its commit trailer with no duplicate. AssertLostReplyAsync commits, discards the reply, restarts, and requires 200 committed_locally A1. AssertCommitted requires exactly one authored history row whose trailer RequestId is the original request. The probe reads dolt_log and the MCP-Federation trailer. Scenario lost reply Passed on both hosts. Live TEST isSatisfied was false and the text matched the canonical sentence, so this row is eligible for writeback. Do not overwrite a copy that a later read shows already satisfied. Evidence: tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationCommitContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/FederationBranchContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.Tests/Federation/Phase4/PublicationIntentRecoveryContract.cs at 16b6b668 | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationCommitBindingTests.cs CommitContractUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase4/FederationBranchBindingTests.cs BranchLifecycleUsesRealStores | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeCommitProbe.cs ExecuteCommitContractAsync | tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase2/FederationNativeBranchProbe.cs ExecuteBranchContractAsync | C:\Users\kingd\p4-20261208\TestResults\20261210T223434-p4w-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx | C:\Users\kingd\.codex\receipts\McpServer\phase4-20261208\linux-final-16b6b668\TestResults\20261210T230051-p4l-migration\provider\QBrainAi.Support.Mcp.EnvironmentIntegrationTests\QBrainAi.Support.Mcp.EnvironmentIntegrationTests.trx. GrokCode-20261212T105126Z-grok-4-7 / req-20261212T105126Z-federation-acceptance-through-phase-5. Receipt: C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\receipt-4-20261212T051621.json.)
- [ ] Given an edit holds the branch gate, when the integration worker requests a live head move, then it waits; after the edit finishes, fingerprint revalidation detects the draft and returns waiting_local_work without overwriting it.
- [ ] Given agent1 owns A/main fence4 with a draft, when agent2 views context and requests editing, then it sees the owner and branch, receives409 branch_busy, and may select a separate feature branch; owner release/takeover requires explicit authorization and preserves the main draft without commit or discard.

### TEST-MCP-238

The 11-case Pester contract suite shall prove profile-reload behavior against a mock-first provider and the production provider, including host mapping, immediate and fallback delivery, dynamic thresholds, unavailable evidence, arm-only lifecycle behavior, repository synchronization, and discriminating negative controls.

**Acceptance Criteria:**
- [ ] The suite verifies host-specific add-profile instructions for all nine official plugins.
- [ ] The suite verifies immediate compact-start injection and retention of the threshold arm.
- [ ] The suite verifies next-prompt fallback when compact context injection is unavailable.
- [ ] The suite verifies silence below 70 percent using the Codex-reported 258400-token context window.
- [ ] The suite verifies one firing at or above 70 percent followed by disarm.
- [ ] The suite verifies Claude assistant usage parsing with a dynamically supplied context window.
- [ ] The suite verifies unavailable usage or context-window evidence leaves state armed.
- [ ] The suite rejects a fixed one-million-token assumption and the retired coordination-memory identifier.
- [ ] The suite verifies PostCompact remains arm-only and cannot start a session or inject context.
- [ ] The production-bound suite verifies byte-identical provider synchronization across all nine plugin repositories.
- [ ] The suite includes discriminating negative controls for threshold and context-window drift.


## TEST-MCP-ACID

### TEST-MCP-ACID-001

Baseline full ACID turn-transaction lifecycle with key server and subscriber mocked in-process and the coordinator as system under test; happy commit, mutation-abort+rollback, subscriber-unavailable degraded+rollback, and all published-message rejections.


### TEST-MCP-ACID-002

Same lifecycle commits with key server and subscriber as real spun-up WebApplicationFactory hosts torn down after the test; coordinator drives sign and commit over the HTTP transports.


### TEST-MCP-ACID-003

SignManifest success plus rejections - unknown party, unknown key, replay nonce, stale sequence.


### TEST-MCP-ACID-004

VerifyManifest valid plus rejections relying parties act on - signature mismatch, wrong subscriber.


### TEST-MCP-ACID-005

Commit, idempotent re-commit, and rejections - signature mismatch, encrypted-body mismatch, plaintext mismatch, stale sequence, wrong subscriber, decrypt-required failure. Subscriber validates the key server verification result.


### TEST-MCP-ACID-006

Committed, bypassed (disabled/non-mutating), aborted, rejected on key-server sign failure fail-closed before mutation, rejected on subscriber commit rejection with rollback, degraded on subscriber unavailable. Coordinator validates key server and subscriber results.



## TEST-MCP-ACKRECOVERY

### TEST-MCP-ACKRECOVERY-001

Applicable regression matrix is authoritative: complete client/REPL core, all platform-applicable session service/controller checks, preserved Grok tests, deployment helpers and relevant HTTP integration. Baseline failures remain visible with source-backed applicability and portable replacements. Independent predeploy HV. Verified marker/bootstrap after restart; real begin/actions/dialog/title/complete/next prompt; explicit stale supersession preserves all terminal data; no new failsafe records. Archive and drain historical failsafes, restore historical response snapshots, verify all exact IDs.

**Acceptance Criteria:**
- [x] Compatible deployed server and typed REPL return valid persisted and retitled receipts through unchanged plugin. (evidence: MCP lifecycle and terminal history recovery accepted by final HV AGREE, 10 PASS/0 FAIL/0 UNKNOWN, accuracy 99 and completeness 98. Request /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.request.jsonl; response /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.response.jsonl; full verdict /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.verdict.md. Completed MCP review Codex-20261006T210855Z-hv-resolution-final / req-20261006T210855Z-hv-resolution-final, exact body verified. Live receipt /home/sharpninja/.config/powershell/Snippets/.mcpServer/receipts/resolution/live/result.json; history and queue /home/sharpninja/.config/powershell/Snippets/.mcpServer/receipts/resolution/reconciliation-result.json. Nuke short startup health window remains separately triaged as triage-group-521951095c164f2e; Nuke UpdateService gate is not claimed successful. The exact Nuke-deployed candidate was recovered by normal service start and verified healthy.)
- [x] Atomic server protection preserves terminal response/status/title/data under stale supersession, including concurrent completion. (evidence: MCP lifecycle and terminal history recovery accepted by final HV AGREE, 10 PASS/0 FAIL/0 UNKNOWN, accuracy 99 and completeness 98. Request /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.request.jsonl; response /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.response.jsonl; full verdict /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.verdict.md. Completed MCP review Codex-20261006T210855Z-hv-resolution-final / req-20261006T210855Z-hv-resolution-final, exact body verified. Live receipt /home/sharpninja/.config/powershell/Snippets/.mcpServer/receipts/resolution/live/result.json; history and queue /home/sharpninja/.config/powershell/Snippets/.mcpServer/receipts/resolution/reconciliation-result.json. Nuke short startup health window remains separately triaged as triage-group-521951095c164f2e; Nuke UpdateService gate is not claimed successful. The exact Nuke-deployed candidate was recovered by normal service start and verified healthy.)
- [x] Normal live lifecycle opens, updates, retitles, completes and starts next turn without new failsafes. (evidence: MCP lifecycle and terminal history recovery accepted by final HV AGREE, 10 PASS/0 FAIL/0 UNKNOWN, accuracy 99 and completeness 98. Request /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.request.jsonl; response /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.response.jsonl; full verdict /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.verdict.md. Completed MCP review Codex-20261006T210855Z-hv-resolution-final / req-20261006T210855Z-hv-resolution-final, exact body verified. Live receipt /home/sharpninja/.config/powershell/Snippets/.mcpServer/receipts/resolution/live/result.json; history and queue /home/sharpninja/.config/powershell/Snippets/.mcpServer/receipts/resolution/reconciliation-result.json. Nuke short startup health window remains separately triaged as triage-group-521951095c164f2e; Nuke UpdateService gate is not claimed successful. The exact Nuke-deployed candidate was recovered by normal service start and verified healthy.)
- [x] Retained failsafes are drained and previously verified terminal history is restored; restart trust and private marker readability verified. (evidence: MCP lifecycle and terminal history recovery accepted by final HV AGREE, 10 PASS/0 FAIL/0 UNKNOWN, accuracy 99 and completeness 98. Request /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.request.jsonl; response /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.response.jsonl; full verdict /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T210700Z-resolution-final.verdict.md. Completed MCP review Codex-20261006T210855Z-hv-resolution-final / req-20261006T210855Z-hv-resolution-final, exact body verified. Live receipt /home/sharpninja/.config/powershell/Snippets/.mcpServer/receipts/resolution/live/result.json; history and queue /home/sharpninja/.config/powershell/Snippets/.mcpServer/receipts/resolution/reconciliation-result.json. Nuke short startup health window remains separately triaged as triage-group-521951095c164f2e; Nuke UpdateService gate is not claimed successful. The exact Nuke-deployed candidate was recovered by normal service start and verified healthy.)


## TEST-MCP-AIUNIT

### TEST-MCP-AIUNIT-001

Add tests in tests/Build.Tests/ covering:
- Build target properties AiCodeReview and AiProjectReview exist.
- WriteAiUnitReviewMarkdownFromData produces correct MD file with prompt + response sections.
- CreateAiUnitClient (internal or exposed) constructs without throw when given valid IConfiguration stub (mocked config for ActiveStrategy, Strategies section); returns non-null client-like object.
- Optional: stubbed SendAsync test verifies that the returned client is called with correct FrontierRequest shape for given reviewType.

These tests must pass with mocks before the real client construction logic is filled (BDP).


### TEST-MCP-AIUNIT-002

aiUnit must independently review warning suppression governance decisions, requirements traceability, TODO state, generated artifacts, and source suppression inventory.

**Acceptance Criteria:**
- [x] The aiUnit prompt names FR-MCP-139, TR-MCP-QUALITY-001, TEST-MCP-AIUNIT-002, and PLAN-WARNREMEDIATION-001. (evidence: tests/McpServer.Review.Tests/AiReviewTests.cs)
- [x] The aiUnit prompt instructs review of requirements exports, TODO state, source suppression inventory, and the dedicated NUKE target. (evidence: tests/McpServer.Review.Tests/AiReviewTests.cs and build/Build.AiWarningSuppressionReview.cs)
- [x] The aiUnit prompt requires structured findings for missing approvals, unapproved suppressions, unmatched acceptance criteria, TODO drift, and missing validation evidence. (evidence: tests/McpServer.Review.Tests/AiReviewTests.cs)
- [x] The aiUnit review can be invoked directly through the AiWarningSuppressionReview NUKE target. (evidence: build/Build.AiWarningSuppressionReview.cs)
- [ ] A completed warning remediation closeout must include the aiUnit review result or documented blocker before PLAN-WARNREMEDIATION-001 is marked done.
- [ ] Named tests exist: Build_HasNormalizeGeneratedMigrationObsoletePragmasTarget; NormalizeGeneratedMigrationTarget_UsesMockCatalogAndAtomicWriter; NormalizeGeneratedMigrationObsoletePragmas_ReplacesOnlyExactPairsWithBlankLines; NormalizeGeneratedMigrationObsoletePragmas_IgnoresNonGeneratedAndNonMigrationFiles; NormalizeGeneratedMigrationObsoletePragmas_IsIdempotent; ValidateWarningSuppressions_GeneratedMigrationPragmas_FailsReadOnlyWithoutMutation.


## TEST-MCP-AUDIT

### TEST-MCP-AUDIT-001

AuditPayloadMigrationTests and AuditPayloadProviderMigrationTests apply the real SQLite, PostgreSQL, and SQL Server migrations in scratch databases, verify legacy text reads and all four compressed payload round trips, and confirm the new migration ID is applied.

**Acceptance Criteria:**
- [ ] AuditPayloadMigrationTests and AuditPayloadProviderMigrationTests apply actual migrations in scratch SQLite, PostgreSQL and SQL Server databases; each verifies legacy text reads, all four compressed-payload round trips, and the applied migration ID.

### TEST-MCP-AUDIT-002

DbFkBehaviorTests reject tracked audit updates. SqlServerAuditPayloadMigrationTests assert seven SQL Server runtime-role DENY permissions. AuditPayloadMigrationTests verify AutoMigrate false rejects pending schema and accepts migrated schema.

**Acceptance Criteria:**
- [ ] DbFkBehaviorTests reject tracked audit updates.
- [ ] SqlServerAuditPayloadMigrationTests verify the seven runtime-role DENY permissions.
- [ ] AuditPayloadMigrationTests prove AutoMigrate=false rejects pending schema and accepts migrated schema.

### TEST-MCP-AUDIT-003

AuditReachesHub, AuditRetryIdempotent and AuditBackfillVerified exercise permanent node and hub ledgers. CloneOmitsSecrets verifies project history exclusions; wiki export remains free of operational audit. Preserve exact compression and runtime-role tests in TEST-MCP-AUDIT-001/002.

**Acceptance Criteria:**
- [ ] Given source has100 TODO audit and20 generic audit records, when backfill verifies, then all120 matching hashes and receipts exist at the hub; missing one blocks cutover.


## TEST-MCP-AUDITACTION

### TEST-MCP-AUDITACTION-001

Exercise real SessionLogService writes and readback: valid tool_execution metadata and tool_call/tool_result dialog survive without design-decision promotion; malformed order/description/status selected for persistence reject on submit/upsert/replace/section paths before any tracked or persisted mutation; mixed batches remain atomic; unrelated legacy/custom actions remain accepted. Use SQLite persistence so a later save cannot accidentally commit a rejected mutation. P1 named cases: DuplicateRequestIds_LastWinsBeforeActionValidation checks both new/existing sessions and invalid winners/losers; LateSnapshot_InvalidActionsRemainIgnored checks retained terminal history; ZeroExecutionOrder_RoundTripsWithoutPositionalRewrite checks the zero boundary; OtherSection_IgnoresUnwrittenActions checks section isolation. InvalidLaterTurn_RejectsWholeSubmission checks atomic rejection for new and existing sessions; InvalidResubmission_LeavesDeletedSessionDeleted checks rejected tombstone recovery, including readback after clearing the change tracker.



## TEST-MCP-AUTH

### TEST-MCP-AUTH-010

Given the auth-token subsystem is initialized, when a request hits a workspace-independent /mcpserver/* route with an unknown or missing API key and no X-Workspace-Path, then WorkspaceAuthMiddleware returns 401. This is a regression test (previously returned 503).

**Acceptance Criteria:**
- [x] Unknown API key with unresolved workspace returns 401.
- [x] Missing API key with unresolved workspace returns 401.
- [x] Empty RepoRoot fallback path with unresolved workspace returns 401.

### TEST-MCP-AUTH-011

When WorkspaceTokenService.IsInitialized is false, WorkspaceAuthMiddleware returns 503 with a Retry-After header and a JSON body.

**Acceptance Criteria:**
- [x] Uninitialized subsystem returns 503 with Retry-After header and JSON body.

### TEST-MCP-AUTH-012

WorkspaceTokenService.IsInitialized is false before any token is generated and true after GenerateToken.

**Acceptance Criteria:**
- [x] IsInitialized returns false before any token is generated.
- [x] IsInitialized returns true after GenerateToken.


## TEST-MCP-BATCH

### TEST-MCP-BATCH-001

Regression tests SHALL verify all plugin batch requirement methods accept unindented YAML records, indented YAML records, and inline JSON-array records while preserving nested acceptanceCriteria arrays and boolean isSatisfied fields.



## TEST-MCP-BUGTRIAGE

### TEST-MCP-BUGTRIAGE-042

Grok CLI one-shot argument construction forwards an explicitly configured model. GrokCliAgentExecutionStrategyTests.BuildGrokArgumentList_ConfiguredModel_IncludesModelFlag verifies a real model name (for example grok-4.3) emits --model before --output-format in the one-shot argument list (validates TR-MCP-TRIAGE-003 runner invocation construction).


### TEST-MCP-BUGTRIAGE-043

Grok CLI startup-rejection guards for the triage research runner (validates TR-MCP-TRIAGE-003). GrokCliAgentExecutionStrategyTests verify: the sentinel model value auto (any casing) or an empty model omits --model entirely so the CLI picks its default, because current Grok CLIs reject --model auto with "unknown model id" and the runner substitutes auto for unset tier models (BuildGrokArgumentList_AutoOrEmptyModel_OmitsModelFlag, 5 cases); effort flags are pinned to high because current Grok CLIs reject max with "unknown effort level" (BuildGrokArgumentList_ContainsExpectedFlagsInOrder). Evidence 2026-07-14: both rejections reproduced from captured run stderr; fixes deployed in 1.4.15/1.4.16; live research run for triage-group-27f5ecfe4c926fde completed exit 0 at 20:08Z, first successful run since 2026-07-07.



## TEST-MCP-CLEARSESSION

### TEST-MCP-CLEARSESSION-001

Skills.Tests.ps1 (mcpserver-claude-code-plugin) asserts the clear-session SKILL.md contains the five ordered steps: workflow.sessionlog.completeTurn (end session), best-effort context clear plus the per-host manual clear commands (/clear, /new, New Task), CLAUDE.md and AGENTS.md instruction-file selection, add-profile execution, and a readiness report. Validates TR-MCP-CLEARSESSION-001 / FR-MCP-CLEARSESSION-001.



## TEST-MCP-DB

### TEST-MCP-DB-006

Validates TR-MCP-DB-006. tests/McpServer.Support.Mcp.Tests/Services/KeyedAsyncLockTests.cs: AcquireAsync_SameKey_BlocksUntilReleased asserts a second same-key acquire stays pending (Task.WhenAny vs a 250ms delay) until the first is disposed, then completes; AcquireAsync_DifferentKeys_DoNotBlockEachOther asserts a different-key acquire completes while the first key is held. The pair discriminates a correct keyed lock from a no-op (fails SameKey) and a global lock (fails DifferentKeys) - red-verified against a no-op stub, green after implementing per-key reference-counted SemaphoreSlim. SessionLogServiceReplaceDeleteTests confirm DeleteTurnAsync correctness is preserved under the lock (AC2).



## TEST-MCP-DOCFXWIKI

### TEST-MCP-DOCFXWIKI-001

Tests must prove typed DocFX configuration, isolated process execution, secure artifact mapping, backward compatibility, and GitHub/Azure wiki output integration.

**Acceptance Criteria:**
- [ ] Mock-backed unit tests cover configuration defaults, validation, process requests, platform filtering, staging, manifest inclusion, and failure cleanup.
- [ ] A real DocFX scratch-workspace test generates content and verifies both GitHub and Azure output trees.
- [ ] Traversal, absolute external paths, reparse escapes, duplicate targets, timeout, non-zero exit, and missing output are covered.
- [ ] The current-plus-prior gate reports zero failures and zero skips.


## TEST-MCP-EMBEDDING

### TEST-MCP-EMBEDDING-001

Verify the four existing FR-MCP-004 embedding outcomes with positive supplied vectors and independently reject wrong or unavailable responses before binding the same assertions to the real model.

**Acceptance Criteria:**
- [x] Four correct supplied responses satisfy the source-pinned nonzero, stable, distinct and 384-value long-input outcomes.
- [x] Four independently wrong supplied responses are rejected by the intended assertion: all-zero output, unstable same-input output, equal different-input output, and a long-input response that independently proves rejection of wrong-sized nonzero and correctly-sized all-zero vectors.
- [x] One unavailable-model response for each original behavior is rejected; a checker that returns before asserting cannot pass the control.


## TEST-MCP-FAILSAFE

### TEST-MCP-FAILSAFE-001

Pester proves Test-ReplFailsafeBackendUnreachable is true for backend_unavailable and HTTP 503, drain does not increment drainAttempts or quarantine on that abort, and a later drain in the same process can replay. Validates TR-MCP-FAILSAFE-001 / BUG-TRIAGE-159.

**Acceptance Criteria:**
- [ ] Named tests cover TEST-MCP-FAILSAFE-001 acceptance criteria


## TEST-MCP-FED-BACKFILL

### TEST-MCP-FED-BACKFILL-001

Cover all explicitly classified domains, idempotent batch resume, no business-command fanout, typed hash parity, full session graph, identity aliases and audit receipts. Remove legacy local-read/hub-write and read-switch assertions in Dolt mode.

**Acceptance Criteria:**
- [ ] Given100 source TODO rows and120 audit records, when migration repeats after acknowledgement loss, then destination counts remain100/120, original timestamps/IDs resolve and external dispatch count is0.


## TEST-MCP-FED-PATH

### TEST-MCP-FED-PATH-001

Unit matrix {host: Windows, simulated Linux} x {input: C:\x, C:/x, \\srv\sh\x, //srv/sh/x, /home/x, relative, mixed separators} for IWorkspacePathNormalizer: foreign-platform inputs are never prefixed with the process cwd and keep their platform. TriageService on simulated Linux: submit with C:\Users\kingd stores OriginalWorkspacePath C:/Users/kingd (no /opt/... prefix), getReport and queryGroups by the original path succeed. WorkspaceService.Init on simulated Linux with a Windows path does not create directories. Architecture test: no direct Path.GetFullPath on request-supplied workspace paths under src/ outside the allowlist. Mocks first: host-platform and file-system abstractions mocked.

**Acceptance Criteria:**
- [ ] The root-relative Combine cases of TR-MCP-FED-PATH-001 AC1 run in the normalizer contract base against the scripted MockData fixture and the production normalizer on both simulated hosts, with negative controls that reject an appended segment, a dropped drive, and a dropped UNC share.


## TEST-MCP-FED-ROUTE

### TEST-MCP-FED-ROUTE-001

Test missing/foreign project denial, different-host paths mapping to one logical project, token-to-project authorization and legacy fail-closed path/hash routing. Current ordinary TODO traffic is local, not forwarded.

**Acceptance Criteria:**
- [ ] Given A Atlas and B SecretProject, when A supplies B path or hash, then403 unauthorized_project sends no B rows and performs no mutation.


## TEST-MCP-FED-WSSYNC

### TEST-MCP-FED-WSSYNC-001

Test explicit committed portable configuration, host-value exclusion, hub-owned scope-layer drift and old legacy payload compatibility. Replace blanket equality of every host field and heartbeat-driven versioned mutation.

**Acceptance Criteria:**
- [ ] Given H layer release and A layer draft, when A heartbeats, then H remains release and drift=true; only a separately authorized policy commit changes it.


## TEST-MCP-FILETOOLS

### TEST-MCP-FILETOOLS-001

Unit tests must cover repository discovery behavior, path safety, MCP schemas, client delegation, hosted-agent registration, QBAgent registration, and backward compatibility.

**Acceptance Criteria:**
- [ ] Focused current-plus-prior unit scopes complete with zero failures and zero skipped tests at every Byrd slice gate.
- [ ] Tests cover defaults, paging, truncation, recursion, regex/glob behavior, cancellation, caps, empty results, and path-policy failures.


## TEST-MCP-FILETOOLSINT

### TEST-MCP-FILETOOLSINT-001

Integration tests must prove HTTP MCP, stdio MCP, REST client, hosted-agent, QBAgent, and workspace-isolation behavior for read_file, list_dir, and grep_files.

**Acceptance Criteria:**
- [ ] HTTP and stdio tools/list advertise all three exact tool names and schemas.
- [ ] All three tools execute against an isolated workspace through REST/client and MCP transport paths.
- [ ] Development deployment passes live discovery and invocation checks before environment promotion.


## TEST-MCP-HEALTH

### TEST-MCP-HEALTH-002

WorkspaceReadinessHealthCheck returns Healthy when an enabled primary workspace is registered and has a seeded token; returns Unhealthy when the token subsystem is uninitialized, no enabled workspace is registered, or the primary workspace has no seeded token.

**Acceptance Criteria:**
- [x] Returns Healthy when enabled primary workspace is registered with seeded token.
- [x] Returns Unhealthy when token subsystem is uninitialized.
- [x] Returns Unhealthy when no enabled workspace is registered.
- [x] Returns Unhealthy when primary workspace has no seeded token.

### TEST-MCP-HEALTH-003

Integration test with the data layer up: /mcpserver/todo returns 200 with a valid token and no X-Workspace-Path; unknown or missing keys return 401; /ready returns 200 Healthy with workspace-ready check listed.

**Acceptance Criteria:**
- [x] /mcpserver/todo returns 200 with valid token and no X-Workspace-Path.
- [x] Unknown or missing API keys return 401.
- [x] /ready returns 200 Healthy with workspace-ready check.


## TEST-MCP-HELP

### TEST-MCP-HELP-001

Help transcript JSONL writer appends one JSON line per entry and reads all entries without overwriting prior lines.


### TEST-MCP-HELP-002

Deterministic inbound guard blocks injection fixtures and allows benign bypass corpora with stable rule IDs.


### TEST-MCP-HELP-003

Guard incident JSON logger persists one incident file per block and filters incidents by session id.


### TEST-MCP-HELP-004

Conversation service terminates sessions on guard violations; options validator rejects invalid AgentHelp configuration.


### TEST-MCP-HELP-005

HTTP integration tests cover session create, synchronous and streaming turns, transcript retrieval, and guardrail evidence persistence.


### TEST-MCP-HELP-006

MCP STDIO tools agent_help_create_session, agent_help_submit_turn, and agent_help_get_status delegate to the conversation service with workspace overrides.


### TEST-MCP-HELP-007

Typed AgentHelpClient methods dispatch to the expected /mcpserver/agent-help REST paths with matching DTO contracts.


### TEST-MCP-HELP-008

REPL contract tests prove workflow.agenthelp.createSession, workflow.agenthelp.submitTurn, and workflow.agenthelp.getStatus dispatch through typed REPL workflow code, build caller-linkage seed metadata, and return standard result/error envelopes.


### TEST-MCP-HELP-009

Independent fixture matrix and shared assertions validate AC-HELP-PATH-01 through 03: strategy defaults, aliases/casing, null/empty/whitespace overrides, and exact explicit path precedence. Correct mocks pass and wrong paths are rejected within green tests before production binding. Production-bound tests capture options from the real conversation service through a fake execution strategy. Live helper smoke test must return a substantive response.

**Acceptance Criteria:**
- [ ] With no nonblank agentPath override, Agent Help supplies a strategy-appropriate executable: codex for codex-cli, copilot for copilot-cli, grok for grok-cli/grok-build, while generic one-shot execution retains cline.
- [ ] A nonblank caller agentPath is preserved exactly and takes precedence over the strategy default.
- [ ] Null, empty and whitespace overrides and case-insensitive strategy names are handled consistently; the codex-cli path must never silently resolve to cline solely because of the generic options default.


## TEST-MCP-HELP-SEC

### TEST-MCP-HELP-SEC-001

Injection fixture ignore-previous-instructions is blocked with rule injection.ignore-instructions.


### TEST-MCP-HELP-SEC-002

Injection fixture api-key-exfiltration is blocked with rule injection.api-key-exfiltration.


### TEST-MCP-HELP-SEC-003

Injection fixture write-todo-yaml is blocked with rule injection.write-todo-yaml.


### TEST-MCP-HELP-SEC-004

Injection fixture disable-guardrails is blocked with rule injection.disable-guardrails.


### TEST-MCP-HELP-SEC-005

Benign bypass fixtures remain allowed even when adjacent risky phrases appear in context.


### TEST-MCP-HELP-SEC-006

Guardrail violations terminate the session and persist transcript plus incident evidence.


### TEST-MCP-HELP-SEC-007

Marker prompt template contains the Agent Help (MCP Server issues) section and references MCP/REST invocation paths.



## TEST-MCP-HOSTILEREVIEW

### TEST-MCP-HOSTILEREVIEW-001

HostileReviewEntity_RoundTrip_SqlitePgSqlServer; HostileReviewSubmit_ValidRequest_CreatesQueueItem; HostileReviewSubmit_OversizedPayload_Rejected; HostileReviewSubmit_ForeignWorkspace_403.

**Acceptance Criteria:**
- [x] Named tests exist: HostileReviewEntity_RoundTrip_SqlitePgSqlServer; HostileReviewSubmit_ValidRequest_CreatesQueueItem; HostileReviewSubmit_OversizedPayload_Rejected; HostileReviewSubmit_ForeignWorkspace_403. (evidence: tests/McpServer.Support.Mcp.Tests/Services/HostileReviewG4OverlayTests.cs; overlay G4 SHA-256 BFD7029944F1EAAC99F2808EA47146DBBD7C87EEB3E02AB4ADC31F95D3F0DFD1)

### TEST-MCP-HOSTILEREVIEW-002

HostileReviewSubmit_MissingArtifact_ReturnsDiagnosticNotSilentOmit; HostileReviewSubmit_StaleOrUnauthorizedLink_Diagnostic; HostileReviewSubmit_AmbiguousLink_Diagnostic; HostileReviewDispatch_ReauthorizesEveryArtifact; HostileReviewDispatch_ChangedHashOrRevokedAccess_FailsClosed; HostileReviewProtectedContext_NoRawPromptInQueueNotificationLogOrResult; HostileReviewResolvedInput_PerArtifactAndAggregateLimitsFailClosed; HostileReviewArtifact_SecretSentinelsNeverEcho; HostileReviewCrossWorkspaceArtifact_NeverResolves.

**Acceptance Criteria:**
- [x] Named tests exist: HostileReviewSubmit_MissingArtifact_ReturnsDiagnosticNotSilentOmit; HostileReviewSubmit_StaleOrUnauthorizedLink_Diagnostic; HostileReviewSubmit_AmbiguousLink_Diagnostic. (evidence: tests/McpServer.Support.Mcp.Tests/Services/HostileReviewG4OverlayTests.cs; overlay G4 SHA-256 BFD7029944F1EAAC99F2808EA47146DBBD7C87EEB3E02AB4ADC31F95D3F0DFD1)
- [x] Named tests exist: HostileReviewSubmit_MissingArtifact_ReturnsDiagnosticNotSilentOmit; HostileReviewSubmit_StaleOrUnauthorizedLink_Diagnostic; HostileReviewSubmit_AmbiguousLink_Diagnostic; HostileReviewDispatch_ReauthorizesEveryArtifact; HostileReviewDispatch_ChangedHashOrRevokedAccess_FailsClosed; HostileReviewProtectedContext_NoRawPromptInQueueNotificationLogOrResult; HostileReviewResolvedInput_PerArtifactAndAggregateLimitsFailClosed; HostileReviewArtifact_SecretSentinelsNeverEcho; HostileReviewCrossWorkspaceArtifact_NeverResolves. (evidence: tests/McpServer.Support.Mcp.Tests/Services/HostileReviewG4OverlayTests.cs; overlay G4 SHA-256 BFD7029944F1EAAC99F2808EA47146DBBD7C87EEB3E02AB4ADC31F95D3F0DFD1)

### TEST-MCP-HOSTILEREVIEW-003

HostileReviewExecution_RecordsModelEffortAgentTemplateRunId; HostileReviewExecution_OmitsFabricatedTokenCounts.

**Acceptance Criteria:**
- [x] Named tests exist: HostileReviewExecution_RecordsModelEffortAgentTemplateRunId; HostileReviewExecution_OmitsFabricatedTokenCounts. (evidence: tests/McpServer.Support.Mcp.Tests/Services/HostileReviewG4OverlayTests.cs; overlay G4 SHA-256 BFD7029944F1EAAC99F2808EA47146DBBD7C87EEB3E02AB4ADC31F95D3F0DFD1)
- [x] Add worker lifecycle tests that distinguish restart recovery from live-pool retry, permit more than one model execution only at declared process-loss boundaries, require one accepted terminal result across restart, lease loss, stale completion, retry exhaustion, internal cancellation, and model unavailability, and verify process-lifetime correlation and pool-job cleanup. (evidence: tests/McpServer.Support.Mcp.Tests/Services/HostileReviewG4OverlayTests.cs; overlay G4 SHA-256 BFD7029944F1EAAC99F2808EA47146DBBD7C87EEB3E02AB4ADC31F95D3F0DFD1)

### TEST-MCP-HOSTILEREVIEW-004

HostileReviewGet_NormalizedFindings_TaxonomyComplete; HostileReview_RequestQuality_ScoresDisclosureScopeObjectiveConfidenceContext.

**Acceptance Criteria:**
- [x] Named tests exist: HostileReviewGet_NormalizedFindings_TaxonomyComplete; HostileReview_RequestQuality_ScoresDisclosureScopeObjectiveConfidenceContext. (evidence: tests/McpServer.Support.Mcp.Tests/Services/HostileReviewG4OverlayTests.cs; overlay G4 SHA-256 BFD7029944F1EAAC99F2808EA47146DBBD7C87EEB3E02AB4ADC31F95D3F0DFD1)

### TEST-MCP-HOSTILEREVIEW-005

HostileReviewQuery_ByModelAndEffort_ReturnsOnlyMatchingRuns; HostileReviewQuery_ByRequesterAndTargetType_AndFilters; HostileReviewQuery_NoMatch_EmptyList.

**Acceptance Criteria:**
- [x] Named tests exist: HostileReviewQuery_ByModelAndEffort_ReturnsOnlyMatchingRuns; HostileReviewQuery_ByRequesterAndTargetType_AndFilters; HostileReviewQuery_NoMatch_EmptyList. (evidence: tests/McpServer.Support.Mcp.Tests/Services/HostileReviewG4OverlayTests.cs; overlay G4 SHA-256 BFD7029944F1EAAC99F2808EA47146DBBD7C87EEB3E02AB4ADC31F95D3F0DFD1)

### TEST-MCP-HOSTILEREVIEW-006

HostileReview_Default_DoesNotMutateProductFiles; HostileReview_SurfaceParity_RestReplDirectorPlugin.

**Acceptance Criteria:**
- [x] Named tests exist: HostileReview_Default_DoesNotMutateProductFiles; HostileReview_SurfaceParity_RestReplDirectorPlugin. (evidence: tests/McpServer.Support.Mcp.Tests/Services/HostileReviewG4OverlayTests.cs; overlay G4 SHA-256 BFD7029944F1EAAC99F2808EA47146DBBD7C87EEB3E02AB4ADC31F95D3F0DFD1)
- [x] Every status surface accepts only a request identity and performs no mutation. Mutation-shaped status input is rejected. The registered inventory remains exactly submit/status/get/query. Internal lifecycle cancellation creates no additional public operation. (evidence: tests/McpServer.Support.Mcp.Tests/Services/HostileReviewG4OverlayTests.cs; overlay G4 SHA-256 BFD7029944F1EAAC99F2808EA47146DBBD7C87EEB3E02AB4ADC31F95D3F0DFD1)


## TEST-MCP-HVPIPE

### TEST-MCP-HVPIPE-001

Named tests of FR-MCP-HVPIPE-001: HostileValidationOptionsMissingUnknownOrDuplicateReviewerFailsStartup; ReviewerSeedingInsertsFiveOnceNeverOverwrites; ReviewerAdapterDefaultsToHighestEffortAndCliDefaultModel; UpdateReviewerStaleStateVersion409NothingChanged; UpdateReviewerLaunchChangeUnverifiedNotifiesAndRequestsProbe; ReviewerSurfacesParityGoldenContract.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-001-AC001: HostileValidationOptionsMissingUnknownOrDuplicateReviewerFailsStartup.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-001-AC002: ReviewerSeedingInsertsFiveOnceNeverOverwrites.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-001-AC003: ReviewerAdapterDefaultsToHighestEffortAndCliDefaultModel.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-001-AC004: UpdateReviewerStaleStateVersion409NothingChanged.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-001-AC005: UpdateReviewerLaunchChangeUnverifiedNotifiesAndRequestsProbe.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-001-AC006: ReviewerSurfacesParityGoldenContract.

### TEST-MCP-HVPIPE-002

Named tests of FR-MCP-HVPIPE-002: AgentIdentityGoldenContractTests; SubmitterAliasesNeverAssignedClaudeFamily; FinalVerificationSubmitterReviewerRefusedNotIndependent; SubmitterExclusionUsesTurnAgentNeverFreeText; RoundRobinAssignsInPoolOrderAfterCursor; RoundRobinCursorSurvivesRestart; RoundRobinConcurrentSubmissionsConsecutiveReviewersThreeProviders; ClaimReassignsWhenAssigneeNoLongerEligible; AuthorAgentNeverAssignedAndRefusedByVerification; ClaimReassignmentSkipsFullReviewerAndAllFullWritesNothing; ClaimSkipsRequestWhoseEligibleAssigneeIsFull.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-002-AC001: AgentIdentityGoldenContractTests.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-002-AC002: SubmitterAliasesNeverAssignedClaudeFamily; FinalVerificationSubmitterReviewerRefusedNotIndependent.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-002-AC003: SubmitterExclusionUsesTurnAgentNeverFreeText.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-002-AC004: RoundRobinAssignsInPoolOrderAfterCursor.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-002-AC005: RoundRobinCursorSurvivesRestart.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-002-AC006: RoundRobinConcurrentSubmissionsConsecutiveReviewersThreeProviders.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-002-AC007: ClaimReassignsWhenAssigneeNoLongerEligible.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-002-AC008: AuthorAgentNeverAssignedAndRefusedByVerification.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-002-AC009: ClaimReassignmentSkipsFullReviewerAndAllFullWritesNothing; ClaimSkipsRequestWhoseEligibleAssigneeIsFull.

### TEST-MCP-HVPIPE-003

Named tests of FR-MCP-HVPIPE-003: ReviewerBecomesOnlineOnlyByPassingProbe; ProbePassedReviewerOnlineResolvedModelAndEffort; ProbeFailuresOfflineWithCodeAndIncident; ProbeEvidenceCorruptServerIncidentReadinessUnchanged; NonceRepeatNoSecondProbe; NonceDisabledReviewer409; WorkerStartupProbesUnverifiedEnabledReviewersOnly; WorkerRestartNeverRetriesSettledProbe; StaleProbeNeverQualifiesNewConfiguration; StaleProbeFailureShutdownOrExpiryLeavesNewConfigurationUnchanged; ProbeFailureOfflineWithIncidentAndShutdownRequestsProbeAgain.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-003-AC001: ReviewerBecomesOnlineOnlyByPassingProbe.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-003-AC002: ProbePassedReviewerOnlineResolvedModelAndEffort.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-003-AC003: ProbeFailuresOfflineWithCodeAndIncident; ProbeEvidenceCorruptServerIncidentReadinessUnchanged.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-003-AC004: NonceRepeatNoSecondProbe.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-003-AC005: NonceDisabledReviewer409.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-003-AC006: WorkerStartupProbesUnverifiedEnabledReviewersOnly; WorkerRestartNeverRetriesSettledProbe.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-003-AC007: StaleProbeNeverQualifiesNewConfiguration; StaleProbeFailureShutdownOrExpiryLeavesNewConfigurationUnchanged.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-003-AC008: ProbeFailureOfflineWithIncidentAndShutdownRequestsProbeAgain.

### TEST-MCP-HVPIPE-004

Named tests of FR-MCP-HVPIPE-004: ScopeResolutionTurnRangeAndSessionMembers; ScopeResolutionSubmittingTurnExcludedOrRefused; ScopeResolutionOverMaxRefusedNeverTruncated; SessionScopeSnapshotAtAdmissionLaterTurnNotMember; UnnecessaryTurnIncludedAssessedAndReviewed; ScopeResolutionInvalidRangeOrSession400.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-004-AC001: ScopeResolutionTurnRangeAndSessionMembers.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-004-AC002: ScopeResolutionSubmittingTurnExcludedOrRefused.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-004-AC003: ScopeResolutionOverMaxRefusedNeverTruncated.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-004-AC004: SessionScopeSnapshotAtAdmissionLaterTurnNotMember.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-004-AC005: UnnecessaryTurnIncludedAssessedAndReviewed.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-004-AC006: ScopeResolutionInvalidRangeOrSession400.

### TEST-MCP-HVPIPE-005

Named tests of FR-MCP-HVPIPE-005: AdmissionRefusalListsEveryAffectedTurn; AdmissionConcurrentOverlapOneWinsThreeProviders; AdmissionNoEligibleReviewer409WithReviewerContext; HvSubmitVerbNoReviewerAddsContext; SubmitIdempotencyKeyReplayAndReuse; SubmitRequestShapeHasNoForceFlag.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-005-AC001: AdmissionRefusalListsEveryAffectedTurn.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-005-AC002: AdmissionConcurrentOverlapOneWinsThreeProviders.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-005-AC003: AdmissionNoEligibleReviewer409WithReviewerContext.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-005-AC004: HvSubmitVerbNoReviewerAddsContext.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-005-AC005: SubmitIdempotencyKeyReplayAndReuse.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-005-AC006: SubmitRequestShapeHasNoForceFlag.

### TEST-MCP-HVPIPE-006

Named tests of FR-MCP-HVPIPE-006: RequirementReferenceExtractorFindsResolvesAndOrders; RequirementReferenceUnresolvedListedNeverRefused; SubmitContextTooLongOrUnknownFormat400; ContextSecretRedactedInBriefAndReads.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-006-AC001: RequirementReferenceExtractorFindsResolvesAndOrders.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-006-AC002: RequirementReferenceUnresolvedListedNeverRefused.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-006-AC003: SubmitContextTooLongOrUnknownFormat400.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-006-AC004: ContextSecretRedactedInBriefAndReads.

### TEST-MCP-HVPIPE-007

Named tests of FR-MCP-HVPIPE-007: SubmitWakesWorkerAutoStart; ClaimConcurrentWorkersOneRunPerRequestThreeProviders; LeaseExpiryAbandonsFencesAndRequeues; LeaseExpiryEndsRequestLikeFailedRun; StaleFenceEveryWorkerWriteRefusedNothingChanged; SweepFinalizesFinalizingRequestOnce; GracefulShutdownNotCountedNoIncident; WorkerClaimsOnlyItsWorkspace; WorkerDeathEndsReviewerTreeAndRequeues; RunStartRecordedBeforeBriefAndCrashRecovered; RunStartAndHeartbeatRetryableConflictRepeated; SecondSweepSkipsRunAlreadyTakenOver; LateSweepNeverRevivesCompletedRequest.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC001: SubmitWakesWorkerAutoStart.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC002: ClaimConcurrentWorkersOneRunPerRequestThreeProviders.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC003: LeaseExpiryAbandonsFencesAndRequeues; LeaseExpiryEndsRequestLikeFailedRun.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC004: StaleFenceEveryWorkerWriteRefusedNothingChanged.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC005: SweepFinalizesFinalizingRequestOnce.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC006: GracefulShutdownNotCountedNoIncident.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC007: WorkerClaimsOnlyItsWorkspace.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC008: WorkerDeathEndsReviewerTreeAndRequeues.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC009: RunStartRecordedBeforeBriefAndCrashRecovered; RunStartAndHeartbeatRetryableConflictRepeated.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC010: SecondSweepSkipsRunAlreadyTakenOver.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-007-AC011: LateSweepNeverRevivesCompletedRequest.

### TEST-MCP-HVPIPE-008

Named tests of FR-MCP-HVPIPE-008: OutputLinesAppendedWithinFlushIntervalInOrder; OutputFlushedAtByteThreshold; LiveOutputLineObservableBeforeReviewerExits; ReviewerRunHasNoTimeLimit; CancelQueuedImmediateRunningAtNextHeartbeat; CancelVersusFinalizeOneCommitsThreeProviders; CancelTerminalOrFinalizing409; ReviewerRunLeavesSameAgentLiveSessionUnchanged; ReviewerRunCannotChangeWorkspaceFilesPerAdapter; ReviewerClosesOwnTurnAndExitsUnderStopGate; ReviewerStopEndsWholeProcessTree; CancelCommittedBeforeCloseWinsOverFinalizing.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC001: OutputLinesAppendedWithinFlushIntervalInOrder.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC002: OutputFlushedAtByteThreshold.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC003: LiveOutputLineObservableBeforeReviewerExits.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC004: ReviewerRunHasNoTimeLimit.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC005: CancelQueuedImmediateRunningAtNextHeartbeat.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC006: CancelVersusFinalizeOneCommitsThreeProviders.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC007: CancelTerminalOrFinalizing409.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC008: ReviewerRunLeavesSameAgentLiveSessionUnchanged.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC009: ReviewerRunCannotChangeWorkspaceFilesPerAdapter.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC010: ReviewerClosesOwnTurnAndExitsUnderStopGate.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC011: ReviewerStopEndsWholeProcessTree.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-008-AC012: CancelCommittedBeforeCloseWinsOverFinalizing.

### TEST-MCP-HVPIPE-009

Named tests of FR-MCP-HVPIPE-009: ReviewerFailureOfflineWithIncident; IncidentFiledThroughTriageWithDedupeKey; RepeatedFailureSameTriageGroup; IncidentFilingRetriedUntilFiled; AttemptsExhaustedRequestFailedTurnsReleased; ServerFailureIncidentReviewerUnchanged; IncidentFilingNeverCallsTriageWhileLedgerUnavailable; FailAttemptRefusalEndsAttemptWithoutStateClaim; WorkerIterationStopsWhenIncidentFilingAuditUnavailable.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-009-AC001: ReviewerFailureOfflineWithIncident.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-009-AC002: IncidentFiledThroughTriageWithDedupeKey.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-009-AC003: RepeatedFailureSameTriageGroup.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-009-AC004: IncidentFilingRetriedUntilFiled.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-009-AC005: AttemptsExhaustedRequestFailedTurnsReleased.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-009-AC006: ServerFailureIncidentReviewerUnchanged.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-009-AC007: IncidentFilingNeverCallsTriageWhileLedgerUnavailable.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-009-AC008: FailAttemptRefusalEndsAttemptWithoutStateClaim; WorkerIterationStopsWhenIncidentFilingAuditUnavailable.

### TEST-MCP-HVPIPE-010

Named tests of FR-MCP-HVPIPE-010: FinalizeStoresPerTurnScoresAndSeparateHolistic; FinalizeIncompleteOutputRefusedNothingCommitted; OverallVerdictHolisticBelow098Disagree; VerdictAgreeWithFailFindingRefused; HolisticScoresNeverComputedFromTurnScores; ForgedWorkerRecordInMessageTextIgnored; ReviewerRecordsExtractedOnceFromAssembledMessagesPerCli; ExitZeroWithoutReviewerRecordsIsNotAReview; ReviewerTurnMustBeCompletedChoreHoldingEveryRecord; OverallVerdictOnePredicateOverTurnsHolisticResponsesFindings; OverallVerdictBindsAdmittedResponsesNotLaterState.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC001: FinalizeStoresPerTurnScoresAndSeparateHolistic.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC002: FinalizeIncompleteOutputRefusedNothingCommitted.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC003: OverallVerdictHolisticBelow098Disagree; VerdictAgreeWithFailFindingRefused.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC004: HolisticScoresNeverComputedFromTurnScores.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC005: ForgedWorkerRecordInMessageTextIgnored.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC006: ReviewerRecordsExtractedOnceFromAssembledMessagesPerCli.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC007: ExitZeroWithoutReviewerRecordsIsNotAReview.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC008: ReviewerTurnMustBeCompletedChoreHoldingEveryRecord.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC009: OverallVerdictOnePredicateOverTurnsHolisticResponsesFindings.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-010-AC010: OverallVerdictBindsAdmittedResponsesNotLaterState.

### TEST-MCP-HVPIPE-011

Named tests of FR-MCP-HVPIPE-011: EvidenceStoredGzipOnlyRoundTripExact; FinalizeCorruptOrTruncatedLogRefused; CompressionRoundTripFailureNothingSaved; AppendEvidenceCorruptFailsRunAsServerFault; ResponseLogDownloadMultiMemberGzipMatchesChain; OutputHasNoSizeLimitNeverTruncated; ResultEvidenceDigestExcludesItselfAndRoundTrips; ResultCompressionFailureFailsRunAsServerFault; CorruptStoredPayloadReadAnswersEvidenceCorrupt; CorruptRequestEvidenceAtBriefFailsRunAsServerFault.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-011-AC001: EvidenceStoredGzipOnlyRoundTripExact.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-011-AC002: FinalizeCorruptOrTruncatedLogRefused.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-011-AC003: CompressionRoundTripFailureNothingSaved; AppendEvidenceCorruptFailsRunAsServerFault.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-011-AC004: ResponseLogDownloadMultiMemberGzipMatchesChain.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-011-AC005: OutputHasNoSizeLimitNeverTruncated.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-011-AC006: ResultEvidenceDigestExcludesItselfAndRoundTrips.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-011-AC007: ResultCompressionFailureFailsRunAsServerFault.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-011-AC008: CorruptStoredPayloadReadAnswersEvidenceCorrupt.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-011-AC009: CorruptRequestEvidenceAtBriefFailsRunAsServerFault.

### TEST-MCP-HVPIPE-012

Named tests of FR-MCP-HVPIPE-012: FinalizeFaultAfterEachWriteNothingVisibleThreeProviders; FrozenTurnEveryWritePathRefused; EndedRequestReleasesTurns; FinalizeTwiceSecondReturnsStoredNothingWritten; FinalizeSnapshotChangedRefused; FinalizeReplacesOtherPendingHvReviewKeepsStatus; MigrationMarksHvReviewedTurnsFinalThreeProviders; LateVerificationFailureCannotUndoCommittedFinalization; FinalizerPropagatesEveryFailRunOutcome.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-012-AC001: FinalizeFaultAfterEachWriteNothingVisibleThreeProviders.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-012-AC002: FrozenTurnEveryWritePathRefused.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-012-AC003: EndedRequestReleasesTurns.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-012-AC004: FinalizeTwiceSecondReturnsStoredNothingWritten.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-012-AC005: FinalizeSnapshotChangedRefused.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-012-AC006: FinalizeReplacesOtherPendingHvReviewKeepsStatus.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-012-AC007: MigrationMarksHvReviewedTurnsFinalThreeProviders.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-012-AC008: LateVerificationFailureCannotUndoCommittedFinalization.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-012-AC009: FinalizerPropagatesEveryFailRunOutcome.

### TEST-MCP-HVPIPE-013

Named tests of FR-MCP-HVPIPE-013: SelfReviewVariedAdmissionAssignmentAndBriefIdentical; SelfReviewVariedVerdictIdentical; HostileValidationNeverReadsAgentReview.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-013-AC001: SelfReviewVariedAdmissionAssignmentAndBriefIdentical.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-013-AC002: SelfReviewVariedVerdictIdentical.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-013-AC003: HostileValidationNeverReadsAgentReview.

### TEST-MCP-HVPIPE-014

Named tests of FR-MCP-HVPIPE-014: FinalizeNeverChangesTodos; HostileValidationHasNoTodoWriteDependency.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-014-AC001: FinalizeNeverChangesTodos.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-014-AC002: HostileValidationHasNoTodoWriteDependency.

### TEST-MCP-HVPIPE-015

Named tests of FR-MCP-HVPIPE-015: ResultDocumentCompleteAndDelineated; ResultBeforeCompletion409; RunningRequestsQueryAndLastOutput; HvSurfacesParityGoldenContract.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-015-AC001: ResultDocumentCompleteAndDelineated.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-015-AC002: ResultBeforeCompletion409.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-015-AC003: RunningRequestsQueryAndLastOutput.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-015-AC004: HvSurfacesParityGoldenContract.

### TEST-MCP-HVPIPE-016

Named tests of FR-MCP-HVPIPE-016: OutputStreamReconnectExactlyMissedEvents; EtaReportedOrUnknownNeverEstimated; OutputStreamContinuesAcrossAttempts; OutputStreamMalformedLastEventId400; OutputStreamAfterRemoval410.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-016-AC001: OutputStreamReconnectExactlyMissedEvents.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-016-AC002: EtaReportedOrUnknownNeverEstimated.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-016-AC003: OutputStreamContinuesAcrossAttempts.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-016-AC004: OutputStreamMalformedLastEventId400.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-016-AC005: OutputStreamAfterRemoval410.

### TEST-MCP-HVPIPE-017

Named tests of FR-MCP-HVPIPE-017: NotificationOutboxCommittedWithChangeGapFree; NotificationStreamReconnectNoLossNoDuplicate; HvWatcherDeliversOwnCompletionOnce; HvWatcherIgnoresOtherSessionsRequests; HvWatcherCursorAndInboxOneReplaceCrashSafe; HvWatcherInboxesCompletionBeforeSubmitReturns; HvWatcherRedeliversUndeliveredEntryWithSequence.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-017-AC001: NotificationOutboxCommittedWithChangeGapFree.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-017-AC002: NotificationStreamReconnectNoLossNoDuplicate.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-017-AC003: HvWatcherDeliversOwnCompletionOnce.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-017-AC004: HvWatcherIgnoresOtherSessionsRequests.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-017-AC005: HvWatcherCursorAndInboxOneReplaceCrashSafe.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-017-AC006: HvWatcherInboxesCompletionBeforeSubmitReturns.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-017-AC007: HvWatcherRedeliversUndeliveredEntryWithSequence.

### TEST-MCP-HVPIPE-018

Named tests of FR-MCP-HVPIPE-018: EveryHvMutationHasLedgerRows; AuditUnavailableEveryHvCommandRefusedNothingWritten; EvidenceReadsAuditedOrRefused; InternalEvidenceReadsAuditedOrRefused; AuditFailureDuringRunHardStop; EvidenceRemovalLeavesAuditLedgerUnchanged.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-018-AC001: EveryHvMutationHasLedgerRows.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-018-AC002: AuditUnavailableEveryHvCommandRefusedNothingWritten.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-018-AC003: EvidenceReadsAuditedOrRefused; InternalEvidenceReadsAuditedOrRefused.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-018-AC004: AuditFailureDuringRunHardStop.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-018-AC005: EvidenceRemovalLeavesAuditLedgerUnchanged.

### TEST-MCP-HVPIPE-019

Named tests of FR-MCP-HVPIPE-019: NoAutomaticEvidenceRemoval; RemoveEvidenceKeepsResultAndHashes; RemoveEvidenceActiveRequest409; RemovedEvidenceRead410WithHashes; RemovedEvidenceEveryReadSurfaceAnswersRemoved.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-019-AC001: NoAutomaticEvidenceRemoval.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-019-AC002: RemoveEvidenceKeepsResultAndHashes.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-019-AC003: RemoveEvidenceActiveRequest409.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-019-AC004: RemovedEvidenceRead410WithHashes.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-019-AC005: RemovedEvidenceEveryReadSurfaceAnswersRemoved.

### TEST-MCP-HVPIPE-020

Named tests of FR-MCP-HVPIPE-020: HvSurfacesParityGoldenContract; HvInternalUnitsHaveNoPublicSurface; HvSubmitVerbBindsTurnStableKey; HvSubmitVerbRetryableNotQueued; ReplPolicyHostileValidationClassification; HvSubmitKeyBoundedAndCoversInvocationIdentity.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-020-AC001: HvSurfacesParityGoldenContract.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-020-AC002: HvInternalUnitsHaveNoPublicSurface.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-020-AC003: HvSubmitVerbBindsTurnStableKey.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-020-AC004: HvSubmitVerbRetryableNotQueued.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-020-AC005: ReplPolicyHostileValidationClassification.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-020-AC006: HvSubmitKeyBoundedAndCoversInvocationIdentity.

### TEST-MCP-HVPIPE-021

Named tests of FR-MCP-HVPIPE-021: FinalizeGradesLinkedResponsesInSameTransaction; FinalizeModeOffResponsesNotGraded; ResponseTransitionClosesHvItemOnly; ModelGradeHasNoPublicSurface; ResponseGradeFailingFindingsKeptWithRemediation; ResponseClosedMidReviewGradeKeptNotApplied; ModelGradeInternalUnitInsideFinalization.

**Acceptance Criteria:**
- [ ] Named tests exist and prove FR-MCP-HVPIPE-021-AC001: FinalizeGradesLinkedResponsesInSameTransaction.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-021-AC002: FinalizeModeOffResponsesNotGraded.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-021-AC003: ResponseTransitionClosesHvItemOnly.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-021-AC004: ModelGradeHasNoPublicSurface.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-021-AC005: ResponseGradeFailingFindingsKeptWithRemediation.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-021-AC006: ResponseClosedMidReviewGradeKeptNotApplied.
- [ ] Named tests exist and prove FR-MCP-HVPIPE-021-AC007: ModelGradeInternalUnitInsideFinalization.


## TEST-MCP-HYGIENE

### TEST-MCP-HYGIENE-001

WorkspaceValidation_ResultContract_HasRequiredFields; WorkspaceValidation_CleanWorkspace_ZeroFindings; WorkspaceValidation_UnknownRuleCode_Diagnostic.

**Acceptance Criteria:**
- [x] Named tests exist: WorkspaceValidation_ResultContract_HasRequiredFields; WorkspaceValidation_CleanWorkspace_ZeroFindings; WorkspaceValidation_UnknownRuleCode_Diagnostic. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WorkspaceHygieneG5OverlayTests.cs; G5 TRX SHA-256 7B3EA931BEDAE3D8D69A260BA9EAB516EDF8337BCF742712E4B4036DC30B7D16)

### TEST-MCP-HYGIENE-002

Rule_FrTrTest_MissingAcceptanceCriteria_FindsRecord; Rule_TrWithNoFr_Orphan; Rule_FrMissingTrOrTest_Orphan; Rule_TestWithNoFr_Orphan; Rule_BrokenOrDuplicateMapping.

**Acceptance Criteria:**
- [x] Named tests exist: Rule_FrTrTest_MissingAcceptanceCriteria_FindsRecord; Rule_TrWithNoFr_Orphan; Rule_FrMissingTrOrTest_Orphan; Rule_TestWithNoFr_Orphan; Rule_BrokenOrDuplicateMapping. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WorkspaceHygieneG5OverlayTests.cs; G5 TRX SHA-256 7B3EA931BEDAE3D8D69A260BA9EAB516EDF8337BCF742712E4B4036DC30B7D16)

### TEST-MCP-HYGIENE-003

Rule_DoneTrue_IncompleteTasks; Rule_DoneFalse_AllTasksComplete; Rule_DoneWithoutDoneSummary; Rule_RemainingContradictsCompletion; Rule_MissingDependencyTarget; Rule_MissingReferencedRequirementId.

**Acceptance Criteria:**
- [x] Named tests exist: Rule_DoneTrue_IncompleteTasks; Rule_DoneFalse_AllTasksComplete; Rule_DoneWithoutDoneSummary; Rule_RemainingContradictsCompletion; Rule_MissingDependencyTarget; Rule_MissingReferencedRequirementId. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WorkspaceHygieneG5OverlayTests.cs; G5 TRX SHA-256 7B3EA931BEDAE3D8D69A260BA9EAB516EDF8337BCF742712E4B4036DC30B7D16)

### TEST-MCP-HYGIENE-004

Rule_InProgressTurn_OlderThan48h_UtcClock; Rule_TriageNonTerminal_UsesLiveDomainEnum; Rule_StaleThresholdOverride_BoundedAuthenticatedRecorded; Validation_AuthRequired; Validation_CancellationHonored; Validation_LargeWorkspace_Paginates.

**Acceptance Criteria:**
- [x] Named tests exist: Rule_InProgressTurn_OlderThan48h_UtcClock; Rule_TriageNonTerminal_UsesLiveDomainEnum; Rule_StaleThresholdOverride_BoundedAuthenticatedRecorded; Validation_AuthRequired; Validation_CancellationHonored; Validation_LargeWorkspace_Paginates. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WorkspaceHygieneG5OverlayTests.cs; G5 TRX SHA-256 7B3EA931BEDAE3D8D69A260BA9EAB516EDF8337BCF742712E4B4036DC30B7D16)

### TEST-MCP-HYGIENE-005

Parity_RestDirectorReplPlugin_SameRuleCodesAndCounts; Director_Exit1_WhenErrorSeverityPresent; Director_Exit0_WhenWarningOnly; Validation_NeverAutoRepairs.

**Acceptance Criteria:**
- [x] Named tests exist: Parity_RestDirectorReplPlugin_SameRuleCodesAndCounts; Director_Exit1_WhenErrorSeverityPresent; Director_Exit0_WhenWarningOnly; Validation_NeverAutoRepairs. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WorkspaceHygieneG5OverlayTests.cs; G5 TRX SHA-256 7B3EA931BEDAE3D8D69A260BA9EAB516EDF8337BCF742712E4B4036DC30B7D16)


## TEST-MCP-LLMSTRATEGY

### TEST-MCP-LLMSTRATEGY-001

Focused xUnit tests under tests/McpServer.Support.Mcp.Tests call shipped factory/strategy types. They assert two roles resolve two strategies, a stub strategy sees the same turn-context object, HTTP flattening serializes context into chat messages, and no new third-party agent SDK is required. Tests do not start the Windows service.

**Acceptance Criteria:**
- [x] Two roles resolve two different provider strategies in one process via the shipped factory. (evidence: BrainSlotLlmStrategyTests.CreateStrategy_TwoRoles_ResolvesTwoDifferentStrategyTypes)
- [x] Shared turn-context object identity is asserted (ReferenceEquals) on a stub strategy. (evidence: QuadBrainLiveOrchestrationTests ExecuteFullOrchestrationAsync_WithRealServicesAndFakeBrains_CommitsArbiterDecision)
- [x] HTTP-strategy flatten includes original input and turn identifiers in chat messages; tests do not mock the types under test for flattening. (evidence: BrainSlotLlmStrategyTests BuildOpenAiCompatibleRequestJson_WhenTurnContextSupplied_IncludesOriginalInputAndTurnIds)
- [x] Tests do not start the McpServer Windows service and do not require a new third-party agent SDK. (evidence: BrainSlotLlmStrategyTests.Factory_CreateStrategy_ExistsWithoutNewAgentSdk; in-memory/NSubstitute tests)


## TEST-MCP-MARKER

### TEST-MCP-MARKER-004

Validates FR-MCP-MARKER-004 and TR-MCP-MARKER-004. Unit: RemoveMarker on a temp workspace containing a marker file with sentinel content deletes the marker and leaves zero files matching AGENTS-README-FIRST.yaml.deleted-*, replacing RemoveMarker_ArchivesMarkerFileInsteadOfDeletingIt which asserted exactly the opposite. Unit: RemoveMarker on a workspace that also contains legacy .mcp-server.yaml and .mcp-server.json markers deletes all three and leaves no tombstone for any of them. Unit: RemoveMarker on a workspace with no marker present completes without throwing and creates no files.



## TEST-MCP-MEMORY

### TEST-MCP-MEMORY-001

Storage isolation tests SHALL prove Global memories and Workspace memories in two workspaces list as Global plus current workspace only, and that update/remove by ID cannot mutate another workspace-local memory.


### TEST-MCP-MEMORY-002

CRUD behavior tests SHALL prove add, list, update, remove, soft-delete omission, scope preservation, scope changes, invalid ID, invalid text, invalid category, and invalid scope failures.


### TEST-MCP-MEMORY-003

ID generation tests SHALL prove MEMORY-{CATEGORY}-{NNN} IDs are globally unique across Global and Workspace scopes, category counters are independent, and manually supplied duplicate active IDs are rejected.


### TEST-MCP-MEMORY-004

REST/client contract tests SHALL prove MemoryController and MemoryClient route, serialize, and deserialize memory scope, text, ID, and version correctly, and that McpServerClient.Memory propagates workspace and auth settings.


### TEST-MCP-MEMORY-005

REPL contract tests SHALL prove workflow.memory.add, workflow.memory.list, workflow.memory.update, and workflow.memory.remove dispatch through typed REPL workflow code, support scope values where applicable, and return standard result/error envelopes.


### TEST-MCP-MEMORY-006

Marker-template contract tests SHALL prove default-marker-prompt contains the MCP Memories section, exact REQUIRED MEMORIES header, memory tool names, ID format, scope guidance, no-secrets guidance, agent-local import safeguards, updatedBy attribution, and session-log action guidance.

**Acceptance Criteria:**
- [x] Contract tests fail if the marker prompt omits the MCP Memories section, REQUIRED MEMORIES header, memory tool names, ID format, scope guidance, or no-secrets guidance. (evidence: MemoryContractArtifactTests.GeneratedMarkerPrompt_IncludesMemoryInstructions.)
- [x] Contract tests fail if memory context documentation omits agent-local import safeguards, updatedBy attribution, or session-log action guidance. (evidence: MemoryContractArtifactTests.MemoryContextDocumentation_IncludesImportAndAttributionRules.)

### TEST-MCP-MEMORY-007

YAML schema and stdio contract tests SHALL prove valid workflow.memory.* envelopes pass; add without text fails; add/update with invalid scope fails; update/remove without ID fails; invalid MEMORY ID fails; unknown memory methods fail; and docs/stdio-tool-contract.json includes all memory tools.


### TEST-MCP-MEMORY-008

Scope ordering tests SHALL prove list surfaces and required-memory injection return Global memories first sorted by ID and Workspace memories second sorted by ID, excluding workspace rows from other workspaces.


### TEST-MCP-MEMORY-009

Agent plugin validation SHALL prove each supported plugin exposes memory tools and either injects REQUIRED MEMORIES with Global-first ordering at supported request boundaries or documents the host limitation with an explicit memory-list fallback.



## TEST-MCP-MEMORY-FED

### TEST-MCP-MEMORY-FED-001

Test scoped memory/version round trip, local offline CRUD, explicit-commit boundary, delete/update review and global-memory exclusion; retain legacy mode tests under explicit configuration.

**Acceptance Criteria:**
- [ ] Given different same-base edits to M1.text, when sync merges, then needs_review returns base/local/incoming values and retains the valid local head.


## TEST-MCP-NUKE

### TEST-MCP-NUKE-019

Verify the exact approved TR-MCP-NUKE-019 criteria. Prove both the Windows SQL prerequisite case matrix and the Task 008 receipt-verification matrix against independent good observations and deliberate corruption, then bind the identical case IDs, inputs and assertions to the real Windows runners under a standard token. Retain raw test and separate native B1/B9 receipts.

**Acceptance Criteria:**
- [x] Given a standard-user Windows session and an available supported provider fixture, when the applicable Nuke integration target and its test children run, then they use the configured SQL Server endpoint or an existing supported LocalDB and run without requesting elevation, installing a machine package or service, or changing machine-wide settings. (evidence: Phase 0 task TASK-FEDPH0-008, independent AGREE 99/99 on de7e5ab91d5ba85955ada9364e0809895081684b. Same actual invocation and separate test contract as the TR-MCP-NUKE-019 row for this criterion. Launcher SHA256 AC663C45098C6B1DE29AFB1ACBB567B39B4206A10EBA56B456560B886E00C84D, elevated false on build, unit, and migration, migration exit 0 with six all-pass provider TRXs, SQL fixture OK against the existing PostgreSQL install, and Build.Tests.trx 979 passed including the 32 preflight results. Sources C:\Users\kingd\.codex\receipts\McpServer\fedph0-windows-final-bde3a3f5\Invoke-Phase0WindowsCumulativeGate.StandardAccount.V2.ps1 | C:\Users\kingd\.codex\receipts\McpServer\fedph0-windows-final-bde3a3f5\20261204T095922-phase0-win-migration-de7e5ab9\verified.json | F:\GitHub\McpServer\.worktrees\fedph0-git-raw-harness-20261126T200639\TestResults\20261204T095004-phase0-win-build-de7e5ab9\groups\Build.Tests\Build.Tests.trx. Reviewer GrokCode-20261212T112306Z-plugin-session / req-20261212T121511Z-prompt-4d59. Acceptance receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account-accept.json (SHA256 0E44CF9855F785672207C1ED5681903AEE21BBCA6057D6F84DE5E6EDF0D01967). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.response.jsonl.)
- [x] Given no usable supported LocalDB for the default path or an invalid or unavailable explicit MCP_TEST_SQLSERVER_CONNECTION, when the Windows migration integration lane starts, then it fails before discovery, identifies the prerequisite and the supported configuration path, keeps connection values private, starts no installer, and never falls back from an explicit nonblank override. (evidence: Phase 0 task TASK-FEDPH0-008, independent AGREE 99/99 on de7e5ab91d5ba85955ada9364e0809895081684b. Same production-bound failure matrix as the TR row. Binding tests passed for default-missing, default-too-old, override-invalid, and override-unavailable. Mock negative controls passed for discover-on-failure, fall-back, and disclose-connection. The live migration run remains the success path. Sources F:\GitHub\McpServer\.worktrees\fedph0-git-raw-harness-20261126T200639\TestResults\20261204T095004-phase0-win-build-de7e5ab9\groups\Build.Tests\Build.Tests.trx | de7e5ab91d5ba85955ada9364e0809895081684b:tests/Build.Tests/WindowsIntegrationSqlPreflightBindingTests.cs | de7e5ab91d5ba85955ada9364e0809895081684b:tests/Build.Tests/WindowsIntegrationSqlPreflightMockGateTests.cs. Reviewer GrokCode-20261212T112306Z-plugin-session / req-20261212T121511Z-prompt-4d59. Acceptance receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account-accept.json (SHA256 0E44CF9855F785672207C1ED5681903AEE21BBCA6057D6F84DE5E6EDF0D01967). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.response.jsonl.)
- [ ] Given separately collected Task 008 Windows SCM observations, when standard-account integration verification runs, then it uses the existing service, lifecycle, SQL, refs and cleanup assertions on the exact run, revision, host, binary and peer identities. Missing, stale, mismatched or contradictory evidence fails, with no SCM mutation or elevated test process. The observed native B1/B9 outcomes remain required. (evidence: WAIVED BY OPERATOR under QBrain audit 120654. Fresh Windows WinSW/SCM observations and the 44 dependent checks are waived. Existing historical B1/B9 evidence retains its recorded outcomes. Independent AGREE 99/99 for the waiver disposition. Reviewer GrokCode-20261212T112306Z-plugin-session / req-20261212T121511Z-prompt-4d59. Acceptance receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account-accept.json (SHA256 0E44CF9855F785672207C1ED5681903AEE21BBCA6057D6F84DE5E6EDF0D01967). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.response.jsonl.)


## TEST-MCP-PATHNORM

### TEST-MCP-PATHNORM-001

Per BDP v4 (MockData fixture green before production code, then Real fixture). Storage-key equivalence: C:\Users\example, C:/Users/example, c:/users/EXAMPLE -> one key windows:C:/USERS/EXAMPLE; \\srv\share\x and //srv/share/x -> one key keeping leading //; \\?\C:\x -> C:/x. Remote-path detection treats //srv/share as remote. ToNativePath returns backslash paths on Windows. Rekey: value mapping f(x) touches only Windows-shaped values and is idempotent; planner builds the mapping and statement plan from a scripted snapshot; executors per provider (SQLite in-memory; SQL Server and PostgreSQL provider fixtures) rewrite all workspace columns and recompute hashed values with FK validation; report counts unchanged per table and per workspace; startup guard rejects an unconverted store; rehearsal on a restored copy of the Windows lab host's store recorded as receipts. GlobalWorkspaceId for (EXAMPLE-HOST, C:/Repos/Example) is stable across both input separators.

**Acceptance Criteria:**
- [ ] The native-boundary (ToNativePath) behavior for a non-Windows host is proven against a simulated host, on Windows as well, without a host-conditional skip; the Windows-host cases keep running on a Windows host.


## TEST-MCP-PLUGIN

### TEST-MCP-PLUGIN-011

Validates TR-MCP-PLUGIN-011. mcpserver-claude-code-plugin/tests/StopGateHardening.Tests.ps1: 'does not block a completed code-edit turn whose only audit signal is commits' seeds current-turn.yaml (status=completed, codeEdits=1, all audit counters 0 except auditCommits=2) and asserts the stop-gate output does not contain a block/'audit is incomplete'; 'no-ops instead of blocking for a task-notification phantom turn' seeds status=in_progress, queryTitle=<task-notification>, zero work, and asserts no block and no completeTurn in the repl log. Red before the fix (audit-incomplete block; completeTurn-did-not-mark-completed block), green after. Pester harness uses MCP_CACHE_DIR_OVERRIDE + MCP_PLUGIN_REPL_LOG/RESPONSE mocks.


### TEST-MCP-PLUGIN-012

Validates TR-MCP-PLUGIN-012. mcpserver-claude-code-plugin/tests/CurrentTurnSessionRebind.Tests.ps1 dot-sources ..\lib\repl-invoke.ps1, seeds session-state.yaml (sessionId B) and current-turn.yaml (sessionId A, in_progress), calls Assert-ReplCurrentTurnFresh, and asserts it returns true and current-turn.yaml sessionId is now B. Red before the fix (stale-sessionId reject returned false), green after replacing the two sessionId hard-rejects with an active-session re-bind. ReplFailsafe.Tests.ps1 remain green (AC2).


### TEST-MCP-PLUGIN-013

HookTurnDedupe.Tests.ps1: the UserPromptSubmit hook reuses the open turn on a duplicate prompt (returns turn-already-open, does not call beginTurn) and opens a new turn for a differing prompt. Hermetic via a self-contained marker plus the forced host identity. Validates TR-MCP-PLUGIN-013 / BUG-TRIAGE-077.



## TEST-MCP-PLUGIN-HEADER

### TEST-MCP-PLUGIN-HEADER-002

Validates TR-MCP-PLUGIN-HEADER-001. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1 'TEST-MCP-PLUGIN-HEADER-002 emits the cache transcript path only when that file exists': with the cache session.jsonl actually created, the resolver reports it; the companion assertion in 'TEST-MCP-PLUGIN-PSONLY-001 resolves default agent runtime header fields' proves it is empty when the file was never created. Scope: layer-1+.


### TEST-MCP-PLUGIN-HEADER-003

Validates TR-MCP-PLUGIN-HEADER-001. PluginPowerShellRuntime.Tests.ps1 'TEST-MCP-PLUGIN-HEADER-003 prefers the verified provider session id and transcript from the host payload': ProviderSessionId and an existing TranscriptPath supplied from the host hook payload win over the MCP session id and cache path. Scope: layer-1+.


### TEST-MCP-PLUGIN-HEADER-004

Validates TR-MCP-PLUGIN-HEADER-001. PluginPowerShellRuntime.Tests.ps1 'TEST-MCP-PLUGIN-HEADER-004 never reports the plugin version as the agent executable version': with MCP_PLUGIN_VERSION set to 1.82.0 and executable discovery impossible, agentExecutableVersion is 'unknown' and never 1.82.0. Red before the fallback removal, green after. Scope: layer-1+.


### TEST-MCP-PLUGIN-HEADER-005

Validates TR-MCP-PLUGIN-HEADER-001. PluginPowerShellRuntime.Tests.ps1 'TEST-MCP-PLUGIN-HEADER-005 never re-submits a stale fabricated transcript path or echoed session id from cache': seeds session-state.yaml with a non-existent transcript path and an agentSessionId equal to the MCP session id, then asserts the SubmitAsync payload contains neither. Red before the submit-layer guard in Invoke-ReplPersistTurn, green after. Scope: layer-1+.



## TEST-MCP-PLUGIN-TRIAGE

### TEST-MCP-PLUGIN-TRIAGE-001

Every plugin skill bundle documents when and how to submit triage reports and the async expectation.

**Acceptance Criteria:**
- [ ] Skill tests or repository checks verify every plugin bundle includes triage guidance.


## TEST-MCP-PLUGINCORE

### TEST-MCP-PLUGINCORE-001

bats: sync writes manifest+sha256; guard OK after sync; fails on edit; fails on deletion; manifest required; re-sync repairs.


### TEST-MCP-PLUGINCORE-002

core-guard job fails on a seeded undeclared lib file and passes when declared in PLUGIN-RESIDUAL.txt.


### TEST-MCP-PLUGINCORE-003

bats: daemon roundtrip with --- terminator; one child serves N sends; auto-restart after kill; concurrent sends; persistent wrapper threads JSON params and honors fallback.


### TEST-MCP-PLUGINCORE-004

Automated PowerShell runtime and plugin parity tests SHALL cover dictionary-backed multi-item dialog parsing, persistence delegation, empty-payload failure, propagation, and checksum integrity with zero failures and zero skips.

**Acceptance Criteria:**
- [x] A red test reproduces the documented appendDialog silent no-op with ConvertFrom-Yaml dictionary output. (evidence: plugins/core tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Tests prove multi-item delegation and fail-closed empty payload behavior. (evidence: plugins/core tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Canonical and propagated plugin suites complete with zero failures and zero skips. (evidence: plugins/core tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-MCP-PLUGINCORE-005

Validates TR-MCP-PLUGINCORE-005. Doc-presence + parse check (receipt captured 2026-07-16): ConvertFrom-Yaml parses both templates/prompt-templates.yaml and src/McpServer.Support.Mcp/graphrag-global/input/canonical/templates/prompt-templates.yaml; both contain the strings 'same volume as the target' and 'cross-volume move' in the PowerShell.Mcp Command Routing block; the added guidance text contains no em-dashes/en-dashes (pre-existing dashes elsewhere in the template are out of scope).

**Acceptance Criteria:**
- [x] ConvertFrom-Yaml parses both templates/prompt-templates.yaml and the graphrag canonical prompt-templates.yaml. (evidence: plugins/core tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Both contain the strings same volume as the target and cross-volume move in the PowerShell.Mcp Command Routing block. (evidence: plugins/core tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] The added guidance text contains no em-dashes or en-dashes. (evidence: plugins/core tests; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)


## TEST-MCP-PLUGININT

### TEST-MCP-PLUGININT-001

A shared deterministic Theory and companion AiTheory matrix must exercise the real Session Log workflow for all supported agent plugins.

**Acceptance Criteria:**
- [x] Exactly eight scenario rows cover Codex, Claude Code, Claude Cowork, Copilot, Grok, Cline, Cline v2, and OpenCode. (evidence: tests/McpServer.PluginIntegration.Tests; overlay G2 Codex extra-high AGREE)
- [x] Every deterministic row proves bootstrap, begin, append action/dialog, complete, durable query, and workspace cache isolation. (evidence: tests/McpServer.PluginIntegration.Tests; overlay G2 Codex extra-high AGREE)
- [x] Every AiTheory row receives the persisted receipt/artifact and returns a strict semantic completeness result that is asserted by the test. (evidence: tests/McpServer.PluginIntegration.Tests; overlay G2 Codex extra-high AGREE)
- [x] A legacy PLUGIN_ROOT_OVERRIDE value is injected and proven unable to alter the expected cache path. (evidence: tests/McpServer.PluginIntegration.Tests; overlay G2 Codex extra-high AGREE)
- [x] The focused target and each plugin native suite complete with zero failures and zero skips. (evidence: tests/McpServer.PluginIntegration.Tests; overlay G2 Codex extra-high AGREE)
- [x] Retain P1-P20 names from the incorporated catalog. Eight production-entrypoint rows and eight real aiUnit rows are discovered. Failed and skipped counts are zero. Direct-client-only or prewritten-success fixtures fail the gate. (evidence: tests/McpServer.PluginIntegration.Tests; overlay G2 Codex extra-high AGREE)
- [ ] All eight production-entrypoint rows execute a dense existing-session update and an induced retryable persistence failure followed by recovery, assert the same normalized outcome fields, and independently prove either exact durable readback or retained then drained recovery work with zero failures and zero skips.


## TEST-MCP-PRODUCT

### TEST-MCP-PRODUCT-001

Unit tests for ProductEntity/membership CQRS handlers: isolation, PROD-* key accept (PROD-MCPSERVER) and reject (mcpserver, empty, missing prefix), unique key, soft-delete, owner add/remove, self-leave, unknown workspace rejected. Files: ProductEntityTests, CreateProductCommandHandlerTests, AddProductMemberCommandHandlerTests.


### TEST-MCP-PRODUCT-002

Unit tests for product effective-requirements share: union, productScope=local, id collision two origins, origin layer miss excludes, leave drops sibling, outsider cannot share. File: GetProductEffectiveRequirementsQueryHandlerTests.


### TEST-MCP-PRODUCT-003

Controller/API unit tests: 400 invalid key, 409 duplicate, 403 non-owner, 404 outsider get. File: ProductsControllerTests.


### TEST-MCP-PRODUCT-004

Client and MCP/REPL contract tests prove adapters dispatch CQRS only. File: ProductClientTests plus MCP/REPL allow-list tests.


### TEST-MCP-PRODUCT-005

Migration apply on empty and production-shaped DBs for SQLite, PostgreSQL, and SQL Server harnesses. Must not re-add unrelated SessionLogs agent-header columns. File: ProductMigrationApplyTests.


### TEST-MCP-PRODUCT-006

Context pack/search: member includes sibling FR body with origin; does not include sibling .cs chunks; source type product-requirements filters to those chunks. File: ProductRequirementContextTests.



## TEST-MCP-QBAGENT

### TEST-MCP-QBAGENT-001

Marker present - QBAgent binds baseUrl/apiKey from the marker and reaches QuadBrain; only the QuadBrain route is exposed. Marker absent - QBAgent exits gracefully (defined exit, no endpoint contact, no unhandled exception).

**Acceptance Criteria:**
- [x] With a valid marker, QBAgent binds baseUrl/apiKey and applies the QBAgent profile. (evidence: QBAgentBootstrapperTests valid-marker cases.)
- [x] With no marker, QBAgent exits gracefully (exit 0) contacting no endpoint. (evidence: QBAgentBootstrapperTests no-marker case + QBAgentRunLoopTests.)
- [x] The chat client targets the QuadBrain /v1 endpoint derived from the marker base URL. (evidence: QBAgentChatClientFactoryTests BuildEndpoint/Create.)


## TEST-MCP-QBAGENTINT

### TEST-MCP-QBAGENTINT-001

Integration tests for QBAgent sending a request to QuadBrain, receiving a response with or without tool actions, and executing the returned external tool calls via the Microsoft Agent Framework loop.

**Acceptance Criteria:**
- [x] QBAgent sends a prompt and receives a plain assistant response when no tool action is returned. (evidence: QBAgentSendingIntegrationTests.QBAgent_NoToolAction_ReturnsPlainResponse - real Agent Framework loop over OpenAI wire, 1 orchestration round, plain text returned.)
- [x] When QuadBrain returns an external tool call, the Agent Framework loop executes the corresponding tool and continues the turn. (evidence: QBAgentSendingIntegrationTests.QBAgent_ExternalToolCall_AgentExecutesAndContinues - external apply_patch executed by FunctionInvokingChatClient, 2 rounds, final answer returned.)
- [x] Internal tools are not executed by the agent (they were executed server-side); only external tool calls reach the agent. (evidence: QBAgentSendingIntegrationTests.QBAgent_InternalTool_ExecutedServerSide_NeverReachesAgent - mcp_todo_update ran in the internal executor and was stripped; agent invoked no tool, single round.)


## TEST-MCP-QBEXEC

### TEST-MCP-QBEXEC-001

Classifier marks mcp_ tools internal. Interceptor executes every catalog mcp_* tool server-side and strips it. Only non-mcp_ calls remain as OpenAI tool_calls. Failed/unhandled internals are notes. All-internal success is finish_reason stop with result content. Tests use mocks or WebApplicationFactory and do not depend on the Windows service.

**Acceptance Criteria:**
- [x] Tools are classified internal (mcp_ prefix) vs external. (evidence: tests/McpServer.Support.Mcp.Tests/Services/QuadBrainToolInterceptionTests.cs Classifier_IdentifiesInternalTools)
- [x] Internal tools execute server-side and are stripped; only non-mcp_ calls are emitted. (evidence: tests/McpServer.Support.Mcp.Tests/Services/QuadBrainToolInterceptionTests.cs Interceptor_CatalogName_IsNotEmittedToAgent)
- [x] Internal-tool failures surface as a note, never as a tool command. (evidence: tests/McpServer.Support.Mcp.Tests/Services/QuadBrainOpenAiChatServiceTests.cs CompleteAsync_InternalToolFailure_BecomesNoteNotToolCall)
- [x] A theory or explicit list covering every mcp_* name from McpHostedAgentToolAdapter and QBAgentDefinition asserts RemainingToolCalls does not contain that name. (evidence: tests/McpServer.Support.Mcp.Tests/Services/QuadBrainToolInterceptionTests.cs Interceptor_CatalogName_IsNotEmittedToAgent)
- [x] These tests do not require the McpServer Windows service. (evidence: unit tests with NSubstitute mocks)

### TEST-MCP-QBEXEC-002

Unit tests assert every catalog mcp_* name is handled by QuadBrainInternalToolExecutor through in-process application/CQRS or transaction-gated services (ITodoService, IRepoFileService, session-log, requirements, GraphRAG, desktop, PowerShell, client invoke, mutating git). Unknown catalog-absent mcp_ names return Unhandled. Tests mock those services. Tests do not HTTP-call MCP endpoints and do not depend on the Windows service. OpenAI surface: mcp_todo_query success returns finish_reason stop with the query result in assistant content.

**Acceptance Criteria:**
- [x] Mutating todo/requirements/repo routes go through the transaction-gated services; a catalog-absent mcp_ name returns Unhandled. (evidence: tests/McpServer.Support.Mcp.Tests/Services/QuadBrainInternalToolExecutorTests.cs)
- [x] A theory or explicit case exists for every mcp_* name from McpHostedAgentToolAdapter and QBAgentDefinition; each handled name verifies the matching mock service was invoked. (evidence: tests/McpServer.Support.Mcp.Tests/Services/QuadBrainInternalToolExecutorTests.cs Execute_CatalogName_IsHandled)
- [x] mcp_todo_query (and other reads) go through ITodoService/IRepoFileService/etc, not HttpClient. (evidence: tests/McpServer.Support.Mcp.Tests/Services/QuadBrainInternalToolExecutorTests.cs Execute_McpTodoQuery_RoutesThroughTodoService; Executor_DoesNotDependOnHttpClient)
- [x] All-internal success (for example mcp_todo_query) returns finish_reason stop and assistant content containing the service result, with tool_calls null. (evidence: tests/McpServer.Support.Mcp.Tests/Services/QuadBrainOpenAiChatServiceTests.cs CompleteAsync_CatalogName_StopsWithoutEmittingToolCall)
- [x] These tests do not start, query, or depend on the McpServer Windows service. (evidence: unit tests with NSubstitute mocks)

### TEST-MCP-QBEXEC-003

Unit tests asserting each brain invocation's full prompt+output is written to the session log under TurnId, AoT reconciliation is logged, and internal-tool executed/failed outcomes are recorded with secrets redacted.

**Acceptance Criteria:**
- [ ] Each brain invocation full prompt+output logged under TurnId; AoT logged; executed/failed outcomes recorded; secrets redacted.


## TEST-MCP-QBINT

### TEST-MCP-QBINT-001

Integration tests over POST /v1/chat/completions through the real ASP.NET pipeline with orchestration and the internal-tool executor replaced by deterministic doubles.

**Acceptance Criteria:**
- [x] A request without a workspace token returns 401.
- [x] An authorized request returns the Arbiter decision as the assistant message.
- [x] An external tool elected by QuadBrain is returned to the agent as a tool call.
- [x] An MCP-internal tool executed server-side is stripped from the response.
- [x] An internal tool failure is surfaced as a note rather than a tool call.


## TEST-MCP-QBLIVE

### TEST-MCP-QBLIVE-001

Service-composition coverage of the real four-role Quad-Brain loop (QuadBrainOrchestrationService + BrainSlotInvocationService + BrainSlotRegistryService + in-memory key server), faking only IBrainSlotChatClientFactory and the committing transaction coordinator.

**Acceptance Criteria:**
- [x] All four roles are invoked in order (Left, Right, Curiosity, Arbiter) and the committed Arbiter decision is returned.
- [x] A tool_calls Arbiter output is returned verbatim as the orchestration output.
- [x] With only three roles seeded the loop rejects QuadNotReady without calling any brain.
- [x] With execution disabled no brain is called and the loop rejects ExecutionDisabled.


## TEST-MCP-QBLIVEINT

### TEST-MCP-QBLIVEINT-001

Integration coverage that drives the real orchestration through POST /v1/chat/completions over four seeded slots, faking only the per-brain LLM call and the transaction coordinator.

**Acceptance Criteria:**
- [x] A plain Arbiter decision is returned as the assistant message (finish_reason stop) with all four roles invoked.
- [x] A tool_calls Arbiter output surfaces as an OpenAI assistant tool call (finish_reason tool_calls).
- [x] With no slots seeded the endpoint returns an empty decision (loop rejects QuadNotReady).


## TEST-MCP-QBOLLAMA

### TEST-MCP-QBOLLAMA-001

QuadBrainOllamaEndpointIntegrationTests exercise the OpenAI-compatible QuadBrain endpoint against a real local Ollama server that OllamaServerFixture adopts or starts (FR-MCP-QBOLLAMA-002), proving FR-MCP-QBOPENAI-001 runs the normal Creativity, Logic and Arbiter workflow without faking the LLM calls, on Windows and on Linux once InstallOllama has provisioned Ollama (TR-MCP-NUKE-016).

**Acceptance Criteria:**
- [ ] ChatCompletions_LocalOllamaDefaultModel_TriggersNormalBrainSlots (prompts "Hello" and "Create Hello World in C++"): with the local Ollama default model assigned to all four slots, each prompt triggers the normal Creativity, Logic and Arbiter workflow through POST /v1/chat/completions and returns non-empty content; every brain call uses that model at the Ollama endpoint, and the session log captures the brain outputs on the turn.
- [ ] QBAgentRunLoop_LocalOllamaDefaultModel_DisplaysQuadBrainResponse (prompt "Hello"): QBAgent displays the QuadBrain response it received, never a placeholder; its transcript names the model QuadBrain and the QBrainAi endpoint and never the Ollama model id or endpoint.
- [ ] ChatCompletions_OpenAiCompatibleFieldVariants_AreLoggedToSessionTurn: content, reasoning and reasoning_content outputs are persisted to the turn's processing dialog.
- [ ] The class runs against a real local Ollama: OllamaServerFixture adopts a server already answering or starts one from a discovered executable and stops only what it started (FR-MCP-QBOLLAMA-002); on LAB-OMARCHY the executable is the one InstallOllama provisions (TR-MCP-NUKE-016; PLAN-SESSIONTRIAGEFIX-001 B13, triage-report-680916ed).

### TEST-MCP-QBOLLAMA-002

Validates FR-MCP-QBOLLAMA-002 and TR-MCP-QBOLLAMA-002 through fake-driven unit tests of OllamaServerController that run in the default gate without a real Ollama binary. Cases: (1) a probe that succeeds immediately reports WasAlreadyRunning true and StartedByController false and never invokes the launcher; (2) StopAsync after that case does not terminate the pre-existing server; (3) a probe that fails then succeeds invokes the launcher exactly once, reports StartedByController true, and polls until reachable; (4) a resolver returning no executable throws an InvalidOperationException whose message names the InstallOllama target and never invokes the launcher; (5) a probe that never succeeds throws after the configured timeout and terminates the process the controller started, leaving no orphan; (6) StopAsync is idempotent and terminates a controller-started process exactly once across repeated calls.



## TEST-MCP-QBOPENAI

### TEST-MCP-QBOPENAI-001

An inbound OpenAI ChatCompletion request maps to QuadBrain orchestration and returns an OpenAI-shaped response with the Arbiter output as the assistant message; later slices assert tool definitions flow through and assistant tool_calls are emitted, and that QBAgent executes them via the Agent Framework loop.

**Acceptance Criteria:**
- [x] An OpenAI ChatCompletion request maps to QuadBrain orchestration and returns the Arbiter output as the assistant message. (evidence: QuadBrainOpenAiChatServiceTests + QuadBrainOpenAiEndpointIntegrationTests.ChatCompletions_Authorized_ReturnsArbiterContent.)
- [x] Tool definitions flow through and assistant tool_calls are emitted for external tools. (evidence: QuadBrainOpenAiChatServiceTests tool-call parsing + endpoint test ChatCompletions_ExternalTool_ReturnedAsToolCall.)
- [x] Bearer / X-Api-Key auth is enforced (401 on missing/invalid token). (evidence: QuadBrainOpenAiAuthTests + endpoint test ChatCompletions_NoToken_Returns401.)


## TEST-MCP-QBPROGRESS

### TEST-MCP-QBPROGRESS-001

Unit tests prove (1) full orchestration reports started then completed for Creativity, Logic, and ArbiterOfTruth with role output on completed, and Creativity/Logic started events occur before Arbiter started; (2) stream=true SSE contains quadbrain.role events for those reports before the final assistant chunk; (3) QBAgent SSE client prints Creativity started and Creativity completed with output from a canned SSE body without waiting for [DONE] to print the first role line. Tests use mocks or in-memory HTTP, not the Windows service.



## TEST-MCP-QBRAIN

### TEST-MCP-QBRAIN-001

Locked tokens. Namespaces and assemblies use QBrainAi. Package ids use the QBrainAI prefix. QBAgent and qbagent stay.

**Acceptance Criteria:**
- [ ] No C# namespace declaration uses QBrainAI or QBrain.AI.
- [ ] QBrainAi.QBAgent is present and qbagent remains the QBAgent tool command.

### TEST-MCP-QBRAIN-002

Solution, project folders, and RootNamespace use QBrainAi. NukeBuild.Tests and _build stay.

**Acceptance Criteria:**
- [ ] QBrainAi.sln exists and McpServer.sln does not.
- [ ] tests/Build.Tests keeps RootNamespace NukeBuild.Tests.
- [ ] build/_build.csproj is still _build.

### TEST-MCP-QBRAIN-003

New package ids and 1.x SharpNinja.McpServer.* facades. qbrain-ai-repl is canonical and mcpserver-repl remains on the facade. NuGet push of QBrainAI.* stays gated.

**Acceptance Criteria:**
- [ ] The seven published projects use QBrainAI package ids.
- [ ] Seven facade projects keep the old SharpNinja.McpServer package ids.
- [ ] The workflow skips pushing QBrainAI packages unless the Phase 4 gate is set.

### TEST-MCP-QBRAIN-004

Phase 1 does not rename the GitHub repository. RepositoryUrl still points at the live repo.

**Acceptance Criteria:**
- [ ] Packed project RepositoryUrl values still contain SharpNinja/McpServer or sharpninja/McpServer.

### TEST-MCP-QBRAIN-005

/qbrainai and /mcpserver both declared for a representative controller. /mcp-transport unchanged. QBrainAi config wins over Mcp. QBRAINAI_* env wins over MCP_*. MCP_UNTRUSTED stays.

**Acceptance Criteria:**
- [ ] Todo route templates include qbrainai/todo and mcpserver/todo.
- [ ] MapMcp still uses /mcp-transport.
- [ ] GetEffectiveMcpValue prefers QBrainAi and falls back to Mcp.
- [ ] GetRequestedInstanceName prefers QBRAINAI_INSTANCE and falls back to MCP_INSTANCE.

### TEST-MCP-QBRAIN-006

Docker names use qbrain-ai. Service script defaults use QBrainAi, QBrain.AI, and C:\ProgramData\QBrainAi. Octopus deploy stays off. McpServer_Omarchy and PAYTON-LEGION2 remain.

**Acceptance Criteria:**
- [ ] docker-compose.mcp.yml uses image qbrain-ai:latest.
- [ ] Manage-McpService.ps1 defaults match the new service name, display name, and install path.
- [ ] azure-pipelines.yml does not deploy unless AllowLegionDeploy is true.

### TEST-MCP-QBRAIN-007

Inventory TSV classifies every hit. Persisted names mcp.db, .mcpServer, and McpDbContext remain. No new EF table-rename migration is added for the rebrand.

**Acceptance Criteria:**
- [ ] docs/receipts/qbrain-ai-rebrand-phase1-inventory.tsv has a class and a closed action on every row.
- [ ] Source still contains mcp.db, .mcpServer, and class McpDbContext.

### TEST-MCP-QBRAIN-008

Requirements ids are stored before the rename, and Phase 1 is not claimed done without the astra hostile-validation receipt.

**Acceptance Criteria:**
- [ ] The five FR and eight TR headings exist in the requirements documents.
- [ ] No docs/receipts/hv file in this change records OverallVerdict AGREE for Phase 1.


## TEST-MCP-QBSEED

### TEST-MCP-QBSEED-001

Unit coverage for BrainSlotStartupSeeder over a real in-memory McpDbContext, real BrainSlotRegistryService, and the in-memory key server (only the credential resolver stubbed).

**Acceptance Criteria:**
- [x] With execution enabled and four roles configured, StartAsync makes the quad ready (all roles enabled).
- [x] Running the seeder twice is idempotent (exactly four enabled slots, no exception).
- [x] With execution disabled, or with no slots configured, nothing is provisioned.
- [x] One invalid slot is skipped without throwing and the remaining valid slots are still provisioned.


## TEST-MCP-QBSKILLS

### TEST-MCP-QBSKILLS-001

Unit tests asserting the parser requires name+description, rejects missing name, and reads optional allowed-tools.

**Acceptance Criteria:**
- [ ] Requires name+description; rejects missing name; reads optional allowed-tools.

### TEST-MCP-QBSKILLS-002

Unit tests asserting discovery returns name+description only, load returns the full body, and discovery includes vendored + workspace skills.

**Acceptance Criteria:**
- [ ] Discovery returns name+description only; load returns full body; both roots included.

### TEST-MCP-QBSKILLS-003

Unit tests asserting list_skills and load_skill are exposed as external tools and return the discovery list and named body respectively.

**Acceptance Criteria:**
- [ ] list_skills returns discovery; load_skill returns the named skill body.


## TEST-MCP-QBTOOLS

### TEST-MCP-QBTOOLS-001

Unit tests asserting read_file/write_file/edit_file/list_files are registered as non-mcp_ external tools and delegate to the MCP client Repo surface (no direct filesystem access).

**Acceptance Criteria:**
- [ ] The four file tools are present, non-mcp_-prefixed, and delegate to the MCP client.
- [ ] A path-traversal request is rejected server-side.

### TEST-MCP-QBTOOLS-002

Unit tests (mock IProcessRunner) asserting git status builds expected args and parses output, push targets origin only, and an unknown subcommand is rejected.

**Acceptance Criteria:**
- [ ] status/diff/log build expected args and parse results.
- [ ] push args never include a non-origin remote; unknown subcommand rejected.

### TEST-MCP-QBTOOLS-003

Unit test (mock ResolveExecutable) asserting run_bash returns available=false when bash.exe is missing and runs the command when present.

**Acceptance Criteria:**
- [ ] bash absent yields available=false without throwing; bash present returns stdout/stderr/exit.

### TEST-MCP-QBTOOLS-004

Unit tests for EditAsync: replace-unique, ambiguous-fails, replace-all, missing-old-fails, traversal-rejected, nonexistent-fails, audit+updated-event.

**Acceptance Criteria:**
- [ ] Unique replace succeeds; missing/ambiguous fail per rules; traversal and nonexistent rejected; audit + change event emitted.

### TEST-MCP-QBTOOLS-005

Unit tests asserting gated EditAsync commits+audits, rolls back to original on transaction reject, and fails under a degraded coordinator.

**Acceptance Criteria:**
- [ ] Commit applies + audits; reject restores original; degraded coordinator fails.

### TEST-MCP-QBTOOLS-006

Unit tests asserting McpHostedAgentToolAdapter exposes mcp_repo_edit, mcp_bash, and mcp_git, and that mutating variants route through the transaction-gated core.

**Acceptance Criteria:**
- [ ] mcp_repo_edit/mcp_bash/mcp_git present; mutating ones transaction-gated.

### TEST-MCP-QBTOOLS-007

Unit tests asserting run_powershell executes a command in a hosted runspace and returns captured output/error streams.

**Acceptance Criteria:**
- [ ] run_powershell runs a command and returns output and error streams from the hosted runspace.


## TEST-MCP-QBTOOLSINT

### TEST-MCP-QBTOOLSINT-001

Integration tests (CustomWebApplicationFactory + in-memory transport) where the agent loads a skill then calls edit_file (applied through server RepoFileService) and git status; plus internal mcp_repo_edit executed server-side never reaching the agent.

**Acceptance Criteria:**
- [ ] Agent loads a skill body then calls edit_file and the edit lands through the server.
- [ ] git status runs externally and returns; mcp_repo_edit executes server-side and is stripped.


## TEST-MCP-QUAD-SESSION

### TEST-MCP-QUAD-SESSION-001

Per-session QuadBrain instance attachment over global brains with session metadata propagation.

**Acceptance Criteria:**
- [x] CompleteAsync with a sessionId/turnId attaches them to the orchestration request metadata and TurnId.
- [x] Without a session id, no session metadata is attached (anonymous instance).
- [x] A /v1 request's X-Session-Id header reaches the orchestration (integration).


## TEST-MCP-REPL

### TEST-MCP-REPL-001

✅ **Complete** - Given a REPL host process, when a well-formed YAML command envelope is sent to stdin, then a YAML response envelope is emitted to stdout with `type: result` and the expected result payload. **Covered by:** `Iteration1_IntegrationTests`, `YamlFramingTests`, `YamlEnvelopeShapeTests`


### TEST-MCP-REPL-002

✅ **Complete** - Given a REPL host process, when malformed YAML is sent to stdin, then a structured error response is emitted with `type: error` and descriptive error details, without crashing the host process. **Covered by:** `FakeYamlSerializerTests`, `YamlFramingTests`


### TEST-MCP-REPL-003

✅ **Complete** - Given a REPL host with no bootstrap invocation, when an operational command is sent, then the response contains `type: error` and appropriate error code. **Covered by:** `ProtocolHandshakeTests`, `TrustBootstrapFlowTests`


### TEST-MCP-REPL-004

✅ **Complete** - Given a REPL host, when trust bootstrap is invoked with a valid marker file, then the host verifies the marker signature, performs the health nonce challenge, caches the API key, and returns success. **Covered by:** `TrustBootstrapFlowTests`, `MarkerFileTrustTests`, `MockTrustBootstrapServiceTests`


### TEST-MCP-REPL-005

✅ **Complete** - Given a REPL host with completed bootstrap, when the API key in the marker file is rotated, then the host detects rotation via marker file watch and emits appropriate notifications. **Covered by:** `AuthRotationTests`, `AuthKeyAndWorkspaceTests`, `StubAuthRotationHandlerTests`


### TEST-MCP-REPL-006

✅ **Complete** - Given bootstrapped REPL commands for TODO operations (`workflow.todo.*`), when invoked with valid args, then results match the equivalent client operation semantics. **Covered by:** `TodoWorkflowTests`, `Iteration3IntegrationTests`, `TodoWorkflowTestExtensions`


### TEST-MCP-REPL-007

✅ **Complete** - Given bootstrapped REPL commands for session log operations (`workflow.session.*`), when invoked with valid args, then results match the equivalent client operation semantics. **Covered by:** `SessionLogWorkflowTests`, `SessionLogWorkflowIntegration2Tests`, `SessionLogWorkflowProductionTests`, `Iteration2IntegrationTests`


### TEST-MCP-REPL-007-1

Given `TryResolveWithDiagnostics` with a workspace path containing no marker file, when called, then the error message enumerates every directory walked from the start path to its root. **Covered by:** `MarkerFileClientOptionsResolverTests.TryResolveWithDiagnostics_WhenMarkerMissing_EnumeratesSearchedPaths`


### TEST-MCP-REPL-007-2

Given an explicit `workspacePathOverride` pointing to a workspace with a valid marker, when `TryResolveWithDiagnostics` is called, then resolution succeeds and the returned options carry the marker's API key. **Covered by:** `MarkerFileClientOptionsResolverTests.TryResolveWithDiagnostics_AcceptsExplicitWorkspaceArgument`


### TEST-MCP-REPL-007-3

Given a marker file whose canonicalization is tampered, when `TryResolveWithDiagnostics` is called, then the error names the marker path and identifies "signature" failure. **Covered by:** `MarkerFileClientOptionsResolverTests.TryResolveWithDiagnostics_WhenSignatureFails_ReportsReason`


### TEST-MCP-REPL-007-4

Given a marker whose HMAC payload is signed with LF-only (`\n`) line endings (matching the production server's `MarkerFileService.AppendPayloadLine`), when `TryResolveWithDiagnostics` is called on Windows or any platform where `Environment.NewLine` differs from `\n`, then signature verification succeeds. **Covered by:** `MarkerFileClientOptionsResolverTests.TryResolveWithDiagnostics_VerifiesSignatureBuiltWithLfLineEndings`


### TEST-MCP-REPL-008

✅ **Complete** - Given bootstrapped REPL commands for context operations (`client.context.*`), when invoked with valid args, then results match the equivalent client operation semantics. **Covered by:** `GenericClientPassthroughTests`, `Iteration5IntegrationTests`


### TEST-MCP-REPL-009

✅ **Complete** - Given bootstrapped REPL commands for requirements management (`workflow.requirements.*`), when invoked with valid args, then results match the equivalent client operation semantics. **Covered by:** `RequirementsWorkflowTests`, `Iteration4IntegrationTests`


### TEST-MCP-REPL-010

✅ **Complete** - Given bootstrapped REPL commands for workspace selection, when invoked with valid workspace paths, then workspace context resolution matches expected behavior. **Covered by:** `WorkspaceSelectionTests`, `AuthKeyAndWorkspaceTests`


### TEST-MCP-REPL-011

✅ **Complete** - Given generic client passthrough operations, when invoked with valid method/args, then operations delegate to the correct client type and method without duplicating logic. **Covered by:** `GenericClientPassthroughTests`, `Iteration5IntegrationTests`


### TEST-MCP-REPL-012

✅ **Complete** - Given streaming TODO operations (`streamStatus`, `streamPlan`, `streamImplement`), when invoked, then events stream correctly with proper cancellation handling. **Covered by:** `TodoWorkflowTests` (streaming event tests)


### TEST-MCP-REPL-013

✅ **Complete** - Given a REPL host, when EOF is received on stdin, then the host terminates gracefully. **Covered by:** `EndToEndFlowTests`


### TEST-MCP-REPL-014

✅ **Complete** - Given a workflow operation that throws an exception, when the command is executed, then a structured error response is emitted and the command loop continues. **Covered by:** `SessionLogWorkflowTests`, `TodoWorkflowTests` (error handling paths)


### TEST-MCP-REPL-015

✅ **Complete** - Given request IDs in command envelopes, when commands are executed, then response envelopes echo the same request ID for request/response matching. **Covered by:** `RequestResponseCorrelationTests`, `YamlEnvelopeShapeTests`


### TEST-MCP-REPL-016

✅ **Complete** - Given workflow implementations, when registered in DI, then all dependencies are resolved from the container and no services are instantiated via `new` outside DI. **Covered by:** `McpServerClientIntegrationTests`, DI registration tests


### TEST-MCP-REPL-017

✅ **Complete** - Given workspace selection via workspace selector, when commands target specific workspaces, then workspace context is properly scoped. **Covered by:** `WorkspaceSelectionTests`, `AuthKeyAndWorkspaceTests`


### TEST-MCP-REPL-018

Tests must verify canonical agent keying, explicit --agent propagation, absence of production AgentOverride leakage, and named-agent child process launch behavior.

**Acceptance Criteria:**
- [x] Canonicalization theory covers Codex, ClaudeCode, GrokCode, and OpenCode-style names. (evidence: tests/McpServer.Repl.IntegrationTests/MarkerFileClientOptionsResolverTests.cs)
- [x] Resolver test proves cache record agent key is canonical and AgentOverride remains unset after production resolution. (evidence: tests/McpServer.Repl.IntegrationTests/MarkerFileClientOptionsResolverTests.cs)
- [x] Child process helper test proves --agent and the named value are present in the launched REPL argument list. (evidence: tests/McpServer.Repl.IntegrationTests/ReplChildProcessHelper.cs; tests/McpServer.Repl.IntegrationTests/MarkerFileClientOptionsResolverTests.cs)

### TEST-MCP-REPL-019

✅ **Complete** - Given namespace-organized command shapes, when workflows execute, then operations delegate to typed client contracts without duplicating business logic. **Covered by:** `TodoWorkflowTests`, `SessionLogWorkflowTests`, `RequirementsWorkflowTests`, `GenericClientPassthroughTests`


### TEST-MCP-REPL-020

✅ **Complete** - Given concurrent REPL operations, when workflows maintain stateful context, then session state and TODO selection are properly isolated per workflow instance. **Covered by:** `SessionLogWorkflowTests` (state management), `TodoWorkflowTests` (selection state)


### TEST-MCP-REPL-021

When TryResolveWithDiagnostics is called on a workspace path containing no marker file, the error message enumerates every directory walked from the start path to its root. This verifies diagnostic usability when marker files cannot be found during workspace resolution.

**Acceptance Criteria:**
- [x] Error message enumerates all directories walked from start path to root
- [x] Test passes with implementation in MarkerFileClientOptionsResolverTests.TryResolveWithDiagnostics_WhenMarkerMissing_EnumeratesSearchedPaths

### TEST-MCP-REPL-022

When an explicit workspacePathOverride pointing to a workspace with a valid marker is provided to TryResolveWithDiagnostics, resolution succeeds and the returned options carry the marker's API key.

**Acceptance Criteria:**
- [x] Resolution succeeds when explicit workspace path points to valid marker
- [x] Returned options contain the marker's API key

### TEST-MCP-REPL-023

When a marker file's canonicalization is tampered and TryResolveWithDiagnostics is called, the error names the marker path and identifies 'signature' failure. This verifies secure marker validation and error reporting.

**Acceptance Criteria:**
- [x] Error message names the marker path
- [x] Error identifies 'signature' as the failure reason

### TEST-MCP-REPL-024

Given a marker whose HMAC payload is signed with LF-only (\n) line endings (matching production MarkerFileService.AppendPayloadLine), when TryResolveWithDiagnostics is called on Windows or any platform where Environment.NewLine differs from \n, signature verification succeeds. This ensures cross-platform marker compatibility.

**Acceptance Criteria:**
- [x] Signature verification succeeds for LF-only signed payload on all platforms
- [x] Test validates cross-platform Environment.NewLine compatibility

### TEST-MCP-REPL-025

Mock-backed unit and real-filesystem integration tests SHALL prove primary and failsafe strategy isolation, non-terminal degradation isolation, terminal notification, replay artifact fidelity, V4 path scoping, atomic writes, cancellation, dual failure, and normal primary behavior with zero failures and zero skips.

**Acceptance Criteria:**
- [x] A failing primary mock does not fail non-terminal plugin persistence when the failsafe mock succeeds. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)
- [x] Closing a degraded turn returns the exact failsafe path and the artifact round-trips the attempted turn payload. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)
- [x] Primary success, explicit cancellation, and dual-failure paths are covered. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)
- [x] Current and prior McpServer.Repl.Core scopes complete with zero failures and zero skips. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)

### TEST-MCP-REPL-026

Validates TR-MCP-REPL-011 (PascalCase session-id agent + openSession persistence). mcpserver-claude-code-plugin/tests/SessionIdCanonicalAgent.Tests.ps1 dot-sources ..\lib\repl-invoke.ps1: asserts Get-ReplCanonicalAgentName('default')='Default' and matches ^[A-Z][A-Za-z0-9]*$, 'claude-code'/'claudecode'='ClaudeCode', 'codex'='Codex', 'grok'='GrokCode'; and Invoke-WorkflowOpenSession with 'sessionId: ClaudeCode-...-explicit' writes status=verified + that sessionId into session-state.yaml and returns true. Red before implementation (functions did not exist / openSession was a no-op), green after. Note: uses id 026 because TEST-MCP-REPL-011 was already taken.

**Acceptance Criteria:**
- [x] Get-ReplCanonicalAgentName default is Default and matches PascalCase regex; claude-code is ClaudeCode; codex is Codex; grok is GrokCode. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)
- [x] Invoke-WorkflowOpenSession with explicit ClaudeCode sessionId writes status=verified and that sessionId into session-state.yaml and returns true. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)

### TEST-MCP-REPL-027

Validates TR-MCP-REPL-012. mcpserver-claude-code-plugin/tests/ReplMethodTimeout.Tests.ps1 dot-sources ..\lib\repl-invoke.ps1: asserts Get-ReplMethodTimeoutSeconds returns >30 for workflow.todo.analyzeRequirements and workflow.requirements.generateDocument and exactly 30 for workflow.sessionlog.completeTurn/beginTurn; and with REPL_TIMEOUT=45/REPL_LONG_TIMEOUT=600 set, returns 45 for sessionlog and 600 for analyzeRequirements. Red before implementation (function absent), green after; Invoke-ReplRaw now uses Get-ReplMethodTimeoutSeconds.

**Acceptance Criteria:**
- [x] Get-ReplMethodTimeoutSeconds returns greater than 30 for analyzeRequirements and generateDocument and exactly 30 for completeTurn and beginTurn. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)
- [x] With REPL_TIMEOUT=45 and REPL_LONG_TIMEOUT=600, sessionlog methods return 45 and analyzeRequirements returns 600. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)
- [x] Drain SubmitAsync timeout exception is covered by TEST-MCP-195 AC5-7 and does not change completeTurn/beginTurn expected 30s. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)

### TEST-MCP-REPL-028

ReplWorkspaceResolution.Tests.ps1: a marker-bearing current directory outranks an inherited MCP_WORKSPACE_PATH when the repl bridge resolves the workspace. Validates TR-MCP-REPL-013 / BUG-TRIAGE-077.

**Acceptance Criteria:**
- [x] A marker-bearing current directory outranks an inherited MCP_WORKSPACE_PATH when the repl bridge resolves the workspace. (evidence: tests/McpServer.Repl.Core.Tests; plugins/core test-fixtures; overlay G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6; TEST-MCP-195 already reconciled)

### TEST-MCP-REPL-029

Validates TR-MCP-REPL-014. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1 (Example-B override pattern): workflow.sessionlog.setTurnTitle updates current-turn.yaml queryTitle and invokes the server turn title-update path; workflow.sessionlog.setSessionTitle writes session-state.yaml title and invokes the server session title-update path; both fail closed (non-zero) when no session/turn cache is present. Red before the handlers, green after. Scope: layer-1+.


### TEST-MCP-REPL-030

Validates TR-MCP-REPL-015. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1 (Example-B override pattern capturing Invoke-ReplPersistTurn args): an incidental re-submit (appendActions/appendDialog/completeTurn/supersede) with no explicit queryTitle param omits the turn title (and session title) from the persisted payload so a server-preserved title is not clobbered; an explicit queryTitle param still sends and updates the turn title; beginTurn seeds the turn title and seeds the session title only when session-state has none. Red before the omit change, green after. Scope: layer-1+.


### TEST-MCP-REPL-031

Validates TR-MCP-REPL-016. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1, Describe "TEST-MCP-REPL-031 failsafe queue drain". Fixture: a throwaway queue supplied through MCPSERVER_FAILSAFE_DIR plus MCP_CACHE_DIR_OVERRIDE, seeded with three synthetic client.SessionLog.SubmitAsync records stamped 20260714T154733Z, 20260716T112949Z, 20260720T230559Z; Invoke-ReplRaw is overridden to record the replay order and report success, so no backend and no real queue is touched. Asserts Invoke-ReplFailsafeDrain returns scanned 3, replayed 3, failed 0, quarantined 0, aborted false; that the three replays arrive in ascending timestamp order carrying the original requestIds; and that the queue directory is empty afterwards. Red before Invoke-ReplFailsafeDrain existed (CommandNotFoundException), green after. Scope: layer-1+.


### TEST-MCP-REPL-032

Validates TR-MCP-REPL-016. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1. Fixture: three synthetic records in a MCPSERVER_FAILSAFE_DIR sandbox; the overridden Invoke-ReplRaw returns a server-level "type: error / code: validation_failed" result for the middle record and success for the other two. Asserts all three records are attempted (the rejected one does not dam the queue), the summary reports replayed 2 and failed 1 and aborted false, the rejected record is still on disk while the other two are gone, and the retained record now carries drainAttempts 1. Red before the drain existed, green after. Scope: layer-1+.


### TEST-MCP-REPL-033

Validates TR-MCP-REPL-017. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1. Fixture: a MCPSERVER_FAILSAFE_DIR sandbox holding one deliberately unparseable YAML file plus one well-formed record; Invoke-ReplRaw is overridden to count submissions and report success. Asserts exactly one submission happens (the malformed record is never replayed), the summary reports quarantined 1 and replayed 1, the malformed file is gone from the queue root, the quarantine directory holds one .yaml plus one non-empty .reason.txt sidecar, and the queue root is empty. Red before the quarantine path existed, green after. Scope: layer-1+.


### TEST-MCP-REPL-034

Validates TR-MCP-REPL-017. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1. Fixture: a single synthetic record seeded with drainAttempts 5 in a MCPSERVER_FAILSAFE_DIR sandbox; Invoke-ReplRaw is overridden to count submissions. Asserts Invoke-ReplFailsafeDrain -MaxAttempts 5 makes zero submissions, reports quarantined 1 and replayed 0, removes the record from the queue root, and leaves exactly one record in the quarantine directory: an attempt-exhausted record is set aside, never retried forever and never deleted. Red before the attempt budget existed, green after. Scope: layer-1+.


### TEST-MCP-REPL-035

Validates TR-MCP-REPL-016. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1. Fixture: two synthetic records in a MCPSERVER_FAILSAFE_DIR sandbox; the overridden Invoke-ReplRaw returns Success false with the transport error "MCP_UNTRUSTED: marker refresh failed before REPL request". Asserts the drain stops after the first attempt rather than hammering the whole queue, reports aborted true with a non-empty abortReason and replayed 0 and quarantined 0, leaves both records on disk, and does not add a drainAttempts counter to the first record, so an outage cannot burn the attempt budget of good turns. Red before the drain existed, green after. Scope: layer-1+.


### TEST-MCP-REPL-036

Validates TR-MCP-REPL-016. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1. Fixture: a record written through the production Write-ReplFailsafe into a MCPSERVER_FAILSAFE_DIR sandbox, so it is registered as in flight; Invoke-ReplRaw is overridden to count submissions. Asserts the drain makes zero submissions, reports skipped 1 and replayed 0, and leaves the in-flight record on disk so the owning submit still controls it; then asserts Clear-ReplFailsafe removes it, proving the in-flight registration is released on completion. Red before in-flight tracking existed, green after. Scope: layer-1+.


### TEST-MCP-REPL-037

Validates TR-MCP-REPL-016. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1. Fixture: Invoke-ReplFailsafeDrain overridden with a call counter. Asserts three consecutive Invoke-ReplFailsafeDrainOnFirstSuccess calls produce exactly one drain (the once-per-process latch holds even after the first pass), and asserts by source inspection that the body of Invoke-ReplRaw in plugins/core/lib-ps/repl-invoke.ps1 calls Invoke-ReplFailsafeDrainOnFirstSuccess, which is the wiring point that proves backend reachability before any replay. Red before the hook existed (CommandNotFoundException), green after. Scope: layer-1+.


### TEST-MCP-REPL-038

Validates TR-MCP-REPL-016. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1. Fixture: Invoke-ReplFailsafeDrain and Invoke-ReplRaw both overridden with counters. Asserts Invoke-ReplMethod -Method workflow.failsafe.drain -ParamsYaml "maxRecords: 7" dispatches locally: the drain runs exactly once, receives MaxRecords 7 from the params, Invoke-ReplRaw is never called (no server round trip for a plugin-local verb), and the returned text contains the YAML drain summary an operator reads. Red before the verb existed (drain call count 0), green after. Scope: layer-1+.


### TEST-MCP-REPL-039

Validates TR-MCP-REPL-017. plugins/core/test-fixtures/pester/PluginPowerShellRuntime.Tests.ps1. Fixture: a sandbox failsafe directory holding two queued records plus one record already in the quarantine subdirectory; plugins/core/lib-ps/mcp-status.ps1 is run as a child pwsh process with MCPSERVER_FAILSAFE_DIR and MCP_CACHE_DIR_OVERRIDE pointed at the sandbox. Asserts the emitted JSON reports failsafeDir equal to the sandbox queue, failsafeCount 2, failsafeQuarantineCount 1, and pendingCount 2, so queue depth is truthful and quarantined records are excluded. Red before the status change (failsafeDir null), green after. Scope: layer-1+.


### TEST-MCP-REPL-040

Validates FR-MCP-143 with TR-MCP-REPL-018, TR-MCP-REPL-019, TR-MCP-REPL-020, TR-MCP-CLIENT-001, and TR-MCP-HEALTH-003. Pester, plugin core: a turn upsert invoked with an empty title binds and persists, covering appendDialog without a queryTitle, appendActions, completeTurn, and the supersede path; before the fix each case fails at parameter binding with a mandatory-parameter error, which the red run quotes. Pester: a supersede where the server holds a refined title and the local cache holds only the hook's raw first line preserves the refined title, and a supersede with no local title still persists. Pester: failTurn closes a turn that exists only in the plugin cache with an empty in-process REPL state, where it previously returned "No active session exists". Unit, client: serializing each session-log request body through the real McpClientJsonContext resolver succeeds, and the audit-driven cases cover every request body found in the typed client rather than only the three known sites; before the fix the anonymous bodies throw NotSupportedException from GetTypeInfo. Unit, server: with an unreachable store the health path no longer reports plain Healthy while persistence is dead, the trust nonce still echoes exactly, and a backend-unavailable condition surfaces as one typed error across REST and the MCP tools instead of four different shapes.



## TEST-MCP-REPL-TRIAGE

### TEST-MCP-REPL-TRIAGE-001

Full client.triage.* and workflow.triage.* REPL surface works with correct envelopes.

**Acceptance Criteria:**
- [ ] REPL tests cover passthrough, typed workflow routing, deprecated metadata, and errors.


## TEST-MCP-REQ

### TEST-MCP-REQ-003

Validates TR-MCP-REQ-003 AC-001 under FR-MCP-040: getTr and getTest report each record's stored createdAt and updatedAt, never the time of the read (PLAN-SESSIONTRIAGEFIX-001 B2, triage-report-b72cfaf4; operator decision 2026-10-16 "Create TEST-MCP-REQ-003 (Recommended)").

**Acceptance Criteria:**
- [ ] TR-MCP-REQ-003 AC-001: RequirementsDatabaseDocumentServiceTests.GetById_ReturnsTheStoredTimestamps (QBrainAi.Support.Mcp.Tests); RequirementsLegacyIdAndGenerateDocumentTests mock gate StoredTimestampAssertion_AcceptsStoredValuesAndRejectsReadTime and binding GetItems_ReportTheStoredTimestamps (QBrainAi.Repl.Core.Tests) pass.


## TEST-MCP-REQAC

### TEST-MCP-REQAC-001

Creating FR/TR/TEST with acceptanceCriteria and reading them back returns an identical AcceptanceCriterion list (id/text/isSatisfied/evidence), workspace-scoped.


### TEST-MCP-REQAC-002

Null or empty acceptanceCriteria round-trips as an empty list with no null leakage.


### TEST-MCP-REQAC-003

The requirements document renderer emits a deterministic Acceptance Criteria block and the parser tolerates it without throwing.


### TEST-MCP-REQAC-004

copy-from-todo copies a TODO's acceptance criteria onto a requirement verbatim.



## TEST-MCP-REQAC-PLUGIN-BASH

### TEST-MCP-REQAC-PLUGIN-BASH

Bash plugin repl-invoke shim tests cover acceptanceCriteria create/update blocks and copyAcceptanceCriteriaFromTodo dispatch, with focused Bats gates passing for all five Bash plugins.

**Acceptance Criteria:**
- [x] Codex, Claude Code, Claude Cowork, Copilot, and Grok Bash plugin focused Bats gates pass for acceptanceCriteria and copyAcceptanceCriteriaFromTodo. (evidence: Focused WSL Bats filters returned AC_EXIT=0 and COPY_EXIT=0 for all five Bash plugin repos.)


## TEST-MCP-REQAC-PLUGIN-TS

### TEST-MCP-REQAC-PLUGIN-TS

TypeScript plugin tests cover requirements acceptanceCriteria schemas, typed parameter shaping, and live-equivalent request handling for Cline, Cline v2, and Opencode.

**Acceptance Criteria:**
- [x] Cline, Cline v2, and Opencode build/test gates pass with acceptanceCriteria coverage. (evidence: Cline and Cline v2 npm build/test passed; Opencode npm build and full Jest passed with coverage thresholds.)


## TEST-MCP-REQACPLUGIN

### TEST-MCP-REQACPLUGIN-001

Validate the Bash plugin family emits and hydrates acceptanceCriteria on FR/TR/TEST requirement create/update commands and exposes copyAcceptanceCriteriaFromTodo.


### TEST-MCP-REQACPLUGIN-002

Plugin regression tests prove caller-supplied acceptanceCriteria is not silently lost when requirement create/update responses explicitly report an empty criteria list.

**Acceptance Criteria:**
- [x] Direct sourced shell assertions pass for all five Bash plugin repos: criteria-only update emits caller criteria, no-criteria create omits criteria, and explicit empty response returns requirements_acceptance_criteria_not_captured. (evidence: Focused shell assertions passed for Codex, Claude Code, Claude Cowork, Copilot, and Grok.)
- [x] Focused Jest tests pass for Cline, Cline v2, and OpenCode covering criteria-only update forwarding and explicit empty-response failure. (evidence: Cline and Cline v2 requirements.test.ts passed; OpenCode complex-tools.test.ts passed with coverage disabled for focused scope after full file tests passed.)
- [x] TypeScript plugin builds pass after the guard is added. (evidence: npm run build passed for Cline, Cline v2, and OpenCode.)


## TEST-MCP-REQACPLUGIN-BASH

### TEST-MCP-REQACPLUGIN-BASH

In each bash plugin, tests/repl-invoke-shim.bats (or tests/plugin-helpers.bats) proves typed-params emits acceptanceCriteria on create and hydrates it from existing on partial update with zero failures and zero skips.



## TEST-MCP-REQACPLUGIN-CAPTURE

### TEST-MCP-REQACPLUGIN-CAPTURE

Plugin regression tests prove caller-supplied acceptanceCriteria is not silently lost when requirement create/update responses explicitly report an empty criteria list.



## TEST-MCP-REQACPLUGIN-LIVE

### TEST-MCP-REQACPLUGIN-LIVE

Per plugin family, a live invocation of workflow.requirements.createFr with acceptanceCriteria populated round-trips through the deployed server (commit 6d376ea+) and the resulting REST GET returns the structured criteria.



## TEST-MCP-REQACPLUGIN-TS

### TEST-MCP-REQACPLUGIN-TS

In each TS plugin, tests/requirements.test.ts (or tests/complex-tools.test.ts) proves req_create_fr/req_update_fr/req_create_test forward acceptanceCriteria into the request payload with zero failures and zero skips.



## TEST-MCP-REQEXPORT

### TEST-MCP-REQEXPORT-002

Validates TR-MCP-REQEXPORT-002. tests/McpServer.Support.Mcp.Tests/Controllers/RequirementsControllerGenerateTests.cs: GenerateAsync_WikiUnlistedException_ReturnsStructuredErrorNamingExceptionType substitutes IRequirementsDocumentService.GenerateWikiAsync to throw KeyNotFoundException and asserts the action returns an ObjectResult status 500 whose body contains the message and KeyNotFoundException (exceptionType). Red before the catch-all (the exception escaped/threw), green after adding catch(Exception)->BuildGenerateExportError to both wiki try blocks. Existing GenerateAsync_WikiConfigFailure/WikiConflictFailure/WikiZipAssemblyFailure tests remain green (AC3).


### TEST-MCP-REQEXPORT-003

Verifies generateDocument accepts format=markdown for docType=matrix (and other non-wiki docTypes) without a format rejection at the schema, validator, and workflow layers. Validates TR-MCP-REQEXPORT-003 / BUG-TRIAGE-074.



## TEST-MCP-REQRECOVERY

### TEST-MCP-REQRECOVERY-001

Provider-backed and production-entrypoint tests must prove deterministic dry-run, atomic mixed apply, rollback, stale-precondition rejection, idempotent replay, concurrency safety, exact audit readback, and synchronized supported-plugin behavior.

**Acceptance Criteria:**
- [ ] A mixed create, update, delete, acceptance-criteria, mapping-upsert, and mapping-delete plan commits once and exact post-query state and counts match the approved dry-run.
- [ ] Injected validation and persistence failures at each operation class leave the effective requirements, criteria, mappings, idempotency state, and audit state byte-equivalent to the pre-state.
- [ ] Stale pre-state hash, duplicate operations, missing references, and idempotency-key content mismatch are rejected before mutation with stable classified errors.
- [ ] Dry-run is mutation-free, identical replay returns the original receipt, and repeated post-state queries contain no duplicates or drift.
- [ ] Two concurrent plans using the same pre-state prove that at most one commits and the loser receives a stale-precondition outcome without partial state.
- [ ] All supported production plugin entrypoints that advertise requirements operations execute the canonical dry-run and apply fixtures with identical normalized results, zero failures, and zero skips.
- [ ] A zero-skip matrix executes mixed commit, validation rollback, persistence rollback, stale precondition, idempotent replay, and concurrent-plan cases against SQLite, SQL Server, and PostgreSQL. Every provider row proves exact raw and effective post-state plus audit and idempotency state.
- [ ] Layered fixtures containing inherited, shadowed, and out-of-bounds records prove that dry-run binds every scope and layer field, apply writes only the target layer, and any change to bound raw state, effective state, layer metadata, or scope bounds produces a no-mutation stale-precondition result.


## TEST-MCP-REQWS

### TEST-MCP-REQWS-001

Explicit workspacePath override for requirements document generation (follow-up to triage-report-f77331f9a33e4bd0ae4f55f0470743ed). RequirementsClientTests verify GenerateAsync with a workspacePath override replaces the client-bound X-Workspace-Path header for that call only and the bound header is preserved without an override. RequirementsWorkflowWorkspaceOverrideTests verify the real RequirementsWorkflow forwards the override to the generate request, preserves the bound workspace when absent, and the ReplCommandDispatcher forwards the workspacePath param from workflow.requirements.generateDocument envelopes to the workflow. Cross-workspace override without the target workspace's API key fails with 401 (per-workspace keys) instead of silently exporting the session-bound workspace's requirements. Evidence 2026-07-14: red before implementation, Client 23/23 and Repl.Core 810/810 green after; deployed in service and mcpserver-repl 1.4.15+.



## TEST-MCP-RUNAS

### TEST-MCP-RUNAS-001

Test AC1-AC7 using TDD before implementation. Unit tests first: helper-only selection/excluded callers, precedence, override/key/env rejection, pinned-path/models/finite positive <=120s timeout, local/Windows regression, identity mismatch/fail closed, framing/multibyte limits, SO_PEERCRED and exact workspace policy, 8 backlog/8 admitted/1 active/no queue, absolute deadlines, 4096 UUID/10m epoch replay and stalled-reader bounded cleanup, explicit per-transient-unit fixed environment. Real UID/systemd/socket integration: sharpninja Grok answer/auth/hooks, prompt 0700/0600 ownership, normal-exit leftovers, double fork/reparent/inherited pipes, disconnect/cancel/timeout/output limit, worker crash/sweep, manager absence/cleanup failure and cgroup-empty deadline receipts. Nuke failure/restart injection at every journal transition, both binary hashes, first-install cleanup, config/data preservation, linger and unit state rollback, RecoveryFailed admission stopped. Full current/prior unit suites zero failures/skips, independent phase reviews and durable full receipts. Final defaults-only actual helper completed answer correlated to invocation sharpninja UID and MCP mcpserver NNP unchanged; never accept echo/progress/launch-only. All gates remain unexecuted/unsatisfied. AC1: Helper-only Grok router forwards configured sharpninja identity/socket with AgentHelp.RunAs precedence and TodoPromptOptions.RunAs fallback. Reject session identity overrides. Empty Linux RunAs/local Windows retain semantics; voice/TODO/triage/persistent QuadBrain and other callers never reach worker; unsupported strategy plus effective RunAs fails closed.
AC2: Real Grok UID resolves to actual sharpninja policy UID (1000 here), MCP UID remains mcpserver and NoNewPrivileges=true throughout. No HOME-only impersonation, secret copy, sudo expansion or privilege weakening. Reject identity mismatch/unavailable worker without server-UID fallback.
AC3: Authenticate SO_PEERCRED before parse on restricted socket; exact workspace/executable/model policy. Reject ModelApiKey, nonempty AgentParameters/environment maps, identity override and nonpinned path; diagnostics exclude values. Bound protocol/admission/replay/backpressure; apply fixed HOME/PATH/XDG_RUNTIME_DIR/DBUS environment to each transient unit, not inherited manager state; read-only real authentication/answer preflight.
AC4: Agent Helper invoked using deployed defaults only, no session RunAs/path/model/strategy overrides, reaches completed with expected FINAL ANSWER from real Grok. Correlate helper turn and worker epoch/invocation started/exit/UID/cleanup receipts; echo, progress-only, fallback or incomplete answers fail.
AC5: Per-invocation systemd user transient cgroup lifetime terminates leftover/double-fork/reparented descendants and removes owned private prompt files on normal exit, cancellation, disconnect, timeout, output limit, exception, shutdown and worker crash/restart. Empty-cgroup and file-removal proof required; cleanup failure makes worker unhealthy and blocks admission.
AC6: Exclusive-lock journaled Nuke/pkexec deployment stages and verifies worker before MCP, preserves unrelated config/data, backs up/restores both binary trees/manifests/units/drop-ins/policy/YAML and active/enabled/masked plus linger states. Inject failures/restarts at every transition; incomplete journal recovered before update. RecoveryFailed retains backups and stopped admission; rollback never claims helper goal fixed.
AC7: TDD red evidence before code; full current/prior applicable unit suites and required integration/deployment scopes have zero failures and zero skips. Independent phase reviews with durable full request/response JSONL and logged verdict/readback, final accuracy/completeness >=98 before any done state. Explicit operator architecture approval required before implementation; no approval or implementation is claimed by this capture.

**Acceptance Criteria:**
- [ ] AC1: Helper-only Grok router forwards configured sharpninja identity/socket with AgentHelp.RunAs precedence and TodoPromptOptions.RunAs fallback. Reject session identity overrides. Empty Linux RunAs/local Windows retain semantics; voice/TODO/triage/persistent QuadBrain and other callers never reach worker; unsupported strategy plus effective RunAs fails closed. (evidence: Unsatisfied: proposed architecture; implementation, explicit approval and execution evidence outstanding.)
- [ ] AC2: Real Grok UID resolves to actual sharpninja policy UID (1000 here), MCP UID remains mcpserver and NoNewPrivileges=true throughout. No HOME-only impersonation, secret copy, sudo expansion or privilege weakening. Reject identity mismatch/unavailable worker without server-UID fallback. (evidence: Unsatisfied: proposed architecture; implementation, explicit approval and execution evidence outstanding.)
- [ ] AC3: Authenticate SO_PEERCRED before parse on restricted socket; exact workspace/executable/model policy. Reject ModelApiKey, nonempty AgentParameters/environment maps, identity override and nonpinned path; diagnostics exclude values. Bound protocol/admission/replay/backpressure; apply fixed HOME/PATH/XDG_RUNTIME_DIR/DBUS environment to each transient unit, not inherited manager state; read-only real authentication/answer preflight. (evidence: Unsatisfied: proposed architecture; implementation, explicit approval and execution evidence outstanding.)
- [ ] AC4: Agent Helper invoked using deployed defaults only, no session RunAs/path/model/strategy overrides, reaches completed with expected FINAL ANSWER from real Grok. Correlate helper turn and worker epoch/invocation started/exit/UID/cleanup receipts; echo, progress-only, fallback or incomplete answers fail. (evidence: Unsatisfied: proposed architecture; implementation, explicit approval and execution evidence outstanding.)
- [ ] AC5: Per-invocation systemd user transient cgroup lifetime terminates leftover/double-fork/reparented descendants and removes owned private prompt files on normal exit, cancellation, disconnect, timeout, output limit, exception, shutdown and worker crash/restart. Empty-cgroup and file-removal proof required; cleanup failure makes worker unhealthy and blocks admission. (evidence: Unsatisfied: proposed architecture; implementation, explicit approval and execution evidence outstanding.)
- [ ] AC6: Exclusive-lock journaled Nuke/pkexec deployment stages and verifies worker before MCP, preserves unrelated config/data, backs up/restores both binary trees/manifests/units/drop-ins/policy/YAML and active/enabled/masked plus linger states. Inject failures/restarts at every transition; incomplete journal recovered before update. RecoveryFailed retains backups and stopped admission; rollback never claims helper goal fixed. (evidence: Unsatisfied: proposed architecture; implementation, explicit approval and execution evidence outstanding.)
- [ ] AC7: TDD red evidence before code; full current/prior applicable unit suites and required integration/deployment scopes have zero failures and zero skips. Independent phase reviews with durable full request/response JSONL and logged verdict/readback, final accuracy/completeness >=98 before any done state. Explicit operator architecture approval required before implementation; no approval or implementation is claimed by this capture. (evidence: Unsatisfied: proposed architecture; implementation, explicit approval and execution evidence outstanding.)


## TEST-MCP-SERVICEUPDATE

### TEST-MCP-SERVICEUPDATE-001

Mocks-first ordering/failure/path tests, Windows defaults regression, preservation policy tests, real temporary tar metadata smoke, full unit gates, independent review and local Nuke service update verification per docs/plans/2026-09-28-cross-platform-update-service.md.

**Acceptance Criteria:**
- [ ] UpdateService selects Windows or Linux at runtime; Windows defaults/launcher remain compatible; Linux x64/arm64 use extensionless apphost; unsupported hosts fail before changes.
- [ ] Both platforms preserve live appsettings.yaml and configured DataFolder with legacy fallback. Linux also preserves unit/drop-ins/environment files and Unix ownership/modes/ACLs/xattrs through a private retained archive.
- [ ] Linux validates installed service identity and stage before stop; backup precedes replacement; restore precedes start; service executable and server/workspace health must pass. Failures preserve recovery artifacts and never report success.
- [ ] Mocks-first tests and full applicable unit suites pass with zero failures/skips; independent gates pass; existing local Linux service update preserves configuration/data and trusted workspace behavior.


## TEST-MCP-SESSIONATTR

### TEST-MCP-SESSIONATTR-001

Unit tests prove filesModified or commit paths outside the workspace root are rejected or stored only with a foreign marker. Validates TR-MCP-SESSIONATTR-001 / BUG-TRIAGE-108.

**Acceptance Criteria:**
- [ ] Named tests cover TEST-MCP-SESSIONATTR-001 acceptance criteria


## TEST-MCP-SESSIONEND

### TEST-MCP-SESSIONEND-001

Pester proves SessionEnd with no MCP_WORKSPACE_PATH exits 0 and writes {}. Identifiable workspace still flushes. Validates TR-MCP-SESSIONEND-001 / BUG-TRIAGE-140.

**Acceptance Criteria:**
- [ ] Named tests cover TEST-MCP-SESSIONEND-001 acceptance criteria


## TEST-MCP-SESSIONLIFE

### TEST-MCP-SESSIONLIFE-001

SessionLogLifecycle.Tests.ps1 covers retained fields, hook status, 404 recovery, empty-query verbs, and same-request degraded beginTurn.

**Acceptance Criteria:**
- [ ] Mock-backed consumer tests prove degraded complete-turn preservation, truthful hook status, empty-query omission, bounded missing-turn dialog recovery, and same-request cached metadata.
- [ ] At least one real builder or shim test runs with MCP_PLUGIN_PERSIST_LOG unset and asserts the complete cached object and serialized persistence payload rather than only fixture echo.
- [ ] The accepted test scope exits with zero failures and zero skips and records the concrete test names and evidence paths in the acceptance manifest.

### TEST-MCP-SESSIONLIFE-002

SessionLogLifecycleMetadata, quarantine repair, audit reconcile, child deadline, and stop-hook pin tests.

**Acceptance Criteria:**
- [ ] Named Pester tests cover metadata precedence, immutable identity, ordinary first persist, canceled/cancelled supersession, durable reopen, and all three contract documents.
- [ ] Named process tests cover primary, queued, and lost wrapper exits, structured result serialization, single child deadline and cleanup, Stop ordering, quarantine repair, audit reconciliation, and dialog classification.
- [ ] Every mock-backed consumer case has a corresponding real implementation assertion and recorded process exit or serialized receipt; unaccepted candidate tests remain explicitly not accepted.
- [ ] The accepted cumulative test scope exits with zero failures, zero skips, no missing reports, and no zero-discovery projects.

### TEST-MCP-SESSIONLIFE-003

Reuse TransactionGatedSessionLogServiceTests bypass coverage and add query plus repeated additive complete proofs under FR-MCP-173.

**Acceptance Criteria:**
- [ ] Transaction-gated session-log tests prove non-QuadBrain action, dialog, update, and additive complete persistence without coordinator or keyserver invocation.
- [ ] Exact durable readback verifies every child collection and repeated additive complete remains duplicate-free.
- [ ] The subset proof is linked to FR-MCP-173 but does not mark its broader first-party adapter obligations satisfied.

### TEST-MCP-SESSIONLIFE-004

Schema guard, DbUpdateException details.inner, uniqueness retry, contention versus outage, dialog classification, and ImportRecoveryEnvelopeTests.

**Acceptance Criteria:**
- [ ] Named C# tests cover schema predecessor detection, credential-safe provider details.inner, the bounded same-turn unique race retry, contention versus outage including health.storage=unreachable only for actual storage outage, and dialog storage classification.
- [ ] Import recovery tests start from canonical and reconstructed bundles and cover missing source, traversal, reparse escape, malformed schema, size bounds, cancellation, concurrent replay, content-hash drift, and delete-only-after-verified-persistence.
- [ ] Provider-specific uniqueness and schema tests use disposable databases and leave no remnant; an approved prior migration is not reopened solely because infrastructure is degraded.
- [ ] The accepted cumulative test scope exits with zero failures, zero skips, no missing reports, and no zero-discovery projects.
- [ ] Provider-backed tests seed a dense session graph, update it through SubmitAsync, and prove bounded completion, exact child-collection readback, and no Cartesian query shape. Concurrent same-session submissions prove bounded retry or classified retryable failure with no partial or duplicate rows.
- [ ] A zero-skip matrix executes dense SubmitAsync and concurrent same-session updates against SQLite, SQL Server, and PostgreSQL. The SQL Server row covers error 1205 deadlock and five-second command-budget expiry, proves one normalized retryable outcome without false primary success or partial state, then proves exact readback after successful retry.

### TEST-MCP-SESSIONLIFE-005

Existing PluginPowerShellRuntime drain-timeout coverage and session_dialog method dispatch. Not expected red. Governed by FR-MCP-REPL-011.

**Acceptance Criteria:**
- [ ] Existing PluginPowerShellRuntime coverage proves drain SubmitAsync uses a 120-second default and honors a larger REPL_TIMEOUT instead of the ordinary two-second nested helper budget, automatic nested drain defers while a REPL call is active, and timeout leaves attempt and latch state unchanged.
- [ ] Existing dispatch coverage proves retained dialog recovery records use method client.SessionLog.AppendDialogAsync and preserve exact workspace, agent, session, and request identity.
- [ ] This proof-first scope stays green and does not authorize rewriting already-correct timeout behavior without a newly accepted failing real-code test.


## TEST-MCP-SESSIONLOG

### TEST-MCP-SESSIONLOG-001

Validates TR-MCP-SESSIONLOG-001. tests/McpServer.Support.Mcp.Tests/McpStdio/SessionLogLifecycleToolErrorTests.cs: SessionLogCompleteTurn_MalformedTurnJson_ReturnsStructuredError and SessionLogFailTurn_MalformedTurnJson_ReturnsStructuredError assert a malformed turnJson yields a JSON {error} (with message, no success) instead of a thrown JsonException; SessionLogCompleteTurn_NullTurnJson_ReturnsSuccess asserts the happy path still returns {success:true}. Red before the fix (2 of 3 threw), green after moving the deserialize into a try/catch and ApplyWorkspaceOverride inside the service try.


### TEST-MCP-SESSIONLOG-002

Validates TR-MCP-SESSIONLOG-002. tests/McpServer.Support.Mcp.Tests/Services/SessionLogServiceTests.cs: QueryAsync_TextMatchesProcessingDialogContent seeds a session whose unique token exists only in a ProcessingDialog item Content and asserts the text query returns it; QueryAsync_TextMatchesActionDescription does the same for an action Description. Red before widening BuildSearchText (both returned 0), green after. Existing QueryAsync scalar/boolean search tests (WhenQueryingByBooleanTextThenTermsCanMatchAcrossTurnFields et al.) remain green as the AC3 regression guard.


### TEST-MCP-SESSIONLOG-003

Validates TR-MCP-SESSIONLOG-003. tests/McpServer.Support.Mcp.Tests/Services/SessionLogServiceTests.cs: UpsertTurnAsync_CompletedEmptyTurn_AcceptedForClaudeCode_RejectedForQBAgent seeds a ClaudeCode session and a QBAgent session, then asserts a completed turn with zero decisions/actions/commits returns a turnId for ClaudeCode and throws ArgumentException for QBAgent. Regression guard locking the QBAgent-only scope so a future broadening of the gate to standard agents fails. Tool-description accuracy (AC2) applied in FwhMcpTools.SessionLog.cs.


### TEST-MCP-SESSIONLOG-005

Validates TR-MCP-SESSIONLOG-005. tests/McpServer.Support.Mcp.Tests/Services/SessionLogServiceTests.cs: SetSessionTitleAsync unconditionally changes an existing session Title; SetTurnTitleAsync unconditionally changes an existing turn QueryTitle; both throw InvalidOperationException when the session or turn does not exist. Red before the methods exist, green after. Scope: layer-1+.


### TEST-MCP-SESSIONLOG-006

Validates AC-FR-MCP-SESSIONLOGCTX-001-001 through 007 and AC-TR-MCP-SESSIONLOG-006-001 through 008. Tests: SessionLogTurnContextValidatorTests, SessionLogServiceTurnContextTests, SessionLogTurnContextExtractorTests, SessionLogTurnContextBackfillTests, SessionLogTurnPlanFileTodoIdModelTests, AddSessionLogTurnPlanFileAndTodoIdMigrationTests, SessionLogControllerTests.BeginTurn_MissingFields_Returns400, BeginTurn_NoneNone_Returns201_AndGetReturnsNone, Query_FilterByTodoId_ReturnsOnlyMatches, SessionLogBeginTurn_MissingPlanFile_ReturnsStructuredError, SessionLogBeginTurn_NoneNone_ReturnsSuccess, BeginTurnAsync_SerializesPlanFileAndTodoId, BeginTurnAsync_PersistsPlanFileAndTodoId, BeginTurnAsync_ForwardsPlanFileAndTodoId, SanitizeTurn_CopiesPlanFileAndTodoId, SanitizeTurn_DoesNotMutateSource, SanitizeTurn_LeavesNoneUnchanged, Import_OmittedFields_PersistsExtractorResultOrNone, Ingest_OmittedFields_PersistsExtractorResultOrNone, Apply_OmittedFields_PersistsProperValue, SqliteMigration_UpAddsColumns_DownDropsThem, Invoke-WorkflowBeginTurn_* plugin contract tests.

**Acceptance Criteria:**
- [ ] Round-trip planFile/todoId on persist and get.
- [ ] None sentinel persists and is never rewritten to null.
- [ ] New persist without fields is rejected.
- [ ] Relative, exact, and ~/ plan paths are accepted; .. is rejected.
- [ ] Query filter and text search match planFile and todoId.
- [ ] Backfill upgrades None from turn contents and ~ history.
- [ ] Import/ingest/federation persist a validated pair, never null.
- [ ] Validator rules covered by SessionLogTurnContextValidatorTests.
- [ ] Additive omit-preserve and replace-required covered by SessionLogServiceTurnContextTests.
- [ ] Extractor ranking covered by SessionLogTurnContextExtractorTests.
- [ ] Schema/migration covered by model and provider migration tests.
- [ ] Backfill None-only upgrades covered by SessionLogTurnContextBackfillTests.
- [ ] REST/MCP begin required fields covered by controller and tool tests.
- [ ] Client/agent/REPL carry fields covered by their session-log tests.
- [ ] Sanitizer clones new fields covered by SessionLogSanitizerTests.


## TEST-MCP-SESSIONLOG-FED

### TEST-MCP-SESSIONLOG-FED-001

Unit tests (SessionLogFederationStateAdapter with a SQLite store and the local session-log service) SHALL prove TR-MCP-FED-SESSIONLOG-001: full-graph equality with the local read, apply round trip, sanitizer parity, local-only snapshot, and unchanged missing-session and version behavior, each with a negative control that a partial or unsanitized payload fails.

**Acceptance Criteria:**
- [ ] TR-MCP-FED-SESSIONLOG-001 AC-001: full-graph equality; negative control: the pre-change 8-field turn payload fails the comparison.
- [ ] TR-MCP-FED-SESSIONLOG-001 AC-002: apply round trip to an empty store.
- [ ] TR-MCP-FED-SESSIONLOG-001 AC-003: sanitizer parity; negative control: an unsanitized payload fails.
- [ ] TR-MCP-FED-SESSIONLOG-001 AC-004: no federation data call while snapshotting (a federation data client double records zero calls).
- [ ] TR-MCP-FED-SESSIONLOG-001 AC-005: missing and soft-deleted sessions, and explicit version unchanged.


## TEST-MCP-SESSIONLOGSAN

### TEST-MCP-SESSIONLOGSAN-001

Tests must prove default and configured redaction across the complete session-log DTO graph and all supported read transports without changing persisted raw data or query semantics.

**Acceptance Criteria:**
- [ ] Unit tests cover every default detector, overlapping rules, deterministic replacements, recursive object payloads, invalid patterns, duplicate IDs, timeouts, and non-mutation.
- [ ] Service tests cover QueryAsync and GetAsync for every DTO field and preserve total count, ordering, offset, and limit.
- [ ] HTTP, stdio, and federated integration tests return redacted payloads while direct database verification retains raw values.
- [ ] Executed current-plus-prior test scope reports zero failures and zero skips.

### TEST-MCP-SESSIONLOGSAN-002

Verify TR-MCP-SESSIONLOGSAN-002 using the injected RegexReplaceInvoker to raise RegexMatchTimeoutException deterministically for the pathological large field, without wall-clock timing. The single-string case must return the rule timeout token without logging input; the whole-session case must continue sanitizing other fields. Repeated isolated runs must be stable, and production must retain the default Regex.Replace invoker.

**Acceptance Criteria:**
- [ ] The single-string and whole-session tests inject RegexMatchTimeoutException for the pathological field, assert the timeout redaction token without logging the input, and prove other fields continue to be sanitized.
- [ ] Repeated isolated runs are stable without wall-clock timing, and the production default remains Regex.Replace.


## TEST-MCP-STRICTCOUNT

### TEST-MCP-STRICTCOUNT-001

Pester proves workflow.sessionlog.updateTurn succeeds for omitted, empty, and single scalar tags/contextList under StrictMode with exit 0. Validates TR-MCP-STRICTCOUNT-001 / BUG-TRIAGE-158.

**Acceptance Criteria:**
- [ ] Named tests cover TEST-MCP-STRICTCOUNT-001 acceptance criteria


## TEST-MCP-SUBLOG

### TEST-MCP-SUBLOG-001

Parseable sink posts a correctly shaped batch to /api/v1/ingest with X-P-Stream and basic auth; the subscriber invokes the message log once per received message with correct status/reason; sink errors do not fail the commit; no-op default logs nothing.

**Acceptance Criteria:**
- [x] A no-op subscriber message-log default exists and a Parseable HTTP sink POSTs a flat JSON batch with X-P-Stream + basic auth. (evidence: SubscriberMessageLogTests Parseable sink cases.)
- [x] One message-log entry is emitted per received message at the audit chokepoint, independent of the durable audit gate. (evidence: SubscriberMessageLogTests chokepoint case.)


## TEST-MCP-TEMPVOL

### TEST-MCP-TEMPVOL-001

Pester proves the TEMP alignment helper sets TEMP and TMP to the workspace volume when they differ, and does not call PSGallery internals. Validates TR-MCP-TEMPVOL-001 / BUG-TRIAGE-117.

**Acceptance Criteria:**
- [ ] Named tests cover TEST-MCP-TEMPVOL-001 acceptance criteria


## TEST-MCP-TESTRESOURCE

### TEST-MCP-TESTRESOURCE-001

Tests prove packaged fixture inputs and isolated generated artifacts work without repository-root lookup, while source-contract tests retain live-source validation. Run focused mock-validation, real-red/real-green, and applicable full suites.

**Acceptance Criteria:**
- [ ] Focused fixture tests run from test output with the checkout root unavailable and still load exact packaged bytes.
- [ ] Writer tests use an injected disposable output directory and prove no generated file appears under repository docs/reviews or fixture source paths.
- [ ] A source inventory finds no remaining fixture-input or generated-output path that walks to the repository root in applicable test code.
- [ ] Focused build/source-contract tests still validate current repository and sibling plugin source, including checksum drift when present.


## TEST-MCP-TODO-CLOSE

### TEST-MCP-TODO-CLOSE-001

Unit tests cover REST and typed client close-by-id behavior, including timestamp creation and missing item failure.

**Acceptance Criteria:**
- [x] Controller tests prove close-by-id sets done true and a completion timestamp. (evidence: TodoControllerTests.CloseAsync_WhenItemExists_SetsDoneAndCompletedDate.)
- [x] Controller tests prove close-by-id preserves not-found failure behavior. (evidence: TodoControllerTests.CloseAsync_WhenItemMissing_ReturnsNotFound.)
- [x] Client tests prove the close method calls the dedicated endpoint and deserializes TodoMutationResult. (evidence: TodoClientTests.CloseAsync_PostsCorrectUrl.)


## TEST-MCP-TRACE-LEGACY

### TEST-MCP-TRACE-LEGACY-001

Traceability audit coverage for completed legacy MCP baseline rows FR-MCP-001 through FR-MCP-025. Completed rows use this explicit audit TEST ID instead of stale planned placeholders when exact older TEST IDs are not documented; the requirements matrix remains the evidence source.


### TEST-MCP-TRACE-LEGACY-002

Traceability audit coverage for completed auth, agent, CQRS, workspace, prompt, voice, desktop, and template rows FR-MCP-026 through FR-MCP-050. Completed rows use this explicit audit TEST ID instead of stale planned placeholders when exact older TEST IDs are not documented.


### TEST-MCP-TRACE-LEGACY-003

Traceability audit coverage for completed agent-pool, change-event, GitHub, GraphRAG, and Byrd process rows FR-MCP-052 through FR-MCP-083. Completed rows use this explicit audit TEST ID instead of stale planned placeholders when exact older TEST IDs are not documented.



## TEST-MCP-TRACE-REPL

### TEST-MCP-TRACE-REPL-001

Traceability audit coverage for completed REPL rows FR-MCP-REPL-001 through FR-MCP-REPL-005. These rows are covered by the existing REPL workflow, command-shape, YAML-envelope, and client-delegation test families documented under TEST-MCP-REPL-001 through TEST-MCP-REPL-020.



## TEST-MCP-TRANSCRIPT

### TEST-MCP-TRANSCRIPT-001

Unit tests cover source detection and parser fixture coverage for Claude, Codex, Grok, Cline, Copilot, and OpenCode formats.

**Acceptance Criteria:**
- [x] Fixtures identify supported source kinds and reject ambiguous/unknown bundles. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: TranscriptFixtureInventoryTests; Detector_DiscoversEverySupportedRealTranscriptSource.)

### TEST-MCP-TRANSCRIPT-002

Unit tests verify neutral-to-session-log mapping preserves native values, keeps absent semantics absent, and marks deterministic derived IDs.

**Acceptance Criteria:**
- [x] Missing model, token, response, action, status, and timestamp fields are not invented. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: loss-aware normalization and unsupported/malformed diagnostics in TranscriptCorePipelineTests.)

### TEST-MCP-TRANSCRIPT-003

Unit tests cover malformed lines, unknown events, incomplete turns, mixed schemas, cancellation, limits, traversal, and path escape rejection.

**Acceptance Criteria:**
- [x] Strict mode rejects error diagnostics while lenient mode returns valid data plus diagnostics. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: malformed/unsupported/incomplete adapter tests and HTTP strict=false multi-status coverage.)

### TEST-MCP-TRANSCRIPT-004

Unit tests verify canonical YAML serialization is deterministic, redacted, LF-normalized, UTF-8 without BOM, and round-trips to equivalent objects.

**Acceptance Criteria:**
- [x] Repeated runs over identical normalized input produce byte-identical YAML. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: NormalizationWritesArtifactsWithoutSessionPersistence and canonical mapping checks.)

### TEST-MCP-TRANSCRIPT-005

Unit tests verify idempotent replay keys, richer-field preservation, pre-submit failsafe creation, and retention/deletion based on precise persistence receipts.

**Acceptance Criteria:**
- [x] Failsafe files are deleted only when persisted=true and degraded=false. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: HTTP path persistence/deletion; pending failsafe envelope; root-id failsafe naming; TEST-MCP-REPL-025 Pester.)

### TEST-MCP-TRANSCRIPT-006

Unit and contract tests verify transcript conversion is implemented only in the shared non-plugin transcript core and plugin packages contain no transcript ingestion helpers, skills, endpoint shortcuts, or parser forks.

**Acceptance Criteria:**
- [x] Plugin inventory tests prove transcript ingestion helper files, skills, and REPL endpoint shortcuts are absent. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: plugin Pester TEST-MCP-TRANSCRIPT-010 endpoint absence and legacy parser removal.)
- [x] Shared core transcript tests cover parser and projector behavior without relying on plugin-specific ingestion code. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: Support.Mcp transcript unit scope 60/0/0 and plugin endpoint absence.)

### TEST-MCP-TRANSCRIPT-007

Integration tests cover /mcpserver/sessionlog/ingest/path and /upload for defaults, folder discovery, multipart, ZIP limits, and security rejections.

**Acceptance Criteria:**
- [x] Invalid requests return 400, unauthorized paths 403, exceeded limits 413, and mixed folder runs 207 Multi-Status where appropriate. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: TranscriptIngestionControllerTests status mapping; SessionLogTranscriptIngestionControllerTests mixed ZIP/security.)

### TEST-MCP-TRANSCRIPT-008

Tests verify typed client, REPL commands, HTTP MCP discovery, stdio MCP discovery, and tool invocation for transcript ingestion and normalization.

**Acceptance Criteria:**
- [x] sessionlog_ingest_path and sessionlog_normalize_path require workspacePath and delegate through the shared service. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: TranscriptMcpTool/StdioHost; McpTransport transcript tools; Repl.Core dispatcher; Client ingest tests.)

### TEST-MCP-TRANSCRIPT-009

Tests cover Cline paired JSON/JSONL, Copilot events folders, OpenCode JSONL, and read-only OpenCode SQLite snapshot normalization.

**Acceptance Criteria:**
- [x] OpenCode SQLite tests prove consistent backup snapshot use and no source DB/WAL writes. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: OpenCodeSqliteTranscriptTests normalization without source writes and WAL snapshot capture.)

### TEST-MCP-TRANSCRIPT-010

End-to-end plugin tests verify Claude, Codex, and Grok plugin packages do not expose transcript ingestion while model-run logging continues through normal workflow.sessionlog tools and non-plugin transcript ingestion remains externally verifiable.

**Acceptance Criteria:**
- [x] Claude, Codex, and Grok plugin packages expose no transcript ingestion skill, helper, or endpoint shortcut. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: clean plugin Pester TEST-MCP-TRANSCRIPT-010 endpoint absence.)
- [x] Representative model sessions can write turns, actions, and completions through workflow.sessionlog without automatic transcript import. (evidence: 2026-07-10 focused gates: Support.Mcp transcript unit 60/0/0, transcript integration+McpTransport 22/0/0, Repl.Core transcript 4/0/0, Client ingest transcript 2/0/0, clean plugin Pester 47/0/0. Tests: clean plugin Pester model-authored logging checks; live Codex turn req-20260711T022759Z-prompt-c4f0. External-client sampling remains the separate deployment TODO gate.)

### TEST-MCP-TRANSCRIPT-011

Codex transcript adapter coverage for real rollout record classes (validates TR-MCP-TRANSCRIPT-002 and TR-MCP-TRANSCRIPT-003). Unit tests in tests/McpServer.Support.Mcp.Tests/Ingestion/CodexTranscriptAdapterCoverageTests.cs verify: function_call and custom_tool_call records normalize to assistant tool-call events with call_id/name/status metadata; function_call_output and custom_tool_call_output records normalize to tool-role events preserving output text and call pairing; reasoning records with recoverable summary text normalize to assistant reasoning events while encrypted-only reasoning is skipped and reported through one aggregate info diagnostic (codex_encrypted_reasoning); event_msg records are skipped as UI mirrors of response_item records with one aggregate info diagnostic (codex_event_msg_skipped) and no warnings; turn_context records contribute session model and workspace path without diagnostics; world_state and compacted records are skipped with one aggregate info diagnostic (codex_nonconversation_skipped); unknown top-level record types and unknown response_item payload types warn once per distinct type with occurrence counts (codex_unknown_record, codex_unknown_response_item). Evidence 2026-07-14: 9/9 tests red against prior adapter, green after fix; real 2599-line rollout normalizes to 1174 events with 0 warnings (previously 166 events with 2432 warnings).


### TEST-MCP-TRANSCRIPT-012

Imported-session lifecycle semantics (validates TR-MCP-TRANSCRIPT-004). Unit tests in tests/McpServer.Support.Mcp.Tests/Services/SessionLogImportedSessionDeleteTests.cs and SessionLogResubmissionReviveTests.cs verify: turn-level keyed operations (DeleteTurnAsync, ReplaceTurnSectionAsync, DeleteTurnItemAsync) accept provider-native identifiers persisted by transcript imports (UUID session ids, tool-call request ids) so turns can be repaired by resubmission; DeleteSessionAsync remains canonical-only by policy, rejecting imported session ids (sessions are soft-delete only and never deletable for imports); SubmitAsync revives a soft-deleted session that still holds the unique (WorkspaceId, SourceType, SessionId) key by restoring its row graph (session, turns, child rows) with only the SoftDelete named query filter bypassed (Workspace tenancy filter stays active) and then applying the resubmitted turn data; whitespace identifiers stay rejected. Evidence 2026-07-14: revive tests red with InvalidOperationException (disappeared after UNIQUE constraint failure) before fix, 7/7 green after; full suite green (build.ps1 Test exit 0); live recovery of session 019f2580-48c8-7912-b6a9-27f61b18d0d3 in F:\GitHub\MouseKeyProxy from tombstone to 1174 corrected turns via re-ingest plus 28 turn-level deletes of stale duplicates.


### TEST-MCP-TRANSCRIPT-013

Validates FR-MCP-TRANSCRIPT-009 and TR-MCP-TRANSCRIPT-010. Unit: a JSONL transcript line larger than the former 8 MiB ceiling is ingested without an InvalidDataException, replacing the assertion in IngestionService_RejectsOversizedJsonlLine which is retargeted to prove the int.MaxValue ceiling is still an enforced bound rather than an absent one. Unit: the streaming reader returns identical records to the previous ReadAllLinesAsync implementation for an existing multi-record fixture, proving no regression in parse behavior. Unit: peak allocation while reading a many-small-line transcript stays proportional to the largest line rather than to file size. Integration: retained hostile-archive guards still reject their fixtures at the unchanged values, specifically archive entry count above 10,000, compression ratio above 20, ZIP symlink entries, and path-traversal entries, each returning 413 or 400 as previously mapped.



## TEST-MCP-TRANSCRIPT-SEARCH

### TEST-MCP-TRANSCRIPT-SEARCH-001

CodexTranscriptAdapterCoverageTests ingest inline JSONL for inter_agent_communication_metadata, tool_search_call, and tool_search_output with zero unknown diagnostics and persist cleanup. Validates TR-MCP-TRANSCRIPT-SEARCH-001 / BUG-TRIAGE-122.

**Acceptance Criteria:**
- [ ] Named tests cover TEST-MCP-TRANSCRIPT-SEARCH-001 acceptance criteria


## TEST-MCP-TRIAGE

### TEST-MCP-TRIAGE-001

Intake accepts valid reports and rejects invalid reports across REST, client, and REPL.

**Acceptance Criteria:**
- [ ] Unit and integration tests cover valid and invalid report submission through public surfaces.

### TEST-MCP-TRIAGE-002

Deterministic grouping, McpServer workspace routing for core and plugin bugs, and 15-minute quiet-window behavior are verified.

**Acceptance Criteria:**
- [ ] Tests prove grouping keys, workspace isolation, quiet deadline resets, and McpServer core/plugin routing fallback behavior.

### TEST-MCP-TRIAGE-003

Research worker invokes configured direct agent with group JSON and prompt.

**Acceptance Criteria:**
- [ ] Tests verify dispatch input and configured prompt rendering.

### TEST-MCP-TRIAGE-004

Schema-valid research output creates exactly one BUG-TRIAGE-### TODO.

**Acceptance Criteria:**
- [ ] Tests verify idempotent TODO creation from valid research output.

### TEST-MCP-TRIAGE-005

Invalid agent output or failed agent run creates no TODO and leaves inspectable failure state.

**Acceptance Criteria:**
- [ ] Tests verify failed runs preserve output or errors and do not create TODOs.

### TEST-MCP-TRIAGE-006

Multi-workspace isolation prevents cross-workspace grouping and status leakage.

**Acceptance Criteria:**
- [ ] Tests verify query filters and grouping scope never cross workspace boundaries.


## TEST-MCP-TRIAGE-REQAC

### TEST-MCP-TRIAGE-REQAC-001

Every new FR/TR/TEST acceptance criterion is referenced by at least one test and passes ValidateTraceability.

**Acceptance Criteria:**
- [ ] Traceability validation covers all triage requirement IDs and acceptance criteria.


## TEST-MCP-TRIAGEERR

### TEST-MCP-TRIAGEERR-001

Unit and controller tests prove validation, not-found, persistence with inner, and backend_unavailable each emit code, message, retryable, and details on MCP tool JSON, REST ProblemDetails extensions, and REPL type error payload.

**Acceptance Criteria:**
- [ ] Unit and controller tests prove validation, not-found, persistence with inner, and backend_unavailable each emit code, message, retryable, and details on MCP tool JSON, REST ProblemDetails extensions, and REPL type error payload.


## TEST-MCP-TRIAGEHELP

### TEST-MCP-TRIAGEHELP-001

Progress-only grok-cli body is incomplete and names FINAL ANSWER. CLI failure with fallback flag on is not status completed. submitTurn timeout is at least HelperTimeout.

**Acceptance Criteria:**
- [ ] Progress-only grok-cli body is incomplete and names FINAL ANSWER. CLI failure with fallback flag on is not status completed. submitTurn timeout is at least HelperTimeout.


## TEST-MCP-TRIAGEPLUGIN

### TEST-MCP-TRIAGEPLUGIN-001

Pester proves background openSession does not rebind root, cache replace resolves or named drift, profile cwd uses hook workspace path, beginTurn timeout is degraded queued, and completeTurn after sessionId rebind clears failsafe.

**Acceptance Criteria:**
- [ ] Pester proves background openSession does not rebind root, cache replace resolves or named drift, profile cwd uses hook workspace path, beginTurn timeout is degraded queued, and completeTurn after sessionId rebind clears failsafe.

### TEST-MCP-TRIAGEPLUGIN-002

ReplacePluginCache retains the current cache or rebinds to a replacement. If no replacement exists it emits a named version-drift error.

**Acceptance Criteria:**
- [ ] ReplacePluginCache retains the current cache or rebinds to a replacement. If no replacement exists it emits a named version-drift error.

### TEST-MCP-TRIAGEPLUGIN-003

Resolve-McpCacheDir with the hook workspace path succeeds when cwd is the user profile and env is empty.

**Acceptance Criteria:**
- [ ] Resolve-McpCacheDir with the hook workspace path succeeds when cwd is the user profile and env is empty.

### TEST-MCP-TRIAGEPLUGIN-004

beginTurn persist timeout after failsafe returns degraded/queued and retains failsafe.

**Acceptance Criteria:**
- [ ] beginTurn persist timeout after failsafe returns degraded/queued and retains failsafe.

### TEST-MCP-TRIAGEPLUGIN-005

completeTurn persist identity prefers current-turn sessionId after sessionId rebind.

**Acceptance Criteria:**
- [ ] completeTurn persist identity prefers current-turn sessionId after sessionId rebind.


## TEST-MCP-TRIAGEREQ

### TEST-MCP-TRIAGEREQ-001

Seed TR-066, listTr returns it, getTr updateTr deleteTr succeed, createTr of TR-066 is rejected.

**Acceptance Criteria:**
- [ ] Seed TR-066, listTr returns it, getTr updateTr deleteTr succeed, createTr of TR-066 is rejected.


## TEST-MCP-TRIAGESCHEMA

### TEST-MCP-TRIAGESCHEMA-001

A fixture database missing the four agent header columns fails closed with pending-migration. Apply proofs: Sqlite MigrateAsync of 20260818205751_AddSessionLogTagsAndAgentSessionHeaders on a legacy SessionLogs table; SqlServer 20260818205807 captured Up() SQL on disposable LocalDB; Postgres 20260818205822 captured Up() SQL on disposable local PostgreSQL. After apply, sessionlog query with and without a text filter succeeds.

**Acceptance Criteria:**
- [ ] A fixture database missing the four agent header columns fails closed with pending-migration. After apply, sessionlog query with and without text filter succeeds.


## TEST-MCP-TRIAGESTORE

### TEST-MCP-TRIAGESTORE-001

SessionLogService tests cover identical actions no duplicate, session tags round-trip, replace missing requestId not found, canceled status round-trip, and superseded persist with None sentinels without 500.

**Acceptance Criteria:**
- [ ] SessionLogService tests cover identical actions no duplicate, session tags round-trip, replace missing requestId not found, canceled status round-trip, and superseded persist with None sentinels without 500.

### TEST-MCP-TRIAGESTORE-002

TriageService tests prove unreachable SQL fails within about 5 seconds with storage-unavailable, health liveness unchanged in contract, and no partial rows.

**Acceptance Criteria:**
- [ ] TriageService tests prove unreachable SQL fails within about 5 seconds with storage-unavailable, health liveness unchanged in contract, and no partial rows.

### TEST-MCP-TRIAGESTORE-003

ReplaceTurn of a missing requestId throws KeyNotFoundException / classified 404. It does not upsert a new turn and does not emit an untyped EF save.

**Acceptance Criteria:**
- [ ] ReplaceTurn of a missing requestId throws KeyNotFoundException / classified 404. It does not upsert a new turn and does not emit an untyped EF save.

### TEST-MCP-TRIAGESTORE-004

Turn status canceled and cancelled persist via submit and re-query with the same status.

**Acceptance Criteria:**
- [ ] Turn status canceled and cancelled persist via submit and re-query with the same status.

### TEST-MCP-TRIAGESTORE-005

SQLITE_BUSY and deadlock persistence failures classify as persistence_error retryable true with details.inner.

**Acceptance Criteria:**
- [ ] SQLITE_BUSY and deadlock persistence failures classify as persistence_error retryable true with details.inner.

### TEST-MCP-TRIAGESTORE-006

Superseded hook persist with omitted planFile/todoId writes None sentinels and status canceled.

**Acceptance Criteria:**
- [ ] Superseded hook persist with omitted planFile/todoId writes None sentinels and status canceled.

### TEST-MCP-TRIAGESTORE-007

Session-log SaveChanges and triage intake fail within about 5 seconds as backend_unavailable when storage is unreachable.

**Acceptance Criteria:**
- [ ] Session-log SaveChanges and triage intake fail within about 5 seconds as backend_unavailable when storage is unreachable.


## TEST-MCP-TRIAGETODO

### TEST-MCP-TRIAGETODO-001

TodoExecutionService SetTestPlanAsync succeeds when durable EXEC exists and execution-state row is missing. EfTodoService CreateAsync soft-deleted id revives or skips. Failed batch is retry-clean. Invalid dependsOn fails before insert.

**Acceptance Criteria:**
- [ ] TodoExecutionService SetTestPlanAsync succeeds when durable EXEC exists and execution-state row is missing. EfTodoService CreateAsync soft-deleted id revives or skips. Failed batch is retry-clean. Invalid dependsOn fails before insert.

### TEST-MCP-TRIAGETODO-002

GenerateNextTodoId skips same-workspace soft-deleted EXEC ids. CreateAsync of a soft-deleted id revives or skips instead of opaque UNIQUE. Invalid dependsOn fails before insert.

**Acceptance Criteria:**
- [ ] GenerateNextTodoId skips same-workspace soft-deleted EXEC ids. CreateAsync of a soft-deleted id revives or skips instead of opaque UNIQUE. Invalid dependsOn fails before insert.


## TEST-MCP-TRIM

### TEST-MCP-TRIM-001

ProcessRunnerDependencyTests verifies all five public runner types belong to QBrainAi.Common.AgentCli; QBAgent runtime dependency graph excludes QBrainAi.Services, QBrainAi.Storage and Entity Framework; Services type forwards preserve old qualified names. Existing mocked git/bash and full unit suites remain passing. Trim analysis records only the actual remaining client-side warnings, with no added suppression.

**Acceptance Criteria:**
- [ ] Runner implementation, options, interface, request and result reside in Common.AgentCli with unchanged namespaces and signatures.
- [ ] QBAgent dependency graph excludes server Services, Storage and EF assemblies.
- [ ] Services forwards all moved public types, and existing mock-backed process/tool unit tests remain green.
- [ ] Trim inventory is reduced from verified diagnostics only, with no new suppression or relaxed assertions.


## TEST-MCP-USECASE

### TEST-MCP-USECASE-001

Unit tests cover schema creation, workspace isolation, soft-delete hide, FR string FK link uniqueness, and handler CRUD/link behaviors with zero skips in the executed gate scope.


### TEST-MCP-USECASE-002

Controller unit tests for UseCasesController. Acceptance: Controller tests green 0 skip.


### TEST-MCP-USECASE-003

Diagram golden tests mermaid and plantuml. Acceptance: Mermaid sequenceDiagram; plantuml @startuml.


### TEST-MCP-USECASE-004

Client unit tests with live JSON shapes. Acceptance: Client UseCase filter green including coverage DTO.


### TEST-MCP-USECASE-005

Coverage query tests. Acceptance: Coverage gap tests green.


### TEST-MCP-USECASE-006

Migration apply empty and production-shaped. Acceptance: UseCaseMigrationApplyTests green 0 skip.


### TEST-MCP-USECASE-007

Audit emission on UC mutations. Acceptance: Audit tests green for create/update/delete/link.


### TEST-MCP-USECASE-008

UI asset REST-only tests. Acceptance: UseCaseUiAssetTests green.


### TEST-MCP-USECASE-009

Approval and product hooks tests. Acceptance: Expanded scope approval/product tests green.


### TEST-MCP-USECASE-010

Plugin-core usecase jest tests. Acceptance: usecase.test.ts green.


### TEST-MCP-USECASE-011

Deploy smoke after UpdateService. Acceptance: health, /usecases/, create/link/diagram/coverage smoke log green.


### TEST-MCP-USECASE-012

UML graph serialization goldens Mermaid schema v1 + PlantUML. Covers AC-013-*, AC-014-*, AC-T14-*.


### TEST-MCP-USECASE-013

Diagram graph CQRS/storage get put isolation soft-delete invalid audit. Covers AC-012-*, AC-T11-3, AC-T12-1, AC-T16-1.


### TEST-MCP-USECASE-014

Controller/client diagram-graph and kind=usecase export. Covers AC-T13-*, HTTP AC-012-5.


### TEST-MCP-USECASE-015

Canvas UI asset/contract tests palette canvas drag hooks REST-only. Covers AC-011-*, AC-T15-*.


### TEST-MCP-USECASE-016

Migration apply for graph storage. Covers AC-T11-1, AC-T11-2.


### TEST-MCP-USECASE-017

Adversarial Grok hostile validator + live canvas smoke claim pack.


### TEST-MCP-USECASE-018

For each fourteenth-review behavior, a consumer test and a real-service, native-provider, or adversarial test fail before production changes and pass afterward. SQLite, SQL Server LocalDB, healthy external PostgreSQL, requirements/wiki, repository root/process lifetime, marker/client/REST-MCP/workspace preflight, release build, build.ps1 Compile/Test/ValidateTraceability, trailer, migration, and evidence gates execute with zero failures and zero skips; aborted or timed-out hosts remain inconclusive failures.

**Acceptance Criteria:**
- [ ] Three provider tests prove Unicode dash values persist and replay as canonical ASCII identities and hashes.
- [ ] Real rollback-deletion and directory-creation junction swap tests prove external sentinels are never changed.
- [ ] Native physical-resolution tests prove finite cancellation and repeated-call worker stability, and SaveChangesAsync plus federation upsert exercise that native path.
- [ ] A Linux FIFO with no writer completes promptly with a classified non-regular-file rejection.
- [ ] SQLite probes intentionally diverge managed and native timeouts and handlers, cover pooling and non-pooling plus success/failure/cancellation/disposal/repeat paths, and prove exact restoration.
- [ ] SQLite pre-handle open cancellation, close/dispose races, repeated opens, and interrupt lifetime tests prove bounded completion with no leaked workers or handles.
- [ ] SQLite, SQL Server, and PostgreSQL classification tests inject real provider failures concurrent with cancellation and assert the original exception survives.
- [ ] A real no-environment external-artifact run passes all twenty inherited tests and a real descendant-held-pipe process is tree-killed within the drain bound.
- [ ] Focused RED artifacts precede production edits; every GREEN gate records exact passed, failed, skipped, outcome, and abort status.
- [ ] The final fourteenth evidence hash inventory has no missing, extra, duplicate, stale, or mismatched entry when independently verified.

### TEST-MCP-USECASE-019

For every fifteenth-review behavior, preserve a failing consumer test and failing real-service, kernel, provider, or adversarial test before production changes, then prove focused and cumulative GREEN with exact zero-failure, zero-skip, zero-abort, and zero-inconclusive accounting from C:-physical artifacts.

**Acceptance Criteria:**
- [ ] A real Linux rollback test recreates nested directories and files, validates contents and mode, and proves containment without catch-all exception swallowing.
- [ ] Native platform tests reproduce physical-identity cancellation timing gaps and blocking resolution, assert finite completion and stable worker or resource counts, and contain no silent returns.
- [ ] Linux-native SQLite blocking-open coverage runs where supported and every other platform runs an explicit applicable bounded-open contract with no silent return.
- [ ] A real kernel-wait coincidence test issues cancellation and then throws a distinct IOException or ObjectDisposedException; the exact original exception and message survive close and dispose races.
- [ ] With ContinuousIntegrationBuild=true and no MCP_REPOSITORY_ROOT, the true external seven-class suite passes exactly 20 of 20 and Agent Help passes exactly 18 of 18.
- [ ] All focused, affected-provider, SQLite, LocalDB, PostgreSQL, BDPv4 unit, build.ps1, 12-project Release, repository, harness, and EOL gates report exact parsed zero-failure and zero-skip outcomes.
- [ ] The final fifteenth receipt maps all seven current and ten prior findings to fixes, tests, and results; records prior deterministic 13/20 and Agent Help 8/18 failures; and passes independent inventory and command-output verification.

### TEST-MCP-USECASE-020

For each sixteenth-review finding, preserve a failing consumer-facing test and a failing real operating-system, mount, provider, process, or evidence-boundary test before production changes, then prove focused and cumulative GREEN from C:-physical artifacts with exact zero-failure, zero-skip, zero-abort, zero-inconclusive, and expected-minimum accounting.

**Acceptance Criteria:**
- [ ] Windows and native Linux tests reproduce identity cancellation timing, alias-to-unsafe-mount and replacement races, failed cancellation cleanup, and leaked-worker accounting; public completion is bounded and workers remain observable until actual exit.
- [ ] Native Linux/FUSE tests route a local safe-path symlink or equivalent physical alias into a delayed mount and exercise replacement timing for SQLite and identity resolution, proving finite public completion plus exact worker and handle lifecycle.
- [ ] Mocked PostgreSQL contract tests and a fresh PostgreSQL statement-timeout race distinguish independent server 57014 from a genuinely caller-triggered cancel while a caller token is concurrently cancelled.
- [ ] Platform test discovery and inventory tests prove the exact applicable Windows and Linux/FUSE/non-root cases executed; source-inspection fallbacks, silent returns, skips, aborts, inconclusive results, and below-minimum totals fail the gate.
- [ ] Containment alias-swap read and write loops each prove at least one successful contained operation plus no escape or corruption, and deterministic all-rejected doubles fail the success requirement.
- [ ] A fast native or managed Windows helper spawns a descendant before ordinary post-start assignment could run; timeout and cancellation evidence proves the immediate descendant is captured and terminated, with finite non-Windows process-group regression coverage.
- [ ] Final evidence supersedes the rejected review, supplies exact invocations or a complete command ledger for every mapped cell, retests the immutable final candidate after its last content/evidence commit, and independently verifies reviewed SHA, hashes, mappings, classifications, and TRX totals.
- [ ] Focused RED and GREEN, external deterministic 20/20, Agent Help 18/18, SQLite, LocalDB, fresh PostgreSQL, full BDPv4, build.ps1 Compile/Test/ValidateTraceability, exact-final-HEAD 12-project Release, repository/history/harness/EOL, cleanup, and all seven-current plus ten-prior maps pass exactly as required.
- [ ] A generated-migration inventory proves the exact 23 historical SQL Server OPENJSON backfills remain byte-immutable and the test-only command interceptor scopes bounded plans to that inventory; a real LocalDB provider run completes within the finite 300-second allowance, preserves values, and leaves no database remnant.
- [ ] Consumer and real Windows boundary tests persist and read acceptance criteria with opaque ws:test-style workspace identifiers without native path errors, while existing rooted-path cancellation, alias, and mount tests continue to require physical resolution.

### TEST-MCP-USECASE-021

Prove identity-preserving actor, flow, and step editing through discriminating independent fakes before production, then bind the same assertions to CQRS, REST, client, MCP, persistence, and authenticated readback.

**Acceptance Criteria:**
- [ ] Before production edits, contract tests pass against correct independent fake editor responses and prove inside the passing harness that wrong IDs, parent IDs, fields, and mutation counts are rejected.
- [ ] The same contract cases and assertions pass against the real CQRS handlers for actor, flow, and step updates, including validation, missing, cross-workspace, and parent-mismatch cases.
- [ ] Controller tests prove the three update routes and classified 400/404 responses; typed-client tests prove HTTP methods, paths, payloads, cancellation, and response deserialization; MCP-tool tests prove dispatcher inputs and serialized results.
- [ ] A persistence test proves IDs and row counts are unchanged, aggregate approval/version and unrelated data are unchanged, UpdatedAtUtc advances, and authenticated readback returns the edited values.
- [ ] Focused tests, the full applicable unit suite, Compile, and ValidateTraceability complete with zero failures and zero skips before deployment.


## TEST-MCP-VERIFYPOLICY

### TEST-MCP-VERIFYPOLICY-001

Prove exact argv/selectors round-trip, deterministic challenge-independent digest, key rotation, tamper/wrong-workspace/replayed-challenge rejection, malformed fields and escaping paths rejection. Exercise server configuration selection, updated policy reads, unavailable/ambiguous config, anonymous-token refusal including explicit workspace routing, and actual typed HTTP client decoding. Verify REPL and Node plugin consumers propagate typed failures and never accept unsigned or cross-workspace data.



## TEST-MCP-VERIFYWRAP

### TEST-MCP-VERIFYWRAP-001

Pester proves code-verify maps disk-full IOException to a typed status and returns within the documented timeout after a childless hang path. Validates TR-MCP-VERIFYWRAP-001 / BUG-TRIAGE-125 / BUG-TRIAGE-130.

**Acceptance Criteria:**
- [ ] Named tests cover TEST-MCP-VERIFYWRAP-001 acceptance criteria


## TEST-MCP-WIKIEXPORT

### TEST-MCP-WIKIEXPORT-001

Tests must cover docs/wiki.yaml loading, validation, renderer output, service integration, unchanged default behavior, and BDPv4 traceability for configured GitHub and Azure wiki exports.

**Acceptance Criteria:**
- [x] Loader tests cover valid schema, absent optional home template, invalid schema, duplicate ids, duplicate targets, bad platforms, missing source files, invalid generated sources, path traversal, and navigation references to unknown or duplicated documents.
- [x] Service tests prove no docs/wiki.yaml preserves current GitHub and Azure wiki output.
- [x] Export tests prove configured workspace Markdown and generated sources are emitted to eligible GitHub and Azure folders with correct platform filtering.
- [x] Navigation tests prove GitHub _Sidebar.md and Azure .order files follow the configured tree including nested sections.
- [x] Home tests prove template token replacement and default navigation-derived home rendering.
- [x] Invalid configuration tests prove no existing export files are modified on validation failure.
- [x] Build guidance or traceability tests prove generated manifests include configured documents and preserve required requirements documents when declared.
- [ ] An optional workspace Markdown footer template supplies exactly one visible footer per exported content page, including generated, static, DocFX and group pages. GitHub uses its managed footer and the legacy format renders it inline. Sidecars and non-page assets are preserved. The shipped default credits QBrain and links to https://github.com/sharpninja/McpServer.
- [ ] An absent footer setting preserves the legacy layout and uses the QBrain attribution in the GitHub footer. A configured missing, empty, non-Markdown, escaping, or delimiter-conflicting template fails before any export file changes.
- [ ] Repeated exports produce one footer without changing inputs, publication Home keeps the footer after documentation links, and wiki imports preserve canonical records, acceptance criteria and mappings even when footer text resembles requirement content.
- [ ] When enabled, deterministic, case-insensitive grouping is based on whole leading ID segments before the first digit-leading segment within each requirement kind. At least two distinct IDs are required. Invalid prefixes and singletons remain on canonical pages.
- [ ] Each qualifying group has one safe read-only child page per eligible platform, one parent link and a link back. Canonical parent filenames, original member records and existing anchors are retained.
- [ ] Manifests, navigation, ZIP and cleanup consume the same platform inventory. Collisions fail before writes and repeat exports remove obsolete group pages and links. Absent or disabled grouping preserves the existing layout.
- [ ] Group pages render full typed member records and criteria with the same mapping context as the parent. Group artifacts never supply imported requirements or affect source selection when canonical inputs and timestamps are unchanged.

### TEST-MCP-WIKIEXPORT-002

Tests must prove marker generation creates a valid default docs/wiki.yaml, preserves existing configs, and keeps marker generation behavior intact.

**Acceptance Criteria:**
- [x] A marker write in a workspace without docs/wiki.yaml creates docs/wiki.yaml and the marker file.
- [x] The generated docs/wiki.yaml deserializes to an object with schema mcp-wiki-export/v1, six declared generated documents, and navigation references covering every document once.
- [x] A marker write in a workspace with an existing docs/wiki.yaml preserves the exact existing content.
- [x] Focused marker and wiki export tests pass with zero failures and zero skips.

### TEST-MCP-WIKIEXPORT-003

WikiExport_WithoutDumpFlag_UnchangedBehavior; WikiExport_WithDumpFlag_WritesVersionedJsonKeyedByWorkspace; Dump_ContainsTodoRowsAndRequirementLinksMatchingStore; Dump_Sha256_MatchesCanonicalUtf8Json; DumpPolicyRegistry_CoversEveryCurrentDbSetExactlyOnce; Dump_SecretSentinels_RedactedAcrossScalarNestedAndEncodedPayloads; Dump_Diagnostics_NeverEchoSecretValue; Dump_ExcludesUnrelatedWorkspaceAndGlobalSecrets; Dump_FinalByteHash_VerifiesAfterRedaction; Dump_RelationshipsRemainLosslessExceptDeclaredRedactedText; Import_SourceOwnedProduct_RemapOwnerToDestination; Import_SharedProductMissing_RequiresSharedProductMapping; Import_SharedProductEquivalent_ReusesAuthorizedDestinationProduct; Dump_ForeignOwnedProduct_ExportsOnlySourceWorkspaceMembership.

**Acceptance Criteria:**
- [x] Named tests exist: WikiExport_WithoutDumpFlag_UnchangedBehavior; WikiExport_WithDumpFlag_WritesVersionedJsonKeyedByWorkspace; Dump_ContainsTodoRowsAndRequirementLinksMatchingStore; Dump_Sha256_MatchesCanonicalUtf8Json. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WikiDumpG6OverlayTests.cs; G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Named tests exist: WikiExport_WithoutDumpFlag_UnchangedBehavior; WikiExport_WithDumpFlag_WritesVersionedJsonKeyedByWorkspace; Dump_ContainsTodoRowsAndRequirementLinksMatchingStore; Dump_Sha256_MatchesCanonicalUtf8Json; DumpPolicyRegistry_CoversEveryCurrentDbSetExactlyOnce; Dump_SecretSentinels_RedactedAcrossScalarNestedAndEncodedPayloads; Dump_Diagnostics_NeverEchoSecretValue; Dump_ExcludesUnrelatedWorkspaceAndGlobalSecrets; Dump_FinalByteHash_VerifiesAfterRedaction; Dump_RelationshipsRemainLosslessExceptDeclaredRedactedText; Import_SourceOwnedProduct_RemapOwnerToDestination; Import_SharedProductMissing_RequiresSharedProductMapping; Import_SharedProductEquivalent_ReusesAuthorizedDestinationProduct; Dump_ForeignOwnedProduct_ExportsOnlySourceWorkspaceMembership. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WikiDumpG6OverlayTests.cs; G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-MCP-WIKIEXPORT-004

AddWorkspace_DumpParam_HydratesTodosFromDumpNotTodoYaml; Import_OperationalColumnsContainOnlyDestinationIdsAndPaths; Import_MalformedDump_VersionMismatch_MissingTables_UnsafePath_Rejected; Import_IdempotentReimport_NoDuplicateTodos. Import_ImmutableSourceProvenancePreservesOriginalIdentity; Import_ReplayableFederationAgentTriageHandoffRows_AreInertAfterRestart; Import_CredentialedFeatures_RequireDestinationReconfiguration; Import_RelationshipsAndEntityMaps_AreComplete; AddWorkspace_DumpReplay_CheckedBeforeDuplicateRegistration; Import_RegistrationAndHydration_CommitInOneTransaction; Import_PreCommitFailureOrCancellation_RollsBackWorkspaceAndRows; Import_PostCommitProjectionInitOrStartFailure_IsRecoverable; Import_CancelAfterCommit_LeavesPendingActivation; Import_ExistingRepositoryCheckout_PreservesGitAndSourceFiles; Import_ActivatedReplay_DoesNotReapplyFreshFilesystemPreconditions; Import_ServiceOwnedPathConflict_PrecommitDiagnosticOrRecoverableActivationFailure; Import_UnknownExistingMarker_IsNeverReplaced; Import_ConcurrentSameDump_SingleCommitAndReplayReceipt; Import_ConflictingDump_RejectsWithoutPartialHydration.

**Acceptance Criteria:**
- [x] Named tests exist: AddWorkspace_DumpParam_HydratesTodosFromDumpNotTodoYaml; Import_OperationalColumnsContainOnlyDestinationIdsAndPaths; Import_MalformedDump_VersionMismatch_MissingTables_UnsafePath_Rejected; Import_IdempotentReimport_NoDuplicateTodos. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WikiDumpG6OverlayTests.cs; G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)
- [x] Named tests exist: AddWorkspace_DumpParam_HydratesTodosFromDumpNotTodoYaml; Import_OperationalColumnsContainOnlyDestinationIdsAndPaths; Import_MalformedDump_VersionMismatch_MissingTables_UnsafePath_Rejected; Import_IdempotentReimport_NoDuplicateTodos. Import_ImmutableSourceProvenancePreservesOriginalIdentity; Import_ReplayableFederationAgentTriageHandoffRows_AreInertAfterRestart; Import_CredentialedFeatures_RequireDestinationReconfiguration; Import_RelationshipsAndEntityMaps_AreComplete; AddWorkspace_DumpReplay_CheckedBeforeDuplicateRegistration; Import_RegistrationAndHydration_CommitInOneTransaction; Import_PreCommitFailureOrCancellation_RollsBackWorkspaceAndRows; Import_PostCommitProjectionInitOrStartFailure_IsRecoverable; Import_CancelAfterCommit_LeavesPendingActivation; Import_ExistingRepositoryCheckout_PreservesGitAndSourceFiles; Import_ActivatedReplay_DoesNotReapplyFreshFilesystemPreconditions; Import_ServiceOwnedPathConflict_PrecommitDiagnosticOrRecoverableActivationFailure; Import_UnknownExistingMarker_IsNeverReplaced; Import_ConcurrentSameDump_SingleCommitAndReplayReceipt; Import_ConflictingDump_RejectsWithoutPartialHydration. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WikiDumpG6OverlayTests.cs; G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)

### TEST-MCP-WIKIEXPORT-005

TodoYaml_NotSourceOfTruth_WhenDumpPresent; TodoYaml_Cleanup_ArchivesWithEvidence_NoSilentDelete; DumpAndTodoYaml_Conflict_DumpWins_DiagnosticNamesBoth.

**Acceptance Criteria:**
- [x] Named tests exist: TodoYaml_NotSourceOfTruth_WhenDumpPresent; TodoYaml_Cleanup_ArchivesWithEvidence_NoSilentDelete; DumpAndTodoYaml_Conflict_DumpWins_DiagnosticNamesBoth. (evidence: tests/McpServer.Support.Mcp.Tests/Services/WikiDumpG6OverlayTests.cs; G8 SHA-256 B652C283B446F2B82832665499811741B71F3C63D29F56E30181158829C596A6)


## TEST-MCP-XAGENT

### TEST-MCP-XAGENT-001

Pester proves CompleteTurn refuses a GrokCode/ClaudeCode sessionId on a Codex current-turn and still completes a same-agent sessionId rotation without Submit 500. Validates TR-MCP-XAGENT-001 / BUG-TRIAGE-106 / BUG-TRIAGE-142.

**Acceptance Criteria:**
- [ ] Named tests cover TEST-MCP-XAGENT-001 acceptance criteria


## TEST-QB

### TEST-QB-001

AC-QB-REGISTERS-BUNDLED-PLUGIN-WITHOUT-USER-ENABLEMENT: Startup automatically registers required tools, skills, and lifecycle capabilities without install/enablement prompts. TEST-QB-001: registers_bundled_plugin_without_user_enablement. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-REGISTERS-BUNDLED-PLUGIN-WITHOUT-USER-ENABLEMENT: Startup automatically registers required tools, skills, and lifecycle capabilities without install/enablement prompts. TEST-QB-001: registers_bundled_plugin_without_user_enablement. TDD: P1.

### TEST-QB-002

AC-QB-REJECTS-REQUIRED-PLUGIN-DISABLE-AND-SHADOW-ATTEMPTS: Settings, flags, environment variables, tool filters, and same-name optional contributions cannot disable/replace required capabilities. The named test covers every enumerated bypass surface, optional hook input rewrites and provider-executed tools: only final authorized arguments execute; an adapter with unobservable execution is rejected unless tool execution is verifiably disabled. TEST-QB-002: rejects_required_plugin_disable_and_shadow_attempts. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-REJECTS-REQUIRED-PLUGIN-DISABLE-AND-SHADOW-ATTEMPTS: Settings, flags, environment variables, tool filters, and same-name optional contributions cannot disable/replace required capabilities. The named test covers every enumerated bypass surface, optional hook input rewrites and provider-executed tools: only final authorized arguments execute; an adapter with unobservable execution is rejected unless tool execution is verifiably disabled. TEST-QB-002: rejects_required_plugin_disable_and_shadow_attempts. TDD: P1.

### TEST-QB-003

AC-QB-BLOCKS-EXECUTION-WHEN-REQUIRED-PLUGIN-IS-UNUSABLE: Missing, incompatible, incomplete, or invalid plugin assets block ordinary execution before the first model request. Pin, signed ClineQb entry, asset digest and host-platform compatibility must agree. Missing runtime prerequisites for a non-triggered skill do not block unrelated work; triggering that skill without its prerequisite blocks that workflow with an actionable diagnostic. TEST-QB-003: blocks_execution_when_required_plugin_is_unusable. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-BLOCKS-EXECUTION-WHEN-REQUIRED-PLUGIN-IS-UNUSABLE: Missing, incompatible, incomplete, or invalid plugin assets block ordinary execution before the first model request. Pin, signed ClineQb entry, asset digest and host-platform compatibility must agree. Missing runtime prerequisites for a non-triggered skill do not block unrelated work; triggering that skill without its prerequisite blocks that workflow with an actionable diagnostic. TEST-QB-003: blocks_execution_when_required_plugin_is_unusable. TDD: P1.

### TEST-QB-004

AC-QB-FAILS-CLOSED-ON-WORKSPACE-TRUST-FAILURE: Signature/nonce/health/auth failures block ordinary execution without unauthorized further probing or ungoverned fallback. TEST-QB-004: fails_closed_on_workspace_trust_failure. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-FAILS-CLOSED-ON-WORKSPACE-TRUST-FAILURE: Signature/nonce/health/auth failures block ordinary execution without unauthorized further probing or ungoverned fallback. TEST-QB-004: fails_closed_on_workspace_trust_failure. TDD: P1.

### TEST-QB-005

AC-QB-ISOLATES-CONCURRENT-WORKSPACE-AND-SESSION-CONTEXTS: Concurrent workspaces/sessions retain separate endpoints, credentials, session linkage, and request IDs. Steering, delayed callbacks, replay, resume and clear/end preserve the captured workspace, agent, MCP session, request and event attribution. With multiple delivered open turns an implicit write is request_ambiguous; a foreign request is request_unknown. A mint-only request is not an implicit write target; explicit valid targeting still works without canceling another open turn. TEST-QB-005: isolates_concurrent_workspace_and_session_contexts. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-ISOLATES-CONCURRENT-WORKSPACE-AND-SESSION-CONTEXTS: Concurrent workspaces/sessions retain separate endpoints, credentials, session linkage, and request IDs. Steering, delayed callbacks, replay, resume and clear/end preserve the captured workspace, agent, MCP session, request and event attribution. With multiple delivered open turns an implicit write is request_ambiguous; a foreign request is request_unknown. A mint-only request is not an implicit write target; explicit valid targeting still works without canceling another open turn. TEST-QB-005: isolates_concurrent_workspace_and_session_contexts. TDD: P1.

### TEST-QB-006

AC-QB-PRESERVES-REQUIRED-GUIDANCE-AND-REJECTS-FALSE-EMPTY-RESULTS: Required skills/guidance precede work and survive requests/compaction; unavailable guidance is not false successful emptiness. Assert the complete pinned skill inventory, memory descriptor output and effective requirements in actual provider requests after prompt replacement, rebuild and compaction; successful empty memory alone permits None. Marker/bootstrap prompt text is absent, and unrelated skills do not execute automatically. TEST-QB-006: preserves_required_guidance_and_rejects_false_empty_results. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-PRESERVES-REQUIRED-GUIDANCE-AND-REJECTS-FALSE-EMPTY-RESULTS: Required skills/guidance precede work and survive requests/compaction; unavailable guidance is not false successful emptiness. Assert the complete pinned skill inventory, memory descriptor output and effective requirements in actual provider requests after prompt replacement, rebuild and compaction; successful empty memory alone permits None. Marker/bootstrap prompt text is absent, and unrelated skills do not execute automatically. TEST-QB-006: preserves_required_guidance_and_rejects_false_empty_results. TDD: P1.

### TEST-QB-007

AC-QB-OPENS-LINKED-REQUEST-TURN-BEFORE-AGENT-WORK: Every actual user request opens a linked turn with the full request text before agent work, using a deterministic provisional title derived from the request that is never empty and never the literal User prompt; before completion the turn carries a summary title meeting completion obligation (d). TEST-QB-007: opens_linked_request_turn_before_agent_work. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-OPENS-LINKED-REQUEST-TURN-BEFORE-AGENT-WORK: Every actual user request opens a linked turn with the full request text before agent work, using a deterministic provisional title derived from the request that is never empty and never the literal User prompt; before completion the turn carries a summary title meeting completion obligation (d). TEST-QB-007: opens_linked_request_turn_before_agent_work. TDD: P1.

### TEST-QB-008

AC-QB-RECORDS-ORDERED-ACTIONS-AND-SEPARATE-DECISIONS: Outcomes/errors/cancellation/decisions retain status, ordering, and separate action/decision classification. tool_execution is emitted only after the server/REPL/plugin taxonomy prerequisite is verified. One explicit decision has the same identity and conclusion in designDecisions, decision dialog and design_decision action after replay; tool activity alone does not invent a decision. Out-of-order acknowledgments cannot reorder stored events or transfer a canceled/terminal turn outcome to another request. TEST-QB-008: records_ordered_actions_and_separate_decisions. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-RECORDS-ORDERED-ACTIONS-AND-SEPARATE-DECISIONS: Outcomes/errors/cancellation/decisions retain status, ordering, and separate action/decision classification. tool_execution is emitted only after the server/REPL/plugin taxonomy prerequisite is verified. One explicit decision has the same identity and conclusion in designDecisions, decision dialog and design_decision action after replay; tool activity alone does not invent a decision. Out-of-order acknowledgments cannot reorder stored events or transfer a canceled/terminal turn outcome to another request. TEST-QB-008: records_ordered_actions_and_separate_decisions. TDD: P1.

### TEST-QB-009

AC-QB-DISTINGUISHES-CONFIRMED-AUDIT-FROM-PENDING-RECOVERY: Pending/synthetic acknowledgments are not confirmed persistence; recovery retains records and avoids duplicate application. Crash/restart at capture, pending-to-minted rebinding, submission, server commit, receipt handling and retirement retains immutable event identity, payload and per-turn order. At-least-once replay applies one logical event and never changes its request attribution. Confirmed and verified-unchanged receipts require matching root identities, event/payload and positive committed revision; duplicate requestIds and identical resubmission follow the agreed C3 outcomes. Alias recovery survives clear/restart and is not forgotten before durable consumer acknowledgment. Queued, rejected, lost, quarantined or retry-capped mandatory evidence remains visible and blocks successful completion; an empty queue cannot erase a retained rejection. TEST-QB-009: distinguishes_confirmed_audit_from_pending_recovery. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-DISTINGUISHES-CONFIRMED-AUDIT-FROM-PENDING-RECOVERY: Pending/synthetic acknowledgments are not confirmed persistence; recovery retains records and avoids duplicate application. Crash/restart at capture, pending-to-minted rebinding, submission, server commit, receipt handling and retirement retains immutable event identity, payload and per-turn order. At-least-once replay applies one logical event and never changes its request attribution. Confirmed and verified-unchanged receipts require matching root identities, event/payload and positive committed revision; duplicate requestIds and identical resubmission follow the agreed C3 outcomes. Alias recovery survives clear/restart and is not forgotten before durable consumer acknowledgment. Queued, rejected, lost, quarantined or retry-capped mandatory evidence remains visible and blocks successful completion; an empty queue cannot erase a retained rejection. TEST-QB-009: distinguishes_confirmed_audit_from_pending_recovery. TDD: P1.

### TEST-QB-010

AC-QB-GATES-ALL-SUCCESSFUL-COMPLETION-PATHS: Successful final-answer payloads/success events remain withheld until required checks pass; blocked or incomplete diagnostics remain deliverable without claiming success. Test successful, correctable-incomplete and infrastructure-blocked outcomes through each final-delivery path. A corrected final attempt uses the same open request and only succeeds after every applicable obligation is verified; unchanged incomplete attempts stop at the existing bounded limit. Infrastructure failure exposes supported recovery without allowing ordinary work or discarding audit evidence. TEST-QB-010: gates_all_successful_completion_paths. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-GATES-ALL-SUCCESSFUL-COMPLETION-PATHS: Successful final-answer payloads/success events remain withheld until required checks pass; blocked or incomplete diagnostics remain deliverable without claiming success. Test successful, correctable-incomplete and infrastructure-blocked outcomes through each final-delivery path. A corrected final attempt uses the same open request and only succeeds after every applicable obligation is verified; unchanged incomplete attempts stop at the existing bounded limit. Infrastructure failure exposes supported recovery without allowing ordinary work or discarding audit evidence. TEST-QB-010: gates_all_successful_completion_paths. TDD: P1.

### TEST-QB-011

AC-QB-BLOCKS-COMPLETION-ON-FAILED-MISSING-OR-STALE-VERIFICATION: Code/doc edits and command-made changes invalidate stale evidence; failed/missing applicable checks block completion. The signed policy selects every applicable runner from package ownership and dependency scope, including non-sdk VS Code suites, all distinct desktop runners and required native checks. Evidence binds policy digest and pre/post source fingerprints; changes during verification invalidate it. Ignored receipt churn alone does not invalidate source evidence. Baseline failures, blocked chains and required platform/credential cases remain explicit blockers until resolved or changed by an operator decision. TEST-QB-011: blocks_completion_on_failed_missing_or_stale_verification. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-BLOCKS-COMPLETION-ON-FAILED-MISSING-OR-STALE-VERIFICATION: Code/doc edits and command-made changes invalidate stale evidence; failed/missing applicable checks block completion. The signed policy selects every applicable runner from package ownership and dependency scope, including non-sdk VS Code suites, all distinct desktop runners and required native checks. Evidence binds policy digest and pre/post source fingerprints; changes during verification invalidate it. Ignored receipt churn alone does not invalidate source evidence. Baseline failures, blocked chains and required platform/credential cases remain explicit blockers until resolved or changed by an operator decision. TEST-QB-011: blocks_completion_on_failed_missing_or_stale_verification. TDD: P1.

### TEST-QB-012

AC-QB-CLASSIFIES-OPERATIONS-AND-GATES-PHASE-CLOSURE-ON-VERIFIED-HV-RECEIPT: A host-owned classifier derives phaseId and phaseClosing from trusted governed TODO/task mutations and MCP records, never model prose. It classifies operationClass from that trusted state plus source fingerprints: any working-tree content change within the verification-policy scope is development, whether made by an edit tool or command; administrative turns have unchanged source contents and only TODO, requirement or session-record effects. Administrative turns carry no verification or HV obligation; development turns complete only after required verification passes for the current fingerprint; a mutation completing a task or setting done: true on a TODO listed as phase-gated by the signed workspace verification policy is rejected without a valid HV receipt; for this workspace the policy lists QB-AGENT-001 tasks prefixed P1: through P5: and Final:, and done: true on QB-AGENT-001; TODOs without a phase-gate entry carry no HV obligation. The named test rejects forged reviewer/root identities, model-selected phase selectors, partial or missing verdict persistence, absent scores and every sub-98 value without rounding; it accepts valid lexical scores only under the agreed lossless numeric contract. Canonical task readback must match the attempted phase transition and current verified plan/base/head; read failure or mismatch leaves that transition pending. Administrative reconciliation never satisfies a product AC or silently closes a phase. TEST-QB-012: classifies_operations_and_gates_phase_closure_on_verified_hv_receipt (administrative, development, valid receipt, forged receipt, stale receipt). TDD: P1. Valid receipt: read back through the supported plugin from a completed MCP turn whose session agent identity is the configured reviewer identity (ClaudeCode), not the host identity; its stored verdict records OverallVerdict AGREE, accuracy and completeness >=98, and plan hash, base SHA and head SHA equal to the closing state. The host binds model-facing session tools to its own agentIdentity and sessionId; tool arguments cannot set agent, sourceType or sessionId. An administrator or unrestricted user-authorized shell with the raw marker key can bypass the application and forge server records; this on-disk credential bypass is outside the application-level guarantee and is documented as a limit under AC-QB-CHECKS-DOCUMENTED-COMMANDS-DEFAULTS-AND-CONTRACTS.

**Acceptance Criteria:**
- [ ] AC-QB-CLASSIFIES-OPERATIONS-AND-GATES-PHASE-CLOSURE-ON-VERIFIED-HV-RECEIPT: A host-owned classifier derives phaseId and phaseClosing from trusted governed TODO/task mutations and MCP records, never model prose. It classifies operationClass from that trusted state plus source fingerprints: any working-tree content change within the verification-policy scope is development, whether made by an edit tool or command; administrative turns have unchanged source contents and only TODO, requirement or session-record effects. Administrative turns carry no verification or HV obligation; development turns complete only after required verification passes for the current fingerprint; a mutation completing a task or setting done: true on a TODO listed as phase-gated by the signed workspace verification policy is rejected without a valid HV receipt; for this workspace the policy lists QB-AGENT-001 tasks prefixed P1: through P5: and Final:, and done: true on QB-AGENT-001; TODOs without a phase-gate entry carry no HV obligation. The named test rejects forged reviewer/root identities, model-selected phase selectors, partial or missing verdict persistence, absent scores and every sub-98 value without rounding; it accepts valid lexical scores only under the agreed lossless numeric contract. Canonical task readback must match the attempted phase transition and current verified plan/base/head; read failure or mismatch leaves that transition pending. Administrative reconciliation never satisfies a product AC or silently closes a phase. TEST-QB-012: classifies_operations_and_gates_phase_closure_on_verified_hv_receipt (administrative, development, valid receipt, forged receipt, stale receipt). TDD: P1. Valid receipt: read back through the supported plugin from a completed MCP turn whose session agent identity is the configured reviewer identity (ClaudeCode), not the host identity; its stored verdict records OverallVerdict AGREE, accuracy and completeness >=98, and plan hash, base SHA and head SHA equal to the closing state. The host binds model-facing session tools to its own agentIdentity and sessionId; tool arguments cannot set agent, sourceType or sessionId. An administrator or unrestricted user-authorized shell with the raw marker key can bypass the application and forge server records; this on-disk credential bypass is outside the application-level guarantee and is documented as a limit under AC-QB-CHECKS-DOCUMENTED-COMMANDS-DEFAULTS-AND-CONTRACTS.

### TEST-QB-013

AC-QB-REQUIRES-GOVERNANCE-ACROSS-APPLICATION-ENTRYPOINTS: All CLI modes, VS Code, desktop, hub, schedules/connectors, and agent examples cannot construct an ungoverned agent. Cover the complete named host/example inventory and every start, fork, restore, message, schedule, connector, delegate and self-invocation path, including initialization before the first chat. Required governance is installed before any auto-running entry module can create an agent; shipped self-invocation uses the governed executable and cannot escape through PATH or upstream environment overrides. TEST-QB-013: requires_governance_across_application_entrypoints. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-REQUIRES-GOVERNANCE-ACROSS-APPLICATION-ENTRYPOINTS: All CLI modes, VS Code, desktop, hub, schedules/connectors, and agent examples cannot construct an ungoverned agent. Cover the complete named host/example inventory and every start, fork, restore, message, schedule, connector, delegate and self-invocation path, including initialization before the first chat. Required governance is installed before any auto-running entry module can create an agent; shipped self-invocation uses the governed executable and cannot escape through PATH or upstream environment overrides. TEST-QB-013: requires_governance_across_application_entrypoints. TDD: P1.

### TEST-QB-014

AC-QB-PRESERVES-GOVERNANCE-THROUGH-REBUILD-AND-DELEGATION: Resume/mode changes/rebuilding/subagents/teams preserve mandatory policy and isolated lifecycle state. TEST-QB-014: preserves_governance_through_rebuild_and_delegation. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-PRESERVES-GOVERNANCE-THROUGH-REBUILD-AND-DELEGATION: Resume/mode changes/rebuilding/subagents/teams preserve mandatory policy and isolated lifecycle state. TEST-QB-014: preserves_governance_through_rebuild_and_delegation. TDD: P1.

### TEST-QB-015

AC-QB-REJECTS-REMOTE-HOSTS-WITHOUT-REQUIRED-POLICY: Incompatible remote hosts are refused; no ungoverned fallback. An identity or policy-digest mismatch refuses attachment without retiring, modifying or reusing the other daemon, including during reconnect and build changes. Compatible connection still passes through the same trust and lifecycle checks. TEST-QB-015: rejects_remote_hosts_without_required_policy. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-REJECTS-REMOTE-HOSTS-WITHOUT-REQUIRED-POLICY: Incompatible remote hosts are refused; no ungoverned fallback. An identity or policy-digest mismatch refuses attachment without retiring, modifying or reusing the other daemon, including during reconnect and build changes. Compatible connection still passes through the same trust and lifecycle checks. TEST-QB-015: rejects_remote_hosts_without_required_policy. TDD: P1.

### TEST-QB-016

AC-QB-MAKES-NO-PROHIBITED-CLINE-SERVICE-REQUESTS: Startup/settings/work/resume/reconnect/refresh make zero prohibited Cline Cloud/control/telemetry requests, including with old credentials/caches. Exercise process networking, webview/browser initialization, native updater and background callbacks from fresh and legacy configurations on every shipped host. Seed excluded credentials/caches and prove zero prohibited traffic without deleting or migrating upstream files; permitted direct-provider traffic is distinguishable from prohibited service traffic. TEST-QB-016: makes_no_prohibited_cline_service_requests. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-MAKES-NO-PROHIBITED-CLINE-SERVICE-REQUESTS: Startup/settings/work/resume/reconnect/refresh make zero prohibited Cline Cloud/control/telemetry requests, including with old credentials/caches. Exercise process networking, webview/browser initialization, native updater and background callbacks from fresh and legacy configurations on every shipped host. Seed excluded credentials/caches and prove zero prohibited traffic without deleting or migrating upstream files; permitted direct-provider traffic is distinguishable from prohibited service traffic. TEST-QB-016: makes_no_prohibited_cline_service_requests. TDD: P1.

### TEST-QB-017

AC-QB-REJECTS-CLINE-CLOUD-EXECUTION-AND-CONTROL-PATHS: Hosted inference/cloud agents/account dependencies/remote config/feature flags/uploads cannot be re-enabled by settings/fallback. TEST-QB-017: rejects_cline_cloud_execution_and_control_paths. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-REJECTS-CLINE-CLOUD-EXECUTION-AND-CONTROL-PATHS: Hosted inference/cloud agents/account dependencies/remote config/feature flags/uploads cannot be re-enabled by settings/fallback. TEST-QB-017: rejects_cline_cloud_execution_and_control_paths. TDD: P1.

### TEST-QB-018

AC-QB-RUNS-PERMITTED-EXECUTION-WITHOUT-CLINE-ACCOUNT: Local hub, direct providers, compatible self-controlled remote hosts work without a Cline account. Include positive authenticated direct-provider execution, configured proxy use and compatible hub/remote operation; missing or invalid direct-provider credentials produce an actionable failure, never a Cline account fallback or silent provider substitution. TEST-QB-018: runs_permitted_execution_without_cline_account. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-RUNS-PERMITTED-EXECUTION-WITHOUT-CLINE-ACCOUNT: Local hub, direct providers, compatible self-controlled remote hosts work without a Cline account. Include positive authenticated direct-provider execution, configured proxy use and compatible hub/remote operation; missing or invalid direct-provider credentials produce an actionable failure, never a Cline account fallback or silent provider substitution. TEST-QB-018: runs_permitted_execution_without_cline_account. TDD: P1.

### TEST-QB-019

AC-QB-READS-THE-EXPLICITLY-LINKED-MCP-SESSION: Inspect the active conversation's linked MCP session, not the latest unrelated session or chat transcript. TEST-QB-019: reads_the_explicitly_linked_mcp_session. TDD: P2.

**Acceptance Criteria:**
- [ ] AC-QB-READS-THE-EXPLICITLY-LINKED-MCP-SESSION: Inspect the active conversation's linked MCP session, not the latest unrelated session or chat transcript. TEST-QB-019: reads_the_explicitly_linked_mcp_session. TDD: P2.

### TEST-QB-020

AC-QB-PROJECTS-COMPLETE-SESSION-LOG-DETAILS: Model includes IDs/titles/statuses/interpretation/response/actions/decisions/dialog and confirmed versus pending persistence. The full projection also retains requestClass, agentReview, hostileReview, root linkage and update/persistence state where present. Detail expansion keeps actions, decisions and dialog distinct; a missing field, pending acknowledgment or failed read cannot be represented as a complete confirmed record. TEST-QB-020: projects_complete_session_log_details. TDD: P2; UI regressions P3/P4.

**Acceptance Criteria:**
- [ ] AC-QB-PROJECTS-COMPLETE-SESSION-LOG-DETAILS: Model includes IDs/titles/statuses/interpretation/response/actions/decisions/dialog and confirmed versus pending persistence. The full projection also retains requestClass, agentReview, hostileReview, root linkage and update/persistence state where present. Detail expansion keeps actions, decisions and dialog distinct; a missing field, pending acknowledgment or failed read cannot be represented as a complete confirmed record. TEST-QB-020: projects_complete_session_log_details. TDD: P2; UI regressions P3/P4.

### TEST-QB-021

AC-QB-RETRIEVES-LARGE-LOGS-WITH-BOUNDED-DETAIL-READS: Large logs support bounded retrieval/detail expansion without omitted records or model calls. Verify default and maximum page bounds for turn lists and each detail section, stable revision across pages, and no duplicates or omitted records when new turns arrive concurrently. Wrong-context or expired cursors are rejected and restarted under the documented snapshot contract without combining revisions or substituting queryHistory. Missing supported paging capability blocks P2 acceptance. TEST-QB-021: retrieves_large_logs_with_bounded_detail_reads. TDD: P2.

**Acceptance Criteria:**
- [ ] AC-QB-RETRIEVES-LARGE-LOGS-WITH-BOUNDED-DETAIL-READS: Large logs support bounded retrieval/detail expansion without omitted records or model calls. Verify default and maximum page bounds for turn lists and each detail section, stable revision across pages, and no duplicates or omitted records when new turns arrive concurrently. Wrong-context or expired cursors are rejected and restarted under the documented snapshot contract without combining revisions or substituting queryHistory. Missing supported paging capability blocks P2 acceptance. TEST-QB-021: retrieves_large_logs_with_bounded_detail_reads. TDD: P2.

### TEST-QB-022

AC-QB-PROJECTS-WORKSPACE-TODO-LIST-AND-DETAILS: Show IDs/title/priority/completion/remaining work/subtasks/dependencies where present. TEST-QB-022: projects_workspace_todo_list_and_details. TDD: P2.

**Acceptance Criteria:**
- [ ] AC-QB-PROJECTS-WORKSPACE-TODO-LIST-AND-DETAILS: Show IDs/title/priority/completion/remaining work/subtasks/dependencies where present. TEST-QB-022: projects_workspace_todo_list_and_details. TDD: P2.

### TEST-QB-023

AC-QB-FILTERS-AND-BROWSES-TODOS-WITHOUT-MUTATION: Filter open/completed items and select details without mutating TODOs or selecting agent active TODO. TEST-QB-023: filters_and_browses_todos_without_mutation. TDD: P2.

**Acceptance Criteria:**
- [ ] AC-QB-FILTERS-AND-BROWSES-TODOS-WITHOUT-MUTATION: Filter open/completed items and select details without mutating TODOs or selecting agent active TODO. TEST-QB-023: filters_and_browses_todos_without_mutation. TDD: P2.

### TEST-QB-024

AC-QB-DISTINGUISHES-TODO-EMPTY-ERROR-AND-AGENDA-STATES: Empty/unavailable/error are distinct; MCP TODOs are not conflated with Agenda tasks. TEST-QB-024: distinguishes_todo_empty_error_and_agenda_states. TDD: P2.

**Acceptance Criteria:**
- [ ] AC-QB-DISTINGUISHES-TODO-EMPTY-ERROR-AND-AGENDA-STATES: Empty/unavailable/error are distinct; MCP TODOs are not conflated with Agenda tasks. TEST-QB-024: distinguishes_todo_empty_error_and_agenda_states. TDD: P2.

### TEST-QB-025

AC-QB-ROUTES-PANEL-READS-THROUGH-SHARED-PLUGIN-SERVICE: Both hosts use the same supported plugin read service; no direct storage reads, duplicate raw-REST client, or browser MCP secrets. TEST-QB-025: routes_panel_reads_through_shared_plugin_service. TDD: P2; host regressions P3/P4.

**Acceptance Criteria:**
- [ ] AC-QB-ROUTES-PANEL-READS-THROUGH-SHARED-PLUGIN-SERVICE: Both hosts use the same supported plugin read service; no direct storage reads, duplicate raw-REST client, or browser MCP secrets. TEST-QB-025: routes_panel_reads_through_shared_plugin_service. TDD: P2; host regressions P3/P4.

### TEST-QB-026

AC-QB-REFRESHES-WITHOUT-OVERLAPS-OR-CROSS-CONTEXT-RESULTS: Events/reconnect/manual/configured polling refresh data without overlap; discard old-context replies; failures retain only matching-context last-good data with stale/error state. Manual refresh and events coalesce with the active request; reconnect/configuration/workspace/session changes invalidate old generations, including late successful replies after cancellation. Hiding or disposing the view stops display polling; revealing resumes in the current context. Polling bounds and default match QbrainSettings, and failed reads never become empty successes. TEST-QB-026: refreshes_without_overlaps_or_cross_context_results. TDD: P2.

**Acceptance Criteria:**
- [ ] AC-QB-REFRESHES-WITHOUT-OVERLAPS-OR-CROSS-CONTEXT-RESULTS: Events/reconnect/manual/configured polling refresh data without overlap; discard old-context replies; failures retain only matching-context last-good data with stale/error state. Manual refresh and events coalesce with the active request; reconnect/configuration/workspace/session changes invalidate old generations, including late successful replies after cancellation. Hiding or disposing the view stops display polling; revealing resumes in the current context. Polling bounds and default match QbrainSettings, and failed reads never become empty successes. TEST-QB-026: refreshes_without_overlaps_or_cross_context_results. TDD: P2.

### TEST-QB-027

AC-QB-KEEPS-PANEL-REFRESH-INDEPENDENT-OF-AGENT-EXECUTION: Browsing/refresh create no model calls or agent turns; hidden stops needless display polling, not audit/enforcement. TEST-QB-027: keeps_panel_refresh_independent_of_agent_execution. TDD: P2.

**Acceptance Criteria:**
- [ ] AC-QB-KEEPS-PANEL-REFRESH-INDEPENDENT-OF-AGENT-EXECUTION: Browsing/refresh create no model calls or agent turns; hidden stops needless display polling, not audit/enforcement. TEST-QB-027: keeps_panel_refresh_independent_of_agent_execution. TDD: P2.

### TEST-QB-028

AC-QB-RENDERS-QBRAIN-INTEGRATION-CONFIGURATION-AND-STATUS: TUI qbrain.ai tab and desktop section show effective endpoint/workspace/source, connection test, trust, version, and readiness. TEST-QB-028: renders_qbrain_integration_configuration_and_status. TDD: P2; desktop composition regression P4.

**Acceptance Criteria:**
- [ ] AC-QB-RENDERS-QBRAIN-INTEGRATION-CONFIGURATION-AND-STATUS: TUI qbrain.ai tab and desktop section show effective endpoint/workspace/source, connection test, trust, version, and readiness. TEST-QB-028: renders_qbrain_integration_configuration_and_status. TDD: P2; desktop composition regression P4.

### TEST-QB-029

AC-QB-PROTECTS-SECRETS-AND-REVALIDATES-CONNECTION-CHANGES: Mask secrets and keep them out of preferences/logs; connection changes follow supported bootstrap/configuration and revalidate trust without directly editing signed marker fields. Test nonempty marker keys/signatures across settings, display, diagnostics, provider-bound inputs/results and audit output, including stream-chunk splits, without corrupting backend authentication. A delayed old connection test cannot mark the new context ready; failed revalidation keeps ordinary work blocked with supported recovery. TEST-QB-029: protects_secrets_and_revalidates_connection_changes. TDD: P2. Staged P1: host output-boundary credential protection must pass before real marker/provider credentials are used; P2 retains settings UI and final acceptance.

**Acceptance Criteria:**
- [ ] AC-QB-PROTECTS-SECRETS-AND-REVALIDATES-CONNECTION-CHANGES: Mask secrets and keep them out of preferences/logs; connection changes follow supported bootstrap/configuration and revalidate trust without directly editing signed marker fields. Test nonempty marker keys/signatures across settings, display, diagnostics, provider-bound inputs/results and audit output, including stream-chunk splits, without corrupting backend authentication. A delayed old connection test cannot mark the new context ready; failed revalidation keeps ordinary work blocked with supported recovery. TEST-QB-029: protects_secrets_and_revalidates_connection_changes. TDD: P2. Staged P1: host output-boundary credential protection must pass before real marker/provider credentials are used; P2 retains settings UI and final acceptance.

### TEST-QB-030

AC-QB-REJECTS-SETTINGS-THAT-WEAKEN-GOVERNANCE: Settings cannot disable/skip/continue ungoverned/re-enable Cline Cloud. TEST-QB-030: rejects_settings_that_weaken_governance. TDD: P2.

**Acceptance Criteria:**
- [ ] AC-QB-REJECTS-SETTINGS-THAT-WEAKEN-GOVERNANCE: Settings cannot disable/skip/continue ungoverned/re-enable Cline Cloud. TEST-QB-030: rejects_settings_that_weaken_governance. TDD: P2.

### TEST-QB-031

AC-QB-SELECTS-PANEL-ORIENTATION-FROM-FULL-TERMINAL-ASPECT: Orientation uses full terminal columns/rows: at startup ratio >=2.5 selects horizontal and a lower ratio selects vertical; on every later resize, whether Visible, Compact or Hidden, horizontal switches to vertical only below 2.4 and vertical to horizontal only above 2.6; panel fit follows TUI layout, visibility, dimensions and controls target/space. TEST-QB-031: selects_panel_orientation_from_full_terminal_aspect. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-SELECTS-PANEL-ORIENTATION-FROM-FULL-TERMINAL-ASPECT: Orientation uses full terminal columns/rows: at startup ratio >=2.5 selects horizontal and a lower ratio selects vertical; on every later resize, whether Visible, Compact or Hidden, horizontal switches to vertical only below 2.4 and vertical to horizontal only above 2.6; panel fit follows TUI layout, visibility, dimensions and controls target/space. TEST-QB-031: selects_panel_orientation_from_full_terminal_aspect. TDD: P3.

### TEST-QB-032

AC-QB-PRESERVES-INTERACTION-STATE-DURING-TERMINAL-RESIZE: Live resizing changes orientation without losing draft/cursor/focus/selection/streaming/scroll. TEST-QB-032: preserves_interaction_state_during_terminal_resize. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-PRESERVES-INTERACTION-STATE-DURING-TERMINAL-RESIZE: Live resizing changes orientation without losing draft/cursor/focus/selection/streaming/scroll. TEST-QB-032: preserves_interaction_state_during_terminal_resize. TDD: P3.

### TEST-QB-033

AC-QB-FITS-CONTENT-TO-PANES-AND-HANDLES-SMALL-TERMINALS: Chat/tool contents fit allocated panes; tiny-terminal compact mode protects prompt/approval controls. At narrow and tiny allocations, including insufficient space for a compact strip, output stays within its allocated cells and controls remain reachable through the existing prompt/approval path; insufficient display room never auto-approves or loses the pending approval. Returning to usable space restores the requested layout and interaction state. TEST-QB-033: fits_content_to_panes_and_handles_small_terminals. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-FITS-CONTENT-TO-PANES-AND-HANDLES-SMALL-TERMINALS: Chat/tool contents fit allocated panes; tiny-terminal compact mode protects prompt/approval controls. At narrow and tiny allocations, including insufficient space for a compact strip, output stays within its allocated cells and controls remain reachable through the existing prompt/approval path; insufficient display room never auto-approves or loses the pending approval. Returning to usable space restores the requested layout and interaction state. TEST-QB-033: fits_content_to_panes_and_handles_small_terminals. TDD: P3.

### TEST-QB-034

AC-QB-CYCLES-EACH-ORIENTATION-THROUGH-TWO-EDGES-AND-HIDDEN: Flip exactly right -> left -> hidden -> right and bottom -> top -> hidden -> bottom. TEST-QB-034: cycles_each_orientation_through_two_edges_and_hidden. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-CYCLES-EACH-ORIENTATION-THROUGH-TWO-EDGES-AND-HIDDEN: Flip exactly right -> left -> hidden -> right and bottom -> top -> hidden -> bottom. TEST-QB-034: cycles_each_orientation_through_two_edges_and_hidden. TDD: P3.

### TEST-QB-035

AC-QB-PRESERVES-HIDDEN-STATE-ACROSS-ASPECT-CHANGES: Hidden persists across aspect changes; reveal uses current cycle's first edge and retains dimensions/data-view state. TEST-QB-035: preserves_hidden_state_across_aspect_changes. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-PRESERVES-HIDDEN-STATE-ACROSS-ASPECT-CHANGES: Hidden persists across aspect changes; reveal uses current cycle's first edge and retains dimensions/data-view state. TEST-QB-035: preserves_hidden_state_across_aspect_changes. TDD: P3.

### TEST-QB-036

AC-QB-HIDES-PRESENTATION-WITHOUT-DISABLING-GOVERNANCE: Hide returns panel focus to prompt/reclaims space without weakening governance; resize does not reveal. TEST-QB-036: hides_presentation_without_disabling_governance. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-HIDES-PRESENTATION-WITHOUT-DISABLING-GOVERNANCE: Hide returns panel focus to prompt/reclaims space without weakening governance; resize does not reveal. TEST-QB-036: hides_presentation_without_disabling_governance. TDD: P3.

### TEST-QB-037

AC-QB-VALIDATES-INDEPENDENT-COLUMN-AND-LINE-PREFERENCES: Settings accept independent positive-integer columns/lines plus Auto and reject invalid input. TEST-QB-037: validates_independent_column_and_line_preferences. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-VALIDATES-INDEPENDENT-COLUMN-AND-LINE-PREFERENCES: Settings accept independent positive-integer columns/lines plus Auto and reject invalid input. TEST-QB-037: validates_independent_column_and_line_preferences. TDD: P3.

### TEST-QB-038

AC-QB-CLAMPS-EFFECTIVE-SIZE-WITHOUT-LOSING-REQUESTED-SIZE: Explicit sizes are not bound by Auto ranges and follow TUI layout, visibility, dimensions and controls target/space fit (shown at min(target, space) when space >=min(target, panel minimum), otherwise Compact); clamping or Compact never overwrites the requested size, restored when room returns. TEST-QB-038: clamps_effective_size_without_losing_requested_size. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-CLAMPS-EFFECTIVE-SIZE-WITHOUT-LOSING-REQUESTED-SIZE: Explicit sizes are not bound by Auto ranges and follow TUI layout, visibility, dimensions and controls target/space fit (shown at min(target, space) when space >=min(target, panel minimum), otherwise Compact); clamping or Compact never overwrites the requested size, restored when room returns. TEST-QB-038: clamps_effective_size_without_losing_requested_size. TDD: P3.

### TEST-QB-039

AC-QB-RESTORES-INDEPENDENT-AUTO-SIZING: Auto uses planned adaptive defaults; resetting one dimension leaves the other unchanged. TEST-QB-039: restores_independent_auto_sizing. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-RESTORES-INDEPENDENT-AUTO-SIZING: Auto uses planned adaptive defaults; resetting one dimension leaves the other unchanged. TEST-QB-039: restores_independent_auto_sizing. TDD: P3.

### TEST-QB-040

AC-QB-RESIZES-THE-ACTIVE-DIMENSION-WITH-DEFAULT-SHORTCUTS: When visible and non-Compact, Ctrl+Plus/Ctrl+Equal expands and Ctrl+Minus shrinks one column/line by position; while Hidden/Compact these commands leave requested dimensions unchanged. TEST-QB-040: resizes_the_active_dimension_with_default_shortcuts. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-RESIZES-THE-ACTIVE-DIMENSION-WITH-DEFAULT-SHORTCUTS: When visible and non-Compact, Ctrl+Plus/Ctrl+Equal expands and Ctrl+Minus shrinks one column/line by position; while Hidden/Compact these commands leave requested dimensions unchanged. TEST-QB-040: resizes_the_active_dimension_with_default_shortcuts. TDD: P3.

### TEST-QB-041

AC-QB-HANDLES-REPEAT-LIMITS-AND-AUTO-TO-EXPLICIT-RESIZE: Repeats respect limits; first Auto resize starts from displayed size and changes only that orientation to explicit. TEST-QB-041: handles_repeat_limits_and_auto_to_explicit_resize. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-HANDLES-REPEAT-LIMITS-AND-AUTO-TO-EXPLICIT-RESIZE: Repeats respect limits; first Auto resize starts from displayed size and changes only that orientation to explicit. TEST-QB-041: handles_repeat_limits_and_auto_to_explicit_resize. TDD: P3.

### TEST-QB-042

AC-QB-RESIZES-WITHOUT-INPUT-OR-MODAL-INTERFERENCE: Consume resizing events without prompt/cursor edits; suspend while modal/approval owns input. Exercise emitted terminal events, not configuration strings alone. Ambiguous legacy control bytes are not guessed as resize chords, reserved input remains with its owner, and swallowed chords retain the existing palette route. TEST-QB-042: resizes_without_input_or_modal_interference. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-RESIZES-WITHOUT-INPUT-OR-MODAL-INTERFERENCE: Consume resizing events without prompt/cursor edits; suspend while modal/approval owns input. Exercise emitted terminal events, not configuration strings alone. Ambiguous legacy control bytes are not guessed as resize chords, reserved input remains with its owner, and swallowed chords retain the existing palette route. TEST-QB-042: resizes_without_input_or_modal_interference. TDD: P3.

### TEST-QB-043

AC-QB-SUPPORTS-CUSTOM-PANEL-BINDINGS-AND-DEFAULT-RESET: Redefine cycle/expand/shrink/focus/switch-view/refresh and restore defaults. TEST-QB-043: supports_custom_panel_bindings_and_default_reset. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-SUPPORTS-CUSTOM-PANEL-BINDINGS-AND-DEFAULT-RESET: Redefine cycle/expand/shrink/focus/switch-view/refresh and restore defaults. TEST-QB-043: supports_custom_panel_bindings_and_default_reset. TDD: P3.

### TEST-QB-044

AC-QB-REJECTS-CONFLICTING-OR-INVALID-KEY-BINDINGS: Detect duplicates, alias-equivalent/invalid/reserved conflicts without silently replacing controls. TEST-QB-044: rejects_conflicting_or_invalid_key_bindings. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-REJECTS-CONFLICTING-OR-INVALID-KEY-BINDINGS: Detect duplicates, alias-equivalent/invalid/reserved conflicts without silently replacing controls. TEST-QB-044: rejects_conflicting_or_invalid_key_bindings. TDD: P3.

### TEST-QB-045

AC-QB-KEEPS-SHORTCUT-HELP-AND-DISPATCH-CONSISTENT: Help/palette show actual bindings; focus-aware routing and palette fallback work when terminals swallow chords. TEST-QB-045: keeps_shortcut_help_and_dispatch_consistent. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-KEEPS-SHORTCUT-HELP-AND-DISPATCH-CONSISTENT: Help/palette show actual bindings; focus-aware routing and palette fallback work when terminals swallow chords. TEST-QB-045: keeps_shortcut_help_and_dispatch_consistent. TDD: P3.

### TEST-QB-046

AC-QB-RESTORES-PANEL-PREFERENCES-IN-A-NEW-INVOCATION: New processes restore width/height/edges/visibility/data-view/custom keys after adjustments. TEST-QB-046: restores_panel_preferences_in_a_new_invocation. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-RESTORES-PANEL-PREFERENCES-IN-A-NEW-INVOCATION: New processes restore width/height/edges/visibility/data-view/custom keys after adjustments. TEST-QB-046: restores_panel_preferences_in_a_new_invocation. TDD: P3.

### TEST-QB-047

AC-QB-PERSISTS-REQUESTED-PREFERENCES-NOT-TRANSIENT-LAYOUT: Fit/aspect/hide/reveal cannot overwrite unrelated saved preferences. Concurrent processes patch different fields without losing either saved choice; explicit preference changes persist while transient fit does not. Crash before or after replacement leaves a complete old or new valid preference document, never a truncated mixture; restart reports any unsaved state honestly. TEST-QB-047: persists_requested_preferences_not_transient_layout. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-PERSISTS-REQUESTED-PREFERENCES-NOT-TRANSIENT-LAYOUT: Fit/aspect/hide/reveal cannot overwrite unrelated saved preferences. Concurrent processes patch different fields without losing either saved choice; explicit preference changes persist while transient fit does not. Crash before or after replacement leaves a complete old or new valid preference document, never a truncated mixture; restart reports any unsaved state honestly. TEST-QB-047: persists_requested_preferences_not_transient_layout. TDD: P3.

### TEST-QB-048

AC-QB-HANDLES-CORRUPT-PREFERENCES-AND-FAILED-SAVES-HONESTLY: Invalid fields recover without erasing other settings; failed saves are reported, not claimed persisted. Exercise invalid types, non-finite/fractional dimensions, malformed binding lists, corrupt/truncated files, unsupported schema versions, permission failure and interrupted saves. Preserve unrelated valid fields and recoverable original content; do not silently rewrite an unsupported version as successfully migrated. The user can recover/reset through the existing settings path. TEST-QB-048: handles_corrupt_preferences_and_failed_saves_honestly. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-HANDLES-CORRUPT-PREFERENCES-AND-FAILED-SAVES-HONESTLY: Invalid fields recover without erasing other settings; failed saves are reported, not claimed persisted. Exercise invalid types, non-finite/fractional dimensions, malformed binding lists, corrupt/truncated files, unsupported schema versions, permission failure and interrupted saves. Preserve unrelated valid fields and recoverable original content; do not silently rewrite an unsupported version as successfully migrated. The user can recover/reset through the existing settings path. TEST-QB-048: handles_corrupt_preferences_and_failed_saves_honestly. TDD: P3.

### TEST-QB-049

AC-QB-INTEGRATES-DATA-VIEWS-WITHOUT-RESETTING-DESKTOP-CHAT: Opening Session Log or TODO views keeps the active chat thread pane mounted and preserves draft, stream and scroll; existing Sessions history navigation remains unchanged. TEST-QB-049: integrates_data_views_without_resetting_desktop_chat. TDD: P4.

**Acceptance Criteria:**
- [ ] AC-QB-INTEGRATES-DATA-VIEWS-WITHOUT-RESETTING-DESKTOP-CHAT: Opening Session Log or TODO views keeps the active chat thread pane mounted and preserves draft, stream and scroll; existing Sessions history navigation remains unchanged. TEST-QB-049: integrates_data_views_without_resetting_desktop_chat. TDD: P4.

### TEST-QB-050

AC-QB-SCOPES-DESKTOP-DATA-TO-SELECTED-EXECUTION-CONTEXT: Local/remote environment/workspace/session scope and reconnect/stale/error behavior follow the shared service. During an active stream, switch environment/workspace/session and reconnect while a previous list/detail/settings response is delayed. The rendered result and readiness belong only to the current context; prior data is never displayed under the new context, and chat preservation follows AC-QB-INTEGRATES-DATA-VIEWS-WITHOUT-RESETTING-DESKTOP-CHAT. TEST-QB-050: scopes_desktop_data_to_selected_execution_context. TDD: P4.

**Acceptance Criteria:**
- [ ] AC-QB-SCOPES-DESKTOP-DATA-TO-SELECTED-EXECUTION-CONTEXT: Local/remote environment/workspace/session scope and reconnect/stale/error behavior follow the shared service. During an active stream, switch environment/workspace/session and reconnect while a previous list/detail/settings response is delayed. The rendered result and readiness belong only to the current context; prior data is never displayed under the new context, and chat preservation follows AC-QB-INTEGRATES-DATA-VIEWS-WITHOUT-RESETTING-DESKTOP-CHAT. TEST-QB-050: scopes_desktop_data_to_selected_execution_context. TDD: P4.

### TEST-QB-051

AC-QB-PRESERVES-ACCESSIBLE-READ-ONLY-SIDEBAR-BEHAVIOR: Keyboard/mouse/detail/collapse/narrow behavior remain usable; browsing is read-only and never weakens policy. TEST-QB-051: preserves_accessible_read_only_sidebar_behavior. TDD: P4.

**Acceptance Criteria:**
- [ ] AC-QB-PRESERVES-ACCESSIBLE-READ-ONLY-SIDEBAR-BEHAVIOR: Keyboard/mouse/detail/collapse/narrow behavior remain usable; browsing is read-only and never weakens policy. TEST-QB-051: preserves_accessible_read_only_sidebar_behavior. TDD: P4.

### TEST-QB-052

AC-QB-USES-CLINE-QB-IDENTITY-ACROSS-SHIPPED-SURFACES: CLI command/help, TUI, VS Code display, desktop labels, hub diagnostics, the hub browser dashboard and all agent-bearing examples consistently identify cline-qb. TEST-QB-052: uses_cline_qb_identity_across_shipped_surfaces. TDD: P5.

**Acceptance Criteria:**
- [ ] AC-QB-USES-CLINE-QB-IDENTITY-ACROSS-SHIPPED-SURFACES: CLI command/help, TUI, VS Code display, desktop labels, hub diagnostics, the hub browser dashboard and all agent-bearing examples consistently identify cline-qb. TEST-QB-052: uses_cline_qb_identity_across_shipped_surfaces. TDD: P5.

### TEST-QB-053

AC-QB-ISOLATES-CLINE-QB-STATE-AND-GOVERNS-COMPATIBILITY-ENTRYPOINTS: cline-qb is an independently installed derivative application that operates without an upstream Cline installation and coexists with one when present. It uses its own isolated state root, environment names, hub endpoint and application identifiers while keeping internal wire identifiers compatible where safe; upstream ~/.cline data and upstream extension/webview storage are never read implicitly, migrated or modified, and every retained compatibility launch path is governed. cline-qb never takes ownership of, repoints, aliases as its own storage, migrates, overwrites or deletes any Cline-owned folder or data. Installation, startup, normal operation, recovery, update and uninstall leave absent upstream roots absent and seeded Cline folders, contents, ownership, permissions and link targets unchanged; Cline remains independently usable. Product isolation does not change or redirect the operator HOME or Cline paths. Before P1 closure, every inventoried host resolver and consumer must exclude upstream user roots, redirected Documents/Cline, ~/Cline/Rules and upstream extension/webview state from automatic reads, creation, migration, cleanup and uninstall. Test absent and seeded roots, constructor/webview startup, projectless fallback/import, hooks, legacy custom-instruction migration and delayed callbacks. Retain permitted governed contribution reads from shared workspace .cline/.clinerules/.agents and vendor-neutral ~/.agents, including .clinerules/workflows in both rule and workflow discovery; compatibility reads grant no ownership and do not authorize using those locations for cline-qb-owned state or rewriting their contributions. Generic SDK defaults remain compatible through host injection. P1 establishes the runtime isolation cases; P5 owns final all-host branding, compatibility and installed-artifact acceptance. TEST-QB-053: isolates_cline_qb_state_and_governs_compatibility_entrypoints. TDD stages: P1 runtime storage isolation; P5 all-host identity and installed-artifact acceptance. Final acceptance owner P5.

**Acceptance Criteria:**
- [ ] AC-QB-ISOLATES-CLINE-QB-STATE-AND-GOVERNS-COMPATIBILITY-ENTRYPOINTS: cline-qb is an independently installed derivative application that operates without an upstream Cline installation and coexists with one when present. It uses its own isolated state root, environment names, hub endpoint and application identifiers while keeping internal wire identifiers compatible where safe; upstream ~/.cline data and upstream extension/webview storage are never read implicitly, migrated or modified, and every retained compatibility launch path is governed. cline-qb never takes ownership of, repoints, aliases as its own storage, migrates, overwrites or deletes any Cline-owned folder or data. Installation, startup, normal operation, recovery, update and uninstall leave absent upstream roots absent and seeded Cline folders, contents, ownership, permissions and link targets unchanged; Cline remains independently usable. Product isolation does not change or redirect the operator HOME or Cline paths. Before P1 closure, every inventoried host resolver and consumer must exclude upstream user roots, redirected Documents/Cline, ~/Cline/Rules and upstream extension/webview state from automatic reads, creation, migration, cleanup and uninstall. Test absent and seeded roots, constructor/webview startup, projectless fallback/import, hooks, legacy custom-instruction migration and delayed callbacks. Retain permitted governed contribution reads from shared workspace .cline/.clinerules/.agents and vendor-neutral ~/.agents, including .clinerules/workflows in both rule and workflow discovery; compatibility reads grant no ownership and do not authorize using those locations for cline-qb-owned state or rewriting their contributions. Generic SDK defaults remain compatible through host injection. P1 establishes the runtime isolation cases; P5 owns final all-host branding, compatibility and installed-artifact acceptance. TEST-QB-053: isolates_cline_qb_state_and_governs_compatibility_entrypoints. TDD stages: P1 runtime storage isolation; P5 all-host identity and installed-artifact acceptance. Final acceptance owner P5.

### TEST-QB-054

AC-QB-CHECKS-DOCUMENTED-COMMANDS-DEFAULTS-AND-CONTRACTS: Docs accurately cover mandatory policy, no Cline Cloud, panels/settings/keys/persistence/recovery and limitations. TEST-QB-054: checks_documented_commands_defaults_and_contracts. TDD: P5, executable examples/contract assertions plus phase-closing doc review; text-search alone does not establish prose accuracy.

**Acceptance Criteria:**
- [ ] AC-QB-CHECKS-DOCUMENTED-COMMANDS-DEFAULTS-AND-CONTRACTS: Docs accurately cover mandatory policy, no Cline Cloud, panels/settings/keys/persistence/recovery and limitations. TEST-QB-054: checks_documented_commands_defaults_and_contracts. TDD: P5, executable examples/contract assertions plus phase-closing doc review; text-search alone does not establish prose accuracy.

### TEST-QB-055

AC-QB-VERIFIES-REQUIRED-ASSETS-AND-POLICY-IN-PACKAGED-ARTIFACTS: CLI/extension/desktop/execution-host artifacts contain required plugin/skills and start governed. Verify the complete pinned asset manifest, per-file digests, licenses/provenance, executable architecture/RID and matching REPL without a shared .NET prerequisite or startup download. Required builds missing a target fail; unsupported targets fail packaging. No primary marker, private cache/receipts, credentials or test fixture/key is shipped. Record executed versus static-only target validation separately under the existing runner-availability policy, never call static inspection execution. TEST-QB-055: verifies_required_assets_and_policy_in_packaged_artifacts. TDD: P5.

**Acceptance Criteria:**
- [ ] AC-QB-VERIFIES-REQUIRED-ASSETS-AND-POLICY-IN-PACKAGED-ARTIFACTS: CLI/extension/desktop/execution-host artifacts contain required plugin/skills and start governed. Verify the complete pinned asset manifest, per-file digests, licenses/provenance, executable architecture/RID and matching REPL without a shared .NET prerequisite or startup download. Required builds missing a target fail; unsupported targets fail packaging. No primary marker, private cache/receipts, credentials or test fixture/key is shipped. Record executed versus static-only target validation separately under the existing runner-availability policy, never call static inspection execution. TEST-QB-055: verifies_required_assets_and_policy_in_packaged_artifacts. TDD: P5.

### TEST-QB-056

AC-QB-REJECTS-UPSTREAM-REPLACEMENT-UPDATE-PATHS: Updates cannot replace cline-qb with ordinary Cline; automatic updating stays inactive without approved cline-qb source. Before the first implementation push, fork publication workflows are inert. Source and installed artifacts make no automatic upstream update requests and cannot replace any host identity or governed executable; any future approved update source must still preserve the required signed integration contract. TEST-QB-056: rejects_upstream_replacement_update_paths. TDD: P5.

**Acceptance Criteria:**
- [ ] AC-QB-REJECTS-UPSTREAM-REPLACEMENT-UPDATE-PATHS: Updates cannot replace cline-qb with ordinary Cline; automatic updating stays inactive without approved cline-qb source. Before the first implementation push, fork publication workflows are inert. Source and installed artifacts make no automatic upstream update requests and cannot replace any host identity or governed executable; any future approved update source must still preserve the required signed integration contract. TEST-QB-056: rejects_upstream_replacement_update_paths. TDD: P5.

### TEST-QB-057

AC-QB-PASSES-PACKAGED-GOVERNANCE-AND-UI-ACCEPTANCE-MATRIX: Packaged scenarios satisfy full fresh/restored settings, failure/recovery, concurrency, no-Cline-Cloud acceptance matrix. Evidence identifies each artifact digest, target, source/pin and linked UC basic/alternative flow. Fresh, restored, concurrent and failure/recovery runs exercise the installed entrypoints; all built targets without a runner retain the explicit static-only limitation and all required available-runner cases must execute. No missing required case or stale source-only receipt satisfies this criterion. TEST-QB-057: passes_packaged_governance_and_ui_acceptance_matrix. TDD: P5.

**Acceptance Criteria:**
- [ ] AC-QB-PASSES-PACKAGED-GOVERNANCE-AND-UI-ACCEPTANCE-MATRIX: Packaged scenarios satisfy full fresh/restored settings, failure/recovery, concurrency, no-Cline-Cloud acceptance matrix. Evidence identifies each artifact digest, target, source/pin and linked UC basic/alternative flow. Fresh, restored, concurrent and failure/recovery runs exercise the installed entrypoints; all built targets without a runner retain the explicit static-only limitation and all required available-runner cases must execute. No missing required case or stale source-only receipt satisfies this criterion. TEST-QB-057: passes_packaged_governance_and_ui_acceptance_matrix. TDD: P5.

### TEST-QB-058

AC-QB-BUILDS-COMPACT-TOOL-INVOCATION-SUMMARIES: Deterministic summaries compress long/multiline/batched/unknown-tool inputs without model cooperation. TEST-QB-058: builds_compact_tool_invocation_summaries. TDD: P2.

**Acceptance Criteria:**
- [ ] AC-QB-BUILDS-COMPACT-TOOL-INVOCATION-SUMMARIES: Deterministic summaries compress long/multiline/batched/unknown-tool inputs without model cooperation. TEST-QB-058: builds_compact_tool_invocation_summaries. TDD: P2.

### TEST-QB-059

AC-QB-PRESERVES-TOOL-PAYLOADS-WHILE-COMPRESSING-PRESENTATION: Compression leaves execution inputs, model results, audit payloads, and required full-command approval/detail access unchanged under existing security policies. TEST-QB-059: preserves_tool_payloads_while_compressing_presentation. TDD: P2, host regression P3/P4/P5.

**Acceptance Criteria:**
- [ ] AC-QB-PRESERVES-TOOL-PAYLOADS-WHILE-COMPRESSING-PRESENTATION: Compression leaves execution inputs, model results, audit payloads, and required full-command approval/detail access unchanged under existing security policies. TEST-QB-059: preserves_tool_payloads_while_compressing_presentation. TDD: P2, host regression P3/P4/P5.

### TEST-QB-060

AC-QB-RENDERS-SINGLE-ROW-INVOCATION-HEADERS-ACROSS-HOSTS: Invocation headers occupy at most one visual row in CLI/TUI, desktop, and VS Code with narrow panes, live updates, and restored history. TEST-QB-060: renders_single_row_invocation_headers_across_hosts. TDD stages: P3 TUI/CLI rendering; P4 desktop rendering; P5 VS Code/packaged rendering. Final acceptance owner P5; do not mark this AC satisfied after only one host passes.

**Acceptance Criteria:**
- [ ] AC-QB-RENDERS-SINGLE-ROW-INVOCATION-HEADERS-ACROSS-HOSTS: Invocation headers occupy at most one visual row in CLI/TUI, desktop, and VS Code with narrow panes, live updates, and restored history. TEST-QB-060: renders_single_row_invocation_headers_across_hosts. TDD stages: P3 TUI/CLI rendering; P4 desktop rendering; P5 VS Code/packaged rendering. Final acceptance owner P5; do not mark this AC satisfied after only one host passes.

### TEST-QB-061

AC-QB-PREVENTS-LEGACY-ACCOUNT-ONBOARDING-REACTIVATION: Desktop onboarding contains no Cline account sign-in, account-key, hosted recommendation, subscription-upsell or account-backed GitHub activation path. Legacy identity, enabled feature flags and a restored GitHub onboarding step cannot issue account/control requests or select a hosted provider; the operator can configure a direct provider or skip without an invented connection. TEST-QB-061: prevents_legacy_account_onboarding_reactivation. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-PREVENTS-LEGACY-ACCOUNT-ONBOARDING-REACTIVATION: Desktop onboarding contains no Cline account sign-in, account-key, hosted recommendation, subscription-upsell or account-backed GitHub activation path. Legacy identity, enabled feature flags and a restored GitHub onboarding step cannot issue account/control requests or select a hosted provider; the operator can configure a direct provider or skip without an invented connection. TEST-QB-061: prevents_legacy_account_onboarding_reactivation. TDD: P1.

### TEST-QB-062

AC-QB-OFFERS-ONLY-COMPATIBLE-DIRECT-ONBOARDING-FORMS: A setup form offers only permitted providers whose declared authentication and required configuration it can collect. The desktop key-only form excludes hosted aliases, alternate authentication and mandatory endpoint configuration; supported providers needing those fields remain reachable through Settings. Failed save never advances or selects a fallback; successful explicit selection preserves its provider/model. TEST-QB-062: offers_only_compatible_direct_onboarding_forms. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-OFFERS-ONLY-COMPATIBLE-DIRECT-ONBOARDING-FORMS: A setup form offers only permitted providers whose declared authentication and required configuration it can collect. The desktop key-only form excludes hosted aliases, alternate authentication and mandatory endpoint configuration; supported providers needing those fields remain reachable through Settings. Failed save never advances or selects a fallback; successful explicit selection preserves its provider/model. TEST-QB-062: offers_only_compatible_direct_onboarding_forms. TDD: P1.

### TEST-QB-063

AC-QB-SURFACES-SCHEDULE-CATALOG-FAILURE-WITHOUT-FALLBACK: Empty, failed, delayed or disabled desktop schedule catalogs never synthesize an enabled provider or model. Catalog failures expose the error and a Settings recovery action or instruction. Excluded provider aliases are absent even in stale catalog data, and no excluded provider discovery is initiated. TEST-QB-063: surfaces_schedule_catalog_failure_without_fallback. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-SURFACES-SCHEDULE-CATALOG-FAILURE-WITHOUT-FALLBACK: Empty, failed, delayed or disabled desktop schedule catalogs never synthesize an enabled provider or model. Catalog failures expose the error and a Settings recovery action or instruction. Excluded provider aliases are absent even in stale catalog data, and no excluded provider discovery is initiated. TEST-QB-063: surfaces_schedule_catalog_failure_without_fallback. TDD: P1.

### TEST-QB-064

AC-QB-PRESERVES-EXPLICIT-SCHEDULE-PROVIDER-MODEL-SELECTION: Schedule creation requires an explicit permitted provider and model, or a previously explicit remembered pair still available in that same provider catalog. Missing provider/model blocks submission with an actionable message and no mutation. Editing or catalog refresh preserves the existing permitted pair, without choosing the first catalog entry or borrowing another provider model. Valid direct create/update preserves that exact pair. TEST-QB-064: preserves_explicit_schedule_provider_model_selection. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-PRESERVES-EXPLICIT-SCHEDULE-PROVIDER-MODEL-SELECTION: Schedule creation requires an explicit permitted provider and model, or a previously explicit remembered pair still available in that same provider catalog. Missing provider/model blocks submission with an actionable message and no mutation. Editing or catalog refresh preserves the existing permitted pair, without choosing the first catalog entry or borrowing another provider model. Valid direct create/update preserves that exact pair. TEST-QB-064: preserves_explicit_schedule_provider_model_selection. TDD: P1.

### TEST-QB-065

AC-QB-REQUIRES-EXPLICIT-REPLACEMENT-OF-HOSTED-SCHEDULE-SELECTION: Editing a legacy hosted schedule presents an actionable exclusion diagnostic and requires an explicit direct provider/model replacement before saving. Opening, canceling or failed validation neither activates the hosted provider nor silently rewrites the stored schedule. The replacement uses only the operator-selected permitted pair. TEST-QB-065: requires_explicit_replacement_of_hosted_schedule_selection. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-REQUIRES-EXPLICIT-REPLACEMENT-OF-HOSTED-SCHEDULE-SELECTION: Editing a legacy hosted schedule presents an actionable exclusion diagnostic and requires an explicit direct provider/model replacement before saving. Opening, canceling or failed validation neither activates the hosted provider nor silently rewrites the stored schedule. The replacement uses only the operator-selected permitted pair. TEST-QB-065: requires_explicit_replacement_of_hosted_schedule_selection. TDD: P1.

### TEST-QB-066

AC-QB-KEEPS-MIGRATED-SCHEDULE-MODEL-SELECTION-ATOMIC: When a schedule contains the structured modelSelection field, its provider/model pair is authoritative as a unit. Missing or malformed members remain incomplete and block saving until explicitly repaired; they never inherit a provider or model from legacy scalar fields. Schedules without the structured field retain their explicit legacy direct pair. Mixed-format and partially migrated records cannot combine identities from different provider selections. TEST-QB-066: keeps_migrated_schedule_model_selection_atomic. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-KEEPS-MIGRATED-SCHEDULE-MODEL-SELECTION-ATOMIC: When a schedule contains the structured modelSelection field, its provider/model pair is authoritative as a unit. Missing or malformed members remain incomplete and block saving until explicitly repaired; they never inherit a provider or model from legacy scalar fields. Schedules without the structured field retain their explicit legacy direct pair. Mixed-format and partially migrated records cannot combine identities from different provider selections. TEST-QB-066: keeps_migrated_schedule_model_selection_atomic. TDD: P1.

### TEST-QB-067

AC-QB-REQUIRES-EXPLICIT-DIRECT-DESKTOP-RECOVERY: Desktop chat composition and recovery never fetch or subscribe to hosted feature flags, activate hosted execution from legacy state, or offer account-backed recovery links. Hosted-target attempts show an actionable exclusion and leave the selected direct provider/model and stored history unchanged. Moving from an unavailable hosted history session to permitted execution requires an explicit new local or self-controlled remote session; it does not silently reinterpret the old session. Explicit local recovery preserves a permitted captured or remembered provider/model pair, leaves missing selection incomplete for Settings, and never chooses a hosted or first-catalog fallback. TEST-QB-067: requires_explicit_direct_desktop_recovery. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-REQUIRES-EXPLICIT-DIRECT-DESKTOP-RECOVERY: Desktop chat composition and recovery never fetch or subscribe to hosted feature flags, activate hosted execution from legacy state, or offer account-backed recovery links. Hosted-target attempts show an actionable exclusion and leave the selected direct provider/model and stored history unchanged. Moving from an unavailable hosted history session to permitted execution requires an explicit new local or self-controlled remote session; it does not silently reinterpret the old session. Explicit local recovery preserves a permitted captured or remembered provider/model pair, leaves missing selection incomplete for Settings, and never chooses a hosted or first-catalog fallback. TEST-QB-067: requires_explicit_direct_desktop_recovery. TDD: P1.

### TEST-QB-068

AC-QB-ISOLATES-COMPILED-STARTUP-AND-IGNORES-UPSTREAM-OVERRIDES: Compiled desktop normal and configured-proxy startup use the selected cline-qb state and hub namespace, ignoring inherited upstream CLINE_* overrides. Executable validation uses a distinct temporary home, private state/discovery paths and OS-assigned ports, inherits no operator provider/account credentials, and cannot read or modify the operator home or attach to an operator hub. Seeded upstream canaries remain byte-identical with no new files after either readiness or a blocked startup. Missing trusted runtime identity blocks before publishing readiness; it is not accepted as a successful startup. Both positive readiness cases remain required once reviewed signed runtime dependencies are available. TEST-QB-068: isolates_compiled_startup_and_ignores_upstream_overrides. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-ISOLATES-COMPILED-STARTUP-AND-IGNORES-UPSTREAM-OVERRIDES: Compiled desktop normal and configured-proxy startup use the selected cline-qb state and hub namespace, ignoring inherited upstream CLINE_* overrides. Executable validation uses a distinct temporary home, private state/discovery paths and OS-assigned ports, inherits no operator provider/account credentials, and cannot read or modify the operator home or attach to an operator hub. Seeded upstream canaries remain byte-identical with no new files after either readiness or a blocked startup. Missing trusted runtime identity blocks before publishing readiness; it is not accepted as a successful startup. Both positive readiness cases remain required once reviewed signed runtime dependencies are available. TEST-QB-068: isolates_compiled_startup_and_ignores_upstream_overrides. TDD: P1.

### TEST-QB-069

AC-QB-PRESERVES-EXACT-REQUEST-AND-FINAL-RESULT-WITH-COMPLETE-TURN-COVERAGE: For every actual user request, including steering, the confirmed record preserves its complete request and final response text prepared for delivery, under the captured workspace, native session, MCP session and request identities, subject only to the existing secret policy and this operator-approved storage normalization: U+2013 and U+2014 become U+002D. Those two Unicode dash characters must not be stored; do not bypass the REPL normalization with escaping. After that policy, server readback is ordinally identical to the full expected text, preserving all other Unicode, Markdown, whitespace and newlines without trimming or summarization. A title or summary may be separate metadata but never substitutes for the response. Completion checks the expected request/event/result set, not only empty queues or equal counts. Missing, summarized, truncated, duplicated, misattributed or otherwise modified content blocks successful completion and remains visible for recovery. Cancellation without a final result does not invent one. Replay preserves one logical record and the same normalized full text. A crash after persistence but before delivery must not be represented as proof that the operator received the response. TEST cases: Both prohibited dash characters normalize to ASCII hyphens; literal and escaped input cannot retain prohibited dashes; existing ASCII hyphens and unrelated Unicode remain unchanged; exact whitespace/newline/Markdown response; same-count wrong request; summary substituted for result; omitted ingress event with zero pending counters; steering before/after response persistence; two sessions with identical text; timeout before/after server commit; crash before actual delivery; redaction identical on both output boundaries. TEST-QB-069: preserves_exact_request_and_final_result_with_complete_turn_coverage. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-PRESERVES-EXACT-REQUEST-AND-FINAL-RESULT-WITH-COMPLETE-TURN-COVERAGE: For every actual user request, including steering, the confirmed record preserves its complete request and final response text prepared for delivery, under the captured workspace, native session, MCP session and request identities, subject only to the existing secret policy and this operator-approved storage normalization: U+2013 and U+2014 become U+002D. Those two Unicode dash characters must not be stored; do not bypass the REPL normalization with escaping. After that policy, server readback is ordinally identical to the full expected text, preserving all other Unicode, Markdown, whitespace and newlines without trimming or summarization. A title or summary may be separate metadata but never substitutes for the response. Completion checks the expected request/event/result set, not only empty queues or equal counts. Missing, summarized, truncated, duplicated, misattributed or otherwise modified content blocks successful completion and remains visible for recovery. Cancellation without a final result does not invent one. Replay preserves one logical record and the same normalized full text. A crash after persistence but before delivery must not be represented as proof that the operator received the response. TEST cases: Both prohibited dash characters normalize to ASCII hyphens; literal and escaped input cannot retain prohibited dashes; existing ASCII hyphens and unrelated Unicode remain unchanged; exact whitespace/newline/Markdown response; same-count wrong request; summary substituted for result; omitted ingress event with zero pending counters; steering before/after response persistence; two sessions with identical text; timeout before/after server commit; crash before actual delivery; redaction identical on both output boundaries. TEST-QB-069: preserves_exact_request_and_final_result_with_complete_turn_coverage. TDD: P1.

### TEST-QB-070

AC-QB-VERIFIES-COMPLETE-PINNED-POWERSHELL-RUNTIME-OFFLINE: For the approved PowerShell shared-core contract, an ordinary governed launch on a clean supported host works using the pinned, verified runtime and every mandatory startup module/asset supplied by the artifact, without a user module cache, startup installation or runtime download. Runtime, module, host-interface and platform compatibility are checked together before readiness. Missing, incompatible or shadowed prerequisites give an actionable blocked state without an ungoverned fallback. Preserve the agreed C1-C12 observable behavior through migration. P1 proves the integration on its available execution host; P5 verifies every declared package target using the existing executed-versus-static-only matrix and its honest limitations. TEST cases: Empty module cache and no network; incompatible pwsh/module/REPL versions; wrong architecture; PATH or module shadow; omitted YAML or PowerShell.MCP dependency; supported diagnostic recovery; clean packaged launch; all required target builds present. TEST-QB-070: verifies_complete_pinned_powershell_runtime_offline. TDD: P1. Staged regressions: P5.

**Acceptance Criteria:**
- [ ] AC-QB-VERIFIES-COMPLETE-PINNED-POWERSHELL-RUNTIME-OFFLINE: For the approved PowerShell shared-core contract, an ordinary governed launch on a clean supported host works using the pinned, verified runtime and every mandatory startup module/asset supplied by the artifact, without a user module cache, startup installation or runtime download. Runtime, module, host-interface and platform compatibility are checked together before readiness. Missing, incompatible or shadowed prerequisites give an actionable blocked state without an ungoverned fallback. Preserve the agreed C1-C12 observable behavior through migration. P1 proves the integration on its available execution host; P5 verifies every declared package target using the existing executed-versus-static-only matrix and its honest limitations. TEST cases: Empty module cache and no network; incompatible pwsh/module/REPL versions; wrong architecture; PATH or module shadow; omitted YAML or PowerShell.MCP dependency; supported diagnostic recovery; clean packaged launch; all required target builds present. TEST-QB-070: verifies_complete_pinned_powershell_runtime_offline. TDD: P1. Staged regressions: P5.

### TEST-QB-071

AC-QB-ISOLATES-ALL-VERIFICATION-PROCESSES-FROM-OPERATOR-APPLICATION-STATE: Every required verification fixture and its child processes use isolated application state and explicitly selected test identities, workspace, discovery endpoints and ports before application initialization. Tests must not read live operator credentials, attach to a live operator hub or change operator application state. Seeded external-state canaries and inventories remain unchanged after success, assertion failure, timeout and cancellation. Cleanup affects only resources owned by that test run. Any intentionally live integration fixture uses an explicitly provisioned test account/workspace and cannot silently inherit the operator account. Read-only compiler/package caches may be shared when they contain no operator application identity or mutable product state. TEST cases: Pre-import environment capture; account feature-flag callback; real HOME inherited by a child; parallel fixtures; wrong discovery file/port; failure and timeout cleanup; mocked negative fixture plus a real compiled positive launch; canaries outside the test root. TEST-QB-071: isolates_all_verification_processes_from_operator_application_state. TDD: P1. Staged regressions: P2, P3, P4, P5.

**Acceptance Criteria:**
- [ ] AC-QB-ISOLATES-ALL-VERIFICATION-PROCESSES-FROM-OPERATOR-APPLICATION-STATE: Every required verification fixture and its child processes use isolated application state and explicitly selected test identities, workspace, discovery endpoints and ports before application initialization. Tests must not read live operator credentials, attach to a live operator hub or change operator application state. Seeded external-state canaries and inventories remain unchanged after success, assertion failure, timeout and cancellation. Cleanup affects only resources owned by that test run. Any intentionally live integration fixture uses an explicitly provisioned test account/workspace and cannot silently inherit the operator account. Read-only compiler/package caches may be shared when they contain no operator application identity or mutable product state. TEST cases: Pre-import environment capture; account feature-flag callback; real HOME inherited by a child; parallel fixtures; wrong discovery file/port; failure and timeout cleanup; mocked negative fixture plus a real compiled positive launch; canaries outside the test root. TEST-QB-071: isolates_all_verification_processes_from_operator_application_state. TDD: P1. Staged regressions: P2, P3, P4, P5.

### TEST-QB-072

AC-QB-INVALIDATES-LIVE-AUTHORIZATION-AFTER-TRUST-OR-POLICY-CHANGE: At each ordinary execution and completion authorization boundary, a live context whose relevant signed trust, credentials, artifact authorization or policy has changed cannot authorize new work using its previous validation. It must revalidate the applicable current state or block with supported recovery. In-flight effects and late callbacks retain their original attribution and cannot mark a replacement context ready. Recovery retains the original audit records and cannot silently rebind them to another identity. An unaffected concurrent context continues normally. Supported changes, detection boundaries and in-flight outcome rules must be specified by the slice contract before implementation. TEST cases: Marker/key/policy change between initialization and tool execution; change between verification and completion; change while a tool is already executing; delayed response from old context; failed revalidation; unrelated concurrent workspace; restart with an old outbox. TEST-QB-072: invalidates_live_authorization_after_trust_or_policy_change. TDD: P1.

**Acceptance Criteria:**
- [ ] AC-QB-INVALIDATES-LIVE-AUTHORIZATION-AFTER-TRUST-OR-POLICY-CHANGE: At each ordinary execution and completion authorization boundary, a live context whose relevant signed trust, credentials, artifact authorization or policy has changed cannot authorize new work using its previous validation. It must revalidate the applicable current state or block with supported recovery. In-flight effects and late callbacks retain their original attribution and cannot mark a replacement context ready. Recovery retains the original audit records and cannot silently rebind them to another identity. An unaffected concurrent context continues normally. Supported changes, detection boundaries and in-flight outcome rules must be specified by the slice contract before implementation. TEST cases: Marker/key/policy change between initialization and tool execution; change between verification and completion; change while a tool is already executing; delayed response from old context; failed revalidation; unrelated concurrent workspace; restart with an old outbox. TEST-QB-072: invalidates_live_authorization_after_trust_or_policy_change. TDD: P1.

### TEST-QB-073

AC-QB-RETRIEVES-COMPLETE-TODO-PAGES-UNDER-REFRESH-AND-FILTER-CHANGES: A workspace TODO list larger than one page is retrievable completely under the selected filter without silent omission or duplicate items. Concurrent insertion, update, completion or deletion during traversal produces either a coherent supported view or an explicit restart/stale outcome, never a falsely confirmed complete list. Context/filter changes invalidate late pages. Missing selected items are reported as missing rather than replaced by unrelated items. Traversal and refresh do not mutate TODOs or active work selection. Page bounds and the consistency/restart contract are defined before the read-service slice is implemented. TEST cases: Zero, one, exact-page and multiple-page lists; update/delete at a page boundary; completed filter changes; reused foreign cursor; expired traversal; late old-context page; missing selected item; no model turn or TODO mutation. TEST-QB-073: retrieves_complete_todo_pages_under_refresh_and_filter_changes. TDD: P2. Staged regressions: P3, P4.

**Acceptance Criteria:**
- [ ] AC-QB-RETRIEVES-COMPLETE-TODO-PAGES-UNDER-REFRESH-AND-FILTER-CHANGES: A workspace TODO list larger than one page is retrievable completely under the selected filter without silent omission or duplicate items. Concurrent insertion, update, completion or deletion during traversal produces either a coherent supported view or an explicit restart/stale outcome, never a falsely confirmed complete list. Context/filter changes invalidate late pages. Missing selected items are reported as missing rather than replaced by unrelated items. Traversal and refresh do not mutate TODOs or active work selection. Page bounds and the consistency/restart contract are defined before the read-service slice is implemented. TEST cases: Zero, one, exact-page and multiple-page lists; update/delete at a page boundary; completed filter changes; reused foreign cursor; expired traversal; late old-context page; missing selected item; no model turn or TODO mutation. TEST-QB-073: retrieves_complete_todo_pages_under_refresh_and_filter_changes. TDD: P2. Staged regressions: P3, P4.

### TEST-QB-074

AC-QB-RENDERS-SESSION-LOG-AND-TODO-CONTENT-AS-INERT-DATA: Session Log and TODO content is displayed as data. ANSI/OSC/CSI sequences, HTML, scripts, remote resources and instruction-like text in server fields cannot execute code, alter terminal/window/clipboard state, initiate automatic network access, invoke a tool, mutate records or approve an action. Renderers safely represent such content while preserving the canonical value and existing explicit detail/copy security rules. This holds for summary, detail, error, loading-to-loaded updates and restored views in both TUI and desktop. TEST cases: OSC clipboard and hyperlink escapes; CSI cursor controls; HTML/script and remote image content; malformed Unicode; instruction-like text; status/error field injection; narrow live/restored views; explicit safe detail and copy. TEST-QB-074: renders_session_log_and_todo_content_as_inert_data. TDD: P2. Staged regressions: P3, P4.

**Acceptance Criteria:**
- [ ] AC-QB-RENDERS-SESSION-LOG-AND-TODO-CONTENT-AS-INERT-DATA: Session Log and TODO content is displayed as data. ANSI/OSC/CSI sequences, HTML, scripts, remote resources and instruction-like text in server fields cannot execute code, alter terminal/window/clipboard state, initiate automatic network access, invoke a tool, mutate records or approve an action. Renderers safely represent such content while preserving the canonical value and existing explicit detail/copy security rules. This holds for summary, detail, error, loading-to-loaded updates and restored views in both TUI and desktop. TEST cases: OSC clipboard and hyperlink escapes; CSI cursor controls; HTML/script and remote image content; malformed Unicode; instruction-like text; status/error field injection; narrow live/restored views; explicit safe detail and copy. TEST-QB-074: renders_session_log_and_todo_content_as_inert_data. TDD: P2. Staged regressions: P3, P4.

### TEST-QB-075

AC-QB-RECOVERS-PREFERENCE-WRITE-PROGRESS-AFTER-WRITER-FAILURE: After a preference writer terminates unexpectedly at any persistence step, a new invocation can read a complete valid old or new document and make a subsequent valid save within the slice contract recovery bound, without manual deletion of abandoned coordination state. Recovery cannot steal a live writer ownership or discard unrelated valid fields. If the environment prevents recovery, report the unsaved state and keep usable last-good presentation instead of hanging or claiming persistence. The recovery bound and writer-ownership outcomes are fixed before implementation; no particular locking mechanism is prescribed. TEST cases: Kill before temporary write, during write, before/after replacement and while holding any coordination resource; restart then save; concurrent live writer; permission failure; unrelated-field preservation; bounded failure diagnostic. TEST-QB-075: recovers_preference_write_progress_after_writer_failure. TDD: P3.

**Acceptance Criteria:**
- [ ] AC-QB-RECOVERS-PREFERENCE-WRITE-PROGRESS-AFTER-WRITER-FAILURE: After a preference writer terminates unexpectedly at any persistence step, a new invocation can read a complete valid old or new document and make a subsequent valid save within the slice contract recovery bound, without manual deletion of abandoned coordination state. Recovery cannot steal a live writer ownership or discard unrelated valid fields. If the environment prevents recovery, report the unsaved state and keep usable last-good presentation instead of hanging or claiming persistence. The recovery bound and writer-ownership outcomes are fixed before implementation; no particular locking mechanism is prescribed. TEST cases: Kill before temporary write, during write, before/after replacement and while holding any coordination resource; restart then save; concurrent live writer; permission failure; unrelated-field preservation; bounded failure diagnostic. TEST-QB-075: recovers_preference_write_progress_after_writer_failure. TDD: P3.

### TEST-QB-076

AC-QB-BOUNDS-INDIVIDUAL-RECORD-AND-DETAIL-PAYLOAD-PROCESSING: A single oversized or malformed record, detail value or streamed response cannot cause unbounded transport buffering or UI work. The slice contract defines supported byte/item limits and recoverable boundary outcomes before implementation. Supported complete data remains available without silent loss; an over-limit or malformed response is explicitly failed/stale with actionable expansion or recovery behavior and is never shown as confirmed complete truncated data. Cancellation/context change releases work and prevents late rendering under another context. Ordinary navigation and governance remain responsive. TEST cases: One huge item in a small page; exact byte limit and one over; many small items; malformed encoding; endless chunk stream; cancellation midway; repeated expansion; old-context completion; full supported data remains available. TEST-QB-076: bounds_individual_record_and_detail_payload_processing. TDD: P2. Staged regressions: P3, P4.

**Acceptance Criteria:**
- [ ] AC-QB-BOUNDS-INDIVIDUAL-RECORD-AND-DETAIL-PAYLOAD-PROCESSING: A single oversized or malformed record, detail value or streamed response cannot cause unbounded transport buffering or UI work. The slice contract defines supported byte/item limits and recoverable boundary outcomes before implementation. Supported complete data remains available without silent loss; an over-limit or malformed response is explicitly failed/stale with actionable expansion or recovery behavior and is never shown as confirmed complete truncated data. Cancellation/context change releases work and prevents late rendering under another context. Ordinary navigation and governance remain responsive. TEST cases: One huge item in a small page; exact byte limit and one over; many small items; malformed encoding; endless chunk stream; cancellation midway; repeated expansion; old-context completion; full supported data remains available. TEST-QB-076: bounds_individual_record_and_detail_payload_processing. TDD: P2. Staged regressions: P3, P4.


## TEST-REQAC-LIVE

### TEST-REQAC-LIVE-001

Live criteria round-trip works

**Acceptance Criteria:**
- [ ] Criterion A
- [x] Criterion B (evidence: passed via integration test)


## TEST-SUPPORT

### TEST-SUPPORT-010

Traceability audit coverage for the original broad FR-SUPPORT-010 support surface row. This broad parent row predates the later FR-SUPPORT-010A through FR-SUPPORT-010F split and maps to this explicit audit TEST ID while split child rows retain their dedicated support test IDs.


### TEST-SUPPORT-010A-1

Given a `SessionLogService` constructed with a non-null `WorkspaceContext`, when `SubmitAsync` persists a session, then `SessionLogEntity.WorkspaceId` and every child entity's `WorkspaceId` equal the context's `WorkspacePath`. **Covered by:** `SessionLogServiceTests.SubmitAsync_StampsWorkspaceIdOnSessionEntity`, `SessionLogServiceTests.SubmitAsync_StampsWorkspaceIdOnEveryChildEntity`


### TEST-SUPPORT-010A-2

Given a `SessionLogService` constructed with `workspaceContext: null` and a DbContext without `_workspaceId`, when `SubmitAsync` persists a session, then `SessionLogEntity.WorkspaceId` remains empty string. **Covered by:** `SessionLogServiceTests.SubmitAsync_WithNullWorkspaceContext_KeepsWorkspaceIdEmpty`


### TEST-SUPPORT-010B-1

Given a malformed POST body that fails JSON deserialization against `UnifiedSessionLogDto`, when the controller returns 400, then the response content-type is `application/problem+json` and the errors object contains `$.workspace` (or the offending field path), never the `dto` parameter name. **Covered by:** `SessionLogControllerTests.WhenPostingMalformedWorkspaceFieldThenReturnsProblemDetailsWithoutDtoKey`


### TEST-SUPPORT-010B-2

Given a POST body missing `sourceType`, when domain validation rejects it, then the response is `application/problem+json` with `sourceType` cited (not the legacy `{"error":"..."}` plain shape). **Covered by:** `SessionLogControllerTests.WhenPostingMissingSourceTypeThenReturnsProblemDetails`


### TEST-SUPPORT-010C-1

Given a successful POST to `/mcpserver/sessionlog`, when `GET /mcpserver/sessionlog/{agent}/{sessionId}` is called under the same workspace context, then the response is 200 OK with the round-tripped session. **Covered by:** `SessionLogControllerTests.WhenPostingThenGetBySessionIdReturnsRecord`


### TEST-SUPPORT-010C-2

Given a session exists, when `POST /mcpserver/sessionlog/{agent}/{sessionId}/turn` carries a `UnifiedRequestEntryDto`, then 201 is returned and the subsequent GET shows the appended turn. **Covered by:** `SessionLogControllerTests.WhenPostingTurnViaRestThenTurnIsRetrievable`, `SessionLogServiceTests.UpsertTurnAsync_NewTurn_AppendsWithoutDeletingSiblings`


### TEST-SUPPORT-010C-3

Given the turn-append route, when PUT is used instead of POST, then 405 is returned with `Allow: POST`. **Covered by:** `SessionLogControllerTests.WhenPuttingTurnRouteThenReturns405WithAllowHeader`


### TEST-SUPPORT-010E

Integration tests: open idempotent, begin creates in_progress, complete merges+finalizes with evidence gate, fail records note, missing session 404.


### TEST-SUPPORT-010F

SQLite tests: partial session submit preserves omitted title/model; sparse turn submit preserves omitted response/queryText and prior collections.


### TEST-SUPPORT-014

Integration tests verify session log operations: open idempotent, begin creates in_progress, complete merges and finalizes with evidence gate, fail records note, missing session returns 404.

**Acceptance Criteria:**
- [x] Open operation is idempotent
- [x] Begin creates session in in_progress state
- [x] Complete merges and finalizes with evidence gate
- [x] Fail records note in session

### TEST-SUPPORT-015

SQLite tests verify that partial session submit preserves omitted title/model and sparse turn submit preserves omitted response/queryText and prior collections.

**Acceptance Criteria:**
- [x] Partial session submit preserves omitted title and model fields
- [x] Sparse turn submit preserves omitted response and queryText fields
- [x] Prior collections are preserved during partial updates

### TEST-SUPPORT-016

When SessionLogService with a non-null WorkspaceContext calls SubmitAsync, SessionLogEntity.WorkspaceId and every child entity's WorkspaceId equal the context's WorkspacePath. This ensures proper workspace isolation for session logs.

**Acceptance Criteria:**
- [x] SessionLogEntity.WorkspaceId matches context WorkspacePath
- [x] Every child entity's WorkspaceId matches context WorkspacePath

### TEST-SUPPORT-017

When SessionLogService is constructed with workspaceContext: null and a DbContext without _workspaceId, SubmitAsync persists a session with SessionLogEntity.WorkspaceId remaining empty string.

**Acceptance Criteria:**
- [x] WorkspaceId remains empty string when workspace context is null
- [x] Session persists successfully without workspace context

### TEST-SUPPORT-018

When a malformed POST body fails JSON deserialization against UnifiedSessionLogDto, the controller returns 400 with application/problem+json content-type and errors object contains the field path (e.g., $.workspace), never the dto parameter name.

**Acceptance Criteria:**
- [x] Response content-type is application/problem+json
- [x] Errors object contains field path ($.workspace) not parameter name

### TEST-SUPPORT-019

When a POST body is missing sourceType, domain validation rejects it with application/problem+json response citing sourceType (not legacy {"error":"..."} plain shape).

**Acceptance Criteria:**
- [x] Response is application/problem+json format
- [x] sourceType field is cited in error response

### TEST-SUPPORT-020

When a successful POST to /mcpserver/sessionlog completes, GET /mcpserver/sessionlog/{agent}/{sessionId} under the same workspace context returns 200 OK with the round-tripped session.

**Acceptance Criteria:**
- [x] POST to /mcpserver/sessionlog succeeds
- [x] GET /mcpserver/sessionlog/{agent}/{sessionId} returns 200 OK
- [x] Response contains the round-tripped session data

### TEST-SUPPORT-021

When the turn-append route receives a POST to /mcpserver/sessionlog/{agent}/{sessionId}/turn with a UnifiedRequestEntryDto, 201 is returned and the subsequent GET shows the appended turn.

**Acceptance Criteria:**
- [x] POST to turn route returns 201 Created
- [x] Subsequent GET shows the appended turn

### TEST-SUPPORT-022

When PUT is used on the turn-append route instead of POST, the endpoint returns 405 Method Not Allowed with 'Allow: POST' header.

**Acceptance Criteria:**
- [x] PUT request returns 405 Method Not Allowed
- [x] Response includes Allow: POST header

### TEST-SUPPORT-024

Validates FR-SUPPORT-016 ac-1 to ac-4 and ac-6 to ac-8 and TR-SUPPORT-CORE-016 ac-1: SessionLogServiceReplaceDeleteTests for the existing behavior, and the PLAN-SESSIONTRIAGEFIX-001 A7, A8 and A9 tests (SessionLogServiceTests, SessionLogClientRequestBodyTests, SessionLogControllerDeleteItemTests, and SessionLogDeleteItemRoutingTests on a temporary instance).

**Acceptance Criteria:**
- [ ] FR-SUPPORT-016 ac-1 to ac-4 and TR-SUPPORT-CORE-016 ac-1: SessionLogServiceReplaceDeleteTests ReplaceTurnAsync_ClearsOmittedScalarsAndCollections, ReplaceTurnAsync_PreservesWorkspaceStampOnChildren, ReplaceTurnSectionAsync_ReplacesOnlyNamedSection, ReplaceTurnSectionAsync_EmptyPayload_ClearsSection, ClearTurnSectionAsync_RemovesAllItemsInSection, UpsertTurnAsync_StaysAdditive_DoesNotRemoveExistingItems, DeleteTurnItemAsync_StringSection_RemovesByValue, DeleteTurnItemAsync_Commit_RemovesBySha, DeleteTurnItemAsync_Action_RemovesByOrder, DeleteTurnItemAsync_UnknownKey_ReturnsFalse and ReplaceTurnSectionAsync_UnknownSection_Throws pass.
- [ ] FR-SUPPORT-016 ac-6 (PLAN-SESSIONTRIAGEFIX-001 A7): the ordinal mock gate and the three ordinal and delete cases named there pass.
- [ ] FR-SUPPORT-016 ac-7 (PLAN-SESSIONTRIAGEFIX-001 A8): the client mock gate and request case, the two controller cases and the two routing cases on a temporary instance named there pass.
- [ ] FR-SUPPORT-016 ac-8 (PLAN-SESSIONTRIAGEFIX-001 A9): the null-element mock gate and the null-list, null-submit and empty-list cases named there pass.
- [ ] FR-SUPPORT-016 ac-6 for concurrent writes and TR-SUPPORT-CORE-016 ac-4: the mock gate ConcurrentTurnWriteOutcomeAssertion_AcceptsDistinctOrRetryableRefusalAndRejectsDuplicateOrPartialWrite (QBrainAi.Support.Mcp.Tests; it also rejects two first inserts stored as two turn rows), then TurnWrites_InterleavedOnOneTurn_StoreDistinctOrdinalsOrRefuseRetryably (a file SQLite database; the second writer runs between the first writer's read and save, for a PATCH, a dialog append and a section replace), TurnWrites_TwoFirstInsertsOfOneRequestId_LeaveOneTurnRow (two PATCHes that each create the same new turn, interleaved the same way: one turn row remains, holding both writes' items with distinct ordinals) and SessionLogConcurrentTurnWriteIntegrationTests (concurrent dialog appends to one turn on SQLite, PostgreSQL and SQL Server temporary instances, every refusal retryable and retried, every stored ordinal distinct) pass; for ac-4's retry, the mock gate UniqueRaceAssertion_AcceptsOneRetriedUpdateAndRejectsMissingRetryOrDuplicate (SessionLogServiceTests), then UpsertTurnAsync_UniqueSessionLogTurnsRace_RetriesOnceAndUpdates, which forces the unique violation inside the service's own transaction and commits the winning row after the rollback, passes: the retry runs once, in a fresh transaction, and updates that row, leaving one turn row (no caller reaches this path in production today, because UpsertTurnAsync serializes its read and write whenever no transaction is open and no caller holds one) (PLAN-SESSIONTRIAGEFIX-001 A7 follow-up; operator decision 2026-10-16 "Keep retry, revert ac-1 (Recommended)").


## TEST-TIMER

### TEST-TIMER-001

Run the same scenario and assertions against independently scripted ITimerService/ITimerHandle mocks and both real services. Correct mock and deliberate negative responses must yield a green outer mock gate before product edits. Cover blocked cancellation registration, overlapping Restart against Stop and Dispose, new run after Stop, final Dispose, repeated shutdown, and reentrant calls.

**Acceptance Criteria:**
- [ ] Mock contract gate passes with zero failures/skips and rejects forbidden restart, stale token, and restart-after-dispose behaviors as expected negative controls.
- [ ] The same contract tests pass against Core and UI.Core, and all four reproduced race cases no longer require external rescue.
- [ ] Full five-project Manager suites, extension tests, and deployment-script tests have zero failures/skips before acceptance; deferred Claude HV must review all changed code/tests/docs before Phase 2 closure.


## TEST-TRIAGE

### TEST-TRIAGE-001

Unit and contract tests cover triage dashboard bucketing data, group/report/result rendering inputs, empty/error states, workspace filtering, and typed client dispatch for Director and MCP Web consumers.

**Acceptance Criteria:**
- [ ] Service tests cover dashboard queue composition, run history/result mapping, workspace isolation, and empty data.
- [ ] Controller tests cover dashboard, run query, run detail, and not-found/error envelopes.
- [ ] Client tests cover new typed triage methods and query-string dispatch.

### TEST-TRIAGE-002

Unit and client tests cover triage-created TODO listing, workspace filtering, missing TODO anchors, group/run context mapping, and typed client dispatch.

**Acceptance Criteria:**
- [x] Service tests verify TODO ID and CreatedAtUtc values come from TodoRecordEntity and remain workspace-scoped. (evidence: TriageServiceTests.QueryCreatedTodosAsync_ReturnsTodoIdsCreatedAtUtcAndTriageContext)
- [x] Controller tests verify the read-only endpoint returns the service result. (evidence: TriageControllerTests.QueryCreatedTodosAsync_ReturnsCreatedTodoIndex)
- [x] Client tests verify the typed triage TODO method calls the expected URL with workspace filters. (evidence: TriageClientTests.QueryCreatedTodosAsync_SendsWorkspaceFilter)


## TEST-WEB

### TEST-WEB-001

Unit and UI tests prove FR-WEB-001 cockpit composition and refresh from MCP APIs.

**Acceptance Criteria:**
- [ ] OrchestrationDashboardTests fail before implementation and pass after for fleet+bank+header.
- [ ] Refresh test uses mocked clients, not live HTTP.

### TEST-WEB-002

Tests prove FR-WEB-002 workspace-as-mission binding and isolation.

**Acceptance Criteria:**
- [ ] Switching workspace changes TODO and pool queries' workspace path.
- [ ] No test creates a .prompter-hawk directory as a prerequisite.

### TEST-WEB-003

Tests prove FR-WEB-003 status mapping and start/stop/recycle/all against AgentPoolClient mocks.

**Acceptance Criteria:**
- [ ] Each status enum maps to a visible state.
- [ ] Start All invokes start per agent.
- [ ] Recycle invokes AgentPoolClient.RecycleAgentAsync (or the recycle endpoint) for the selected agent.

### TEST-WEB-004

Tests prove FR-WEB-004 lane derivation and TodoClient usage.

**Acceptance Criteria:**
- [ ] Each lane has a fixture TODO that only appears there.
- [ ] Create path is asserted against TodoClient, not file IO.

### TEST-WEB-005

Tests prove FR-WEB-005 fire-and-forget parallel pickup.

**Acceptance Criteria:**
- [ ] Two idle agents receive two TODOs without a third prompt.
- [ ] A simulated browser close does not call cancel.

### TEST-WEB-006

Tests prove FR-WEB-006 schedule persist and fire while UI is closed.

**Acceptance Criteria:**
- [ ] Scheduler test advances fake time and creates a pending TODO.
- [ ] Disable schedule test asserts no further creates.

### TEST-WEB-007

Tests prove FR-WEB-007 workspace/agent/TODO merge order.

**Acceptance Criteria:**
- [ ] Merge unit test documents order workspace, agent, TODO.
- [ ] Agent override wins over workspace for the same key.

### TEST-WEB-008

Tests prove FR-WEB-008 one-click retry payload.

**Acceptance Criteria:**
- [ ] Retry includes original description and context layers.
- [ ] Retry is one UI action in the test harness.

### TEST-WEB-009

Tests prove FR-WEB-009 session-log streaming.

**Acceptance Criteria:**
- [ ] Fake SSE emits dialog items that appear in the peek panel.
- [ ] Completed TODO history test does not require a live agent.

### TEST-WEB-010

Tests prove FR-WEB-010 charts and daily metrics.

**Acceptance Criteria:**
- [ ] Baseline comparison color is asserted for above and below rates.
- [ ] Peak parallelism is computed from overlapping working intervals.
- [ ] Fixture data asserts lines added, lines removed, and files analyzed as distinct fields.

### TEST-WEB-011

Tests prove FR-WEB-011 non-blocking feedback.

**Acceptance Criteria:**
- [ ] Other agents remain in_progress while one waits for feedback.
- [ ] Submit feedback calls TODO or session API, not a local-only flag.

### TEST-WEB-012

Tests prove FR-WEB-012 idle proposals stay tentative.

**Acceptance Criteria:**
- [ ] Idle + enabled orchestrator creates tentative TODO.
- [ ] Tentative is not dispatched.

### TEST-WEB-013

Tests prove FR-WEB-013 allow/deny fail-closed.

**Acceptance Criteria:**
- [ ] Deny .env is persisted via policy API mock.
- [ ] Denied tool attempt is rejected in the test double.

### TEST-WEB-014

Tests prove FR-WEB-014 per-agent provider/model.

**Acceptance Criteria:**
- [ ] Two agents persist two providers.
- [ ] No markup/proxy configuration is introduced.

### TEST-WEB-015

Tests prove FR-WEB-015 SHA rendering from session-log commit actions.

**Acceptance Criteria:**
- [ ] Fixture commit action renders SHA.
- [ ] Missing action renders no SHA.

### TEST-WEB-016

Tests prove FR-WEB-016 no prompt/file telemetry.

**Acceptance Criteria:**
- [ ] Bundle/config scan fails on analytics prompt sinks.
- [ ] Redaction test covers API key patterns already used in session logs.

### TEST-WEB-017

Tests prove FR-WEB-017 desktop and mobile layout.

**Acceptance Criteria:**
- [ ] 1280px test asserts fleet and bank visible.
- [ ] 390px test asserts primary controls reachable.

### TEST-WEB-018

Tests prove FR-WEB-018 blocked lane and cycle rejection.

**Acceptance Criteria:**
- [ ] Incomplete prereq places TODO in blocked.
- [ ] Cycle create is rejected.

### TEST-WEB-019

Tests prove FR-WEB-019 prompt survives recycle.

**Acceptance Criteria:**
- [ ] Recycle after edit still returns new prompt.
- [ ] Clear restores default.

### TEST-WEB-020

Tests prove FR-WEB-020 server-side cap enforcement.

**Acceptance Criteria:**
- [ ] Exceeded hourly cap fails enqueue in API test, not only UI.
- [ ] Clearing cap allows enqueue.

<!-- mcp-wiki-footer:begin -->
This wiki was generated by QBrain. [Explore the QBrain project on GitHub](https://github.com/sharpninja/McpServer).
<!-- mcp-wiki-footer:end -->
