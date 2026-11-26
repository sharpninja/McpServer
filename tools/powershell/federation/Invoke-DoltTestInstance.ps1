#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('Start','Stop','Confirm','Abandon')][string]$Operation,
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [int]$Port,
    [int]$ProcessId,
    [string]$ResultPath,
    [string]$InvocationId,
    [int]$CallerProcessId
)

<#
.SYNOPSIS
Starts or stops one repository-owned, ordinary-user Dolt SQL test process.
.DESCRIPTION
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234;
ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance, ac-DoltTestInstanceStartupCleansUp.
Starts the checksum-pinned x64 Dolt 2.7.4 executable on a random loopback port.
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
Records the allocator's request and OS-bound endpoint in a private, optional ownership field.
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
Requests fixed readiness from the verified run supervisor and bounds the typed private reply wait.
Serializes registry updates, retains terminal receipts, and verifies exact ownership before stop.
Server data and logs stay in the run directory. The script never invokes SCM or elevation.
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DoltTestInstanceProcess.ps1')

function Enter-DoltRegistry {
    param([string]$Path)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        try { return [IO.File]::Open($Path, 'OpenOrCreate', 'ReadWrite', 'None') }
        catch [IO.IOException] {
            if ($clock.Elapsed.TotalSeconds -ge 20) { throw }
            Start-Sleep -Milliseconds 100
        }
    } while ($true)
}

