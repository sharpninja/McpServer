#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidateSet('Start','Stop')][string]$Operation,
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [int]$Port,
    [int]$ProcessId,
    [string]$ResultPath
)

<#
.SYNOPSIS
Starts or stops one repository-owned, ordinary-user Dolt SQL test process.
.DESCRIPTION
2026-11-24, TR-MCP-FEDERATION-013, TEST-MCP-234;
ac-StartIsolatedDoltTestInstance, ac-StopOwnedDoltTestInstance, ac-DoltTestInstanceStartupCleansUp.
Starts the checksum-pinned x64 Dolt 2.7.4 executable on a random loopback port.
Serializes registry updates, retains terminal receipts, and verifies exact ownership before stop.
Server data and logs stay in the run directory. The script never invokes SCM or elevation.
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Enter-DoltRegistry {
    param([string]$Path)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        try { return [IO.File]::Open($Path, 'OpenOrCreate', 'ReadWrite', 'None') }
        catch [IO.IOException] {
            if ($clock.Elapsed.TotalSeconds -ge 90) { throw }
            Start-Sleep -Milliseconds 100
        }
    } while ($true)
}

function Save-DoltReceipt {
    param([string]$Root, [System.Collections.IDictionary]$Receipt)
    $newPath = Join-Path $Root 'ownership.next'
    $receiptPath = Join-Path $Root 'ownership.json'
    [IO.File]::WriteAllText($newPath, ($Receipt | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($newPath, $receiptPath, $true)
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
        if ($record.schema -ne 1 -or $record.runId -cne $folder.Name -or $record.root -cne $folder.FullName -or
                $record.state -notin @('Starting','Failed','Ready','Stopped','Stale') -or
                $record.port -isnot [long] -or $record.port -lt 1024 -or $record.port -gt 65535 -or
                $record.processId -isnot [long] -or $record.processId -lt 0 -or $record.processId -gt [int]::MaxValue -or
                $record.published -isnot [bool] -or ($record.published -and $record.processId -eq 0)) {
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
        Invoke-WebRequest -Uri "https://github.com/dolthub/dolt/releases/download/v2.7.4/$archiveName" -OutFile $download -TimeoutSec 60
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

function Get-DoltServerArgument {
    param([string]$Root, [int]$LocalPort)
    $data = Join-Path $Root 'data'
    $log = Join-Path $Root 'server.log'
    @('--out-and-err', $log, 'sql-server','--host','127.0.0.1','--port',"$LocalPort",'--data-dir',$data)
    if ($IsLinux) { @('--socket', 'dolt.sock') }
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

function Get-DoltBirth {
    param([Diagnostics.Process]$Instance)
    if ($IsWindows) { return $Instance.StartTime.ToUniversalTime().Ticks }
    # On Linux, /proc stat starttime is a boot-relative tick count, independent of wall-clock changes.
    $fields = (([IO.File]::ReadAllText("/proc/$($Instance.Id)/stat") -replace '^.*\)\s+', '') -split '\s+')
    return [long]$fields[19]
}

function Test-DoltProcess {
    param([System.Collections.IDictionary]$Record, [Diagnostics.Process]$Instance)
    if ($Instance.HasExited -or (Get-DoltBirth -Instance $Instance) -ne $Record.birth) { return $false }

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
    param([string]$Binary, [string]$Root, [int]$LocalPort)

    $start = [Diagnostics.ProcessStartInfo]::new($Binary)
    $start.WorkingDirectory = $Root
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment['DOLT_DISABLE_EVENT_FLUSH'] = '1'
    foreach ($argument in @('--host','127.0.0.1','--port',"$LocalPort",'--no-tls','sql','-q','SELECT 1 AS ready','-r','csv')) {
        [void]$start.ArgumentList.Add($argument)
    }
    $client = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $client.StandardOutput.ReadToEndAsync()
        $stderr = $client.StandardError.ReadToEndAsync()
        if (-not $client.WaitForExit(5000)) {
            $client.Kill($true)
            if (-not $client.WaitForExit(5000)) { throw 'Dolt SQL probe cleanup did not finish.' }
            throw 'Dolt SQL readiness exceeded five seconds.'
        }
        if ($client.ExitCode -ne 0) { throw "Dolt SQL readiness exited $($client.ExitCode): $($stderr.GetAwaiter().GetResult())" }
        if ($stdout.GetAwaiter().GetResult().Trim() -cnotmatch '^ready\r?\n1$') { throw 'Dolt SQL readiness returned an unexpected result.' }
    } finally { $client.Dispose() }
}

function Initialize-DoltPidHandle {
    if (-not $IsLinux -or ('DoltTestPidHandle' -as [type])) { return }
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

/// <summary>2026-11-24, TR-MCP-FEDERATION-013. Signals the Linux process identity held open by a pidfd.</summary>
public static class DoltTestPidHandle
{
    /// <summary>Opens a stable handle for the process currently at pid.</summary>
    [DllImport("libc", EntryPoint="pidfd_open", SetLastError=true)]
    public static extern int Open(int pid, uint flags);

    /// <summary>Sends a signal to the exact process referenced by an open handle.</summary>
    [DllImport("libc", EntryPoint="pidfd_send_signal", SetLastError=true)]
    public static extern int Signal(SafeFileHandle handle, int signal, nint info, uint flags);
}
'@
}

function Open-DoltPidHandle {
    param([Diagnostics.Process]$Instance)
    if ($IsWindows) {
        # Force the managed Process to retain its native handle before any validation.
        return $Instance.SafeHandle
    }
    $descriptor = [DoltTestPidHandle]::Open($Instance.Id, 0)
    if ($descriptor -lt 0) { throw "Could not open a stable handle for Dolt test PID $($Instance.Id)." }
    return [Microsoft.Win32.SafeHandles.SafeFileHandle]::new([IntPtr]$descriptor, $true)
}

function Stop-DoltOwnedProcess {
    [CmdletBinding(SupportsShouldProcess)]
    param([Diagnostics.Process]$Instance, [Runtime.InteropServices.SafeHandle]$Handle)
    if (-not $PSCmdlet.ShouldProcess([string]$Instance.Id, 'stop the exact owned Dolt test process')) { return }
    if ($Instance.HasExited) { return }
    if ($IsWindows) { $Instance.Kill() }
    elseif ([DoltTestPidHandle]::Signal($Handle, 15, 0, 0) -ne 0 -and -not $Instance.HasExited) { throw "Could not signal owned Dolt PID $($Instance.Id)." }
    if (-not $Instance.WaitForExit(5000)) {
        if ($IsLinux -and [DoltTestPidHandle]::Signal($Handle, 9, 0, 0) -ne 0 -and -not $Instance.HasExited) {
            throw "Could not force-stop owned Dolt PID $($Instance.Id)."
        }
        if (-not $Instance.WaitForExit(5000)) { throw "Owned Dolt PID $($Instance.Id) remained alive." }
    }
}

function Start-DoltOwnedProcess {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Registry, [System.Collections.IDictionary]$Artifact, [object[]]$History)

    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $reservation = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
        try {
            $reservation.Start()
            $candidate = ([Net.IPEndPoint]$reservation.LocalEndpoint).Port
        } finally { $reservation.Stop() }
        if ($History.Where({ $_.published -and $_.port -eq $candidate }).Count -gt 0) { continue }

        $runId = [guid]::NewGuid().ToString('N')
        $root = Join-Path $Registry $runId
        if (-not $PSCmdlet.ShouldProcess($root, 'start one isolated loopback Dolt test process')) { return }
        $data = Join-Path $root 'data'
        [void][IO.Directory]::CreateDirectory($data)
        $record = [ordered]@{
            schema=1; state='Starting'; published=$false; runId=$runId; root=$root; processId=0; port=$candidate
            binary=$Artifact.path; binarySha256=$Artifact.sha256; birth=0
        }
        Save-DoltReceipt -Root $root -Receipt $record
        $instance = $null
        $handle = $null
        try {
            $argumentLine = @(Get-DoltServerArgument -Root $root -LocalPort $candidate) |
                ForEach-Object { if ($_ -match '[/\\]') { '"' + $_ + '"' } else { $_ } }
            if ($IsWindows) {
                # ShellExecute opens a hidden console without inheriting Nuke's pipes.
                # Dolt opens the persistent server log itself through --out-and-err.
                $launch = [Diagnostics.ProcessStartInfo]::new($Artifact.path, ($argumentLine -join ' '))
                $launch.WorkingDirectory = $data
                $launch.UseShellExecute = $true
                $launch.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
                # Dolt 2.7.4 otherwise launches a detached send-metrics process at exit.
                # ShellExecute inherits this short-lived runner's environment.
                $previousEventFlush = [Environment]::GetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH')
                try {
                    [Environment]::SetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH', '1')
                    $instance = [Diagnostics.Process]::Start($launch)
                } finally {
                    [Environment]::SetEnvironmentVariable('DOLT_DISABLE_EVENT_FLUSH', $previousEventFlush)
                }
            } else {
                $inputPath = Join-Path $root 'launcher.stdin'
                [IO.File]::WriteAllBytes($inputPath, [byte[]]::new(0))
                $instance = Start-Process -FilePath $Artifact.path -ArgumentList $argumentLine -WorkingDirectory $data -PassThru `
                    -RedirectStandardInput $inputPath -RedirectStandardOutput (Join-Path $root 'launcher.stdout.log') `
                    -RedirectStandardError (Join-Path $root 'launcher.stderr.log') -Environment @{ DOLT_DISABLE_EVENT_FLUSH='1' }
            }
            $handle = Open-DoltPidHandle -Instance $instance
            $record.processId = $instance.Id
            $record.birth = Get-DoltBirth -Instance $instance
            Save-DoltReceipt -Root $root -Receipt $record
            if ($History.Where({ $_.published -and $_.processId -eq $instance.Id }).Count -gt 0) { throw 'The new process ID was previously issued.' }

            $clock = [Diagnostics.Stopwatch]::StartNew()
            do {
                if ($instance.HasExited) { throw "Dolt child exited before readiness with code $($instance.ExitCode)." }
                if (Test-DoltListener -LocalPort $candidate -Identifier $instance.Id) { break }
                Start-Sleep -Milliseconds 100
            } while ($clock.Elapsed.TotalSeconds -lt 10)
            if (-not (Test-DoltListener -LocalPort $candidate -Identifier $instance.Id) -or
                    -not (Test-DoltProcess -Record $record -Instance $instance)) { throw 'The exact Dolt child did not become ready.' }
            Invoke-DoltReadiness -Binary $Artifact.path -Root $root -LocalPort $candidate
            if (-not (Test-DoltListener -LocalPort $candidate -Identifier $instance.Id) -or
                    -not (Test-DoltProcess -Record $record -Instance $instance)) { throw 'The Dolt child lost ownership during SQL readiness.' }

            $record.state = 'Ready'
            $record.published = $true
            Save-DoltReceipt -Root $root -Receipt $record
            return [ordered]@{ port=$candidate; processId=$instance.Id }
        } catch {
            if ($instance -and -not $instance.HasExited) {
                if (-not $handle -or ($IsLinux -and -not (Test-DoltProcess -Record $record -Instance $instance))) {
                    throw "Unable to prove ownership for failed-start cleanup in $root."
                }
                Stop-DoltOwnedProcess -Instance $instance -Handle $handle
            }
            $record.state = 'Failed'
            $record.error = $_.Exception.Message
            Save-DoltReceipt -Root $root -Receipt $record
        } finally {
            if ($handle -and $IsLinux) { $handle.Dispose() }
            if ($instance) { $instance.Dispose() }
        }
    }
    throw "Dolt test startup failed after three attempts. Retained run logs are under $Registry."
}

function Stop-DoltInstance {
    [CmdletBinding(SupportsShouldProcess)]
    param([object[]]$History, [int]$SelectedPort, [int]$SelectedProcessId, [string]$Registry)
    $matching = @($History | Where-Object {
        $_.published -and (($_.port -eq $SelectedPort) -or ($_.processId -eq $SelectedProcessId))
    })
    if ($matching.Count -ne 1) { throw 'The selector does not identify one owned Dolt test receipt in this worktree.' }
    $record = $matching[0]
    if ($record.state -cne 'Ready') { throw "The selected Dolt test receipt is $($record.state)." }
    if (-not $PSCmdlet.ShouldProcess($record.root, 'verify and stop the selected Dolt test instance')) { return }
    $runtime = (Join-Path $Registry 'runtime') + [IO.Path]::DirectorySeparatorChar
    if (-not $record.binary.StartsWith($runtime, [StringComparison]::Ordinal) -or
            (Get-FileHash -LiteralPath $record.binary -Algorithm SHA256).Hash -cne $record.binarySha256) {
        throw 'The selected Dolt binary path or checksum no longer matches the ownership receipt.'
    }
    $instance = Get-Process -Id $record.processId -ErrorAction Ignore
    if (-not $instance) {
        $record.state = 'Stale'
        Save-DoltReceipt -Root $record.root -Receipt $record
        throw 'The selected Dolt test process has already exited.'
    }

    $handle = $null
    try {
        $handle = Open-DoltPidHandle -Instance $instance
        if (-not (Test-DoltProcess -Record $record -Instance $instance) -or
                -not (Test-DoltListener -LocalPort $record.port -Identifier $record.processId)) {
            throw 'The live process, start identity, run directory, or listener no longer matches the receipt.'
        }
        Stop-DoltOwnedProcess -Instance $instance -Handle $handle
        if (@(Get-DoltListener -LocalPort $record.port).Where({ $_.processId -eq $record.processId }).Count -ne 0) {
            throw 'The selected Dolt test process still owns a listener.'
        }
        $record.state = 'Stopped'
        Save-DoltReceipt -Root $record.root -Receipt $record
        return [ordered]@{ port=[int]$record.port; processId=[int]$record.processId }
    } finally {
        if ($handle -and $IsLinux) { $handle.Dispose() }
        $instance.Dispose()
    }
}

if (-not ($IsWindows -or $IsLinux) -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'The Dolt test runner supports x64 Windows and Linux.'
}
if ($IsWindows -and ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run Dolt test instances under an ordinary Windows user.'
}
if ($IsLinux -and [IO.File]::ReadAllText('/proc/self/status') -match '(?m)^Uid:\s+0\s') {
    throw 'Run Dolt test instances under an ordinary Linux user.'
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
if ($Operation -eq 'Stop' -and -not (Test-Path -LiteralPath $registry -PathType Container)) { throw 'This worktree has no Dolt test instance registry.' }
[void][IO.Directory]::CreateDirectory($registry)
Initialize-DoltPidHandle
$lock = Enter-DoltRegistry -Path (Join-Path $registry 'registry.lock')
try {
    $history = @(Read-DoltReceipt -Registry $registry)
    $result = if ($Operation -eq 'Start') {
        $artifact = Get-DoltBinary -Registry $registry
        Start-DoltOwnedProcess -Registry $registry -Artifact $artifact -History $history
    } else {
        Stop-DoltInstance -History $history -SelectedPort $Port -SelectedProcessId $ProcessId -Registry $registry
    }
    $json = $result | ConvertTo-Json -Compress
    if ($ResultPath) { [IO.File]::WriteAllText($ResultPath, $json, [Text.UTF8Encoding]::new($false)) }
    else { $json }
} finally { $lock.Dispose() }
