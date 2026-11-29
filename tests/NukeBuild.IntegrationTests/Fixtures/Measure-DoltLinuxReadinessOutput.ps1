# 2026-11-29, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Measure inherited-output expiry in the real Linux supervisor and public target cleanup.
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$RepositoryRoot, [Parameter(Mandatory)][string]$EvidenceRoot)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsLinux) { throw 'Inherited readiness output requires a disposable Linux fixture.' }
if (-not $PSCmdlet.ShouldProcess($EvidenceRoot, 'measure Linux native readiness output and cleanup')) { return }
. (Join-Path $PSScriptRoot 'Measure-DoltTestInstance.ps1') -RepositoryRoot $RepositoryRoot -EvidenceRoot $EvidenceRoot -PrepareOnly

$failingRoot, $siblingRoot = $roots
$workerDirectory = Join-Path $failingRoot 'tools/powershell/federation'
$workerFile = Join-Path $workerDirectory 'Invoke-DoltTestInstanceWorker.ps1'
$baseline = [IO.File]::ReadAllBytes($workerFile)
$workerSource = [IO.File]::ReadAllText($workerFile)
$launchAnchor = '        $client = [Diagnostics.Process]::Start($start)'
$exitAnchor = '        if (-not $client.WaitForExit(5000)) { return ''query-timeout'' }'
foreach ($anchor in $launchAnchor, $exitAnchor) {
    if ([regex]::Matches($workerSource, [regex]::Escape($anchor)).Count -ne 1) {
        throw "Missing unique readiness observation point: $anchor"
    }
}
$launchInjection = @'
        $fixture = Join-Path $PSScriptRoot 'Invoke-DoltReadinessOutputFixture.ps1'
        $spec = @{binary=$start.FileName; root=$Record.root; arguments=@($start.ArgumentList)}
        $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($spec | ConvertTo-Json -Compress)))
        $start.FileName = $Supervisor.MainModule.FileName
        $start.ArgumentList.Clear()
        foreach ($word in @('-NoLogo','-NoProfile','-NonInteractive','-File',$fixture,'-Specification',$encoded)) {
            $start.ArgumentList.Add($word)
        }
'@
$exitObservation = @'
        $holder = Read-DoltRunState -Path (Join-Path $Record.root 'native-readiness-holder.json')
        $helper = Get-DoltLinuxStat -Identifier $holder.holderPid
        $heldOutput = [IO.FileInfo]::new("/proc/$($holder.holderPid)/fd/1").LinkTarget
        if ($client.Id -ne $holder.probePid -or $client.ExitCode -ne 0 -or
                -not $helper -or $helper.state -in @('Z','X') -or $helper.session -ne $PID -or
                $holder.probeOutput -cnotmatch '^pipe:\[[0-9]+\]$' -or $heldOutput -cne $holder.probeOutput -or $stdout.IsCompleted) {
            throw 'The exited probe and live same-session holder did not demonstrate inherited stdout.'
        }
        Save-DoltRunState -Path (Join-Path $Record.root 'native-readiness-exit.json') -Value ([ordered]@{
            probePid=$client.Id; probeExit=$client.ExitCode; holderPid=$holder.holderPid; holderBirth=$helper.birth
            session=$helper.session; probeOutput=$holder.probeOutput; holderOutput=$heldOutput; stdoutCompleted=$stdout.IsCompleted
        })
'@
$workerSource = $workerSource.Replace($launchAnchor, "$launchInjection`n$launchAnchor")
$workerSource = $workerSource.Replace($exitAnchor, "$exitAnchor`n$exitObservation")

$sibling = $null
try {
    $start = Invoke-NativeDoltNuke -Root $siblingRoot -Label 'output-deadline-sibling' -Arguments 'StartDoltTestInstance'
    $siblings = @(Get-NativeDoltRecord -Root $siblingRoot -PinJournalOrigin | Where-Object state -CEQ 'Ready')
    if ($start.exit -ne 0 -or $start.count -ne 1 -or $siblings.Count -ne 1) { throw 'Expected one ready Dolt sibling.' }
    $sibling = $siblings[0]

    $fixture = Join-Path $PSScriptRoot 'Invoke-DoltReadinessOutputFixture.ps1'
    [IO.File]::Copy($fixture, (Join-Path $workerDirectory (Split-Path -Leaf $fixture)))
    [IO.File]::WriteAllText($workerFile, $workerSource)
    [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'instrumented-readiness-worker.ps1'), $workerSource)
    $command = Invoke-NativeDoltNuke -Root $failingRoot -Label 'readiness-probe-inherited-output' -Arguments 'StartDoltTestInstance'
    $runs = @(Get-NativeDoltRecord -Root $failingRoot -PinJournalOrigin | Sort-Object attempt)
    $attempts = @(foreach ($run in $runs) {
        $cut = Read-DoltRunState -Path (Join-Path $run.root 'native-readiness-exit.json')
        $reply = Read-DoltRunState -Path (Join-Path $run.root 'readiness-reply.json')
        $authority = Read-DoltRunState -Path (Join-Path $run.root 'worker.json')
        if ($reply.runId -cne $run.runId -or $reply.workerId -ne $authority.id -or
                $reply.workerBirth -ne $authority.birth -or $cut.session -ne $authority.id) {
            throw 'Readiness reply and observed holder did not match the exact worker authority.'
        }
        [ordered]@{
            cut=$cut; replyStatus=$reply.status; failure=$run.failure; diagnostic=$run.error
            remaining=@(Get-DoltGroupMember -GroupId $cut.session -SessionOnly | ForEach-Object id)
            listeners=@(Get-NativeDoltListener -Port $run.port | Where-Object pid -EQ $run.processId | ForEach-Object pid)
        }
    })
    $observation = Get-NativeDoltFailureObservation -Command $command -Runs $runs -Sibling $sibling
    [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-readiness-output.json'),
        ([ordered]@{observation=$observation; attempts=$attempts} | ConvertTo-Json -Depth 10))
} finally {
    [IO.File]::WriteAllBytes($workerFile, $baseline)
    foreach ($fixtureRoot in $roots) {
        foreach ($run in @(Get-NativeDoltRecord -Root $fixtureRoot -PinJournalOrigin | Where-Object state -CEQ 'Ready')) {
            $stop = Invoke-NativeDoltNuke -Root $fixtureRoot -Label 'output-deadline-final-stop' `
                -Arguments @('StopDoltTestInstance', '--dolt-test-process-id', "$($run.processId)")
            if ($stop.exit -ne 0 -or @(Get-NativeDoltListener -Port $run.port | Where-Object pid -EQ $run.processId).Count) {
                throw "Test-owned Dolt run $($run.runId) did not stop."
            }
        }
    }
}