function Save-DoltReceipt {
    param([string]$Root, [System.Collections.IDictionary]$Receipt)
    $newPath = Join-Path $Root 'ownership.next'
    $receiptPath = Join-Path $Root 'ownership.json'
    [IO.File]::WriteAllText($newPath, ($Receipt | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
    if (-not $IsWindows) {
        [IO.File]::Move($newPath, $receiptPath, $true)
        return
    }

    # 2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
    # A Windows reader can briefly deny atomic replacement even with delete sharing.
    $retryDelays = @(20, 40, 80)
    $firstError = $null
    for ($attempt = 0; ; $attempt++) {
        try {
            [IO.File]::Move($newPath, $receiptPath, $true)
            return
        } catch {
            if ($null -eq $firstError) { $firstError = $_ }
            $cause = $_.Exception.InnerException
            if ($attempt -ge $retryDelays.Count -or $cause -isnot [UnauthorizedAccessException] -or
                $cause.HResult -ne -2147024891) { throw $firstError } # HRESULT 0x80070005
            Start-Sleep -Milliseconds $retryDelays[$attempt]
        }
    }
}

function Read-DoltReceipt {
    param([string]$Registry)
    foreach ($folder in Get-ChildItem -LiteralPath $Registry -Directory) {
        if ($folder.Name -notmatch '^[a-f0-9]{32}$') { continue }
        if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked Dolt test registry entry: $($folder.FullName)" }
        $path = Join-Path $folder.FullName 'ownership.json'
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked Dolt test ownership record: $path" }
        $record = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json -AsHashtable
        if ($record.schema -notin @(1,2) -or $record.runId -cne $folder.Name -or $record.root -cne $folder.FullName -or
                $record.state -notin @('Starting','Prepared','Failed','Ready','Stopped','Stale') -or
                $record.port -isnot [long] -or $record.port -lt 1024 -or $record.port -gt 65535 -or
                $record.processId -isnot [long] -or $record.processId -lt 0 -or $record.processId -gt [int]::MaxValue -or
                $record.published -isnot [bool] -or ($record.schema -eq 2 -and $record.invocation -cnotmatch '^[0-9a-f]{32}$') -or ($record.published -and $record.processId -eq 0)) {
            throw "Invalid Dolt test ownership record: $path"
        }
        $record
    }
}

function Get-DoltBinary {
    param([string]$Registry)

    if ($IsWindows) {
        $archiveName = 'dolt-windows-amd64.zip'
        $archiveHash = 'E23523E25F865EB7D8AA98BC5E318D377342172643DFDED0B5E8D6C30D0355BE'
        $relativeBinary = 'dolt-windows-amd64/bin/dolt.exe'
        $binaryHash = '6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A'
    } else {
        $archiveName = 'dolt-linux-amd64.tar.gz'
        $archiveHash = 'BFADC7C38C3883309770691445BF963BE84C99EA4274F782B398BE21E837C85C'
        $relativeBinary = 'dolt-linux-amd64/bin/dolt'
        $binaryHash = 'EFD76F2FC49872949BE32DC925D695E6A73BCD0402BEC874A8BBF90912A3A9D4'
    }
    $runtime = Join-Path $Registry 'runtime'
    [void][IO.Directory]::CreateDirectory($runtime)
    $archive = Join-Path $runtime $archiveName
    if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
        $download = Join-Path $runtime ($archiveName + '.download')
        Invoke-WebRequest -Uri "https://github.com/dolthub/dolt/releases/download/v2.7.4/$archiveName" -OutFile $download -TimeoutSec 45
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $archiveHash) { throw 'Dolt test archive download checksum mismatch.' }
        [IO.File]::Move($download, $archive)
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $archiveHash) { throw 'Cached Dolt test archive checksum mismatch.' }

    $binaryPath = Join-Path $runtime $relativeBinary
    if ($IsWindows) {
        if (-not (Test-Path -LiteralPath $binaryPath -PathType Leaf)) {
            Expand-Archive -LiteralPath $archive -DestinationPath $runtime -Force
        }
        if ((Get-FileHash -LiteralPath $binaryPath -Algorithm SHA256).Hash -ne $binaryHash) { throw 'Cached Dolt test executable checksum mismatch.' }
    } else {
        # Extract the executable on each start from the already verified archive.
        # A unique immutable image path keeps existing children and their receipts independent.
        $extraction = Join-Path $runtime ([guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($extraction)
        & tar -xzf $archive -C $extraction $relativeBinary
        if ($LASTEXITCODE -ne 0) { throw "Dolt test archive extraction failed with code $LASTEXITCODE." }
        $binaryPath = Join-Path $extraction $relativeBinary
        if ((Get-FileHash -LiteralPath $binaryPath -Algorithm SHA256).Hash -ne $binaryHash) { throw 'Extracted Dolt test executable checksum mismatch.' }
    }
    if ((Get-Item -LiteralPath $binaryPath).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The Dolt test executable is a link.' }
    return @{ path=$binaryPath; sha256=$binaryHash }
}

function Get-DoltListener {
    param([int]$LocalPort)

    if ($IsWindows) {
        Get-NetTCPConnection -LocalPort $LocalPort -State Listen -ErrorAction SilentlyContinue |
            ForEach-Object { @{ address=$_.LocalAddress; processId=[int]$_.OwningProcess } }
        return
    }

    $rows = @(& ss -H -ltnp "sport = :$LocalPort")
    if ($LASTEXITCODE -ne 0) { throw "ss could not inspect port $LocalPort." }
    foreach ($row in $rows) {
        $columns = $row -split '\s+'
        $address = $columns[3] -replace ':\d+$',''
        $match = [regex]::Match($row, 'pid=(\d+)')
        $owner = if ($match.Success) { [int]$match.Groups[1].Value } else { 0 }
        @{ address=$address; processId=$owner }
    }
}

function Test-DoltListener {
    param([int]$LocalPort, [int]$Identifier)
    $listeners = @(Get-DoltListener -LocalPort $LocalPort)
    if ($listeners.Count -gt 1 -or
            ($listeners.Count -eq 1 -and ($listeners[0].address -cne '127.0.0.1' -or $listeners[0].processId -ne $Identifier))) {
        throw "Port $LocalPort is not exclusively owned by the expected Dolt loopback process."
    }
    return $listeners.Count -eq 1
}

function Test-DoltProcess {
    param([System.Collections.IDictionary]$Record, [Diagnostics.Process]$Instance)
    if ($Instance.HasExited -or (Get-DoltProcessBirth -Instance $Instance) -ne $Record.birth) { return $false }
    if ((Get-DoltProcessOwner -Identifier $Instance.Id) -cne (Get-DoltProcessOwner -Identifier $PID)) { return $false }

    $expected = @(Get-DoltServerArgument -Root $Record.root -LocalPort $Record.port)
    if ($IsWindows) {
        $proc = Get-CimInstance Win32_Process -Filter "ProcessId=$($Instance.Id)"
        if (-not $proc -or $proc.ExecutablePath -ne $Record.binary) { return $false }
        $owner = Invoke-CimMethod -InputObject $proc -MethodName GetOwnerSid
        if ($owner.ReturnValue -ne 0 -or $owner.Sid -ne [Security.Principal.WindowsIdentity]::GetCurrent().User.Value) { return $false }
        $argumentTail = ($expected | ForEach-Object { if ($_ -match '[/\\]') { '"' + $_ + '"' } else { $_ } }) -join ' '
        return $proc.CommandLine.EndsWith(' ' + $argumentTail, [StringComparison]::Ordinal)
    }

    $exe = [IO.File]::ResolveLinkTarget("/proc/$($Instance.Id)/exe", $true)
    $directory = [IO.Directory]::ResolveLinkTarget("/proc/$($Instance.Id)/cwd", $true)
    if ($exe.FullName -cne $Record.binary -or $directory.FullName -cne (Join-Path $Record.root 'data')) { return $false }
    $actual = [IO.File]::ReadAllText("/proc/$($Instance.Id)/cmdline").TrimEnd([char]0) -split '\x00'
    return ($actual.Count -eq $expected.Count + 1) -and
        (($actual | Select-Object -Skip 1) -join [char]0) -ceq ($expected -join [char]0)
}

function Invoke-DoltReadiness {
    param([System.Collections.IDictionary]$Record,[System.Collections.IDictionary]$Authority,[Diagnostics.Process]$Worker)

    $requestPath = Join-Path $Record.root 'readiness.request'
    $replyPath = Join-Path $Record.root 'readiness-reply.json'
    $limit = [TimeSpan]::FromSeconds(10)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    [IO.File]::WriteAllText($requestPath,'probe')
    while ($clock.Elapsed -lt $limit) {
        if ($Worker.HasExited) { throw 'Dolt supervisor exited during SQL readiness.' }
        if ([IO.File]::Exists($replyPath)) {
            $reply = Read-DoltRunState -Path $replyPath
            if ($clock.Elapsed -ge $limit) { break }
            if ($reply.status -isnot [string] -or $reply.runId -isnot [string] -or $reply.workerId -isnot [long] -or
                    $reply.workerBirth -isnot [long] -or $reply.runId -cne $Record.runId -or
                    $reply.workerId -ne $Authority.id -or $reply.workerBirth -ne $Authority.birth) {
                throw 'Dolt SQL readiness reply did not come from the selected run supervisor.'
            }
            switch -CaseSensitive ($reply.status) {
                'ready' {
                    if ($IsWindows -and ($reply.windowsJobProbeId -isnot [long] -or $reply.windowsJobProbeId -le 0)) {
                        throw 'Dolt SQL readiness did not confirm Windows job membership before execution.'
                    }
                    return
                }
                'query-timeout' { throw [TimeoutException]::new('Dolt SQL readiness exceeded five seconds.') }
                'output-deadline' { throw [TimeoutException]::new('Dolt SQL output-deadline: probe output did not close within two seconds.') }
                'failed' { throw "Dolt SQL readiness failed: $($reply.detail)" }
                default { throw 'Dolt SQL readiness returned an unknown supervisor status.' }
            }
        }
        Start-Sleep -Milliseconds 50
    }
    throw [TimeoutException]::new('Dolt SQL readiness did not receive a supervisor reply within ten seconds.')
}

function Stop-DoltLegacyProcess {
    [CmdletBinding(SupportsShouldProcess)]
    param([System.Collections.IDictionary]$Record,[Diagnostics.Process]$Instance)

    if (-not $PSCmdlet.ShouldProcess($Record.root,'stop a verified pre-supervisor Dolt fixture')) { return }
    if ($IsWindows) {
        $handle = $Instance.SafeHandle
        if (-not $handle.IsInvalid -and (Test-DoltProcess -Record $Record -Instance $Instance)) {
            $Instance.Kill($true)
            return
        }
    } else {
        $descriptor = [DoltTestNativeContainment]::OpenPid($Instance.Id,0)
        if ($descriptor -ge 0) {
            $handle = [Microsoft.Win32.SafeHandles.SafeFileHandle]::new([IntPtr]$descriptor,$true)
            try {
                if ((Test-DoltProcess -Record $Record -Instance $Instance) -and
                        [DoltTestNativeContainment]::SignalPid($handle,15,[IntPtr]::Zero,0) -eq 0) { return }
            } finally { $handle.Dispose() }
        }
    }
    throw 'Cannot verify an exact handle for this previous-format Dolt fixture.'
}

function Stop-DoltDetachedWindowsProcess {
    <#
    .SYNOPSIS
    Stops a published Windows fixture after its verified supervisor and named job are gone.
    .DESCRIPTION
    2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
    Holds the verified original process handle and verifies exit of its observed same-owner descendants.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([System.Collections.IDictionary]$Record,[Diagnostics.Process]$Instance)

    if (-not $PSCmdlet.ShouldProcess($Record.root,'stop the verified detached Windows Dolt fixture')) { return }
    $handle = $Instance.SafeHandle
    if ($handle.IsInvalid -or -not (Test-DoltProcess -Record $Record -Instance $Instance) -or
            -not (Test-DoltListener -LocalPort $Record.port -Identifier $Instance.Id)) {
        throw 'The detached Windows Dolt process or listener no longer matches the published receipt.'
    }

    $descendants = [Collections.Generic.List[Diagnostics.Process]]::new()
    $parents = [Collections.Generic.Queue[Diagnostics.Process]]::new()
    $parents.Enqueue($Instance)
    try {
        while ($parents.Count) {
            $parent = $parents.Dequeue()
            foreach ($candidate in @(Get-CimInstance -ClassName Win32_Process -Filter "ParentProcessId=$($parent.Id)")) {
                $process = Get-Process -Id $candidate.ProcessId -ErrorAction Ignore
                if (-not $process) { continue }
                $descendants.Add($process)
                if ($process.HasExited) { continue }
                $observedBirthDifference = $process.StartTime.ToUniversalTime() - $candidate.CreationDate.ToUniversalTime()
                if ($process.SafeHandle.IsInvalid -or $process.StartTime -lt $parent.StartTime -or
                        [Math]::Abs($observedBirthDifference.Ticks) -ge 10 -or
                        (Get-DoltProcessOwner -Identifier $process.Id) -cne $Record.owner) {
                    throw 'A detached Windows Dolt descendant no longer matches its observed identity.'
                }
                $parents.Enqueue($process)
            }
        }

        if (-not (Test-DoltProcess -Record $Record -Instance $Instance) -or
                -not (Test-DoltListener -LocalPort $Record.port -Identifier $Instance.Id)) {
            throw 'The detached Windows Dolt process changed before teardown.'
        }
        $Instance.Kill($true)
        $deadline = [Diagnostics.Stopwatch]::StartNew()
        foreach ($descendant in $descendants) {
            if (-not $descendant.WaitForExit([Math]::Max(0, 5000 - [int]$deadline.ElapsedMilliseconds))) {
                throw 'An observed detached Windows Dolt descendant did not exit.'
            }
        }
    } finally {
        foreach ($descendant in $descendants) { $descendant.Dispose() }
    }
}

function Test-DoltCaller {
    param([System.Collections.IDictionary]$Record)

    $caller = Get-Process -Id $Record.callerId -ErrorAction Ignore
    if (-not $caller) { return $false }
    try {
        return -not $caller.HasExited -and (Get-DoltProcessBirth -Instance $caller) -eq $Record.callerBirth -and
            (Get-DoltProcessOwner -Identifier $caller.Id) -ceq $Record.owner
    } finally { $caller.Dispose() }
}

function Get-DoltWorkerRecord {
    param([string]$Root)

    $path = Join-Path $Root 'worker.json'
    if ([IO.File]::Exists($path)) { return Read-DoltRunState -Path $path }
}

function Test-DoltWorker {
    param([System.Collections.IDictionary]$Record,[System.Collections.IDictionary]$Authority,[Diagnostics.Process]$Worker)

    if (-not $Authority -or $Worker.HasExited -or $Authority.id -ne $Worker.Id -or $Authority.owner -cne $Record.owner -or
        (Get-DoltProcessBirth -Instance $Worker) -ne $Authority.birth -or
        (Get-DoltProcessOwner -Identifier $Worker.Id) -cne $Record.owner) { return $false }

    $script = Join-Path $PSScriptRoot 'Invoke-DoltTestInstanceWorker.ps1'
    if ($IsWindows) {
        $observed = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$($Worker.Id)"
        return $observed -and $observed.ExecutablePath -ieq (Get-Process -Id $PID).Path -and
            $observed.CommandLine.Contains($script,[StringComparison]::OrdinalIgnoreCase) -and
            $observed.CommandLine.EndsWith(' -RunRoot "' + $Record.root + '"',[StringComparison]::Ordinal)
    }

    $stat = Get-DoltLinuxStat -Identifier $Worker.Id
    if (-not $stat -or $stat.group -ne $Worker.Id -or $stat.session -ne $Worker.Id -or $stat.birth -ne $Authority.birth) { return $false }
    $arguments = [IO.File]::ReadAllText("/proc/$($Worker.Id)/cmdline").TrimEnd([char]0) -split '\x00'
    return $arguments.Count -ge 3 -and $arguments[-1] -ceq $Record.root -and $arguments[-2] -ceq '-RunRoot' -and $arguments -ccontains $script
}

function Assert-DoltPinnedImage {
    param([System.Collections.IDictionary]$Record,[string]$Registry)

    $runtime = (Join-Path $Registry 'runtime') + [IO.Path]::DirectorySeparatorChar
    if (-not $Record.binary.StartsWith($runtime,[StringComparison]::Ordinal) -or
            ((Get-Item -LiteralPath $Record.binary).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-FileHash -LiteralPath $Record.binary -Algorithm SHA256).Hash -cne $Record.binarySha256) {
        throw 'The selected Dolt image does not match the verified worktree runtime.'
    }
}

function Stop-DoltAuthority {
    <#
    .SYNOPSIS
    Stops the supervisor and verifies the published fixture has exited.
    .DESCRIPTION
    2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
    Rechecks verified Windows ownership after job drainage so the same public stop can
    finish recovery if its published Dolt child survives the supervisor.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([System.Collections.IDictionary]$Record,[Diagnostics.Process]$LaunchedWorker,[Diagnostics.Process]$PublishedChild)

    if (-not $PSCmdlet.ShouldProcess($Record.root,'stop the verified Dolt supervisor and its process tree')) { return }
    $authority = $null
    $stopRequest = Join-Path $Record.root 'stop.request'
    if ($LaunchedWorker) {
        # The launch handle and journal identify this run even when its later observation is unreadable.
        [IO.File]::WriteAllText($stopRequest,'stop')
        try { $authority = Get-DoltWorkerRecord -Root $Record.root }
        catch { Write-Verbose "Dolt supervisor observation was unavailable: $($_.Exception.Message)" }
    } else {
        $authority = Get-DoltWorkerRecord -Root $Record.root
    }
    $worker = if ($LaunchedWorker) { $LaunchedWorker } elseif ($authority) {
        Get-Process -Id $authority.id -ErrorAction Ignore
    }
    $verifiedPublishedChild = $IsWindows -and $PublishedChild -and $authority -and
        $authority.owner -ceq $Record.owner -and $authority.processId -eq $Record.processId -and
        $authority.processBirth -eq $Record.birth
    $job = $null
    try {
        if ($worker -and -not $worker.HasExited) {
            if (-not $LaunchedWorker -and -not (Test-DoltWorker -Record $Record -Authority $authority -Worker $worker)) {
                throw 'The Dolt supervisor identity changed. No process was stopped.'
            }
            if ($IsWindows -and $authority) {
                $job = [DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $Record.runId))
                if ($job -and -not [DoltTestNativeContainment]::Contains($job,$worker.SafeHandle)) {
                    throw 'The process is outside the selected Dolt job. No process was stopped.'
                }
            }
        } elseif ($verifiedPublishedChild) {
            # The live published child matches both durable observations after its supervisor exited.
            $job = [DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $Record.runId))
            if ($job -and -not [DoltTestNativeContainment]::Contains($job,$PublishedChild.SafeHandle)) {
                throw 'The selected Dolt child is outside the retained job. No process was stopped.'
            }
        }
        if (-not $LaunchedWorker) { [IO.File]::WriteAllText($stopRequest,'stop') }

        if ($job) {
            [DoltTestNativeContainment]::EndJob($job)
            $clock = [Diagnostics.Stopwatch]::StartNew()
            while ([DoltTestNativeContainment]::ActiveMembers($job) -ne 0) {
                if ($clock.Elapsed.TotalSeconds -ge 6) { throw 'The selected Dolt job did not drain.' }
                Start-Sleep -Milliseconds 50
            }
        }
        if ($worker -and -not $worker.HasExited -and -not $worker.WaitForExit(8000)) {
            throw 'Dolt supervisor did not complete owned cleanup within eight seconds.'
        }
        $supervisorExited = -not $worker -or $worker.HasExited
        $groupId = if ($LaunchedWorker) { $LaunchedWorker.Id } elseif ($authority) { $authority.id }
        if ($IsLinux -and $groupId -and @(Get-DoltGroupMember -GroupId $groupId).Count) {
            throw 'The selected Dolt session still has live members.'
        }
    } finally {
        if ($job) { $job.Dispose() }
        if ($worker -and -not $LaunchedWorker) { $worker.Dispose() }
    }

    $childId = if ($authority) { $authority.processId } else { $Record.processId }
    if (-not $LaunchedWorker -and $childId -and @(Get-DoltListener -LocalPort $Record.port).Where({ $_.processId -eq $childId }).Count) {
        if ($verifiedPublishedChild -and $supervisorExited) {
            $remainingJob = [DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $Record.runId))
            if ($remainingJob) {
                $remainingJob.Dispose()
                throw 'The selected Dolt job still exists while the child owns its listener.'
            }
            Stop-DoltDetachedWindowsProcess -Record $Record -Instance $PublishedChild
            if ($PublishedChild.WaitForExit(5000) -and
                    -not @(Get-DoltListener -LocalPort $Record.port).Where({ $_.processId -eq $childId }).Count) { return }
        }
        throw 'The selected Dolt child still owns its listener.'
    }
}

