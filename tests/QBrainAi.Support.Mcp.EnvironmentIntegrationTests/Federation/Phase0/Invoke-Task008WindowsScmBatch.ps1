<#
.SYNOPSIS
Collects Task 008 native Windows SCM, SQL and retained-file observations in a separate operator session.
.DESCRIPTION
Validates the reviewed revision and pinned fixture binaries. Runs the finite LocalService probe first.
If that probe passes, provisions the exact H/A/B peers, exercises the existing SCM commands and independently
reads their SQL rows, refs, listener ownership, and files. Publishes credential-free evidence outside the
private runtime roots. The operator starts this script from an already authorized administrator session.
.PARAMETER SourceCommit
Exact full source commit containing the reviewed collector and receipt binding.
.PARAMETER CleanId
Unused 12-character lowercase hexadecimal run ID for the finite probe.
.PARAMETER SqlId
Distinct unused 12-character lowercase hexadecimal run ID for three SQL peers.
.PARAMETER MySqlConnectorPath
Absolute regular path to MySqlConnector.dll from the pinned MySqlConnector 2.6.2 package.
.PARAMETER ReceiptPath
Absolute unused JSON output in an existing standard-readable directory outside the native runtime roots.
.NOTES
2026-11-27: TASK-FEDPH0-008; TR-MCP-NUKE-019, TEST-MCP-NUKE-019,
ac-Task008ValidatesNativeReceiptWithoutElevation; TR-MCP-FEDERATION-013, TEST-MCP-234.
The historical retired run remains evidence-only. This entry point acquires fresh native observations.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidatePattern('\A[a-f0-9]{40}\z')][string] $SourceCommit,
    [Parameter(Mandatory)][ValidatePattern('\A[a-f0-9]{12}\z')][string] $CleanId,
    [Parameter(Mandatory)][ValidatePattern('\A[a-f0-9]{12}\z')][string] $SqlId,
    [Parameter(Mandatory)][string] $MySqlConnectorPath,
    [Parameter(Mandatory)][string] $ReceiptPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Task008WindowsScmObservation.ps1"

function Assert-Task008FreeSpace {
    <#
    .SYNOPSIS
    Rejects staging that would take F below the operator's existing 10 GB free-space floor.
    #>
    param([long] $StageBytes)
    $free = (Get-PSDrive F).Free
    if ($free - $StageBytes -lt 10000000000) { throw 'F: below the operator floor after projected Task 008 staging.' }
    return $free
}

function Invoke-Task008ScmOperation {
    <#
    .SYNOPSIS
    Runs one reviewed operation on the current exact SQL fixture and parses its single output.
    #>
    param([string] $Operation, [string] $Suffix = 'H', [string] $Ports)
    $argsForOperation = @{RunId=$SqlId; Operation=$Operation; Peer=$Suffix; NativeAcquisition=$true; Confirm=$false}
    if ($Ports) { $argsForOperation.Ports = $Ports }
    return (& "$PSScriptRoot/Invoke-Task008WindowsScmSql.ps1" @argsForOperation | ConvertFrom-Json -AsHashtable -DateKind String)
}

function Open-Task008SqlConnection {
    <#
    .SYNOPSIS
    Opens only the run-owned loopback connection. The fixture secret is read into memory and never printed.
    #>
    param($Peer, [switch] $ServerOnly)
    $xml = [xml][IO.File]::ReadAllText("$($Peer.Tools)/$($Peer.Service).xml")
    $backend = @($xml.service.env | Where-Object name -CEQ 'DOLT_ROOT_PASSWORD')
    if ($backend.Count -ne 1) { throw 'Expected one private SQL fixture credential.' }
    $builder = [MySqlConnector.MySqlConnectionStringBuilder]::new()
    $builder.Server = '127.0.0.1'
    $builder.Port = $Peer.Port
    $builder.UserID = 'root'
    $builder.Password = $backend[0].value
    $builder.Pooling = $false
    $builder.SslMode = 'None'
    $builder.ConnectionTimeout = 5
    if (-not $ServerOnly) { $builder.Database = $Peer.Database }
    $connection = [MySqlConnector.MySqlConnection]::new($builder.ConnectionString)
    try {
        $connection.Open()
        return $connection
    } catch {
        $connection.Dispose()
        throw "Could not open the private loopback database for $($Peer.Name)."
    }
}

