# 2026-11-24, TR-MCP-FEDERATION-013 and TEST-MCP-234.
# Shared supervisor and controller identity and process containment observations.
# 2026-11-26, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance.
# Keep the retained Windows store path separate from the fresh run log path.

function Initialize-DoltContainment {
    if (-not ('DoltTestNativeContainment' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot 'DoltTestNativeContainment.cs') -CompilerOptions '/nullable:enable'
    }
}

function Get-DoltLinuxStat {
    param([int]$Identifier)

    try {
        $raw = [IO.File]::ReadAllText("/proc/$Identifier/stat")
        $fields = $raw.Substring($raw.LastIndexOf(') ') + 2) -split ' '
        [pscustomobject]@{state=$fields[0];parent=[int]$fields[1];group=[int]$fields[2];session=[int]$fields[3];birth=[long]$fields[19]}
    } catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { return }
}

function Get-DoltProcessOwner {
    param([int]$Identifier)

    if ($IsWindows) {
        if ($Identifier -eq $PID) {
            return [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        }
        $row = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$Identifier" -ErrorAction Stop
        if (-not $row) { return }
        $owner = Invoke-CimMethod -InputObject $row -MethodName GetOwnerSid -ErrorAction Stop
        if ($owner.ReturnValue -eq 0) { return $owner.Sid }
    } else {
        try {
            $raw = [IO.File]::ReadAllText("/proc/$Identifier/status")
            $identity = [regex]::Match($raw, '(?m)^Uid:\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*$')
            if ($identity.Success) {
                return (@($identity.Groups[1].Value,$identity.Groups[2].Value,$identity.Groups[3].Value,$identity.Groups[4].Value) -join ':')
            }
        } catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { return }
    }
}

function Get-DoltProcessBirth {
    param([Diagnostics.Process]$Instance)
    if ($IsWindows) { return $Instance.StartTime.ToUniversalTime().Ticks }
    $stat = Get-DoltLinuxStat -Identifier $Instance.Id
    if ($stat) { return $stat.birth }
}

function Get-DoltJobName {
    param([string]$RunId)
    return "Local\QBrainDoltTest-$RunId"
}

function Get-DoltGroupMember {
    <#
    .SYNOPSIS
    Reads the live processes contained by a Dolt supervisor.
    .PARAMETER GroupId
    The dedicated supervisor's process and Linux session ID.
    .PARAMETER SessionOnly
    Requires kernel session membership, without accepting parent PID alone.
    .NOTES
    2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    Recovery after supervisor exit uses session membership because a parent PID alone is unsafe.
    #>
    param([int]$GroupId, [switch]$SessionOnly)

    foreach ($folder in [IO.Directory]::EnumerateDirectories('/proc')) {
        $identifier = 0
        if (-not [int]::TryParse([IO.Path]::GetFileName($folder), [ref]$identifier) -or $identifier -eq $GroupId) { continue }
        $stat = Get-DoltLinuxStat -Identifier $identifier
        if ($stat -and ($stat.session -eq $GroupId -or (-not $SessionOnly -and $stat.parent -eq $GroupId)) -and
                $stat.state -notin @('Z','X')) {
            [pscustomobject]@{id=$identifier;birth=$stat.birth}
        }
    }
}

function Stop-DoltLinuxGroup {
    <#
    .SYNOPSIS
    Drains live members of the owned Dolt containment boundary through PID handles.
    .PARAMETER GroupId
    The dedicated supervisor's process and Linux session ID.
    .PARAMETER Owner
    The UID identities required for every signal.
    .PARAMETER SessionOnly
    Requires session membership during both selection and the PID handle identity check.
    .NOTES
    2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    Keep the live supervisor's adopted-descendant cleanup while allowing verified session-only recovery.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([int]$GroupId, [string]$Owner, [switch]$SessionOnly)

    if (-not $PSCmdlet.ShouldProcess([string]$GroupId, 'terminate and verify the exact Dolt fixture session members')) { return }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $members = @(Get-DoltGroupMember -GroupId $GroupId -SessionOnly:$SessionOnly)
        if ($members.Count -eq 0) { return }
        $signal = if ($clock.Elapsed.TotalMilliseconds -lt 500) { 15 } else { 9 }
        foreach ($member in $members) {
            $descriptor = [DoltTestNativeContainment]::OpenPid($member.id, 0)
            if ($descriptor -lt 0) { continue }
            $handle = [Microsoft.Win32.SafeHandles.SafeFileHandle]::new([IntPtr]$descriptor,$true)
            try {
                $live = Get-DoltLinuxStat -Identifier $member.id
                if ($live -and $live.birth -eq $member.birth -and
                        ($live.session -eq $GroupId -or (-not $SessionOnly -and $live.parent -eq $GroupId)) -and
                        (Get-DoltProcessOwner -Identifier $member.id) -ceq $Owner) {
                    [void][DoltTestNativeContainment]::SignalPid($handle,$signal,[IntPtr]::Zero,0)
                }
            } finally { $handle.Dispose() }
        }
        Start-Sleep -Milliseconds 50
    } while ($clock.Elapsed.TotalSeconds -lt 6)
    throw "Owned Dolt process session $GroupId did not drain within its deadline."
}

