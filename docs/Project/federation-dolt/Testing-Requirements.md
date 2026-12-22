# Testing Requirements

Canonical MCP projection of the amended federation records, exported by Codex on 2026-11-10 from confirmed plugin responses. Criteria are pending. The current-scope coverage index identifies applicable obligations; original host records are retained separately as audit evidence. This slice does not replace unrelated requirements.

## TEST-MCP-136: Autonomous federation and explicit legacy-mode tests

Status: pending

Test local read/write/restart during outage, version commit publication, project isolation and reviewed convergence using federation cases TEST-MCP-222 through TEST-MCP-237. Retain explicit DirectProxy loop-protection and route tests. Replace LocalProxy hub-authority, queued-write and read-switch assertions for Dolt mode.

- [ ] review20261110-1: Given a local commit during outage, when reconnect runs, then history is exchanged without replaying the original command.

## TEST-MCP-222: autonomous local execution acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-174 and TR-MCP-FEDERATION-001 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-NodeWorksWithHubUnavailable: Given A/main=C0 and the hub link is down, when A changes TODO T1.title from old to local, then the local API succeeds, a local reread returns local, and no hub request or history commit occurs.
- [ ] ac-HubUsesSameLocalExecution: Given H/main=C0 and the gateway is stopped, when H edits T1.title, then H persists it locally while remote/main remains C0.
- [ ] ac-OfflineLocalReadAfterWrite: Given the prior offline edit, when the application and Dolt restart, then T1.title remains local and main remains C0 until an explicit version commit.

## TEST-MCP-223: explicit version commits and publication boundary acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-175 and TR-MCP-FEDERATION-002 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-SaveDoesNotPublish: Given main=C0 and remote=C0, when SaveChanges persists T1.title=draft, then main and remote stay C0 and no publication intent is emitted.
- [ ] ac-VersionCommitTriggersSync: Given that draft and a valid preview, when commit request R1 succeeds, then main=A1, the reply says committed_locally, and one recoverable publication intent targets A1.
- [ ] ac-HubRequestDoesNotCommitDraft: Given B has a draft and desired head A1, when B polls, then outcome=waiting_local_work, B/main=C0 and the draft value is unchanged.
- [ ] ac-OfflineCommitDiscoveredAfterRestart: Given A1 committed while disconnected and a crash before intent persistence, when A restarts, then history scanning rediscovers A1 exactly once and publishes it after reconnect.

## TEST-MCP-224: logical project enrollment and initial clone acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-176 and TR-MCP-FEDERATION-003 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-DifferentHostPathsSameProject: Given LAB path /home/sharpninja/github/McpServer and LEGION path F:/github/McpServer, when both enroll as ProjectId Atlas, then both reference Atlas and retain their distinct local paths.
- [ ] ac-CloneRefusesNonemptyTarget: Given target has TODO X, when clone is requested, then409 target_not_empty leaves X and all target files unchanged.
- [ ] ac-UnauthorizedProjectDenied: Given node A has only Atlas membership, when it enrolls or clones SecretProject, then403 unauthorized_project returns no rows, objects or project existence details.
- [ ] ac-PluginEnrollmentDiagnostics: Given Atlas is discoverable but A has a nonempty destination, when each plugin selects Atlas and attempts enrollment/clone, then it displays ProjectId, selected branch and409 target_not_empty with remediation; no database is overwritten and no different project is selected.

## TEST-MCP-225: branches across server and plugin context acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-177 and TR-MCP-FEDERATION-004 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-PooledConnectionDoesNotLeakBranch: Given main T1.title=main and feature/search T1.title=feature, when alternating pooled reads run100 times, then each returns only its selected value.
- [ ] ac-FeaturePublicationLeavesMainUnchanged: Given main=C0 and feature/search=F1, when F1 publishes, then remote feature=F1 and all main heads remain C0.
- [ ] ac-BranchMergeRequiresExpectedHeads: Given a preview for main=C0 and feature=F1 but feature advances to F2, when merge submits the old preview, then409 head_changed creates no commit and changes no ref.
- [ ] ac-Phase8FirstFeatureShareThroughWorker: Given A and the hub share main at C0, A holds committed F1 on feature/search, and the hub has neither a feature/search ref nor a subscription for it: (1) An explicit share using the existing signed-in project identity bound to the exact server origin, authorized project, role and branch, and a current branch lease for the committed F1 is eligible for ordinary worker delivery. The worker creates only feature/search at F1 and obtains one durable receipt for the exact request without manual hub pre-provisioning. (2) With no explicit share, an origin, project, owner, role or branch mismatch, an invalid or stale lease, or a different committed head, the attempt is refused and leaves no prepared publication, public feature ref or durable receipt. (3) If interrupted before publication commits, the public feature ref and durable receipt remain absent and a retry of the same request can finish through the ordinary worker. (4) If publication commits before the reply is lost, retry of the same request reconciles to the original durable receipt and does not publish twice. Every branch of this decision preserves local F1 and every main ref at C0. The ordinary signed-in client must send the exact committed head, request and branch lease and parse the matching admission through its production JSON contract. The worker must upload the candidate using the exact request-bound private slot issued by the hub before any feature subscription exists. On each supported host, observe successful authenticated preparation, native upload, and acceptance for the first share through the ordinary worker. On a transient transport failure before acceptance, preserve the exact pending request, the local committed feature, and all public heads, and require the same request to complete after transport recovery without a duplicate receipt. On each host, the disposable native backend must resolve the exact archive directory provisioned by the hub for the authenticated request and complete the native transfer and acceptance. Keep independently owned public and private fixture roots. The first-share authorization unit cases must use an explicit simulated workspace host and a fixed workspace path so the same unit assertions run on either OS without process-host or filesystem assumptions. Phase 8 isolated acceptance. Use the ordinary signed-in client and native worker on both supported hosts. Interrupt the request before acceptance and lose the reply after first acceptance. Independently verify the original request, reservation and private slot as applicable, exact absence or presence of the public ref and receipt, one recovered receipt, F1 and all C0 main refs. Reopen the exact private archive independently and compare its commit hash with authored F1. The reservation must be active at the pre-acceptance boundary and inactive after first acceptance and retry. Acceptance test: FirstFeatureShareRetainsItsSingleReceiptAcrossNativeInterruptions.
- [ ] ac-Phase8SharedFeatureContinuationAndMerge: Given the three isolated Atlas peers and the hub public main at C0 and an exact first feature/search publication at F1, when B selects feature/search in its own session and continues from F1 through the ordinary worker, then the public feature head advances to F2 and every main stays C0. Another session continues to resolve main. After H observes F2, an authorized merge preview naming F1 returns 409 head_changed and leaves the heads unchanged. Only a fresh deliberate merge of F2 into C0 yields M1 (parents C0 and F2, with F1 in ancestry) and ordinary publication converges A, B, H, and the public main to M1.