function Invoke-DoltReconciliation {
    [CmdletBinding(SupportsShouldProcess)]
    param([object[]]$History,[string]$CurrentInvocation)

    foreach ($record in $History) {
        if ($record.schema -ne 2 -or $record.invocation -ceq $CurrentInvocation -or
                $record.state -cnotin @('Starting','Prepared') -or (Test-DoltCaller -Record $record)) { continue }
        if (-not $PSCmdlet.ShouldProcess($record.root,'recover an interrupted Dolt startup')) { continue }
        Stop-DoltAuthority -Record $record
        $record.state = 'Failed'
        $record.failure = 'interrupted-start'
        Save-DoltReceipt -Root $record.root -Receipt $record
    }
}

function Start-DoltSupervisor {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Repository,[string]$RunRoot)

    if (-not $PSCmdlet.ShouldProcess($RunRoot,'launch the owned Dolt supervisor')) { return }
    $pwsh = (Get-Process -Id $PID).Path
    $script = Join-Path $PSScriptRoot 'Invoke-DoltTestInstanceWorker.ps1'
    $arguments = @('-NoLogo','-NoProfile','-NonInteractive','-File',('"' + $script + '"'),
        '-RepositoryRoot',('"' + $Repository + '"'),'-RunRoot',('"' + $RunRoot + '"'))
    if ($IsWindows) {
        # Detached hidden console prevents the worker retaining Nuke's host capture pipes.
        $info = [Diagnostics.ProcessStartInfo]::new($pwsh, ($arguments -join ' '))
        $info.WorkingDirectory = $RunRoot
        $info.UseShellExecute = $true
        $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
        return [Diagnostics.Process]::Start($info)
    }

    $inputPath = Join-Path $RunRoot 'worker.stdin'
    [IO.File]::WriteAllBytes($inputPath,[byte[]]::new(0))
    $setsid = (Get-Command setsid -CommandType Application -ErrorAction Stop).Source
    Start-Process -FilePath $setsid -ArgumentList (@(('"' + $pwsh + '"')) + $arguments) -WorkingDirectory $RunRoot -PassThru `
        -RedirectStandardInput $inputPath -RedirectStandardOutput (Join-Path $RunRoot 'worker.stdout.log') `
        -RedirectStandardError (Join-Path $RunRoot 'worker.stderr.log')
}