function Invoke-Task008Scalar {
    <#
    .SYNOPSIS
    Executes a fixed fixture SQL statement without surfacing connection or query internals on error.
    #>
    param($Connection, [string] $Statement)
    $command = $Connection.CreateCommand()
    try {
        $command.CommandText = $Statement
        return $command.ExecuteScalar()
    } catch {
        throw 'Task 008 SQL statement failed on the private fixture.'
    } finally {
        $command.Dispose()
    }
}

function Get-Task008OnlineStore {
    <#
    .SYNOPSIS
    Captures the SQL reader's observed database, exact marker row and unpublished ref.
    #>
    param($Peer)
    $connection = Open-Task008SqlConnection -Peer $Peer
    try {
        [ordered]@{
            readPath = 'online'
            database = Invoke-Task008Scalar -Connection $connection -Statement 'SELECT DATABASE()'
            marker = Invoke-Task008Scalar -Connection $connection -Statement 'SELECT marker FROM evidence WHERE id=1'
            refName = 'retained_fixture'
            refHash = Invoke-Task008Scalar -Connection $connection -Statement "SELECT DOLT_HASHOF('retained_fixture')"
        }
    } finally {
        $connection.Dispose()
    }
}

function Get-Task008OfflineStore {
    <#
    .SYNOPSIS
    Reopens the exact retained Dolt store after independently confirming SCM and listener state.
    #>
    param($Peer)
    $start = [Diagnostics.ProcessStartInfo]::new("$($Peer.Tools)/dolt.exe")
    $start.WorkingDirectory = "$($Peer.Root)/store/$($Peer.Database)"
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.CreateNoWindow = $true
    $start.Environment['DOLT_ROOT_PATH'] = "$($Peer.Root)/profile"
    # 2026-11-27: TASK-FEDPH0-008, FR-MCP-186/ac-RealHostAcceptanceMatrix,
    # TR-MCP-FEDERATION-013, TEST-MCP-234. The offline reader must not spawn
    # a same-image Dolt send-metrics process during native teardown.
    $start.Environment['DOLT_DISABLE_EVENT_FLUSH'] = '1'
    foreach ($argument in @('sql','-r','csv','-q',"SELECT DATABASE(), marker, DOLT_HASHOF('retained_fixture') FROM evidence WHERE id=1")) {
        $start.ArgumentList.Add($argument)
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(20000)) {
            $process.Kill()
            [void]$process.WaitForExit(10000)
            throw 'Timed out reading the stopped exact native fixture.'
        }
        [void]$stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0) { throw 'Dolt could not read the stopped exact native fixture.' }
        $lines = @($stdout.GetAwaiter().GetResult() -split '\r?\n' | Where-Object { $_ })
        if ($lines.Count -ne 2) { throw 'Expected one row from the stopped exact native fixture.' }
        $fields = @($lines[1].Split(','))
        if ($fields.Count -ne 3) { throw 'Expected database, marker and unpublished ref from the stopped fixture.' }
        [ordered]@{readPath='offline'; database=$fields[0]; marker=$fields[1]; refName='retained_fixture'; refHash=$fields[2]}
    } finally {
        $process.Dispose()
    }
}

