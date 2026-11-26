# Current native Windows original-provider evidence

On PAYTON-LEGION2, Task 002 exercised three unchanged original-provider migration classes using the Nuke `TestGroups` target. The run used isolated native PostgreSQL 18.1 and SQL Server LocalDB 17.0.4025.3, plus the repository-pinned SQLite fixture. This supplements the [historical B1 dependency handoff](README.md#payton-legion2).

- SQLite ran 3 cases in `Decompose4nfBackfillMigrationTests`, run ID `20261126T072903-fedph0-task002-win-sqlite-migration`.
- PostgreSQL ran 2 cases in `PostgresDecompose4nfBackfillMigrationTests` and SQL Server ran 2 in `SqlServerDecompose4nfBackfillMigrationTests`, run ID `20261126T073351-fedph0-task002-win-network-migrations`. The LocalDB engine SHA-256 is `605043639EE8543E0FA27C29BADB84F331F7FA41F5C1AA14753FF68146D71F20`. After cleanup, the PostgreSQL process and listener and the run-owned LocalDB instance were absent.
- The two TRXs record **7 passed, 0 failed, and 0 skipped** on base `1539954d007d2753b8d59443a537ceeead08cb53`. Their test class Git blobs, in the order above, are `f65a3a61a791d4f1d493d7bad1625769945d304b`, `18143697c5ee669348a8d9260f05cf128845ab8e`, and `7b2d5e060bfa5415c2acaad690da765a90a4abc3`. All three match their counterparts at integration head `017ec923934fb84f315553783c2c20a0a811b320`.
- Task 002 owner session `Codex-20261126T120441Z-plugin-session`, turn `req-20261126T120451Z-task002-windows`. The original manifest records the full Nuke commands, source TRX paths, provider inputs, individual case names, and teardown details.

[Download the original TRXs, engine output, and manifest](windows-current-original-providers.zip). The ZIP SHA-256 is `30396DC8EEDFBCC1449509EBB8F7C4A9B19FB61132EA2201907C1256878D9937`. Each entry matches the retained original byte for byte.

- `verified-task002-windows-original-migrations.json` SHA-256 `ED8B8ED64871225D15ADC255DFEA8F6F10F331F5DFEBECA71414B2DC79623937`
- `postgres-sqlserver.stdout.log` SHA-256 `B66B102BAC39D4E65CB67DEA450B695D089CACD29F1BF2C21B976C3C3AA4B323`
- `postgres-sqlserver.trx` SHA-256 `960425081E6813A0B7EB2EC5AF54638AB9B106BE858B8B3355EBABB15BC651EE`
- `sqlite.trx` SHA-256 `8CD60281A2171367A9C85BFB063B6B391BF22AB5A4D083AA4EEC27F6F5724796`

This is focused native fixture and migration evidence for B1 and Task 002. Final-head full gate runs, the Task 008 service exercise, operator acceptance, and independent hostile validation remain Phase 0 exit requirements.