## TEST-MCP-226: bidirectional committed-history exchange acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-178 and TR-MCP-FEDERATION-005 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-ThreeWriterCleanConvergence: Given C0 contains T1.title=old,T1.description=old,T2.priority=low, when A1 changes title=A, B1 changes description=B and H1 changes T2.priority=high, then merges M1(A1,B1), M2(M1,H1) converge all heads to M2 with values A,B,high and all three commits in ancestry.
- [ ] ac-HubDraftDoesNotBlockRemote: Given H has an uncommitted title draft at C0, when A publishes A1, then remote=A1, H remains C0 with its draft, and B can accept A1.
- [ ] ac-ConcurrentPublishPreservesBothHistories: Given A1 and B1 descend from C0, when both accept requests expect C0, then one succeeds and the other receives409 head_changed; after merge M1 publishes, both A1 and B1 remain ancestors.

## TEST-MCP-227: hub control table and polling acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-179 and TR-MCP-FEDERATION-006 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-PollReadDoesNotAcknowledge: Given desired=7 and reported=6, when poll runs twice, then both responses request7 and stored reported remains6.
- [ ] ac-AckOldGenerationPreservesNewRequest: Given desired becomes8 while report7 is in flight, when report7 arrives, then reported=7, desired=8 and the subscription remains pending.
- [ ] ac-MissedNotificationReconciles: Given remote=A1 but control still names C0 after a crash, when reconciliation runs, then it records A1 and advances desired generation without producing another commit.
- [ ] ac-HubRestoreFromOlderBackup: Given a node remembers epoch E1 generation90 and the hub restores a backup at generation40, when the hub reopens, then epoch E2 differs from E1; E1 reports fail409 hub_epoch_changed and no head is force-reset. Node A1 is retained until verified ancestry recovery republishes missing history.

## TEST-MCP-228: reviewed conflicts and valid merges acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-180 and TR-MCP-FEDERATION-007 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-SameCellConflictNeedsReview: Given base priority=low, A1 priority=high and B1 priority=medium, when B integrates A1, then needs_review shows low/medium/high, B/main remains B1 and no public ref is overwritten.
- [ ] ac-DeleteUpdateNeedsReview: Given A1 deletes T1 and B1 edits T1.title, when histories merge, then needs_review retains B1 and the deleted/edited alternatives for review.
- [ ] ac-CleanMergeCanFailDomainValidation: Given separate commits add T1 dependsOn T2 and T2 dependsOn T1, when Dolt merges without cell conflicts, then domain validation records dependency_cycle and leaves the prior valid live head unchanged.
- [ ] ac-StaleReviewRejected: Given a resolution preview binds local=B1 and incoming=A1, when incoming advances to A2, then resolve returns409 stale_review with no merge commit.
- [ ] ac-ReviewAgeVisible: Given unresolved needs_review at12:00, when the clock reaches12:15, then plugins/status and the operator inbox show warning with ReviewId and age900s; at24h severity is critical, with at most one repeat per hour.
- [ ] ac-UnrelatedPublicationContinues: Given Atlas/main is blocked by review R1, when Atlas/feature publishes F2 and another project publishes X1, then both succeed while Atlas/main remains unchanged.
- [ ] ac-SafeTodoMergeRules: Given A changes title and B changes description with no domain violation, when merge runs, then both values survive; competing priority or completion edits produce needs_review instead of choosing a timestamp winner.
- [ ] ac-Phase8CompositeKeyConflictReview: Given enrolled A and B independently change the same requirement priority from one base and the native table has a composite primary key plus secondary indexes, when B integrates A1 while holding B1, then needs_review identifies the exact complete primary-key tuple once, preserves the base, local and incoming priority values, keeps B at B1 and leaves the public head at A1. For a TodoItems title or priority conflict, the typed review must carry exactly the row's WorkspaceId and Id. A missing, substituted, or extra field fails the wire check, and the base, local, incoming, and deletion values are checked independently.
- [ ] ac-Phase8ReviewedMergeConverges: Given an authorized resolution of a current U05 review, when B resolves and the normal publication worker runs, then the hub durably acknowledges the exact resulting merge, both original commits are ancestors of that merge and H, A and B accept the same head and resolved priority.

