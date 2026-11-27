<#
.SYNOPSIS
Checks whether the pinned WinSW reports a clean LocalService Dolt exit to SCM.
.DESCRIPTION
Stages, observes, and removes only one approved run-owned service while retaining
its files. Invoke it from the separate operator native acquisition script.
.PARAMETER RunId
Fresh 12-digit lowercase hexadecimal isolation identity.
.PARAMETER NativeAcquisition
Uses the fresh operator-owned fixture namespace on F:. Preview without it uses the historical fixture namespace.
.NOTES
2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
TR-MCP-FEDERATION-013, TEST-MCP-234. Check the WinSW #1136 branch independently
of the later graceful SQL-server stop.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A[a-f0-9]{12}\z', Options = [Text.RegularExpressions.RegexOptions]::None)]
    [string] $RunId,
    [switch] $NativeAcquisition
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. "$PSScriptRoot/Task008WindowsScmObservation.ps1"

$plan = (& "$PSScriptRoot/Invoke-Task008WindowsScmFixture.ps1" -RunId $RunId -NativeAcquisition:$NativeAcquisition -WhatIf) | ConvertFrom-Json
$serviceName = 'QBrainDoltPh0' + $RunId + 'H'
$hub = @($plan.peers | Where-Object service -CEQ $serviceName)
if ($hub.Count -ne 1 -or $hub[0].peer -cne 'FED-ATLAS-H') { throw 'Expected the fresh H plan.' }
$runRoot = $plan.runRoot
$dataRoot = $hub[0].dataRoot
$toolRoot = "$runRoot/tools"
$winSw = "$toolRoot/$serviceName.exe"
$dolt = "$toolRoot/dolt.exe"
$logRoot = "$dataRoot/logs"
$xml = [Xml.XmlDocument]::new()
$root = $xml.CreateElement('service')
[void]$xml.AppendChild($root)
# 2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234: WinSW 2.12.0 requires description at install.
$options = [ordered]@{ id=$serviceName; name=$serviceName
    description='Disposable Task008 finite Dolt version verification'; executable=$dolt; arguments='version'
    workingdirectory=$dataRoot; logpath=$logRoot; startmode='Manual'; stoptimeout='60sec' }
foreach ($option in $options.GetEnumerator()) {
    $element = $xml.CreateElement($option.Key)
    $element.InnerText = $option.Value
    [void]$root.AppendChild($element)
}
$account = $xml.CreateElement('serviceaccount')
$domain = $xml.CreateElement('domain')
$domain.InnerText = 'NT AUTHORITY'
$user = $xml.CreateElement('user')
$user.InnerText = 'LocalService'
[void]$account.AppendChild($domain)
[void]$account.AppendChild($user)
[void]$root.AppendChild($account)
$logging = $xml.CreateElement('log')
$logging.SetAttribute('mode','append')
[void]$root.AppendChild($logging)
foreach ($delay in 10,20,60) {
    $restart = $xml.CreateElement('onfailure')
    $restart.SetAttribute('action','restart')
    $restart.SetAttribute('delay',"$delay sec")
    [void]$root.AppendChild($restart)
}

$privateProfile = $xml.CreateElement('env')
$privateProfile.SetAttribute('name','DOLT_ROOT_PATH')
$privateProfile.SetAttribute('value',"$dataRoot/profile")
[void]$root.AppendChild($privateProfile)

if (-not $PSCmdlet.ShouldProcess($serviceName, 'Stage, register, start, observe and unregister the clean-exit fixture')) {
    [pscustomobject]@{ service=$serviceName; runRoot=$runRoot; readOnly=$true
        winSwSha256=$plan.winSwSha256; xml=$xml.OuterXml } |
        ConvertTo-Json -Compress
    return
}

if (-not $NativeAcquisition -or $env:QBRAIN_PHASE0_TASK008_NATIVE_ACQUISITION -cne $RunId) {
    throw 'Select the operator native acquisition with its exact clean run identity.'
}
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Actual Task 008 SCM acquisition requires the separate operator administrator session.'
}

