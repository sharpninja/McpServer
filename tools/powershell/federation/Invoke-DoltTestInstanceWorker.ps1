#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [Parameter(Mandatory)][string]$RunRoot
)

<#
.SYNOPSIS
Owns one disposable Dolt fixture from launch through cleanup.
.DESCRIPTION
2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234. Establishes process containment
before the pinned child starts. The caller uses a staged receipt; an unconfirmed
or cancelled start expires independently of the calling Nuke or PowerShell.
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and
ac-DoltTestInstanceStartupCleansUp. Verify membership of the pinned Windows child
in this run's job before reporting its PID. Clean up the unpublished child if assignment fails.
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
Runs the fixed SQL readiness query inside the already owned authority and replies once per run.
On Windows record the PID only after atomic job assignment and native verification before resume.
2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-StopOwnedDoltTestInstance.
For B6, hold the original Windows physical data directory and cooperative lease across the new server epoch.
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DoltTestInstanceProcess.ps1')
. (Join-Path $PSScriptRoot 'DoltTestInstanceStore.ps1')

function Invoke-DoltOwnedReadiness {
    param([System.Collections.IDictionary]$Record,[Microsoft.Win32.SafeHandles.SafeFileHandle]$Job,
        [Diagnostics.Process]$Supervisor,[Diagnostics.Process]$Server,[System.Collections.IDictionary]$Reply)

    if ($IsWindows) {
        if (-not [DoltTestNativeContainment]::Contains($Job,$Supervisor.SafeHandle) -or
                -not [DoltTestNativeContainment]::Contains($Job,$Server.SafeHandle)) {
            throw 'The exact worker and Dolt server must remain in the selected job before SQL readiness starts.'
        }
        $eventFlush = [Environment]::GetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH')
        try {
            [Environment]::SetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH','1')
            $client = [DoltTestNativeContainment]::StartWindowsReadinessProbe($Job,$Record.binary,$Record.root,$Record.port)
            $Reply['windowsJobProbeId'] = [long]$client.ProcessId
        } finally { [Environment]::SetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH',$eventFlush) }
    } else {
        $start = [Diagnostics.ProcessStartInfo]::new($Record.binary)
        $start.WorkingDirectory = $Record.root
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.Environment['DOLT_DISABLE_EVENT_FLUSH'] = '1'
        foreach ($argument in @('--host','127.0.0.1','--port',"$($Record.port)",'--no-tls','sql','-q','SELECT 1 AS ready','-r','csv')) {
            [void]$start.ArgumentList.Add($argument)
        }
        # This worker already owns the run's distinct Linux session and adopts orphaned descendants.
        $client = [Diagnostics.Process]::Start($start)
        if (-not $client) { throw 'The Dolt supervisor could not launch its pinned SQL probe.' }
    }
    try {
        $stdout = $client.StandardOutput.ReadToEndAsync()
        $stderr = $client.StandardError.ReadToEndAsync()
        if (-not $client.WaitForExit(5000)) { return 'query-timeout' }
        if (-not [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($stdout,$stderr),2000)) { return 'output-deadline' }
        if ($client.ExitCode -ne 0) { throw "Dolt SQL readiness exited $($client.ExitCode): $($stderr.GetAwaiter().GetResult())" }
        if ($stdout.GetAwaiter().GetResult().Trim() -cnotmatch '^ready\r?\n1$') { throw 'Dolt SQL readiness returned an unexpected result.' }
        return 'ready'
    } finally { $client.Dispose() }
}

$root = (Resolve-Path -LiteralPath $RunRoot).ProviderPath
$registry = Join-Path (Resolve-Path -LiteralPath $RepositoryRoot).ProviderPath 'TestResults/dolt-test-instances'
$runId = Split-Path -Leaf $root
if ($root -cne (Join-Path $registry $runId) -or $runId -cnotmatch '^[0-9a-f]{32}$' -or
        ((Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Invalid disposable Dolt supervisor root.'
}
if (-not $PSCmdlet.ShouldProcess($root,'supervise the owned Dolt process')) { return }

$recordPath = Join-Path $root 'ownership.json'
$readyPath = Join-Path $root 'worker.json'
$launchPath = Join-Path $root 'launch.request'
$readinessPath = Join-Path $root 'readiness.request'
$readinessReplyPath = Join-Path $root 'readiness-reply.json'
$stopPath = Join-Path $root 'stop.request'
$owner = Get-DoltProcessOwner -Identifier $PID
$record = Read-DoltRunState -Path $recordPath
if ($record.state -cne 'Starting' -or $record.runId -cne $runId -or $record.root -cne $root -or
        [string]::IsNullOrEmpty($owner) -or $record.owner -cne $owner) {
    throw 'The Dolt supervisor does not own this startup record.'
}
$runtime = (Join-Path $registry 'runtime') + [IO.Path]::DirectorySeparatorChar
if (-not $record.binary.StartsWith($runtime,[StringComparison]::Ordinal) -or
        (Get-FileHash -LiteralPath $record.binary -Algorithm SHA256).Hash -cne $record.binarySha256) {
    throw 'The Dolt supervisor executable does not match the pinned startup record.'
}

Initialize-DoltContainment
$job = $child = $storeDirectory = $storeLease = $null
$contained = $false
$self = [Diagnostics.Process]::GetCurrentProcess()
try {
    if ($IsWindows) {
        $job = [DoltTestNativeContainment]::EnrollSupervisor((Get-DoltJobName -RunId $runId))
    } else {
        $stat = Get-DoltLinuxStat -Identifier $PID
        if (-not $stat -or $stat.group -ne $PID -or $stat.session -ne $PID) {
            throw 'Dolt supervisor must own a distinct Linux process session.'
        }
        [DoltTestNativeContainment]::AdoptLinuxDescendants()
    }
    $contained = $true
    if ($record.Contains('storeRoot')) {
        $storeDirectory = Open-DoltStoreDirectory -Record $record -Registry $registry
        $storeLease = Open-DoltStoreLease -Record $record -Registry $registry
    }
    $observed = [ordered]@{id=$PID; birth=(Get-DoltProcessBirth -Instance $self); owner=$owner; processId=0; processBirth=0}
    if ($storeLease) { $observed.storeIdentity = $record.storeIdentity }
    Save-DoltRunState -Path $readyPath -Value $observed
    $pending = [Diagnostics.Stopwatch]::StartNew()
    while (-not [IO.File]::Exists($launchPath)) {
        if ([IO.File]::Exists($stopPath) -or $pending.Elapsed.TotalSeconds -ge 20) { return }
        Start-Sleep -Milliseconds 50
    }
    if ([IO.File]::Exists($stopPath)) { return }

    $launch = [Diagnostics.ProcessStartInfo]::new($record.binary)
    $launch.UseShellExecute = $false
    $launch.CreateNoWindow = $true
    $storeRoot = if ($storeDirectory) { $record.storeRoot } else { Join-Path $root 'data' }
    $launch.WorkingDirectory = $storeRoot
    $launch.Environment['DOLT_DISABLE_EVENT_FLUSH'] = '1'
    $arguments = @(Get-DoltServerArgument -Root $root -LocalPort $record.port -StoreRoot $storeRoot)
    if ($IsWindows) {
        $launch.Arguments = ($arguments | ForEach-Object { if ($_ -match '[/\\]') { '"' + $_ + '"' } else { $_ } }) -join ' '
    } else {
        foreach ($argument in $arguments) { [void]$launch.ArgumentList.Add($argument) }
    }
    $child = [Diagnostics.Process]::Start($launch)
    if (-not $child) { throw 'The supervisor could not launch the pinned Dolt child.' }
    if ($IsWindows) {
        try { [DoltTestNativeContainment]::EnsureChildMembership($job,$child.SafeHandle) }
        catch {
            if (-not $child.HasExited) {
                $child.Kill($true)
                if (-not $child.WaitForExit(5000)) {
                    throw [InvalidOperationException]::new('Unable to clean up the unpublished Dolt child after job enrollment failed.', $_.Exception)
                }
            }
            throw
        }
    }
    $observed.processId = $child.Id
    $observed.processBirth = Get-DoltProcessBirth -Instance $child
    Save-DoltRunState -Path $readyPath -Value $observed

    $confirmed = $false
    $readinessReplied = $false
    while (-not $child.HasExited -and -not [IO.File]::Exists($stopPath)) {
        if (-not $confirmed) {
            $current = Read-DoltRunState -Path $recordPath
            $confirmed = $current.published -and $current.state -ceq 'Ready'
            if (-not $confirmed -and $pending.Elapsed.TotalSeconds -ge 45) { break }
            if (-not $confirmed -and -not $readinessReplied -and [IO.File]::Exists($readinessPath)) {
                $reply = [ordered]@{runId=$runId; workerId=$PID; workerBirth=$observed.birth; status='failed'; detail=''}
                try { $reply.status = Invoke-DoltOwnedReadiness -Record $record -Job $job -Supervisor $self -Server $child -Reply $reply }
                catch { $reply.detail = $_.Exception.Message }
                Save-DoltRunState -Path $readinessReplyPath -Value $reply
                $readinessReplied = $true
            }
        }
        Start-Sleep -Milliseconds 100
    }
    if ($child.HasExited) {
        [IO.File]::WriteAllText((Join-Path $root 'worker-exit.txt'), "Dolt child exited with code $($child.ExitCode).")
    }
} catch {
    [IO.File]::WriteAllText((Join-Path $root 'worker-error.txt'), $_.Exception.Message)
    throw
} finally {
    if ($contained -and $IsLinux) { Stop-DoltLinuxGroup -GroupId $PID -Owner $owner }
    if ($child) { $child.Dispose() }
    $self.Dispose()
    if ($job) { $job.Dispose() }
    if ($storeLease) { $storeLease.Dispose() }
    if ($storeDirectory) { $storeDirectory.Dispose() }
}