## TEST-MCP-229: recovery without lost or repeated work acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-181 and TR-MCP-FEDERATION-008 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-LostPushAckDoesNotDuplicateCommit: Given remote accepted A1 and reply was lost, when request R1 retries, then it returns A1 and the existing receipt; no A2 commit is created.
- [ ] ac-OldWorkerEpochCannotReportSuccess: Given worker epoch changes4 to5, when epoch4 reports success, then409 stale_worker_epoch leaves current receipt and desired state unchanged.
- [ ] ac-DirtyBranchDefersApply: Given B/main=C0 with title=draft, when A1 is fetched, then outcome=waiting_local_work, main stays C0 and title remains draft; at15min status/inbox shows the age warning.
- [ ] ac-IncompatibleSchemaDoesNotApply: Given B supports schema1 and incoming S1 requires schema2, when sync runs, then409 incompatible_schema leaves B's live data/head unchanged and records the required version.
- [ ] ac-CompatibleSchemaDifferenceDoesNotBlockSync: Given source and destination have different schema versions and an incoming change has a verified equivalent data effect on the destination, when synchronization applies that change, then the destination stores the intended typed values, preserves unrelated stored values and relationships, and advances the permitted ref with the expected ancestry and receipt. Applying the operation requires no schema migration or binary replacement solely to match version numbers.
- [ ] ac-PluginRecoveryControls: Given operation R1 published A1 but its local reply was lost, when a plugin resumes, reads status and requests cancellation, then it shows publishedHead=A1 and a durable cancellation outcome for remaining work; it never claims A1 was rolled back or creates a second commit.
- [ ] ac-Phase8DirtyReceiverPublishesAfterExplicitCommit: Given B has a dirty local draft at C0 when A1 arrives, when the ordinary worker fetches A1, then it reports waiting_local_work and retains the original draft and C0 head. After B's owner explicitly commits B1, then the ordinary worker reconciles and durably publishes a merge preserving A1 and B1 as ancestors and their intended values.

## TEST-MCP-230: collision-resistant and preserved identity acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-182 and TR-MCP-FEDERATION-009 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-TwoNodesCreateDistinctIds: Given tags LA and LG and both counters start1, when both create a TODO, then generated IDs differ and both records survive reconciliation.
- [ ] ac-BranchRevertDoesNotReuseSequence: Given LA allocated sequence42, when main reverts and another branch creates a record, then its sequence is greater than42.
- [ ] ac-LegacyCollisionPreservesReferences: Given LAB and LEGION have different entities named TODO-7, when migration resolves the collision, then scoped aliases resolve each original identity and every relational reference follows its reviewed canonical mapping; historical text remains byte-identical.
- [ ] ac-LegacyIdsRemainValid: Given existing IMPL-UNITGREEN-001 and old TODO references, when imported and read by their original IDs, then they resolve through permanent aliases without rewriting commits, PR text, session logs, memories or documents.
- [ ] ac-DifferentIdsSameTodoDetected: Given LAB TODO-7 and LEGION TODO-91 share normalized title Fix login, description and dependency set, when migration plan runs, then it emits a duplicate candidate with both IDs and evidence; until explicit review, neither is merged or deleted.
- [ ] ac-SimultaneousHumanIdReservation: Given human ID IMPL-UNITGREEN-001 is unreserved, when two nodes reserve it concurrently, then exactly one receives201 and the other409 human_id_reserved; retry by the winning requestId returns the same reservation.
- [ ] ac-OfflineHumanIdPublicationDenied: Given an offline-created provisional TODO requesting an unreserved human ID, when it reconnects and publishes, then409 human_id_unreserved retains the local record until reservation or reviewed alias resolution.
- [ ] ac-PluginIdentityDiagnostics: Given LAB TODO-7 and LEGION TODO-91 are a duplicate candidate, when each plugin opens identity review, then both origin IDs, canonical/provisional IDs, similarity evidence and reservation outcome are visible; no alias or row changes before an authorized decision.

## TEST-MCP-231: first-party plugin federation contract acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-183 and TR-MCP-FEDERATION-010 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-EveryPluginUsesSameContract: Given one fixture for commit R1, conflict R2 and migration R3, when each installed first-party plugin calls its wrapper, then normalized IDs, heads, error codes and audit agent identity match the typed client result.
- [ ] ac-OldServerReportsUnsupportedCapability: Given server lacks federation contract1, when a plugin invokes commit, then unsupported_contract is shown and no raw SQL or shell fallback executes.
- [ ] ac-ReconnectRevalidatesContext: Given a cached leaseFence4 and session branch feature, when reconnect discovers fence5, then the plugin retains visible context but refuses writes with lease_lost until reacquired.
- [ ] ac-StaleBranchReportedNotDeleted: Given a branch observation is older than24h, when status is displayed, then stale=true and observedUtc are visible; the branch, drafts and refs are not deleted.

