#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$RepositoryRoot,[Parameter(Mandatory)][string]$EvidenceRoot,[ValidateSet("port-lost","process-exited","sql-timeout")][string]$Failure,[switch]$InterruptedStart,
    [switch]$ConfirmedCallerLoss,[ValidatePattern('^[a-f0-9]{32}$')][string]$ConfirmedInvocation,[switch]$PrepareOnly,
    [switch]$StopScope,[switch]$PublicHandoffLoss,[switch]$LinuxSupervisorLoss,[switch]$ThreePeerFixture,[switch]$ThreePeerWorkload)

<#
.SYNOPSIS
Measures real public Nuke fixture results against independent process and SQL observations.
.PARAMETER PrepareOnly
Stages fresh default fixture inputs for byte-for-byte verification without running a Nuke or Dolt command.
.NOTES
2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234, ac-StartIsolatedDoltTestInstance, ac-DoltTestInstanceStartupCleansUp.
Stage the store dependency required by the runner and expose the existing staging step to the preparation assertions.
2026-11-27, TR-MCP-NUKE-019, TEST-MCP-NUKE-019, ac-IntegrationRunsWithoutElevation.
Copy the linked SQL connection source at the original relative path so the disposable Nuke project compiles.
.DESCRIPTION
2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234. Feeds the same contract shared by scripted tests.
2026-11-24, ac-DoltTestInstanceStartupCleansUp. Share read-only journal handles with the atomic writer during native failure observations.
2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
Measure Windows known-selector recovery after a registered private caller exits post-Confirm.
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
Correlates the live image, arguments, physical data root, and OS-assigned reservation with each public start.
Retains ordinary bounded failure diagnostics from the actual command's error stream for shared assertions.
2026-12-04, TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix, TR-MCP-FEDERATION-013, TEST-MCP-234.
Stage one native Nuke fixture and observe FED-ATLAS-H/A/B with a separate SQLite project witness.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../../../tools/powershell/federation/DoltTestInstanceProcess.ps1')

function Start-NativeDoltCommand {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Root,[string]$Label,[string]$Script,[string[]]$Arguments,[hashtable]$EnvironmentOverrides)
    if (-not $PSCmdlet.ShouldProcess("$Root $Label",'invoke a disposable native fixture command')) { return }

    $start=[Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
    $start.WorkingDirectory=$Root
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true
    $start.RedirectStandardError=$true
    if ($start.Environment.ContainsKey('ArtifactsPath')) {
        $scope=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Root))).Substring(0,16)
        $start.Environment['ArtifactsPath']=Join-Path $start.Environment['ArtifactsPath'] $scope
    }
    if ($EnvironmentOverrides) {
        foreach ($entry in $EnvironmentOverrides.GetEnumerator()) {
            $start.Environment[$entry.Key] = $entry.Value
        }
    }
    foreach ($word in @('-NoLogo','-NoProfile','-NonInteractive','-File',$Script)+$Arguments) { [void]$start.ArgumentList.Add($word) }
    $child=[Diagnostics.Process]::Start($start)
    [pscustomobject]@{ process=$child; stdout=$child.StandardOutput.ReadToEndAsync(); stderr=$child.StandardError.ReadToEndAsync()
        name=$Label; root=$Root; started=(Get-Date -Format o); watch=[Diagnostics.Stopwatch]::StartNew() }
}

function Receive-NativeDoltCommand {
    param([object]$Invocation)

    try {
        if (-not $Invocation.process.WaitForExit(180000)) { $Invocation.process.Kill(); throw "Fixture command $($Invocation.name) timed out." }
        if (-not [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($Invocation.stdout,$Invocation.stderr),3000)) {
            throw "Fixture command $($Invocation.name) did not close its output."
        }
        $stdout=$Invocation.stdout.GetAwaiter().GetResult()
        $stderr=$Invocation.stderr.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot "$($Invocation.name).stdout.log"),$stdout)
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot "$($Invocation.name).stderr.log"),$stderr)
        $rows=[regex]::Matches($stdout,'(?m)^\{"port":\d+,"processId":\d+\}\r?$')
        [pscustomobject]@{exit=$Invocation.process.ExitCode;root=$Invocation.root;name=$Invocation.name;elapsed=$Invocation.watch.Elapsed
            count=$rows.Count;line=if($rows.Count -eq 1){$rows[0].Value.Trim()}else{''}
            started=$Invocation.started;ended=(Get-Date -Format o);invocationPid=$Invocation.process.Id}
    } finally { $Invocation.process.Dispose() }
}

function Invoke-NativeDoltNuke {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Root,[string]$Label,[string[]]$Arguments)
    if (-not $PSCmdlet.ShouldProcess("$Root $Label",'invoke one public Nuke fixture target')) { return }
    Receive-NativeDoltCommand (Start-NativeDoltCommand -Root $Root -Label $Label -Script (Join-Path $Root 'build.ps1') -Arguments $Arguments)
}

