# 2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
# Bind stop selection to real Nuke commands and independently read back the fixture processes.

function Get-NativeDoltRecoveryLive {
    <#
    .SYNOPSIS
    Observe one live PID incarnation, including its exact listener.
    #>
    param([System.Collections.IDictionary]$Run)

    $process = Get-Process -Id $Run.processId -ErrorAction Ignore
    if (-not $process) { return }
    try {
        if (-not $process.HasExited -and
            @(Get-NativeDoltListener -Port $Run.port).Where({ $_.pid -eq $Run.processId -and $_.address -ceq '127.0.0.1' }).Count -eq 1) {
            [ordered]@{runId=$Run.runId;pid=$process.Id;birth=(Get-DoltProcessBirth -Instance $process);port=$Run.port}
        }
    } finally { $process.Dispose() }
}

function Invoke-NativeDoltStopScope {
    <#
    .SYNOPSIS
    Measure the four selector cases with real Dolt fixtures in one disposable worktree.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Root)

    if (-not $PSCmdlet.ShouldProcess($Root,'measure isolated public Dolt Stop selection')) { return }
    if (@(Get-NativeDoltRecord -Root $Root).Count) { throw 'The Stop scope registry must be empty before launch.' }
    $runs = [Collections.Generic.List[object]]::new()
    $altered = @{}
    try {
        foreach ($role in @('interrupted','sibling','selected')) {
            $start = Invoke-NativeDoltNuke -Root $Root -Label "scope-start-$role" -Arguments 'StartDoltTestInstance'
            $record = @(Get-NativeDoltRecord -Root $Root -PinJournalOrigin | Where-Object {
                $_.state -ceq 'Ready' -and $_.runId -notin @($runs | ForEach-Object { $_.runId })
            })
            if ($start.exit -ne 0 -or $start.count -ne 1 -or $record.Count -ne 1) {
                throw "Could not uniquely identify the started $role fixture."
            }
            $runs.Add($record[0])
        }
        $interrupted,$sibling,$selected = $runs.ToArray()
        foreach ($run in $runs) {
            if (-not (Get-NativeDoltRecoveryLive -Run $run)) { throw "Missing verified run $($run.runId) before Stop." }
        }
        $interruptedPath = Join-Path $interrupted.root 'ownership.json'
        $selectedPath = Join-Path $selected.root 'ownership.json'
        $interruptedDraft = $interrupted.Clone()
        $interruptedDraft.state = 'Prepared'
        $interruptedDraft.published = $false
        $altered[$interrupted.runId] = $interrupted
        Save-DoltRunState -Path $interruptedPath -Value $interruptedDraft

        $parameters = @{Root=$Root;Runs=$runs.ToArray();Sibling=$sibling}
        $cases = [Collections.Generic.List[object]]::new()
        $cases.Add((Invoke-NativeDoltStopScopeCase @parameters -Case 'unowned' -Selector @('--dolt-test-port','1024')))

        $stale = $selected.Clone()
        $stale.birth = [long]$selected.birth + 1
        $altered[$selected.runId] = $selected
        Save-DoltRunState -Path $selectedPath -Value $stale
        $selectedByPid = @('--dolt-test-process-id',"$($selected.processId)")
        $cases.Add((Invoke-NativeDoltStopScopeCase @parameters -Case 'reused-live-pid' -Selector $selectedByPid))
        Save-DoltRunState -Path $selectedPath -Value $selected
        $altered.Remove($selected.runId)

        $selectedByPort = @('--dolt-test-port',"$($selected.port)")
        $cases.Add((Invoke-NativeDoltStopScopeCase @parameters -Case 'valid-ready' -Selector $selectedByPort))
        $interruptedByPid = @('--dolt-test-process-id',"$($interrupted.processId)")
        $cases.Add((Invoke-NativeDoltStopScopeCase @parameters -Case 'exact-interrupted' -Selector $interruptedByPid))

        $details = [ordered]@{selected=$selected.runId;interrupted=$interrupted.runId;sibling=$sibling.runId;
            actualBirth=$selected.birth;staleBirth=$stale.birth;cases=$cases.ToArray()}
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-stop-scope.json'),($details | ConvertTo-Json -Depth 12))
    } finally {
        foreach ($record in @(Get-NativeDoltRecord -Root $Root -PinJournalOrigin)) {
            if ($altered.ContainsKey($record.runId) -and $record.state -cin @('Starting','Prepared','Ready')) {
                $original = $altered[$record.runId]
                if (Get-NativeDoltRecoveryLive -Run $original) {
                    Save-DoltRunState -Path (Join-Path $original.root 'ownership.json') -Value $original
                }
            }
        }
        foreach ($record in @(Get-NativeDoltRecord -Root $Root -PinJournalOrigin | Where-Object state -CEQ 'Ready')) {
            $arguments = @('StopDoltTestInstance','--dolt-test-process-id',"$($record.processId)")
            $stop = Invoke-NativeDoltNuke -Root $Root -Label "scope-final-$($record.runId)" -Arguments $arguments
            if ($stop.exit -ne 0 -or (Get-NativeDoltRecoveryLive -Run $record)) {
                throw "Test-owned Dolt run $($record.runId) did not release during teardown."
            }
        }
    }
}

function Get-NativeDoltRecoveryJournalHash {
    <#
    .SYNOPSIS
    Hash each identified journal in the disposable fixture scope.
    #>
    param([object[]]$Runs)

    $hashes = [ordered]@{}
    foreach ($run in $Runs) {
        $hashes[$run.runId] = (Get-FileHash -LiteralPath (Join-Path $run.root 'ownership.json')).Hash
    }
    $hashes
}

function Invoke-NativeDoltStopScopeCase {
    <#
    .SYNOPSIS
    Measure one public Stop request against all runs in its own disposable registry.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Root,[string]$Case,[string[]]$Selector,[object[]]$Runs,[object]$Sibling)

    if (-not $PSCmdlet.ShouldProcess($Root,"measure public Dolt Stop scope for $Case")) { return }
    $before = @(foreach ($run in $Runs) { Get-NativeDoltRecoveryLive -Run $run })
    $beforeHashes = Get-NativeDoltRecoveryJournalHash -Runs $Runs
    $result = Invoke-NativeDoltNuke -Root $Root -Label "scope-$Case" -Arguments (@('StopDoltTestInstance') + $Selector)
    $after = @(foreach ($run in $Runs) { Get-NativeDoltRecoveryLive -Run $run })
    $afterHashes = Get-NativeDoltRecoveryJournalHash -Runs $Runs
    $changed = @($beforeHashes.Keys | Where-Object { $beforeHashes[$_] -cne $afterHashes[$_] })
    $retained = @($Runs | Where-Object {
        -not (Test-Path -LiteralPath (Join-Path $_.root 'data') -PathType Container) -or
        -not (Test-Path -LiteralPath (Join-Path $_.root 'server.log') -PathType Leaf)
    }).Count -eq 0

    [ordered]@{name=$Case;command=$result;beforeJournalHashes=$beforeHashes;afterJournalHashes=$afterHashes;
        evidence=[ordered]@{exitCode=$result.exit;results=$result.count;before=$before;after=$after;
            changedRuns=$changed;siblingSqlResult=(Get-NativeDoltSql -Run $Sibling);retainedEvidence=$retained}}
}
