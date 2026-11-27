<#
.SYNOPSIS
Shared exact-name SCM, ACL and process observations for the two Windows Task008 verification adapters.
.NOTES
2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
TR-MCP-FEDERATION-013, TEST-MCP-234. Keep the native fixtures on one observation boundary.
#>

function Get-ProbeService {
    <#
    .SYNOPSIS
    Reads only the derived run-owned SCM record.
    #>
    Get-CimInstance -ClassName Win32_Service -Filter "Name='$serviceName'"
}

function Invoke-ProbeScm {
    <#
    .SYNOPSIS
    Runs one selected SCM operation for the derived service only.
    .PARAMETER Operation
    Selected exact-name SCM operation.
    .PARAMETER Arguments
    Additional arguments for the SCM operation.
    #>
    param(
        [ValidateSet('qc','qfailure','qsidtype','sidtype','start','stop','config','delete')]
        [string] $Operation,
        [string[]] $Arguments = @()
    )
    $result = & "$env:SystemRoot/System32/sc.exe" $Operation $serviceName @Arguments 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "SCM $Operation failed for $serviceName (exit $LASTEXITCODE). $result" }
    return $result
}

function Set-ProbeAcl {
    <#
    .SYNOPSIS
    Applies and reads back a scoped directory ACL.
    .PARAMETER Directory
    A regular directory freshly created by this probe.
    .PARAMETER ServiceSid
    Exact service SID, when staged files are ready for LocalService.
    .PARAMETER Rights
    Selected access rights for the run-owned service.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [string] $Directory, [Security.Principal.SecurityIdentifier] $ServiceSid,
        [Security.AccessControl.FileSystemRights] $Rights = 'ReadAndExecute'
    )
    $item = Get-Item -LiteralPath $Directory
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Not a regular fixture directory: $Directory"
    }

    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $entries = [ordered]@{'S-1-5-18'='FullControl'; 'S-1-5-32-544'='FullControl'}
    if ($ServiceSid) { $entries[$ServiceSid.Value] = $Rights }
    foreach ($entry in $entries.GetEnumerator()) {
        $sid = [Security.Principal.SecurityIdentifier]::new($entry.Key)
        $rule = [Security.AccessControl.FileSystemAccessRule]::new(
            $sid, $entry.Value, 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        $acl.AddAccessRule($rule)
    }
    if ($PSCmdlet.ShouldProcess($Directory, 'Apply exact fixture ACL')) {
        Set-Acl -LiteralPath $Directory -AclObject $acl
    }
    $actual = Get-Acl -LiteralPath $Directory
    $rules = @($actual.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
    if (-not $actual.AreAccessRulesProtected -or $rules.Count -ne $entries.Count) {
        throw "Unexpected fixture ACL at $Directory."
    }
    foreach ($rule in $rules) {
        if (-not $entries.Contains($rule.IdentityReference.Value) -or $rule.AccessControlType -ne 'Allow' -or
                $rule.IsInherited -or ($rule.FileSystemRights -band ([Security.AccessControl.FileSystemRights]$entries[$rule.IdentityReference.Value])) -ne
                ([Security.AccessControl.FileSystemRights]$entries[$rule.IdentityReference.Value])) {
            throw "Unexpected fixture access rule at $Directory."
        }
    }
    return $actual.Sddl
}

function Get-ProbeImageProcess {
    <#
    .SYNOPSIS
    Reads birth identities only for processes using the exact staged executable.
    .PARAMETER Executable
    Exact copied fixture executable path.
    #>
    param([string] $Executable)
    $native = [IO.Path]::GetFullPath($Executable)
    $escaped = $native.Replace('\','\\')
    Get-CimInstance -ClassName Win32_Process -Filter "ExecutablePath='$escaped'" |
        Where-Object ExecutablePath -EQ $native |
        Select-Object ProcessId, ParentProcessId, CreationDate
}

function Wait-ProbeScmState {
    <#
    .SYNOPSIS
    Polls actual SCM state for at most the requested observation period.
    .PARAMETER Expected
    Exact expected SCM state or Absent if unregistered.
    .PARAMETER Seconds
    Time window for this observation.
    #>
    param([string] $Expected,[int] $Seconds)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $found = Get-ProbeService
        $state = if ($found) { $found.State } else { 'Absent' }
        if ($state -eq $Expected) { break }
        Start-Sleep -Milliseconds 200
    } while ($watch.Elapsed.TotalSeconds -lt $Seconds)
    return [pscustomobject]@{ state=$state; elapsedMilliseconds=$watch.ElapsedMilliseconds }
}

function Wait-ProbeOwnedImageDrain {
    <#
    .SYNOPSIS
    Observes natural exit of both exact staged images after SCM reaches a terminal state.
    .PARAMETER WrapperImage
    The exact staged WinSW executable path.
    .PARAMETER ChildImage
    The exact staged Dolt executable path.
    .PARAMETER Seconds
    The bounded observation interval. Never signals or enumerates unrelated processes.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    TR-MCP-FEDERATION-013 and TEST-MCP-234. SCM Stopped can precede natural wrapper image exit.
    #>
    param([string]$WrapperImage,[string]$ChildImage,[ValidateRange(1,10)][int]$Seconds=10)

    $watch=[Diagnostics.Stopwatch]::StartNew()
    $state='Timeout'
    $emptySamples=0
    $samples=0
    do {
        $wrappers=@(Get-ProbeImageProcess -Executable $WrapperImage)
        $children=@(Get-ProbeImageProcess -Executable $ChildImage)
        if ($samples -eq 0) {
            $firstWrappers=$wrappers
            $firstChildren=$children
        }
        $samples++
        if ($wrappers.Count -eq 0 -and $children.Count -eq 0) {
            $emptySamples++
            if ($emptySamples -eq 2) {
                $state='Drained'
                break
            }
        } elseif ($emptySamples -gt 0) {
            $state='Reappeared'
            break
        }
        Start-Sleep -Milliseconds 200
    } while ($watch.Elapsed.TotalSeconds -lt $Seconds)

    [pscustomobject]@{ state=$state; elapsedMilliseconds=$watch.ElapsedMilliseconds
        consecutiveEmptySamples=$emptySamples; samples=$samples
        wrapperRemaining=$wrappers.Count; childRemaining=$children.Count
        firstWrappers=$firstWrappers; firstChildren=$firstChildren
        finalWrappers=$wrappers; finalChildren=$children }
}

function Stop-ProbeExactImage {
    <#
    .SYNOPSIS
    Compensates for a failed SCM stop by terminating only the verified fixture image birth.
    .PARAMETER Executable
    Exact copied test image in the already-verified scoped root.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Executable)

    $observed=@(Get-ProbeImageProcess -Executable $Executable)
    if ($observed.Count -eq 0) { return }
    if ($observed.Count -ne 1) { throw "Unexpected process count for $Executable." }
    $process=[Diagnostics.Process]::GetProcessById($observed[0].ProcessId)
    try {
        $handle=$process.SafeHandle
        $birthDelta=$process.StartTime.ToUniversalTime() - $observed[0].CreationDate.ToUniversalTime()
        if ($handle.IsInvalid -or $process.HasExited -or [Math]::Abs($birthDelta.TotalMilliseconds) -gt 1 -or
                $process.MainModule.FileName -ne [IO.Path]::GetFullPath($Executable)) {
            throw "Exact fixture birth changed before compensation: $Executable."
        }
        if ($PSCmdlet.ShouldProcess($Executable,'Stop stranded fixture process with the matching process birth')) {
            $process.Kill()
            if (-not $process.WaitForExit(10000)) { throw "Exact fixture process still live: $Executable." }
        }
    } finally { $process.Dispose() }
}

