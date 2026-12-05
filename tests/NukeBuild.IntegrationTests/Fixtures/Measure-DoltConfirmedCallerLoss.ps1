<#
.SYNOPSIS
Measures the confirmed registered caller, owned Windows job, and ordinary public Stop recovery.
.DESCRIPTION
2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
Reuses the real fixture launcher and complete job observation. This support is dot-sourced only
for the scoped native case. It never signals the caller or supplies an external runtime switch.
2026-12-05, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
Attribute observed live members only to their own run while checking all retained jobs and listeners.
#>

function Get-NativeDoltConfirmedJournal {
    param([System.Collections.IDictionary]$Run)
    [ordered]@{runId=$Run.runId;invocationId=$Run.invocation;runRoot=$Run.root;state=$Run.state;published=$Run.published
        caller=[ordered]@{processId=$Run.callerId;birth=$Run.callerBirth;owner=$Run.owner}
        processId=$Run.processId;processBirth=$Run.birth;port=$Run.port;failure=$Run['failure']}
}

function Get-NativeDoltConfirmedRun {
    param([string]$Root,[string]$Invocation)
    $selected=@(Get-NativeDoltRecord -Root $Root | Where-Object { $_.state -cin @('Prepared','Ready','Stopped') -and (-not $Invocation -or $_.invocation -ceq $Invocation) })
    if ($selected.Count -ne 1) { throw 'Expected one exact test-owned run in the disposable registry.' }
    $selected[0]
}

function Get-NativeDoltConfirmedJob {
    param([string]$Fixture,[System.Collections.IDictionary]$Run,[ValidateSet('Ready','Terminal')][string]$Phase)
    $scriptPath=Join-Path $PSScriptRoot 'Measure-DoltPrivateResultScope.ps1'
    & $scriptPath -RepositoryRoot $RepositoryRoot -FixtureRoot $Fixture -RunId $Run.runId -Phase $Phase |
        ConvertFrom-Json -AsHashtable
}

function Get-NativeDoltConfirmedLive {
    param([string]$Fixture,[System.Collections.IDictionary]$Run)
    $job=Get-NativeDoltConfirmedJob -Fixture $Fixture -Run $Run -Phase Ready
    $worker=Read-DoltRunState -Path (Join-Path $Run.root 'worker.json')
    $launch=Get-NativeDoltLaunchObservation -Run $Run
    $data=Get-Item -LiteralPath $launch.dataDirectory.resolvedPath
    if ($data.Name -cne 'data' -or $data.Parent.FullName -ine $Run.root) { throw 'Live Dolt data is outside its exact root.' }
    $listener=$job.Listeners[0]
    [ordered]@{runRoot=$data.Parent.FullName;processId=$launch.dataDirectory.processId;processBirth=$launch.observedBirth
        owner=(Get-NativeDoltOwner -Identifier $launch.dataDirectory.processId);listeningAddress=$listener.Address
        port=$launch.provenance.launchPort;listenerOwners=@($job.Listeners | ForEach-Object ProcessId);sqlResult=(Get-NativeDoltSql -Run $Run)
        supervisorId=$worker.id;supervisorBirth=$worker.birth;ownedProcessIds=@($job.Members | ForEach-Object Id)
        members=$job.Members;nativeJob=$job.KernelJob;launch=$launch}
}

function Get-NativeDoltConfirmedRemaining {
    param([object[]]$Members)
    foreach ($member in $Members) {
        $process=Get-Process -Id $member.Id -ErrorAction Ignore
        if (-not $process) { continue }
        try {
            if (-not $process.HasExited -and (Get-DoltProcessBirth -Instance $process) -eq $member.Birth) { [int]$member.Id }
        } catch [InvalidOperationException] {
            if (-not $process.HasExited) { throw }
        } finally { $process.Dispose() }
    }
}