function Write-DoltTestResult {
    param([string]$Path,[System.Collections.IDictionary]$Value)

    $json = $Value | ConvertTo-Json -Compress
    if ($Path) { [IO.File]::WriteAllText($Path,$json,[Text.UTF8Encoding]::new($false)) }
    else { $json }
}

function Start-DoltOwnedProcess {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Repository,[string]$Registry,[System.Collections.IDictionary]$Artifact,[object[]]$History,
        [string]$Invocation,[int]$CallerId,[long]$CallerBirth,[string]$Owner,[string]$PrivateResult,[bool]$AwaitConfirmation)

    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $requestedEndpoint = [Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0)
        $reservation = [Net.Sockets.TcpListener]::new($requestedEndpoint)
        $requestedPort = $requestedEndpoint.Port
        try {
            $reservation.Start()
            $boundEndpoint = [Net.IPEndPoint]$reservation.LocalEndpoint
            $candidate = $boundEndpoint.Port
            $allocation = [ordered]@{
                address=$boundEndpoint.Address.ToString(); requestedPort=$requestedPort; assignedPort=$boundEndpoint.Port
            }
        } finally { $reservation.Stop() }
        if ($History.Where({ $_.published -and $_.port -eq $candidate }).Count) { continue }

        $runId = [guid]::NewGuid().ToString('N')
        $root = Join-Path $Registry $runId
        if (-not $PSCmdlet.ShouldProcess($root,'start one isolated loopback Dolt test process')) { return }
        [void][IO.Directory]::CreateDirectory((Join-Path $root 'data'))
        $record = [ordered]@{
            schema=2; state='Starting'; published=$false; runId=$runId; root=$root; processId=0; port=$candidate
            binary=$Artifact.path; binarySha256=$Artifact.sha256; birth=0; owner=$Owner
            invocation=$Invocation; callerId=$CallerId; callerBirth=$CallerBirth; attempt=$attempt
            allocation=$allocation
        }
        Save-DoltReceipt -Root $root -Receipt $record
        $worker = $instance = $null
        $phase = 'owner-observation'
        try {
            $worker = Start-DoltSupervisor -Repository $Repository -RunRoot $root
            if (-not $worker) { throw 'Dolt supervisor launch returned no process.' }
            $clock = [Diagnostics.Stopwatch]::StartNew()
            do {
                if ($worker.HasExited) { throw 'Dolt supervisor exited before authorizing its launch.' }
                $observed = Get-DoltWorkerRecord -Root $root
                if ($observed) { break }
                Start-Sleep -Milliseconds 50
            } while ($clock.Elapsed.TotalSeconds -lt 10)
            if (-not (Test-DoltWorker -Record $record -Authority $observed -Worker $worker)) {
                throw 'Dolt supervisor ownership could not be verified.'
            }

            [IO.File]::WriteAllText((Join-Path $root 'launch.request'),'start')
            $phase = 'process-exited'
            $clock.Restart()
            do {
                $observed = Get-DoltWorkerRecord -Root $root
                if ($observed -and $observed.processId -gt 0) { break }
                if ($worker.HasExited) { throw 'Dolt child exited during launch.' }
                Start-Sleep -Milliseconds 50
            } while ($clock.Elapsed.TotalSeconds -lt 8)
            if (-not $observed -or $observed.processId -le 0) { throw 'Dolt child did not report its launch.' }
            $record.processId = $observed.processId
            $record.birth = $observed.processBirth
            Save-DoltReceipt -Root $root -Receipt $record
            $instance = Get-Process -Id $record.processId -ErrorAction Ignore
            if (-not $instance -or $instance.HasExited) { throw 'Dolt child exited before SQL readiness.' }
            if ($History.Where({ $_.published -and $_.processId -eq $record.processId }).Count) {
                throw 'The newly launched process ID was already issued by this worktree.'
            }

            $clock.Restart()
            do {
                if ($instance.HasExited) { throw 'Dolt child exited before its listener became ready.' }
                $phase = 'port-lost'
                if (Test-DoltListener -LocalPort $candidate -Identifier $instance.Id) { break }
                $phase = 'process-exited'
                Start-Sleep -Milliseconds 100
            } while ($clock.Elapsed.TotalSeconds -lt 10)
            $phase = 'owner-observation'
            if (-not (Test-DoltListener -LocalPort $candidate -Identifier $instance.Id) -or
                    -not (Test-DoltProcess -Record $record -Instance $instance) -or
                    -not (Test-DoltWorker -Record $record -Authority $observed -Worker $worker)) {
                throw 'The exact Dolt run did not acquire its loopback listener.'
            }
            $phase = 'sql-readiness'
            Invoke-DoltReadiness -Record $record -Authority $observed -Worker $worker
            $phase = 'owner-observation'
            if (-not (Test-DoltListener -LocalPort $candidate -Identifier $instance.Id) -or
                    -not (Test-DoltProcess -Record $record -Instance $instance) -or
                    -not (Test-DoltWorker -Record $record -Authority $observed -Worker $worker)) {
                throw 'Dolt run ownership changed during SQL readiness.'
            }

            $phase = 'result-write'
            $value = [ordered]@{port=$candidate;processId=$instance.Id}
            if ($PrivateResult) { Write-DoltTestResult -Path $PrivateResult -Value $value }
            $record.state = if ($AwaitConfirmation) { 'Prepared' } else { 'Ready' }
            $record.published = -not $AwaitConfirmation
            Save-DoltReceipt -Root $root -Receipt $record
            if (-not $PrivateResult) { Write-DoltTestResult -Value $value }
            return
        } catch {
            $detail = $_.Exception.Message
            if ($phase -ceq 'sql-readiness' -and $_.Exception -is [TimeoutException]) {
                $phase = 'sql-timeout'
            }
            if ($phase -ceq 'process-exited') {
                try {
                    $foreignListener = @(Get-DoltListener -LocalPort $candidate).Where({
                        $_.address -cne '127.0.0.1' -or $_.processId -ne $record.processId
                    })
                    if ($foreignListener.Count) {
                        $phase = 'port-lost'
                        $detail = "Dolt exited while a different process owned loopback port $candidate."
                    }
                } catch {
                    Write-Verbose "Dolt post-exit listener observation was unavailable: $($_.Exception.Message)"
                }
            }
            try { Stop-DoltAuthority -Record $record -LaunchedWorker $worker }
            catch {
                $record.failure = $phase
                $record.error = "$detail. Cleanup is pending: $($_.Exception.Message)"
                Save-DoltReceipt -Root $root -Receipt $record
                throw "Exact Dolt startup cleanup did not finish. See $root."
            }
            $record.state = 'Failed'
            $record.failure = $phase
            $record.error = $detail
            Save-DoltReceipt -Root $root -Receipt $record
            if ($phase -eq 'result-write') { throw "Dolt result handoff failed. See $root." }
        } finally {
            if ($instance) { $instance.Dispose() }
            if ($worker) { $worker.Dispose() }
        }
    }
    throw "Dolt test startup failed after bounded retries. Retained logs are under $Registry."
}

