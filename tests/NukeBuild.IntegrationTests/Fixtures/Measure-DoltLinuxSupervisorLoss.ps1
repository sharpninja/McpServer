# 2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Bind the shared recovery assertions to the real Linux session and retained fixture journals.
# 2026-11-29, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Prepare the input gate before the copied supervisor starts the pinned Dolt executable.

function Get-NativeDoltSupervisorLossEvidence {
    <#
    .SYNOPSIS
    Read the original session after cleanup and verify a separate fixture still answers SQL.
    #>
    param([System.Collections.IDictionary]$Run,[System.Collections.IDictionary]$Cut,[System.Collections.IDictionary]$Sibling)

    $worker = Get-DoltLinuxStat -Identifier $Cut.workerId
    $remaining = @(Get-DoltGroupMember -GroupId $Cut.session -SessionOnly | ForEach-Object id)
    [ordered]@{childPid=$Cut.childPid;siblingPid=$Sibling.processId;
        supervisorExitedFirst=($Cut.workerId -eq $Cut.session -and
            (-not $worker -or ($worker.birth -eq $Cut.workerBirth -and $worker.state -in @('Z','X'))));
        before=@($Cut.before);after=$remaining;listenerBefore=$Cut.listenerBefore;
        listenerAfter=[bool]@(Get-NativeDoltListener -Port $Run.port | Where-Object pid -EQ $Cut.childPid).Count;
        published=$Run.published;journalState=$Run.state;retainedEvidence=(
            [IO.Directory]::Exists((Join-Path $Run.root 'data')) -and
            [IO.File]::Exists((Join-Path $Run.root 'worker.json')) -and
            [IO.File]::Exists((Join-Path $Run.root 'ownership.json')));
        siblingSqlResult=(Get-NativeDoltSql -Run $Sibling)}
}

function Stop-NativeDoltFixtureSupervisor {
    <#
    .SYNOPSIS
    Exit only the kernel session leader that belongs to the test's unpublished run.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([System.Collections.IDictionary]$Run,[System.Collections.IDictionary]$Authority)

    if (-not $PSCmdlet.ShouldProcess($Run.root,'interrupt the test-owned Linux Dolt supervisor')) { return }
    $descriptor = [DoltTestNativeContainment]::OpenPid($Authority.id,0)
    if ($descriptor -lt 0) { throw 'The selected disposable supervisor did not open.' }
    $handle = [Microsoft.Win32.SafeHandles.SafeFileHandle]::new([IntPtr]$descriptor,$true)
    try {
        $worker = Get-DoltLinuxStat -Identifier $Authority.id
        $child = Get-DoltLinuxStat -Identifier $Run.processId
        $arguments = [IO.File]::ReadAllText("/proc/$($Authority.id)/cmdline").TrimEnd([char]0).Split([char]0)
        if (-not $worker -or -not $child -or $Run.published -or $Run.state -cne 'Prepared' -or
                $worker.birth -ne $Authority.birth -or $worker.session -ne $Authority.id -or
                $child.birth -ne $Run.birth -or $child.session -ne $Authority.id -or $child.parent -ne $Authority.id -or
                $Authority.owner -cne $Run.owner -or (Get-DoltProcessOwner -Identifier $Authority.id) -cne $Run.owner -or
                $arguments[-1] -cne $Run.root -or $arguments[-2] -cne '-RunRoot') {
            throw 'The exact unpublished test supervisor could not be verified.'
        }
        if ([DoltTestNativeContainment]::SignalPid($handle,9,[IntPtr]::Zero,0) -ne 0) { throw 'The verified supervisor did not exit.' }
    } finally { $handle.Dispose() }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $state = Get-DoltLinuxStat -Identifier $Authority.id
        if (-not $state -or ($state.birth -eq $Authority.birth -and $state.state -in @('Z','X'))) { return }
        Start-Sleep -Milliseconds 20
    } while ($clock.Elapsed.TotalSeconds -lt 4)
    throw 'The original supervisor remained live after the test interruption.'
}

