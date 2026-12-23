#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('Start','Stop','Confirm','Abandon','Restart','ResolveBinary')][string]$Operation,
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [int]$Port,
    [int]$ProcessId,
    [string]$ResultPath,
    [string]$InvocationId,
    [int]$CallerProcessId,
    [string]$StoppedRunId
)

<#
.SYNOPSIS
Starts or stops one ordinary-user Dolt SQL fixture or privately restarts its retained Windows store.
.DESCRIPTION
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234;
ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance, ac-DoltTestInstanceStartupCleansUp.
Starts the checksum-pinned x64 Dolt 2.7.4 executable on a random loopback port.
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
Records the allocator's request and OS-bound endpoint in a private, optional ownership field.
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
Requests fixed readiness from the verified run supervisor and bounds the typed private reply wait.
Serializes registry updates, retains terminal receipts, and verifies exact ownership before stop.
Server data and logs are retained in the owned registry. The script never invokes SCM or elevation.
2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-StopOwnedDoltTestInstance.
The private B6 Windows restart binds a new run, job, child and endpoint to the same physical data directory.
The old receipt remains unchanged and the new epoch keeps separate logs and journal.
2026-12-05, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
ResolveBinary makes the same checksum-pinned CLI available to a disposable publication fixture.
2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
Linux resolves one pinned cache image, clones each child image, and retires it after verified teardown.
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DoltTestInstanceProcess.ps1')
. (Join-Path $PSScriptRoot 'DoltTestInstanceStore.ps1')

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
    <#
    .SYNOPSIS
    Publish the owned lifecycle journal from its fixed sibling staging file.
    .NOTES
    2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance. Preserve atomic replacement under read contention.
    2026-11-27, same traceability and ac-DoltTestInstanceStartupCleansUp. Use the shared writer and retain both established paths.
    #>
    param([string]$Root, [System.Collections.IDictionary]$Receipt)
    $newPath = Join-Path $Root 'ownership.next'
    $receiptPath = Join-Path $Root 'ownership.json'
    Save-DoltRunState -Path $receiptPath -DraftPath $newPath -Value $Receipt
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

function Assert-DoltRuntimeFile {
    <#
    .SYNOPSIS
    Rejects linked, missing, or byte-mismatched runtime files.
    .NOTES
    2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    2026-12-22: Check Linux file type and hard-link count before reading cached or owned bytes.
    2026-12-22: Reject Windows hard-link aliases and use the same regular-file check for the pinned Windows executable.
    #>
    param([string]$Path, [string]$Hash)
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ($IsWindows -and $item.LinkType -eq 'HardLink')) {
        throw "The Dolt runtime file is not a regular file: $Path"
    }
    if ($IsLinux) {
        $stat = Get-Command stat -CommandType Application -ErrorAction Stop | Select-Object -First 1
        $metadata = & $stat --format '%f:%h' -- $Path
        $parsed = [regex]::Match([string]$metadata, '^(?<mode>[0-9a-fA-F]+):1$')
        if ($LASTEXITCODE -ne 0 -or -not $parsed.Success -or
            (([Convert]::ToInt32($parsed.Groups['mode'].Value, 16)) -band 0xf000) -ne 0x8000) {
            throw "The Dolt runtime file is not an independently owned regular file: $Path"
        }
    }
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -cne $Hash) {
        throw "Dolt test runtime checksum mismatch: $Path"
    }
}

