# Phase 0 integration tests without elevation

Approved by the operator on 2026-11-27. This amendment adds the standard-account requirement to the approved Task 008 Windows service procedure. Baseline candidate: `1fc1e0a04cbdd203bec0e9e06154e20b5d92c5b5`.

## Requirements captured in QBrain

`FR-MCP-BUILD-001` links the integration-lane contract `TR-MCP-NUKE-019` and its test contract `TEST-MCP-NUKE-019`. Both records use the following criterion IDs and definitions. The existing platform selection, isolation, report ownership and test-group rules come from [the integration-lane plan](2026-10-19-unit-suite-green.md).

- [ ] `ac-IntegrationRunsWithoutElevation` Given a standard-user Windows session and an available supported provider fixture, when the applicable Nuke integration target and its test children run, then they use the configured SQL Server endpoint or an existing supported LocalDB and run without requesting elevation, installing a machine package or service, or changing machine-wide settings.
- [ ] `ac-InvalidSqlFixtureFailsBeforeDiscovery` Given no usable supported LocalDB for the default path or an invalid or unavailable explicit MCP_TEST_SQLSERVER_CONNECTION, when the Windows migration integration lane starts, then it fails before discovery, identifies the prerequisite and the supported configuration path, keeps connection values private, starts no installer, and never falls back from an explicit nonblank override.
- [ ] `ac-Task008ValidatesNativeReceiptWithoutElevation` Given separately collected Task 008 Windows SCM observations, when standard-account integration verification runs, then it uses the existing service, lifecycle, SQL, refs and cleanup assertions on the exact run, revision, host, binary and peer identities. Missing, stale, mismatched or contradictory evidence fails, with no SCM mutation or elevated test process. The observed native B1/B9 outcomes remain required.

`TR-MCP-FEDERATION-013` and `TEST-MCP-234` retain the native B1/B9 SCM evidence and existing acceptance criteria. Their Windows evidence acquisition and standard-account verification follow this amendment. This constraint does not alter the B1 requirement for any native SQL Server 17.0 build, the WinSW 2.14.0 x64 pin, the three-peer proof, or any Linux criterion.

## Acceptance and scope

The operator directed, “Integration tests must not require elevation.” Apply this to the Nuke integration entry points, test fixtures, and their children. A standard Windows user must be able to run the full applicable lane after ordinary host prerequisites are available. The lane may start and stop its own user-owned processes. It must never request UAC, install a machine package or service, or change machine-wide settings. A missing or invalid fixture fails the lane before discovery with the name of the prerequisite and the existing configuration path. It neither skips tests nor prints connection strings or credentials.

Retain the plan's actual final WinSW 2.14.0 x64 service evidence for B1/B9, including LocalService identity, executable hash and configuration, start and recovery policy, data ACLs, clean exit, crash/restart and process termination, terminal service/listener cleanup, and exact H/A/B SQL and refs. Native service management requires Windows Service Control Manager rights. Any new evidence collection that changes SCM state is a separate operator run, with no Nuke integration target or test process in its call graph. Keep already captured elevated TRXs as historical evidence with their original invocation and outcomes. Do not call them ordinary-user passes.

Scope is Nuke fixture discovery and the Task 008 test adapters and operational evidence boundary. No application migration, provider schema, service account policy, deployed server, or wire change. The behavior change for callers is that the integration dependency target no longer installs SQL Server LocalDB. Existing supported LocalDB and explicitly provisioned test connection remain valid.

## Integration entry points and acceptance checks

- Update the governing plan before reconciling live requirements. Extend the existing build integration contract, `TR-MCP-NUKE-019` under `FR-MCP-BUILD-001`, using the authoritative plan and decision history because the live TR is currently an empty placeholder. Add the no-elevation and missing-fixture criteria to its matching TEST mapping under the same canonical IDs once verified. Retain `TR-MCP-NUKE-018` as the Linux provider reference. Avoid a wholesale requirement migration for this increment.
- Bind the default Windows SQL prerequisite to existing LocalDB 15.0 or newer for the general lane. Preserve the separate B1 rule that its native SQL fixture must be 17.0 and record its exact build. Use `MCP_TEST_SQLSERVER_CONNECTION` when provided. A whitespace-only value is unset. A nonblank invalid or unreachable override fails without falling back. Use an existing connection-resolution or readiness seam before adding a new one. Normal Windows PostgreSQL and Ollama user-scoped provisioning and Linux provider discovery remain in the test lane.
- Prove installed supported LocalDB with no override, valid override without LocalDB, blank override with supported LocalDB, missing or old LocalDB, and invalid or unavailable explicit override. Assert the lane never issues a privileged operation or installer call, the denied prerequisite fails before test discovery, and reported errors contain only diagnostic identifiers. The negative controls include an installer call, silently falling back from an invalid override, and persisting sensitive input.
- Reuse the Task 008 candidate, fixture, lifecycle and registration assertions. Replace their test-side SCM launcher with a read-only adapter for raw native observations, matching run IDs, checkout revision, host, WinSW binary hash, exact peer set and terminal state. Verify independent observations for SCM policy, ACLs, Dolt SQL, refs, and owned process/listener cleanup. The existing historical retirement case must assert from its exact retained receipt, never unregister an old service from xUnit.
- For Task 008, prove a matching native receipt and reject missing or stale receipts, mismatched run/head/host/hash or peer identity, changed ACL/recovery values, wrong row/ref observations and residual service, process, listener or event source state. Derive expected observations from the approved requirement and existing oracles. Keep preserved originals with their acquisition metadata. Receipt validation and actual Windows lifecycle acquisition remain independently identified in the evidence.
- Use existing plan boundaries for `TR-MCP-FEDERATION-013` / `TEST-MCP-234` and the linkage to `FR-MCP-186`. Keep the final real-host evidence criterion separate from the standard-user integration requirement. No existing B1/B9 observation can be satisfied by a mock alone.

## Execution order

1. Reconcile the existing build and federation requirement and TEST records from the plan and prior decisions. Apply the approved amendment to those records and corresponding Task 008 TODO after readback.
2. Run BDPv4 mock gates with good inputs and deliberate corruptions through targeted Nuke `TestGroups`. Keep raw TRX, commands, source revision and result chronology.
3. Bind the same cases to the Windows dependency entry point and the ordinary-user Task 008 verifier. Preserve source-linked existing fixtures and interface behavior. Run focused Nuke cases under a verified standard token.
4. Perform the whole Windows phase gate at final HEAD, then the applicable Linux phase gate. Provide both ordinary-user TRXs and separately labeled SCM observations to cross-machine HV. Leave Phase 0 open for any missing observation, failed case or unresolved criterion.

## Source anchors

- `build/Build.TestDependencies.cs:53-76,126-128,333-368` links the general Windows gate to a missing/old LocalDB MSI and an elevation check.
- `tests/QBrainAi.Support.Mcp.Tests/Storage/SqlServerTestConnection.cs:15-35` owns the existing connection override and LocalDB default semantics.
- `tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase0/Invoke-Task008WindowsScmBatch.ps1:161-204` checks an administrator token and invokes Nuke tests in that process.
- `tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase0/Phase0Task008WindowsScmPreflightTests.cs:448-465` and `Phase0Task008WindowsScmSqlTests.cs:20-88` show the native candidate, SQL and historical retirement calls. `Phase0Task008WindowsScmSqlTests.cs:92-125` already demonstrates read-only binding of a preserved SCM registration receipt.
- `docs/plans/2026-11-10-federation-dolt-bdpv4.md:59,227-229,1082` specifies the actual final service evidence and ordinary development lane.