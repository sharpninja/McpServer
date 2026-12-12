# QBrain.AI

Standalone repository for `QBrainAi.Support.Mcp`, the MCP context server used for todo management, session logs, context search, repository operations, and GitHub issue sync.

## What This Server Provides

- HTTP API with Swagger UI
- MCP Streamable HTTP transport (`POST /mcp-transport`; no API key)
- MCP over STDIO transport (`--transport stdio`)
- Single-port multi-tenant workspace hosting via `X-Workspace-Path` header
- Database-backed TODO storage following `Mcp:Database:Provider`; `docs/Project/TODO.yaml` is a read-only projection (TR-MCP-CFG-007)
- Permanent local audit ledgers with versioned compressed payloads and SQL Server runtime-role protection
- Use case domain: `/qbrainai/usecases` (CRUD, structure, FR Realizes links, coverage, diagram-graph, approval/product) and first-party UI at `/usecases/`
- Three-tier workspace resolution: header → API key reverse lookup → default
- Optional interaction logging and Parseable sink support

## Repository Layout

- `src/QBrainAi.Support.Mcp` - server application
- `tests/QBrainAi.Support.Mcp.Tests` - unit tests
- `tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests` - integration tests that depend on the environment (filesystem, processes, provider databases)
- `tests/QBrainAi.Support.Mcp.IntegrationTests` - integration tests against an in-process server
- `MCP-SERVER.md` - detailed operational and configuration guide
- `AZURE-PIPELINES.md` - Azure DevOps CI/CD variables and retention notes
- `scripts` - run, validate, test, migration, extension, and packaging scripts
- `azure-pipelines.yml` - Azure DevOps pipeline (build/test/artifacts/MSIX/docs quality/package publish)

## Prerequisites

- .NET SDK from `global.json`
- PowerShell 7+
- Windows SDK tools (`makeappx.exe`) for MSIX packaging
- Optional: GitHub CLI (`gh`) for GitHub issue endpoints

## Quick Start

1. Restore and build:

```powershell
./build.ps1 Compile --configuration Staging
# or: dotnet restore QBrainAi.sln && dotnet build QBrainAi.sln -c Staging
```

1. Run the default instance:

```powershell
./build.ps1 StartServer --instance default
# or: dotnet run --project src\QBrainAi.Support.Mcp\QBrainAi.Support.Mcp.csproj -c Staging -- --instance default
```

1. Open Swagger:

```text
http://localhost:7147/swagger
```

## Run Modes

### HTTP mode

```powershell
dotnet run --project src\QBrainAi.Support.Mcp\QBrainAi.Support.Mcp.csproj -c Staging -- --instance default
```

### STDIO MCP mode

```powershell
dotnet run --project src\QBrainAi.Support.Mcp\QBrainAi.Support.Mcp.csproj -c Staging -- --transport stdio --instance default
```

## Configuration

Primary config section: `Mcp`.

Important keys:

- `Mcp:Port`
- `Mcp:RepoRoot`
- `Mcp:DataSource`
- `Mcp:TodoFilePath`
- `Mcp:TodoStorage:Provider` (`database`; `sqlite` is a deprecated alias for `database`, and the removed `yaml` value fails fast per TR-MCP-CFG-007)
- `Mcp:TodoStorage:SqliteDataSource`
- `Mcp:Database:AutoMigrate` (default `true`; set `false` for a SQL Server runtime principal without schema privileges after an administrator applies migrations)
- `Mcp:GraphRag:*` (GraphRAG enablement, query defaults, backend command, concurrency)
- `Mcp:TurnTransactions:*` (coordinator + keyserver). Repo default `Enabled: false`. Live box MCP keeps `Enabled: true` for QuadBrain. Keyserver signing is QuadBrain/brain-slot only (`TurnTransactionKeyserverScope`; FR-MCP-173). First-party adapters bypass the coordinator.
- `Mcp:Triage:*` (asynchronous triage research runner: `AgentPath`, `ExecutionStrategy`, quiet period, fallback tiers). `AgentModel: auto` is a sentinel meaning "let the agent CLI pick its default model"; the Grok strategy omits `--model` for it and pins effort to `high` (current Grok CLIs reject `max`)
- `Mcp:Instances:{name}:*` (per-instance overrides)

Environment overrides:

