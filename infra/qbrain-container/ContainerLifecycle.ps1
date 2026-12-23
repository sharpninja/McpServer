# 2026-12-23: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234.
# ac-OmarchySingleContainerReadiness, ac-OmarchyCombinedContainerRetainsData.
# Initializes a private working configuration before QBrain can persist workspace projections.
function Initialize-ContainerQBrainConfiguration {
    param([string]$ConfigRoot, [string]$SeedPath)

    if ([OperatingSystem]::IsLinux()) {
        $ownerAccess = [IO.UnixFileMode]'UserRead, UserWrite, UserExecute'
        $null = [IO.Directory]::CreateDirectory($ConfigRoot, $ownerAccess)
        [IO.File]::SetUnixFileMode($ConfigRoot, $ownerAccess)
    } else {
        $null = [IO.Directory]::CreateDirectory($ConfigRoot)
    }

    $yamlPath = Join-Path $ConfigRoot 'appsettings.yaml'
    $jsonPath = Join-Path $ConfigRoot 'appsettings.json'
    if ([IO.File]::Exists($yamlPath) -or [IO.File]::Exists($jsonPath)) { return }

    $temporaryPath = Join-Path $ConfigRoot ('.appsettings-' + [guid]::NewGuid().ToString('N'))
    try {
        if ([IO.File]::Exists($SeedPath)) {
            [IO.File]::WriteAllBytes($temporaryPath, [IO.File]::ReadAllBytes($SeedPath))
            $destination = $yamlPath
        } else {
            [IO.File]::WriteAllText($temporaryPath, (ConvertTo-Json -InputObject @{} -Compress))
            $destination = $jsonPath
        }
        [IO.File]::Move($temporaryPath, $destination)
    } finally {
        [IO.File]::Delete($temporaryPath)
    }
}

# TASK-FEDCUT-001, TEST-MCP-234. Owns both child processes for the combined Linux package.
function Invoke-ContainerChildProcess {
    param([string]$Name, [string[]]$Arguments)

    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = if ($Name -eq 'dolt') { '/usr/local/bin/dolt' } else { '/app/QBrainAi.Support.Mcp' }
    if ($Name -eq 'qbrain') { $start.WorkingDirectory = '/data/qbrain-config' }
    $start.UseShellExecute = $false
    foreach ($argument in $Arguments) {
        $start.ArgumentList.Add($argument)
    }
    return [Diagnostics.Process]::Start($start)
}

function Test-ContainerDoltSql {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = '/usr/local/bin/dolt'
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in '--host','127.0.0.1','--port','3306','--no-tls','sql','-q','SELECT 1') {
        $start.ArgumentList.Add($argument)
    }
    $probe = [Diagnostics.Process]::Start($start)
    try {
        $null = $probe.StandardOutput.ReadToEndAsync()
        $null = $probe.StandardError.ReadToEndAsync()
        if (-not $probe.WaitForExit(2000)) {
            $probe.Kill($true)
            $probe.WaitForExit()
            return $false
        }
        return $probe.ExitCode -eq 0
    } finally {
        $probe.Dispose()
    }
}

function Wait-ContainerChildTick {
    param([Threading.CancellationToken]$Cancellation)
    $null = $Cancellation.WaitHandle.WaitOne(200)
}

function Close-ContainerChildProcess {
    param($Child)

    try {
        if (-not $Child.HasExited) {
            & /usr/bin/kill -TERM "$($Child.Id)"
            if (-not $Child.WaitForExit(8000)) {
                $Child.Kill($true)
                $Child.WaitForExit()
            }
        }
    } finally {
        $Child.Dispose()
    }
}

function Invoke-ContainerLifecycle {
    param(
        [Threading.CancellationToken]$Cancellation,
        [string]$DoltDataPath,
        [timespan]$ReadinessTimeout = [timespan]::FromSeconds(60)
    )

    $dolt = $null
    $qbrain = $null
    try {
        if ($Cancellation.IsCancellationRequested) {
            return 0
        }

        $dolt = Invoke-ContainerChildProcess -Name dolt -Arguments @(
            'sql-server','--host','127.0.0.1','--port','3306','--data-dir',$DoltDataPath
        )
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (-not $Cancellation.IsCancellationRequested) {
            if ($dolt.HasExited -or $clock.Elapsed -ge $ReadinessTimeout) {
                [Console]::Error.WriteLine('Dolt did not remain running and become SQL-ready within the startup deadline.')
                return 1
            }
            if (Test-ContainerDoltSql) { break }
            Wait-ContainerChildTick -Cancellation $Cancellation
        }

        if ($Cancellation.IsCancellationRequested) {
            return 0
        }

        $qbrain = Invoke-ContainerChildProcess -Name qbrain -Arguments @()
        while (-not $Cancellation.IsCancellationRequested) {
            if ($dolt.HasExited -or $qbrain.HasExited) {
                [Console]::Error.WriteLine('A supervised process exited unexpectedly. Restart the combined container.')
                return 1
            }
            Wait-ContainerChildTick -Cancellation $Cancellation
        }
        return 0
    } catch {
        [Console]::Error.WriteLine("Combined runtime failed: $($_.Exception.GetType().Name).")
        return 1
    } finally {
        try {
            if ($qbrain) { Close-ContainerChildProcess -Child $qbrain }
        } finally {
            if ($dolt) { Close-ContainerChildProcess -Child $dolt }
        }
    }
}

# 2026-12-23: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-OmarchySingleContainerReadiness.
# Requires an authenticated inventory with at least one enabled workspace, all mounted at their registered paths.
function Confirm-ContainerWorkspaceInventory {
    param($Bootstrap, $Inventory)

    if ([string]::IsNullOrWhiteSpace($Bootstrap.apiKey) -or [string]::IsNullOrWhiteSpace($Bootstrap.workspacePath)) {
        throw 'The workspace bootstrap did not return the credentials and path needed for a local inventory.'
    }

    # The registry stores global metadata in a sentinel row with no directory.
    $enabled = @($Inventory.items | Where-Object {
        $_.isEnabled -eq $true -and ($_.name -ne 'global' -or $_.workspacePath -ne '')
    })
    if ($enabled.Count -eq 0) {
        throw 'The workspace inventory does not contain an enabled workspace.'
    }

    foreach ($workspace in $enabled) {
        if ([string]::IsNullOrWhiteSpace($workspace.workspacePath) -or
            -not [IO.Path]::IsPathFullyQualified($workspace.workspacePath) -or
            -not [IO.Directory]::Exists($workspace.workspacePath)) {
            throw 'An enabled workspace directory is absent inside the combined container.'
        }
    }

    return $enabled.Count
}
