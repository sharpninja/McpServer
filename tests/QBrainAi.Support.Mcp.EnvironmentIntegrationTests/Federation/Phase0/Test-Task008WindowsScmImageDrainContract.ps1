<#
.SYNOPSIS
Binds independent exact-image sequences to the Task008 natural drain observer.
.PARAMETER RunId
A disposable label used only in synthetic image paths.
.PARAMETER Case
The staged-image sequence. No SCM, process or file-system mutation is performed.
.NOTES
2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
TR-MCP-FEDERATION-013 and TEST-MCP-234. This exercises the polling observer with scripted reads.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A[a-f0-9]{12}\z',Options=[Text.RegularExpressions.RegexOptions]::None)]
    [string]$RunId,
    [Parameter(Mandatory)]
    [ValidateSet('Delayed','Timeout','Reappeared')]
    [string]$Case
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/Task008WindowsScmObservation.ps1"
$wrapperImage="E:/Task008Mock/$RunId/wrapper.exe"
$childImage="E:/Task008Mock/$RunId/dolt.exe"
$originalWrapper=[pscustomobject]@{ProcessId=6201; ParentProcessId=4100; CreationDate=[DateTime]'2026-11-26T12:00:00'}
$newWrapper=[pscustomobject]@{ProcessId=6202; ParentProcessId=4100; CreationDate=[DateTime]'2026-11-26T12:00:01'}
$originalChild=[pscustomobject]@{ProcessId=6203; ParentProcessId=6201; CreationDate=[DateTime]'2026-11-26T12:00:00'}
$script:fixtureSamples=0

function Get-ProbeImageProcess {
    <#
    .SYNOPSIS
    Supplies one controlled response for each required exact staged-image read.
    .PARAMETER Executable
    The expected synthetic wrapper or child image path.
    #>
    param([string]$Executable)
    if ($Executable -ceq $wrapperImage) {
        if ($Case -ceq 'Timeout' -or $script:fixtureSamples -eq 0) { return $originalWrapper }
        if ($Case -ceq 'Reappeared' -and $script:fixtureSamples -eq 2) { return $newWrapper }
        return
    }
    if ($Executable -cne $childImage) { throw "Unexpected exact fixture image: $Executable" }
    $script:fixtureSamples++
    if ($Case -ceq 'Delayed' -and $script:fixtureSamples -eq 1) { return $originalChild }
}

$seconds=if ($Case -ceq 'Timeout') { 1 } else { 10 }
$observed=Wait-ProbeOwnedImageDrain -WrapperImage $wrapperImage -ChildImage $childImage -Seconds $seconds
$observed | Add-Member -NotePropertyName fixtureSamples -NotePropertyValue $script:fixtureSamples -PassThru |
    ConvertTo-Json -Depth 5 -Compress
