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
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DoltTestInstanceProcess.ps1')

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
$job = $child = $null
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
    $observed = [ordered]@{id=$PID; birth=(Get-DoltProcessBirth -Instance $self); owner=$owner; processId=0; processBirth=0}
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
    $launch.WorkingDirectory = Join-Path $root 'data'
    $launch.Environment['DOLT_DISABLE_EVENT_FLUSH'] = '1'
    $arguments = @(Get-DoltServerArgument -Root $root -LocalPort $record.port)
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
    while (-not $child.HasExited -and -not [IO.File]::Exists($stopPath)) {
        if (-not $confirmed) {
            $current = Read-DoltRunState -Path $recordPath
            $confirmed = $current.published -and $current.state -ceq 'Ready'
            if (-not $confirmed -and $pending.Elapsed.TotalSeconds -ge 45) { break }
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
}
