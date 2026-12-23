<#
.SYNOPSIS
Verifies TASK-FEDCUT-001 against a disposable Linux Docker image and volume.
#>
param(
    [Parameter(Mandatory)][string]$Image,
    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9-]{8,80}$')][string]$FixtureName
)

$ErrorActionPreference = 'Stop'
$volume = "$FixtureName-data"
$containerExists = $false
$volumeOwned = $false
$completed = [Collections.Generic.List[string]]::new()

function Invoke-FixtureDocker {
    param([string[]]$Command)
    $result = @(& docker @Command)
    if ($LASTEXITCODE -ne 0) {
        throw "Docker fixture command failed: $($Command[0])."
    }
    return $result
}

function Get-FixtureState {
    $raw = @(Invoke-FixtureDocker @('container','inspect',$FixtureName))
    return (($raw -join [char]10) | ConvertFrom-Json)[0]
}

function Wait-FixtureHealth {
    param([int]$ExpectedRestarts = 0)
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(5)
    while ([DateTimeOffset]::UtcNow -lt $deadline) {
        $state = Get-FixtureState
        if ($state.RestartCount -gt $ExpectedRestarts) {
            & docker logs --tail 250 $FixtureName
            throw 'A fresh or deliberately restarted fixture restarted more times than expected.'
        }
        if ($state.RestartCount -eq $ExpectedRestarts -and $state.State.Health.Status -eq 'healthy') {
            return $state
        }
        if ($state.State.Status -eq 'exited' -and $state.RestartCount -ge 3) {
            break
        }
        Start-Sleep -Seconds 2
    }
    & docker logs --tail 160 $FixtureName
    throw 'Fixture container did not become healthy with the expected restart count.'
}

function Invoke-FixtureDolt {
    param([string]$Sql)
    return Invoke-FixtureDocker @('exec',$FixtureName,'/usr/local/bin/dolt','--host','127.0.0.1','--port','3306','--no-tls','sql','-q',$Sql,'-r','csv')
}

