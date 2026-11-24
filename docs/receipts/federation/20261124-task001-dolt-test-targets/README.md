# Task001 Dolt test instance evidence

The disposable development fixture implements `TR-MCP-FEDERATION-013` and exercises the three test-instance criteria within `TEST-MCP-234`.

Run these from the same task worktree. Stop accepts one selector per invocation.

```powershell
./build.ps1 StartDoltTestInstance
./build.ps1 StopDoltTestInstance --dolt-test-port <port>
./build.ps1 StopDoltTestInstance --dolt-test-process-id <processId>
```

A successful start emits a JSON line with numeric `port` and `processId` after an actual SQL readiness query. Successful stop emits the selectors for the stopped instance. Each invocation exits zero on success. Dolt listens only on `127.0.0.1`, under the invoking user, with data, logs, and ownership records retained in `TestResults/dolt-test-instances/`.

## Verification on 2026-11-24

- [Mock gate before implementation](mock-before-implementation.trx). Nuke `TestGroups --test-groups Build.Tests:DoltTestInstanceContractTests --test-run-id t001-dolt-test-instance-mock-20261124T0732` ran 29 tests with zero failures and zero skips at 07:34:29 local. SHA-256 `CA627C1CA49FA3DABB3CB36921E104CB4380D207E39778FA6282892DF2BBBE29`.
- [Mock contract regression check](mock-after-implementation.trx). Nuke `TestGroups --test-groups Build.Tests:DoltTestInstanceContractTests --test-run-id t001-dolt-test-instance-post-20261124T080752` ran the same 29 tests with zero failures and zero skips at 08:07:59 local. SHA-256 `05F2D8ADC962DF86BC43FA83EF7270A8E5CD1B2C570ECE731A51C87BBFEC5093`.
- [Windows public targets](windows-native-nuke.json). Concurrent starts from two distinct worktrees each emitted one result. Port `61849` resolved to PID `13132`, and port `61850` resolved to PID `26888`. Missing, duplicate, foreign, and retired selectors failed. Both public stop selectors succeeded, and the sibling answered SQL after the first stop. No Dolt processes, their associated OS console hosts, or listeners remained after both stops. The output includes retained data and log locations. SHA-256 `39D3AF1F6D81E4C156C9C80A8ED89756F79C8D623C513EA5A8552DAD72E52EEA`.
- [Linux public targets](linux-native-nuke.json). On LAB-OMARCHY, four separate invocations of `pwsh -NoProfile -NonInteractive -File ./build.ps1` started and stopped two overlapping instances. Port `33561` resolved to PID `1903077`, and port `33023` resolved to PID `1903407`. Both public stop selectors succeeded, the sibling answered SQL after the first stop, and both data roots and logs remained. An OS readback found no descendants before stop, and neither Dolt PID nor listener remained after stop. SHA-256 `13A7F8B110EF22A3F101BA6AF70A3E16AA59EF1462296DBC2F526075C6296541`.
- [Linux direct-runner feasibility](linux-direct-runner.json). The pinned binary opened port `44257` under PID `1880831`. Stop by PID released the exact listener and process. SHA-256 `E005EBB278E105CE4C5C688A468A6EE0B35EF77C26C6341636DD27664D9B0351`.
- [C009 simultaneous launches from the same worktree](windows-same-worktree-c009.txt). Nuke 9.0.4 opens a single `.nuke/temp/build.log` in each worktree before running either target. Use one worktree per parallel task. Multiple fixtures can coexist in one worktree when the target invocations are sequential. The failing experiment recovered the exact instance that had started. [Nuke 9.0.4 logging source](https://github.com/nuke-build/nuke/blob/9.0.4/source/Nuke.Build/Logging.cs).

The Windows and Linux Dolt 2.7.4 archives and their executables are SHA-256 pinned in the runner. Dolt's `DOLT_DISABLE_EVENT_FLUSH` suppresses the detached metrics subprocess during fixture teardown. [Dolt 2.7.4 release assets](https://github.com/dolthub/dolt/releases/expanded_assets/v2.7.4), [Dolt 2.7.4 CLI implementation](https://github.com/dolthub/dolt/blob/v2.7.4/go/cmd/dolt/dolt.go#L783-L828).

Failed-start and recycled-identity cases are covered by the discriminating mock gate. Live runtime proof covers the positive lifecycle, sibling isolation, and the invalid selectors listed above. The full Phase 0 validation suite, Windows SCM hosting proof, and independent acceptance remain pending at Task Group 1 exit.

The native receipts record the tested source hashes. Candidate staging removed one trailing blank line from each source file. All preceding source bytes are identical.