function Get-DoltLinuxCacheImage {
    <#
    .SYNOPSIS
    Publishes the verified executable once per worktree and pin under the caller's registry lock.
    .NOTES
    2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    Keep interrupted extraction private and replace only the runner's fixed staging file.
    #>
    param([string]$Runtime, [string]$Archive, [string]$Entry, [string]$Hash)
    $image = Join-Path $Runtime "dolt-linux-$Hash"
    if (-not (Get-Item -LiteralPath $image -Force -ErrorAction Ignore)) {
        $stage = "$image.partial"
        $previous = Get-Item -LiteralPath $stage -Force -ErrorAction Ignore
        if ($previous) {
            if ($previous.PSIsContainer -or ($previous.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Invalid Dolt runtime staging file: $stage"
            }
            [IO.File]::Delete($stage)
        }
        try {
            & tar -xOzf $Archive $Entry > $stage
            if ($LASTEXITCODE -ne 0) { throw "Dolt test archive extraction failed with code $LASTEXITCODE." }
            Assert-DoltRuntimeFile -Path $stage -Hash $Hash
            [IO.File]::SetUnixFileMode($stage, [IO.UnixFileMode]'UserRead, UserExecute')
            [IO.File]::Move($stage, $image)
        } finally {
            [IO.File]::Delete($stage)
        }
    } else {
        Assert-DoltRuntimeFile -Path $image -Hash $Hash
    }
    return $image
}

function Copy-DoltRunImage {
    <#
    .SYNOPSIS
    Materializes one disposable Linux process image with the pinned bytes and an independent inode.
    .NOTES
    2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    GNU cp shares extents where supported and copies on filesystems without reflinks.
    #>
    param([string]$Source, [string]$Image, [string]$Hash)
    if (Get-Item -LiteralPath $Image -Force -ErrorAction Ignore) { throw "Dolt run image already exists: $Image" }
    & (Get-Command cp -CommandType Application -ErrorAction Stop | Select-Object -First 1) --reflink=auto --preserve=mode -- $Source $Image
    if ($LASTEXITCODE -ne 0) { throw "Dolt test image clone failed with code $LASTEXITCODE." }
    Assert-DoltRuntimeFile -Path $Image -Hash $Hash
}

function Remove-DoltRunImage {
    <#
    .SYNOPSIS
    Retires the exact Linux run image after teardown, leaving the cache and run directory intact.
    .NOTES
    2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    Terminal receipts make retirement retryable. Legacy images retain their earlier receipt behavior.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([System.Collections.IDictionary]$Record, [string]$Registry)
    if (-not $IsLinux -or $Record.state -cnotin @('Failed','Stopped','Stale') -or
        $Record.runId -cnotmatch '^[a-f0-9]{32}$') { return }
    $runtime = Join-Path $Registry 'runtime'
    $expected = Join-Path $runtime "$($Record.runId).dolt"
    if ($Record.binary -cne $expected) { return }
    $parent = Get-Item -LiteralPath $runtime -Force
    if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked Dolt test runtime: $runtime" }
    $entry = Get-Item -LiteralPath $expected -Force -ErrorAction Ignore
    if (-not $entry) { return }
    if ($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Invalid Dolt run image: $expected"
    }

    if ($Record.processId -gt 0) {
        $child = Get-Process -Id $Record.processId -ErrorAction Ignore
        if ($child) {
            try {
                $stat = Get-DoltLinuxStat -Identifier $child.Id
                if ($stat -and $stat.state -notin @('Z','X') -and
                    (Get-DoltProcessBirth -Instance $child) -eq $Record.birth) {
                    throw "The recorded Dolt child still owns its image: $expected"
                }
            } finally { $child.Dispose() }
        }
    }
    if ($PSCmdlet.ShouldProcess($expected, 'retire the exited run image')) {
        [IO.File]::Delete($expected)
    }
}

function Assert-DoltWindowsRuntimeDirectoryChain {
    <#
    .SYNOPSIS
    Refuses any existing linked or non-directory component of the pinned runtime layout.
    .PARAMETER Runtime
    The already checked runtime directory of the test registry.
    .PARAMETER RelativeBinary
    The pinned executable location relative to the runtime directory.
    .NOTES
    2026-12-23: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    Check parent directories in order before looking up the cached binary or extracting the pinned archive.
    #>
    param([string]$Runtime, [string]$RelativeBinary)

    $directory = $Runtime
    foreach ($component in ([IO.Path]::GetDirectoryName($RelativeBinary) -split '[/\\]')) {
        $directory = Join-Path $directory $component
        try {
            $attributes = [IO.File]::GetAttributes($directory)
        } catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
            return
        }

        if (($attributes -band [IO.FileAttributes]::ReparsePoint) -or
            !$attributes.HasFlag([IO.FileAttributes]::Directory)) {
            throw "Invalid Dolt test runtime directory: $directory"
        }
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
    if ((Get-Item -LiteralPath $runtime -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Linked Dolt test runtime: $runtime"
    }
    if ($IsWindows) {
        Assert-DoltWindowsRuntimeDirectoryChain -Runtime $runtime -RelativeBinary $relativeBinary
    }
    if ($IsLinux) {
        $image = Join-Path $runtime "dolt-linux-$binaryHash"
        if (Get-Item -LiteralPath $image -Force -ErrorAction Ignore) {
            Assert-DoltRuntimeFile -Path $image -Hash $binaryHash
            return @{ path=$image; sha256=$binaryHash }
        }
    }
    $archive = Join-Path $runtime $archiveName
    if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
        $download = Join-Path $runtime ($archiveName + '.download')
        $pending = Get-Item -LiteralPath $download -Force -ErrorAction Ignore
        if ($pending -and ($pending.PSIsContainer -or ($pending.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
            throw "Invalid Dolt archive download path: $download"
        }
        Invoke-WebRequest -Uri "https://github.com/dolthub/dolt/releases/download/v2.7.4/$archiveName" -OutFile $download -TimeoutSec 45
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $archiveHash) { throw 'Dolt test archive download checksum mismatch.' }
        [IO.File]::Move($download, $archive)
    }
    Assert-DoltRuntimeFile -Path $archive -Hash $archiveHash

    $binaryPath = Join-Path $runtime $relativeBinary
    if ($IsWindows) {
        if (-not (Test-Path -LiteralPath $binaryPath -PathType Leaf)) {
            Expand-Archive -LiteralPath $archive -DestinationPath $runtime -Force
            Assert-DoltWindowsRuntimeDirectoryChain -Runtime $runtime -RelativeBinary $relativeBinary
        }
        Assert-DoltRuntimeFile -Path $binaryPath -Hash $binaryHash
    } else {
        $binaryPath = Get-DoltLinuxCacheImage -Runtime $runtime -Archive $archive -Entry $relativeBinary -Hash $binaryHash
    }
    if ((Get-Item -LiteralPath $binaryPath).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The Dolt test executable is a link.' }
    return @{ path=$binaryPath; sha256=$binaryHash }
}

function Get-DoltListener {
    <#
    .SYNOPSIS
    Observes the addresses and owners of listening sockets on a local port.
    .PARAMETER LocalPort
    The port to inspect.
    .NOTES
    2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    Distinguish an empty Windows listener query from a provider failure.
    #>
    param([int]$LocalPort)

    if ($IsWindows) {
        try {
            Get-NetTCPConnection -LocalPort $LocalPort -State Listen -ErrorAction Stop |
                ForEach-Object { @{ address=$_.LocalAddress; processId=[int]$_.OwningProcess } }
        } catch {
            if ($_.FullyQualifiedErrorId -cne 'CmdletizationQuery_NotFound,Get-NetTCPConnection') {
                throw "Windows could not inspect listeners on port $LocalPort. $($_.Exception.Message)"
            }
        }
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
    <#
    .SYNOPSIS
    Confirms exclusive ownership of the allocated loopback listener.
    .PARAMETER LocalPort
    The port to inspect.
    .PARAMETER Identifier
    The expected owner's process ID.
    .PARAMETER AllowUnattributed
    Re-observes one Linux loopback listener when its process ID is unavailable during discovery.
    .NOTES
    2026-12-05, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    Linux ss can observe a new socket before it has a process attribution for that socket.
    #>
    param([int]$LocalPort, [int]$Identifier, [switch]$AllowUnattributed)
    $listeners = @(Get-DoltListener -LocalPort $LocalPort)
    if ($IsLinux -and $AllowUnattributed -and $listeners.Count -eq 1 -and
            $listeners[0].address -ceq '127.0.0.1' -and $listeners[0].processId -eq 0) {
        return $false
    }
    if ($listeners.Count -gt 1 -or
            ($listeners.Count -eq 1 -and ($listeners[0].address -cne '127.0.0.1' -or $listeners[0].processId -ne $Identifier))) {
        throw "Port $LocalPort is not exclusively owned by the expected Dolt loopback process."
    }
    return $listeners.Count -eq 1
}

function Wait-DoltStartupListener {
    <#
    .SYNOPSIS
    Waits for the launched child to own the allocated loopback listener before SQL readiness.
    .PARAMETER Record
    The run receipt identifying the allocated port.
    .PARAMETER Instance
    The launched child process.
    .PARAMETER Timeout
    The time allowed for the listener to appear.
    .NOTES
    2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    Allow Windows Dolt initialization to finish while keeping the listener and query deadlines distinct.
    #>
    param(
        [System.Collections.IDictionary]$Record,
        [Diagnostics.Process]$Instance,
        [TimeSpan]$Timeout
    )

    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($Instance.HasExited) { throw 'Dolt child exited before its listener became ready.' }
        if (Test-DoltListener -LocalPort $Record.port -Identifier $Instance.Id -AllowUnattributed) { return }
        if ($clock.Elapsed -ge $Timeout) {
            throw [TimeoutException]::new(
                "Dolt did not open owned loopback listener 127.0.0.1:$($Record.port) for PID $($Instance.Id) before the startup deadline.")
        }
        Start-Sleep -Milliseconds 100
    } while ($true)
}

function Test-DoltProcess {
    param([System.Collections.IDictionary]$Record, [Diagnostics.Process]$Instance)
    if ($Instance.HasExited -or (Get-DoltProcessBirth -Instance $Instance) -ne $Record.birth) { return $false }
    if ((Get-DoltProcessOwner -Identifier $Instance.Id) -cne (Get-DoltProcessOwner -Identifier $PID)) { return $false }

    $storeRoot = if ($Record.Contains('storeRoot')) { $Record.storeRoot }
    $expected = @(Get-DoltServerArgument -Root $Record.root -LocalPort $Record.port -StoreRoot $storeRoot)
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
        (Get-DoltProcessOwner -Identifier $Worker.Id) -cne $Record.owner -or
        ($Record.Contains('storeRoot') -and $Authority.storeIdentity -cne $Record.storeIdentity)) { return $false }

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

function Assert-DoltStartupOwnership {
    <#
    .SYNOPSIS
    Verifies the listener, child and supervisor before or after SQL readiness.
    .PARAMETER Record
    The run receipt identifying the expected port and process.
    .PARAMETER Instance
    The launched Dolt process handle.
    .PARAMETER Authority
    The supervisor's ownership record for the same run.
    .PARAMETER Worker
    The launched supervisor process handle.
    .PARAMETER Checkpoint
    The point at which ownership is verified relative to SQL readiness.
    .NOTES
    2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    Retain the failed check, its checkpoint, its subject and the reason when startup cleanup runs.
    #>
    param(
        [System.Collections.IDictionary]$Record,
        [Diagnostics.Process]$Instance,
        [System.Collections.IDictionary]$Authority,
        [Diagnostics.Process]$Worker,
        [ValidateSet('before SQL readiness','after SQL readiness')][string]$Checkpoint
    )

    try {
        if (-not (Test-DoltListener -LocalPort $Record.port -Identifier $Instance.Id)) {
            throw 'No listener was found.'
        }
    } catch {
        throw "Dolt listener check failed $Checkpoint for 127.0.0.1:$($Record.port) and PID $($Instance.Id). $($_.Exception.Message)"
    }

    try {
        if (-not (Test-DoltProcess -Record $Record -Instance $Instance)) {
            throw 'The child did not match the run record.'
        }
    } catch {
        throw "Dolt child identity check failed $Checkpoint for PID $($Instance.Id). $($_.Exception.Message)"
    }

    try {
        if (-not (Test-DoltWorker -Record $Record -Authority $Authority -Worker $Worker)) {
            throw 'The supervisor did not match the ownership record.'
        }
    } catch {
        throw "Dolt supervisor identity check failed $Checkpoint for PID $($Worker.Id). $($_.Exception.Message)"
    }
}

function Wait-DoltSupervisorOwnership {
    <#
    .SYNOPSIS
    Observes and verifies the exact supervisor before permitting the Dolt child to start.
    .PARAMETER Record
    The unpublished run receipt identifying the expected root and owner.
    .PARAMETER Worker
    The process handle returned when the controller launched the supervisor.
    .PARAMETER Timeout
    The private observation budget including one final journal read at its boundary.
    .NOTES
    2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234,
    ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
    Allow time for a cold supervisor and distinguish absent evidence from invalid ownership.
    #>
    param(
        [System.Collections.IDictionary]$Record,
        [Diagnostics.Process]$Worker,
        [TimeSpan]$Timeout = [TimeSpan]::FromSeconds(15)
    )

    $path = Join-Path $Record.root 'worker.json'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($Worker.HasExited) { throw 'Dolt supervisor exited before authorizing its launch.' }
        $authority = Read-DoltRunState -Path $path -RequireUnlocked
        if ($authority) {
            if (-not (Test-DoltWorker -Record $Record -Authority $authority -Worker $Worker)) {
                throw 'Dolt supervisor ownership could not be verified.'
            }
            return $authority
        }
        if ($clock.Elapsed -ge $Timeout) {
            throw 'Dolt supervisor did not report unlocked ownership before the deadline.'
        }
        Start-Sleep -Milliseconds 50
    } while ($true)
}

function Wait-DoltChildLaunch {
    <#
    .SYNOPSIS
    Waits for the supervisor to record the PID and birth identity of the launched Dolt child.
    .PARAMETER Root
    The run directory containing the supervisor's receipt.
    .PARAMETER Worker
    The verified supervisor process handle.
    .PARAMETER Timeout
    The bounded observation budget after the controller authorizes the child launch.
    .NOTES
    2026-12-07, TR-MCP-FEDERATION-013, TEST-MCP-234,
    ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
    Allow for Windows process creation and job enrollment before requiring the child receipt.
    #>
    param(
        [string]$Root,
        [Diagnostics.Process]$Worker,
        [TimeSpan]$Timeout = [TimeSpan]::FromSeconds($(if ($IsWindows) { 15 } else { 8 }))
    )

    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $observed = Get-DoltWorkerRecord -Root $Root
        if ($observed -and $observed.processId -gt 0) { return $observed }
        if ($Worker.HasExited) { throw 'Dolt child exited during launch.' }
        if ($clock.Elapsed -ge $Timeout) { throw 'Dolt child did not report its launch.' }
        Start-Sleep -Milliseconds 50
    }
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

function Assert-DoltRetiredIdentity {
    param([int]$Identifier,[long]$Birth,[string]$Role)

    try { $observed = [Diagnostics.Process]::GetProcessById($Identifier) }
    catch [ArgumentException] { return }
    try {
        if ($observed.HasExited) { return }
        $observedBirth = Get-DoltProcessBirth -Instance $observed
        if ($observedBirth -eq $Birth) { throw "Dolt restart $Role-still-live: prior process is active." }
        throw "Dolt restart stale: prior $Role PID now identifies another process."
    } finally { $observed.Dispose() }
}

function Get-DoltRestartPredecessor {
    param([object[]]$History,[string]$Registry,[string]$RunId,[string]$Owner,[string]$ConfirmingRun)

    $matching = @($History | Where-Object { $_.runId -ceq $RunId })
    if ($matching.Count -eq 0) { throw 'Dolt restart missing: no same-worktree receipt matches.' }
    if ($matching.Count -ne 1) { throw 'Dolt restart ambiguous: more than one receipt matches.' }
    $record = $matching[0]
    if ($record.state -cin @('Ready','Prepared','Starting')) { throw 'Dolt restart active: selected run is live or starting.' }
    if ($record.schema -ne 2 -or $record.state -cne 'Stopped' -or -not $record.published -or
            -not $record.Contains('storeRoot') -or $record.birth -isnot [long] -or $record.birth -le 0) {
        throw 'Dolt restart stale: selected run lacks a verified stopped store receipt.'
    }
    if ($record.owner -cne $Owner) { throw 'Dolt restart foreign: selected run belongs to another owner.' }
    $origin = @($History | Where-Object { $_.runId -ceq $record.storeRunId })
    if ($origin.Count -ne 1 -or $origin[0].schema -ne 2 -or -not $origin[0].Contains('storeRoot') -or
            $origin[0].state -cne 'Stopped' -or -not $origin[0].published -or $origin[0].owner -cne $Owner -or
            $origin[0].predecessorRunId -cne '' -or $origin[0].storeRoot -cne $record.storeRoot -or
            $origin[0].storeIdentity -cne $record.storeIdentity) {
        throw 'Dolt restart retained-store origin does not match the selected lineage.'
    }

    $successors = @($History | Where-Object {
        $_.runId -cne $ConfirmingRun -and $_.Contains('predecessorRunId') -and
            $_.predecessorRunId -ceq $RunId -and ($_.published -or $_.state -cin @('Starting','Prepared','Ready'))
    })
    if ($successors.Count) { throw 'Dolt restart historical: another epoch claimed the selected store.' }

    Assert-DoltPinnedImage -Record $record -Registry $Registry
    $directory = Open-DoltStoreDirectory -Record $record -Registry $Registry
    try {
        $authority = Get-DoltWorkerRecord -Root $record.root
        if (-not $authority -or $authority.id -isnot [long] -or $authority.id -le 0 -or
                $authority.id -gt [int]::MaxValue -or $authority.birth -isnot [long] -or $authority.birth -le 0 -or
                $authority.owner -cne $Owner -or $authority.processId -ne $record.processId -or
                $authority.processBirth -ne $record.birth -or $authority.storeIdentity -cne $record.storeIdentity) {
            throw 'Dolt restart stale: prior supervisor observation is missing or differs.'
        }
        Assert-DoltRetiredIdentity -Identifier $record.processId -Birth $record.birth -Role 'child'
        Assert-DoltRetiredIdentity -Identifier $authority.id -Birth $authority.birth -Role 'worker'
        $job = [DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $RunId))
        if ($job) {
            $job.Dispose()
            throw 'Dolt restart job-not-released: the prior job still exists.'
        }
        $tcpErrors = @()
        $listeners = @(Get-NetTCPConnection -LocalPort $record.port -State Listen -ErrorAction SilentlyContinue -ErrorVariable tcpErrors)
        if (@($tcpErrors).Where({ $_.CategoryInfo.Category -ne 'ObjectNotFound' }).Count -ne 0) {
            throw 'Dolt restart could not verify the prior loopback port.'
        }
        if ($listeners.Count) { throw 'Dolt restart listener-still-live: the prior port has an active listener.' }
        if (-not $ConfirmingRun) {
            $lease = Open-DoltStoreLease -Record $record -Registry $Registry
            $lease.Dispose()
        }
        return $record
    } finally { $directory.Dispose() }
}

function Wait-DoltWindowsRelease {
    <#
    .SYNOPSIS
    Waits for all three release observations for one previously verified Dolt epoch.
    .DESCRIPTION
    2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
    Observes the recorded child incarnation, job and exact listener until all are absent.
    On timeout leaves the receipt unchanged. Verbose output records the safe observation tuple.
    #>
    param([System.Collections.IDictionary]$Record)

    $deadline = [Diagnostics.Stopwatch]::StartNew()
    do {
        $child = Get-Process -Id $Record.processId -ErrorAction Ignore
        try {
            $childLive = [bool]($child -and -not $child.HasExited -and
                (Get-DoltProcessBirth -Instance $child) -eq $Record.birth)
        } finally { if ($child) { $child.Dispose() } }
        $job = [DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $Record.runId))
        $jobPresent = [bool]$job
        if ($job) { $job.Dispose() }
        $tcpErrors = @()
        $listeners = @(Get-NetTCPConnection -LocalPort $Record.port -State Listen -ErrorAction SilentlyContinue -ErrorVariable tcpErrors)
        if (@($tcpErrors).Where({ $_.CategoryInfo.Category -ne 'ObjectNotFound' }).Count) {
            throw 'The selected Dolt listener release could not be observed.'
        }
        $listenerPresent = $listeners.Where({ $_.OwningProcess -eq $Record.processId }).Count -ne 0
        $observation = @{
            runId=$Record.runId; processId=$Record.processId; birth=$Record.birth; port=$Record.port
            childLive=$childLive; jobPresent=$jobPresent; listenerPresent=$listenerPresent
        }
        Write-Verbose ('DOLT_FIXTURE_WINDOWS_RELEASE ' + ($observation | ConvertTo-Json -Compress))
        if (-not ($childLive -or $jobPresent -or $listenerPresent)) { return }
        Start-Sleep -Milliseconds 100
    } while ($deadline.Elapsed.TotalSeconds -lt 5)
    throw 'The selected Windows Dolt child, job, or listener did not release.'
}
function Stop-DoltOrphanedLinuxSession {
    <#
    .SYNOPSIS
    Recovers a surviving Dolt session after its verified supervisor exits.
    .PARAMETER Record
    The controller's durable run receipt.
    .PARAMETER Authority
    The supervisor's observation published before launch and updated after child creation.
    .NOTES
    2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    Require the same supervisor incarnation, pinned executable, run arguments and kernel session.
    Before the child observation exists, an exact live child in that session supplies the witness.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([System.Collections.IDictionary]$Record,[System.Collections.IDictionary]$Authority)

    $members = @(Get-DoltGroupMember -GroupId $Authority.id -SessionOnly)
    if ($members.Count -eq 0) { return }

    $leader = Get-DoltLinuxStat -Identifier $Authority.id
    if ($Authority.id -isnot [long] -or $Authority.id -le 0 -or $Authority.birth -isnot [long] -or $Authority.birth -le 0 -or
            $Authority.owner -cne $Record.owner -or $Record.owner -cne (Get-DoltProcessOwner -Identifier $PID) -or
            ($leader -and ($leader.birth -ne $Authority.birth -or $leader.session -ne $Authority.id -or $leader.state -notin @('Z','X'))) -or
            -not [IO.File]::Exists((Join-Path $Record.root 'launch.request'))) {
        throw 'The exited Dolt supervisor does not match the recorded session. No session member was stopped.'
    }

    $runtime = (Join-Path (Split-Path -Parent $Record.root) 'runtime') + [IO.Path]::DirectorySeparatorChar
    if (-not $Record.binary.StartsWith($runtime,[StringComparison]::Ordinal) -or
            (Get-FileHash -LiteralPath $Record.binary -Algorithm SHA256).Hash -cne $Record.binarySha256) {
        throw 'The orphaned Dolt executable does not match the pinned run. No session member was stopped.'
    }
    if ($Record.processId -gt 0 -and ($Record.processId -ne $Authority.processId -or $Record.birth -ne $Authority.processBirth)) {
        throw 'The Dolt child incarnation differs between controller and supervisor records. No session member was stopped.'
    }

    $expectedChild = @{root=$Record.root;port=$Record.port;binary=$Record.binary;birth=0}
    $witnesses = @(foreach ($member in $members) {
        if ($member.birth -lt $Authority.birth -or ($Authority.processId -gt 0 -and
                ($member.id -ne $Authority.processId -or $member.birth -ne $Authority.processBirth))) { continue }
        $process = Get-Process -Id $member.id -ErrorAction Ignore
        if (-not $process) { continue }
        try {
            $expectedChild.birth = $member.birth
            if (Test-DoltProcess -Record $expectedChild -Instance $process) { $member }
        } catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
            Write-Verbose "Dolt session member $($member.id) exited before its ownership witness could be read."
        } finally { $process.Dispose() }
    })
    if ($witnesses.Count -ne 1) {
        throw 'The exited Dolt supervisor session has no unique matching child. No session member was stopped.'
    }

    if ($PSCmdlet.ShouldProcess($Record.root,'drain the exact orphaned Dolt session')) {
        Stop-DoltLinuxGroup -GroupId $Authority.id -Owner $Record.owner -SessionOnly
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
    2026-11-28, same traceability and ac-DoltTestInstanceStartupCleansUp.
    Verify and drain a surviving owned Linux session when its original supervisor exits.
    2026-12-04, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    After the Windows child exits during startup, let the verified supervisor record
    its exit code before enforcing the job drain.
    .PARAMETER AllowChildExitDiagnostic
    Give the still-running Windows supervisor up to eight seconds to finish writing
    the exit diagnostic when startup has already observed the Dolt child exit.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([System.Collections.IDictionary]$Record,[Diagnostics.Process]$LaunchedWorker,[Diagnostics.Process]$PublishedChild,
        [switch]$VerifyRestartCompensation,[switch]$AllowChildExitDiagnostic)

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
    $verifiedCompensationChild = $VerifyRestartCompensation -and $Record.processId -gt 0 -and $authority -and
        $authority.owner -ceq $Record.owner -and $authority.processId -eq $Record.processId -and
        $authority.processBirth -eq $Record.birth
    if ($VerifyRestartCompensation -and $Record.processId -gt 0 -and -not $verifiedCompensationChild) {
        throw 'The restart compensation child differs from the prepared worker observation.'
    }
    $job = $null
    $jobDrained = $false
    try {
        $workerStat = if ($IsLinux -and $worker) { Get-DoltLinuxStat -Identifier $worker.Id }
        $workerLive = $worker -and -not $worker.HasExited -and (-not $IsLinux -or
            ($workerStat -and $workerStat.state -notin @('Z','X')))
        if ($workerLive) {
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
            if ($AllowChildExitDiagnostic -and $workerLive) {
                [void]$worker.WaitForExit(8000)
            }
            [DoltTestNativeContainment]::EndJob($job)
            $clock = [Diagnostics.Stopwatch]::StartNew()
            while ([DoltTestNativeContainment]::ActiveMembers($job) -ne 0) {
                if ($clock.Elapsed.TotalSeconds -ge 6) { throw 'The selected Dolt job did not drain.' }
                Start-Sleep -Milliseconds 50
            }
            $jobDrained = $true
        }
        if ($workerLive -and -not $worker.WaitForExit(8000)) {
            throw 'Dolt supervisor did not complete owned cleanup within eight seconds.'
        }
        $supervisorExited = -not $worker -or $worker.HasExited
        $groupId = if ($LaunchedWorker) { $LaunchedWorker.Id } elseif ($authority) { $authority.id }
        if ($IsLinux -and $groupId) {
            if ($authority -and (-not $LaunchedWorker -or $authority.id -eq $LaunchedWorker.Id)) {
                Stop-DoltOrphanedLinuxSession -Record $Record -Authority $authority
            } elseif (@(Get-DoltGroupMember -GroupId $groupId -SessionOnly).Count) {
                throw 'The selected Dolt session still has live members without a matching supervisor record.'
            }
        }
    } finally {
        if ($job) { $job.Dispose() }
        if ($worker -and -not $LaunchedWorker) { $worker.Dispose() }
    }

    $childId = if ($authority) { $authority.processId } else { $Record.processId }
    if ($supervisorExited -and ($verifiedCompensationChild -or
            ($verifiedPublishedChild -and ($jobDrained -or $PublishedChild.HasExited)))) {
        Wait-DoltWindowsRelease -Record $Record
        return
    }
    if (-not $LaunchedWorker -and $childId -and @(Get-DoltListener -LocalPort $Record.port).Where({ $_.processId -eq $childId }).Count) {
        if ($verifiedPublishedChild -and $supervisorExited) {
            $remainingJob = [DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $Record.runId))
            if ($remainingJob) {
                $remainingJob.Dispose()
                throw 'The selected Dolt job still exists while the child owns its listener.'
            }
            Stop-DoltDetachedWindowsProcess -Record $Record -Instance $PublishedChild
            Wait-DoltWindowsRelease -Record $Record
            return
        }
        throw 'The selected Dolt child still owns its listener.'
    }
}