$historicalRoot = 'E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527'
$artifactRoot = if ($NativeAcquisition) { 'F:/CodexArtifacts/McpServer/task008-windows-native' } else { $historicalRoot }
$originalDolt = 'E:/CodexArtifacts/McpServer/task001-b6-native-20261126T194352-r4/TestResults/dolt-test-instances/runtime/dolt-windows-amd64/bin/dolt.exe'
$parent = "$artifactRoot/TestResults"
if (-not (Test-Path -LiteralPath $parent)) { [void](New-Item -ItemType Directory -Path $parent) }
if ((Get-Item -LiteralPath $parent).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw "Refusing reparse-point fixture parent at $parent."
}
[void](New-Item -ItemType Directory -Path $runRoot)
[void](Set-ProbeAcl -Directory $runRoot)
foreach ($directory in $toolRoot, $dataRoot, "$dataRoot/profile", $logRoot) {
    [void](New-Item -ItemType Directory -Path $directory)
}
Copy-Item -LiteralPath $plan.winSwPath -Destination $winSw
Copy-Item -LiteralPath $originalDolt -Destination $dolt
if ((Get-FileHash -LiteralPath $winSw).Hash -cne $plan.winSwSha256 -or
        (Get-FileHash -LiteralPath $dolt).Hash -cne $plan.doltSha256) {
    throw 'Stage copies did not match the verified pins.'
}
$xml.Save("$toolRoot/$serviceName.xml")

$receipt = [ordered]@{ service=$serviceName; purpose='restricted LocalService zero exit'; runRoot=$runRoot
    winSwSha256=$plan.winSwSha256; doltSha256=$plan.doltSha256; qualified=$false
    serviceUnregistered=$false; ownedProcessesAbsent=$false; eventSourceAbsent=$false }