## TEST-MCP-232: portable data versus host-local state acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-184 and TR-MCP-FEDERATION-011 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-CloneOmitsSecrets: Given credentials and local machine paths exist in operational storage, when a project is cloned, then none appears in its versioned tables or history.
- [ ] ac-AuditReachesHub: Given A performs an offline TODO edit and creates audit E1, when connectivity returns without a Dolt commit, then hub audit contains exactly E1, A retains E1, and main/remote remain C0.
- [ ] ac-AuditRetryIdempotent: Given E1 was stored but its receipt was lost, when the same batch retries, then exactly one E1 exists and the same hash receipt returns; changed payload under E1 returns409 audit_id_conflict.
- [ ] ac-AuditBackfillVerified: Given source has100 TODO audit and20 generic audit rows, when seed/join audit backfill verifies, then all120 records have matching payload hashes and hub receipts; missing one blocks cutover.
- [ ] ac-FullProjectSessionGraphPreserved: Given an explicitly promoted sanitized session with turns, actions, dialog, commits/files, PlanFile and TodoId, when cloned, then every promoted child and relationship matches the source snapshot; automatic capture still uses the audit channel.
- [ ] ac-AcceptedHeadRebuildsBranchIndex: Given accepted head changes C0 to A1, when the derived index rebuild completes, then queries read A1 values and no C0 cache is served under the A1 key.
- [ ] ac-BackgroundWritersDoNotDirtyVersionedBranch: Given main=C0 is clean, when heartbeat, audit and automatic session capture run, then Dolt working-set fingerprint remains unchanged.
- [ ] ac-SecondAgentLoggingNeedsNoLease: Given agent1 owns the editing lease, when agent2 logs a session action, then its local audit persists without acquiring or changing agent1's lease.
- [ ] ac-CommitPreviewBlocksSecret: Given a promoted snapshot contains a fixture secret detected by the configured detector, when commit preview runs, then422 secret_detected creates no commit and outputs no secret value.
- [ ] ac-ReceiptsAndLogsContainNoCredentials: Given unique fixture canaries are injected through protected secret references, when commands, retries and failures execute on both hosts, then scans of argv, receipts, logs, chat/audit payloads, memory stores, generated files, Git staged blobs/new commits and Dolt working sets/new history find zero canary values. Scanner diagnostics and rejected commit previews also contain zero values; no secret is added to history to test the detector. Phase 8 isolated acceptance. Scan all canonical channels across command, retry and refusal with synthetic canaries. Assert each channel was exercised and scanned and no canary was emitted. Preserve a channel-by-channel receipt without recording canaries. For application-store scans, independently confirm the original publication was durably accepted before observing response loss, then observe the actual retry and an authenticated refusal. A timeout or missing operation leaves those channels unproven. Retained failure diagnostics contain only safe operation and outcome codes. Acceptance test: NativeCredentialCanariesAreAbsentFromAllThirteenChannels.
- [ ] ac-Phase8OlderHubRecoveryReconcilesExactAuditInventory: Phase 8 isolated acceptance. After restoring an older disposable hub, retain missing records on a node until the exact audit inventory is reconciled once alongside the history recovery. Reject stale statuses and verify all receipts against the new epoch where applicable. Acceptance test: OlderHubRestoreRepublishesHistoryAndReconcilesMissingAudit.

## TEST-MCP-233: scoped authorization and offline behavior acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-185 and TR-MCP-FEDERATION-012 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-RawRemoteCannotBypassPublicationPolicy: Given A has a valid Atlas token, private-backend access across the lab link fails. A read-only token attempting a public-main mutation receives unauthorized_project. A publish-authorized token attempting a raw public-ref update outside publication.accept receives publication_required. HTTP endpoints return HTTP 403 and 409, respectively. Native remotesapi gRPC returns PermissionDenied and FailedPrecondition, respectively. All three cases leave remote/main at C0.
- [ ] ac-ForeignProjectCloneDenied: Given a token has Atlas.read and lacks SecretProject scope, a remote fetch for SecretProject returns unauthorized_project and sends zero objects. HTTP endpoints return HTTP 403 and native remotesapi gRPC returns PermissionDenied.
- [ ] ac-RevokedNodeCannotPublish: Given A holds a reference token, when IdentityServer disables A and revokes its grants before acceptance, then accept returns401 invalid_token and remote/main is unchanged.
- [ ] ac-OfflineLocalAuthorizationStillApplies: Given hub/IdentityServer is unreachable and a valid authorized local user, when a local TODO edit is requested, then it succeeds; an unauthorized local user still receives403.
- [ ] ac-LocalAppUserCannotPush: Given ordinary editing SQL credentials, when remote administrative procedures or public-ref writes are attempted, then permission is denied and no object publication occurs.
- [ ] ac-RevokedCredentialFailsFetchAndPublish: Given IdentityServer revocation completes, new fetch and publish requests with the old token both return invalid_token before transfer or ref mutation. HTTP endpoints return HTTP 401 and native remotesapi gRPC returns Unauthenticated.
- [ ] ac-SqlPortUnreachableAcrossLink: Given both services run, when LAB probes10.42.0.143:3306 and LEGION probes10.42.0.214:3306, then both connections fail; local127.0.0.1:3306 health succeeds.
- [ ] ac-UnknownCertificatePinRejected: Given the peer uses an unapproved SPKI or wrong SAN, when control/remote TLS connects, then tls_peer_untrusted occurs before bearer transmission.
- [ ] ac-PluginLeastPrivilegeDenial: Given a plugin session has Atlas.read but lacks publish, when capabilities load and a publication is nevertheless attempted, then publish is unavailable in the capability display, the request returns403 unauthorized_project, the denial is explicit and no SQL/CLI fallback or head change occurs.
- [ ] ac-Phase8ReciprocalSqlLinkIsolation: Phase 8 isolated acceptance. Record a matched local-success and cross-host-refusal pair in both directions from isolated fixture lanes on the exact candidate. Acceptance test: OwnedSqlIsHealthyLocallyAndUnreachableAcrossTheLabLink.
- [ ] ac-Phase8NativeRemoteRejectsWrongPinAndSan: Phase 8 isolated acceptance. Exercise wrong pin and wrong SAN on the pinned native remotes path on both hosts and assert no authenticated request reaches the permitted transport endpoint. Acceptance test: NativeHistoryRemoteRejectsWrongPinAndSanBeforeSendingBearer.
- [x] ac-Phase8PinnedGatewayReconnects: Given each enrolled peer uses its own pinned public TLS gateway origin and commits while its hub link is interrupted, when that same link is restored, then the ordinary worker authenticates at the configured origin, exchanges history through the normal gateway, and publishes and obtains durable acknowledgment for the expected reconciliation merge.