# 2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# The terminal native failure observation reads only original journals in their own directories.
function Get-NativeDoltRecord {
    param([string]$Root,[switch]$PinJournalOrigin)
    $registry=Join-Path $Root 'TestResults/dolt-test-instances'
    if (-not (Test-Path -LiteralPath $registry -PathType Container)) { return }
    if ($PinJournalOrigin -and ((Get-Item -LiteralPath $registry).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The terminal Dolt registry is a reparse point.'
    }
    foreach ($folder in Get-ChildItem -LiteralPath $registry -Directory) {
        $receipt=Join-Path $folder.FullName 'ownership.json'
        if (-not (Test-Path -LiteralPath $receipt -PathType Leaf)) { continue }
        if ($PinJournalOrigin -and (
            ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ((Get-Item -LiteralPath $receipt).Attributes -band [IO.FileAttributes]::ReparsePoint))) {
            throw 'A terminal Dolt journal or its run directory is a reparse point.'
        }
        $record=Read-DoltRunState -Path $receipt
        if ($PinJournalOrigin -and ($folder.Name -cne $record.runId -or $folder.FullName -cne $record.root)) {
            throw 'A terminal Dolt journal does not match the directory that holds it.'
        }
        $record
    }
}

function Get-NativeDoltListener {
    param([int]$Port)
    if ($IsWindows) {
        Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
            ForEach-Object { [pscustomobject]@{address=$_.LocalAddress;pid=[int]$_.OwningProcess} }
    } else {
        & ss -H -ltnp "sport = :$Port" | ForEach-Object {
            $fields=$_ -split '\s+'
            $owner=[regex]::Match($_,'pid=(\d+)')
            [pscustomobject]@{address=($fields[3] -replace ':\d+$','');pid=if($owner.Success){[int]$owner.Groups[1].Value}else{0}}
        }
        if ($LASTEXITCODE -ne 0) { throw 'ss failed to read the selected loopback port.' }
    }
}

function Get-NativeDoltOwner {
    param([int]$Identifier)
    if ($IsWindows) {
        $process=Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$Identifier"
        $owner=Invoke-CimMethod -InputObject $process -MethodName GetOwnerSid
        if ($owner.ReturnValue -ne 0) { throw "Could not read live owner SID for $Identifier." }
        return $owner.Sid
    }
    $status=[IO.File]::ReadAllText("/proc/$Identifier/status")
    $match=[regex]::Match($status,'(?m)^Uid:\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)')
    if (-not $match.Success) { throw "Could not read live UID for $Identifier." }
    return "$($match.Groups[1].Value):$($match.Groups[2].Value):$($match.Groups[3].Value):$($match.Groups[4].Value)"
}

function Get-NativeDoltSql {
    param([object]$Run)
    $previous=[Environment]::GetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH')
    try {
        [Environment]::SetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH','1')
        $answer=@(& $Run.binary --host 127.0.0.1 --port "$($Run.port)" --no-tls sql -q 'SELECT 1 AS ready' -r csv)
        if ($LASTEXITCODE -eq 0 -and ($answer -join "`n") -ceq "ready`n1") { return 1 }
        return 0
    } finally { [Environment]::SetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH',$previous) }
}

function Get-NativeDoltTree {
    param([object]$Run)
    $authority=Read-DoltRunState -Path (Join-Path $Run.root 'worker.json')
    $worker=[int]$authority.id
    $ids=[Collections.Generic.HashSet[int]]::new()
    [void]$ids.Add($worker)
    [void]$ids.Add($Run.processId)
    if ($IsWindows) {
        # 2026-12-04, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
        # CIM retains a parent's numeric PID after it exits. A child must belong to the current generation.
        $parentBirth = @{ $worker = [long]$authority.birth; ([int]$Run.processId) = [long]$Run.birth }
        foreach ($child in @(Get-CimInstance -ClassName Win32_Process -Filter "ParentProcessId=$worker OR ParentProcessId=$($Run.processId)")) {
            $birth = $child.CreationDate.ToUniversalTime().Ticks
            $parent = $parentBirth[[int]$child.ParentProcessId]
            # CIM reports microseconds. Permit equality at that precision.
            if ($birth -ge ($parent - ($parent % 10))) {
                [void]$ids.Add([int]$child.ProcessId)
            }
        }
    } else {
        foreach ($candidate in [IO.Directory]::EnumerateDirectories('/proc')) {
            $id=0
            if (-not [int]::TryParse([IO.Path]::GetFileName($candidate),[ref]$id)) { continue }
            try {
                $stat=[IO.File]::ReadAllText((Join-Path $candidate 'stat'))
                $fields=$stat.Substring($stat.LastIndexOf(') ')+2) -split ' '
                if ($fields[3] -eq "$worker" -and $fields[0] -ne 'Z') { [void]$ids.Add($id) }
            } catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { continue }
        }
    }
    return [int[]]$ids
}

# 2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
# Measures the published child and its supervisor against the exact fixture job.
function Get-NativeDoltWindowsJobObservation {
    param([object]$Run)

    Initialize-DoltContainment
    $worker = Read-DoltRunState -Path (Join-Path $Run.root 'worker.json')
    $job = $supervisor = $child = $null
    try {
        $job = [DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $Run.runId))
        if (-not $job) { return }
        $supervisor = Get-Process -Id $worker.id -ErrorAction Ignore
        $child = Get-Process -Id $Run.processId -ErrorAction Ignore
        [ordered]@{
            supervisorIsMember = $supervisor -and $supervisor.StartTime.ToUniversalTime().Ticks -eq $worker.birth -and
                [DoltTestNativeContainment]::Contains($job,$supervisor.SafeHandle)
            doltIsMember = $child -and $child.StartTime.ToUniversalTime().Ticks -eq $Run.birth -and
                [DoltTestNativeContainment]::Contains($job,$child.SafeHandle)
        }
    } finally {
        if ($child) { $child.Dispose() }
        if ($supervisor) { $supervisor.Dispose() }
        if ($job) { $job.Dispose() }
    }
}

function Get-NativeDoltStartObservation {
    param([object]$Command,[object]$Run,[bool]$HasService)
    $listeners=@(Get-NativeDoltListener -Port $Run.port)
    [ordered]@{exitCode=$Command.exit;port=$Run.port;processId=$Run.processId;root=$Run.root
        address=if($listeners.Count -eq 1){$listeners[0].address}else{''}
        listenerOwners=@($listeners.pid);sqlResult=(Get-NativeDoltSql -Run $Run)
        usedElevation=if($IsWindows){([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)}else{(Get-NativeDoltOwner -Identifier $Run.processId) -match '(^|:)0(:|$)'}
        createdService=$HasService;resultCount=$Command.count;actualOwner=(Get-NativeDoltOwner -Identifier $Run.processId)
        expectedOwner=(Get-NativeDoltOwner -Identifier $PID);result=$Command.line
        windowsJob=if($IsWindows){Get-NativeDoltWindowsJobObservation -Run $Run}}
}

function Get-NativeDoltLaunchObservation {
    param([object]$Run)

    $identifier = [int]$Run.processId
    $process = Get-Process -Id $identifier
    try {
        $birth = Get-DoltProcessBirth -Instance $process
        if ($birth -ne $Run.birth -or $process.HasExited) { throw "Dolt process $identifier changed before observation." }
        if ($IsWindows) {
            $live = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$identifier"
            if (-not $live -or -not $live.ExecutablePath -or $live.ExecutablePath -ne $process.Path) {
                throw "Could not identify the live Dolt image for $identifier."
            }
            # The runner quotes the absolute data path. Match the live Windows argument tail, including paths with spaces.
            $tail = [regex]::Match($live.CommandLine, ' --host 127\.0\.0\.1 --port (?<port>[0-9]+) --data-dir "(?<data>[^"\r\n]+)"\z')
            if (-not $tail.Success) { throw "Could not identify the live Dolt launch arguments for $identifier." }
            $launchPort = [int]$tail.Groups['port'].Value
            $dataPath = $tail.Groups['data'].Value
            $imagePath = $live.ExecutablePath
            $imageReadPath = $imagePath
        } else {
            $imageReadPath = "/proc/$identifier/exe"
            $imagePath = [IO.File]::ResolveLinkTarget($imageReadPath,$true).FullName
            $actual = [IO.File]::ReadAllText("/proc/$identifier/cmdline").TrimEnd([char]0) -split '\x00'
            $portIndex = [array]::IndexOf($actual,'--port')
            $directoryIndex = [array]::IndexOf($actual,'--data-dir')
            if ($portIndex -lt 0 -or $directoryIndex -lt 0 -or $actual.Count -le ([Math]::Max($portIndex,$directoryIndex) + 1)) {
                throw "Could not identify the live Dolt launch arguments for $identifier."
            }
            $launchPort = [int]$actual[$portIndex+1]
            $dataPath = $actual[$directoryIndex+1]
            if ([IO.Directory]::ResolveLinkTarget("/proc/$identifier/cwd",$true).FullName -cne $dataPath) {
                throw "Dolt process $identifier has a different physical working directory."
            }
        }

        if (-not [IO.Path]::IsPathFullyQualified($dataPath)) { throw "Dolt process $identifier has no absolute data directory." }
        $directory = Get-Item -LiteralPath $dataPath
        for ($component = $directory; $component; $component = $component.Parent) {
            if ($component -isnot [IO.DirectoryInfo] -or ($component.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Dolt process $identifier has a linked or invalid data directory."
            }
        }
        $imageHash = (Get-FileHash -LiteralPath $imageReadPath -Algorithm SHA256).Hash
        if ($process.HasExited -or (Get-DoltProcessBirth -Instance $process) -ne $birth) {
            throw "Dolt process $identifier changed during observation."
        }

        $allocation = $Run.allocation
        if (-not $allocation) { throw "Dolt process $identifier has no recorded allocation observation." }
        [ordered]@{
            provenance=[ordered]@{processId=$identifier;imageSha256=$imageHash;allocationAddress=$allocation.address
                requestedPort=$allocation.requestedPort;assignedPort=$allocation.assignedPort;launchPort=$launchPort}
            dataDirectory=[ordered]@{processId=$identifier;exists=$directory.Exists;resolvedPath=$directory.FullName}
            imagePath=$imagePath;observedBirth=$birth
        }
    } finally { $process.Dispose() }
}

function Get-NativeDoltPublicDiagnostic {
    param([string]$Path)

    $stderr = [regex]::Replace([IO.File]::ReadAllText($Path),'\x1b\[[0-9;]*m','')
    # Host framing may wrap the rendered exception message. The preceding source excerpt has a numbered prefix.
    $messages = [regex]::Matches($stderr,'(?m)^[ \t]*\| (Dolt test startup failed after bounded retries\.[^\r\n]*(?:\r?\n[ \t]*\| [^\r\n]*)*)')
    if ($messages.Count -eq 1) {
        return [regex]::Replace($messages[0].Groups[1].Value,'\r?\n[ \t]*\| ',' ')
    }
}

function Get-NativeDoltStopObservation {
    param([object]$Command,[object]$Run,[int[]]$Before,[object]$Sibling)
    if ($Command.exit -eq 0 -and ($Command.count -ne 1 -or
        ($Command.line | ConvertFrom-Json).processId -ne $Run.processId -or ($Command.line | ConvertFrom-Json).port -ne $Run.port)) {
        throw 'Successful public stop did not return the selected numeric receipt.'
    }
    $active=@($Before | Where-Object { Get-Process -Id $_ -ErrorAction Ignore })
    [ordered]@{exitCode=$Command.exit;selectedProcessId=$Run.processId;ownedBefore=$Before
        exitedProcessIds=@($Before | Where-Object { $_ -notin $active });aliveOwnedAfter=$active
        selectedListenerGone=@(Get-NativeDoltListener -Port $Run.port).Count -eq 0
        siblingSqlResult=(Get-NativeDoltSql -Run $Sibling);retainedData=(Test-Path -LiteralPath (Join-Path $Run.root 'data') -PathType Container)
        retainedLogs=(Test-Path -LiteralPath (Join-Path $Run.root 'server.log') -PathType Leaf)}
}


function Get-NativeDoltFailureObservation {
    param([object]$Command,[object[]]$Runs,[object]$Sibling)
    $alive=@(foreach($row in $Runs) {
        if ($row.processId -and (Get-Process -Id $row.processId -ErrorAction Ignore)) { $row.processId }
        $authorityPath=Join-Path $row.root 'worker.json'
        if (Test-Path -LiteralPath $authorityPath) {
            $supervisor=(Read-DoltRunState -Path $authorityPath).id
            if (Get-Process -Id $supervisor -ErrorAction Ignore) { $supervisor }
        }
    })
    # 2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    # Report even a successful or partially failed invocation, whose last journal has no failure property.
    $lastRun=$Runs | Sort-Object attempt | Select-Object -Last 1
    $failure=if ($lastRun) { $lastRun['failure'] }
    [ordered]@{exitCode=$Command.exit;reason=$failure;attempts=$Runs.Count
        readyRecordPublished=@($Runs | Where-Object published).Count -gt 0;activeOwnedProcesses=$alive
        retainedLogs=@($Runs | Where-Object {
            (Test-Path -LiteralPath (Join-Path $_.root 'server.log')) -or
            (Test-Path -LiteralPath (Join-Path $_.root 'worker-exit.txt')) -or
            (Test-Path -LiteralPath (Join-Path $_.root 'worker-error.txt'))
        }).Count -eq $Runs.Count
        siblingSqlResult=(Get-NativeDoltSql -Run $Sibling)
        retainedData=@($Runs | Where-Object { Test-Path -LiteralPath (Join-Path $_.root 'data') -PathType Container }).Count -eq $Runs.Count
        terminalFailed=@($Runs | Where-Object state -EQ Failed).Count -eq $Runs.Count
        resultCount=$Command.count;elapsed=$Command.elapsed.ToString('c');foreignProcessAlive=[bool](Get-Process -Id $Sibling.processId -ErrorAction Ignore)}
}

function Test-NativeDoltBoundSocket {
    param([int]$ProcessId,[int]$Port)
    try {
        $address='0100007F:{0:X4}' -f $Port
        $line=[IO.File]::ReadLines("/proc/$ProcessId/net/tcp") | Where-Object {$_ -match "^\s*\d+:\s+$address\s+\S+\s+0A\s"} | Select-Object -First 1
        if (-not $line) {return $false}
        $fields=$line.Trim() -split '\s+'
        $target="socket:[$($fields[9])]"
        foreach($fd in [IO.Directory]::EnumerateFileSystemEntries("/proc/$ProcessId/fd")){
            $file=[IO.FileInfo]::new($fd)
            if($file.LinkTarget -ceq $target){return $true}
        }
        return $false
    } catch [IO.FileNotFoundException],[IO.DirectoryNotFoundException],[IO.IOException] { return $false }
}


function Invoke-NativeDoltWindowsDisturbance {
    [CmdletBinding(SupportsShouldProcess)]
    param([object]$Run,[object]$Worker,[string]$Reason,[Collections.Generic.List[IDisposable]]$Holds)

    if (-not $PSCmdlet.ShouldProcess($Run.root,'exercise the exact Windows Dolt child in its disposable job')) { return }
    $identifier=[int]$Worker.processId
    if ($Reason -ceq 'sql-timeout' -and
        -not [DoltTestInstanceWindowsFaultController]::OwnsListener($Run.port,$identifier)) { return }
    $process=Get-Process -Id $identifier -ErrorAction Ignore
    if (-not $process) { return }
    $job=$null
    try {
        if ($process.HasExited -or $process.SafeHandle.IsInvalid -or
            $process.StartTime.ToUniversalTime().Ticks -ne $Worker.processBirth -or
            $process.MainModule.FileName -ine $Run.binary -or
            [DoltTestInstanceWindowsFaultController]::GetOwner($process.SafeHandle) -cne $Run.owner) { return }
        $job=[DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $Run.runId))
        if (-not $job -or -not [DoltTestNativeContainment]::Contains($job,$process.SafeHandle)) { return }
        if ($Reason -ceq 'sql-timeout') {
            $hold=[DoltTestInstanceWindowsFaultController]::Hold($process)
            $Holds.Add($hold)
            $operation='suspend-threads'
        } else {
            $process.Kill()
            $operation='terminate-owned-handle'
        }
        return [ordered]@{runId=$Run.runId;port=$Run.port;processId=$identifier;birth=$Worker.processBirth;operation=$operation;time=(Get-Date -Format o)}
    } finally {
        if ($job) { $job.Dispose() }
        $process.Dispose()
    }
}

function Invoke-NativeDoltDisturbance {
    [CmdletBinding(SupportsShouldProcess)]
    param([object]$Run,[string]$Reason,[Collections.Generic.List[Net.Sockets.TcpListener]]$Listeners,[Collections.Generic.List[IDisposable]]$Holds)

    if (-not $PSCmdlet.ShouldProcess($Run.root,'exercise a real ordinary-user startup failure for this disposable test')) { return }
    if($Reason -ceq 'port-lost'){
        try {
            $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$Run.port)
            if($IsWindows){$listener.Server.ExclusiveAddressUse=$true}
            $listener.Start()
            $Listeners.Add($listener)
            return [ordered]@{runId=$Run.runId;port=$Run.port;controllerPid=$PID;operation='bind';time=(Get-Date -Format o)}
        } catch [Net.Sockets.SocketException] {return}
    }

    $authority=Join-Path $Run.root 'worker.json'
    if (-not (Test-Path -LiteralPath $authority)){return}
    $worker=Read-DoltRunState -Path $authority
    if (-not $worker.processId){return}
    if ($IsWindows){ return Invoke-NativeDoltWindowsDisturbance -Run $Run -Worker $worker -Reason $Reason -Holds $Holds }
    $processId=[int]$worker.processId
    $native=[DoltTestNativeContainment]::OpenPid($processId,0)
    if($native -lt 0){return}
    $handle=[Microsoft.Win32.SafeHandles.SafeFileHandle]::new([IntPtr]$native,$true)
    try {
        $live=Get-DoltLinuxStat -Identifier $processId
        if (-not $live -or $live.birth -ne $worker.processBirth -or $live.parent -ne $worker.id -or
                $live.session -ne $worker.id -or $Run.owner -cne (Get-NativeDoltOwner -Identifier $processId)) {return}
        if ([IO.FileInfo]::new("/proc/$processId/exe").LinkTarget -cne $Run.binary){return}
        if($Reason -ceq 'sql-timeout' -and -not (Test-NativeDoltBoundSocket -ProcessId $processId -Port $Run.port)){return}
        $signal=if($Reason -ceq 'sql-timeout'){19}else{9}
        if ([DoltTestNativeContainment]::SignalPid($handle,$signal,[IntPtr]::Zero,0) -ne 0){return}
        return [ordered]@{runId=$Run.runId;port=$Run.port;processId=$processId;birth=$live.birth;operation=if($signal -eq 19){'SIGSTOP'}else{'SIGKILL'};time=(Get-Date -Format o)}
    } finally {$handle.Dispose()}
}

function Invoke-NativeDoltFailureBinding {
    [CmdletBinding(SupportsShouldProcess)]
    param([string[]]$FixtureRoots,[string[]]$Baseline,[string]$Reason)
    if(-not $IsLinux -and -not $IsWindows){throw 'No native failure control is available on this host.'}
    if(-not $PSCmdlet.ShouldProcess($FixtureRoots[0],"observe exact $Reason failure through public Nuke")){return}
    Initialize-DoltContainment
    if ($IsWindows) {
        Add-Type -Path (Join-Path $PSScriptRoot 'DoltTestInstanceWindowsFaultController.cs') -CompilerOptions '/nullable:enable'
    }
    $holds=[Collections.Generic.List[IDisposable]]::new()
    $listeners=[Collections.Generic.List[Net.Sockets.TcpListener]]::new()
    $actions=[ordered]@{}
    try {
        $command=Invoke-NativeDoltNuke -Root $FixtureRoots[1] -Label 'sibling-start' -Arguments 'StartDoltTestInstance'
        $sibling=Get-NativeDoltRecord -Root $FixtureRoots[1] | Where-Object {$_.state -ceq 'Ready' -and $_.runId -notin $Baseline} | Select-Object -First 1
        if($command.exit -ne 0 -or -not $sibling){throw 'The independent native failure sibling did not start.'}
        $observedOwner=Get-NativeDoltOwner -Identifier $PID
        $invocation=Start-NativeDoltCommand -Root $FixtureRoots[0] -Label "failure-$Reason" -Script (Join-Path $FixtureRoots[0] 'build.ps1') -Arguments 'StartDoltTestInstance'
        while(-not $invocation.process.HasExited -and $invocation.watch.Elapsed.TotalSeconds -lt 120){
            foreach($run in @(Get-NativeDoltRecord -Root $FixtureRoots[0] | Where-Object {$_.state -ceq 'Starting' -and $_.runId -notin $Baseline})){
                if($actions.Contains($run.runId)){continue}
                $effect=Invoke-NativeDoltDisturbance -Run $run -Reason $Reason -Listeners $listeners -Holds $holds
                if($effect){$actions[$run.runId]=$effect}
            }
            Start-Sleep -Milliseconds 5
        }
        $failed=Receive-NativeDoltCommand -Invocation $invocation
        $runs=@(Get-NativeDoltRecord -Root $FixtureRoots[0] -PinJournalOrigin | Where-Object runId -NotIn $Baseline)
        $observation=Get-NativeDoltFailureObservation -Command $failed -Runs $runs -Sibling $sibling
        $foreignAfter=@(foreach($entry in $actions.Values){
            if($Reason -ceq 'port-lost'){
                [ordered]@{port=$entry.port;stillOwnedByController=@(Get-NativeDoltListener -Port $entry.port | Where-Object {$_.pid -eq $PID -and $_.address -ceq '127.0.0.1'}).Count -eq 1}
            }
        })
        $registryRoot=[IO.Path]::GetFullPath((Join-Path $FixtureRoots[0] 'TestResults/dolt-test-instances'))
        $diagnostic = Get-NativeDoltPublicDiagnostic -Path (Join-Path $EvidenceRoot "$($failed.name).stderr.log")
        $summary=[ordered]@{host=[Environment]::MachineName;time=(Get-Date -Format s);command=$failed
            observation=$observation;publicDiagnostic=$diagnostic;retainedRegistryRoot=$registryRoot;observedOwner=$observedOwner
            actions=@($actions.Values);foreignListenersAfter=$foreignAfter
            attempts=@(foreach($run in $runs){
                [ordered]@{run=$run;log=(Get-Content -LiteralPath (Join-Path $run.root 'server.log') -Raw -ErrorAction SilentlyContinue)
                    workerExit=(Get-Content -LiteralPath (Join-Path $run.root 'worker-exit.txt') -Raw -ErrorAction SilentlyContinue)}
            })}
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-failure.json'),($summary | ConvertTo-Json -Depth 10))
    } finally {
        foreach($hold in $holds){$hold.Dispose()}
        foreach($listener in $listeners){$listener.Stop()}
        foreach ($root in $FixtureRoots) {
            foreach ($owned in @(Get-NativeDoltRecord -Root $root | Where-Object { $_.state -eq 'Ready' -and $_.runId -notin $Baseline })) {
                & (Join-Path $root 'tools/powershell/federation/Invoke-DoltTestInstance.ps1') -Operation Stop -RepositoryRoot $root -ProcessId $owned.processId
            }
        }
    }
}


# 2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Reads an exact Linux process identity from the OS, including birth and current owner.
function Get-NativeDoltCallerIdentity {
    param([int]$Identifier)
    $before = Get-DoltLinuxStat -Identifier $Identifier
    if (-not $before -or $before.state -in @('Z','X')) { return }
    $owner = Get-DoltProcessOwner -Identifier $Identifier
    $after = Get-DoltLinuxStat -Identifier $Identifier
    if ($owner -and $after -and $after.state -notin @('Z','X') -and $before.birth -eq $after.birth) {
        [ordered]@{processId=$Identifier;birth=$after.birth;owner=$owner}
    }
}

# 2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Samples a live unpublished registry entry and signals only the verified, distinct public Nuke caller.
function Invoke-NativeDoltCallerInterruption {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Root,[object]$Run,[object]$Launcher)

    $expectedRoot = Join-Path $Root "TestResults/dolt-test-instances/$($Run.runId)"
    if ($Run.schema -ne 2 -or $Run.state -cne 'Starting' -or $Run.published -or $Run.root -cne $expectedRoot -or
        $Run.runId -cnotmatch '^[0-9a-f]{32}$' -or $Run.invocation -cnotmatch '^[0-9a-f]{32}$' -or
        $Run.owner -cne $Launcher.owner -or $Run.processId -le 0 -or $Run.callerId -le 0 -or
        $Run.callerId -eq $Launcher.processId -or $Run.callerId -eq $Run.processId) { return }
    if (-not (Test-NativeDoltBoundSocket -ProcessId $Run.processId -Port $Run.port)) { return }

    $authority = Read-DoltRunState -Path (Join-Path $expectedRoot 'worker.json')
    $supervisor = Get-DoltLinuxStat -Identifier $authority.id
    $dolt = Get-DoltLinuxStat -Identifier $Run.processId
    $doltDirectory = [IO.DirectoryInfo]::new("/proc/$($Run.processId)/cwd").LinkTarget
    if (-not $supervisor -or -not $dolt -or $supervisor.state -in @('Z','X') -or $dolt.state -in @('Z','X') -or
        $supervisor.birth -ne $authority.birth -or $supervisor.session -ne $authority.id -or $authority.owner -cne $Run.owner -or
        $Run.processId -ne $authority.processId -or $Run.birth -ne $authority.processBirth -or
        $dolt.parent -ne $authority.id -or $dolt.session -ne $authority.id -or $dolt.birth -ne $Run.birth -or
        (Get-DoltProcessOwner -Identifier $authority.id) -cne $Run.owner -or
        (Get-DoltProcessOwner -Identifier $Run.processId) -cne $Run.owner -or
        [IO.FileInfo]::new("/proc/$($Run.processId)/exe").LinkTarget -cne $Run.binary -or
        $doltDirectory -cne (Join-Path $expectedRoot 'data')) { return }

    $owned = @(Get-NativeDoltTree -Run $Run | Sort-Object)
    if ($Run.callerId -in $owned -or $Launcher.processId -in $owned) { return }
    $fd = [DoltTestNativeContainment]::OpenPid([int]$Run.callerId,0)
    if ($fd -lt 0) { return }
    $handle = [Microsoft.Win32.SafeHandles.SafeFileHandle]::new([IntPtr]$fd,$true)
    try {
        $caller = Get-NativeDoltCallerIdentity -Identifier $Run.callerId
        if (-not $caller -or $caller.birth -ne $Run.callerBirth -or $caller.owner -cne $Run.owner -or
            [IO.DirectoryInfo]::new("/proc/$($Run.callerId)/cwd").LinkTarget -cne $Root) { return }
        try {
            $argv = [IO.File]::ReadAllText("/proc/$($Run.callerId)/cmdline").Split([char]0)
        } catch [IO.FileNotFoundException],[IO.DirectoryNotFoundException] { return }
        if ($argv.Count -lt 2 -or [IO.Path]::GetFileName($argv[0]) -cnotin @('_build','dotnet') -or
            'StartDoltTestInstance' -cnotin $argv) { return }

        $ancestor = $Run.callerId
        $ancestry = @(for ($hop=0; $hop -lt 16; $hop++) {
            $entry = Get-DoltLinuxStat -Identifier $ancestor
            if (-not $entry -or $entry.parent -le 1) { break }
            $ancestor = $entry.parent
            $identity = Get-NativeDoltCallerIdentity -Identifier $ancestor
            if (-not $identity -or $identity.owner -cne $Launcher.owner) { break }
            $identity
            if ($ancestor -eq $Launcher.processId) { break }
        })
        if (-not $ancestry.Count -or $ancestry[-1].processId -ne $Launcher.processId -or
            $ancestry[-1].birth -ne $Launcher.birth -or $ancestry[-1].owner -cne $Launcher.owner) { return }

        $latest = Read-DoltRunState -Path (Join-Path $expectedRoot 'ownership.json')
        if ($latest.state -cne 'Starting' -or $latest.published -or $latest.runId -cne $Run.runId -or
            $latest.invocation -cne $Run.invocation -or $latest.callerId -ne $Run.callerId -or
            $latest.callerBirth -ne $caller.birth -or $latest.owner -cne $caller.owner -or
            $latest.processId -ne $Run.processId -or $latest.birth -ne $Run.birth -or $latest.port -ne $Run.port -or
            -not (Test-NativeDoltBoundSocket -ProcessId $Run.processId -Port $Run.port)) { return }
        if (-not $PSCmdlet.ShouldProcess("$expectedRoot caller $($caller.processId)",'interrupt only the exact public Nuke Start caller')) { return }
        if ([DoltTestNativeContainment]::SignalPid($handle,9,[IntPtr]::Zero,0) -ne 0) { return }
        [ordered]@{
            journal=$latest;authority=$authority;caller=$caller;ancestry=$ancestry;owned=$owned
            dolt=$dolt;observedRoot=(Split-Path -Parent $doltDirectory)
            time=Get-Date -Format o;operation='pidfd-SIGKILL';ownedListener=$Run.processId
        }
    } finally { $handle.Dispose() }
}

