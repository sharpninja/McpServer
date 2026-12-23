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
    $runtimeFiles=[Collections.Generic.List[string]]::new()
    $runtimeEvidence=$null
    $unrelated.Add((Get-NativeDoltUnrelatedWitness -Path $WitnessRoot -Files $witnessFiles))
    $previous=[Environment]::GetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH')
    try {
        [Environment]::SetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH','1')
        if ($IsWindows) {
            $runtimeEvidence=Copy-NativeDoltWindowsFixtureRuntime -Parent $repo -Root $Root -OwnedFiles $runtimeFiles
        }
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
        if ($runtimeFiles.Count) {
            try {
                Remove-NativeDoltWindowsFixtureRuntime -Root $Root -OwnedFiles $runtimeFiles
                if ($runtimeEvidence) { $runtimeEvidence.retired=$true }
            } catch { $operationErrors.Add($_) }
        }
    }
    $unrelated.Add((Get-NativeDoltUnrelatedWitness -Path $WitnessRoot -Files $witnessFiles))
    $receipt=[ordered]@{host=[Environment]::MachineName;observedAt=[DateTimeOffset]::Now.ToString('O')
        running=$running.ToArray();stopped=$stopped.ToArray();unrelated=$unrelated.ToArray();windowsRuntime=$runtimeEvidence
        errors=@($operationErrors | ForEach-Object { $_.Exception.Message })}
    $receipt | ConvertTo-Json -Depth 6 > (Join-Path $EvidenceRoot 'three-peer-observations.json')
    if ($operationErrors.Count) { throw ($receipt.errors -join ' | ') }
}

function Get-NativeDoltWindowsStorage {
    <#
    .SYNOPSIS
    Reads the kernel-reported volume capability, file identity and allocated extents of one staged file.
    .NOTES
    2026-12-22, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    https://learn.microsoft.com/en-us/windows/desktop/api/FileAPI/nf-fileapi-getvolumeinformationbyhandlew
    https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ni-winioctl-fsctl_get_retrieval_pointers
    #>
    param([string]$Path)

    if (-not ('NativeDoltFixtureVolume' -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

/// <summary>Reads volume identity and feature flags from an actual fixture file handle.</summary>
public static class NativeDoltFixtureVolume
{
    /// <summary>Queries the Windows volume that backs an open file.</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle file, IntPtr volumeName,
        uint volumeNameSize, out uint serial, out uint maximumComponentLength, out uint flags,
        IntPtr fileSystemName, uint fileSystemNameSize);

    /// <summary>Returns the volume serial number and file-system flags.</summary>
    public static uint[] Read(SafeFileHandle file)
    {
        if (!GetVolumeInformationByHandleW(file, IntPtr.Zero, 0, out uint serial, out _, out uint flags, IntPtr.Zero, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new[] { serial, flags };
    }
}
"@
    }
    $read=[IO.File]::Open($Path, 'Open', 'Read', 'Read')
    try { $volume=[NativeDoltFixtureVolume]::Read($read.SafeFileHandle) } finally { $read.Dispose() }

    $identityRows=@(& fsutil.exe file queryfileid $Path)
    $identity=[regex]::Match(($identityRows -join ' '), '0x[0-9a-fA-F]+')
    if ($LASTEXITCODE -ne 0 -or !$identity.Success) { throw "Cannot measure staged Dolt file identity: $Path" }

    $canClone=[bool]($volume[1] -band 0x08000000)
    $extents=@()
    if ($canClone) {
        $rows=@(& fsutil.exe file queryextents $Path)
        if ($LASTEXITCODE -ne 0 -or !$rows.Count) { throw "Cannot measure allocated Dolt extents: $Path" }
        $extents=@(foreach ($row in $rows) {
            $hex=@([regex]::Matches($row, '0x[0-9a-fA-F]+') | ForEach-Object { $_.Value.ToLowerInvariant() })
            if ($hex.Count -ne 3) { throw "Unrecognized allocated extent: $row" }
            $hex -join ':'
        })
    }
    return [ordered]@{ volume=$volume[0]; canClone=$canClone; fileId=$identity.Value.ToLowerInvariant(); extents=$extents }
}
function Copy-NativeDoltWindowsFixtureRuntime {
    <#
    .SYNOPSIS
    Stages verified parent runtime files at the private paths used by the nested launcher.
    .NOTES
    2026-12-22, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    Copy-Item uses the Windows copy API, which can share blocks on ReFS and copies normally otherwise.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Parent,[string]$Root,[Collections.Generic.List[string]]$OwnedFiles)

    if (-not $PSCmdlet.ShouldProcess($Root,'Stage the verified Windows Dolt fixture runtime')) { return }

    $resolver=Join-Path $Parent 'tools/powershell/federation/Invoke-DoltTestInstance.ps1'
    $image=& $resolver -Operation ResolveBinary -RepositoryRoot $Parent | ConvertFrom-Json
    $parentRuntime=Join-Path $Parent 'TestResults/dolt-test-instances/runtime'
    $runtime=Join-Path $Root 'TestResults/dolt-test-instances/runtime'
    $imageRelative='dolt-windows-amd64/bin/dolt.exe'
    $archiveRelative='dolt-windows-amd64.zip'
    $expectedImage=Join-Path $parentRuntime $imageRelative
    if ([IO.Path]::GetFullPath($image.path) -ine [IO.Path]::GetFullPath($expectedImage) -or
        $image.sha256 -cnotmatch '^[0-9A-F]{64}$') {
        throw 'The parent Dolt resolver returned an unexpected image.'
    }
    foreach ($relative in @('TestResults','TestResults/dolt-test-instances','TestResults/dolt-test-instances/runtime')) {
        if (Get-Item -LiteralPath (Join-Path $Root $relative) -Force -ErrorAction Ignore) {
            throw "Windows Dolt fixture runtime requires an empty owned layout: $relative"
        }
    }
    foreach ($relative in @('dolt-windows-amd64','dolt-windows-amd64/bin',$imageRelative,$archiveRelative)) {
        $entry=Get-Item -LiteralPath (Join-Path $parentRuntime $relative) -Force -ErrorAction Stop
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Linked parent Dolt fixture runtime entry: $relative"
        }
    }
    [void][IO.Directory]::CreateDirectory((Join-Path $runtime 'dolt-windows-amd64/bin'))
    $files=[ordered]@{}
    foreach ($relative in @($archiveRelative,$imageRelative)) {
        $source=Join-Path $parentRuntime $relative
        $target=Join-Path $runtime $relative
        $hash=(Get-FileHash -LiteralPath $source -Algorithm SHA256 -ErrorAction Stop).Hash
        if ($relative -ceq $imageRelative -and $hash -cne $image.sha256) {
            throw 'The parent Dolt executable changed after it was resolved.'
        }
        $OwnedFiles.Add($target)
        Copy-Item -LiteralPath $source -Destination $target -ErrorAction Stop
        $entry=Get-Item -LiteralPath $target -Force -ErrorAction Stop
        if ($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-FileHash -LiteralPath $target -Algorithm SHA256 -ErrorAction Stop).Hash -cne $hash) {
            throw "The staged Dolt fixture runtime differs from its verified source: $relative"
        }
        $fileEvidence=[ordered]@{source=$source;target=$target;sha256=$hash}
        if ($relative -ceq $imageRelative) {
            $sourceStorage=Get-NativeDoltWindowsStorage -Path $source
            $targetStorage=Get-NativeDoltWindowsStorage -Path $target
            $sameVolume=$sourceStorage.volume -eq $targetStorage.volume
            if ($entry.LinkType -or ($sameVolume -and $sourceStorage.fileId -ceq $targetStorage.fileId)) {
                throw 'The scoped Dolt runtime is an alias of its source.'
            }
            if ($sameVolume -and $targetStorage.canClone -and
                ($sourceStorage.extents -join ',') -cne ($targetStorage.extents -join ',')) {
                throw 'The scoped Dolt executable failed to share verified source extents on the clone-capable volume.'
            }
            $fileEvidence.sourceStorage=$sourceStorage
            $fileEvidence.targetStorage=$targetStorage
        }
        $files[$relative]=$fileEvidence
    }
    return [ordered]@{files=$files;retired=$false}
}

