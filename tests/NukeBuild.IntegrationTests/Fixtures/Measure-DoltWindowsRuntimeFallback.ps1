#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess, ConfirmImpact='Low')]
param([Parameter(Mandatory)][string]$RepositoryRoot,[Parameter(Mandatory)][string]$EvidenceRoot,[switch]$VerifyRuntimePathOnly)

<#
.SYNOPSIS
Exercises Windows pinned image alias refusal and a real ordinary-user fixture on a volume without block cloning.
.NOTES
2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
Use the real resolver, contained SQL process and owned fixture retirement while retaining journal and SQL data.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if (!$IsWindows -or (Test-Path -LiteralPath $EvidenceRoot)) { throw 'Select a new Windows fixture evidence path.' }
$repo=(Resolve-Path -LiteralPath $RepositoryRoot).ProviderPath
$evidence=[IO.Path]::GetFullPath($EvidenceRoot)
$temp=(Resolve-Path -LiteralPath $env:TEMP).ProviderPath
$root=Join-Path $temp ('dolt-window-fallback-' + [guid]::NewGuid().ToString('N'))
if (!$PSCmdlet.ShouldProcess($root,'Measure pinned aliases and the non-clone Windows runtime lifecycle')) { return }

. (Join-Path $PSScriptRoot 'Measure-DoltThreePeerFixture.ps1')
. (Join-Path $repo 'tools/powershell/federation/DoltTestInstanceProcess.ps1')

function Get-NativeDoltRecord {
    <#
    .SYNOPSIS
    Reads only contained run journals created by the fallback fixture.
    #>
    param([string]$Root,[switch]$PinJournalOrigin)
    $registry=Join-Path $Root 'TestResults/dolt-test-instances'
    foreach ($folder in (Get-ChildItem -LiteralPath $registry -Directory)) {
        if ($folder.Name -cnotmatch '^[a-f0-9]{32}$') { continue }
        $journal=Join-Path $folder.FullName 'ownership.json'
        $record=Read-DoltRunState -Path $journal
        if ($PinJournalOrigin -and ($folder.FullName -cne $record.root -or $folder.Name -cne $record.runId)) {
            throw 'A fallback journal does not match its physical run root.'
        }
        $record
    }
}