$errorMessage = $null
$eventIdentity=$null
try {
    if ((Get-ProbeService) -or @(Get-ProbeEventSource -Name $serviceName).Count) {
        throw 'The exact service or EventLog source is already registered.'
    }
    $receipt.install = & $winSw install 2>&1 | Out-String
    $receipt.installExitCode=$LASTEXITCODE
    $configuration = Get-ProbeService
    if ($receipt.installExitCode -ne 0) {
        if ($configuration) {
            try {
                $observed=Confirm-ProbeEventSource
                if ($observed) { $eventIdentity=$observed.identity; $receipt.eventSource=$observed }
            } catch { $receipt.eventSourceObservationError=$_.Exception.Message }
        }
        throw "WinSW install exited $($receipt.installExitCode)."
    }
    if (-not $configuration -or [IO.Path]::GetFullPath($configuration.PathName.Trim('"')) -ne [IO.Path]::GetFullPath($winSw) -or
            $configuration.StartName -notin @('NT AUTHORITY\LocalService','NT AUTHORITY\LOCAL SERVICE') -or
            $configuration.StartMode -ne 'Manual' -or $configuration.State -ne 'Stopped') {
        throw 'Actual stopped SCM registration does not match the approved scope.'
    }
    $receipt.eventSource=Confirm-ProbeEventSource -AllowFixtureRegistration
    $eventIdentity=$receipt.eventSource.identity
    $receipt.configuration = Invoke-ProbeScm -Operation qc
    $receipt.recovery = Invoke-ProbeScm -Operation qfailure
    $delays = @([regex]::Matches($receipt.recovery, 'RESTART\s+--\s+Delay\s*=\s*(\d+)') |
        ForEach-Object { $_.Groups[1].Value })
    if (($delays -join ',') -cne '10000,20000,60000' -or $receipt.recovery -match '\bREBOOT\b|\bRUN PROCESS\b') {
        throw 'Actual SCM failure actions do not match the approved restart-only sequence.'
    }
    [void](Invoke-ProbeScm -Operation sidtype -Arguments @('unrestricted'))
    $receipt.sidType = Invoke-ProbeScm -Operation qsidtype
    if ($receipt.sidType -notmatch '\bUNRESTRICTED\b') { throw 'Service SID was not enabled.' }
    $serviceSid = [Security.Principal.NTAccount]::new('NT SERVICE',$serviceName).Translate([Security.Principal.SecurityIdentifier])
    $receipt.serviceSid = $serviceSid.Value
    $receipt.rootAcl = Set-ProbeAcl -Directory $runRoot -ServiceSid $serviceSid
    $receipt.toolsAcl = Set-ProbeAcl -Directory $toolRoot -ServiceSid $serviceSid
    $receipt.dataAcl = Set-ProbeAcl -Directory $dataRoot -ServiceSid $serviceSid -Rights Modify

    $began = Get-Date
    try { $receipt.start = Invoke-ProbeScm -Operation start }
    catch { $receipt.start = $_.Exception.Message }
    $receipt.cleanExitScm = Wait-ProbeScmState -Expected Stopped -Seconds 15
    if ($receipt.cleanExitScm.state -eq 'Stopped') {
        $receipt.qualificationImageDrain = Wait-ProbeOwnedImageDrain -WrapperImage $winSw -ChildImage $dolt
    }
    $events = @(Get-WinEvent -FilterHashtable @{
        LogName='Application'; ProviderName=$serviceName; StartTime=$began
    } -ErrorAction SilentlyContinue)
    $receipt.events = @($events | Select-Object TimeCreated, Id, Message)
    $receipt.output = if (Test-Path -LiteralPath "$logRoot/$serviceName.out.log") {
        [IO.File]::ReadAllText("$logRoot/$serviceName.out.log")
    }
    $receipt.wrapperLog = if (Test-Path -LiteralPath "$logRoot/$serviceName.wrapper.log") {
        [IO.File]::ReadAllText("$logRoot/$serviceName.wrapper.log")
    }
    $receipt.childExitedZero = @($events | Where-Object Message -Match 'Child process .*dolt\.exe.* finished with 0\b').Count -gt 0
    # 2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234: include v2.14.0's exact failed-stop signal.
    $receipt.terminalScmState = $receipt.cleanExitScm.state
    $receipt.restrictedStopSignalError = $receipt.wrapperLog -match 'Failed to signal service stopped status|Failed to open the service control manager database|Thread failed unexpectedly'
    $receipt.qualified = $receipt.terminalScmState -eq 'Stopped' -and
        $receipt.qualificationImageDrain.state -ceq 'Drained' -and $receipt.childExitedZero -and
        $receipt.output -match 'dolt version 2\.7\.4\b' -and
        -not $receipt.restrictedStopSignalError
} catch {
    $errorMessage = $_.Exception.Message
} finally {
    try {
        $registered = Get-ProbeService
        if ($registered) {
            if ([IO.Path]::GetFullPath($registered.PathName.Trim('"')) -ne [IO.Path]::GetFullPath($winSw)) {
                throw 'SCM executable differs. No cleanup signal was applied.'
            }
            if ($registered.State -ne 'Stopped') {
                try { $receipt.cleanupStop = Invoke-ProbeScm -Operation stop }
                catch { $receipt.cleanupStop = $_.Exception.Message }
                $receipt.cleanupScm = Wait-ProbeScmState -Expected Stopped -Seconds 20
                if ($receipt.cleanupScm.state -ne 'Stopped') {
                    $receipt.forcedCleanup = $true
                    [void](Invoke-ProbeScm -Operation config -Arguments @('start=','disabled'))
                    Stop-ProbeExactImage -Executable $dolt
                    Stop-ProbeExactImage -Executable $winSw
                    if ((Wait-ProbeScmState -Expected Stopped -Seconds 15).state -ne 'Stopped') {
                        throw 'Exact clean-exit probe SCM compensation is pending.'
                    }
                }
            }
            $receipt.cleanupDelete = Invoke-ProbeScm -Operation delete
        }
        $receipt.serviceUnregistered = (Wait-ProbeScmState -Expected Absent -Seconds 10).state -eq 'Absent'
        if ($receipt.serviceUnregistered) {
            $receipt.cleanupImageDrain = Wait-ProbeOwnedImageDrain -WrapperImage $winSw -ChildImage $dolt
            $receipt.ownedProcessesAbsent = $receipt.cleanupImageDrain.state -ceq 'Drained'
        }
        if ($receipt.serviceUnregistered -and $receipt.ownedProcessesAbsent) {
            Remove-ProbeEventSource -Identity $eventIdentity -EventReceipt "$runRoot/owned-service-events.json"
            $receipt.eventSourceAbsent=@(Get-ProbeEventSource -Name $serviceName).Count -eq 0
        }
    } catch {
        $receipt.cleanupError = $_.Exception.Message
    }
    $receipt.error = $errorMessage
    [IO.File]::WriteAllText("$runRoot/clean-exit.json", ($receipt | ConvertTo-Json -Depth 7))
}
[pscustomobject]@{ service=$serviceName; path="$runRoot/clean-exit.json"; operation='CleanExit'
    winSwSha256=$receipt.winSwSha256; terminalScmState=$receipt['terminalScmState']
    childExitedZero=[bool]$receipt['childExitedZero']; restrictedStopSignalError=[bool]$receipt['restrictedStopSignalError']
    qualificationImageDrain=($receipt['qualificationImageDrain'] | Select-Object state,elapsedMilliseconds,consecutiveEmptySamples,samples,wrapperRemaining,childRemaining)
    cleanupImageDrain=($receipt['cleanupImageDrain'] | Select-Object state,elapsedMilliseconds,consecutiveEmptySamples,samples,wrapperRemaining,childRemaining)
    qualified=$receipt.qualified; unregistered=$receipt.serviceUnregistered
    ownedProcessesAbsent=$receipt.ownedProcessesAbsent; eventSourceAbsent=$receipt.eventSourceAbsent
    installExitCode=$receipt['installExitCode']
    eventSourceActor=if ($receipt.Contains('eventSource')) { $receipt.eventSource.actor }
    error=$errorMessage; cleanupError=$receipt['cleanupError'] } | ConvertTo-Json -Compress
