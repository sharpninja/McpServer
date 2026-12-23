function Invoke-ContainerChildProcess { param($Name, $Arguments) throw ("No fixture launcher for {0} with {1} arguments." -f $Name,@($Arguments).Count) }
function Test-ContainerDoltSql { throw 'Replace the SQL readiness probe with a fixture.' }
function Wait-ContainerChildTick { throw 'Replace the process wait with a fixture.' }
function Close-ContainerChildProcess { param($Child) throw ("No fixture shutdown for {0}." -f $Child.Name) }

function Invoke-ContainerLifecycle {
    param(
        $Cancellation,
        $DoltDataPath,
        $ReadinessTimeout = [timespan]::FromSeconds(10)
    )
    $dolt = Invoke-ContainerChildProcess -Name dolt -Arguments @('sql-server','--host','127.0.0.1','--port','3306','--data-dir',$DoltDataPath)
    if ($dolt.HasExited -or $ReadinessTimeout.Ticks -eq 0 -or -not (Test-ContainerDoltSql)) {
        Close-ContainerChildProcess -Child $dolt
        return 1
    }
    try {
        $brain = Invoke-ContainerChildProcess -Name qbrain -Arguments @()
        Wait-ContainerChildTick
        Close-ContainerChildProcess -Child $brain
    } catch {
        Close-ContainerChildProcess -Child $dolt
        return 1
    }
    Close-ContainerChildProcess -Child $dolt
    return [int](-not $Cancellation.IsCancellationRequested)
}

function Initialize-ContainerQBrainConfiguration {
    param([string]$ConfigRoot, [string]$SeedPath)

    $null = New-Item -ItemType Directory -Path $ConfigRoot -Force
    if (Get-ChildItem -LiteralPath $ConfigRoot -Filter 'appsettings.*' -File) { return }
    if (Test-Path -LiteralPath $SeedPath) {
        Copy-Item -LiteralPath $SeedPath -Destination (Join-Path $ConfigRoot 'appsettings.yaml')
        return
    }
    ConvertTo-Json -InputObject @{} | Set-Content -LiteralPath (Join-Path $ConfigRoot 'appsettings.json')
}

function Confirm-ContainerWorkspaceInventory {
    param($Bootstrap, $Inventory)
    if (!$Bootstrap.apiKey -or !$Bootstrap.workspacePath) { throw 'Invalid workspace bootstrap.' }
    $enabled = @($Inventory.items | Where-Object { $_.isEnabled -and ($_.name -ne 'global' -or $_.workspacePath) })
    if (!$enabled.Count) { throw 'No enabled workspaces.' }
    foreach ($workspace in $enabled) {
        if (!(Test-Path -LiteralPath $workspace.workspacePath -PathType Container)) { throw 'Missing workspace directory.' }
    }
    return $enabled.Count
}