function Complete-DoltStartup {
    [CmdletBinding(SupportsShouldProcess)]
    param([object[]]$History,[string]$Invocation,[int]$CallerId,[string]$ResultFile,[string]$CurrentOwner,[bool]$Abandon)

    $run = @($History | Where-Object {
        $_.schema -eq 2 -and $_.invocation -ceq $Invocation -and $_.state -cin @('Starting','Prepared','Ready')
    })
    if ($Abandon -and $run.Count -eq 0) { return }
    if ($run.Count -ne 1 -or $run[0].callerId -ne $CallerId -or $run[0].owner -cne $CurrentOwner -or
            -not (Test-DoltCaller -Record $run[0])) {
        throw 'The startup invocation is unavailable or its caller no longer matches.'
    }
    $record = $run[0]
    if (-not $PSCmdlet.ShouldProcess($record.root,'settle the exact private Dolt startup invocation')) { return }
    if ($Abandon) {
        Stop-DoltAuthority -Record $record
        $record.state = 'Failed'
        $record.failure = 'invalid-result'
        Save-DoltReceipt -Root $record.root -Receipt $record
        return
    }
    if ($record.state -cne 'Prepared' -or $record.published) { throw 'The Dolt startup has no prepared result.' }
    $value = Read-DoltRunState -Path $ResultFile
    if ($value.Count -ne 2 -or $value.port -isnot [long] -or $value.processId -isnot [long] -or
        $value.port -ne $record.port -or $value.processId -ne $record.processId) { throw 'The prepared Dolt result differs from its run.' }

    $instance = Get-Process -Id $record.processId -ErrorAction Ignore
    if (-not $instance) { throw 'The prepared Dolt process has exited.' }
    try {
        if (-not (Test-DoltProcess -Record $record -Instance $instance) -or
                -not (Test-DoltListener -LocalPort $record.port -Identifier $record.processId)) {
            throw 'The prepared Dolt process no longer owns its listener.'
        }
        $record.state = 'Ready'
        $record.published = $true
        Save-DoltReceipt -Root $record.root -Receipt $record
    } finally { $instance.Dispose() }
}

