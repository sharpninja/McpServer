# 2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Test-only crash point called from a disposable copy of the supervisor.
# 2026-11-29, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Hold the pinned Dolt child on its isolated configuration input before its listener can open.

function Set-NativeDoltStartupGate {
    <#
    .SYNOPSIS
    Block the pre-report Dolt child on its private global configuration pipe.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([Diagnostics.ProcessStartInfo]$Launch, [string]$Root)

    if ($env:QBA_TEST_DOLT_SUPERVISOR_CUT -cne 'spawn-before-report') { return }
    $doltHome = Join-Path $Root 'native-dolt-home'
    $configDirectory = Join-Path $doltHome '.dolt'
    $configPipe = Join-Path $configDirectory 'config_global.json'
    if (-not $PSCmdlet.ShouldProcess($configPipe, 'create a startup input pipe with no writer')) { return }

    $null = [IO.Directory]::CreateDirectory($configDirectory)
    & mkfifo -m 600 -- $configPipe
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the native Dolt startup input pipe.' }
    $Launch.Environment['DOLT_ROOT_PATH'] = $doltHome
}

function Exit-NativeDoltSupervisorAtCheckpoint {
    <#
    .SYNOPSIS
    Capture the owned live child at the selected boundary, then exit without executing finally.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Checkpoint,[string]$Root,[int]$LocalPort,[int]$ChildProcessId)

    if ($env:QBA_TEST_DOLT_SUPERVISOR_CUT -cne $Checkpoint) { return }
    if (-not $PSCmdlet.ShouldProcess($Root,"exit this test-owned supervisor at $Checkpoint")) { return }
    $startupInputBlocked = $false
    if ($Checkpoint -ceq 'spawn-before-report') {
        # A reader with no writer stays in wait_for_partner until recovery stops the child.
        # Observe that state before exiting the supervisor so scheduling cannot choose the cut.
        $clock = [Diagnostics.Stopwatch]::StartNew()
        do {
            foreach ($thread in Get-ChildItem -LiteralPath "/proc/$ChildProcessId/task" -Directory) {
                try {
                    $waitChannel = [IO.File]::ReadAllText((Join-Path $thread.FullName 'wchan')).Trim()
                } catch [IO.IOException] {
                    continue
                }
                if ($waitChannel -ceq 'wait_for_partner') {
                    $startupInputBlocked = $true
                    break
                }
            }
            if (-not $startupInputBlocked) { Start-Sleep -Milliseconds 20 }
        } until ($startupInputBlocked -or $clock.Elapsed.TotalSeconds -ge 4)
        if (-not $startupInputBlocked) { throw 'Dolt did not block on its private configuration input before reporting.' }
    }
    $stat = Get-DoltLinuxStat -Identifier $ChildProcessId
    if (-not $stat -or $stat.session -ne $PID -or $stat.parent -ne $PID -or $stat.state -in @('Z','X')) {
        throw 'The test-owned Dolt child did not enter the exact supervisor session.'
    }
    $authority = Read-DoltRunState -Path (Join-Path $Root 'worker.json')
    $sockets = @(& ss -H -ltnp "sport = :$LocalPort")
    if ($LASTEXITCODE -ne 0) { throw 'The native cut could not inspect the Dolt listener.' }
    $observation = [ordered]@{name=$Checkpoint;workerId=$PID;workerBirth=$authority.birth;childPid=$ChildProcessId;
        childBirth=$stat.birth;reportedPid=$authority.processId;session=$stat.session;before=@($ChildProcessId);
        listenerBefore=[bool]($sockets -match "pid=$ChildProcessId[,)]");startupInputBlocked=$startupInputBlocked}
    Save-DoltRunState -Path (Join-Path $Root 'native-supervisor-loss.json') -Value $observation
    [Environment]::Exit(73)
}