function Get-ProbeEventSource {
    <#
    .SYNOPSIS
    Observes the exact classic EventLog source name and its registration identity.
    .PARAMETER Name
    Exact source name to query across classic logs using a read-only registry handle.
    #>
    param([string]$Name)

    $nativeRoot='SYSTEM\CurrentControlSet\Services\EventLog'
    $logs=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($nativeRoot,$false)
    if (-not $logs) { throw 'Classic Windows EventLog registry root is unavailable.' }
    try {
        foreach ($channel in $logs.GetSubKeyNames()) {
            if ($channel -eq $Name) { throw "A classic Windows event log already uses the exact name $Name." }
            $source=$logs.OpenSubKey("$channel\$Name",$false)
            if (-not $source) { continue }
            try {
                $values=@($source.GetValueNames() | Sort-Object | ForEach-Object {
                    [pscustomobject]@{ name=$_; kind=[string]$source.GetValueKind($_)
                        data=$source.GetValue($_,$null,'DoNotExpandEnvironmentNames') }
                })
                [pscustomobject]@{ name=$source.Name.Split('\')[-1]; channel=$channel
                    identity=([pscustomobject]@{channel=$channel; values=$values} | ConvertTo-Json -Depth 7 -Compress) }
            } finally { $source.Dispose() }
        }
    } finally { $logs.Dispose() }
}

function Get-ProbeExactEventSource {
    <#
    .SYNOPSIS
    Selects an exact Application source or refuses contradictory ownership evidence.
    .PARAMETER Name
    Exact disposable SCM service and Event Log source name.
    .PARAMETER Sources
    Windows registrations observed under the exact name in every classic log.
    .PARAMETER ExpectedIdentity
    The captured typed settings fingerprint, if a cleanup is being authorized.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    TR-MCP-FEDERATION-013 and TEST-MCP-234. Distinguish absence from unsafe ownership.
    #>
    param([string]$Name,[object[]]$Sources,[string]$ExpectedIdentity)

    if (-not $Sources.Count) { return }
    if ($Sources.Count -ne 1 -or $Sources[0].channel -cne 'Application' -or
            $Sources[0].name -cne $Name -or
            ($ExpectedIdentity -and $Sources[0].identity -cne $ExpectedIdentity)) {
        throw "Refusing contradictory EventLog source ownership for $Name."
    }
    return $Sources[0]
}

function Wait-ProbeEventLogSource {
    <#
    .SYNOPSIS
    Polls for the exact new Application source, failing closed on an inconsistent observation.
    .PARAMETER Name
    Exact fixture source name.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    TR-MCP-FEDERATION-013 and TEST-MCP-234. Bound registry visibility readback.
    #>
    param([string]$Name)

    $clock=[Diagnostics.Stopwatch]::StartNew()
    do {
        $observed=Get-ProbeExactEventSource -Name $Name -Sources @(Get-ProbeEventSource -Name $Name)
        if ($observed) { return $observed }
        Start-Sleep -Milliseconds 125
    } while ($clock.Elapsed.TotalSeconds -lt 2)
}

function Register-ProbeEventLogSource {
    <#
    .SYNOPSIS
    Registers only the fixture's exact unused source in the existing Application log.
    .PARAMETER Name
    The exact name of the independently attributed stopped fixture service.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    TR-MCP-FEDERATION-013 and TEST-MCP-234. Use Windows native EventLog installation.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([ValidatePattern('\AQBrainDoltPh0[a-f0-9]{12}[HAB]\z',Options=[Text.RegularExpressions.RegexOptions]::None)][string]$Name)

    if (@(Get-ProbeEventSource -Name $Name).Count) {
        throw "The source appeared before explicit fixture registration: $Name"
    }
    if ($PSCmdlet.ShouldProcess($Name,'Register exact disposable Application EventLog source')) {
        [Diagnostics.EventLog]::CreateEventSource($Name,'Application')
    }
}

function Confirm-ProbeEventSource {
    <#
    .SYNOPSIS
    Pairs a new exact Application source with the stopped, exact SCM wrapper.
    .PARAMETER AllowFixtureRegistration
    Permit fallback registration only after successful WinSW installation and policy readback.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    TR-MCP-FEDERATION-013 and TEST-MCP-234. Retain source creator and identity for cleanup.
    #>
    param([switch]$AllowFixtureRegistration)

    $actual=Get-ProbeService
    if (-not $actual -or $actual.State -cne 'Stopped' -or
            [IO.Path]::GetFullPath($actual.PathName.Trim('"')) -ne [IO.Path]::GetFullPath($winSw)) {
        throw "Cannot attribute the EventLog source for $serviceName to the copied stopped wrapper."
    }
    $source=Wait-ProbeEventLogSource -Name $serviceName
    if ($source) {
        return [pscustomobject]@{name=$serviceName;channel=$source.channel;identity=$source.identity;actor='WinSW'}
    }
    if (-not $AllowFixtureRegistration) { return }

    Register-ProbeEventLogSource -Name $serviceName
    $source=Wait-ProbeEventLogSource -Name $serviceName
    if (-not $source) {
        throw "The explicitly registered Application EventLog source was not observable for $serviceName."
    }
    return [pscustomobject]@{name=$serviceName;channel=$source.channel;identity=$source.identity;actor='FixtureAdapter'}
}

function Remove-ProbeEventSource {
    <#
    .SYNOPSIS
    Removes only an attributed fixture source after its SCM registration is gone.
    .PARAMETER Identity
    The classic source registration identity observed after exact owned WinSW install.
    .PARAMETER EventReceipt
    The retained runtime receipt for the exact owned service events.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Identity,[string]$EventReceipt)

    if ($serviceName -cnotmatch '\AQBrainDoltPh0[a-f0-9]{12}[HAB]\z' -or (Get-ProbeService)) {
        throw 'EventLog cleanup requires the exact retired disposable SCM identity.'
    }
    $sources=@(Get-ProbeEventSource -Name $serviceName)
    if (-not $sources.Count) { return }
    if ([string]::IsNullOrWhiteSpace($Identity)) {
        throw "Refusing to remove unattributed EventLog source $serviceName."
    }
    [void](Get-ProbeExactEventSource -Name $serviceName -Sources $sources -ExpectedIdentity $Identity)
    if ($PSCmdlet.ShouldProcess($serviceName,'Retain owned events and remove exact Application EventLog source registration')) {
        $events=@(Get-WinEvent -FilterHashtable @{LogName='Application';ProviderName=$serviceName} -ErrorAction SilentlyContinue |
            Select-Object TimeCreated,Id,LevelDisplayName,Message)
        [IO.File]::WriteAllText($EventReceipt,(ConvertTo-Json -InputObject $events -Depth 5))
        [Diagnostics.EventLog]::DeleteEventSource($serviceName)
        if (@(Get-ProbeEventSource -Name $serviceName).Count) {
            throw "Exact EventLog source still registered after cleanup for $serviceName."
        }
    }
}