function Stop-DoltInstance {
    [CmdletBinding(SupportsShouldProcess)]
    param([object[]]$History,[int]$SelectedPort,[int]$SelectedProcessId,[string]$Registry,[string]$Owner)

    $matching = @($History | Where-Object {
        $_.published -and (($_.port -eq $SelectedPort) -or ($_.processId -eq $SelectedProcessId))
    })
    if ($matching.Count -ne 1) { throw 'The selector does not identify one owned Dolt test receipt in this worktree.' }
    $record = $matching[0]
    if ($record.state -cne 'Ready') { throw "The selected Dolt test receipt is $($record.state)." }
    if ($record.schema -eq 2 -and $record.owner -cne $Owner) { throw 'The selected Dolt process belongs to a different owner.' }
    if (-not $PSCmdlet.ShouldProcess($record.root,'verify and stop the selected Dolt test instance')) { return }
    Assert-DoltPinnedImage -Record $record -Registry $Registry
    $instance = Get-Process -Id $record.processId -ErrorAction Ignore
    if (-not $instance) {
        $record.state = 'Stale'
        Save-DoltReceipt -Root $record.root -Receipt $record
        throw 'The selected Dolt test process has already exited.'
    }
    try {
        if (-not (Test-DoltProcess -Record $record -Instance $instance) -or
                -not (Test-DoltListener -LocalPort $record.port -Identifier $record.processId)) {
            throw 'The live process owner, incarnation, run directory, or listener no longer matches the receipt.'
        }
        if ($record.schema -eq 2) { Stop-DoltAuthority -Record $record -PublishedChild $instance }
        else { Stop-DoltLegacyProcess -Record $record -Instance $instance }
        if (-not $instance.WaitForExit(5000) -or
            @(Get-DoltListener -LocalPort $record.port).Where({ $_.processId -eq $record.processId }).Count) {
            throw 'The selected Dolt child or listener did not exit.'
        }
        $record.state = 'Stopped'
        Save-DoltReceipt -Root $record.root -Receipt $record
        [ordered]@{port=[int]$record.port;processId=[int]$record.processId}
    } finally { $instance.Dispose() }
}

