# Task003 mixed-version guarded publication mock

TASK-FEDPH0-003 Planning, 2026-11-26. This fixture traces FR-MCP-181, TR-MCP-FEDERATION-008 and TEST-MCP-229, including ac-CompatibleSchemaDifferenceDoesNotBlockSync and ac-IncompatibleSchemaDoesNotApply. The approved source is docs/plans/2026-11-26-federation-schema-compatibility-amendment.md at 64fabe4071f32c9659a8d0a7bdf2b2626abe9c52, blob fa465efed7f5cb2b0f708df3fc15d9c01824f465.

## Publication observations

The existing immutable request, upload, guarded publish, durable receipt, restart and independent state-read seams remain in use. The mixed-version probe adds an independent typed read of the immutable incoming candidate, typed committed and working rows for the current public target, and ordered admission observations captured within the attempt. These are fixture measurements and carry no new publication API fields.

A compatibility observation binds the candidate commit to the exact target head, reported schema version and schema fingerprint. A successful check includes the complete expected typed projection. The source observation identifies its assignments, omitted fields and stored effect. Destination readback checks exact typed values, numeric precision, column presence, persisted defaults, row keys, relationships and unrelated rows. It also checks complete public and source ancestry, non-target refs, separate source and hub drafts, durable operation identity and exact generation. Reopening the fixture and replaying the request returns the same durable receipt. A successful equivalent operation requires zero schema migrations and binary replacements.

The independent AtApply observation is captured before live mutation. A target change requires a fresh check after the fencing step. A compatible recheck on a changed schema can pass the remaining guards. A concurrent head change retains the established compare-and-swap refusal and preserves the rival head and its data. Loss, an omitted value with a different persisted default, constraint failure, unknown compatibility, and missing current evidence return incompatible_schema. The refused attempt leaves the AtApply rows, working set, refs, history, generation and receipt state intact. The trace rejects a live mutation even if a later read would show its reversal.

## Frozen cases

- A same-schema publication control and equivalent older-to-newer and newer-to-older cases. The older source updates shared fields and preserves destination-only annotations. The newer source's unused nullable annotation carries no stored value into the older destination.
- Stored field loss, numeric precision loss, changed persisted default for an omitted insert field, a target constraint failure, unknown compatibility and missing compatibility.
- A stale head with successful fresh verification and a normal head conflict. A changed schema with a successful fresh check, a fresh data-loss result or missing current evidence.
- Authorization, domain and fencing refusals around equivalent data. The separate source and hub drafts remain available at every checkpoint.

The existing same-schema process-death matrix remains in the same test class. Deliberate wrong observations change one field or event in the separate script, including typed values, keys, unrelated rows, workset membership, ref state, receipt identity, schema fingerprint and event order. One Windows Nuke TestGroups filter selects Phase0RemotePublicationMockGateTests. Task006 owns the independent B7 migration, sync and feature-branch mock and native seams. Production, native Windows, Linux and phase gates remain separate.
