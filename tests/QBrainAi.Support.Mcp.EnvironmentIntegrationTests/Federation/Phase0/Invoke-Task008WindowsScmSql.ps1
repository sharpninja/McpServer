<#
.SYNOPSIS
Supplies native SCM observations for Task008's disposable H/A/B verification.
.DESCRIPTION
Run-owned service names and paths derive from the same approved plan as the
restricted-account probe. The separate operator acquisition owns all operations and exact cleanup.
.PARAMETER RunId
Fresh 12-character lowercase hexadecimal ID of this test-run root.
.PARAMETER Operation
Fixed operation selected by the separate operator native acquisition.
.PARAMETER Peer
The logical H, A, or B peer; ignored during initialization.
.PARAMETER Ports
Three loopback ports reserved by the operator acquisition before initialization.
.PARAMETER Retired
Requires exact ownership proof for the stopped R12 run before Unregister.
.PARAMETER NativeAcquisition
Uses the fresh operator-owned fixture namespace on F:. Preview without it uses the historical fixture namespace.
.NOTES
2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
TR-MCP-FEDERATION-013, TEST-MCP-234. Bind the existing fixture and host assertions.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A[a-f0-9]{12}\z', Options = [Text.RegularExpressions.RegexOptions]::None)]
    [string]$RunId,
    [Parameter(Mandatory)]
    [ValidateSet('Initialize','Read','Start','Stop','Recover','Unregister','Unrelated')]
    [string]$Operation,
    [ValidateSet('H','A','B')]
    [string]$Peer='H',
    [ValidatePattern('\A\d{1,5},\d{1,5},\d{1,5}\z')]
    [string]$Ports,
    [switch]$Retired,
    [switch] $NativeAcquisition
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/Task008WindowsScmObservation.ps1"

$historicalRoot = 'E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527'
$artifactRoot = if ($NativeAcquisition) { 'F:/CodexArtifacts/McpServer/task008-windows-native' } else { $historicalRoot }
$originalDolt = 'E:/CodexArtifacts/McpServer/task001-b6-native-20261126T194352-r4/TestResults/dolt-test-instances/runtime/dolt-windows-amd64/bin/dolt.exe'
$winSha = '4EBD9DC3E817F80B2BD8C18F5BFE0D550241C1D08B57BD9694777A6E56A7B24F'
$doltSha = '6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A'
$runRoot = "$artifactRoot/TestResults/$RunId"

function Resolve-PeerLocation {
    <#
    .SYNOPSIS
    Selects the derived, exact service, data and binary paths for one peer.
    .PARAMETER Suffix
    Validated logical peer suffix H, A or B.
    #>
    param([string]$Suffix)
    $script:serviceName = 'QBrainDoltPh0' + $RunId + $Suffix
    $script:dataRoot = "$runRoot/FED-ATLAS-$Suffix"
    $script:toolRoot = "$runRoot/tools/$Suffix"
    $script:winSw = "$toolRoot/$serviceName.exe"
    $script:dolt = "$toolRoot/dolt.exe"
    $script:configurationPath = "$toolRoot/$serviceName.xml"
    $script:logRoot = "$dataRoot/logs"
}