## TEST-MCP-234: Dolt fourth-provider support and schema migration acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-186 and TR-MCP-FEDERATION-013 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-FourProvidersResolve: Given keys sqlite,postgresql,sqlserver,dolt, when runtime and design-time factories resolve them, then each selects its own strategy/migration history; unknown key returns unsupported_provider.
- [ ] ac-DoltBaselineAndUpgrade: Given empty standalone Dolt then baseline schema1, when baseline and additive schema2 apply, then CRUD succeeds, data remains intact and repeated apply makes no further changes.
- [ ] ac-OriginalProviderMigrationsUnchanged: Given recorded hashes of the three original migration chains, when Dolt support is added, then those hashes match and all three real-provider upgrade fixtures pass.
- [ ] ac-UnsupportedSchemaRejected: Given application and project schema versions differ, when a domain operation requires storage behavior that the current combination cannot verify or represent faithfully, then it returns incompatible_schema before mutation. A verified compatible operation on the same project schema can proceed and preserves exact stored data outside its intended changes.
- [ ] ac-VersionedProjectNotMigratedAtStartup: Given a versioned project at schema1, when application starts, then no EF migration executes and its Dolt head/schema remain unchanged.
- [ ] ac-OldSchemaUnpublishedCommitMergesAfterUpgrade: Given B1 is unpublished on schema1 and hub S1 adds schema2 from C0, when preflight/upgrade and merge succeed, then B/main=M1 with both B1 and S1 ancestors and B1 row values preserved.
- [ ] ac-FeatureBranchSchemaCatchUp: Given main has accepted the hub's schema update S1 and an unpublished feature has not merged S1, when a feature write can be applied faithfully under its current schema, then it can proceed under the normal branch guards. A write that needs S1 remains closed until that feature's own merge with S1 validates. The catch-up preserves the feature history, committed rows, and any protected draft.
- [ ] ac-DirtyDraftBlocksBinaryUpgrade: Given any local branch has a draft, when Nuke preflight runs, then409 maintenance_not_ready prevents binary replacement and preserves the draft.
- [ ] ac-ContractBlockedUntilLocalBranchesAttested: Given unpublished feature lacks an expand-schema attestation, when contract migration is requested, then it is refused even if all public remote branches are current.
- [ ] ac-DeploymentPreflightBlocksDirtyOrUnattestedBranch: Given a ready public main but an unattested local feature, when deployment runs, then no binary/service/schema change occurs; explicit branch attestation is required. Phase 8 isolated acceptance. Run the actual supported entry point against dirty and unattested disposable fixtures and verify refusal with matching binary, service and schema before/after snapshots, preserved draft and a ready negative control. Acceptance test: NukeDeploymentRefusesDirtyOrUnattestedFixtureBeforeAnyMutation. The named native case must build and run using the hosted service's exact typed maintenance inventory and request. Verify the ready sibling reaches HTTP 200 before the mandatory elevation check, while the dirty and unattested requests produce HTTP 409 before any reservation. All three preserve the staged and installed binaries, service identity, schema, exact refs and working draft. Observe the running disposable service’s instance identity and lifecycle independently before, during and after the real Nuke invocation. A stop, restart, replacement or reconfiguration at the same endpoint must invalidate the preservation proof. Compare the full schema of the affected fixture branches before and after alongside the binary, exact refs, draft and typed reservation readback. The correct and deliberately changed observations must be distinguishable in the unit pre-test. Acceptance test: NukeRefusalPreservesObservedServiceInstanceAndLifecycle. Phase 8 isolated acceptance. For each real ready, dirty and unattested UpdateService invocation, retain independent before, in-flight and after observations of the same hosted disposable instance, its lifecycle and its configuration fingerprint. The in-flight observation must be linked to the actual typed preflight execution. Missing observations, transient reconfiguration, restart or replacement at the same endpoint must fail independently. Acceptance test: NukeRefusalCapturesLiveInstanceAndConfigurationAtPreflight.
- [ ] ac-WindowsWriterLockAndRestart: Given one Windows worker owns Atlas, when a second process starts or the owner crashes, then concurrent ownership is denied and restart recovers only after the OS releases its lock; committed rows and unpublished heads survive.
- [ ] ac-RealHostAcceptanceMatrix: Given isolated disposable Atlas stores on LAB and LEGION and FED-ATLAS-H/A/B fixtures, when Ph8 partitions/reconnects each control, publication/history, audit and identity path and restarts each application/worker, Dolt, gateway, identity and control/audit component at commit/publication/report boundaries, then every matrix row records exact heads/ancestor sets/rows/drafts/refs/epoch and audit receipts matching the workflow outcome, with zero missing provider/migration/recovery rows. Missing any component/path row fails acceptance; unrelated live projects retain their provider mappings and data. For each independent path outage, prove the selected path is unavailable while the other paths remain available, the scoped retry or refusal preserves local work and relevant refs, and recovery returns the expected durable receipt or status. For audit delivery, retain the exact durable origin event while the hub lacks it, then reconcile that event once after reconnect. Bind each reported row to its host, candidate, fault interval, tested state, and verified fixture inputs. A setup failure before the fault leaves that row unproven. For each deliberate hold, verify the exact pending state during the hold, then observe reconciliation after the held path is released. Attribute a recovery failure only when the path was available for the recovery observation. For each host, verify authenticated reachability through the actual component and its configured transport before injecting the fault. Fixture setup and platform prerequisites must permit the before, during, and after observations on that host. When an authenticated control poll is used as an availability witness, use an enrolled peer with independently verified pending work. The witness must read the exact expected head, epoch and generation without acknowledging its work. At the report boundary, if the captured request still has a current claim, verify its exact durable receipt and idempotent replay. If the ordinary worker obtains a newer claim after the held request times out, verify its one exact current receipt for the same hub epoch, generation and head, and verify that replaying the captured stale report is rejected without changing the receipt, revision, generation or refs. For a control-store process outage, verify the independent issuer and retained project and audit stores remain available, and verify the control-dependent API paths refuse service while authorized membership or the current hub epoch cannot be read. After the store returns, verify the same durable membership and epoch authorize the original work without skipping those checks. For an independently restarted audit store, observe authenticated inventory for an exact retained record and its receipt before the outage, unavailable inventory and delivery while its process is down, and the original record and receipt after recovery. During the outage, verify fresh identity issuance, authorized control polling with a pending peer, and native project history. A delivery attempted during the outage remains pending and is reconciled once with an idempotent receipt after the store returns. For provider migration and recovery evidence, create the entirely synthetic source and expected destination records in the test, and verify the test-owned scratch store supports the native SQLite migration and reopen before using its results. A fixture storage error leaves source, target and recovery assertions unproven for the affected row; retain the failed run and re-execute on a verified disposable scratch volume. When exporting or restoring synthetic SQL Server fixture data from a separate database process, verify that the runner and database process can both read and write the same disposable artifact directory at the exact configured path. Preserve native fixture failures and require successful CLI and MCP export plus artifact readback against the authored expected data. Before the four-provider regression, verify disposable engine datastores and native tool extraction paths have writable space for the complete selected roster. A capacity-related setup or storage failure leaves the affected cases unproven. Retain those failures and rerun the unchanged roster with adequate owned storage. The Phase 8 Build.Tests exit lane must derive its requested classes from the same host and operator-approved filters used for discovery, and the TRX must contain every applicable discovered test with zero failures and skips. The cumulative native gate must verify the pinned credential-helper runtime separately from the fixture launcher and isolate execution between fixture cases that share a Dolt ownership registry. Retain the complete selected test roster and the concurrency required within each case. Credential-helper startup or registry-lock failures leave affected observations unproven and the gate must retain the failing evidence. In a clean checkout, build the selected Build.Tests assembly through its Nuke test entry point before discovering the filtered roster. A missing test assembly or empty discovery fails the lane without counting any cases as passing. Decode filtered discovery output as UTF-8 and compare case-sensitive test names with the produced TRX, preserving Unicode in parameterized display names. The Build.Tests launcher must verify the disposable temp directory can hold xUnit adapter staging output before execution. A staging-quota error invalidates the attempt and requires retaining the failure and rerunning the same roster with adequate owned scratch space. Phase 8 isolated acceptance. Require an exact candidate/host/test/observation link for every required route, workflow, provider and recovery row, and verify canonical exports carry or point directly to the full matching current criteria. Build the receipt validator under the normal integration test project analyzers before using its result. A compilation failure leaves the receipt roster unverified. Acceptance test: Phase8ExitRejectsAnIncompleteObservationOrCriterionRoster. Require both hosts’ original passing receipts to demonstrate the actual deployment service instance and lifecycle observations, and the verified routing refusal and closed target write gate for the incomplete recovery fixture. Require the checked-in TR-MCP-FEDERATION-014 body and criterion text to match the live canonical record at exit. Reject missing observations and stale body text independently. Acceptance test: Phase8ExitRejectsIncompleteObservationAndStaleRequirementBody. The ordinary integration-test project build must compile and analyze the same exit receipt binding logic even when the exact-candidate evidence case is absent from test discovery. Explicit opt-in discovers and exercises that case against the original receipts. The migration projection must contain exactly one nonblank requirement body before its acceptance criteria heading, excluding the status row. A missing or duplicate body fails receipt binding. Phase 8 isolated acceptance. For every required observation, bind evidence to the exact original execution ID, host, candidate, test identity and typed outcome. Decline terminal-only service observations for deployment lifecycle. For U12 accept only the branch-owner refusal outcome, including its structured workflow evidence. Reject a passing agent-logging test substituted for that outcome, and reject a missing in-flight observation independently. Acceptance test: Phase8ExitRejectsMissingInWindowWitnessAndWrongWorkflowTest. Phase 8 isolated acceptance. Clean nested builds of the three-peer fixture must use the candidate central package versions and pass enforced NuGet audit before fault injection. A dependency audit failure must retain the original restore diagnostic and leaves its fault observation unproven. The receipt validator must reject a fixture startup failure even when an earlier run recorded a passing observation for that case. Acceptance test: Phase8ExitRejectsNestedFixtureAuditFailure.
- [ ] ac-StartIsolatedDoltTestInstance: Given the checksum-pinned Dolt executable and a non-elevated caller, when Nuke StartDoltTestInstance is invoked concurrently, each successful invocation starts and retains a distinct run-owned Dolt process and data directory on a distinct OS-selected loopback port, verifies SQL readiness, and exits zero with a machine-readable result containing the listening port and actual process ID. Routine startup creates no service and requests no elevation.
- [ ] ac-DoltTestRuntimeReusesVerifiedImage: Given the pinned Linux Dolt archive, repeated and concurrent runner operations reuse one checksum-verified extracted image per worktree and pin. ResolveBinary returns that stable image. Each live runner-owned instance executes from its own independently retireable copy-on-write image, preserving exact executable ownership and the cached bytes. Stop, failed start, and interrupted-start recovery retire only the affected image after its process has exited and retain the instance data and receipts. A missing image can be created atomically, corrupted or linked cache entries are refused, and filesystems without clone support use a verified private image with the same bounded lifetime. Phase 8 isolated acceptance. Refuse both symbolic links and hard-link aliases at the verified Linux image boundary. On a clone-capable filesystem, each named owned executable must independently show shared extents with its pinned image. On a non-clone-capable filesystem, start the real Dolt executable from its verified private copy, check it is ready, and verify stop retires that exact image only after exit while retaining instance data and receipts. Acceptance test: ResolveDoltRuntimeRejectsSymbolicAndHardLinkedCacheEntries and OwnedDoltStartStopOnNonReflinkFilesystemAndPerImageExtents. The native evidence must retain the complete named executable records and fallback lifecycle as structured JSON. Reject truncated nested records, including serialized object names in place of the named executable records. Acceptance test: OwnedDoltEvidenceRequiresStructuredCloneAndFallbackRecords.
- [ ] ac-StopOwnedDoltTestInstance: Given a successfully started instance, when Nuke StopDoltTestInstance receives exactly one of its port or process ID, it verifies current process ownership, stops only that process tree, verifies that its listener and process have exited, and retains the instance data and diagnostics. An ambiguous, unowned, or stale selector must never stop another process. Other running instances remain available.
- [ ] ac-DoltTestInstanceStartupCleansUp: Given an unavailable port, exited process, or unmet SQL readiness deadline, when startup cannot establish a verified instance within its bounded retry policy, it exits nonzero with safe diagnostics and without a successful instance result. It stops any exact child it started and retains diagnostics and data in the run-owned directory.
- [ ] ac-Phase8DirtyDraftRefusedBeforeBinarySwap: Phase 8 isolated acceptance. Use the Nuke entry point and independently observe that the dirty working set and package state survive refusal. Acceptance test: NukeDeploymentRefusesDirtyOrUnattestedFixtureBeforeAnyMutation.

