<#
.SYNOPSIS
Measures the isolated Task 008 FED-ATLAS-H/A/B Nuke fixture.
.DESCRIPTION
2026-12-04: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
TR-MCP-FEDERATION-013, TEST-MCP-234. Observe three concurrently live peers and
protect a separate SQLite project through provisioning and teardown.
 2026-12-20: TASK-FEDPH8-001, FR-MCP-186 ac-RealHostAcceptanceMatrix,
 TR-MCP-FEDERATION-013, TEST-MCP-234. Hold the owned native peers for the
 Phase 8 integration workload until its private input pipe releases them.
 2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
 Use the executable cache already seeded by the parent for Linux disposable work.
#>
function Invoke-NativeDoltThreePeerObservation {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Root,[string]$WitnessRoot,[switch]$Workload)

    if (!$PSCmdlet.ShouldProcess($Root,'Measure the three disposable Nuke peers')) { return }
    $witnessFiles=@('provider.json','unrelated.sqlite')
    $unrelated=[Collections.Generic.List[object]]::new()
    $running=[Collections.Generic.List[object]]::new()
    $stopped=[Collections.Generic.List[object]]::new()
    $operationErrors=[Collections.Generic.List[object]]::new()
    $owned=[ordered]@{}
    if ($IsWindows) {
        $runtime=Join-Path $Root 'TestResults/dolt-test-instances/runtime'
        $archive='dolt-windows-amd64.zip'
        $cached=Join-Path $repo "TestResults/dolt-test-instances/runtime/$archive"
        if (Test-Path -LiteralPath $cached -PathType Leaf) {
            $null=New-Item -ItemType Directory -Path $runtime
            $copy=Join-Path $runtime $archive
            Copy-Item -LiteralPath $cached -Destination $copy
            if ((Get-FileHash -LiteralPath $copy).Hash -cne (Get-FileHash -LiteralPath $cached).Hash) {
                throw 'The copied runtime archive changed.'
            }
        }
    }
    $unrelated.Add((Get-NativeDoltUnrelatedWitness -Path $WitnessRoot -Files $witnessFiles))
    $previous=[Environment]::GetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH')
    try {
        [Environment]::SetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH','1')
        foreach ($suffix in @('H','A','B')) {
            $command=Invoke-NativeDoltNuke -Root $Root -Label "start-$suffix" -Arguments 'StartDoltTestInstance'
            if ($command.exit -ne 0 -or $command.count -ne 1) { throw "Native Nuke start failed for FED-ATLAS-$suffix." }
            $selector=$command.line | ConvertFrom-Json
            $owner=@(Get-NativeDoltRecord -Root $Root -PinJournalOrigin | Where-Object {
                $_.state -ceq 'Ready' -and $_.published -and $_.processId -eq $selector.processId -and $_.port -eq $selector.port
            })
            if ($owner.Count -ne 1 -or $owner[0].runId -cin @($owned.Values | ForEach-Object runId)) {
                throw "Native selector does not identify a new run for FED-ATLAS-$suffix."
            }
            $owned[$suffix]=$owner[0]
            $database="atlas_$($suffix.ToLowerInvariant())"
            $seed="CREATE DATABASE $database; USE $database; CREATE TABLE witness (peer VARCHAR(20) PRIMARY KEY); INSERT INTO witness VALUES ('FED-ATLAS-$suffix');"
            $null=Get-NativeDoltThreePeerSql -Run $owner[0] -Query $seed
        }
        foreach ($suffix in $owned.Keys) {
            $run=$owned[$suffix]
            $database="atlas_$($suffix.ToLowerInvariant())"
            $rows=@(Get-NativeDoltThreePeerSql -Run $run -Query "USE $database; SELECT DATABASE() AS db_identity, peer FROM witness;")
            if (($rows -join "`n") -cne "db_identity,peer`n$database,FED-ATLAS-$suffix") {
                throw "Native SQL readback did not identify FED-ATLAS-$suffix."
            }
            $listeners=@(Get-NativeDoltListener -Port $run.port)
            $launch=Get-NativeDoltLaunchObservation -Run $run
            if ($listeners.Count -ne 1 -or $listeners[0].pid -ne $run.processId -or
                $launch.provenance.launchPort -ne $run.port -or $launch.provenance.imageSha256 -cne $run.binarySha256) {
                throw "Native listener or executable identity changed for FED-ATLAS-$suffix."
            }
            $running.Add([ordered]@{name="FED-ATLAS-$suffix";databaseIdentity=($rows[1] -split ',')[0]
                root=$launch.dataDirectory.resolvedPath;address=$listeners[0].address;port=$run.port
                processId=$listeners[0].pid;isRunning=$true;productionEnrolled=$false})
        }
        $unrelated.Add((Get-NativeDoltUnrelatedWitness -Path $WitnessRoot -Files $witnessFiles))
        if ($Workload) {
            $manifest=[ordered]@{host=[Environment]::MachineName;peers=$running.ToArray()}
            [Console]::Out.WriteLine('FEDERATION_PHASE8_FIXTURE ' + ($manifest | ConvertTo-Json -Depth 6 -Compress))
            [Console]::Out.Flush()
            if ([Console]::In.ReadLine() -cne 'release') { throw 'The Phase 8 workload closed its fixture pipe without release.' }
            $unrelated.Add((Get-NativeDoltUnrelatedWitness -Path $WitnessRoot -Files $witnessFiles))
        }
    } catch {
        $operationErrors.Add($_)
    } finally {
        [Environment]::SetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH',$previous)
        foreach ($run in @(Get-NativeDoltRecord -Root $Root -PinJournalOrigin | Where-Object { $_.state -ceq 'Ready' -and $_.published })) {
            try {
                $command=Invoke-NativeDoltNuke -Root $Root -Label "stop-$($run.runId)" -Arguments @('StopDoltTestInstance','--dolt-test-process-id',"$($run.processId)")
                $end=@(Get-NativeDoltRecord -Root $Root -PinJournalOrigin | Where-Object runId -CEQ $run.runId)
                if ($command.exit -ne 0 -or $command.count -ne 1 -or $end.Count -ne 1 -or $end[0].state -cne 'Stopped' -or
                    (Get-Process -Id $run.processId -ErrorAction Ignore) -or @(Get-NativeDoltListener -Port $run.port).Count) {
                    throw "Incomplete teardown for owned run $($run.runId)."
                }
                $observation=@($running | Where-Object processId -EQ $run.processId)
                if ($observation.Count -eq 1) {
                    $row=[ordered]@{} + $observation[0]
                    $row.isRunning=$false
                    $stopped.Add($row)
                }
            } catch { $operationErrors.Add($_) }
        }
    }
    $unrelated.Add((Get-NativeDoltUnrelatedWitness -Path $WitnessRoot -Files $witnessFiles))
    $receipt=[ordered]@{host=[Environment]::MachineName;observedAt=[DateTimeOffset]::Now.ToString('O')
        running=$running.ToArray();stopped=$stopped.ToArray();unrelated=$unrelated.ToArray()
        errors=@($operationErrors | ForEach-Object { $_.Exception.Message })}
    $receipt | ConvertTo-Json -Depth 6 > (Join-Path $EvidenceRoot 'three-peer-observations.json')
    if ($operationErrors.Count) { throw ($receipt.errors -join ' | ') }
}

function Get-NativeDoltUnrelatedWitness {
    param([string]$Path,[string[]]$Files)
    $witness=[ordered]@{}
    foreach ($name in $Files) { $witness[$name]=(Get-FileHash -LiteralPath (Join-Path $Path $name)).Hash }
    return $witness
}

function Get-NativeDoltThreePeerSql {
    param([object]$Run,[string]$Query)
    $result=@(& $Run.binary --host 127.0.0.1 --port "$($Run.port)" --no-tls sql -q $Query -r csv)
    if ($LASTEXITCODE -ne 0) { throw "Fixture SQL failed for owned run $($Run.runId)." }
    $result
}