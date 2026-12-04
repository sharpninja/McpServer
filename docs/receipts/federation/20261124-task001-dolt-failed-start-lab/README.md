# Task 001 controlled LAB Dolt failed-start evidence

LAB-OMARCHY reproduced the same controlled SQL-readiness failure used in the [Windows probe](../20261124-task001-dolt-failed-start/README.md). On Linux the integrated runner opens a stable pidfd and signals the exact owned child during cleanup. The probe exercised those original functions with real Dolt 2.7.4 child processes under an ordinary user.

The physical, owner-only run root was `/tmp/fedph0-task001-controlled-lab-20261124T163340`. PowerShell.MCP routed the preflight and bounded invocation through the existing SSH alias to LAB PowerShell 7.7.0. The harness copied the pinned warm archive into its own registry and left the shared registry outside the test. The [summary](failed-start-summary.json) records the integrated runner, archive, executable and transformed runner hashes. The copied original matched the Windows-tested runner SHA-256 `D9723562C5EBFC47D14409F05AD72E7134BD097797D730A57B7ACD0952481986`.

## Gate and observed result

- The original, harness and controlled runner passed static parsing and PSScriptAnalyzer with zero warnings or errors. The outer WhatIf left the run root absent. Both runner variants passed WhatIf before live start and produced neither a registry lock nor an endpoint.
- One controlled runner invocation reached readiness three times. PIDs 2285127, 2285224 and 2285297 exclusively owned loopback ports 35851, 44485 and 38301, respectively. Each observation matched the pinned executable, birth, working directory, arguments and ordinary-user identity.
- The real Dolt CLI exited 1 when its parser saw the deliberately malformed `SELECT AS ready`. The original launcher exited 1 after three attempts, published no endpoint, and retained each Failed ownership record, data directory and nonempty server log. [Runner output](negative-runner.log.txt)
- The unmodified runner started sibling PID 2285020 on port 40713. An independent query returned `sibling_proof,1` before and after the failures with the same birth and listener. The unmodified stop returned the same PID and port. [Sibling start](sibling-start.json) · [Sibling stop](sibling-stop.json)
- A separate SSH readback found all four scoped process entries and listeners absent. It verified data and log retention and independently compared both runner snapshots outside the readiness function. [Teardown readback](lab-independent-readback.json)

## Controlled scope

The [transformation ZIP](readiness-transformation.zip) has one member, `readiness-transformation.diff`, SHA-256 `50D3A89843C1A97D4D925198E8A33F3E0F26FE6FB9D25A4DA2E0A5B22FF1051D`. It adds an ownership observation and changes the readiness query literal inside the copied `Invoke-DoltReadiness` function. Receipt byte hashes are in [SHA256SUMS.txt](SHA256SUMS.txt). The test helper remains in the private LAB input directory `/tmp/fedph0-task001-controlled-lab-input-20261124T163340` with SHA-256 `A685CD9631AD2264C7CCF4BE6824239F8663D15A34083AC8EB0887A9B8D42E22`.

This run covers real Linux pidfd cleanup after controlled CLI readiness failure. The unmodified public Nuke negative path, other failure causes, actual PID reuse and Task 001 completion review remain open. MCP audit session `Codex-20261124T163340Z-fedph0-task001-lab-failure` records the run.