## TEST-MCP-235: original-provider-to-Dolt migration tool acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-187 and TR-MCP-FEDERATION-014 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-ThreeSourceProviderRoundTrip: Given the same fixture in SQLite,PostgreSQL,SQL Server, when seed migration runs, then counts, typed hashes, IDs, nulls, Unicode, decimals, UTC precision and FK relationships match in Dolt.
- [ ] ac-ResumeAfterBatchCommit: Given target batch1 committed before a crash but its acknowledgement was lost, when resume runs, then batch1 is recognized by journal and no duplicate rows appear.
- [ ] ac-ChangedSnapshotRejected: Given manifest source hash S0, when source is replaced by S1 before resume, then409 migration_source_changed writes no additional target rows.
- [ ] ac-FailedVerifyCannotCutover: Given one row hash differs, when cutover is requested, then409 migration_verification_failed leaves source routing active and writes closed on the target.
- [ ] ac-SourceRetainedAfterCutover: Given verified cutover completes, when target receives a new TODO, then source backup remains present, read-only and byte-identical; the new TODO exists only in Dolt until an explicit recovery export.
- [ ] ac-MigrationJoinPreservesCommonAncestor: Given seed C0 is published and join imports J1, when join completes in Ph6, then C0 is an ancestor of J1 and reviewed main M1; no second root is created.
- [ ] ac-MigrationJoinDivergentRowRequiresReview: Given seed T1.title=A and frozen join T1.title=B, when join planning runs, then an explicit keep/take/manual decision is required before J1 even if Dolt would fast-forward.
- [ ] ac-JoinCutoverRequiresReviewedMain: Given J1 is verified but main integration is unresolved, when cutover runs, then409 migration_verification_failed preserves source routing; only verified reviewed M1 permits cutover.
- [ ] ac-DoltTodoExportPreservesNewWrites: Given A1 adds TODO T2 after cutover, when export-sqlite targets A1, then the new SQLite DB contains T2 and all TODO children/aliases with matching hashes, while the original source remains unchanged.
- [ ] ac-SeedPhaseRejectsJoin: Given only Ph3 is implemented, when mode=join is requested, then501 unsupported_capability creates no target commit or routing change.
- [ ] ac-FullProjectRecoveryPreservesAllDomains: Given Atlas has main=A1 with post-cutover TODO T1, requirement R1/mapping, use case U1/actor/flow/step, memory W1, portable setting K1 and promoted session S1/turn/action, plus unpublished feature=F1 and draft T2.title=draft, when export-project freezes both branches and verifies fresh SQLite snapshots plus operational backup, then all IDs/typed values/links/soft deletes match each captured working set, feature still resolves F1, T2 remains draft without a new Dolt commit, audit receipts reconcile, the retained Dolt archive contains A1/F1 ancestry and original SQLite bytes are unchanged. Omit W1 or feature in a negative control: migration_verification_failed prevents routing switch. Phase 8 isolated acceptance. Restore the archive, all refs/drafts, identity, control, audit/outbox and recovered SQLite domain data from one immutable fixture manifest. Verify fresh isolated reopen, known data and receipt reconciliation. An omitted protected domain or branch must prevent verified routing. Acceptance test: RestoreOneCompleteFixtureBackupAndReconcileAllStores. Submit the incomplete restored fixture through the same verified routing admission entry point used by the complete fixture. Independently verify that the admitted source route and its read/write behavior are unchanged, the incomplete target remains closed to writes, and the omitted branch or protected domain has not been admitted. Assert the before and after persisted routing state from known data authored inside the test. Acceptance test: IncompleteFixtureRecoveryCannotChangeVerifiedRouting.