function Invoke-DoltReconciliation {
    [CmdletBinding(SupportsShouldProcess)]
    param([object[]]$History,[string]$CurrentInvocation)

    foreach ($record in $History) {
        if ($record.state -cin @('Failed','Stopped','Stale')) {
            Remove-DoltRunImage -Record $record -Registry (Split-Path -Parent $record.root)
            continue
        }
        if ($record.schema -ne 2 -or $record.invocation -ceq $CurrentInvocation -or
                $record.state -cnotin @('Starting','Prepared') -or (Test-DoltCaller -Record $record)) { continue }
        if (-not $PSCmdlet.ShouldProcess($record.root,'recover an interrupted Dolt startup')) { continue }
        Stop-DoltAuthority -Record $record
        $record.state = 'Failed'
        $record.failure = 'interrupted-start'
        Save-DoltReceipt -Root $record.root -Receipt $record
        Remove-DoltRunImage -Record $record -Registry (Split-Path -Parent $record.root)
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

function Get-DoltRestartResultPath {
    <#
    .SYNOPSIS
    Resolves the restart-only private result destination without altering it.
    .DESCRIPTION
    2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
    Confines the handoff to a directly held temp or fixture parent and excludes ownership receipts.
    #>
    param([string]$Path,[string]$Repository)

    if (-not [IO.Path]::IsPathFullyQualified($Path)) {
        throw 'Dolt restart requires an absolute private result path.'
    }
    $fullPath = [IO.Path]::GetFullPath($Path)
    $parent = [IO.Path]::GetDirectoryName($fullPath)
    $temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())
    if (($parent -ine $temp -and $parent -ine $Repository) -or
            [IO.Path]::GetFileName($fullPath) -notmatch '^[a-z0-9_.-]+\.(tmp|json)$') {
        throw 'Dolt restart result must be a private TMP or JSON file directly under the fixture root or process temp.'
    }
    $entry = Get-Item -LiteralPath $fullPath -Force -ErrorAction Ignore
    if ($entry -and ($entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint))) {
        throw 'Dolt restart result cannot be a directory or linked file.'
    }
    return $fullPath
}