if (-not ($IsWindows -or $IsLinux) -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'The Dolt test runner supports x64 Windows and Linux.'
}
if ($IsWindows -and ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run Dolt test instances under an ordinary Windows user.'
}
$owner = Get-DoltProcessOwner -Identifier $PID
if (-not $owner -or ($IsLinux -and ($owner -split ':') -contains '0')) {
    throw 'Run Dolt test instances under a verifiable ordinary user.'
}
$portSelected = $PSBoundParameters.ContainsKey('Port')
$pidSelected = $PSBoundParameters.ContainsKey('ProcessId')
if ($Operation -eq 'Stop') {
    if ($portSelected -eq $pidSelected -or ($portSelected -and ($Port -lt 1024 -or $Port -gt 65535)) -or ($pidSelected -and $ProcessId -lt 1)) {
        throw 'Specify exactly one valid Dolt test selector: Port or ProcessId.'
    }
} elseif ($portSelected -or $pidSelected) {
    throw 'Dolt test startup selects its own port and process ID.'
}
$privateInvocation = $PSBoundParameters.ContainsKey('InvocationId')
if ($privateInvocation -and ($InvocationId -cnotmatch '^[0-9a-f]{32}$' -or $CallerProcessId -le 0 -or $Operation -eq 'Stop')) {
    throw 'Invalid private Dolt startup invocation.'
}
if (($Operation -cin @('Confirm','Abandon') -and -not $privateInvocation) -or
    ($privateInvocation -and $Operation -cin @('Start','Confirm') -and -not $ResultPath)) {
    throw 'The private Dolt startup invocation requires its caller and result destination.'
}
if ($PSBoundParameters.ContainsKey('CallerProcessId') -and -not $privateInvocation) {
    throw 'A caller process ID requires a private Dolt startup invocation.'
}