[void][IO.Directory]::CreateDirectory($evidence)
[void][IO.Directory]::CreateDirectory($root)
$resolver=Join-Path $repo 'tools/powershell/federation/Invoke-DoltTestInstance.ps1'
$owned=[Collections.Generic.List[string]]::new()
$staged=Copy-NativeDoltWindowsFixtureRuntime -Parent $repo -Root $root -OwnedFiles $owned
$file=$staged.files['dolt-windows-amd64/bin/dolt.exe']
if ($VerifyRuntimePathOnly) {
    $registry = 'TestResults/dolt-test-instances/runtime'
    $packageDirectory = 'dolt-windows-amd64'
    $parentArchive = $staged.files['dolt-windows-amd64.zip'].source
    $siblingMarkers = @($file.source, $parentArchive, $file.target)
    $expectedHashes = @{}
    foreach ($marker in $siblingMarkers) {
        $expectedHashes[$marker] = (Get-FileHash -LiteralPath $marker).Hash
    }

    $ordinaryData = Join-Path $root 'ordinary-data.txt'
    $ordinaryLog = Join-Path $evidence 'ordinary-diagnostic.txt'
    [IO.File]::WriteAllText($ordinaryData, 'ordinary fixture data')
    [IO.File]::WriteAllText($ordinaryLog, 'ordinary fixture receipt')
    $ordinaryDataHash = (Get-FileHash -LiteralPath $ordinaryData).Hash
    $ordinaryLogHash = (Get-FileHash -LiteralPath $ordinaryLog).Hash
    $resolved = & $resolver -Operation ResolveBinary -RepositoryRoot $root | ConvertFrom-Json
    $observations = [ordered]@{
        Ordinary = [ordered]@{
            ResolvedOwnedExecutable = [IO.Path]::GetFullPath($resolved.path) -ieq [IO.Path]::GetFullPath($file.target) -and
                $resolved.sha256 -ceq $file.sha256
            RefusedBeforeRuntimeAccess = $false
            ParentCachePreserved = (Get-FileHash -LiteralPath $file.source).Hash -ceq $expectedHashes[$file.source] -and
                (Get-FileHash -LiteralPath $parentArchive).Hash -ceq $expectedHashes[$parentArchive]
            SiblingPreserved = (Get-FileHash -LiteralPath $file.target).Hash -ceq $expectedHashes[$file.target]
            DataPreserved = (Get-FileHash -LiteralPath $ordinaryData).Hash -ceq $ordinaryDataHash
            ReceiptsPreserved = (Get-FileHash -LiteralPath $ordinaryLog).Hash -ceq $ordinaryLogHash
        }
    }
    foreach ($relative in $packageDirectory, "$packageDirectory/bin") {
        $caseRoot = Join-Path $root ('path-' + [guid]::NewGuid().ToString('N'))
        $runtimeRoot = Join-Path $caseRoot $registry
        $junction = Join-Path $runtimeRoot $relative
        $targetDirectory = Join-Path (Join-Path $root $registry) $relative
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $junction))
        $data = Join-Path $caseRoot 'identity-data.txt'
        $log = Join-Path $evidence ((Split-Path -Leaf $relative) + '-protected-diagnostic.txt')
        [IO.File]::WriteAllText($data, 'independent fixture data')
        [IO.File]::WriteAllText($log, 'independent fixture receipt')
        $dataHash = (Get-FileHash -LiteralPath $data).Hash
        $logHash = (Get-FileHash -LiteralPath $log).Hash
        $null = New-Item -ItemType Junction -Path $junction -Target $targetDirectory
        try {
            $refused = $false
            $accepted = $false
            try {
                $null = & $resolver -Operation ResolveBinary -RepositoryRoot $caseRoot
                $accepted = $true
            } catch {
                if ($_.Exception.Message -ine "Invalid Dolt test runtime directory: $junction") { throw }
                $refused = $true
            }
            $observations[$relative] = [ordered]@{
                ResolvedOwnedExecutable = $accepted
                RefusedBeforeRuntimeAccess = $refused -and
                    !(Test-Path -LiteralPath (Join-Path $runtimeRoot 'dolt-windows-amd64.zip.download')) -and
                    !(Test-Path -LiteralPath (Join-Path $runtimeRoot 'dolt-windows-amd64.zip'))
                ParentCachePreserved = (Get-FileHash -LiteralPath $file.source).Hash -ceq $expectedHashes[$file.source] -and
                (Get-FileHash -LiteralPath $parentArchive).Hash -ceq $expectedHashes[$parentArchive]
                SiblingPreserved = (Get-FileHash -LiteralPath $file.target).Hash -ceq $expectedHashes[$file.target]
                DataPreserved = (Get-FileHash -LiteralPath $data).Hash -ceq $dataHash
                ReceiptsPreserved = (Get-FileHash -LiteralPath $log).Hash -ceq $logHash
            }
        } finally {
            if ([IO.File]::GetAttributes($junction).HasFlag([IO.FileAttributes]::ReparsePoint)) {
                [IO.Directory]::Delete($junction)
            }
        }
    }
    Remove-NativeDoltWindowsFixtureRuntime -Root $root -OwnedFiles $owned
    $observations | ConvertTo-Json -Depth 6 > (Join-Path $evidence 'windows-runtime-directory-chain.json')
    $observations | ConvertTo-Json -Depth 6 -Compress
    return
}

if ($file.targetStorage.canClone) { throw 'The fixture temp volume supports block cloning and cannot prove the copy fallback.' }

$alternate=$file.target + '.alias-source'
[IO.File]::Copy($file.target,$alternate)
[IO.File]::Delete($file.target)
$refusals=[ordered]@{}
try {
    foreach ($kind in @('HardLink','SymbolicLink')) {
        try {
            $null=New-Item -ItemType $kind -Path $file.target -Target $alternate
            $refused=$false
            try { $null=& $resolver -Operation ResolveBinary -RepositoryRoot $root }
            catch {
                if ($_.Exception.Message -notlike 'The Dolt runtime file is not a regular file:*') { throw }
                $refused=$true
            }
            if (!$refused) { throw "The pinned runtime accepted a $kind." }
            $refusals[$kind]=$refused
        } finally { [IO.File]::Delete($file.target) }
    }
} finally {
    [IO.File]::Copy($alternate,$file.target)
    [IO.File]::Delete($alternate)
}