- `PORT` - highest-priority runtime port override
- `MCP_INSTANCE` - instance selection when `--instance` is not passed
- Do not keep Parseable, OAuth, or other runtime secrets in shared repo config. Inject them through environment variables, secure host configuration, or machine-local overrides.

### Example `Mcp:Instances`

```json
{
  "Mcp": {
    "Instances": {
      "default": {
        "Port": 7147,
        "RepoRoot": ".",
        "DataSource": "mcp.db",
        "TodoFilePath": "docs/Project/TODO.yaml",
        "TodoStorage": {
          "Provider": "database",
          "SqliteDataSource": "mcp.db"
        }
      },
      "alt-local": {
        "Port": 7157,
        "RepoRoot": "temp_test",
        "DataSource": "mcp-alt.db",
        "TodoFilePath": "docs/Project/TODO.yaml",
        "TodoStorage": {
          "Provider": "database",
          "SqliteDataSource": "mcp-alt.db"
        }
      }
    }
  }
}
```

## Multi-Instance and Storage Validation

Run two configured instances:

```powershell
./build.ps1 StartServer --instance default
./build.ps1 StartServer --instance alt-local
```

Smoke test both instances:

```powershell
./build.ps1 TestMultiInstance --first-instance default --second-instance alt-local
```

Migrate todo data between backends:

```powershell
.\scripts\Migrate-McpTodoStorage.ps1 -SourceBaseUrl http://localhost:7147 -TargetBaseUrl http://localhost:7157
```

## Build System