function ConvertTo-PeerConfiguration {
    <#
    .SYNOPSIS
    Constructs the stock WinSW XML without exposing the fixture-only SQL secret.
    .PARAMETER Port
    Selected distinct loopback listener port.
    .PARAMETER SqlSecret
    Random backend-only test secret for the actual execution path.
    #>
    param([int]$Port,[string]$SqlSecret)
    $xml = [Xml.XmlDocument]::new()
    $root = $xml.CreateElement('service')
    [void]$xml.AppendChild($root)
    $items = [ordered]@{
        # 2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234: WinSW 2.12.0 requires description at install.
        id=$serviceName; name=$serviceName; description="Disposable Task008 Dolt SQL verification for $serviceName"
        executable=$dolt
        arguments="sql-server --host 127.0.0.1 --port $Port --data-dir $dataRoot/store --loglevel info"
        workingdirectory="$dataRoot/store"; logpath=$logRoot; startmode='Manual'; stoptimeout='60sec'
    }
    foreach ($item in $items.GetEnumerator()) {
        $element=$xml.CreateElement($item.Key)
        $element.InnerText=$item.Value
        [void]$root.AppendChild($element)
    }
    $account=$xml.CreateElement('serviceaccount')
    foreach ($value in @(@('domain','NT AUTHORITY'),@('user','LocalService'))) {
        $element=$xml.CreateElement($value[0])
        $element.InnerText=$value[1]
        [void]$account.AppendChild($element)
    }
    [void]$root.AppendChild($account)
    $log=$xml.CreateElement('log')
    $log.SetAttribute('mode','append')
    [void]$root.AppendChild($log)
    foreach ($delay in 10,20,60) {
        $failure=$xml.CreateElement('onfailure')
        $failure.SetAttribute('action','restart')
        $failure.SetAttribute('delay',"$delay sec")
        [void]$root.AppendChild($failure)
    }
    $privateProfile = $xml.CreateElement('env')
    $privateProfile.SetAttribute('name','DOLT_ROOT_PATH')
    $privateProfile.SetAttribute('value',"$dataRoot/profile")
    [void]$root.AppendChild($privateProfile)
    if ($SqlSecret) {
        $backend=$xml.CreateElement('env')
        $backend.SetAttribute('name','DOLT_ROOT_PASSWORD')
        $backend.SetAttribute('value',$SqlSecret)
        [void]$root.AppendChild($backend)
    }
    return $xml
}

function Get-VerifiedPeerRegistration {
    <#
    .SYNOPSIS
    Confirms exact on-disk wrapper bytes before interpreting the named SCM record.
    #>
    $configuration=Get-ProbeService
    if (-not $configuration) { return }
    if ([IO.Path]::GetFullPath($configuration.PathName.Trim('"')) -ne [IO.Path]::GetFullPath($winSw) -or
            $configuration.StartName -notin @('NT AUTHORITY\LocalService','NT AUTHORITY\LOCAL SERVICE') -or
            $configuration.StartMode -ne 'Manual' -or (Get-FileHash -LiteralPath $winSw).Hash -cne $winSha) {
        throw "Unexpected registration for $serviceName. No service mutation was issued."
    }
    return $configuration
}