$run=$null
try {
    $selection=& $resolver -Operation Start -RepositoryRoot $root | ConvertFrom-Json
    $started=@(Get-NativeDoltRecord -Root $root -PinJournalOrigin | Where-Object { $_.state -ceq 'Ready' -and $_.published })
    if ($started.Count -ne 1) { throw 'The fallback process did not publish exactly one owner.' }
    $run=$started[0]
    if ($run.processId -ne $selection.processId -or $run.port -ne $selection.port -or $run.binary -ine $file.target) {
        throw 'The ready process did not execute the scoped copied file.'
    }
    $child=Get-Process -Id $run.processId
    try {
        if ($child.Path -ine $file.target) { throw 'The OS process executable differs from the source of readiness.' }
    } finally { $child.Dispose() }
    $null=Get-NativeDoltThreePeerSql -Run $run -Query "CREATE DATABASE fallback_probe; USE fallback_probe; CREATE TABLE marker (id INT PRIMARY KEY); INSERT INTO marker VALUES (42);"
    $sql=@(Get-NativeDoltThreePeerSql -Run $run -Query 'SELECT id FROM fallback_probe.marker;')
    if (($sql -join ',') -cne 'id,42') { throw 'The fallback SQL process did not read its own marker.' }
} finally {
    foreach ($ownedRun in @(Get-NativeDoltRecord -Root $root -PinJournalOrigin | Where-Object { $_.state -ceq 'Ready' -and $_.published })) {
        $null=& $resolver -Operation Stop -RepositoryRoot $root -ProcessId $ownedRun.processId
    }
}
$terminal=@(Get-NativeDoltRecord -Root $root -PinJournalOrigin | Where-Object runId -CEQ $run.runId)
if ($terminal.Count -ne 1 -or $terminal[0].state -cne 'Stopped' -or (Get-Process -Id $run.processId -ErrorAction Ignore) -or
    !(Test-Path -LiteralPath $file.target -PathType Leaf)) { throw 'The owned process must exit before retiring its fallback image.' }
Remove-NativeDoltWindowsFixtureRuntime -Root $root -OwnedFiles $owned

$journal=Join-Path $run.root 'ownership.json'
$manifest=@(Get-ChildItem -LiteralPath (Join-Path $run.root 'data') -Filter 'manifest' -File -Recurse)
$evidenceJournal=Join-Path $evidence 'fallback-ownership.json'
Copy-Item -LiteralPath $journal -Destination $evidenceJournal -ErrorAction Stop
$journalHash=(Get-FileHash -LiteralPath $journal).Hash
$proof=[ordered]@{
    SymbolicLinkRefused=$refusals.SymbolicLink
    HardLinkRefused=$refusals.HardLink
    SourceStorage=$file.sourceStorage
    TargetStorage=$file.targetStorage
    ParentPinRetained=(Get-FileHash -LiteralPath $file.source).Hash -ceq $file.sha256
    RuntimePin=$file.sha256
    RunId=$run.runId
    NativeRoot=$root
    JournalSha256=$journalHash
    DataManifestPaths=@($manifest.FullName)
    Fallback=[ordered]@{
        VerifiedPrivateCopy=$run.binarySha256 -ceq $file.sha256
        Ready=$sql -contains '42'
        ProcessExitedBeforeRetirement=$terminal[0].state -ceq 'Stopped'
        ExecutableRetired=!(Test-Path -LiteralPath $file.target)
        DataAndReceiptsPreserved=$manifest.Count -gt 0 -and (Get-FileHash -LiteralPath $evidenceJournal).Hash -ceq $journalHash
    }
}
$proof | ConvertTo-Json -Depth 7 > (Join-Path $evidence 'windows-fallback.json')
$proof | ConvertTo-Json -Depth 7 -Compress