function Remove-NativeDoltWindowsFixtureRuntime {
    <#
    .SYNOPSIS
    Retires only the nested runtime files after ownership and liveness checks.
    .NOTES
    2026-12-22, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    Keep journals, data, and the parent cache through fixture success, failure, and pipe closure.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Root,[Collections.Generic.List[string]]$OwnedFiles)

    if (-not $PSCmdlet.ShouldProcess($Root,'Retire the Windows Dolt fixture runtime')) { return }
    $Root=[IO.Path]::GetFullPath($Root)
    $runs=@(Get-NativeDoltRecord -Root $Root -PinJournalOrigin)
    if (@($runs | Where-Object state -In @('Ready','Starting','Stopping')).Count) {
        throw 'The Windows Dolt fixture still has a nonterminal run.'
    }
    $listeners=@(Get-NetTCPConnection -State Listen -ErrorAction Stop)
    $processes=@(Get-CimInstance -ClassName Win32_Process -Filter "Name='dolt.exe'" -ErrorAction Stop)
    foreach ($run in $runs) {
        if (@($listeners | Where-Object LocalPort -EQ $run.port).Count -or
            ($run.processId -and (Get-Process -Id $run.processId -ErrorAction Ignore))) {
            throw "A Windows Dolt fixture process or listener may still own $($run.runId)."
        }
    }
    if (@($processes | Where-Object { $_.ExecutablePath -iin $OwnedFiles }).Count) {
        throw 'A Windows Dolt fixture executable is still running.'
    }
    $runtime=Join-Path $Root 'TestResults/dolt-test-instances/runtime'
    foreach ($file in $OwnedFiles) {
        if ($file -notin @((Join-Path $runtime 'dolt-windows-amd64.zip'),(Join-Path $runtime 'dolt-windows-amd64/bin/dolt.exe'))) {
            throw 'A staged runtime file is outside the owned Windows fixture layout.'
        }
        $entry=Get-Item -LiteralPath $file -Force -ErrorAction Ignore
        if (-not $entry) { continue }
        if ($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'A staged Windows fixture file was replaced by a non-file or link.'
        }
        $directory=$entry.Directory
        while ($directory -and $directory.FullName -ine $Root) {
            if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'A staged Windows fixture directory was replaced by a link.'
            }
            $directory=$directory.Parent
        }
        if (-not $directory) { throw 'A staged Windows fixture file is outside the owned root.' }
        Remove-Item -LiteralPath $file -ErrorAction Stop
    }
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