function Initialize-Task008Store {
    <#
    .SYNOPSIS
    Seeds the original row and unpublished ref in one fresh disposable Dolt database.
    #>
    param($Peer)
    $server = Open-Task008SqlConnection -Peer $Peer -ServerOnly
    try { [void](Invoke-Task008Scalar -Connection $server -Statement "CREATE DATABASE $($Peer.Database)") }
    finally { $server.Dispose() }
    $connection = Open-Task008SqlConnection -Peer $Peer
    try {
        [void](Invoke-Task008Scalar -Connection $connection -Statement 'CREATE TABLE evidence (id INT PRIMARY KEY, marker VARCHAR(32) NOT NULL)')
        $insert = $connection.CreateCommand()
        try {
            $insert.CommandText = 'INSERT INTO evidence VALUES (1,@marker)'
            [void]$insert.Parameters.AddWithValue('@marker', "$SqlId-$($Peer.Suffix)")
            if ($insert.ExecuteNonQuery() -ne 1) { throw 'Expected one deterministic fixture row.' }
        } catch {
            throw "Could not insert the exact fixture marker for $($Peer.Name)."
        } finally {
            $insert.Dispose()
        }
        [void](Invoke-Task008Scalar -Connection $connection -Statement "CALL DOLT_ADD('.')")
        [void](Invoke-Task008Scalar -Connection $connection -Statement "CALL DOLT_COMMIT('--author','Task008 <task008@localhost>','-m','Task008 owned seed')")
        $main = Invoke-Task008Scalar -Connection $connection -Statement "SELECT DOLT_HASHOF('HEAD')"
        [void](Invoke-Task008Scalar -Connection $connection -Statement "CALL DOLT_CHECKOUT('-b','retained_fixture')")
        [void](Invoke-Task008Scalar -Connection $connection -Statement 'CREATE TABLE retained_note (id INT PRIMARY KEY)')
        [void](Invoke-Task008Scalar -Connection $connection -Statement "CALL DOLT_ADD('.')")
        [void](Invoke-Task008Scalar -Connection $connection -Statement "CALL DOLT_COMMIT('--author','Task008 <task008@localhost>','-m','Task008 unpublished local ref')")
        $unpublished = Invoke-Task008Scalar -Connection $connection -Statement "SELECT DOLT_HASHOF('HEAD')"
        if ($main -ceq $unpublished -or $main -cnotmatch '\A[0-9a-v]{32}\z' -or $unpublished -cnotmatch '\A[0-9a-v]{32}\z') {
            throw 'Expected distinct native main and unpublished refs.'
        }
        [void](Invoke-Task008Scalar -Connection $connection -Statement "CALL DOLT_CHECKOUT('main')")
    } finally {
        $connection.Dispose()
    }

    $seed = Get-Task008OnlineStore -Peer $Peer
    if ($seed.marker -cne "$SqlId-$($Peer.Suffix)" -or $seed.refHash -cne $unpublished) {
        throw "Independent live seed readback mismatch for $($Peer.Name)."
    }
    [IO.File]::WriteAllText("$($Peer.Root)/seed-observation.json", ($seed | ConvertTo-Json -Compress))
    [IO.File]::Copy("$($Peer.Root)/logs/$($Peer.Service).out.log", "$($Peer.Root)/initial-dolt-output.log")
    return $seed
}

function Get-Task008PortObservation {
    <#
    .SYNOPSIS
    Queries the leased port independently even when the exact service has no running process.
    #>
    param($Peer)
    Get-NetTCPConnection -State Listen -ErrorAction Stop | Where-Object LocalPort -EQ $Peer.Port |
        ForEach-Object { [ordered]@{address=$_.LocalAddress; port=[int]$_.LocalPort; processId=[int]$_.OwningProcess} }
}

function Get-Task008Snapshot {
    <#
    .SYNOPSIS
    Combines independent SCM, SQL, exact-port and file readbacks for the requested lifecycle checkpoint.
    #>
    param($Peer, [string] $Point, $OperationReceipt)
    $state = Invoke-Task008ScmOperation -Operation Read -Suffix $Peer.Suffix
    $listeners = @(Get-Task008PortObservation -Peer $Peer)
    $running = $state.state -ceq 'Running'
    if ($running) {
        if (-not $state.ready -or $state.childCount -ne 1 -or $state.wrapperCount -ne $state.wrappers.Count -or
                $listeners.Count -ne 1 -or $listeners[0].processId -ne $state.child.pid -or $listeners[0].address -cne '127.0.0.1') {
            throw "Incomplete running SCM or listener observation for $($Peer.Name)."
        }
        $store = Get-Task008OnlineStore -Peer $Peer
    } else {
        if ($state.state -cnotin @('Stopped','Absent') -or $state.childCount -ne 0 -or $state.wrapperCount -ne 0 -or $listeners.Count -ne 0) {
            throw "Residual SCM image or port owner for $($Peer.Name)."
        }
        $store = Get-Task008OfflineStore -Peer $Peer
    }

    [ordered]@{
        point=$Point; service=$Peer.Service; registered=$state.registered; state=$state.state; scmPid=$state.scmPid
        wrappers=@($state.wrappers)
        children=@($state.child | Where-Object { $null -ne $_ })
        listeners=$listeners
        eventSourceAbsent=@(Get-ProbeEventSource -Name $Peer.Service).Count -eq 0
        store=$store
        artifacts=[ordered]@{
            'seed-observation.json'=(Get-FileHash -LiteralPath "$($Peer.Root)/seed-observation.json" -Algorithm SHA256).Hash
            'initial-dolt-output.log'=(Get-FileHash -LiteralPath "$($Peer.Root)/initial-dolt-output.log" -Algorithm SHA256).Hash
        }
        unrelated=Invoke-Task008ScmOperation -Operation Unrelated -Suffix $Peer.Suffix
        stopElapsedMs=if ($Point -ceq 'stop') { $OperationReceipt.elapsed }
        forcedTermination=if ($Point -ceq 'stop') { $OperationReceipt.forced } else { $false }
        recoveryElapsedMs=if ($Point -clike 'recover-*') { $OperationReceipt.elapsed }
        failedChild=if ($Point -clike 'recover-*') { $OperationReceipt.failedChild }
    }
}

