# TR-MCP-NUKE

[Back to Technical Requirements](Technical-Requirements)

## TR-MCP-NUKE-001

**Non-interactive PowerShell hosts for Nuke automation** — The root Nuke PowerShell bootstrap and any build-owned pwsh.exe or powershell.exe child process SHALL include -NoLogo, -NoProfile, and -NonInteractive unless an invocation is explicitly documented as interactive. Live deployment guidance SHALL use the same flags.
**Covered by:** FR: FR-MCP-110, FR-MCP-BUILD-001; TEST: TEST-MCP-148, TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-002

**TR-MCP-NUKE-002** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-002.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-005

**TR-MCP-NUKE-005** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-005.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-006

**TR-MCP-NUKE-006** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-006.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-007

**TR-MCP-NUKE-007** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-007.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-008

**TR-MCP-NUKE-008** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-008.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-009

**TR-MCP-NUKE-009** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-009.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-010

**TR-MCP-NUKE-010** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-010.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-011

**TR-MCP-NUKE-011** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-011.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-012

**TR-MCP-NUKE-012** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-012.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-015

**TR-MCP-NUKE-015** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-015.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-016

**TR-MCP-NUKE-016** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-016.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-017

**TR-MCP-NUKE-017** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-017.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-018

**TR-MCP-NUKE-018** — Placeholder requirement backfilled for TODO link TR-MCP-NUKE-018.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+

## TR-MCP-NUKE-019