# 2026-12-05, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Selects the same invocation across live and terminal journal reads, preserving earlier failed attempts.
function Find-NativeDoltInterruptionRun {
    param([object[]]$Records, [string[]]$States, [object]$Expected)

    if ($Records.Count -gt 3) { return }
    $eligible = @(foreach ($record in $Records) {
        if ($record.state -cin $States -and -not $record.published -and
            (-not $Expected -or ($record.runId -ceq $Expected.runId -and
                $record.invocation -ceq $Expected.invocation -and $record.attempt -eq $Expected.attempt -and
                $record.callerId -eq $Expected.callerId -and $record.callerBirth -eq $Expected.callerBirth -and
                $record.owner -ceq $Expected.owner))) {
            $record
        }
    })
    if ($eligible.Count -ne 1) { return }

    $selected = $eligible[0]
    if ($selected.attempt -lt 1 -or $selected.attempt -gt 3) { return }
    $seen = @($selected.attempt)
    foreach ($record in $Records) {
        if ([object]::ReferenceEquals($record, $selected)) { continue }
        if ($record.state -cne 'Failed' -or $record.published -or
            $record.invocation -cne $selected.invocation -or $record.owner -cne $selected.owner -or
            $record.callerId -ne $selected.callerId -or $record.callerBirth -ne $selected.callerBirth -or
            $record.runId -ceq $selected.runId -or $record.attempt -lt 1 -or
            $record.attempt -ge $selected.attempt -or $record.attempt -in $seen) { return }
        $seen += $record.attempt
    }
    $selected
}