function Invoke-NativeDoltLinuxSupervisorLoss {
    <#
    .SYNOPSIS
    Measure real launch, SQL-readiness and next-invocation recovery with a live sibling.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string[]]$Roots)

    $root,$siblingRoot = $Roots
    if (-not $PSCmdlet.ShouldProcess($root,'measure three native Linux supervisor loss cases')) { return }
    Initialize-DoltContainment
    $workerFile = Join-Path $root 'tools/powershell/federation/Invoke-DoltTestInstanceWorker.ps1'
    $workerCopy = [IO.File]::ReadAllBytes($workerFile)
    $baselineHash = (Get-FileHash -LiteralPath $workerFile).Hash
    $cases = [Collections.Generic.List[object]]::new()
    try {
        $start = Invoke-NativeDoltNuke -Root $siblingRoot -Label 'supervisor-sibling-start' -Arguments 'StartDoltTestInstance'
        $siblings = @(Get-NativeDoltRecord -Root $siblingRoot -PinJournalOrigin | Where-Object state -CEQ 'Ready')
        if ($start.exit -ne 0 -or $start.count -ne 1 -or $siblings.Count -ne 1) { throw 'Expected one independent ready Dolt sibling.' }
        $sibling = $siblings[0]
        $shim = Join-Path $PSScriptRoot 'DoltLinuxSupervisorLossFixture.ps1'
        $overlay = Join-Path (Split-Path -Parent $workerFile) 'DoltLinuxSupervisorLossFixture.ps1'
        [IO.File]::Copy($shim,$overlay)
        $scriptText = [IO.File]::ReadAllText($workerFile)
        $beforeLaunch = '    $child = [Diagnostics.Process]::Start($launch)'
        $beforeReport = '    $observed.processId = $child.Id'
        $beforeReply = '                Save-DoltRunState -Path $readinessReplyPath -Value $reply'
        $bootstrap = 'Initialize-DoltContainment'
        foreach ($anchor in $beforeLaunch,$beforeReport,$beforeReply,$bootstrap) {
            if ([regex]::Matches($scriptText,[regex]::Escape($anchor)).Count -ne 1) { throw "Missing unique worker checkpoint: $anchor" }
        }
        $scriptText = $scriptText.Replace($bootstrap,($bootstrap + "`n" + '. (Join-Path $PSScriptRoot ''DoltLinuxSupervisorLossFixture.ps1'')'))
        $scriptText = $scriptText.Replace($beforeLaunch,('    Set-NativeDoltStartupGate -Launch $launch -Root $root' + "`n" + $beforeLaunch))
        $scriptText = $scriptText.Replace($beforeReport,('    Exit-NativeDoltSupervisorAtCheckpoint -Checkpoint spawn-before-report -Root $root -LocalPort $record.port -ChildProcessId $child.Id' + "`n" + $beforeReport))
        $scriptText = $scriptText.Replace($beforeReply,('                if ($reply.status -ceq ''ready'') { Exit-NativeDoltSupervisorAtCheckpoint -Checkpoint sql-ready-before-confirm -Root $root -LocalPort $record.port -ChildProcessId $child.Id }' + "`n" + $beforeReply))
        [IO.File]::WriteAllText($workerFile,$scriptText)
        $overlayHash = (Get-FileHash -LiteralPath $workerFile).Hash
        try {
            foreach ($checkpoint in @('spawn-before-report','sql-ready-before-confirm')) {
                $parameters = @{Root=$root;Label=$checkpoint;Script=(Join-Path $root 'build.ps1');Arguments='StartDoltTestInstance';
                    EnvironmentOverrides=@{QBA_TEST_DOLT_SUPERVISOR_CUT=$checkpoint}}
                $start = Receive-NativeDoltCommand -Invocation (Start-NativeDoltCommand @parameters)
                $attempts = @(foreach ($run in @(Get-NativeDoltRecord -Root $root -PinJournalOrigin | Sort-Object attempt)) {
                    $observationPath = Join-Path $run.root 'native-supervisor-loss.json'
                    if (-not [IO.File]::Exists($observationPath)) { continue }
                    $cut = Read-DoltRunState -Path $observationPath
                    if ($cut.name -cne $checkpoint) { continue }
                    [ordered]@{checkpoint=$cut;runId=$run.runId;evidence=(Get-NativeDoltSupervisorLossEvidence -Run $run -Cut $cut -Sibling $sibling)}
                })
                $cases.Add([ordered]@{name=$checkpoint;command=$start;attempts=$attempts})
            }
        } finally {
            [IO.File]::Copy($workerFile,(Join-Path $EvidenceRoot 'instrumented-supervisor.ps1'))
            [IO.File]::WriteAllBytes($workerFile,$workerCopy)
        }
        if ((Get-FileHash -LiteralPath $workerFile).Hash -cne $baselineHash) { throw 'The original supervisor bytes were not restored.' }

        $caller = Join-Path $PSScriptRoot 'Start-DoltPreparedTestFixture.ps1'
        $invocationId = [guid]::NewGuid().ToString('N')
        $privateResult = Join-Path $EvidenceRoot 'prepared-controller-result.json'
        $startArguments = @('-Root',$root,'-Invocation',$invocationId,'-ResultPath',$privateResult)
        $prepared = Receive-NativeDoltCommand -Invocation (Start-NativeDoltCommand -Root $root -Label 'prepare-interrupted-run' -Script $caller -Arguments $startArguments)
        $matching = @(Get-NativeDoltRecord -Root $root -PinJournalOrigin | Where-Object invocation -CEQ $invocationId)
        if ($prepared.exit -ne 0 -or $matching.Count -ne 1 -or $matching[0].state -cne 'Prepared' -or $matching[0].published) {
            throw 'The test controller did not leave one isolated, prepared Dolt run.'
        }
        $orphan = $matching[0]
        if ($orphan.callerId -ne $prepared.invocationPid -or (Get-DoltLinuxStat -Identifier $orphan.callerId)) {
            throw 'The original private controller was not observed exited.'
        }
        $authority = Read-DoltRunState -Path (Join-Path $orphan.root 'worker.json')
        Stop-NativeDoltFixtureSupervisor -Run $orphan -Authority $authority
        $before = @(Get-DoltGroupMember -GroupId $authority.id -SessionOnly | ForEach-Object id)
        $cut = [ordered]@{name='retry-after-controller-exit';workerId=$authority.id;workerBirth=$authority.birth;
            childPid=$orphan.processId;childBirth=$orphan.birth;reportedPid=$authority.processId;session=$authority.id;
            before=$before;listenerBefore=[bool]@(Get-NativeDoltListener -Port $orphan.port | Where-Object pid -EQ $orphan.processId).Count}
        Save-DoltRunState -Path (Join-Path $orphan.root 'native-retry-boundary.json') -Value $cut
        $retry = Invoke-NativeDoltNuke -Root $root -Label $cut.name -Arguments 'StartDoltTestInstance'
        $terminal = Read-DoltRunState -Path (Join-Path $orphan.root 'ownership.json')
        $cases.Add([ordered]@{name=$cut.name;command=$retry;attempts=@([ordered]@{checkpoint=$cut;runId=$terminal.runId;
            evidence=(Get-NativeDoltSupervisorLossEvidence -Run $terminal -Cut $cut -Sibling $sibling)})})
        $receipt = [ordered]@{baselineWorkerSha256=$baselineHash;instrumentedWorkerSha256=$overlayHash;cases=$cases.ToArray()}
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-linux-supervisor-loss.json'),($receipt | ConvertTo-Json -Depth 12))
    } finally {
        foreach ($fixture in $Roots) {
            foreach ($run in @(Get-NativeDoltRecord -Root $fixture -PinJournalOrigin | Where-Object state -CEQ 'Ready')) {
                $arguments = @('StopDoltTestInstance','--dolt-test-process-id',"$($run.processId)")
                $stop = Invoke-NativeDoltNuke -Root $fixture -Label "supervisor-final-$($run.runId)" -Arguments $arguments
                $child = Get-DoltLinuxStat -Identifier $run.processId
                if ($stop.exit -ne 0 -or ($child -and $child.birth -eq $run.birth -and $child.state -notin @('Z','X'))) {
                    throw "Test-owned Dolt run $($run.runId) did not stop."
                }
            }
        }
    }
}