**Host-scoped Nuke integration lane and standard-account execution** — MigrationIntegrationTests executes the applicable host-scoped integration lane and supplies per-project TRXs under the named run ID using the platform, test isolation, project inventory and report rules in docs/plans/2026-10-19-unit-suite-green.md. The approved Federation Phase 0 standard-account amendment applies to integration prerequisite discovery and Task 008 Windows verification. Native Windows SCM observations for B1/B9 are acquired in a separate operational collection and remain mandatory.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+
**Acceptance Criteria:**
- [x] Given a standard-user Windows session and an available supported provider fixture, when the applicable Nuke integration target and its test children run, then they use the configured SQL Server endpoint or an existing supported LocalDB and run without requesting elevation, installing a machine package or service, or changing machine-wide settings. (evidence: Phase 0 task TASK-FEDPH0-008, independent AGREE 99/99 on de7e5ab91d5ba85955ada9364e0809895081684b. Actual standard-account invocation: Invoke-Phase0WindowsCumulativeGate.StandardAccount.V2.ps1 SHA256 AC663C45098C6B1DE29AFB1ACBB567B39B4206A10EBA56B456560B886E00C84D matches launcherHash on the build, unit, and migration invocation receipts. That launcher reads the current Windows identity, sets elevated from the Administrator role, and throws before any Nuke work when the token is elevated. All three receipts record elevated false, host PAYTON-LEGION2, head de7e5ab91d5ba85955ada9364e0809895081684b, and tree 4c3727abf84dee7d5e1d8631130d50028e758bbc. Migration verified.json exitCode 0, verified true, scopeMatches true. Its six provider TRXs passed with zero failed and zero notExecuted: EnvironmentIntegrationTests 449, McpAgent.IntegrationTests 1, QBAgent.IntegrationTests 3, NukeBuild.IntegrationTests 105, Repl.IntegrationTests 181, Support.Mcp.IntegrationTests 6. Console line 736 reports the SQL fixture OK and existing PostgreSQL binaries under Program Files, which is the already-installed branch, not a download or service install. The recorded environment key list has no MCP_TEST_SQLSERVER_CONNECTION. Pinned SqlServerTestConnection.Resolve uses the LocalDB default only when the override is blank. Test contract, kept separate: Build.Tests.trx SHA256 2DBA693A44DB081C6736DC12C5D5FB7DC87497C2FBFB120563C3DE1DA6D14A20 has 979 passed, 0 failed, 0 notExecuted, including 32 WindowsIntegrationSqlPreflight binding, mock, and negative-control results. Sources C:\Users\kingd\.codex\receipts\McpServer\fedph0-windows-final-bde3a3f5\Invoke-Phase0WindowsCumulativeGate.StandardAccount.V2.ps1 | C:\Users\kingd\.codex\receipts\McpServer\fedph0-windows-final-bde3a3f5\20261204T095922-phase0-win-migration-de7e5ab9\invocation.json | C:\Users\kingd\.codex\receipts\McpServer\fedph0-windows-final-bde3a3f5\20261204T095922-phase0-win-migration-de7e5ab9\verified.json | C:\Users\kingd\.codex\receipts\McpServer\fedph0-windows-final-bde3a3f5\20261204T095922-phase0-win-migration-de7e5ab9\console.log | F:\GitHub\McpServer\.worktrees\fedph0-git-raw-harness-20261126T200639\TestResults\20261204T095004-phase0-win-build-de7e5ab9\groups\Build.Tests\Build.Tests.trx | de7e5ab91d5ba85955ada9364e0809895081684b:build/WindowsIntegrationSqlPreflight.cs | de7e5ab91d5ba85955ada9364e0809895081684b:build/Build.TestDependencies.cs | de7e5ab91d5ba85955ada9364e0809895081684b:tests/QBrainAi.Support.Mcp.Tests/Storage/SqlServerTestConnection.cs. Reviewer GrokCode-20261212T112306Z-plugin-session / req-20261212T121511Z-prompt-4d59. Acceptance receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account-accept.json (SHA256 0E44CF9855F785672207C1ED5681903AEE21BBCA6057D6F84DE5E6EDF0D01967). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.response.jsonl.)
- [x] Given no usable supported LocalDB for the default path or an invalid or unavailable explicit MCP_TEST_SQLSERVER_CONNECTION, when the Windows migration integration lane starts, then it fails before discovery, identifies the prerequisite and the supported configuration path, keeps connection values private, starts no installer, and never falls back from an explicit nonblank override. (evidence: Phase 0 task TASK-FEDPH0-008, independent AGREE 99/99 on de7e5ab91d5ba85955ada9364e0809895081684b. Production method at pinned build/WindowsIntegrationSqlPreflight.cs BeforeProviderProvisioning probes the resolved fixture and throws before prepareRemainingDependencies when the default version is missing or older than 15.0, or when a nonblank override probe returns null. The exception text names LocalDB or MCP_TEST_SQLSERVER_CONNECTION and does not interpolate the connection value. Pinned SqlServerTestConnection.Resolve returns a nonblank override unchanged. InstallTestDependencies calls that method before EnsurePostgresBinaries, and MigrationIntegrationTests depends on InstallTestDependencies before test discovery. Real TRX WindowsIntegrationSqlPreflightBindingTests.ProductionPrerequisiteMatchesContract passed for default-missing, default-too-old, override-invalid, and override-unavailable. Associated mock negative controls passed for discover-on-failure, fall-back, disclose-connection, omit-hint, and the privileged-action faults. The live migration invocation is the success path only: SQL fixture OK, then the existing PostgreSQL binaries. Sources F:\GitHub\McpServer\.worktrees\fedph0-git-raw-harness-20261126T200639\TestResults\20261204T095004-phase0-win-build-de7e5ab9\groups\Build.Tests\Build.Tests.trx | de7e5ab91d5ba85955ada9364e0809895081684b:build/WindowsIntegrationSqlPreflight.cs | de7e5ab91d5ba85955ada9364e0809895081684b:build/Build.TestDependencies.cs | de7e5ab91d5ba85955ada9364e0809895081684b:tests/Build.Tests/WindowsIntegrationSqlPreflightBindingTests.cs | de7e5ab91d5ba85955ada9364e0809895081684b:tests/Build.Tests/WindowsIntegrationSqlPreflightMockGateTests.cs | de7e5ab91d5ba85955ada9364e0809895081684b:tests/QBrainAi.Support.Mcp.Tests/Storage/SqlServerTestConnection.cs. Reviewer GrokCode-20261212T112306Z-plugin-session / req-20261212T121511Z-prompt-4d59. Acceptance receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account-accept.json (SHA256 0E44CF9855F785672207C1ED5681903AEE21BBCA6057D6F84DE5E6EDF0D01967). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.response.jsonl.)
- [ ] Given separately collected Task 008 Windows SCM observations, when standard-account integration verification runs, then it uses the existing service, lifecycle, SQL, refs and cleanup assertions on the exact run, revision, host, binary and peer identities. Missing, stale, mismatched or contradictory evidence fails, with no SCM mutation or elevated test process. The observed native B1/B9 outcomes remain required. (evidence: WAIVED BY OPERATOR under QBrain audit 120654. Fresh Windows WinSW/SCM observations and the 44 dependent checks are waived. Existing historical B1/B9 evidence retains its recorded outcomes. Independent AGREE 99/99 for the waiver disposition. Reviewer GrokCode-20261212T112306Z-plugin-session / req-20261212T121511Z-prompt-4d59. Acceptance receipt C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account-accept.json (SHA256 0E44CF9855F785672207C1ED5681903AEE21BBCA6057D6F84DE5E6EDF0D01967). Request JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.request.jsonl. Response JSONL C:\Users\kingd\.codex\receipts\McpServer\20261212T044128-acceptance-through-phase-5\phase0-standard-account-20261212T061507\standard-account.response.jsonl.)

