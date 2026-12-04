<#
.SYNOPSIS
Exercises the Task008 Event Log ownership contract without SCM or Event Log mutations.
.PARAMETER RunId
The disposable label used to synthesize the exact expected source name.
.PARAMETER Case
The independent observation fixture to supply.
.NOTES
2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
TR-MCP-FEDERATION-013 and TEST-MCP-234. Tests guard the cleanup ownership contract.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('\A[a-f0-9]{12}\z')][string]$RunId,
    [Parameter(Mandatory)][ValidateSet('Absent','Exact','Duplicate','Changed','WrongChannel')][string]$Case
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'

$name="QBrainDoltPh0${RunId}H"
$expected='old-native-fingerprint'
$own=[pscustomobject]@{name=$name;channel='Application';identity=$expected}
$changed=[pscustomobject]@{name=$name;channel='Application';identity='changed-native-fingerprint'}
$other=[pscustomobject]@{name=$name;channel='System';identity=$expected}
$observations=@(switch ($Case) {
    'Absent' { break }
    'Exact' { $own }
    'Duplicate' { $own; $other }
    'Changed' { $changed }
    'WrongChannel' { $other }
})

. "$PSScriptRoot/Task008WindowsScmObservation.ps1"
$disposition=try {
    $verified=Get-ProbeExactEventSource -Name $name -Sources $observations -ExpectedIdentity $expected
    if ($verified) { 'Owned' } else { 'Absent' }
} catch {
    if ($_.Exception.Message -cne "Refusing contradictory EventLog source ownership for $name.") { throw }
    'Refused'
}
[pscustomobject]@{
    name=$name; case=$Case; count=$observations.Count; disposition=$disposition
    channel=@($observations | ForEach-Object channel)
    identity=@($observations | ForEach-Object identity)
} | ConvertTo-Json -Depth 4 -Compress