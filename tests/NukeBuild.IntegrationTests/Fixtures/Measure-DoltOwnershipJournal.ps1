#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [Parameter(Mandatory)][string]$EvidenceRoot,
    [Parameter(Mandatory)][ValidateSet('first-attempt','release-reader','exhaust-reader')][string]$Scenario,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{32}$')][string]$SyntheticId
)

<#
.SYNOPSIS
Observes the real ownership-journal file replacement in a disposable worktree directory.
.NOTES
2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234.
Covers ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp without launching Dolt.
2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234, ac-StartIsolatedDoltTestInstance, ac-DoltTestInstanceStartupCleansUp.
Load the exact worktree writer with a fresh fixture root so other worktree lifecycle runs cannot affect this observation.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'

function Get-JournalSnapshot {
    param([string]$Folder)
    $journal=Join-Path $Folder 'ownership.json'
    $draft=Join-Path $Folder 'ownership.next'
    [ordered]@{
        journalPath=$journal
        draftPath=$draft
        journalBytes=if ([IO.File]::Exists($journal)) { [Convert]::ToBase64String([IO.File]::ReadAllBytes($journal)) }
        draftBytes=if ([IO.File]::Exists($draft)) { [Convert]::ToBase64String([IO.File]::ReadAllBytes($draft)) }
    }
}

function Get-JournalErrorCause {
    param([System.Management.Automation.ErrorRecord]$Record)
    if ($Record.Exception -is [System.Management.Automation.MethodInvocationException]) {
        return $Record.Exception.InnerException
    }
    return $Record.Exception
}

$targetRepo=(Resolve-Path -LiteralPath $RepositoryRoot).ProviderPath
$expectedParent=Join-Path $targetRepo 'TestResults'
$measureRoot=[IO.Path]::GetFullPath($EvidenceRoot)
$measureName=[IO.Path]::GetFileName($measureRoot)
$parentItem=Get-Item -LiteralPath $expectedParent
if ((Split-Path -Parent $measureRoot) -cne $expectedParent -or $measureName -cnotmatch '^dolt-journal-binding-[0-9a-f]{32}$' -or
    (Test-Path -LiteralPath $measureRoot) -or $parentItem -isnot [IO.DirectoryInfo] -or
    ($parentItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (-not $IsWindows -and $Scenario -cne 'first-attempt')) {
    throw 'Expected an unused, contained disposable journal run.'
}
if (-not $PSCmdlet.ShouldProcess($measureRoot,'measure only the disposable journal replacement and retain evidence')) { return }

$fixtureRoot=Join-Path $measureRoot 'fixture'
New-Item -ItemType Directory -Path $measureRoot | Out-Null
New-Item -ItemType Directory -Path $fixtureRoot | Out-Null
foreach ($path in @($measureRoot,$fixtureRoot)) {
    $item=Get-Item -LiteralPath $path
    if ($item -isnot [IO.DirectoryInfo] -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Expected plain owned journal measurement directories.'
    }
}
$fixtureResults=Join-Path $fixtureRoot 'TestResults'
if (@(Get-ChildItem -LiteralPath $fixtureRoot -Force).Count) {
    throw 'Expected an empty journal runner fixture.'
}

$runner=Join-Path $targetRepo 'tools/powershell/federation/Invoke-DoltTestInstance.ps1'
$functionsBefore=@(Get-Command -Name Save-DoltReceipt -CommandType Function -ErrorAction SilentlyContinue)
if ($functionsBefore.Count) { throw 'An unexpected journal writer is already loaded.' }
. $runner -Operation Start -RepositoryRoot $fixtureRoot -WhatIf
$loaded=Get-Command -Name Save-DoltReceipt -CommandType Function
if ($loaded.ScriptBlock.File -cne $runner -or (Test-Path -LiteralPath $fixtureResults)) {
    throw 'The exact journal writer did not load through a side-effect-free WhatIf.'
}

$journalRoot=Join-Path $measureRoot 'run'
[void][IO.Directory]::CreateDirectory($journalRoot)
$initial='{"state":"Starting","runId":"' + $SyntheticId + '"}'
$payload=[ordered]@{state='Prepared';runId=$SyntheticId}
$statePath=Join-Path $journalRoot 'ownership.json'
[IO.File]::WriteAllText($statePath,$initial,[Text.UTF8Encoding]::new($false))
$before=Get-JournalSnapshot -Folder $journalRoot
$trace=[ordered]@{steps=[Collections.Generic.List[object]]::new();reader=$null;first=$null;closedForRetry=$false}
if ($Scenario -cne 'first-attempt') {
    $trace.reader=[IO.File]::Open($statePath,[IO.FileMode]::Open,[IO.FileAccess]::Read,([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
}

# Limit this shadow to the measurement script. The real Save-DoltReceipt still invokes Win32 file replacement.
function Start-Sleep {
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidOverwritingBuiltInCmdlets','',Justification='This script-local fixture records exact retry delays and releases only its own synthetic reader on the first observed delay.')]
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)][int]$Milliseconds)
    if (-not $PSCmdlet.ShouldProcess($journalRoot,'observe a retry and release the synthetic reader when specified')) { return }
    if ($trace.steps.Count -eq 0) {
        $lastError=$Error[0]
        $trace.first=Get-JournalErrorCause -Record $lastError
    }
    $trace.steps.Add([ordered]@{
        milliseconds=$Milliseconds
        beforeRetry=Get-JournalSnapshot -Folder $journalRoot
    })
    if ($Scenario -ceq 'release-reader' -and $trace.steps.Count -eq 1) {
        $trace.reader.Dispose()
        $trace.reader=$null
        $trace.closedForRetry=$true
    }
}

$journalFailure=$null
$publication=[Collections.Generic.List[object]]::new()
try {
    Save-DoltReceipt -Root $journalRoot -Receipt $payload | ForEach-Object { $publication.Add($_) }
} catch {
    $journalFailure=Get-JournalErrorCause -Record $_
} finally {
    if ($trace.reader) { $trace.reader.Dispose() }
}
$after=Get-JournalSnapshot -Folder $journalRoot
$receipt=[ordered]@{
    windows=$IsWindows
    before=$before
    retries=$trace.steps.ToArray()
    after=$after
    committed=($null -eq $journalFailure)
    outputCount=$publication.Count
    errorHResult=if ($journalFailure) { $journalFailure.HResult }
    originalErrorRetained=($null -eq $trace.first -or [object]::ReferenceEquals($trace.first,$journalFailure))
    firstErrorType=if ($trace.first) { $trace.first.GetType().FullName }
    errorType=if ($journalFailure) { $journalFailure.GetType().FullName }
    errorMessage=if ($journalFailure) { $journalFailure.Message }
    closedForRetry=$trace.closedForRetry
}
[IO.File]::WriteAllText((Join-Path $measureRoot 'journal-observation.json'),($receipt | ConvertTo-Json -Depth 7),[Text.UTF8Encoding]::new($false))
if (Test-Path -LiteralPath $fixtureResults) { throw 'The journal-only measurement created fixture TestResults.' }