## TR-MCP-NUKE-020

**Targeted test-group runs** — The Nuke target TestGroups runs only named groups of test classes, each group in one test project, and writes one TRX per project, so that a mock gate or binding after an edit runs the changed tests through Nuke instead of the full suite. The full gate set (Test, MigrationIntegrationTests, the build's infrastructure tests, ValidateTraceability) still runs once at phase exit.
**Covered by:** FR: FR-MCP-BUILD-001; TEST: TEST-MCP-NUKE-019
**Status:** pending
Scope: layer-1+
**Acceptance Criteria:**
- [x] Nuke target TestGroups runs only the test groups its --test-groups array names. Each group names one test project and one or more test classes, selected by class name whatever their category. The target requires --test-run-id and writes one TRX per selected project under TestResults/<run id>. It fails when a group names an unknown project, when a group selects no case, or when any selected case fails or is skipped.
- [x] The group filters and TRX names come from the same composition MigrationIntegrationTests uses (TR-MCP-NUKE-019 AC-3), proved by the build's infrastructure tests over that composition. The run log names each filter it ran.
- [x] TestGroups never changes which cases Test or MigrationIntegrationTests run.
- [x] TestGroups excludes cases tagged for the other platform with the lane's host platform clause: on a Linux host Platform!=Windows, on a Windows host Platform!=Linux, untagged cases on both (TR-MCP-NUKE-019 AC-1). A group whose classes hold only other-platform cases selects no case and fails (operator 2026-11-02: "Add both ACs (Recommended)").
- [x] Every class a group names runs at least one case in its project's TRX; a named class that runs no case fails the target and the failure names that class (operator 2026-11-02: "Add both ACs (Recommended)"). A class counts as run only when an executed result's test, joined to its definition by test id, belongs to that class (its definition's class name is the class, as the whole name or its last segment). A definition with no executed result, a namespace segment, and a display name or argument that mentions the class do not count; a custom display name counts through its test's class (operator 2026-11-02: "Strengthen 5 ACs, fix all 8 (Recommended)"; hostile validation finding R9-F1).

<!-- mcp-wiki-footer:begin -->
This wiki was generated by QBrain. [Explore the QBrain project on GitHub](https://github.com/sharpninja/McpServer).
<!-- mcp-wiki-footer:end -->