## TEST-MCP-236: imported state does not repeat external effects acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-188 and TR-MCP-FEDERATION-015 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-ImportDoesNotSendExternalAction: Given A1 records an already-sent GitHub update, when B integrates A1, then B state includes the result and outbound GitHub/email invocation count is0.
- [ ] ac-RetryDoesNotRepeatEffect: Given accepted commit A1 and effect E1, when sync retries10 times, then the effect ledger still has one E1 and no new external dispatch occurs.
- [ ] ac-ImportedOperationalRowsRemainInert: Given audit backfill contains command names and receipt payloads, when the hub ingests them, then they are stored as evidence and no business command executes.
- [ ] ac-FederationBypassesQuadBrainKeyserver: Given QuadBrain coordinator is degraded but local authorization passes, when federation commit/control/audit operations execute, then none invokes the keyserver and valid local work succeeds.
- [ ] ac-PluginEffectBoundary: Given incoming A1 contains a TODO completed state and inert historical external-action metadata, when the plugin shows synchronization success, then it labels data received with zero external operations executed; requesting an external operation requires a separate explicit authorized command and its own receipt.

## TEST-MCP-237: safe shared-host editing and commit ownership acceptance tests

Status: pending. Revision audit amended 2026-11-10.
Verify FR-MCP-189 and TR-MCP-FEDERATION-016 using the exact pending Given/When/Then criteria below, including restored plugin obligations where applicable. Current plus prior Byrd gates require zero failures and zero skips.