function Start-DoltOwnedProcess {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Repository,[string]$Registry,[System.Collections.IDictionary]$Artifact,[object[]]$History,
        [string]$Invocation,[int]$CallerId,[long]$CallerBirth,[string]$Owner,[string]$PrivateResult,[bool]$AwaitConfirmation,
        [System.Collections.IDictionary]$Predecessor,[IO.FileStream]$RestartResult)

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
        $directory = if ($Predecessor) { $root } else { Join-Path $root 'data' }
        [void][IO.Directory]::CreateDirectory($directory)
        $record = [ordered]@{
            schema=2; state='Starting'; published=$false; runId=$runId; root=$root; processId=0; port=$candidate
            binary=$Artifact.path; binarySha256=$Artifact.sha256; birth=0; owner=$Owner
            invocation=$Invocation; callerId=$CallerId; callerBirth=$CallerBirth; attempt=$attempt
            allocation=$allocation
        }
        if ($IsLinux) {
            $record.binary = Join-Path $Registry "runtime/$runId.dolt"
        }
        if ($Predecessor) {
            $record.storeRoot = $Predecessor.storeRoot
            $record.storeRunId = $Predecessor.storeRunId
            $record.storeIdentity = $Predecessor.storeIdentity
            $record.predecessorRunId = $Predecessor.runId
            $record.privateResultPath = $PrivateResult
            $record.predecessorReceiptSha256 = (Get-FileHash -LiteralPath (Join-Path $Predecessor.root 'ownership.json')).Hash
        } elseif ($IsWindows) {
            Add-DoltStoreIdentity -Record $record
        }
        Save-DoltReceipt -Root $root -Receipt $record
        $worker = $instance = $null
        $phase = 'image-prepare'
        try {
            if ($IsLinux) {
                Copy-DoltRunImage -Source $Artifact.path -Image $record.binary -Hash $Artifact.sha256
            }
            $phase = 'owner-observation'
            $worker = Start-DoltSupervisor -Repository $Repository -RunRoot $root
            if (-not $worker) { throw 'Dolt supervisor launch returned no process.' }
            $observed = Wait-DoltSupervisorOwnership -Record $record -Worker $worker
            [IO.File]::WriteAllText((Join-Path $root 'launch.request'),'start')
            $phase = 'process-exited'
            $observed = Wait-DoltChildLaunch -Root $root -Worker $worker
            $record.processId = $observed.processId
            $record.birth = $observed.processBirth
            Save-DoltReceipt -Root $root -Receipt $record
            $instance = Get-Process -Id $record.processId -ErrorAction Ignore
            if (-not $instance -or $instance.HasExited) { throw 'Dolt child exited before SQL readiness.' }
            if ($History.Where({ $_.published -and $_.processId -eq $record.processId }).Count) {
                throw 'The newly launched process ID was already issued by this worktree.'
            }

            $phase = 'port-lost'
            $listenerTimeout = if ($IsWindows) { [TimeSpan]::FromSeconds(30) } else { [TimeSpan]::FromSeconds(10) }
            Wait-DoltStartupListener -Record $record -Instance $instance -Timeout $listenerTimeout
            $phase = 'owner-observation'
            Assert-DoltStartupOwnership -Record $record -Instance $instance -Authority $observed -Worker $worker -Checkpoint 'before SQL readiness'
            $phase = 'sql-readiness'
            Invoke-DoltReadiness -Record $record -Authority $observed -Worker $worker
            $phase = 'owner-observation'
            Assert-DoltStartupOwnership -Record $record -Instance $instance -Authority $observed -Worker $worker -Checkpoint 'after SQL readiness'

            $phase = 'result-write'
            $value = [ordered]@{port=$candidate;processId=$instance.Id}
            if ($RestartResult) {
                $payload = [Text.UTF8Encoding]::new($false).GetBytes(($value | ConvertTo-Json -Compress))
                $RestartResult.Write($payload,0,$payload.Length)
                $RestartResult.Flush()
            } elseif ($PrivateResult) {
                Write-DoltTestResult -Path $PrivateResult -Value $value
            }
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
            if ($phase -ceq 'port-lost') {
                if ($_.Exception -is [TimeoutException]) { $phase = 'listener-timeout' }
                elseif ($instance.HasExited) { $phase = 'process-exited' }
            }
            $allowChildExitDiagnostic = $IsWindows -and $phase -ceq 'process-exited' -and
                $record.processId -gt 0 -and (-not $instance -or $instance.HasExited)
            try {
                Stop-DoltAuthority -Record $record -LaunchedWorker $worker -AllowChildExitDiagnostic:$allowChildExitDiagnostic
            }
            catch {
                $record.failure = $phase
                $record.error = "$detail. Cleanup is pending: $($_.Exception.Message)"
                Save-DoltReceipt -Root $root -Receipt $record
                throw "Exact Dolt startup cleanup did not finish. See $root."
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
            $record.state = 'Failed'
            $record.failure = $phase
            $record.error = $detail
            Save-DoltReceipt -Root $root -Receipt $record
            Remove-DoltRunImage -Record $record -Registry $Registry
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
    param([object[]]$History,[string]$Invocation,[int]$CallerId,[string]$ResultFile,[string]$CurrentOwner,[bool]$Abandon,
        [string]$Registry,[string]$Repository)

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
        Stop-DoltAuthority -Record $record -VerifyRestartCompensation:($record.Contains('predecessorReceiptSha256'))
        $record.state = 'Failed'
        $record.failure = 'invalid-result'
        if ($record.Contains('predecessorReceiptSha256')) { $record.published = $false }
        Save-DoltReceipt -Root $record.root -Receipt $record
        Remove-DoltRunImage -Record $record -Registry $Registry
        return
    }
    if ($record.state -cne 'Prepared' -or $record.published) { throw 'The Dolt startup has no prepared result.' }
    if ($record.Contains('predecessorReceiptSha256')) {
        $ResultFile = Get-DoltRestartResultPath -Path $ResultFile -Repository $Repository
        if ($ResultFile -ine $record.privateResultPath) {
            throw 'Dolt restart confirmation must use the exact prepared result path.'
        }
    }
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
        if ($record.Contains('predecessorReceiptSha256')) {
            $predecessor = Get-DoltRestartPredecessor -History $History -Registry $Registry -RunId $record.predecessorRunId -Owner $CurrentOwner -ConfirmingRun $record.runId
            if ($record.storeRunId -cne $predecessor.storeRunId -or $record.storeRoot -cne $predecessor.storeRoot -or
                    $record.storeIdentity -cne $predecessor.storeIdentity -or $record.binarySha256 -cne $predecessor.binarySha256 -or
                    $record.birth -eq $predecessor.birth -or
                    (Get-FileHash -LiteralPath (Join-Path $predecessor.root 'ownership.json')).Hash -cne $record.predecessorReceiptSha256) {
                throw 'Dolt restart predecessor, physical store or image changed before confirmation.'
            }
            Assert-DoltPinnedImage -Record $record -Registry $Registry
            $authority = Get-DoltWorkerRecord -Root $record.root
            $worker = if ($authority) { Get-Process -Id $authority.id -ErrorAction Ignore }
            $job = [DoltTestNativeContainment]::FindJob((Get-DoltJobName -RunId $record.runId))
            try {
                if (-not $worker -or -not $job -or -not (Test-DoltWorker -Record $record -Authority $authority -Worker $worker) -or
                        $authority.processId -ne $record.processId -or $authority.processBirth -ne $record.birth -or
                        -not [DoltTestNativeContainment]::Contains($job,$worker.SafeHandle) -or
                        -not [DoltTestNativeContainment]::Contains($job,$instance.SafeHandle)) {
                    throw 'Dolt restart worker and child do not own the new job.'
                }
            } finally {
                if ($job) { $job.Dispose() }
                if ($worker) { $worker.Dispose() }
            }
        }
        $record.state = 'Ready'
        $record.published = $true
        Save-DoltReceipt -Root $record.root -Receipt $record
    } finally { $instance.Dispose() }
}