# 2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Exercises one public interruption followed by ordinary Stop, retaining both successful and missed observations.
# 2026-12-05, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
# Samples through bounded retries and records the primary failure alongside teardown evidence.
function Invoke-NativeDoltInterruptedStartBinding {
    [CmdletBinding(SupportsShouldProcess)]
    param([string[]]$FixtureRoots)
    if (-not $PSCmdlet.ShouldProcess($FixtureRoots[0],'measure public caller interruption in the disposable LAB fixture')) { return }
    Initialize-DoltContainment
    $root,$siblingRoot = $FixtureRoots
    $sibling = $launch = $launcher = $sample = $start = $bindingError = $null
    try {
        $siblingStart = Invoke-NativeDoltNuke -Root $siblingRoot -Label 'interrupt-sibling-start' -Arguments 'StartDoltTestInstance'
        $siblingRecords = @(Get-NativeDoltRecord -Root $siblingRoot)
        if ($siblingStart.exit -ne 0 -or $siblingStart.count -ne 1 -or $siblingRecords.Count -ne 1 -or
            $siblingRecords[0].state -cne 'Ready') { throw 'Interrupted Start binding sibling failed to start.' }
        $sibling = $siblingRecords[0]
        $launch = Start-NativeDoltCommand -Root $root -Label 'interrupt-start' -Script (Join-Path $root 'build.ps1') -Arguments 'StartDoltTestInstance'
        $launcher = Get-NativeDoltCallerIdentity -Identifier $launch.process.Id
        while ($launcher -and -not $sample -and -not $launch.process.HasExited -and $launch.watch.Elapsed.TotalSeconds -lt 120) {
            $records = @(Get-NativeDoltRecord -Root $root)
            $candidate = Find-NativeDoltInterruptionRun -Records $records -States 'Starting'
            if ($candidate) {
                $sample = Invoke-NativeDoltCallerInterruption -Root $root -Run $candidate -Launcher $launcher
            }
            if (-not $sample) { Start-Sleep -Milliseconds 5 }
        }
        $pending = $launch
        $launch = $null
        $start = Receive-NativeDoltCommand -Invocation $pending
        $afterCaller = @(Get-NativeDoltRecord -Root $root)
        $gone = if ($sample) { Get-DoltLinuxStat -Identifier $sample.caller.processId }
        $boundary = [ordered]@{launcher=$launcher;sample=$sample;start=$start;afterCaller=$afterCaller;callerStatAfter=$gone}
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-interruption-boundary.json'),($boundary | ConvertTo-Json -Depth 12))
        if (-not $sample) { throw 'No uniquely witnessed pre-confirm public caller interruption.' }
        $run = $sample.journal
        $interrupted = Find-NativeDoltInterruptionRun -Records $afterCaller -States 'Starting','Prepared' -Expected $run
        if (($gone -and $gone.birth -eq $sample.caller.birth -and $gone.state -notin @('Z','X')) -or
            -not $interrupted -or $start.exit -eq 0 -or $start.count -ne 0) {
            throw 'Caller exit, exact unpublished boundary or public output could not be established.'
        }

        $stop = Invoke-NativeDoltNuke -Root $root -Label 'interrupt-recovery-stop' -Arguments @('StopDoltTestInstance','--dolt-test-process-id',"$($run.processId)")
        $terminal = @(Get-NativeDoltRecord -Root $root)
        $recovered = Find-NativeDoltInterruptionRun -Records $terminal -States 'Failed' -Expected $run
        if (-not $recovered) { throw 'Public Stop did not reconcile the exact interrupted run.' }
        $active = @(foreach ($identifier in $sample.owned) {
            $stat = Get-DoltLinuxStat -Identifier $identifier
            if ($stat -and $stat.state -notin @('Z','X')) { $identifier }
        })
        $remainingGroup = @(Get-DoltGroupMember -GroupId $sample.authority.id)
        $listeners = @(Get-NativeDoltListener -Port $run.port)
        $failure = Get-NativeDoltFailureObservation -Command $start -Runs $terminal -Sibling $sibling
        $failure.activeOwnedProcesses = @((@($failure.activeOwnedProcesses) + $active + @($remainingGroup | ForEach-Object id)) | Sort-Object -Unique)
        $summary = [ordered]@{
            fixtureRoot=$root;launcher=$launcher;exitedCaller=$sample.caller;startup=$failure
            checkpoint=[ordered]@{runId=$run.runId;invocationId=$run.invocation;runRoot=$run.root;state=$run.state;published=$run.published
                caller=[ordered]@{processId=$run.callerId;birth=$run.callerBirth;owner=$run.owner}
                doltProcessId=$run.processId;doltBirth=$run.birth;port=$run.port}
            live=[ordered]@{caller=$sample.caller;callerAncestors=$sample.ancestry;callerAlive=$true;runRoot=$sample.observedRoot
                doltProcessId=$sample.ownedListener;doltBirth=$sample.dolt.birth;supervisorProcessId=$sample.authority.id
                port=$run.port;listenerOwners=@($sample.ownedListener)}
            recovery=[ordered]@{target='StopDoltTestInstance';fixtureRoot=$stop.root;runId=$recovered.runId;invocationId=$recovered.invocation
                selectedProcessId=$run.processId;exitCode=$stop.exit;resultCount=$stop.count;state=$recovered.state;reason=$recovered.failure
                published=$recovered.published;checkedOwnedProcessIds=$sample.owned;checkedListenerPort=$run.port;remainingListeners=$listeners.Count}
        }
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-interruption.json'),($summary | ConvertTo-Json -Depth 12))
    } catch {
        $bindingError = $_
        throw
    } finally {
        $cleanupProblems = [Collections.Generic.List[string]]::new()
        if ($launch) {
            try { $null = Receive-NativeDoltCommand -Invocation $launch }
            catch { $cleanupProblems.Add($_.Exception.Message) }
        }
        $fixtureOwner = Get-DoltProcessOwner -Identifier $PID
        $cleanup = @(foreach ($fixtureRoot in $FixtureRoots) {
            foreach ($ownedRun in @(Get-NativeDoltRecord -Root $fixtureRoot | Where-Object { $_.state -cin @('Starting','Prepared','Ready') })) {
                if ($ownedRun.processId -le 0 -or $ownedRun.owner -cne $fixtureOwner -or
                    $ownedRun.root -cne (Join-Path $fixtureRoot "TestResults/dolt-test-instances/$($ownedRun.runId)")) {
                    $cleanupProblems.Add('The disposable journal has no verified cleanup selector.')
                    continue
                }
                try {
                    Invoke-NativeDoltNuke -Root $fixtureRoot -Label "interrupt-cleanup-$($ownedRun.runId)" -Arguments @('StopDoltTestInstance','--dolt-test-process-id',"$($ownedRun.processId)")
                } catch { $cleanupProblems.Add($_.Exception.Message) }
            }
        })
        $teardown = @(foreach ($fixtureRoot in $FixtureRoots) {
            foreach ($ended in @(Get-NativeDoltRecord -Root $fixtureRoot)) {
                $workerFile = Join-Path $ended.root 'worker.json'
                $worker = if (Test-Path -LiteralPath $workerFile) { Read-DoltRunState -Path $workerFile }
                $identifiers = @($ended.processId; if ($worker) { $worker.id; Get-DoltGroupMember -GroupId $worker.id | ForEach-Object id })
                $remaining = @(foreach ($identifier in $identifiers) {
                    if ($identifier -le 0) { continue }
                    $stat = Get-DoltLinuxStat -Identifier $identifier
                    if ($stat -and $stat.state -notin @('Z','X')) { $identifier }
                })
                [ordered]@{runId=$ended.runId;state=$ended.state;processIds=$identifiers;remaining=$remaining
                    port=$ended.port;listeners=@(Get-NativeDoltListener -Port $ended.port)}
            }
        })
        $teardownReceipt = [ordered]@{
            commands=$cleanup;runs=$teardown;problems=$cleanupProblems.ToArray()
            bindingError=if ($bindingError) { $bindingError.ToString() }
        }
        [IO.File]::WriteAllText((Join-Path $EvidenceRoot 'native-interruption-teardown.json'),($teardownReceipt | ConvertTo-Json -Depth 12))
        if ($cleanupProblems.Count -or @($teardown | Where-Object { $_.remaining.Count -or $_.listeners.Count -or $_.state -cnotin @('Failed','Stopped') }).Count) {
            $message = 'The exact disposable interruption fixtures did not settle cleanly.'
            if ($bindingError) { throw [InvalidOperationException]::new("$message $($bindingError.Exception.Message)", $bindingError.Exception) }
            throw $message
        }
    }
}

