# 2026-12-23: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-OmarchySingleContainerReadiness.
# Verifies workspace access from the same loopback namespace as the server without emitting its local credential.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ContainerLifecycle.ps1')

try {
    $stage = 'loopback bootstrap'
    $baseUri = 'http://127.0.0.1:7147'
    $bootstrap = Invoke-RestMethod -Uri "$baseUri/api-key" -NoProxy -MaximumRedirection 0 -TimeoutSec 20
    if ([string]::IsNullOrWhiteSpace($bootstrap.apiKey) -or [string]::IsNullOrWhiteSpace($bootstrap.workspacePath)) {
        throw 'Local bootstrap is unavailable.'
    }
    $headers = @{ 'X-Api-Key' = $bootstrap.apiKey; 'X-Workspace-Path' = $bootstrap.workspacePath }
    $stage = 'authenticated inventory request'
    $inventory = Invoke-RestMethod -Uri "$baseUri/qbrainai/workspace" -Headers $headers -NoProxy -MaximumRedirection 0 -TimeoutSec 20
    $stage = 'enabled workspace paths'
    $verified = Confirm-ContainerWorkspaceInventory -Bootstrap $bootstrap -Inventory $inventory
    Write-Output "Enabled workspaces verified: $verified"
} catch {
    $status = if ($_.Exception -is [Microsoft.PowerShell.Commands.HttpResponseException]) { " (HTTP $([int]$_.Exception.Response.StatusCode))" }
    [Console]::Error.WriteLine("Combined container workspace verification failed at ${stage}${status}.")
    exit 1
}
