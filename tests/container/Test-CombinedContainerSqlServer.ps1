<#
.SYNOPSIS
Verifies the exact combined image can use a disposable SQL Server provider while Dolt runs in the same container.
.NOTES
2026-12-23: FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234.
Covers ac-OmarchySingleContainerReadiness for Omarchy's existing database provider.
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^sha256:[a-f0-9]{64}$')][string]$Image,
    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9-]{8,65}$')][string]$FixtureName
)

$ErrorActionPreference = 'Stop'
$sqlImage = 'mcr.microsoft.com/mssql/server@sha256:05644dad1266ca3d445d1e8f6d2ebb9a6a03df9a39376e0f7b48917356dca9d9'
$sqlName = "$FixtureName-db"
$appName = "$FixtureName-app"
$network = "$FixtureName-network"
$owned = [Collections.Generic.List[object]]::new()
$cleanupFailures = [Collections.Generic.List[string]]::new()

function Invoke-FixtureDocker {
    param([string[]]$Command)
    $output = @(& docker @Command)
    if ($LASTEXITCODE -ne 0) { throw "SQL Server fixture operation failed at Docker $($Command[0])." }
    return $output
}

function Wait-FixtureSql {
    param([string]$Container)
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(3)
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        $probe = @(& docker exec --env SQLCMDPASSWORD $Container /opt/mssql-tools18/bin/sqlcmd -S '127.0.0.1,1433' -U sa -C -b -l 3 -h -1 -W -Q 'SET NOCOUNT ON; SELECT 1;' 2>&1)
        if ($LASTEXITCODE -eq 0 -and ($probe -join [char]10).Trim() -eq '1') { return }
        $lastProbe = ($probe -join [char]10).Trim()
        Start-Sleep -Seconds 2
    }
    throw "Pinned SQL Server fixture did not accept a query. sqlcmd result: $lastProbe"
}

function Wait-FixtureApp {
    param([string]$Container)
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(5)
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        $state = @(Invoke-FixtureDocker @('inspect','--format','{{.State.Status}} {{.State.Health.Status}} {{.RestartCount}}',$Container))[0]
        if ($state -eq 'running healthy 0') { return }
        if ($state -notin @('running starting 0','running unhealthy 0')) { throw "Unexpected QBrain fixture state: $state." }
        Start-Sleep -Seconds 3
    }
    throw 'QBrain did not become healthy against the disposable SQL Server instance.'
}

try {
    $null = Invoke-FixtureDocker @('image','inspect','--format','{{.Id}}',$Image)
    $null = Invoke-FixtureDocker @('image','inspect','--format','{{.Id}}',$sqlImage)
    $netId = @(Invoke-FixtureDocker @('network','create','--label','qbrain.test=combined-container-sqlserver',$network))[0]
    $owned.Add(@('network','rm',$netId))

    $env:MSSQL_SA_PASSWORD = 'Disposable9!' + [guid]::NewGuid().ToString('N')
    $env:SQLCMDPASSWORD = $env:MSSQL_SA_PASSWORD
    $sqlId = @(Invoke-FixtureDocker @(
        'run','--detach','--pull','never','--name',$sqlName,'--network',$network,
        '--label','qbrain.test=combined-container-sqlserver',
        '--env','ACCEPT_EULA=Y','--env','MSSQL_PID=Developer','--env','MSSQL_SA_PASSWORD',$sqlImage
    ))[0]
    $owned.Add(@('rm','--force','--volumes',$sqlId))
    Wait-FixtureSql -Container $sqlId

    $env:Mcp__Database__SqlServer__ConnectionString = "Server=$sqlName;Database=container_qbrain;User ID=sa;Password=$env:SQLCMDPASSWORD;Encrypt=true;TrustServerCertificate=true;Connect Timeout=5"
    $appId = @(Invoke-FixtureDocker @(
        'run','--detach','--pull','never','--init','--name',$appName,'--network',$network,
        '--label','qbrain.test=combined-container-sqlserver','--health-interval','3s',
        '--env','Mcp__Database__Provider=sqlserver','--env','Mcp__Database__SqlServer__ConnectionString',
        '--env','Embedding__AutoDownload=false','--env','Mcp__Workspaces__0__WorkspacePath=/workspace','--env','Mcp__Workspaces__0__Name=combined-container-fixture',
        '--env','Mcp__Workspaces__0__IsPrimary=true','--env','Mcp__Workspaces__0__IsEnabled=true',$Image
    ))[0]
    $owned.Add(@('rm','--force','--volumes',$appId))
    Wait-FixtureApp -Container $appId
    $histories = @(Invoke-FixtureDocker @(
        'exec','--env','SQLCMDPASSWORD',$sqlId,'/opt/mssql-tools18/bin/sqlcmd','-S','127.0.0.1,1433','-U','sa','-C','-b',
        '-d','container_qbrain','-h','-1','-W','-Q','SET NOCOUNT ON; SELECT COUNT(*) FROM dbo.__EFMigrationsHistory;'
    ))
    $migrationCount = ($histories | Where-Object { $_ -match '^[1-9][0-9]*$' } | Select-Object -First 1)
    if (!$migrationCount) { throw 'The disposable SQL Server database has no QBrain migration history.' }
    $workspaces = @(Invoke-FixtureDocker @(
        'exec',$appId,'/usr/share/powershell/pwsh','-NoProfile','-NonInteractive',
        '-File','/app/container/Test-QBrainContainerWorkspace.ps1'
    ))
    [pscustomobject]@{
        HostName = [Environment]::MachineName
        ImageId = $Image
        SqlServerFixture = $sqlImage
        SqlServerMigrationCount = [int]$migrationCount
        WorkspaceProbe = $workspaces[0]
        CombinedHealth = 'healthy; restart count 0'
    } | ConvertTo-Json
} finally {
    foreach ($item in 'MSSQL_SA_PASSWORD','SQLCMDPASSWORD','Mcp__Database__SqlServer__ConnectionString') {
        [Environment]::SetEnvironmentVariable($item,$null,'Process')
    }
    for ($index = $owned.Count - 1; $index -ge 0; $index--) {
        try { $null = Invoke-FixtureDocker $owned[$index] }
        catch { $cleanupFailures.Add($owned[$index][-1]) }
    }
    if ($cleanupFailures.Count -gt 0) { throw "Could not remove disposable fixture objects: $($cleanupFailures -join ', ')." }
}