function Get-PeerProcessOwner {
    <#
    .SYNOPSIS
    Checks the staged executable, parent, birth and LocalService token against one retained process handle.
    .PARAMETER Process
    CIM process retrieved by exact image path.
    .PARAMETER Image
    Expected staged wrapper or Dolt executable.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    Refuse stale or replaced PID readings and keep the actual parent edge.
    #>
    param($Process,[string]$Image)
    $native=[IO.Path]::GetFullPath($Image)
    $filter="ProcessId=$($Process.ProcessId)"
    $held=Get-Process -Id $Process.ProcessId -ErrorAction SilentlyContinue
    if (-not $held) { return }
    try {
        if ($held.SafeHandle.IsInvalid -or $held.HasExited) { return }
        $value=Get-CimInstance -ClassName Win32_Process -Filter $filter
        if (-not $value -or $value.ExecutablePath -ne $native -or
                $value.CreationDate -ne $Process.CreationDate -or $value.ParentProcessId -ne $Process.ParentProcessId -or
                [Math]::Abs(($held.StartTime.ToUniversalTime()-$value.CreationDate.ToUniversalTime()).TotalMilliseconds) -gt 1) {
            return
        }
        $token=Invoke-CimMethod -InputObject $value -MethodName GetOwnerSid -ErrorAction SilentlyContinue
        $after=Get-CimInstance -ClassName Win32_Process -Filter $filter
        if (-not $token -or $token.ReturnValue -ne 0 -or -not $after -or $held.HasExited -or
                $after.CreationDate -ne $value.CreationDate -or $after.ExecutablePath -ne $native -or
                $after.ParentProcessId -ne $value.ParentProcessId) {
            return
        }
        if ($token.Sid -cne 'S-1-5-19') { throw 'Actual fixture process token is not LocalService.' }
        [pscustomobject]@{ pid=$value.ProcessId; birth=$value.CreationDate.ToUniversalTime().ToString('o')
            parentPid=$value.ParentProcessId; image=$value.ExecutablePath.Replace('\','/')
            account='NT AUTHORITY/LocalService'; owner=$RunId; sid=$token.Sid }
    } catch [InvalidOperationException] {
        $current=Get-CimInstance -ClassName Win32_Process -Filter $filter
        if ($current -and $current.CreationDate -eq $Process.CreationDate) { throw }
    } finally { $held.Dispose() }
}

function Get-PeerScmProcessRoot {
    <#
    .SYNOPSIS
    Selects the SCM PID only if every exact wrapper belongs to the direct or single-helper Dolt ancestry.
    .PARAMETER ScmPid
    Actual running Windows SCM process ID for the selected fixture.
    .PARAMETER Wrappers
    Independently verified staged wrapper images and actual parent edges.
    .PARAMETER Child
    Independently verified staged Dolt image and actual parent edge.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, TR-MCP-FEDERATION-013 and TEST-MCP-234.
    WinSW 2.14.0 can launch another process using the same staged wrapper image.
    #>
    param([int]$ScmPid,[object[]]$Wrappers,$Child)
    if ($Wrappers.Count -notin 1,2 -or -not $Child) { return }
    $root=@($Wrappers | Where-Object pid -EQ $ScmPid)
    $allPids=@($Wrappers.pid) + $Child.pid
    if ($root.Count -ne 1 -or $allPids -contains $root[0].parentPid -or
            @($allPids | Sort-Object -Unique).Count -ne $allPids.Count) { return }
    $parent=$root[0]
    if ($Wrappers.Count -eq 2) {
        $helper=@($Wrappers | Where-Object pid -NE $ScmPid)[0]
        if ($helper.parentPid -ne $parent.pid -or $helper.birth -cle $parent.birth) { return }
        $parent=$helper
    }
    if ($Child.parentPid -eq $parent.pid -and $Child.birth -cgt $parent.birth) { return $root[0] }
}

function Get-PeerNativeState {
    <#
    .SYNOPSIS
    Reports independent exact SCM, PID/birth and bound listener observations.
    #>
    $registration=Get-VerifiedPeerRegistration
    $wrappers=@(Get-ProbeImageProcess -Executable $winSw)
    $children=@(Get-ProbeImageProcess -Executable $dolt)
    $status=if ($registration) { $registration.State } else { 'Absent' }
    $scmPid=if ($registration) { [int]$registration.ProcessId } else { 0 }
    $ownedWrappers=@()
    $owner=$null
    $child=$null
    $running=$false
    if ($status -ceq 'Running' -and $wrappers.Count -in 1,2 -and $children.Count -eq 1) {
        $ownedWrappers=@($wrappers | ForEach-Object { Get-PeerProcessOwner -Process $_ -Image $winSw })
        $child=Get-PeerProcessOwner -Process $children[0] -Image $dolt
        if ($ownedWrappers.Count -eq $wrappers.Count -and $child) {
            $owner=Get-PeerScmProcessRoot -ScmPid $scmPid -Wrappers $ownedWrappers -Child $child
            if ($owner) {
                $confirmed=Get-VerifiedPeerRegistration
                $running=$confirmed -and $confirmed.State -ceq 'Running' -and $confirmed.ProcessId -eq $scmPid
            }
        }
    }
    $listeners=if ($running) {
        @(Get-NetTCPConnection -State Listen -OwningProcess $child.pid -ErrorAction SilentlyContinue |
            Select-Object LocalAddress, LocalPort, OwningProcess)
    }
    [pscustomobject]@{ registered=[bool]$registration; state=$status; ready=[bool]$running
        scmPid=$scmPid; wrapper=$owner; wrappers=$ownedWrappers; child=$child
        wrapperCount=$wrappers.Count; childCount=$children.Count; listeners=@($listeners) }
}

function Wait-SqlPeerState {
    <#
    .SYNOPSIS
    Waits for exact configured listener ownership or the release of both executable copies.
    .PARAMETER Port
    Expected listener port on the ready path.
    .PARAMETER Seconds
    Maximum observation interval.
    .PARAMETER Stopped
    Require the registered stopped state and no owned process.
    #>
    param([int]$Port,[int]$Seconds,[switch]$Stopped)
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do {
        $state=Get-PeerNativeState
        if ($Stopped) {
            if ($state.state -eq 'Stopped' -and $state.wrapperCount -eq 0 -and $state.childCount -eq 0) { return $state }
        } elseif ($state.ready -and $state.listeners.Count -eq 1 -and $state.listeners[0].LocalPort -eq $Port -and
                $state.listeners[0].LocalAddress -eq '127.0.0.1' -and $state.listeners[0].OwningProcess -eq $state.child.pid) {
            return $state
        }
        Start-Sleep -Milliseconds 200
    } while ($clock.Elapsed.TotalSeconds -lt $Seconds)
    throw "Timed out waiting for the exact owned state of $serviceName."
}

function Remove-SqlPeerRegistration {
    <#
    .SYNOPSIS
    Releases only the known run-owned service and verifies its independent absence.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param()
    $registration=Get-VerifiedPeerRegistration
    if ($registration -and $PSCmdlet.ShouldProcess($serviceName,'Stop and unregister owned SQL peer')) {
        if ($registration.State -ne 'Stopped') {
            try {
                [void](Invoke-ProbeScm -Operation stop)
                [void](Wait-SqlPeerState -Stopped -Seconds 62)
            } catch {
                $failure=$_.Exception.Message
                [IO.File]::WriteAllText("$dataRoot/scm-compensation.txt", $failure)
                [void](Invoke-ProbeScm -Operation config -Arguments @('start=','disabled'))
                Stop-ProbeExactImage -Executable $dolt
                Stop-ProbeExactImage -Executable $winSw
                if ((Wait-ProbeScmState -Expected Stopped -Seconds 15).state -ne 'Stopped') {
                    throw "Exact SCM compensation is pending for $serviceName."
                }
            }
        }
        [void](Invoke-ProbeScm -Operation delete)
    }
    $gone=(Wait-ProbeScmState -Expected Absent -Seconds 12).state -eq 'Absent'
    if (-not $gone) { throw "Terminal SCM cleanup is pending for $serviceName." }
    $drained=Wait-ProbeOwnedImageDrain -WrapperImage $winSw -ChildImage $dolt
    if ($drained.state -cne 'Drained') { throw "Terminal image drain was $($drained.state) for $serviceName." }
    $sourceReceipt="$toolRoot/event-source-owned.json"
    $eventIdentity=if (Test-Path -LiteralPath $sourceReceipt) {
        $source=[IO.File]::ReadAllText($sourceReceipt) | ConvertFrom-Json
        if ($source.name -cne $serviceName -or $source.channel -cne 'Application' -or
                $source.actor -cnotin @('WinSW','FixtureAdapter')) {
            throw "The retained EventLog owner does not match the exact disposed peer $serviceName."
        }
        $source.identity
    }
    Remove-ProbeEventSource -Identity $eventIdentity -EventReceipt "$dataRoot/owned-service-events.json"
    if (@(Get-ProbeEventSource -Name $serviceName).Count) {
        throw "EventLog source cleanup is pending for $serviceName."
    }
}

function Confirm-RetiredPeerOwnership {
    <#
    .SYNOPSIS
    Verifies the exact stopped R12 peer and retained native ownership before any registration removal.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    TR-MCP-FEDERATION-013 and TEST-MCP-234. This operation applies only to the observed retired SQL run.
    #>
    $registrationPath="$runRoot/scm-registration.json"
    $sourcePath="$toolRoot/event-source-owned.json"
    $rootInfo=Get-Item -LiteralPath $runRoot
    for ($ancestor=$rootInfo; $null -ne $ancestor; $ancestor=$ancestor.Parent) {
        if ($ancestor -isnot [IO.DirectoryInfo] -or $ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Retired SQL run must have physical directory ancestry.'
        }
    }
    foreach ($path in "$runRoot/tools",$toolRoot,$dataRoot) {
        $item=Get-Item -LiteralPath $path
        if ($item -isnot [IO.DirectoryInfo] -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Retired SQL path is not a physical directory: $path"
        }
    }
    foreach ($path in $registrationPath,$sourcePath,$winSw,$dolt) {
        $item=Get-Item -LiteralPath $path
        if ($item -isnot [IO.FileInfo] -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Retired SQL evidence is not a physical file: $path"
        }
    }
    if ((Get-FileHash -LiteralPath $dolt).Hash -cne $doltSha) { throw 'Retired Dolt pin changed.' }
    $registration=Get-VerifiedPeerRegistration
    if (-not $registration -or $registration.State -cne 'Stopped' -or $registration.ProcessId -ne 0) {
        throw "Retired SQL peer $serviceName must already be stopped."
    }
    $document=[IO.File]::ReadAllText($registrationPath) | ConvertFrom-Json
    $expected=@("QBrainDoltPh0${RunId}H","QBrainDoltPh0${RunId}A","QBrainDoltPh0${RunId}B")
    if ($document.root -cne $runRoot -or
            (@($document.peers.service | Sort-Object) -join ',') -cne (@($expected | Sort-Object) -join ',')) {
        throw 'Retired SQL registration document does not match the exact three-peer run.'
    }
    $row=@($document.peers | Where-Object service -CEQ $serviceName)
    if ($row.Count -ne 1 -or $row[0].binaryHash -cne $winSha -or
            [IO.Path]::GetFullPath($row[0].executable.Trim('"')) -ne [IO.Path]::GetFullPath($winSw)) {
        throw 'Retired SQL wrapper differs from the captured installation.'
    }
    $source=[IO.File]::ReadAllText($sourcePath) | ConvertFrom-Json
    if ($source.name -cne $serviceName -or $source.channel -cne 'Application' -or
            $source.actor -cne 'WinSW' -or [string]::IsNullOrWhiteSpace($source.identity)) {
        throw 'Retired SQL source receipt lacks exact WinSW ownership.'
    }
    $found=Get-ProbeExactEventSource -Name $serviceName -Sources @(Get-ProbeEventSource -Name $serviceName) -ExpectedIdentity $source.identity
    if (-not $found) { throw 'Retired SQL owned source is absent.' }
    $drain=Wait-ProbeOwnedImageDrain -WrapperImage $winSw -ChildImage $dolt
    if ($drain.state -cne 'Drained') { throw 'Retired SQL staged images have not drained.' }
    [pscustomobject]@{ root=$runRoot; service=$serviceName; image=$winSw
        sourceMatched=$true; imagesAbsent=$true; state=$registration.State; scmPid=$registration.ProcessId }
}

if ($Retired -and ($Operation -cne 'Unregister' -or $RunId -cne '398e1e62ff55')) {
    throw 'Retirement applies only to Unregister of the exact stopped R12 SQL run.'
}
if (-not $IsWindows -or $env:COMPUTERNAME -ne 'PAYTON-LEGION2') {
    throw 'Task008 SCM verification is scoped to PAYTON-LEGION2.'
}

$planned = $null
if ($Operation -eq 'Initialize') {
    $numbers=@($Ports.Split(',') | ForEach-Object { [int]$_ })
    if (($numbers | Sort-Object -Unique).Count -ne 3 -or @($numbers | Where-Object { $_ -lt 1024 -or $_ -gt 65535 }).Count) {
        throw 'Provide exactly three distinct reserved loopback ports.'
    }
    $plan=(& "$PSScriptRoot/Invoke-Task008WindowsScmFixture.ps1" -RunId $RunId -NativeAcquisition:$NativeAcquisition -WhatIf) | ConvertFrom-Json
    $suffixes=@('H','A','B')
    $planned=for ($i=0; $i -lt $suffixes.Count; $i++) {
        Resolve-PeerLocation -Suffix $suffixes[$i]
        $xml=ConvertTo-PeerConfiguration -Port $numbers[$i]
        [pscustomobject]@{ suffix=$suffixes[$i]; service=$serviceName; root=$dataRoot
            port=$numbers[$i]; previewXml=$xml.OuterXml }
    }
    if (-not $PSCmdlet.ShouldProcess($runRoot,'Provision three isolated LocalService SQL peers')) {
        [pscustomobject]@{ readOnly=$true; root=$runRoot; winSwSha256=$plan.winSwSha256; peers=@($planned) } | ConvertTo-Json -Depth 4 -Compress
        return
    }
} elseif ($WhatIfPreference -and -not $Retired) {
    throw 'Preview SQL initialization or the exact retired Unregister operation.'
}

if ((-not $NativeAcquisition -and -not $Retired) -or $env:QBRAIN_PHASE0_TASK008_NATIVE_ACQUISITION -cne $RunId) {
    throw 'Select the operator native acquisition with its exact SQL run identity.'
}
$identity=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Actual Task 008 SCM acquisition requires the separate operator administrator session.'
}