$repository = (Resolve-Path -LiteralPath $RepositoryRoot).ProviderPath
if ($repository.IndexOfAny([char[]]@('"', [char]13, [char]10)) -ge 0) { throw 'Unsupported characters in the Dolt test worktree path.' }
$results = Join-Path $repository 'TestResults'
$registry = Join-Path $results 'dolt-test-instances'
if (-not $PSCmdlet.ShouldProcess($registry, "$Operation a repository-owned Dolt test instance")) { return }
foreach ($location in @($results,$registry)) {
    if ((Test-Path -LiteralPath $location) -and ((Get-Item -LiteralPath $location).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Linked Dolt test registry directory: $location"
    }
}
if (-not (Test-Path -LiteralPath $registry -PathType Container)) {
    if ($Operation -eq 'Abandon') { return }
    if ($Operation -ne 'Start') { throw 'This worktree has no Dolt test instance registry.' }
    [void][IO.Directory]::CreateDirectory($registry)
}
Initialize-DoltContainment
$lock = Enter-DoltRegistry -Path (Join-Path $registry 'registry.lock')
try {
    $history = @(Read-DoltReceipt -Registry $registry)
    Invoke-DoltReconciliation -History $history -CurrentInvocation $InvocationId
    switch ($Operation) {
        'Start' {
            $callerIdentifier = if ($privateInvocation) { $CallerProcessId } else { $PID }
            $caller = Get-Process -Id $callerIdentifier -ErrorAction Stop
            try {
                $callerBirth = Get-DoltProcessBirth -Instance $caller
                if (-not $callerBirth -or (Get-DoltProcessOwner -Identifier $caller.Id) -cne $owner) {
                    throw 'The reported Dolt launch caller does not match the current owner.'
                }
            } finally { $caller.Dispose() }
            $callId = if ($privateInvocation) { $InvocationId } else { [guid]::NewGuid().ToString('N') }
            $artifact = Get-DoltBinary -Registry $registry
            Start-DoltOwnedProcess -Repository $repository -Registry $registry -Artifact $artifact -History $history `
                -Invocation $callId -CallerId $callerIdentifier -CallerBirth $callerBirth -Owner $owner `
                -PrivateResult $ResultPath -AwaitConfirmation $privateInvocation
        }
        'Stop' {
            $value = Stop-DoltInstance -History $history -SelectedPort $Port -SelectedProcessId $ProcessId -Registry $registry -Owner $owner
            Write-DoltTestResult -Path $ResultPath -Value $value
        }
        default {
            Complete-DoltStartup -History $history -Invocation $InvocationId -CallerId $CallerProcessId `
                -ResultFile $ResultPath -CurrentOwner $owner -Abandon ($Operation -eq 'Abandon')
        }
    }
} finally { $lock.Dispose() }
