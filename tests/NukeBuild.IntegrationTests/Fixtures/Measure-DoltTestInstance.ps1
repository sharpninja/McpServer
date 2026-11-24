#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param([Parameter(Mandatory)][string]$RepositoryRoot,[Parameter(Mandatory)][string]$EvidenceRoot)

<#
.SYNOPSIS
Measures real public Nuke fixture results against independent process and SQL observations.
.DESCRIPTION
2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234. Feeds the same contract shared by scripted tests.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'

function Start-NativeDoltCommand {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Root,[string]$Label,[string]$Script,[string[]]$Arguments)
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

function Get-NativeDoltRecord {
    param([string]$Root)
    $registry=Join-Path $Root 'TestResults/dolt-test-instances'
    if (-not (Test-Path -LiteralPath $registry -PathType Container)) { return }
    foreach ($folder in Get-ChildItem -LiteralPath $registry -Directory) {
        $receipt=Join-Path $folder.FullName 'ownership.json'
        if (Test-Path -LiteralPath $receipt -PathType Leaf) { Get-Content -Raw -LiteralPath $receipt | ConvertFrom-Json }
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
    $worker=(Get-Content -Raw -LiteralPath (Join-Path $Run.root 'worker.json') | ConvertFrom-Json).id
    $ids=[Collections.Generic.HashSet[int]]::new()
    [void]$ids.Add($worker)
    [void]$ids.Add($Run.processId)
    if ($IsWindows) {
        foreach ($child in @(Get-CimInstance -ClassName Win32_Process -Filter "ParentProcessId=$worker OR ParentProcessId=$($Run.processId)")) {
            [void]$ids.Add([int]$child.ProcessId)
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

function Get-NativeDoltStartObservation {
    param([object]$Command,[object]$Run,[bool]$HasService)
    $listeners=@(Get-NativeDoltListener -Port $Run.port)
    [ordered]@{exitCode=$Command.exit;port=$Run.port;processId=$Run.processId;root=$Run.root
        address=if($listeners.Count -eq 1){$listeners[0].address}else{''}
        listenerOwners=@($listeners.pid);sqlResult=(Get-NativeDoltSql -Run $Run)
        usedElevation=if($IsWindows){([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)}else{(Get-NativeDoltOwner -Identifier $Run.processId) -match '(^|:)0(:|$)'}
        createdService=$HasService;resultCount=$Command.count;actualOwner=(Get-NativeDoltOwner -Identifier $Run.processId)
        expectedOwner=(Get-NativeDoltOwner -Identifier $PID);result=$Command.line}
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

$repo=(Resolve-Path -LiteralPath $RepositoryRoot).ProviderPath
$evidence=[IO.Path]::GetFullPath($EvidenceRoot)
if (-not $evidence.StartsWith((Join-Path $repo 'TestResults')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::Ordinal) -or
    (Split-Path -Leaf $evidence) -notmatch '^dolt-native-binding-[0-9a-f]{32}$' -or (Test-Path -LiteralPath $evidence)) {
    throw 'Unexpected native Dolt binding evidence scope.'
}
$envPair=@($env:MCP_TASK001_NATIVE_FIXTURE_A,$env:MCP_TASK001_NATIVE_FIXTURE_B)
if ([bool]$envPair[0] -ne [bool]$envPair[1]) { throw 'Provide both separate native worktrees or neither.' }
if (-not $PSCmdlet.ShouldProcess($evidence,'measure disposable native Nuke lifecycle bindings')) { return }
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
    foreach ($name in @('a','b')) {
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
        $target=Join-Path $path 'tools/powershell/federation'
        [void][IO.Directory]::CreateDirectory($target)
        foreach ($file in @('Invoke-DoltTestInstance.ps1','Invoke-DoltTestInstanceWorker.ps1','DoltTestInstanceProcess.ps1','DoltTestNativeContainment.cs')) {
            Copy-Item -LiteralPath (Join-Path $repo "tools/powershell/federation/$file") -Destination $target
        }
        $path
    }
}
if ($roots[0] -ceq $roots[1]) { throw 'The two native Nuke invocations need separate roots.' }
$before=@(foreach ($fixtureRoot in $roots) { Get-NativeDoltRecord -Root $fixtureRoot | ForEach-Object runId })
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
    $alive=@(foreach($row in $newRuns) {
        if ($row.processId -and (Get-Process -Id $row.processId -ErrorAction Ignore)) { $row.processId }
        $authorityPath=Join-Path $row.root 'worker.json'
        if (Test-Path -LiteralPath $authorityPath) {
            $supervisor=(Get-Content -Raw -LiteralPath $authorityPath | ConvertFrom-Json).id
            if (Get-Process -Id $supervisor -ErrorAction Ignore) { $supervisor }
        }
    })
    $observedFailure=[ordered]@{exitCode=$failed.exit;reason=($newRuns.failure | Select-Object -Last 1);attempts=$newRuns.Count
        readyRecordPublished=@($newRuns | Where-Object published).Count -gt 0;activeOwnedProcesses=$alive
        retainedLogs=@($newRuns | Where-Object { Test-Path -LiteralPath (Join-Path $_.root 'server.log') }).Count -eq $newRuns.Count
        siblingSqlResult=(Get-NativeDoltSql -Run $second)
        retainedData=@($newRuns | Where-Object { Test-Path -LiteralPath (Join-Path $_.root 'data') -PathType Container }).Count -eq $newRuns.Count
        terminalFailed=@($newRuns | Where-Object state -EQ Failed).Count -eq $newRuns.Count
        resultCount=$failed.count;elapsed=$failed.elapsed.ToString('c');foreignProcessAlive=[bool](Get-Process -Id $second.processId -ErrorAction Ignore)}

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
        stops=@($observedStopA,$observedStopB);rejects=$rejected;failed=$observedFailure;parallelCommands=@($commandA,$commandB)}
    [IO.File]::WriteAllText((Join-Path $evidence 'native-observations.json'),($summary | ConvertTo-Json -Depth 10))
} finally {
    if ($foreignListener) { $foreignListener.Stop() }
    foreach ($root in $roots) {
        foreach ($owned in @(Get-NativeDoltRecord -Root $root | Where-Object { $_.state -eq 'Ready' -and $_.runId -notin $before })) {
            & (Join-Path $root 'tools/powershell/federation/Invoke-DoltTestInstance.ps1') -Operation Stop -RepositoryRoot $root -ProcessId $owned.processId
        }
    }
}