if ($Operation -eq 'Initialize') {
    $parent=Get-Item -LiteralPath "$artifactRoot/TestResults"
    if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse fixture parent.' }
    [void](New-Item -ItemType Directory -Path $runRoot)
    [void](Set-ProbeAcl -Directory $runRoot)
    [void](New-Item -ItemType Directory -Path "$runRoot/tools")
    [IO.File]::WriteAllText("$runRoot/unrelated.witness", 'Task008 unrelated project witness ' + [guid]::NewGuid())
    [IO.File]::WriteAllText("$runRoot/ports.json", ($planned | Select-Object suffix,port | ConvertTo-Json -Compress))
    $owns=[Collections.Generic.List[string]]::new()
    $installed=[Collections.Generic.List[object]]::new()
    try {
        foreach ($definition in $planned) {
            Resolve-PeerLocation -Suffix $definition.suffix
            foreach ($directory in $toolRoot,$dataRoot,"$dataRoot/store","$dataRoot/profile",$logRoot) {
                [void](New-Item -ItemType Directory -Path $directory)
            }
            Copy-Item -LiteralPath $plan.winSwPath -Destination $winSw
            Copy-Item -LiteralPath $originalDolt -Destination $dolt
            if ((Get-FileHash -LiteralPath $winSw).Hash -cne $plan.winSwSha256 -or
                    (Get-FileHash -LiteralPath $dolt).Hash -cne $doltSha) {
                throw "Pinned binary copy mismatch for $serviceName."
            }
            $secret=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
            (ConvertTo-PeerConfiguration -Port $definition.port -SqlSecret $secret).Save($configurationPath)
            if ((Get-ProbeService) -or @(Get-ProbeEventSource -Name $serviceName).Count) {
                throw "Expected a fresh exact service and EventLog source name for $serviceName."
            }
            $owns.Add($definition.suffix)
            $installOutput=& $winSw install 2>&1 | Out-String
            $installStatus=$LASTEXITCODE
            [IO.File]::WriteAllText("$dataRoot/winsw-install.log",$installOutput)
            [IO.File]::WriteAllText("$toolRoot/winsw-install-exit.json", (ConvertTo-Json -InputObject ([int]$installStatus)))
            if ($installStatus -ne 0) {
                if (Get-ProbeService) {
                    try {
                        $priorSource=Confirm-ProbeEventSource
                        if ($priorSource) {
                            [IO.File]::WriteAllText("$toolRoot/event-source-owned.json",($priorSource | ConvertTo-Json -Compress))
                        }
                    } catch {
                        [IO.File]::WriteAllText("$dataRoot/event-source-observation.txt",$_.Exception.Message)
                    }
                }
                throw "WinSW failed to register $serviceName, exit $installStatus."
            }
            $configuration=Get-VerifiedPeerRegistration
            if (-not $configuration -or $configuration.State -ne 'Stopped') { throw 'Missing stopped SCM registration.' }
            $source=Confirm-ProbeEventSource -AllowFixtureRegistration
            [IO.File]::WriteAllText("$toolRoot/event-source-owned.json",($source | ConvertTo-Json -Compress))
            [void](Invoke-ProbeScm -Operation sidtype -Arguments @('unrestricted'))
            $sidType=Invoke-ProbeScm -Operation qsidtype
            $sid=[Security.Principal.NTAccount]::new('NT SERVICE',$serviceName).Translate([Security.Principal.SecurityIdentifier])
            $binaryAcl=Set-ProbeAcl -Directory $toolRoot -ServiceSid $sid
            $dataAcl=Set-ProbeAcl -Directory $dataRoot -ServiceSid $sid -Rights Modify
            $recovery=Invoke-ProbeScm -Operation qfailure
            $delays=@([regex]::Matches($recovery,'RESTART\s+--\s+Delay\s*=\s*(\d+)') | ForEach-Object {
                [int]$_.Groups[1].Value
            })
            if ($sidType -notmatch '\bUNRESTRICTED\b' -or ($delays -join ',') -cne '10000,20000,60000' -or
                    $recovery -match '\bREBOOT\b|\bRUN PROCESS\b') {
                throw "Actual service SID or recovery policy differed for $serviceName."
            }
            $installed.Add([pscustomobject]@{ service=$serviceName; executable=$configuration.PathName
                account=$configuration.StartName.Replace('\','/'); startMode=$configuration.StartMode
                binaryHash=(Get-FileHash -LiteralPath $winSw).Hash; recoveryDelaysMs=$delays
                rebootsMachine=$recovery -match '\bREBOOT\b'; sidType=$sidType; serviceSid=$sid.Value
                dataAcl=$dataAcl; binaryAcl=$binaryAcl; install=$installOutput; recovery=$recovery
                scm=Invoke-ProbeScm -Operation qc })
        }
    } catch {
        $initialError=$_.Exception.Message
        $cleanup=[Collections.Generic.List[string]]::new()
        foreach ($suffix in $owns) {
            Resolve-PeerLocation -Suffix $suffix
            try { Remove-SqlPeerRegistration }
            catch { $cleanup.Add($_.Exception.Message) }
        }
        throw ($initialError + ' Cleanup findings: ' + ($cleanup -join ', '))
    }
    $installedReceipt=[pscustomobject]@{ root=$runRoot; peers=@($installed.ToArray()) }
    [IO.File]::WriteAllText("$runRoot/scm-registration.json", ($installedReceipt | ConvertTo-Json -Depth 5))
    $installedReceipt | ConvertTo-Json -Depth 5 -Compress
    return
}

$runDirectory=Get-Item -LiteralPath $runRoot
if ($runDirectory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse run root.' }
Resolve-PeerLocation -Suffix $Peer
if ($Operation -eq 'Unrelated') {
    $original=Get-CimInstance -ClassName Win32_Service -Filter "Name='QBrainAi'"
    $scm=if ($original) { "$($original.State)|$($original.StartMode)|$($original.ProcessId)" } else { 'Absent' }
    [pscustomobject]@{ unrelatedProject=(Get-FileHash -LiteralPath "$runRoot/unrelated.witness").Hash; qbrainScm=$scm } |
        ConvertTo-Json -Compress
    return
}
if ($Operation -ceq 'Unregister' -and -not $Retired -and
        (-not (Test-Path -LiteralPath $toolRoot) -or -not (Test-Path -LiteralPath $dataRoot))) {
    if ((Get-ProbeService) -or @(Get-ProbeEventSource -Name $serviceName).Count -or
            @(Get-ProbeImageProcess -Executable $winSw).Count -or @(Get-ProbeImageProcess -Executable $dolt).Count) {
        throw "Incomplete peer directories have unexpected ownership evidence for $serviceName."
    }
    [pscustomobject]@{ registered=$false; state='Absent'; eventSourceAbsent=$true; wrapperCount=0; childCount=0 } |
        ConvertTo-Json -Compress
    return
}
foreach ($directory in $toolRoot,$dataRoot) {
    if ((Get-Item -LiteralPath $directory).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Reparse peer directory $directory."
    }
}
$port=@([IO.File]::ReadAllText("$runRoot/ports.json") | ConvertFrom-Json | Where-Object suffix -CEQ $Peer)
if ($port.Count -ne 1) { throw 'Port ownership metadata missing.' }
$portNumber=[int]$port[0].port
$registration=Get-VerifiedPeerRegistration
if ($Operation -notin @('Unregister','Read') -and -not $registration) { throw 'No exact owned service.' }

switch ($Operation) {
    'Read' { Get-PeerNativeState | ConvertTo-Json -Depth 5 -Compress }
    'Start' {
        if ($registration.State -ne 'Stopped') { throw "Expected $serviceName stopped before Start." }
        if ($PSCmdlet.ShouldProcess($serviceName,'Start owned SQL peer')) {
            [void](Invoke-ProbeScm -Operation start)
            Wait-SqlPeerState -Port $portNumber -Seconds 40 | ConvertTo-Json -Depth 5 -Compress
        }
    }
    'Stop' {
        $running=Get-PeerNativeState
        if (-not $running.ready) { throw "Expected running exact owned peer tier for $serviceName." }
        if ($PSCmdlet.ShouldProcess($serviceName,'Request graceful stop of owned SQL peer')) {
            $began=Get-Date
            $clock=[Diagnostics.Stopwatch]::StartNew()
            [void](Invoke-ProbeScm -Operation stop)
            $state=Wait-SqlPeerState -Stopped -Seconds 60
            $clock.Stop()
            $events=@(Get-WinEvent -FilterHashtable @{
                LogName='Application'; ProviderName=$serviceName; StartTime=$began
            } -ErrorAction SilentlyContinue | Where-Object Message -Match 'Child process .* terminated with 0\b')
            $expected=[regex]::Escape('[' + [string]$running.child.pid + ' - ')
            $receipt=[pscustomobject]@{ state=$state; stoppedChild=$running.child; elapsed=$clock.ElapsedMilliseconds
                forced=@($events | Where-Object Message -Match $expected).Count -eq 0 }
            $receipt | ConvertTo-Json -Depth 6 -Compress
        }
    }
    'Recover' {
        $before=Get-PeerNativeState
        if (-not $before.ready) { throw "Expected an owned running Dolt child for $serviceName." }
        if ($PSCmdlet.ShouldProcess($serviceName,'Observe recovery from exact owned Dolt process exit')) {
            $process=[Diagnostics.Process]::GetProcessById($before.child.pid)
            try {
                $handle=$process.SafeHandle
                $birth=[datetime]::Parse($before.child.birth).ToUniversalTime()
                if ($handle.IsInvalid -or $process.HasExited -or
                        [Math]::Abs(($process.StartTime.ToUniversalTime()-$birth).TotalMilliseconds) -gt 1 -or
                        $process.MainModule.FileName -ne [IO.Path]::GetFullPath($dolt)) {
                    throw 'The exact Dolt process handle no longer matches its SCM process birth.'
                }
                $process.Kill()
                if (-not $process.WaitForExit(10000)) { throw 'The exact fixture child did not exit.' }
                $exited=$process.ExitTime.ToUniversalTime()
            } finally { $process.Dispose() }
            $after=Wait-SqlPeerState -Port $portNumber -Seconds 95
            $newBirth=[datetime]::Parse($after.wrapper.birth).ToUniversalTime()
            if ($after.child.birth -ceq $before.child.birth -or $newBirth -le $exited) { throw 'Replacement creation identity not established.' }
            [pscustomobject]@{ state=$after; failedChild=$before.child
                elapsed=[long]($newBirth-$exited).TotalMilliseconds } | ConvertTo-Json -Depth 6 -Compress
        }
    }
    'Unregister' {
        if ($Retired) {
            $retirement=Confirm-RetiredPeerOwnership
            if (-not $PSCmdlet.ShouldProcess($serviceName,'Unregister verified stopped R12 SQL peer')) {
                $retirement | ConvertTo-Json -Compress
                return
            }
        }
        Remove-SqlPeerRegistration
        Get-PeerNativeState |
            Add-Member -NotePropertyName eventSourceAbsent -NotePropertyValue (@(Get-ProbeEventSource -Name $serviceName).Count -eq 0) -PassThru |
            ConvertTo-Json -Depth 5 -Compress
    }
}
