# Federation schema compatibility amendment

Status is proposed for operator approval. Applies to PLAN-FEDDOLT-001.

## Operator requirement

> Federation must be fault-tolerant where schema version mismatches would not affect actual data stored.

A difference in reported schema versions alone does not prevent a supported federation operation. A compatible operation has a verified result that preserves the intended typed values and the existing unrelated values, keys, references, and history. Compatibility covers the complete change being applied, including any new stored field that would otherwise be lost. Compatibility applies to the actual operation and its dependencies. An omitted field's persisted default or generated value and an applicable constraint are part of the result.

For a data-affecting mismatch, or where the intended effect cannot be verified, refuse the affected mutation before it changes live rows, working sets, or published refs. Retain the existing incompatible_schema behavior and diagnostic. Process independently compatible operations through their normal guards. If the target schema or head changes after verification, recheck compatibility before applying the operation. Binary replacement and destructive schema changes continue to require the existing all-branch readiness, draft disposition, and attestation.

## Acceptance criterion text

Add ac-CompatibleSchemaDifferenceDoesNotBlockSync to FR-MCP-181, TR-MCP-FEDERATION-008, and TEST-MCP-229.

> Given source and destination have different schema versions and an incoming change has a verified equivalent data effect on the destination, when synchronization applies that change, then the destination stores the intended typed values, preserves unrelated stored values and relationships, and advances the permitted ref with the expected ancestry and receipt. Applying the operation requires no schema migration or binary replacement solely to match version numbers.

Retain ac-IncompatibleSchemaDoesNotApply. Its existing example applies when the incoming change requires the newer schema for its actual data effect.

Replace the text of ac-UnsupportedSchemaRejected in FR-MCP-186, TR-MCP-FEDERATION-013, and TEST-MCP-234.

> Given application and project schema versions differ, when a domain operation requires storage behavior that the current combination cannot verify or represent faithfully, then it returns incompatible_schema before mutation. A verified compatible operation on the same project schema can proceed and preserves exact stored data outside its intended changes.

Replace the text of ac-FeatureBranchSchemaCatchUp in the same three records.

> Given main has accepted the hub's schema update S1 and an unpublished feature has not merged S1, when a feature write can be applied faithfully under its current schema, then it can proceed under the normal branch guards. A write that needs S1 remains closed until that feature's own merge with S1 validates. The catch-up preserves the feature history, committed rows, and any protected draft.

## Proof and phase placement

- Phase 0 Task 006 B7 proves compatibility and refusal in disposable native fixtures. A v1 sender updates a shared field on v2 while the destination preserves an independently populated v2-only value. The reverse case proceeds when the incoming change has no stored value that requires v2, such as an unused nullable field. Capture exact row and ref observations from an independent connection and after reopen.
- Test a case that needs the new field or loses precision, an omitted field with a changed persisted default, and missing or stale compatibility evidence. Each affected mutation refuses before live row, working-set, or ref changes. A compatible operation with a separate dirty draft, conflicting head, or failed domain guard still follows that guard's established outcome.
- Demonstrate that a compatible old-feature write can proceed and that a feature write requiring S1 remains closed until its own validated catch-up. Keep the destructive contraction and dirty-draft preflight cases as separate controls.
- For guarded publication, test a candidate whose stored changes are compatible despite the reported mismatch. Verify the same ancestry, approved ref movement, typed rows, and durable receipt as the same-schema control. Retain the existing schema, domain, authorization, and fencing checks for changes that cannot be applied faithfully.
- Phase 1 carries the provider/domain-operation criterion. Phase 6 adds the positive synchronization case to TASK-FEDPH6-003 and its existing TR and TEST coverage. The Phase 8 real-host matrix repeats mixed-version success and refusal on both hosts. Use the approved Windows-first sequence for Phase 0.
- Before starting the revised binding, require green positive and discriminating negative mocks against the approved cases. Bind those same assertions to the native observations, retain the exact fixture/source hashes and TRXs, and include the results in the existing phase exit and independent HV.

## Approval and traceability

After approval, apply the exact wording to the governing plan and the tracked federation requirement projections. Update the six existing MCP records from the approved plan in one supported batch, verify the IDs, mappings, ordering and satisfaction state by readback, and reconcile the current B7 definition and prior evidence before restarting affected work. Record prior same-schema and destructive-maintenance evidence under its original scope. Existing preflight and implementation phases own the compatibility mechanism and integration design.