Build-related tasks are available as Nuke targets via `./build.ps1`. See the [Build System section in README.md](../README.md#build-system) for the full target list.

## Common Scripts And Service Updates

Update installed Windows and Linux services with the Nuke `UpdateService` target. Run the Windows command from elevated PowerShell 7:

```powershell
pwsh.exe -NoLogo -NoProfile -NonInteractive -File .\build.ps1 UpdateService
```

On Linux, run the same target as root from the repository root. Its defaults are `mcpserver.service` and `/opt/mcpserver/app`.

```powershell
sudo pwsh -NoLogo -NoProfile -NonInteractive -File ./build.ps1 UpdateService --skip-version-bump
```

The target publishes the replacement before stopping the service, preserves configuration and data, then starts the service and checks health. Use `--service-name`, `--install-path`, and `--port` to select an existing installation explicitly.

PLAN-TXNKEYSERVER-001 closed on the Linux box MCP after `develop` `8f30caf` was published/swapped to `/opt/mcpserver`. Live proof on that box: TODO, session-log, and requirements mutations with `TurnTransactions.Enabled=true` and no keyserver errors.

The following operational/admin scripts are lower-level helpers for local development, diagnostics, or migration tasks. Do not use them as the normal Windows service redeploy path:

- `scripts/Run-QBrainAi.ps1` - direct local run helper
- `scripts/Manage-McpService.ps1` - install/start/stop/remove Windows service
- `scripts/Migrate-McpTodoStorage.ps1` - todo backend migration

## QuadBrain-only keyserver

Shipped on `develop` (`facbb3a6` in `8f30caf`) and live on the Linux box MCP.

`TurnTransactionKeyserverScope` (`src/QBrainAi.TransactionSecurity/TurnTransactionKeyserverScope.cs`):

- `RequiresKeyserver` is true only for publisher party prefix `brain-slot:` or operation prefix `brain-slot.` / `quadbrain.`
- `ShouldBypassCoordinator` is true when the coordinator is null or `RequiresKeyserver` is false

Wired into all `TransactionGated*` adapters, `TransactionalTodoWorkflow`, federation apply, requirements ingest, context mutations, federation control, and STDIO context mutations. `TurnTransactionCoordinator.ExecuteAsync` also skips `SignManifestAsync` unless `RequiresKeyserver`.

Still gated: `BrainSlotInvocationService` (`brain-slot.invoke`) and `QuadBrainOrchestrationService` (`brain-slot.weight-update`). Still fail-closed: `RepairWorkspaceStampsAsync`.

Keep live `Mcp:TurnTransactions:Enabled=true` for QuadBrain. Do not flip that flag off to unblock general-agent writes.

Box requirements restore: FR-MCP-173, TR-MCP-TXNKEY-001, TEST-MCP-221 plus mapping; FR-MCP-120 carve-out; TEST-MCP-161 retarget. Prior unit-suite HV AGREEs: `docs/receipts/hostile-validator-20260917T174749Z.md`, `docs/receipts/hostile-validator-20260917T184144Z.md`. Box deploy: `docs/receipts/implementer-txnkeyserver-box-deploy-20260919T154640Z.md`. Done-claim HV AGREE Accuracy 99 Completeness 98: `docs/receipts/hostile-validator-20260919T162808Z.md` (json twin + `docs/receipts/hv/20260919T162808Z-txnkeyserver-box-deploy-done-claim.*.jsonl`). Prior DISAGREE history: `docs/receipts/hostile-validator-20260919T161130Z.md`. Integration/Validation/Review were not run.

## GraphRAG

GraphRAG is workspace-scoped and disabled by default. When enabled, it can enhance `/qbrainai/context/search` and is also exposed directly through:

- `GET /qbrainai/graphrag/status`
- `POST /qbrainai/graphrag/index`
- `POST /qbrainai/graphrag/query`

Key behavior:

- Per-workspace GraphRAG state under `Mcp:GraphRag:RootPath`
- Index locking per workspace (single active index job by default)
- Explicit status lifecycle fields (`state`, `activeJobId`, failure metadata, artifact version)
- Fallback to context search when GraphRAG is disabled, uninitialized, not indexed, or backend execution fails
- Do not store backend secrets in repo config; inject runtime secrets via environment or secure host configuration

Example config:

```json
{
  "Mcp": {
    "GraphRag": {
      "Enabled": true,
      "EnhanceContextSearch": true,
      "RootPath": "mcp-data/graphrag",
      "DefaultQueryMode": "local",
      "DefaultMaxChunks": 20,
      "IndexTimeoutSeconds": 600,
      "QueryTimeoutSeconds": 120,
      "BackendCommand": "",
      "BackendArgs": "{operation} --graphRoot {graphRoot} --workspace {workspacePath}",
      "MaxConcurrentIndexJobsPerWorkspace": 1,
      "ArtifactVersion": "v1"
    }
  }
}
```

### GraphRAG Observability

Track these operational indicators during rollout:

- Index duration (`lastIndexDurationMs`) and active job contention (`index_conflict`)
- Fallback rate (`fallbackUsed` and `fallbackReason`) per query mode
- Failure categories (`failureCode`) and backend stderr patterns
- Indexed corpus drift (`lastIndexedDocumentCount` vs expected input volume)

### GraphRAG Rollout Checklist

1. Keep `Mcp:GraphRag:Enabled=false` in shared defaults.
2. Enable GraphRAG in one pilot workspace and run `scripts/Test-GraphRagSmoke.ps1`.
3. Verify fallback rate and failure codes remain acceptable under real workload.
4. Expand enablement workspace-by-workspace.
5. Keep external backend optional; if unavailable, ensure fallback path remains healthy.

## Build and Test

```powershell
./build.ps1 Compile --configuration Staging
./build.ps1 Test
```

## API Surface

Main endpoints:

- `/qbrainai/todo`
- `/qbrainai/handoff` - ingest, get run, and approve (`/ingest`, `/runs/{runId}`, `/runs/{runId}/approve`). See `docs/Handoff-Ingestion.md`.
- `/qbrainai/sessionlog`
- `/qbrainai/context`
- `/qbrainai/repo`
- `/qbrainai/gh`
- `/qbrainai/sync`
- `/qbrainai/usecases` - use case aggregates, structure, FR links, coverage, diagram-graph (UML canvas schema v1), sequence/UML diagram export, approval/product
- `/usecases/` - first-party Use Case Manager static UI (REST-only; deploy via Nuke `UpdateService`)
- `/qbrainai/memory` - remember/recall/explore/consolidate/promote/versions/revert plus compat CRUD (`GET/POST/PUT/DELETE /qbrainai/memory`, `POST .../remember|recall|explore|consolidate|promote`, `GET .../{id}/versions`, `POST .../{id}/revert`)
- `/memory/` - first-party Memory UI static assets from `wwwroot/memory` (REST-only; included in publish output / Linux service package; deploy via Nuke `UpdateService`)
- STDIO/MCP tools: `memory_remember`, `memory_recall`, `memory_explore`, `memory_consolidate`, `memory_promote`, `memory_revert`, plus compat `memory_list|get|add|update|remove` (`docs/stdio-tool-contract.json`)
- REPL: `workflow.memory.*` (same verb names). Typed client: `QBrainAiClient.Memory`
- REQUIRED MEMORIES: all eight official plugins inject Effective raw `Content` (or legacy `Text`) at host request boundaries (`skills/memory` + `memory-descriptor.json` + always-on host injection). Empty set is `REQUIRED MEMORIES` / `- None`. Title/summary/confidence/tags are never injected. See `docs/context/memory.md`.
- Memory plugin efficacy pack: `docs/benchmarks/memory-prompt-pack-v1.yaml` (smoke/regression; tokens primary). Real efficiency bench: `docs/benchmarks/memory-prompt-pack-v2-multiturn.yaml`. Eight-plugin stub v2: `docs/benchmarks/results/memory-bench-multiturn-20260919T091800Z.md`. Default CI plugin remains grok; `-Plugin all` is unblocked after H7a `agree:true`. See `docs/benchmarks/README.md`.
- Hebbian explore edges stay off unless `Mcp:Memory:Hebbian:Enabled` or the request override is true.
- `/qbrainai/agent-help` - Agent Help sessions for QBrain.AI issue diagnosis (create session, submit turn, status, transcript, SSE/WebSocket streaming)
- `/qbrainai/sessionlog/ingest/path` and `/qbrainai/sessionlog/ingest/upload` - provider transcript import
- `/health` - liveness only (`status`, `version`, `nonce` echo, `checks`). The payload `storage` field is `reachable` or `unreachable`. A storage-only outage does not flip `/health` off Healthy and does not change the nonce echo (TR-MCP-HEALTH-003). Startup migrate/probe failures that classify as backend-unavailable leave the process up for `/health`; mutating `/qbrainai/*` work then returns `backend_unavailable`.
- `/mcp-transport` - MCP Streamable HTTP JSON-RPC. No API key required.
- `/swagger`

### Transcript Ingestion Limits

Transcript size ceilings are `Int32.MaxValue` (2,147,483,647) for the upload request body, expanded archive
content, per source file, per JSONL line, and records per bundle. JSONL sources stream line by line rather than
being read whole, so a large transcript does not have to fit in memory at once. Agent transcripts that carry a
full tool result on a single line therefore import without special handling.

Guards against hostile archives keep their original values and are not affected by those ceilings: a maximum of
10,000 archive entries, a decompression ratio ceiling of 20:1, rejection of ZIP symlink entries, and rejection of
paths that escape the upload root. Exceeded limits return 413; malformed or unsafe inputs return 400.

## Products

Host-local products (`PROD-*` keys such as `PROD-MCPSERVER`) map workspaces together so members can union FR/TR/TEST/layers into `GET /qbrainai/requirements/effective` (default `productScope=product`). Rows stay in the origin workspace and are tagged with `originWorkspaceId`. Context source `product-requirements` synthesizes those texts; sibling source files are never included. REST lives at `/qbrainai/products`. MCP tools are `product_*` plus `requirements_effective`. Typed client is `QBrainAiClient.Products`. Acceptance criteria travel with the effective union. `ProductClient.RemoveMemberAsync` deserializes the DELETE body (self-leave is 404 on a later GET).

## Permanent local audit storage

`DataAuditLogs` and `TodoAuditHistory` are local audit ledgers. Audit rows are excluded from federation payloads and wiki exports. New generic audit payloads use versioned GZip columns while historical JSON text remains readable. The SQL Server migration also creates an `mcp_runtime` role with audit update/delete denials. See [Permanent local audit storage](Operations/permanent-local-audit-sqlserver.md) for the migration, runtime login, and permission checks.

## Requirements Wiki Export

`docs/wiki.yaml` uses schema `mcp-wiki-export/v1` to define the requirements wiki document tree for GitHub and Azure exports. When the file is absent, wiki generation falls back to the canonical generated Home, requirements, traceability, matrix, GitHub sidebar/footer, Azure order files, and manifests. `GenerateAllAsync` opens a workspace-contained export root (`WorkspaceContainedFileSystem.OpenExportRoot`) before reading the on-disk requirements matrix so export I/O stays pinned inside the workspace.

### Footer and requirement groups

The McpServer workspace enables these options in [its wiki manifest](wiki.yaml):

```yaml
footer:
  template: docs/wiki-footer.md
requirementGroups:
  enabled: true
```

`footer.template` selects a Markdown file relative to the exporting workspace. The default template credits QBrain and links to its repository. GitHub exports use the native `_Footer.md` page. Azure-format exports append the configured footer to each content page. Without a configured template, the GitHub footer still uses the built-in QBrain credit and the Azure-format pages keep their existing layout. Export rejects an empty template, a path outside the workspace, or an invalid template before writing wiki files.

`requirementGroups.enabled` adds linked child pages to the Functional, Technical, and Testing Requirements pages on both platforms. For example, `FR-MCP-WIKIEXPORT-001` and `FR-MCP-WIKIEXPORT-002` share the `FR-MCP-WIKIEXPORT` prefix and would produce a group page. A prefix needs two distinct IDs to form a group. Parent pages keep the complete requirements, and each child links back to its parent.

Generate the wiki through the active MCP plugin with `workflow.requirements.generateDocument` using `format: wiki` and `docType: all`. The ZIP contains the generated platform folders. Use the ZIP and a fresh output directory with [Publish-RequirementsWiki.ps1](https://github.com/sharpninja/McpServer/blob/develop/scripts/Publish-RequirementsWiki.ps1) to inspect the GitHub preview. To publish, pass `-Target GitHub`, `-Push`, the GitHub wiki Git URL as `-RepositoryUrl`, and the wiki branch as `-Branch`. Set `-UserDocsBranch` to the source branch that readers should visit for repository documentation.

### DocFX workflows

The optional `docfx` section is disabled by default with an empty workflow list:

```yaml
docfx:
  workflows: []
```

A workflow entry enables DocFX content for the export:

```yaml
docfx:
  workflows:
    - id: api
      executable: dotnet
      arguments:
        - tool
        - run
        - docfx
        - docfx.json
      workingDirectory: docs/docfx
      outputRoot: docs/docfx/_site
      targetRoot: api
      platforms:
        - github
        - azure
      timeoutSeconds: 120
```

Workflow paths are workspace-relative and must stay inside the active workspace. `workingDirectory` is where the process runs. `outputRoot` is a staging directory that is deleted before and after the workflow. `targetRoot` is the folder under each selected platform root where generated DocFX artifacts are published. `platforms` may contain `github`, `azure`, or both.

DocFX processes run through structured executable plus argument lists with `UseShellExecute=false`; command strings are not passed through a shell. All configured workflows must complete successfully before the requirements wiki writer receives any files. The writer then publishes one merged file set atomically and removes stale files under the managed `github` and `azure` roots.

Failure behavior is fail-closed: invalid YAML, invalid schema, duplicate workflow IDs, duplicate target roots for a platform, path traversal, absolute external paths, reparse-point escapes, timeout, non-zero process exit, missing output, duplicate publication paths, or unsupported arbitrary binary artifacts abort the export before partial wiki output is published. Built-in DocFX template binary assets that cannot be represented by the text-only writer, such as `favicon.ico` and default font files under `styles/`, are ignored; text artifacts such as HTML, Markdown, CSS, JavaScript, JSON, XML, YAML, SVG, and source maps are eligible for publication.

## CI/CD

Pipeline: `azure-pipelines.yml`

Pipeline jobs include:

- config validation
- restore/build/test
- publish artifact upload
- Windows MSIX packaging
- DocFX docs artifact build
- client NuGet pack and branch-conditional feed publish

## VS Code / VS 2026 Extensions

Extension sources and packaging scripts live in:

- `extensions/fwh-mcp-todo` (legacy name)
- `extensions/McpServer-mcp-todo`
- `scripts/Package-Vsix.ps1`
- `scripts/Build-AndInstall-Vsix.ps1`

## Client Library

A typed REST client is available as a NuGet package for consuming the QBrain.AI API:

```powershell
dotnet add package QBrainAI.Client
```

```csharp
// With DI
builder.Services.AddQBrainAiClient(options =>
{
    options.BaseUrl = new Uri("http://localhost:7147");
    options.ApiKey = "your-api-key"; // optional
});

// Without DI
var client = QBrainAiClientFactory.Create(new QBrainAiClientOptions
{
    BaseUrl = new Uri("http://localhost:7147"),
});
```

Covers all API endpoints: Todo, Handoff, Context, SessionLog, GitHub, Repo, Sync, Workspace, and Tools.

Source: `src/QBrainAi.Client/` - see the [package README](https://github.com/sharpninja/McpServer/blob/develop/src/QBrainAi.Client/README.md) for full usage.

## Health, storage, and errors

`GET /health` is liveness. Observed live payload on `1.4.40+6136f91cb6392cde7b545debb30ea5deebea3d3f`: `status` Healthy, `version`, `checks`, `nonce` echo, `storage` reachable. Marker trust uses HTTP 200 plus an exact nonce echo. `storage` is a separate ready probe (`reachable` or `unreachable`). Storage handshake or migrate failure at startup is classified and skipped so the process stays up for `/health`; seed and bucket work is skipped until storage is ready.

Startup refuses a database that still contains legacy Windows workspace keys. Keep the service offline and use the backup-gated `--workspace-path-rekey` maintenance command before normal startup. See [Workspace path rekey](workspace-path-rekey.md) for rehearsal, apply, and validation steps.

## Session log sanitization and incremental persist

`SessionLogSanitizingService` is the outermost HTTP and stdio decorator. Query/GET/MCP/stdio reads replace configured secrets in the outbound DTO. SQLite rows are not rewritten. Configure `Mcp:SessionLogSanitization` (`Enabled`, `MaxRuleCount`, `MaxPatternLength`, `RegexTimeoutMilliseconds`, `Rules` with `Id`/`Pattern`/`Replacement`). The in-repo example rule uses `example-token-` (not a live secret). Text filters still match the raw record; TotalCount/order/Limit/Offset stay the same. Regex timeout fails closed without logging the input.

Plugin `workflow.sessionlog.appendDialog` persists an existing turn through `SessionLogClient.AppendDialogAsync` (POST `.../dialog`), not a full-session `SubmitAsync` upsert. HTTP 503 `backend_unavailable` on persist uses the same degrade-queue as timeout: failsafe retained, current-turn stays `in_progress`, no throw. SQLITE_BUSY under the storage budget is retryable persist contention, not storage-down, when TODO/requirements reads still succeed.

Session-log `SubmitAsync` SaveChanges and `FindExistingSessionAsync` graph loads use `Mcp:SessionLog:SubmitCommandBudgetSeconds` (default and recommended deploy value **30**). Valid range is 1 through 300. The graph load uses `AsSplitQuery()` so sibling turn collections are not cartesian-joined. Raise the budget when a full-graph mutation is known to run longer than 30 seconds. Triage intake and session-log replace/section saves stay on the 5 second `StorageCommandBudget.Default`. Budget expiry and SQL deadlock 1205 during the graph load are HTTP 503 `backend_unavailable` and retryable. A failed load does not report the session as missing and does not persist the mutation.

Requirements recovery is `POST /qbrainai/requirements/recovery` with `mode` `dry-run` or `apply`, and `GET /qbrainai/requirements/recovery/{idempotencyKey}`. REPL methods are `workflow.requirements.planRecovery`, `applyRecovery`, and `getRecovery`. Apply uses a serializable transaction. Dry-run does not store a run. The error contract is 400, 409, 404, and 503. See `docs/plans/PLAN-REQRECOVERY-ENABLER-20260928.md` for the operator deploy checklist.

Mutating `/qbrainai/*` failures, MCP tool errors, REPL `type: error` payloads, and plugin shim failures share the machine-readable envelope `{ code, message, retryable, details }` (FR-MCP-TRIAGEERR-001). REST also carries those four fields as ProblemDetails extensions. `backend_unavailable` is retryable true. Persistence, validation, not-found, and conflict are retryable false unless the classifier maps SQLITE_BUSY or deadlock. Innermost EF or provider text lives in `details.inner`.

## Additional Documentation

- Handoff ingestion: `Handoff-Ingestion.md`
- User documentation: `USER-GUIDE.md`
- Documentation index: `README.md`
- FAQ: `FAQ.md`
- Workspace path rekey: `workspace-path-rekey.md`

## Frontier agent setup prompt (draft)

See [docs/setup/2026-09-28-frontier-agent-setup-prompt.DRAFT.md](setup/2026-09-28-frontier-agent-setup-prompt.DRAFT.md) for the MCP-SETUPPROMPT-001 operator draft (HV overall AGREE 2026-09-28 CT on draft scope).

<!-- mcp-wiki-footer:begin -->
This wiki was generated by QBrain. [Explore the QBrain project on GitHub](https://github.com/sharpninja/McpServer).
<!-- mcp-wiki-footer:end -->