**Acceptance Criteria:**
- [ ] ac-CommitCannotCaptureOtherAgentDraft: Given agent1 owns a draft, when agent2 commits the same branch, then409 branch_busy creates no commit and the draft remains agent1-owned.
- [ ] ac-ExpiredLeaseFenced: Given fence4 expires and fence5 is issued, when a fence4 edit arrives, then409 lease_lost persists no row changes.
- [ ] ac-PreviewChangeRequiresReview: Given preview fingerprint W1, when the working set becomes W2, then commit with W1 returns409 working_set_changed and requires a fresh preview.
- [ ] ac-LeaseLostDuringWriteRejected: Given a write admitted under fence4, when expiry occurs mid-transaction, then that write finishes under the gate before fence5 takeover; a later fence4 write is rejected.
- [ ] ac-CommitRetryReturnsSameHash: Given request R1 created A1 and reply was lost, when R1 retries after restart, then A1 is returned by its commit trailer and history contains no duplicate commit.
- [ ] ac-IncomingMergeCannotRaceAdmittedEdit: Given an edit holds the branch gate, when the integration worker requests a live head move, then it waits; after the edit finishes, fingerprint revalidation detects the draft and returns waiting_local_work without overwriting it.
- [ ] ac-PluginEditingOwnership: Given agent1 owns A/main fence4 with a draft, when agent2 views context and requests editing, then it sees the owner and branch, receives409 branch_busy, and may select a separate feature branch; owner release/takeover requires explicit authorization and preserves the main draft without commit or discard.

## TEST-MCP-AUDIT-003: Audit delivery, secret exclusion and backfill verification

Status: pending

AuditReachesHub, AuditRetryIdempotent and AuditBackfillVerified exercise permanent node and hub ledgers. CloneOmitsSecrets verifies project history exclusions; wiki export remains free of operational audit. Preserve exact compression and runtime-role tests in TEST-MCP-AUDIT-001/002.

- [ ] review20261110-1: Given source has100 TODO audit and20 generic audit records, when backfill verifies, then all120 matching hashes and receipts exist at the hub; missing one blocks cutover.

## TEST-MCP-FED-BACKFILL-001: Complete seed/join/audit backfill tests

Status: pending

Cover all explicitly classified domains, idempotent batch resume, no business-command fanout, typed hash parity, full session graph, identity aliases and audit receipts. Remove legacy local-read/hub-write and read-switch assertions in Dolt mode.

- [ ] review20261110-1: Given100 source TODO rows and120 audit records, when migration repeats after acknowledgement loss, then destination counts remain100/120, original timestamps/IDs resolve and external dispatch count is0.

## TEST-MCP-FED-ROUTE-001: Project isolation and legacy routing tests

Status: pending. Revision audit amended 2026-11-10.
Test missing/foreign project denial, different-host paths mapping to one logical project, token-to-project authorization and legacy fail-closed path/hash routing. Current ordinary TODO traffic is local, not forwarded.

**Acceptance Criteria:**
- [ ] review20261110-1: Given A Atlas and B SecretProject, when A supplies B path or hash, then403 unauthorized_project sends no B rows and performs no mutation.

## TEST-MCP-FED-WSSYNC-001: Portable configuration and drift tests

Status: pending

Test explicit committed portable configuration, host-value exclusion, hub-owned scope-layer drift and old legacy payload compatibility. Replace blanket equality of every host field and heartbeat-driven versioned mutation.

- [ ] review20261110-1: Given H layer release and A layer draft, when A heartbeats, then H remains release and drift=true; only a separately authorized policy commit changes it.

## TEST-MCP-MEMORY-FED-001: Versioned memory acceptance tests

Status: pending

Test scoped memory/version round trip, local offline CRUD, explicit-commit boundary, delete/update review and global-memory exclusion; retain legacy mode tests under explicit configuration.

- [ ] review20261110-1: Given different same-base edits to M1.text, when sync merges, then needs_review returns base/local/incoming values and retains the valid local head.

