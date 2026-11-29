# 2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
# Interpose on the public caller's output to make both loss windows deterministic.

function Invoke-NativeDoltPublicHandoffCase {
    <#
    .SYNOPSIS
    Exit the disposable caller at the designated stream write and recover its exact journal.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Root,[string]$Case)

    if (-not $PSCmdlet.ShouldProcess($Root,"measure public Start handoff at $Case")) { return }
    $shim = Join-Path $PSScriptRoot 'DoltPublicStartFixtureEntry.cs.txt'
    $shimTarget = Join-Path $Root 'build/DoltPublicStartFixtureEntry.cs'
    if ((Test-Path -LiteralPath $shimTarget) -or @(Get-NativeDoltRecord -Root $Root).Count) {
        throw 'The caller-loss fixture scope must be new and empty.'
    }
    [IO.File]::Copy($shim,$shimTarget)
    $previousEntry = [Environment]::GetEnvironmentVariable('StartupObject')
    try {
        [Environment]::SetEnvironmentVariable('StartupObject','DoltPublicStartFixtureEntry')
        $start = Invoke-NativeDoltNuke -Root $Root -Label "$Case-sibling-start" -Arguments 'StartDoltTestInstance'
        $siblings = @(Get-NativeDoltRecord -Root $Root -PinJournalOrigin | Where-Object state -CEQ 'Ready')
        if ($start.exit -ne 0 -or $start.count -ne 1 -or $siblings.Count -ne 1) { throw 'No unique public sibling.' }
        $sibling = $siblings[0]
        $siblingLive = Get-NativeDoltRecoveryLive -Run $sibling
        if (-not $siblingLive) { throw 'Sibling is not independently observable.' }

        $parameters = @{Root=$Root;Label="$Case-cut";Script=(Join-Path $Root 'build.ps1');Arguments='StartDoltTestInstance';
            EnvironmentOverrides=@{QBA_TEST_DOLT_HANDOFF_CUT=$Case}}
        $cut = Receive-NativeDoltCommand -Invocation (Start-NativeDoltCommand @parameters)
        if ($cut.exit -ne 73 -or $cut.count -ne 0) { throw 'The actual public caller did not exit at the selected output boundary.' }

        $stderr = [IO.File]::ReadAllText((Join-Path $EvidenceRoot "$Case-cut.stderr.log"))
        $published = [regex]::Matches($stderr,'(?m)^DOLT_TEST_INVOCATION=([0-9a-f]{32})\r?$')
        if ($published.Count -ne 1) { throw 'The interrupted public caller did not expose one invocation.' }
        $invocation = $published[0].Groups[1].Value
        $matching = @(Get-NativeDoltRecord -Root $Root -PinJournalOrigin | Where-Object {
            $_.invocation -ceq $invocation -and $_.state -ceq 'Ready' -and $_.published
        })
        if ($matching.Count -ne 1) { throw 'The public invocation did not resolve one confirmed journal.' }
        $owned = $matching[0]
        $child = Get-NativeDoltRecoveryLive -Run $owned
        $authority = Read-DoltRunState -Path (Join-Path $owned.root 'worker.json')
        if (-not $child -or $child.pid -ne $authority.processId -or $child.birth -ne $authority.processBirth) {
            throw 'The recovered instance does not match the independently observed supervisor child.'
        }
        if (Get-Process -Id $owned.callerId -ErrorAction Ignore) {
            throw 'The exact Nuke caller was not observed exited.'
        }
        [IO.File]::Copy((Join-Path $owned.root 'ownership.json'),(Join-Path $EvidenceRoot "$Case-confirmed-ownership.json"))
        [IO.File]::Copy((Join-Path $owned.root 'worker.json'),(Join-Path $EvidenceRoot "$Case-confirmed-worker.json"))
        $select = @('--dolt-test-process-id',"$($owned.processId)")
        $stop = Invoke-NativeDoltStopScopeCase -Root $Root -Case "$Case-recovered" -Selector $select -Runs @($sibling,$owned) -Sibling $sibling
        [ordered]@{name=$Case;caller=$cut;sibling=$siblingLive;
            evidence=[ordered]@{exposedInvocation=$invocation;recoveredInvocation=$owned.invocation;
                matchingPublishedRuns=$matching.Count;deliveredSelectors=$cut.count;
                confirmed=[ordered]@{runId=$owned.runId;pid=$authority.processId;birth=$authority.processBirth;port=$owned.port};
                recovered=$child;readPrivateResult=$false;stop=$stop.evidence}}
    } finally {
        try {
            foreach ($record in @(Get-NativeDoltRecord -Root $Root -PinJournalOrigin | Where-Object state -CEQ 'Ready')) {
                $arguments = @('StopDoltTestInstance','--dolt-test-process-id',"$($record.processId)")
                $stop = Invoke-NativeDoltNuke -Root $Root -Label "$Case-final-$($record.runId)" -Arguments $arguments
                if ($stop.exit -ne 0 -or (Get-NativeDoltRecoveryLive -Run $record)) {
                    throw "Could not release test-owned run $($record.runId)."
                }
            }
        } finally { [Environment]::SetEnvironmentVariable('StartupObject',$previousEntry) }
    }
}

function Invoke-NativeDoltPublicHandoffLoss {
    <#
    .SYNOPSIS
    Retain both deterministic public caller interruption cases and their exact recovery receipts.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string[]]$Roots)

    if (-not $PSCmdlet.ShouldProcess($EvidenceRoot,'measure two public Start handoff interruptions')) { return }
    $afterConfirm = Invoke-NativeDoltPublicHandoffCase -Root $Roots[0] -Case 'after-confirm-before-delete'
    $afterDelete = Invoke-NativeDoltPublicHandoffCase -Root $Roots[1] -Case 'after-delete-before-flush'
    $observation = [ordered]@{cases=@($afterConfirm,$afterDelete)}
    [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-public-handoff-loss.json'),($observation | ConvertTo-Json -Depth 12))
}