try {
    $existing = @(& docker ps -a -q --filter "name=^/$FixtureName$")
    if ($LASTEXITCODE -ne 0 -or $existing.Count) { throw 'Fixture container name is already in use.' }
    $existing = @(& docker volume ls -q --filter "name=^$volume$")
    if ($LASTEXITCODE -ne 0 -or $existing.Count) { throw 'Fixture volume name is already in use.' }
    $null = Invoke-FixtureDocker @('volume','create','--label','qbrain.test=combined-container',$volume)
    $volumeOwned = $true

    $arguments = @('run','--detach','--init','--name',$FixtureName,'--restart','on-failure:3',
        '--label','qbrain.test=combined-container','--publish','127.0.0.1::7147',
        '--mount',"type=volume,source=$volume,target=/data",
        '--env','Embedding__AutoDownload=false',
        '--env','Mcp__Workspaces__0__WorkspacePath=/workspace','--env','Mcp__Workspaces__0__Name=combined-container-fixture',
        '--env','Mcp__Workspaces__0__IsPrimary=true',
        '--env','Mcp__Workspaces__0__IsEnabled=true',
        '--health-interval','3s','--health-timeout','6s')
    $null = Invoke-FixtureDocker ($arguments + @('--env','Mcp__Database__Provider=sqlite',$Image))
    $containerExists = $true
    $state = Wait-FixtureHealth
    if ($state.NetworkSettings.Ports.'3306/tcp' -or -not $state.NetworkSettings.Ports.'7147/tcp') {
        throw 'The fixture did not publish only QBrain HTTP.'
    }
    $tcp = (Invoke-FixtureDocker @('exec',$FixtureName,'/usr/bin/cat','/proc/net/tcp')) -join [char]10
    if ($tcp -notmatch '(?i)0100007F:0CEA\s+\S+\s+0A' -or $tcp -match '(?i)00000000:0CEA\s+\S+\s+0A') {
        throw 'Dolt SQL is not bound exclusively to IPv4 loopback.'
    }
    $projection = (Invoke-FixtureDocker @('exec',$FixtureName,'/usr/bin/cat','/data/qbrain-config/appsettings.json')) -join [char]10
    $projectionJson = $projection | ConvertFrom-Json -AsHashtable
    if ($projectionJson.Count -eq 0) { throw 'The first startup did not write its workspace projection.' }
    $completed.Add('Cold start wrote the workspace projection with zero restarts')
    $workspaceCheck = (Invoke-FixtureDocker @(
        'exec',$FixtureName,'/usr/share/powershell/pwsh','-NoProfile','-NonInteractive',
        '-File','/app/container/Test-QBrainContainerWorkspace.ps1'
    )) -join [char]10
    if ($workspaceCheck -notmatch '^Enabled workspaces verified: [1-9][0-9]*$') {
        throw 'The container did not verify its enabled workspaces over its own loopback interface.'
    }
    $completed.Add($workspaceCheck)
    $completed.Add('QBrain and Dolt ready with Dolt SQL bound to loopback')
    $null = Invoke-FixtureDolt "CREATE DATABASE container_qbrain; CREATE DATABASE container_fixture; CREATE TABLE container_fixture.package_witness (id INT PRIMARY KEY, value VARCHAR(40)); INSERT INTO container_fixture.package_witness VALUES (31, 'authored-fixture');"

    $pidText = @(Invoke-FixtureDocker @('exec',$FixtureName,'/usr/bin/pgrep','-o','-x','dolt'))[0]
    if ($pidText -notmatch '^\d+$') { throw 'Could not identify the Dolt fixture process.' }
    $null = Invoke-FixtureDocker @('exec',$FixtureName,'/usr/bin/kill','-KILL',$pidText)
    $state = Wait-FixtureHealth -ExpectedRestarts 1
    $completed.Add('Container restarted and both services recovered after Dolt was killed')

    $pidText = @(Invoke-FixtureDocker @('exec',$FixtureName,'/usr/bin/pgrep','-f','^/app/QBrainAi.Support.Mcp$'))[0]
    if ($pidText -notmatch '^\d+$') { throw 'Could not identify the QBrain fixture process.' }
    $previousRestarts = $state.RestartCount
    $null = Invoke-FixtureDocker @('exec',$FixtureName,'/usr/bin/kill','-KILL',$pidText)
    $state = Wait-FixtureHealth -ExpectedRestarts ($previousRestarts + 1)
    $completed.Add('Container restarted and both services recovered after QBrain was killed')

    $null = Invoke-FixtureDocker @('stop','--time','30',$FixtureName)
    $state = Get-FixtureState
    if ($state.State.ExitCode -ne 0) { throw 'The supervisor did not shut down cleanly.' }
    $null = Invoke-FixtureDocker @('rm',$FixtureName)
    $containerExists = $false
    $doltConnection = 'Server=127.0.0.1;Port=3306;User Id=root;Database=container_qbrain;SslMode=None;AllowPublicKeyRetrieval=true'
    $null = Invoke-FixtureDocker ($arguments + @('--env','Mcp__Database__Provider=dolt','--env',"Mcp__Database__Dolt__ConnectionString=$doltConnection",$Image))
    $containerExists = $true
    $state = Wait-FixtureHealth
    $rows = @(Invoke-FixtureDolt 'SELECT id, value FROM container_fixture.package_witness')
    if ('31,authored-fixture' -notin $rows) { throw 'The authored data was lost on container replacement.' }
    $historyQuery = 'SELECT MigrationId FROM container_qbrain.__EFMigrationsHistory ORDER BY MigrationId'
    $history = @(Invoke-FixtureDolt $historyQuery)
    if ($history.Count -lt 2 -or $history[0] -ne 'MigrationId') {
        throw 'QBrain did not apply its migrations to the in-container Dolt database.'
    }

    $previousContainer = $state.Id
    $null = Invoke-FixtureDocker @('stop','--time','30',$FixtureName)
    $null = Invoke-FixtureDocker @('rm',$FixtureName)
    $containerExists = $false
    $null = Invoke-FixtureDocker ($arguments + @('--env','Mcp__Database__Provider=dolt','--env',"Mcp__Database__Dolt__ConnectionString=$doltConnection",$Image))
    $containerExists = $true
    $state = Wait-FixtureHealth
    $reopenedHistory = @(Invoke-FixtureDolt $historyQuery)
    $reopenedRows = @(Invoke-FixtureDolt 'SELECT id, value FROM container_fixture.package_witness')
    if ($state.Id -eq $previousContainer -or (Compare-Object $history $reopenedHistory) -or '31,authored-fixture' -notin $reopenedRows) {
        throw 'The replacement did not reopen the exact persisted QBrain and Dolt state.'
    }
    $completed.Add('Volume retained known data and QBrain migrated the Dolt fixture on replacement')
    [pscustomobject]@{ ImageId = $state.Image; HostName = [Environment]::MachineName; Checks = $completed.ToArray() } | ConvertTo-Json -Depth 4
} finally {
    if ($containerExists) { $null = Invoke-FixtureDocker @('rm','-f',$FixtureName) }
    if ($volumeOwned) { $null = Invoke-FixtureDocker @('volume','rm',$volume) }
}