$repo=(Resolve-Path -LiteralPath $RepositoryRoot).ProviderPath
$evidence=[IO.Path]::GetFullPath($EvidenceRoot)
$evidenceName=if ($ConfirmedCallerLoss) { '^dolt-confirmed-caller-loss-[0-9a-f]{32}$' } else { '^dolt-native-binding-[0-9a-f]{32}$' }
if (-not $evidence.StartsWith((Join-Path $repo 'TestResults')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::Ordinal) -or
    (Split-Path -Leaf $evidence) -notmatch $evidenceName -or (Test-Path -LiteralPath $evidence)) {
    throw 'Unexpected native Dolt binding evidence scope.'
}
if ([bool]$ConfirmedCallerLoss -ne [bool]$ConfirmedInvocation -or ($ConfirmedCallerLoss -and
        (-not $IsWindows -or $Failure -or $InterruptedStart -or
         $env:MCP_TASK001_NATIVE_FIXTURE_A -or $env:MCP_TASK001_NATIVE_FIXTURE_B -or
         [IO.Path]::GetDirectoryName($evidence) -ine (Join-Path $repo 'TestResults')))) {
    throw 'Confirmed registered caller recovery requires a new disposable Windows fixture scope.'
}
if ($InterruptedStart -and (-not $IsLinux -or $Failure -or $env:MCP_TASK001_NATIVE_FIXTURE_A -or $env:MCP_TASK001_NATIVE_FIXTURE_B)) {
    throw 'Public caller interruption requires the disposable Linux test roots.'
}
$envPair=@($env:MCP_TASK001_NATIVE_FIXTURE_A,$env:MCP_TASK001_NATIVE_FIXTURE_B)
if ([bool]$envPair[0] -ne [bool]$envPair[1]) { throw 'Provide both separate native worktrees or neither.' }
if ($PrepareOnly -and ($Failure -or $InterruptedStart -or $ConfirmedCallerLoss -or $envPair[0])) {
    throw 'Staging-only observation requires fresh default fixture roots.'
}
if ($StopScope -and ($Failure -or $InterruptedStart -or $ConfirmedCallerLoss -or $PrepareOnly -or $envPair[0])) {
    throw 'Stop scope measurement requires fresh default fixture roots and exclusive mode.'
}
if ($PublicHandoffLoss -and ($Failure -or $InterruptedStart -or $ConfirmedCallerLoss -or $PrepareOnly -or $StopScope -or $envPair[0])) {
    throw 'Public handoff measurement requires fresh default fixture roots and exclusive mode.'
}
if ($LinuxSupervisorLoss -and (-not $IsLinux -or $Failure -or $InterruptedStart -or $ConfirmedCallerLoss -or
        $PrepareOnly -or $StopScope -or $PublicHandoffLoss -or $envPair[0])) {
    throw 'Supervisor loss measurement requires fresh default Linux fixture roots and exclusive mode.'
}
if ($ThreePeerWorkload -and -not $ThreePeerFixture) {
    throw 'The native workload requires the disposable three-peer fixture.'
}
if ($ThreePeerFixture -and ($Failure -or $InterruptedStart -or $ConfirmedCallerLoss -or $PrepareOnly -or
        $StopScope -or $PublicHandoffLoss -or $LinuxSupervisorLoss -or $envPair[0])) {
    throw 'The three-peer fixture requires a fresh native Nuke root and exclusive mode.'
}
$action=if ($PrepareOnly) { 'stage disposable native fixture inputs' } else { 'measure disposable native Nuke lifecycle bindings' }
if (-not $PSCmdlet.ShouldProcess($evidence,$action)) { return }
[void][IO.Directory]::CreateDirectory($evidence)
$roots=if ($envPair[0]) {
    foreach ($entry in $envPair) {
        $path=(Resolve-Path -LiteralPath $entry).ProviderPath
        if ((Split-Path -Leaf $path) -notmatch '^fedph0-task001-hv-(lab|win)-[0-9]{8}T[0-9]{6}$' -or $path -ceq $repo) {
            throw 'Explicit binding roots must be task-owned worktrees distinct from the Nuke test parent.'
        }
        $path
    }
} else {
    $names=if ($ThreePeerFixture) { @('atlas') } else { @('a','b') }
    foreach ($name in $names) {
        $path=Join-Path $evidence $name
        [void][IO.Directory]::CreateDirectory($path)
        foreach ($file in @('build.ps1','global.json','NuGet.config','Directory.Build.props','Directory.Build.targets',
                'Directory.Packages.props','QBrainAi.sln')) {
            Copy-Item -LiteralPath (Join-Path $repo $file) -Destination $path
        }
        [void][IO.Directory]::CreateDirectory((Join-Path $path '.nuke'))
        Copy-Item -LiteralPath (Join-Path $repo '.nuke/parameters.json') -Destination (Join-Path $path '.nuke')
        [void][IO.Directory]::CreateDirectory((Join-Path $path 'build'))
        Get-ChildItem -LiteralPath (Join-Path $repo 'build') -File | Copy-Item -Destination (Join-Path $path 'build')
        $connectionSource = 'tests/QBrainAi.Support.Mcp.Tests/Storage/SqlServerTestConnection.cs'
        $connectionTarget = Join-Path $path $connectionSource
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $connectionTarget))
        Copy-Item -LiteralPath (Join-Path $repo $connectionSource) -Destination $connectionTarget
        $target=Join-Path $path 'tools/powershell/federation'
        [void][IO.Directory]::CreateDirectory($target)
        foreach ($file in @('Invoke-DoltTestInstance.ps1','Invoke-DoltTestInstanceWorker.ps1','DoltTestInstanceProcess.ps1','DoltTestInstanceStore.ps1','DoltTestNativeContainment.cs')) {
            Copy-Item -LiteralPath (Join-Path $repo "tools/powershell/federation/$file") -Destination $target
        }
        $path
    }
}
if ($IsLinux -and -not $PrepareOnly -and -not $envPair[0]) {
    # 2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    # All generated fixture roots use a verified clone of the parent worktree cache.
    $resolver=Join-Path $repo 'tools/powershell/federation/Invoke-DoltTestInstance.ps1'
    $image=& $resolver -Operation ResolveBinary -RepositoryRoot $repo | ConvertFrom-Json
    $copyTool=Get-Command cp -CommandType Application -ErrorAction Stop | Select-Object -First 1
    foreach ($fixtureRoot in $roots) {
        $runtime=Join-Path $fixtureRoot 'TestResults/dolt-test-instances/runtime'
        [void][IO.Directory]::CreateDirectory($runtime)
        $copy=Join-Path $runtime (Split-Path -Leaf $image.path)
        & $copyTool --reflink=auto --preserve=mode -- $image.path $copy
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $copy).Hash -cne $image.sha256) {
            throw 'The seeded Dolt runtime image changed.'
        }
    }
}
if ($ThreePeerFixture) {
    . (Join-Path $PSScriptRoot 'Measure-DoltThreePeerFixture.ps1')
    $witness=Join-Path (Split-Path -Parent $evidence) 'unrelated'
    Invoke-NativeDoltThreePeerObservation -Root $roots -WitnessRoot $witness -Workload:$ThreePeerWorkload
    return
}
if ($roots[0] -ceq $roots[1]) { throw 'The two native Nuke invocations need separate roots.' }
if ($PrepareOnly) { return }
# 2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
# Generated Windows roots use the same pinned parent cache as the three-peer fixture.
$windowsRuntime=[ordered]@{}
$windowsFiles=@{}
$fixtureError=$null
try {
    if ($IsWindows -and -not $envPair[0]) {
        . (Join-Path $PSScriptRoot 'Measure-DoltThreePeerFixture.ps1')
        foreach ($fixtureRoot in $roots) {
            $files=[Collections.Generic.List[string]]::new()
            $windowsFiles[$fixtureRoot]=$files
            $windowsRuntime[$fixtureRoot]=Copy-NativeDoltWindowsFixtureRuntime -Parent $repo -Root $fixtureRoot -OwnedFiles $files
        }
    }
    $before=@(foreach ($fixtureRoot in $roots) { Get-NativeDoltRecord -Root $fixtureRoot | ForEach-Object runId })
    if($Failure){ Invoke-NativeDoltFailureBinding -FixtureRoots $roots -Baseline $before -Reason $Failure; return }
    if ($InterruptedStart) { Invoke-NativeDoltInterruptedStartBinding -FixtureRoots $roots; return }
    if ($StopScope) {
        . (Join-Path $PSScriptRoot 'Measure-DoltStopScope.ps1')
        Invoke-NativeDoltStopScope -Root $roots[0]
        return
    }
    if ($PublicHandoffLoss) {
        . (Join-Path $PSScriptRoot 'Measure-DoltStopScope.ps1')
        . (Join-Path $PSScriptRoot 'Measure-DoltPublicHandoffLoss.ps1')
        Invoke-NativeDoltPublicHandoffLoss -Roots $roots
        return
    }
    if ($LinuxSupervisorLoss) {
        . (Join-Path $PSScriptRoot 'Measure-DoltLinuxSupervisorLoss.ps1')
        Invoke-NativeDoltLinuxSupervisorLoss -Roots $roots
        return
    }
    if ($ConfirmedCallerLoss) {
        . (Join-Path $PSScriptRoot 'Measure-DoltConfirmedCallerLoss.ps1')
        Invoke-NativeDoltConfirmedCallerLoss -Roots $roots -Invocation $ConfirmedInvocation
        return
    }
    $first=$second=$null
    $foreignListener=$null
    try {
        $launchA=Start-NativeDoltCommand -Root $roots[0] -Label 'start-a' -Script (Join-Path $roots[0] 'build.ps1') -Arguments 'StartDoltTestInstance'
        $launchB=Start-NativeDoltCommand -Root $roots[1] -Label 'start-b' -Script (Join-Path $roots[1] 'build.ps1') -Arguments 'StartDoltTestInstance'
        $commandA=Receive-NativeDoltCommand -Invocation $launchA
        $commandB=Receive-NativeDoltCommand -Invocation $launchB
        $first=@(Get-NativeDoltRecord -Root $roots[0] | Where-Object { $_.state -eq 'Ready' -and $_.runId -notin $before }) | Select-Object -First 1
        $second=@(Get-NativeDoltRecord -Root $roots[1] | Where-Object { $_.state -eq 'Ready' -and $_.runId -notin $before }) | Select-Object -First 1
        if (-not $first -or -not $second) { throw "Missing two independently measured ready runs. See $evidence." }
        $services=if($IsWindows){@(Get-CimInstance -ClassName Win32_Service | Where-Object { $_.ProcessId -in @($first.processId,$second.processId) }).Count -gt 0}else{$false}
        $observedStarts=@((Get-NativeDoltStartObservation -Command $commandA -Run $first -HasService $services),
            (Get-NativeDoltStartObservation -Command $commandB -Run $second -HasService $services))
        $observedLaunches=@((Get-NativeDoltLaunchObservation -Run $first),(Get-NativeDoltLaunchObservation -Run $second))
        $beforeA=Get-NativeDoltTree -Run $first
        $beforeB=Get-NativeDoltTree -Run $second
        $foreign=Invoke-NativeDoltNuke -Root $roots[0] -Label 'reject-foreign' -Arguments @('StopDoltTestInstance','--dolt-test-process-id',"$($second.processId)")
        $rejected=@([ordered]@{exitCode=$foreign.exit;reason='foreign-worktree';resultCount=$foreign.count;protectedBefore=$beforeB
            exitedProtectedIds=@($beforeB | Where-Object { -not (Get-Process -Id $_ -ErrorAction Ignore) });siblingStillReady=(Get-NativeDoltSql -Run $second) -eq 1})

        $failedBefore=@(Get-NativeDoltRecord -Root $roots[0] | ForEach-Object runId)
        $failedInvocation=Start-NativeDoltCommand -Root $roots[0] -Label 'failure-result-write' -Script (Join-Path $roots[0] 'tools/powershell/federation/Invoke-DoltTestInstance.ps1') `
            -Arguments @('-Operation','Start','-RepositoryRoot',$roots[0],'-ResultPath',$evidence)
        $failed=Receive-NativeDoltCommand -Invocation $failedInvocation
        $newRuns=@(Get-NativeDoltRecord -Root $roots[0] | Where-Object { $_.runId -notin $failedBefore })
        $observedFailure=Get-NativeDoltFailureObservation -Command $failed -Runs $newRuns -Sibling $second

        $stopA=Invoke-NativeDoltNuke -Root $roots[0] -Label 'stop-a-port' -Arguments @('StopDoltTestInstance','--dolt-test-port',"$($first.port)")
        $observedStopA=Get-NativeDoltStopObservation -Command $stopA -Run $first -Before $beforeA -Sibling $second
        $foreignListener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$first.port)
        $foreignListener.Start()
        $reused=Invoke-NativeDoltNuke -Root $roots[0] -Label 'reject-reused-port' -Arguments @('StopDoltTestInstance','--dolt-test-port',"$($first.port)")
        $occupant=Get-NativeDoltListener -Port $first.port
        $rejected+= [ordered]@{exitCode=$reused.exit;reason='port-recycled';resultCount=$reused.count;protectedBefore=@($PID)+$beforeB
            exitedProtectedIds=@($beforeB | Where-Object { -not (Get-Process -Id $_ -ErrorAction Ignore) })
            siblingStillReady=$occupant.pid -eq $PID -and (Get-NativeDoltSql -Run $second) -eq 1}
        $foreignListener.Stop()

        # Re-establish a sibling before stopping B so both selectors use the same post-stop assertion.
        $commandC=Invoke-NativeDoltNuke -Root $roots[0] -Label 'start-c' -Arguments 'StartDoltTestInstance'
        if ($commandC.exit -ne 0 -or $commandC.count -ne 1) { throw 'Could not start the sibling for PID selector verification.' }
        $first=Get-NativeDoltRecord -Root $roots[0] | Where-Object state -EQ Ready | Select-Object -First 1
        $stopB=Invoke-NativeDoltNuke -Root $roots[1] -Label 'stop-b-pid' -Arguments @('StopDoltTestInstance','--dolt-test-process-id',"$($second.processId)")
        $observedStopB=Get-NativeDoltStopObservation -Command $stopB -Run $second -Before $beforeB -Sibling $first
        $stopC=Invoke-NativeDoltNuke -Root $roots[0] -Label 'stop-c-pid' -Arguments @('StopDoltTestInstance','--dolt-test-process-id',"$($first.processId)")
        if ($stopC.exit -ne 0 -or (Get-Process -Id $first.processId -ErrorAction Ignore)) { throw 'The final native sibling did not exit.' }
        $summary=[ordered]@{host=[Environment]::MachineName;time=(Get-Date -Format s);roots=$roots;starts=$observedStarts
            launches=$observedLaunches;stops=@($observedStopA,$observedStopB);rejects=$rejected;failed=$observedFailure
            parallelCommands=@($commandA,$commandB)}
        [IO.File]::WriteAllText((Join-Path $evidence 'native-observations.json'),($summary | ConvertTo-Json -Depth 10))
    } finally {
        if ($foreignListener) { $foreignListener.Stop() }
        foreach ($root in $roots) {
            foreach ($owned in @(Get-NativeDoltRecord -Root $root | Where-Object { $_.state -eq 'Ready' -and $_.runId -notin $before })) {
                & (Join-Path $root 'tools/powershell/federation/Invoke-DoltTestInstance.ps1') -Operation Stop -RepositoryRoot $root -ProcessId $owned.processId
            }
        }
    }
} catch {
    $fixtureError=$_
    throw
} finally {
    if ($windowsFiles.Count) {
        $retirementErrors=[Collections.Generic.List[string]]::new()
        foreach ($fixtureRoot in $windowsFiles.Keys) {
            $files=$windowsFiles[$fixtureRoot]
            if (-not $files.Count) { continue }
            try {
                Remove-NativeDoltWindowsFixtureRuntime -Root $fixtureRoot -OwnedFiles $files
                if ($windowsRuntime.Contains($fixtureRoot)) { $windowsRuntime[$fixtureRoot].retired=$true }
            } catch {
                $retirementErrors.Add("$fixtureRoot $($_.Exception.Message)")
            }
        }
        [ordered]@{host=[Environment]::MachineName;observedAt=(Get-Date -Format s);roots=$windowsRuntime
            errors=$retirementErrors.ToArray()} | ConvertTo-Json -Depth 7 > (Join-Path $evidence 'windows-dolt-fixture-runtime.json')
        if ($retirementErrors.Count -and -not $fixtureError) { throw ($retirementErrors -join ' | ') }
    }
}
