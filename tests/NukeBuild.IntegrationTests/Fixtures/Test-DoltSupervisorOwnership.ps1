#Requires -Version 7.4
<#
.SYNOPSIS
Tests the startup ownership gate with scripted observations or the actual controller.
.NOTES
2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234,
ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
Correlate the ownership check with delayed, missing, locked and mismatched records.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [switch]$MockOnly,
    [ValidateSet('AcceptLocked','IgnoreDelay','AcceptMissing','AcceptMismatch')][string]$Corrupt
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($Corrupt -and -not $MockOnly) { throw 'Corruption controls apply only to the scripted provider.' }
$script:corruption = $Corrupt
$script:useFilesystem = -not $MockOnly

if ($MockOnly) {
    function Wait-DoltSupervisorOwnership {
        param($Record, $Worker, $Timeout)
        if (($script:locked -or -not $script:ready) -and $Timeout -ne [TimeSpan]::Zero -and
                $script:corruption -ne 'IgnoreDelay') {
            Start-Sleep -Milliseconds 50
        }
        if ($script:locked -and $script:corruption -ne 'AcceptLocked') {
            throw 'Dolt supervisor did not report unlocked ownership before the deadline.'
        }
        if (-not $script:ready) {
            if ($script:corruption -eq 'AcceptMissing') { return @{} }
            throw 'Dolt supervisor did not report unlocked ownership before the deadline.'
        }
        if (-not (Test-DoltWorker -Record $Record -Authority $script:journal -Worker $Worker) -and
                $script:corruption -ne 'AcceptMismatch') {
            throw 'Dolt supervisor ownership could not be verified.'
        }
        $script:journal
    }
} else {
    $scriptRoot = Join-Path $RepositoryRoot 'tools/powershell/federation'
    . (Join-Path $scriptRoot 'DoltTestInstanceProcess.ps1')
    $path = Join-Path $scriptRoot 'Invoke-DoltTestInstance.ps1'
    $tokens = $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors.Count) { throw 'The Dolt controller could not be parsed.' }
    $definition = $ast.Find({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -ceq 'Wait-DoltSupervisorOwnership'
    }, $false)
    if (-not $definition) { throw 'The Dolt controller does not define its ownership gate.' }
    . ([scriptblock]::Create($definition.Extent.Text))
}

function Test-DoltWorker {
    param($Record, $Authority, $Worker)
    $script:checks++
    $Record.root -ceq $script:record.root -and $Authority.id -eq $Worker.Id -and
        $Authority.owner -ceq $Record.owner -and $Authority.birth -eq $script:expectedBirth
}

function Start-Sleep {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidOverwritingBuiltInCmdlets', '', Justification='Test-local polling drives record publication or lock release.')]
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '', Justification='The test-local function only updates fixture state.')]
    param([int]$Milliseconds)
    if ($Milliseconds -le 0) { throw 'Invalid ownership polling interval.' }
    $script:polls++
    if ($script:held) {
        $script:held.Dispose()
        $script:held = $null
    }
    if (-not $script:ready -and $script:useFilesystem) {
        Save-DoltRunState -Path $script:journalPath -Value $script:journal
    }
    $script:ready = $true
    $script:locked = $false
}

$root = Join-Path $RepositoryRoot "TestResults/dolt-ownership-gate-$([guid]::NewGuid().ToString('N'))"
$script:expectedBirth = 12345
$worker = [Diagnostics.Process]::GetCurrentProcess()
try {
    $pending = 'Dolt supervisor did not report unlocked ownership before the deadline.'
    $wait = [TimeSpan]::FromSeconds(2)
    $deadline = [TimeSpan]::Zero
    $cases = @(
        @{name='Delayed exact record';state='absent';timeout=$wait;pidOffset=0;polls=1;checks=1}
        @{name='Exact record at the deadline';state='present';timeout=$deadline;pidOffset=0;polls=0;checks=1}
        @{name='Missing at the deadline';state='absent';timeout=$deadline;pidOffset=0;polls=0;checks=0;error=$pending}
        @{name='Mismatched live PID';state='present';timeout=$wait;pidOffset=1;polls=0;checks=1
            error='Dolt supervisor ownership could not be verified.'}
        @{name='Concurrent read-only observer';state='reader';timeout=$deadline;pidOffset=0;polls=0;checks=1}
        @{name='Locked record released';state='locked';timeout=$wait;pidOffset=0;polls=1;checks=1}
        @{name='Locked at the deadline';state='locked';timeout=$deadline;pidOffset=0;polls=0;checks=0;error=$pending}
    )
    for ($index = 0; $index -lt $cases.Count; $index++) {
        $case = $cases[$index]
        $caseRoot = Join-Path $root "$index"
        $script:record = @{root=$caseRoot;owner='fixture-owner'}
        $script:journalPath = Join-Path $caseRoot 'worker.json'
        $script:ready = $case.state -ne 'absent'
        $script:locked = $case.state -eq 'locked'
        $script:checks = $script:polls = 0
        $script:journal = @{id=($worker.Id + $case.pidOffset);owner=$script:record.owner;birth=$script:expectedBirth}
        $script:held = $actual = $failure = $null
        try {
            if ($script:useFilesystem) {
                [void][IO.Directory]::CreateDirectory($caseRoot)
                if ($script:ready) { Save-DoltRunState -Path $script:journalPath -Value $script:journal }
                if ($script:locked) {
                    $script:held = [IO.File]::Open($script:journalPath,'Open','ReadWrite','None')
                } elseif ($case.state -eq 'reader') {
                    $script:held = [IO.File]::Open($script:journalPath,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
                }
            }
            try {
                $actual = Wait-DoltSupervisorOwnership -Record $script:record -Worker $worker -Timeout $case.timeout
            } catch { $failure = $_.Exception.Message }
        } finally { if ($script:held) { $script:held.Dispose() } }

        if ($failure -cne $case['error'] -or
            ($case.ContainsKey('error') -and $null -ne $actual) -or
            (-not $case.ContainsKey('error') -and (
                -not $actual -or $actual.id -ne $worker.Id -or $actual.birth -ne $script:expectedBirth -or
                $actual.owner -cne $script:record.owner
            )) -or $script:polls -ne $case.polls -or $script:checks -ne $case.checks) {
            throw "Ownership case failed: $($case.name). Observed failure: $failure."
        }
        "$($case.name) passed"
    }
} finally { $worker.Dispose() }