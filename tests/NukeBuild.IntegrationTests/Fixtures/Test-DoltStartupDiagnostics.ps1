#Requires -Version 7.4
<#
.SYNOPSIS
Verifies the exact startup check and checkpoint retained in failure diagnostics.
.NOTES
2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
Exercise independent scripted and real diagnostic paths with the same cases.
2026-12-05, same criterion. Prove bounded re-observation of Linux listeners with an unattributed owner.
2026-12-07, same criterion. Prove observation of a delayed child PID and bound a missing launch receipt.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [switch]$MockOnly,
    [switch]$CollapseDiagnostic,
    [switch]$SkipListenerWait,
    [switch]$MisclassifyUnattributedListener,
    [switch]$ShortChildLaunchWait
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (($CollapseDiagnostic -or $SkipListenerWait -or $MisclassifyUnattributedListener -or $ShortChildLaunchWait) -and -not $MockOnly) {
    throw 'The negative control requires the mock provider.'
}

if ($MockOnly) {
    function Wait-DoltChildLaunch {
        param([string]$Root, $Worker, [TimeSpan]$Timeout)

        $budget = if ($PSBoundParameters.ContainsKey('Timeout')) { $Timeout }
            elseif ($ShortChildLaunchWait -or -not $IsWindows) { [TimeSpan]::FromSeconds(8) }
            else { [TimeSpan]::FromSeconds(15) }
        $mockDeadline = $script:launchClock.Elapsed + $budget
        do {
            $sample = Get-DoltWorkerRecord -Root $Root
            if ($sample.processId -gt 0) { return $sample }
            if ($Worker.HasExited) { throw 'Dolt child exited during launch.' }
            if ($script:launchClock.Elapsed -ge $mockDeadline) { break }
            Start-Sleep -Milliseconds 50
        } while ($script:launchClock.Elapsed -lt $mockDeadline)
        throw 'Dolt child did not report its launch.'
    }

    function Wait-DoltStartupListener {
        param($Record, $Instance, [TimeSpan]$Timeout)

        if ($Instance.HasExited) { throw 'Dolt child exited before its listener became ready.' }
        if (Test-DoltListener -LocalPort $Record.port -Identifier $Instance.Id -AllowUnattributed) { return }
        if ($SkipListenerWait -or $Timeout -eq [TimeSpan]::Zero) {
            throw "Dolt did not open owned loopback listener 127.0.0.1:$($Record.port) for PID $($Instance.Id) before the startup deadline."
        }
        if (-not (Test-DoltListener -LocalPort $Record.port -Identifier $Instance.Id -AllowUnattributed)) {
            throw 'The scripted delayed listener never became ready.'
        }
    }

    function Assert-DoltStartupOwnership {
        param($Record, $Instance, $Authority, $Worker, $Checkpoint)

        $supervisorParameters = @{ Record=$Record; Authority=$Authority; Worker=$Worker }
        foreach ($check in @(
            @{name='listener';subject="127.0.0.1:$($Record.port) and PID $($Instance.Id)"
                probe={ Test-DoltListener -LocalPort $Record.port -Identifier $Instance.Id };miss='No listener was found.'}
            @{name='child identity';subject="PID $($Instance.Id)"
                probe={ Test-DoltProcess -Record $Record -Instance $Instance };miss='The child did not match the run record.'}
            @{name='supervisor identity';subject="PID $($Worker.Id)"
                probe={ Test-DoltWorker @supervisorParameters }
                miss='The supervisor did not match the ownership record.'}
        )) {
            $detail = $null
            try { if (-not (& $check.probe)) { $detail = $check.miss } }
            catch { $detail = $_.Exception.Message }
            if ($detail) {
                if ($CollapseDiagnostic) { throw 'Ownership verification failed.' }
                throw "Dolt $($check.name) check failed $Checkpoint for $($check.subject). $detail"
            }
        }
    }

    function Get-DoltListener {
        param([int]$LocalPort)
        if (-not $IsWindows) { throw 'The mock only models the Windows listener provider.' }
        $probeErrors = @()
        $rows = @(Get-NetTCPConnection -LocalPort $LocalPort -State Listen -ErrorAction SilentlyContinue -ErrorVariable probeErrors)
        foreach ($problem in $probeErrors) {
            if ($problem.FullyQualifiedErrorId -cne 'CmdletizationQuery_NotFound,Get-NetTCPConnection') {
                throw "Windows could not inspect listeners on port $LocalPort. $($problem.Exception.Message)"
            }
        }
        foreach ($row in $rows) { @{ address=$row.LocalAddress; processId=$row.OwningProcess } }
    }
} else {
    $controller = Join-Path $RepositoryRoot 'tools/powershell/federation/Invoke-DoltTestInstance.ps1'
    $tokens = $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($controller, [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors.Count) { throw 'The Dolt controller could not be parsed.' }
    foreach ($name in @('Assert-DoltStartupOwnership', 'Get-DoltListener', 'Wait-DoltStartupListener', 'Wait-DoltChildLaunch')) {
        $definition = $ast.Find({
            param($node)
            $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq $name
        }, $false)
        if (-not $definition) { throw "Missing Dolt controller function $name." }
        . ([scriptblock]::Create($definition.Extent.Text))
    }
}

function Test-DoltListener {
    param([int]$LocalPort, [int]$Identifier, [switch]$AllowUnattributed)
    if ($AllowUnattributed -and $script:outcome -cnotin @('delayed-listener','missing-listener','foreign-listener')) {
        throw 'Only the listener wait cases allow unattributed samples.'
    }
    if ($LocalPort -ne $script:run.port -or $Identifier -ne $script:process.Id) {
        throw 'The listener check received the wrong endpoint or PID.'
    }
    $script:checks.Add('listener')
    if ($script:outcome -eq 'query-error') { throw 'Socket inspection failed.' }
    if ($script:outcome -eq 'delayed-listener') { return $script:checks.Count -ge 2 }
    if ($script:outcome -eq 'foreign-listener') { throw 'The observed listener belongs to a different process.' }
    return $script:outcome -ne 'missing-listener'
}

function Get-DoltWorkerRecord {
    param([string]$Root)
    if ($Root -cne $RepositoryRoot) { throw 'The child launch poll used a different receipt root.' }
    $script:checks.Add('child-receipt')
    if ($script:outcome -ceq 'delayed-child' -and $script:launchClock.Elapsed -ge $script:childReceiptDelay) {
        return $script:launchedChild
    }
    return @{processId=0; processBirth=0}
}

function Test-DoltProcess {
    param($Record, $Instance)
    if ($Record -ne $script:run -or $Instance -ne $script:process) { throw 'Wrong child identity input.' }
    $script:checks.Add('child')
    return $script:outcome -ne 'child-mismatch'
}

function Test-DoltWorker {
    param($Record, $Authority, $Worker)
    if ($Record -ne $script:run -or $Authority -ne $script:journal -or $Worker -ne $script:process) {
        throw 'Wrong supervisor identity input.'
    }
    $script:checks.Add('supervisor')
    return $script:outcome -ne 'supervisor-mismatch'
}

function Get-NetTCPConnection {
    [Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidOverwritingBuiltInCmdlets', '', Justification='Test-local Windows listener provider with deterministic results.')]
    [CmdletBinding()]
    param([int]$LocalPort, [string]$State)

    if ($LocalPort -ne $script:run.port -or $State -cne 'Listen') { throw 'Wrong Windows listener query.' }
    switch ($script:outcome) {
        'empty' { Write-Error -Message 'No matching objects.' -ErrorId 'CmdletizationQuery_NotFound' -Category ObjectNotFound }
        'provider-error' { Write-Error -Message 'CIM provider failed.' -ErrorId 'ProviderFailed' -Category ResourceUnavailable }
        'listener-found' { [pscustomobject]@{ LocalAddress='127.0.0.1'; OwningProcess=$script:process.Id } }
        default { throw 'Unexpected fixture input.' }
    }
}

$script:run = @{port=52761}
$script:process = [Diagnostics.Process]::GetCurrentProcess()
$script:journal = @{id=$script:process.Id}
$script:checks = [Collections.Generic.List[string]]::new()
try {
    $id = $script:process.Id
    $cases = @(
        @{name='missing-listener'; stage='before SQL readiness'; checks='listener'
            error="Dolt listener check failed before SQL readiness for 127.0.0.1:52761 and PID $id. No listener was found."}
        @{name='query-error'; stage='after SQL readiness'; checks='listener'
            error="Dolt listener check failed after SQL readiness for 127.0.0.1:52761 and PID $id. Socket inspection failed."}
        @{name='child-mismatch'; stage='before SQL readiness'; checks='listener,child'
            error="Dolt child identity check failed before SQL readiness for PID $id. The child did not match the run record."}
        @{name='supervisor-mismatch'; stage='after SQL readiness'; checks='listener,child,supervisor'
            error="Dolt supervisor identity check failed after SQL readiness for PID $id. The supervisor did not match the ownership record."}
        @{name='all-match'; stage='after SQL readiness'; checks='listener,child,supervisor'}
    )
    foreach ($case in $cases) {
        $script:outcome = $case.name
        $script:checks.Clear()
        $failure = $null
        try {
            Assert-DoltStartupOwnership -Record $script:run -Instance $script:process -Authority $script:journal `
                -Worker $script:process -Checkpoint $case.stage
        } catch { $failure = $_.Exception.Message }
        if ($failure -cne $case['error'] -or ($script:checks -join ',') -cne $case.checks) {
            # 2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
            # Keep the complete diagnostic on one stderr line for the calling test.
            [Console]::Error.WriteLine("Diagnostic assertion failed for $($case.name). Observed $failure.")
            exit 1
        }
        "$($case.name) passed"
    }

    $listenerCases = @(
        @{name='delayed-listener'; wait=[TimeSpan]::FromSeconds(2); count=2}
        @{name='missing-listener'; wait=[TimeSpan]::Zero; count=1
            error="Dolt did not open owned loopback listener 127.0.0.1:52761 for PID $id before the startup deadline."}
        @{name='foreign-listener'; wait=[TimeSpan]::FromSeconds(2); count=1
            error='The observed listener belongs to a different process.'}
    )
    foreach ($case in $listenerCases) {
        $script:outcome = $case.name
        $script:checks.Clear()
        $failure = $null
        try { Wait-DoltStartupListener -Record $script:run -Instance $script:process -Timeout $case.wait }
        catch { $failure = $_.Exception.Message }
        if ($failure -cne $case['error'] -or $script:checks.Count -ne $case.count) {
            [Console]::Error.WriteLine("Listener wait assertion failed for $($case.name). Observed $failure.")
            exit 1
        }
        "listener wait $($case.name) passed"
    }

    $script:childReceiptDelay = if ($IsWindows) { [TimeSpan]::FromSeconds(9) } else { [TimeSpan]::FromMilliseconds(150) }
    $script:launchedChild = @{processId=42631; processBirth=9876543}
    foreach ($case in @('delayed-child', 'missing-child')) {
        $script:outcome = $case
        $script:checks.Clear()
        $arguments = @{Root=$RepositoryRoot; Worker=$script:process}
        if ($case -ceq 'missing-child') { $arguments.Timeout = [TimeSpan]::Zero }
        $script:launchClock = [Diagnostics.Stopwatch]::StartNew()
        $observed = $failure = $null
        try { $observed = Wait-DoltChildLaunch @arguments }
        catch { $failure = $_.Exception.Message }

        $correct = if ($case -ceq 'delayed-child') {
            -not $failure -and $observed -and $observed.processId -eq $script:launchedChild.processId -and
                $observed.processBirth -eq $script:launchedChild.processBirth -and $script:checks.Count -gt 1
        } else {
            $failure -ceq 'Dolt child did not report its launch.' -and $null -eq $observed -and $script:checks.Count -eq 1
        }
        if (-not $correct) {
            [Console]::Error.WriteLine("Child launch assertion failed for $case. Observed $failure.")
            exit 1
        }
        "child launch $case passed"
    }

    if ($IsWindows) {
        $script:outcome = 'empty'
        if (@(Get-DoltListener -LocalPort $script:run.port).Count) { throw 'The no-match query returned a listener.' }
        'empty socket query passed'
        $script:outcome = 'listener-found'
        $listeners = @(Get-DoltListener -LocalPort $script:run.port)
        if ($listeners.Count -ne 1 -or $listeners[0].address -cne '127.0.0.1' -or $listeners[0].processId -ne $id) {
            throw 'The Windows listener result lost its address or owner.'
        }
        'socket found query passed'
        $script:outcome = 'provider-error'
        $failure = $null
        try { Get-DoltListener -LocalPort $script:run.port } catch { $failure = $_.Exception.Message }
        if ($failure -cne 'Windows could not inspect listeners on port 52761. CIM provider failed.') {
            throw "The provider failure was mistaken for an empty result. Observed $failure."
        }
        'socket provider rejection passed'
    }
    if ($IsLinux) {
        & {
            if ($MockOnly) {
                function Test-DoltListener {
                    param([int]$LocalPort, [int]$Identifier, [switch]$AllowUnattributed)
                    $rows = @(Get-DoltListener -LocalPort $LocalPort)
                    if ($rows.Count -eq 0) { return $false }
                    $listener = $rows[0]
                    if ($rows.Count -eq 1 -and $listener.address -ceq '127.0.0.1') {
                        if ($listener.processId -eq $Identifier) { return $true }
                        if ($listener.processId -eq 0 -and $AllowUnattributed -and -not $MisclassifyUnattributedListener) { return $false }
                    }
                    throw "Port $LocalPort is not exclusively owned by the expected Dolt loopback process."
                }
            } else {
                $definition = $ast.Find({
                    param($node)
                    $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq 'Test-DoltListener'
                }, $false)
                if (-not $definition) { throw 'Missing controller listener check.' }
                . ([scriptblock]::Create($definition.Extent.Text))
            }

            function Get-DoltListener {
                param([int]$LocalPort)
                if ($LocalPort -ne $script:run.port) { throw 'The Linux listener query used the wrong port.' }
                $script:checks.Add('socket')
                if ($script:listenerSamples.Count -eq 0) { throw 'Unexpected extra Linux listener observation.' }
                return $script:listenerSamples.Dequeue().rows
            }

            $pending = @{address='127.0.0.1';processId=0}
            $owned = @{address='127.0.0.1';processId=$id}
            $foreign = @{address='127.0.0.1';processId=$id + 1}
            $public = @{address='0.0.0.0';processId=0}
            $incorrectOwner = 'Port 52761 is not exclusively owned by the expected Dolt loopback process.'
            $cases = @(
                @{name='unattributed then owned'; timeout=[TimeSpan]::FromSeconds(2); samples=@(@{rows=@($pending)},@{rows=@($owned)})}
                @{name='persistent unattributed'; timeout=[TimeSpan]::Zero; samples=@(@{rows=@($pending)})
                    error="Dolt did not open owned loopback listener 127.0.0.1:52761 for PID $id before the startup deadline."}
                @{name='confirmed foreign'; timeout=[TimeSpan]::FromSeconds(2); samples=@(@{rows=@($foreign)}); error=$incorrectOwner}
                @{name='non-loopback unattributed'; timeout=[TimeSpan]::FromSeconds(2); samples=@(@{rows=@($public)}); error=$incorrectOwner}
                @{name='multiple listeners'; timeout=[TimeSpan]::FromSeconds(2); samples=@(@{rows=@($pending,$owned)}); error=$incorrectOwner}
                @{name='strict check still rejects unattributed'; timeout=$null; samples=@(@{rows=@($pending)}); error=$incorrectOwner}
            )
            foreach ($case in $cases) {
                $script:checks.Clear()
                $script:listenerSamples = [Collections.Generic.Queue[object]]::new()
                foreach ($sample in $case.samples) { $script:listenerSamples.Enqueue($sample) }
                $failure = $null
                try {
                    if ($null -eq $case.timeout) {
                        $null = Test-DoltListener -LocalPort $script:run.port -Identifier $id
                    } else {
                        Wait-DoltStartupListener -Record $script:run -Instance $script:process -Timeout $case.timeout
                    }
                } catch { $failure = $_.Exception.Message }
                if ($failure -cne $case['error'] -or $script:checks.Count -ne $case.samples.Count) {
                    throw "Linux listener assertion failed for $($case.name). Observed $failure."
                }
                "Linux listener $($case.name) passed"
            }
        }
    }
} finally { $script:process.Dispose() }