function Invoke-NativeDoltConfirmedCallerLoss {
    [CmdletBinding(SupportsShouldProcess)]
    param([string[]]$Roots,[string]$Invocation)
    if (-not $PSCmdlet.ShouldProcess($Roots[0],'measure Ready after the exact caller exits and use public known-port Stop')) { return }
    $selectedRoot,$siblingRoot=$Roots
    $childPath=Join-Path $PSScriptRoot 'Invoke-DoltConfirmedCallerFixture.ps1'
    $siblingRunner=Join-Path $siblingRoot 'tools/powershell/federation/Invoke-DoltTestInstance.ps1'
    $stopPortParameter='--dolt-test-port'
    $publicTarget='StopDoltTestInstance'
    $currentOwner=Get-DoltProcessOwner -Identifier $PID
    $caller=$beforeLive=$afterLive=$siblingBefore=$null
    try {
        $siblingArguments=@('-Operation','Start','-RepositoryRoot',$siblingRoot)
        $siblingStart=Receive-NativeDoltCommand (Start-NativeDoltCommand -Root $siblingRoot -Label 'start-sibling' -Script $siblingRunner -Arguments $siblingArguments)
        $sibling=Get-NativeDoltConfirmedRun -Root $siblingRoot
        if ($siblingStart.exit -ne 0 -or $siblingStart.count -ne 1 -or $sibling.state -cne 'Ready') { throw 'No independent ready sibling.' }
        $siblingBefore=Get-NativeDoltConfirmedLive -Fixture $siblingRoot -Run $sibling
        $callerArguments=@('-FixtureRoot',$selectedRoot,'-InvocationId',$Invocation)
        $caller=Start-NativeDoltCommand -Root $selectedRoot -Label 'registered-private-caller' -Script $childPath -Arguments $callerArguments
        $proc=$caller.process
        $callerIdentity=[ordered]@{processId=$proc.Id;birth=(Get-DoltProcessBirth -Instance $proc)
            owner=(Get-DoltProcessOwner -Identifier $proc.Id)}
        if ($proc.HasExited -or $callerIdentity.birth -le 0 -or $callerIdentity.owner -cne $currentOwner) {
            throw 'The launched disposable caller has no independently verified birth and owner.'
        }
        $marker=Join-Path $selectedRoot "$Invocation.confirmed"
        $watch=[Diagnostics.Stopwatch]::StartNew()
        while (-not (Test-Path -LiteralPath $marker -PathType Leaf)) {
            if ($proc.HasExited -or $watch.Elapsed.TotalSeconds -ge 120) { throw 'The registered fixture caller did not reach its genuine Confirm.' }
            Start-Sleep -Milliseconds 50
        }
        $prepared=Read-DoltRunState -Path (Join-Path $EvidenceRoot 'prepared-journal.json')
        $confirmed=Read-DoltRunState -Path (Join-Path $EvidenceRoot 'confirmed-journal.json')
        $beforeExit=Get-NativeDoltConfirmedRun -Root $selectedRoot -Invocation $Invocation
        if ($beforeExit.runId -cne $confirmed.runId -or $beforeExit.state -cne 'Ready' -or -not $beforeExit.published -or
            $beforeExit.owner -cne $callerIdentity.owner -or $beforeExit.callerId -ne $callerIdentity.processId -or
            $beforeExit.callerBirth -ne $callerIdentity.birth) { throw 'The live Ready record does not match the tracked caller.' }
        $beforeLive=Get-NativeDoltConfirmedLive -Fixture $selectedRoot -Run $beforeExit
        $callerWasAlive=-not $proc.HasExited -and (Get-DoltProcessBirth -Instance $proc) -eq $callerIdentity.birth -and
            (Get-DoltProcessOwner -Identifier $proc.Id) -ceq $callerIdentity.owner
        if (-not $callerWasAlive) { throw 'The exact registered caller exited before the Ready witness.' }
        [IO.File]::Open((Join-Path $selectedRoot "$Invocation.release"),'CreateNew','Write','None').Dispose()
        try { $done=Receive-NativeDoltCommand -Invocation $caller } finally { $caller=$null }
        if ($done.exit -ne 73 -or $done.invocationPid -ne $callerIdentity.processId) { throw 'The exact caller did not report its fixture exit.' }
        $afterExit=Get-NativeDoltConfirmedRun -Root $selectedRoot -Invocation $Invocation
        if ($afterExit.runId -cne $beforeExit.runId -or $afterExit.callerId -ne $callerIdentity.processId -or
            $afterExit.callerBirth -ne $callerIdentity.birth -or $afterExit.owner -cne $callerIdentity.owner) {
            throw 'The exact ownership journal changed after the caller exited.'
        }
        [IO.File]::Copy((Join-Path $afterExit.root 'ownership.json'),(Join-Path $EvidenceRoot 'post-caller-exit-journal.json'))
        $afterLive=Get-NativeDoltConfirmedLive -Fixture $selectedRoot -Run $afterExit
        $arguments=@($publicTarget,$stopPortParameter,"$($afterExit.port)")
        $stop=Invoke-NativeDoltNuke -Root $selectedRoot -Label 'public-known-port-stop' -Arguments $arguments
        $terminal=Get-NativeDoltConfirmedRun -Root $selectedRoot -Invocation $Invocation
        [IO.File]::Copy((Join-Path $terminal.root 'ownership.json'),(Join-Path $EvidenceRoot 'selected-terminal-journal.json'))
        $terminalJob=Get-NativeDoltConfirmedJob -Fixture $selectedRoot -Run $terminal -Phase Terminal
        $remaining=@(Get-NativeDoltConfirmedRemaining -Members $afterLive.members)
        $siblingAfter=Get-NativeDoltConfirmedLive -Fixture $siblingRoot -Run $sibling
        if (-not $terminalJob.JobGone) { throw 'The exact owned job remained after public Stop.' }
        $selectorPattern='(?m)^\{"port":\d+,"processId":\d+\}\r?$'
        $callerOutput=[IO.File]::ReadAllText((Join-Path $EvidenceRoot 'registered-private-caller.stdout.log'))
        $stopOutput=[IO.File]::ReadAllText((Join-Path $EvidenceRoot 'public-known-port-stop.stdout.log'))
        $callerSelectors=@([regex]::Matches($callerOutput,$selectorPattern) | ForEach-Object { $_.Value.Trim() })
        $stopSelectors=@([regex]::Matches($stopOutput,$selectorPattern) | ForEach-Object { $_.Value.Trim() })
        $serverLog=Join-Path $terminal.root 'server.log'
        $teardown=[ordered]@{exitCode=$stop.exit;selectedProcessId=$terminal.processId;ownedBefore=$afterLive.ownedProcessIds
            exitedProcessIds=@($afterLive.ownedProcessIds | Where-Object { $_ -notin $remaining });aliveOwnedAfter=$remaining
            selectedListenerGone=$terminalJob.Listeners.Count -eq 0;siblingSqlResult=$siblingAfter.sqlResult
            retainedData=(Test-Path -LiteralPath (Join-Path $terminal.root 'data') -PathType Container)
            retainedLogs=(Test-Path -LiteralPath $serverLog -PathType Leaf) -and (Get-Item -LiteralPath $serverLog).Length -gt 0}
        $observation=[ordered]@{prepared=(Get-NativeDoltConfirmedJournal -Run $prepared)
            beforeExit=(Get-NativeDoltConfirmedJournal -Run $beforeExit);callerWasAliveAtConfirmation=$callerWasAlive
            callerAfter=[ordered]@{identity=$callerIdentity;exited=$true;exitCode=$done.exit;publishedSelectors=$callerSelectors}
            afterExit=(Get-NativeDoltConfirmedJournal -Run $afterExit);liveBeforeExit=$beforeLive;liveAfterExit=$afterLive
            stop=[ordered]@{target=$arguments[0];fixtureRoot=$stop.root;portSelector=[int]$arguments[2];processIdSelector=$null
                calls=1;results=$stopSelectors;terminal=(Get-NativeDoltConfirmedJournal -Run $terminal);teardown=$teardown}
            siblingBefore=$siblingBefore;siblingAfter=$siblingAfter}
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-confirmed-caller.json'),([ordered]@{caller=$callerIdentity
            observation=$observation;callerCommand=$done;stopCommand=$stop;stopArguments=$arguments;terminalJob=$terminalJob} | ConvertTo-Json -Depth 12))
    } finally {
        $problems=[Collections.Generic.List[string]]::new()
        $callerCleanup=if ($caller) {
            try { Receive-NativeDoltCommand -Invocation $caller }
            catch { $problems.Add($_.Exception.Message) }
        }
        $cleanup=@(foreach ($scope in $Roots) {
            try {
                foreach ($run in @(Get-NativeDoltRecord -Root $scope)) {
                    if ($run.owner -cne $currentOwner -or $run.root -ine (Join-Path $scope "TestResults/dolt-test-instances/$($run.runId)") -or
                        $run.runId -cnotmatch '^[0-9a-f]{32}$' -or $run.port -lt 1024 -or $run.port -gt 65535 -or
                        ($scope -ieq $selectedRoot -and $run.invocation -cne $Invocation)) { throw 'Unexpected journal in disposable cleanup scope.' }
                    $cleanupCommand=if ($run.state -cin @('Starting','Prepared','Ready')) {
                        Invoke-NativeDoltNuke -Root $scope -Label "confirmed-cleanup-$($run.runId)" -Arguments @($publicTarget,$stopPortParameter,"$($run.port)")
                    }
                    $ended=Read-DoltRunState -Path (Join-Path $run.root 'ownership.json')
                    $jobGone=$false; $listeners=@(Get-NativeDoltListener -Port $ended.port)
                    if ($ended.state -cin @('Failed','Stopped')) {
                        if ($ended.processId -gt 0) {
                            $job=Get-NativeDoltConfirmedJob -Fixture $scope -Run $ended -Phase Terminal
                            $jobGone=$job.JobGone
                            $listeners=@($job.Listeners)
                        } else {
                            Initialize-DoltContainment
                            $probe=[DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $ended.runId))
                            $jobGone=$null -eq $probe
                            if ($probe) { $probe.Dispose() }
                        }
                    }
                    $liveScope=if ($scope -ieq $selectedRoot) { if($afterLive){$afterLive}else{$beforeLive} } else { $siblingBefore }
                    # A registry can retain failed starts alongside the exact active run observed earlier.
                    $alive=@(if ($liveScope -and $liveScope.runRoot -ieq $ended.root) {
                        Get-NativeDoltConfirmedRemaining -Members $liveScope.members
                    })
                    [ordered]@{root=$scope;runId=$ended.runId;state=$ended.state;port=$ended.port;processId=$ended.processId
                        jobGone=$jobGone;listeners=$listeners;remainingMembers=$alive;cleanupCommand=$cleanupCommand}
                }
            } catch { $problems.Add($_.Exception.Message) }
        })
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-confirmed-caller-teardown.json'),([ordered]@{
            callerCleanup=$callerCleanup;runs=$cleanup;problems=$problems.ToArray()} | ConvertTo-Json -Depth 10))
        if ($problems.Count -or @($cleanup | Where-Object { -not $_.jobGone -or $_.listeners.Count -or $_.remainingMembers.Count }).Count) {
            throw 'Exact confirmed-caller fixture cleanup did not settle.'
        }
    }
}