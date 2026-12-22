#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$FixtureRoot,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{32}$')][string]$InvocationId)

<#
.SYNOPSIS
Registers this ordinary disposable caller with private Start and Confirm, then exits on the observer's release.
.DESCRIPTION
2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
Retains raw pre/post-Confirm journals and the private result without emitting a public selector.
The release marker coordinates only the test-owned caller process after genuine Confirm returns.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $FixtureRoot).ProviderPath
$evidence=Split-Path -LiteralPath $root
if (-not $IsWindows -or (Split-Path -Leaf $root) -cne 'a' -or
    (Split-Path -Leaf $evidence) -cnotmatch '^dolt-confirmed-caller-loss-[a-f0-9]{32}$' -or
    (Split-Path -Leaf (Split-Path -LiteralPath $evidence)) -cne 'TestResults') {
    throw 'Unexpected confirmed-caller fixture scope.'
}
foreach ($directory in @($root,$evidence,(Split-Path -LiteralPath $evidence))) {
    if ((Get-Item -LiteralPath $directory).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'The test-only caller must use its exact newly created fixture paths.'
    }
}
$runner=Join-Path $root 'tools/powershell/federation/Invoke-DoltTestInstance.ps1'
$registry=Join-Path $root 'TestResults/dolt-test-instances'
$result=Join-Path $root "$InvocationId.tmp"
$release=Join-Path $root "$InvocationId.release"
# 2026-12-22, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
# Caller registration accepts the two staged cache files without treating them as a prior run.
if ((Test-Path -LiteralPath $result) -or (Test-Path -LiteralPath $release)) {
    throw 'The test-only caller requires an unused run-private scope.'
}
$testResults=Get-Item -LiteralPath (Split-Path -Parent $registry) -Force -ErrorAction Ignore
$registryEntry=Get-Item -LiteralPath $registry -Force -ErrorAction Ignore
if ($testResults -and (-not $testResults.PSIsContainer -or ($testResults.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
    throw 'The test-only caller requires a private TestResults directory.'
}
if ($registryEntry) {
    if (-not $registryEntry.PSIsContainer -or ($registryEntry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The test-only caller requires a private registry directory.'
    }

    $expectedEntries=@{
        'runtime'=$true
        'runtime/dolt-windows-amd64.zip'=$false
        'runtime/dolt-windows-amd64'=$true
        'runtime/dolt-windows-amd64/bin'=$true
        'runtime/dolt-windows-amd64/bin/dolt.exe'=$false
    }
    $entries=@(Get-ChildItem -LiteralPath $registry -Force -Recurse)
    if ($entries.Count -ne $expectedEntries.Count) {
        throw 'The test-only caller requires a complete staged runtime and no prior registry state.'
    }
    foreach ($entry in $entries) {
        $relative=[IO.Path]::GetRelativePath($registry,$entry.FullName).Replace('\','/')
        if (-not $expectedEntries.ContainsKey($relative) -or
            $entry.PSIsContainer -ne $expectedEntries[$relative] -or
            ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'The test-only caller requires a complete staged runtime and no prior registry state.'
        }
    }
}
if (-not $PSCmdlet.ShouldProcess($root,'exercise the private runner as a single test-owned registered caller')) { return }

. (Join-Path $root 'tools/powershell/federation/DoltTestInstanceProcess.ps1')
$arguments=@{RepositoryRoot=$root;InvocationId=$InvocationId;CallerProcessId=$PID;ResultPath=$result}
try {
    & $runner -Operation Start @arguments
    $prepared=@(foreach ($folder in Get-ChildItem -LiteralPath $registry -Directory) {
        $path=Join-Path $folder.FullName 'ownership.json'
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        $run=Read-DoltRunState -Path $path
        if ($run.invocation -ceq $InvocationId -and $run.callerId -eq $PID -and $run.state -ceq 'Prepared') { $path }
    })
    if ($prepared.Count -ne 1) { throw 'The exact registered caller has no unique prepared journal.' }
    [IO.File]::Copy($prepared[0],(Join-Path $evidence 'prepared-journal.json'))
    & $runner -Operation Confirm @arguments
    [IO.File]::Copy($prepared[0],(Join-Path $evidence 'confirmed-journal.json'))
    # A separate empty marker is created only after the snapshot stream has been closed.
    [IO.File]::Open((Join-Path $root "$InvocationId.confirmed"),'CreateNew','Write','None').Dispose()
    $watch=[Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path -LiteralPath $release -PathType Leaf)) {
        if ($watch.Elapsed.TotalSeconds -ge 45) { throw 'The scoped caller observation was not released within its bound.' }
        Start-Sleep -Milliseconds 50
    }
} catch {
    # An incomplete test must not leave a live fixture while its exact private caller can still abandon it.
    $initialError=$_
    try { & $runner -Operation Abandon @arguments }
    catch { Write-Warning "The exact private fixture cleanup failed: $($_.Exception.Message)" }
    throw $initialError
}
exit 73