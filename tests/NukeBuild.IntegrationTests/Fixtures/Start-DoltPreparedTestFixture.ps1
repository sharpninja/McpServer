#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$Root,[Parameter(Mandatory)][string]$Invocation,[Parameter(Mandatory)][string]$ResultPath)

<#
.SYNOPSIS
Starts an isolated native fixture without confirming it, so the controller can exit before recovery.
.NOTES
2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
#>
$ErrorActionPreference = 'Stop'
if ($PSCmdlet.ShouldProcess($Root,'prepare an unpublished test-owned Dolt instance')) {
    & (Join-Path $Root 'tools/powershell/federation/Invoke-DoltTestInstance.ps1') -Operation Start `
        -RepositoryRoot $Root -InvocationId $Invocation -CallerProcessId $PID -ResultPath $ResultPath
}