function Write-Task008Receipt {
    <#
    .SYNOPSIS
    Writes one new credential-free receipt without replacing an existing file.
    #>
    param([string] $Path, $Document)
    $data = [Text.Encoding]::UTF8.GetBytes(($Document | ConvertTo-Json -Depth 30))
    $file = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $file.Write($data, 0, $data.Length) }
    finally { $file.Dispose() }
}

if (-not $IsWindows -or [Environment]::MachineName -cne 'PAYTON-LEGION2') { throw 'Task 008 acquisition is scoped to PAYTON-LEGION2.' }
if ($CleanId -ceq $SqlId) { throw 'Use two distinct fresh fixture identities.' }
if (-not [IO.Path]::IsPathFullyQualified($ReceiptPath) -or [IO.Path]::GetExtension($ReceiptPath) -cne '.json' -or
        -not [IO.Path]::IsPathFullyQualified($MySqlConnectorPath)) { throw 'Supply absolute fixture DLL and JSON receipt paths.' }
$receiptFull = [IO.Path]::GetFullPath($ReceiptPath)
$runtimeRoot = 'F:/CodexArtifacts/McpServer/task008-windows-native/TestResults'
$historicalRoot = 'E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527'
$parent = Get-Item -LiteralPath ([IO.Path]::GetDirectoryName($receiptFull))
if (-not $parent.PSIsContainer -or (Test-Path -LiteralPath $receiptFull) -or (Test-Path -LiteralPath "$receiptFull.failure.json")) {
    throw 'Use an existing standard-readable output directory and an unused Task 008 JSON filename.'
}
$nativeBase = [IO.Path]::GetFullPath((Split-Path -Parent $runtimeRoot))
$historyBase = [IO.Path]::GetFullPath($historicalRoot)
for ($ancestor = $parent; $null -ne $ancestor; $ancestor = $ancestor.Parent) {
    if ($ancestor.FullName -in @($nativeBase,$historyBase) -or ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Publish the receipt outside protected or reparse-point fixture roots.'
    }
}
$checkout = (& git.exe -C $PSScriptRoot rev-parse --show-toplevel).Trim()
if ($LASTEXITCODE -ne 0 -or -not $checkout) { throw 'Could not identify the approved Task 008 checkout.' }
$head = (& git.exe -C $checkout rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $head -cne $SourceCommit) { throw 'The Task 008 native collector checkout does not match SourceCommit.' }
$sourceChanges = @(& git.exe -C $checkout status --porcelain -- 'tests/QBrainAi.Support.Mcp.EnvironmentIntegrationTests/Federation/Phase0/*Task008WindowsScm*.ps1')
if ($LASTEXITCODE -ne 0 -or $sourceChanges.Count -ne 0) { throw 'Native Task 008 acquisition scripts must match the reviewed commit.' }
$connector = Get-Item -LiteralPath $MySqlConnectorPath
if ($connector.PSIsContainer -or $connector.Name -cne 'MySqlConnector.dll' -or
        ($connector.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $connector.VersionInfo.ProductVersion -notmatch '\A2\.6\.2(?:\.|\+|\z)') {
    throw 'Supply the pinned MySqlConnector 2.6.2 assembly from a regular fixture package path.'
}
$winSource = "$historicalRoot/pins/WinSW-2.14.0-x64.exe"
$doltSource = 'E:/CodexArtifacts/McpServer/task001-b6-native-20261126T194352-r4/TestResults/dolt-test-instances/runtime/dolt-windows-amd64/bin/dolt.exe'
$peerBytes = (Get-Item -LiteralPath $winSource).Length + (Get-Item -LiteralPath $doltSource).Length
$beforeFree = Assert-Task008FreeSpace -StageBytes (4 * $peerBytes)
$cleanPlan = & "$PSScriptRoot/Invoke-Task008WindowsScmCleanExit.ps1" -RunId $CleanId -NativeAcquisition -WhatIf | ConvertFrom-Json
$sqlPlan = & "$PSScriptRoot/Invoke-Task008WindowsScmSql.ps1" -RunId $SqlId -NativeAcquisition -Operation Initialize -Ports '53101,53102,53103' -WhatIf | ConvertFrom-Json
$trace = [ordered]@{
    cleanRun=$CleanId; sqlRun=$SqlId; revision=$head; host=[Environment]::MachineName; binarySha256=$cleanPlan.winSwSha256
    startedAt=[DateTimeOffset]::Now.ToString('O'); finishedAt=$null; checkout=$checkout; plannedBytes=(4 * $peerBytes)
    freeBytesBefore=$beforeFree; freeBytesBeforeSql=$null; connectorSha256=(Get-FileHash -LiteralPath $connector.FullName -Algorithm SHA256).Hash
    cleanExit=$null; registration=$null; fixture=$null; peers=@(); cleanup=@(); acquisitionStage='preflight'
    cleanPreview=$cleanPlan; sqlPreview=$sqlPlan
}
if (-not $PSCmdlet.ShouldProcess($receiptFull, "Collect native Task 008 SCM and SQL observations for $CleanId and $SqlId")) {
    $trace | ConvertTo-Json -Depth 12
    return
}

$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Start this separate native proof in the operator-authorized administrator session.'
}
[void][Reflection.Assembly]::LoadFrom($connector.FullName)
for ($ancestor = [IO.DirectoryInfo]::new($runtimeRoot); $null -ne $ancestor; $ancestor = $ancestor.Parent) {
    if ($ancestor.Exists -and ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Refusing a reparse ancestor for the exact native fixture root.'
    }
}
if (-not (Test-Path -LiteralPath $runtimeRoot)) { [void](New-Item -ItemType Directory -Path $runtimeRoot) }
$trace.freeBytesBefore = Assert-Task008FreeSpace -StageBytes (4 * $peerBytes)
$oldAcquisition = $env:QBRAIN_PHASE0_TASK008_NATIVE_ACQUISITION
$initialized = $false
$reservations = [Collections.Generic.List[Net.Sockets.TcpListener]]::new()
$peerRows = [Collections.Generic.List[object]]::new()
$fixture = [ordered]@{running=@(); stopped=@(); unrelated=@()}
$completed = $false
try {
    $trace.acquisitionStage = 'clean'
    $env:QBRAIN_PHASE0_TASK008_NATIVE_ACQUISITION = $CleanId
    $trace.cleanExit = & "$PSScriptRoot/Invoke-Task008WindowsScmCleanExit.ps1" -RunId $CleanId -NativeAcquisition -Confirm:$false |
        ConvertFrom-Json -AsHashtable -DateKind String
    $clean = $trace.cleanExit
    if (-not ($clean.qualified -and $clean.childExitedZero -and $clean.unregistered -and $clean.ownedProcessesAbsent -and
        $clean.eventSourceAbsent -and $clean.qualificationImageDrain.state -ceq 'Drained' -and $clean.cleanupImageDrain.state -ceq 'Drained')) {
        throw 'Finite LocalService qualification or cleanup failed before SQL dispatch.'
    }

    $trace.acquisitionStage = 'register'
    $trace.freeBytesBeforeSql = Assert-Task008FreeSpace -StageBytes (3 * $peerBytes)
    $env:QBRAIN_PHASE0_TASK008_NATIVE_ACQUISITION = $SqlId
    $peers = @(foreach ($suffix in 'H','A','B') {
        $lease = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
        $lease.Start()
        $reservations.Add($lease)
        $name = "FED-ATLAS-$suffix"
        [ordered]@{suffix=$suffix; name=$name; service="QBrainDoltPh0$SqlId$suffix"; port=$lease.LocalEndpoint.Port; lease=$lease
            root="$runtimeRoot/$SqlId/$name"; tools="$runtimeRoot/$SqlId/tools/$suffix"; database="task008_$($suffix.ToLowerInvariant())"}
    })
    $trace.registration = Invoke-Task008ScmOperation -Operation Initialize -Ports (($peers | ForEach-Object { $_.port }) -join ',')
    $initialized = $true
    $trace.fixture = $fixture
    $fixture.unrelated += Invoke-Task008ScmOperation -Operation Unrelated

    $trace.acquisitionStage = 'provision'
    foreach ($peer in $peers) {
        $peer.lease.Stop()
        [void](Invoke-Task008ScmOperation -Operation Start -Suffix $peer.suffix)
        $seed = Initialize-Task008Store -Peer $peer
        $state = Invoke-Task008ScmOperation -Operation Read -Suffix $peer.suffix
        $listener = @(Get-Task008PortObservation -Peer $peer)
        if (-not $state.ready -or $listener.Count -ne 1 -or $listener[0].processId -ne $state.child.pid) {
            throw "Independent provisioned listener mismatch for $($peer.name)."
        }
        $fixture.running += [ordered]@{name=$peer.name; databaseIdentity=$seed.database; root=$peer.root
            address=$listener[0].address; port=$listener[0].port; processId=$state.child.pid; isRunning=$state.ready; productionEnrolled=$false}
        $peerRows.Add([ordered]@{suffix=$peer.suffix; port=$peer.port; seed=$seed; observations=@()})
    }
    $fixture.unrelated += Invoke-Task008ScmOperation -Operation Unrelated
    $trace.peers = $peerRows
    for ($index = 0; $index -lt $peers.Count; $index++) {
        $peer = $peers[$index]
        $stop = Invoke-Task008ScmOperation -Operation Stop -Suffix $peer.suffix
        $state = Invoke-Task008ScmOperation -Operation Read -Suffix $peer.suffix
        if ($stop.forced -or $stop.elapsed -lt 0 -or $stop.elapsed -gt 60000 -or $state.state -cne 'Stopped' -or $state.wrapperCount -ne 0 -or
            $state.childCount -ne 0 -or @(Get-Task008PortObservation -Peer $peer).Count -ne 0) {
            throw "Provisioned fixture did not stop naturally for $($peer.name)."
        }
        $row = $fixture.running[$index]
        $fixture.stopped += [ordered]@{name=$row.name; databaseIdentity=$row.databaseIdentity; root=$row.root
            address=$row.address; port=$row.port; processId=$row.processId; isRunning=$false; productionEnrolled=$false}
    }
    $fixture.unrelated += Invoke-Task008ScmOperation -Operation Unrelated

    $trace.acquisitionStage = 'lifecycle'
    for ($index = 0; $index -lt $peers.Count; $index++) {
        $peer = $peers[$index]
        $row = $peerRows[$index]
        $row.observations += Get-Task008Snapshot -Peer $peer -Point baseline
        foreach ($point in 'start','stop','start','recover-1','recover-2','recover-3','stop','unregister') {
            $operation = if ($point -clike 'recover-*') { 'Recover' } else { $point }
            $operationReceipt = Invoke-Task008ScmOperation -Operation $operation -Suffix $peer.suffix
            $row.observations += Get-Task008Snapshot -Peer $peer -Point $point -OperationReceipt $operationReceipt
        }
    }
    $completed = $true
} finally {
    foreach ($reservation in $reservations) { $reservation.Stop() }
    if ($initialized) {
        $trace.cleanup = @(foreach ($peer in $peers) {
            try {
                $final = Invoke-Task008ScmOperation -Operation Unregister -Suffix $peer.suffix
                $active = @(Get-Task008PortObservation -Peer $peer)
                if ($final.state -cne 'Absent' -or -not $final.eventSourceAbsent -or $final.wrapperCount -ne 0 -or
                    $final.childCount -ne 0 -or $active.Count -ne 0) { $completed = $false }
                [ordered]@{service=$peer.service; state=$final; listeners=$active}
            } catch {
                $completed = $false
                [ordered]@{service=$peer.service; diagnostic=$_.Exception.GetType().Name}
            }
        })
    }
    $env:QBRAIN_PHASE0_TASK008_NATIVE_ACQUISITION = $oldAcquisition
    $trace.finishedAt = [DateTimeOffset]::Now.ToString('O')
    if ($completed) {
        $trace.acquisitionStage = 'completed'
        Write-Task008Receipt -Path $receiptFull -Document $trace
    } else {
        Write-Task008Receipt -Path "$receiptFull.failure.json" -Document $trace
    }
}
if (-not $completed) { throw "Task 008 final cleanup failed. See $receiptFull.failure.json." }
Get-FileHash -LiteralPath $receiptFull -Algorithm SHA256