function Get-DoltServerArgument {
    param([string]$Root, [int]$LocalPort, [string]$StoreRoot)

    $data = if ($StoreRoot) { $StoreRoot } else { Join-Path $Root 'data' }

    @('--out-and-err',(Join-Path $Root 'server.log'),'sql-server','--host','127.0.0.1','--port',"$LocalPort",
        '--data-dir',$data)
    if ($IsLinux) { @('--socket','dolt.sock') }
}

function Save-DoltRunState {
    <#
    .SYNOPSIS
    Publish a complete Dolt run-state record by replacing it with its sibling draft.
    .PARAMETER Path
    The owned journal path.
    .PARAMETER Value
    The state to serialize before attempting replacement.
    .PARAMETER DraftPath
    The sibling staging path. Ownership receipts retain their existing ownership.next name.
    .NOTES
    2026-11-27, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
    Share the existing short Windows access-denied retry across worker and ownership records, retaining the original error if the retry fails.
    #>
    param([string]$Path, [System.Collections.IDictionary]$Value, [string]$DraftPath = ($Path + '.next'))

    [IO.File]::WriteAllText($DraftPath, ($Value | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
    if (-not $IsWindows) {
        [IO.File]::Move($DraftPath, $Path, $true)
        return
    }

    # Windows can deny replacement while a reader holds the destination, even with delete sharing.
    $retryDelays = @(20, 40, 80)
    $firstError = $null
    for ($attempt = 0; ; $attempt++) {
        try {
            [IO.File]::Move($DraftPath, $Path, $true)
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

function Read-DoltRunState {
    <#
    .SYNOPSIS
    Reads one published Dolt journal as an object.
    .PARAMETER Path
    The path of the published journal.
    .PARAMETER RequireUnlocked
    Reads the published snapshot while denying writers and permitting readers and atomic replacement.
    .NOTES
    2026-11-28, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.
    Startup checks presence and an available lock in the same open. Later readers still
    permit atomic journal replacement. Read and parse failures propagate.
    #>
    param([string]$Path, [switch]$RequireUnlocked)

    $share = if ($RequireUnlocked) { ([IO.FileShare]::Read -bor [IO.FileShare]::Delete) }
        else { [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete }
    try { $stream = [IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,$share) }
    catch [IO.IOException] {
        if ($RequireUnlocked) { return }
        throw
    }
    $reader = [IO.StreamReader]::new($stream)
    try { $json = $reader.ReadToEnd() }
    finally { $reader.Dispose() }
    return $json | ConvertFrom-Json -AsHashtable
}
