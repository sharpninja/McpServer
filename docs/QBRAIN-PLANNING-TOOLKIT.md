# QBrain Planning Toolkit

Use the QBrain v0.8 plan template and schema together to prepare a Byrd Development Process v4 implementation plan.

- Use [qbrain-plan-create](https://github.com/sharpninja/McpServer/blob/develop/skills/qbrain-plan-create/SKILL.md) in Codex Plan mode for new work. Define scope, pin governing requirements, and declare the evidence and gates for each implementation slice.
- Use [qbrain-plan-migration](https://github.com/sharpninja/McpServer/blob/develop/skills/qbrain-plan-migration/SKILL.md) to convert an existing plan or handoff. Keep the source and record how each material item maps to the new plan, including unresolved decisions and historical evidence.
- Keep the [v0.8 template](https://github.com/sharpninja/McpServer/blob/develop/docs/plans/BDPv4-QBrain-Implementation-Plan-Template.yaml) and [matching schema](https://github.com/sharpninja/McpServer/blob/develop/docs/plans/BDPv4-QBrain-Implementation-Plan.schema.json) at the same revision. Use a user-selected authoritative pair when one is provided.

## From draft to review

Bind each slice to a verified TODO or native Task Group. A v0.8 phase uses either one inline default slice or references to top-level slices. Each implementation slice declares both execution entry and implementation exit. For a native Task Group, keep live membership, dependencies, and status in QBrain. The group's final hostile validation depends on every other member.

Validate the YAML against the companion schema, resolve the IDs and links, and reconcile the evidence and migration ledger where applicable. Pin the completed draft and its review inputs to an immutable Git revision before assembling a plan-ready hostile-validation packet. Approval and implementation are separate steps.