function Stop-DoltInstance {
    <#
    .SYNOPSIS
    Validate a single teardown selector before acting on any run.
    .NOTES
    2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StopOwnedDoltTestInstance.
    Only an exact interrupted run can be reconciled by Stop. Other runs are untouched.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([object[]]$History,[int]$SelectedPort,[int]$SelectedProcessId,[string]$Registry,[string]$Owner)

    $matching = @($History | Where-Object {
        ($_.published -or ($_.schema -eq 2 -and $_.state -cin @('Starting','Prepared'))) -and
            (($SelectedPort -gt 0 -and $_.port -eq $SelectedPort) -or
             ($SelectedProcessId -gt 0 -and $_.processId -eq $SelectedProcessId))
    })
    if ($matching.Count -ne 1) { throw 'The selector does not identify one owned Dolt test receipt in this worktree.' }
    $record = $matching[0]
    if ($record.published -and $record.state -cne 'Ready') { throw "The selected Dolt test receipt is $($record.state)." }
    if ($record.schema -eq 2 -and $record.owner -cne $Owner) { throw 'The selected Dolt process belongs to a different owner.' }
    if (-not $record.published -and ($record.processId -eq 0 -or (Test-DoltCaller -Record $record))) {
        throw 'The selected Dolt startup is not an interrupted run with a recorded child.'
    }
    if (-not $PSCmdlet.ShouldProcess($record.root,'verify and stop the selected Dolt test instance')) { return }
    Assert-DoltPinnedImage -Record $record -Registry $Registry
    $instance = Get-Process -Id $record.processId -ErrorAction Ignore
    if (-not $instance) {
        if ($record.published) {
            $record.state = 'Stale'
            Save-DoltReceipt -Root $record.root -Receipt $record
            Remove-DoltRunImage -Record $record -Registry $Registry
        }
        throw 'The selected Dolt test process has already exited.'
    }
    try {
        if (-not (Test-DoltProcess -Record $record -Instance $instance) -or
                -not (Test-DoltListener -LocalPort $record.port -Identifier $record.processId)) {
            throw 'The live process owner, incarnation, run directory, or listener no longer matches the receipt.'
        }
        if (-not $record.published) {
            Invoke-DoltReconciliation -History @($record)
            throw 'The selected interrupted Dolt startup was reconciled without publishing a result.'
        }
        if ($record.schema -eq 2) { Stop-DoltAuthority -Record $record -PublishedChild $instance }
        else { Stop-DoltLegacyProcess -Record $record -Instance $instance }
        if (-not $instance.WaitForExit(5000) -or
            @(Get-DoltListener -LocalPort $record.port).Where({ $_.processId -eq $record.processId }).Count) {
            throw 'The selected Dolt child or listener did not exit.'
        }
        $record.state = 'Stopped'
        Save-DoltReceipt -Root $record.root -Receipt $record
        Remove-DoltRunImage -Record $record -Registry $Registry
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

$restart = $Operation -eq 'Restart'
if ($restart) {
    if (-not $IsWindows -or -not $privateInvocation -or $StoppedRunId -cnotmatch '^[0-9a-f]{32}$' -or -not $ResultPath) {
        throw 'The private Windows restart requires one stopped run, a live caller, invocation and result path.'
    }
} elseif ($PSBoundParameters.ContainsKey('StoppedRunId')) {
    throw 'A stopped run ID is accepted only by private Windows restart.'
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
    if ($Operation -notin @('Start','ResolveBinary')) { throw 'This worktree has no Dolt test instance registry.' }
    [void][IO.Directory]::CreateDirectory($registry)
}
if ($Operation -ne 'ResolveBinary') { Initialize-DoltContainment }
$lock = Enter-DoltRegistry -Path (Join-Path $registry 'registry.lock')
try {
    if ($Operation -eq 'ResolveBinary') {
        Get-DoltBinary -Registry $registry | ConvertTo-Json -Compress
        return
    }

    $history = @(Read-DoltReceipt -Registry $registry)
    if ($Operation -ceq 'Start') { Invoke-DoltReconciliation -History $history -CurrentInvocation $InvocationId }
    switch ($Operation) {
        { $_ -cin @('Start','Restart') } {
            $callerIdentifier = if ($privateInvocation) { $CallerProcessId } else { $PID }
            $caller = Get-Process -Id $callerIdentifier -ErrorAction Stop
            try {
                $callerBirth = Get-DoltProcessBirth -Instance $caller
                if (-not $callerBirth -or (Get-DoltProcessOwner -Identifier $caller.Id) -cne $owner) {
                    throw 'The reported Dolt launch caller does not match the current owner.'
                }
            } finally { $caller.Dispose() }
            $callId = if ($privateInvocation) { $InvocationId } else { [guid]::NewGuid().ToString('N') }
            $predecessor = $null
            if ($restart) {
                if (@($history | Where-Object { $_.schema -eq 2 -and $_.invocation -ceq $callId }).Count) {
                    throw 'Dolt restart invocation has already been used.'
                }
                $predecessor = Get-DoltRestartPredecessor -History $history -Registry $registry -RunId $StoppedRunId -Owner $owner
            }
            $artifact = Get-DoltBinary -Registry $registry
            if ($predecessor -and ($artifact.path -cne $predecessor.binary -or $artifact.sha256 -cne $predecessor.binarySha256)) {
                throw 'Dolt restart wrong-pin: the stopped run image differs from the pinned worktree runtime.'
            }
            $resultDirectory = $resultStream = $null
            try {
                if ($restart) {
                    $ResultPath = Get-DoltRestartResultPath -Path $ResultPath -Repository $repository
                    $resultParent = [IO.Path]::GetDirectoryName($ResultPath)
                    $parentIdentity = ''
                    $resultDirectory = [DoltTestNativeContainment]::HoldWindowsStoreDirectory($resultParent,[ref]$parentIdentity)
                    $resultStream = [IO.File]::Open($ResultPath,[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::Write,[IO.FileShare]::None)
                    if ($resultStream.Length -ne 0) { throw 'Dolt restart result destination must be empty.' }
                }
                $startArguments = @{
                    Repository=$repository; Registry=$registry; Artifact=$artifact; History=$history
                    Invocation=$callId; CallerId=$callerIdentifier; CallerBirth=$callerBirth; Owner=$owner
                    PrivateResult=$ResultPath; AwaitConfirmation=$privateInvocation; Predecessor=$predecessor; RestartResult=$resultStream
                }
                Start-DoltOwnedProcess @startArguments
            } finally {
                if ($resultStream) { $resultStream.Dispose() }
                if ($resultDirectory) { $resultDirectory.Dispose() }
            }
        }
        'Stop' {
            $value = Stop-DoltInstance -History $history -SelectedPort $Port -SelectedProcessId $ProcessId -Registry $registry -Owner $owner
            Write-DoltTestResult -Path $ResultPath -Value $value
        }
        default {
            Complete-DoltStartup -History $history -Invocation $InvocationId -CallerId $CallerProcessId `
                -ResultFile $ResultPath -CurrentOwner $owner -Abandon ($Operation -eq 'Abandon') -Registry $registry -Repository $repository
        }
    }
} finally { $lock.Dispose() }
