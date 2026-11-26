<#
.SYNOPSIS
Runs the two approved Task008 Windows SCM proof steps as one reviewed Nuke batch.
.DESCRIPTION
The gated LocalService clean-child result must pass its exact TestGroups case
before this process selects the H/A/B SQL service test. Every binary, service
identity and temporary store stays under the authorized disposable fixture scope.
.PARAMETER SourceCommit
Exact reviewed full Git SHA for the disposable test adapter checkout.
.PARAMETER CleanId
Distinct fresh hexadecimal run identifier for the finite LocalService probe.
.PARAMETER SqlId
Distinct fresh hexadecimal run identifier for the three SQL fixture peers.
.NOTES
2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
TR-MCP-FEDERATION-013, TEST-MCP-234. Preserve native failure and cleanup receipts.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A[a-f0-9]{40}\z', Options=[Text.RegularExpressions.RegexOptions]::None)]
    [string]$SourceCommit,
    [Parameter(Mandatory)]
    [ValidatePattern('\A[a-f0-9]{12}\z', Options=[Text.RegularExpressions.RegexOptions]::None)]
    [string]$CleanId,
    [Parameter(Mandatory)]
    [ValidatePattern('\A[a-f0-9]{12}\z', Options=[Text.RegularExpressions.RegexOptions]::None)]
    [string]$SqlId
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. "$PSScriptRoot/Task008WindowsScmObservation.ps1"

function Get-ProbeInstallSignal {
    <#
    .SYNOPSIS
    Projects a retained installer transcript onto fixed, credential-free observations.
    .PARAMETER Transcript
    The private WinSW output. No original text is returned by this function.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    TR-MCP-FEDERATION-013 and TEST-MCP-234. Preserve exact first-failure classifications.
    #>
    param([AllowEmptyString()][string]$Transcript)

    $signals=[ordered]@{
        InstallStarted='(?i)\bInstalling service\b'
        InstallReportedSuccess='(?i)\bwas installed successfully\b'
        AccessDenied='(?i)access (?:is )?denied|unauthorizedaccessexception'
        InvalidParameter='(?i)the parameter is incorrect|invalid parameter'
        EventLogFailure='(?i)eventlog.*(?:exception|error|fail)|(?:exception|error|fail).*eventlog'
        ScmFailure='(?i)service control manager.*(?:exception|error|fail)|(?:exception|error|fail).*service control manager'
        FailedToInstall='(?i)failed to install'
        Win32Exception='(?i)\bWin32Exception\b'
        UnhandledException='(?i)\bunhandled exception\b'
    }
    [pscustomobject]@{ present=![string]::IsNullOrWhiteSpace($Transcript)
        signals=@(foreach ($signal in $signals.GetEnumerator()) {
            if ($Transcript -match $signal.Value) { $signal.Key }
        })
        nativeCodes=@([regex]::Matches($Transcript, '(?i)(?:Win32Exception|HResult|error code)[^\r\n]{0,12}\b(?:0x[0-9a-f]{1,8}|\d{1,5})\b') |
            ForEach-Object { [regex]::Match($_.Value,'(?i)(?:0x[0-9a-f]{1,8}|\d{1,5})$').Value } | Sort-Object -Unique)
    }
}

function Get-ProbeCleanEvidence {
    <#
    .SYNOPSIS
    Reads only the exact owned clean-probe receipt and returns public allowlisted fields.
    .PARAMETER Root
    The full pinned disposable clean-probe root.
    .PARAMETER Name
    The exact expected service name.
    .NOTES
    2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    TR-MCP-FEDERATION-013 and TEST-MCP-234. Preserve private originals and export only checked fields.
    #>
    param([string]$Root,[string]$Name)

    $rootInfo=Get-Item -LiteralPath $Root
    $file=Get-Item -LiteralPath "$Root/clean-exit.json"
    if ($rootInfo.Attributes -band [IO.FileAttributes]::ReparsePoint -or
            $file.Attributes -band [IO.FileAttributes]::ReparsePoint -or $file.PSIsContainer) {
        throw 'The restricted clean evidence must use its original physical fixture paths.'
    }
    $document=[IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json -AsHashtable
    if ($document.service -cne $Name -or $document.runRoot -cne $Root) {
        throw 'The retained private clean evidence does not match the exact test fixture.'
    }
    $failure=if ($document['error'] -eq "Expected the exact newly installed Application EventLog source for $Name.") {
        'ExpectedApplicationSourceAbsent'
    } elseif ($document['error'] -match '^WinSW install exited (?<code>-?\d+)\.$') {
        "WinSWInstallExit:$($Matches.code)"
    } elseif ($document['error']) { 'SeeRestrictedCleanError' }
    $actor=$null
    if ($document['eventSource'] -and $document.eventSource.actor -cin @('WinSW','FixtureAdapter')) {
        $actor=$document.eventSource.actor
    }
    $scmState=$null
    if ($document['cleanExitScm'] -and $document.cleanExitScm.state -cin @('Stopped','Running','Start Pending','Stop Pending','Absent')) {
        $scmState=$document.cleanExitScm.state
    }
    [pscustomobject]@{ name=$Name; originalPath=$file.FullName; originalSha256=(Get-FileHash -LiteralPath $file.FullName).Hash
        installExitCode=$document['installExitCode']; install=(Get-ProbeInstallSignal -Transcript $document['install'])
        firstFailure=$failure; restrictedErrorPresent=[bool]$document['error']
        restrictedCleanupErrorPresent=[bool]$document['cleanupError']; sourceActor=$actor
        qualified=[bool]$document['qualified']; scmState=$scmState; cleanChildExitZero=[bool]$document['childExitedZero']
        outputPresent=[bool]$document['output']; outputMatchedPinnedVersion=$document['output'] -match 'dolt version 2\.7\.4\b'
        restrictedScmDatabaseError=$document['wrapperLog'] -match 'Failed to open the service control manager database'
        restrictedStopSignalError=[bool]$document['restrictedStopSignalError']; winSwSha256=$document['winSwSha256']
        qualificationImageDrain=($document['qualificationImageDrain'] | Select-Object state,elapsedMilliseconds,consecutiveEmptySamples,samples,wrapperRemaining,childRemaining)
        cleanupImageDrain=($document['cleanupImageDrain'] | Select-Object state,elapsedMilliseconds,consecutiveEmptySamples,samples,wrapperRemaining,childRemaining)
        serviceUnregistered=[bool]$document['serviceUnregistered']; ownedProcessesAbsent=[bool]$document['ownedProcessesAbsent']
        eventSourceAbsent=[bool]$document['eventSourceAbsent']
    }
}

if (-not $IsWindows -or $env:COMPUTERNAME -ne 'PAYTON-LEGION2' -or $CleanId -eq $SqlId) {
    throw 'The final Windows proof needs PAYTON-LEGION2 and distinct clean and SQL run IDs.'
}
$checkout='F:/GitHub/McpServer/.worktrees/f8-scm-20261126'
$output='E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527'
$hostProof=[ordered]@{
    project='QBrainAi.Support.Mcp.EnvironmentIntegrationTests'
    cleanClass='Phase0Task008WindowsScmCleanExitTests'
    sqlClass='Phase0Task008WindowsScmSqlTests'
    cleanRun="task008-scm-clean-$CleanId"
    sqlRun="task008-scm-sql-$SqlId"
    cleanRoot="$output/TestResults/$CleanId"
    sqlRoot="$output/TestResults/$SqlId"
    previousCleanRoot="$output/TestResults/ccd9f165da46"
    previousCleanService='QBrainDoltPh0ccd9f165da46H'
    previousCleanPublicEvidence="$output/task008-previous-clean-ccd9f165da46-$CleanId.json"
}
$names=@(('QBrainDoltPh0{0}H' -f $CleanId),('QBrainDoltPh0{0}H' -f $SqlId),
    ('QBrainDoltPh0{0}A' -f $SqlId),('QBrainDoltPh0{0}B' -f $SqlId))
$beforeEventSources=@(foreach ($name in $names) {
    if (@(Get-ProbeEventSource -Name $name).Count) {
        throw "Exact existing EventLog source conflicts with Task008 scope: $name"
    }
    [pscustomobject]@{ name=$name; before='Absent'; requiredAfter='Absent' }
})
$gitHead=git -C $checkout rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $gitHead -cne $SourceCommit) { throw 'The proof checkout head differs from the reviewed commit.' }
$dirty=@(git -C $checkout status --porcelain)
if ($LASTEXITCODE -ne 0 -or $dirty.Count) { throw 'The selected proof checkout must be clean.' }
if ((Get-PSDrive F).Free -lt 10000000000) { throw 'F: below operator free-space floor.' }

# 2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234: both staged fixtures must use the same approved pin.
$cleanPreview=(& "$PSScriptRoot/Invoke-Task008WindowsScmCleanExit.ps1" -RunId $CleanId -WhatIf) | ConvertFrom-Json
$sqlPreview=(& "$PSScriptRoot/Invoke-Task008WindowsScmSql.ps1" -Operation Initialize -RunId $SqlId -Ports '53101,53102,53103' -WhatIf) | ConvertFrom-Json
if ($cleanPreview.winSwSha256 -cne $sqlPreview.winSwSha256) { throw 'Windows preview pins differ.' }
$hostProof.winSwSha256=$cleanPreview.winSwSha256
if (-not $PSCmdlet.ShouldProcess($checkout, 'Run the gated native clean-exit and H/A/B Nuke TestGroups batch')) {
    [pscustomobject]@{ source=$gitHead; readOnly=$true; proof=$hostProof; eventSources=$beforeEventSources
        sourceProvisioning='Observe WinSW source first. Only a successful install and exact stopped wrapper allow fallback to a new run-owned Application source.'
        sqlDispatch='Only after successful clean case and exact terminal cleanup.' } | ConvertTo-Json -Depth 4 -Compress
    return
}

$identity=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'This final one-shot proof requires the operator-approved elevated pwsh process.'
}
$variables=@{
    UseArtifactsOutput='true'
    ArtifactsPath="$output/artifacts"
    NUGET_PACKAGES="$output/nuget"
    DOTNET_CLI_HOME="$output/dotnet-home"
    DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
    DOTNET_CLI_TELEMETRY_OPTOUT='1'
    McpTask008ScmProof='true'
    QBRAIN_PHASE0_TASK008_CLEAN_RUN_ID=$CleanId
    QBRAIN_PHASE0_TASK008_SQL_RUN_ID=$SqlId
    MCP_REPOSITORY_ROOT=$checkout
}
$previous=@{}
foreach ($variable in $variables.GetEnumerator()) {
    $previous[$variable.Key]=[Environment]::GetEnvironmentVariable($variable.Key,'Process')
    [Environment]::SetEnvironmentVariable($variable.Key,$variable.Value,'Process')
}
$state=[ordered]@{ commit=$SourceCommit; cleanResult='NotRun'; sqlResult='NotRun'; beforeEventSources=$beforeEventSources; proof=$hostProof }
$receipt="$output/task008-elevated-$CleanId-$SqlId.json"
Push-Location -LiteralPath $checkout
try {
    if (Test-Path -LiteralPath $hostProof.previousCleanPublicEvidence) { throw 'The previous-clean public receipt destination is already occupied.' }
    $state.previousClean=Get-ProbeCleanEvidence -Root $hostProof.previousCleanRoot -Name $hostProof.previousCleanService
    [IO.File]::WriteAllText($hostProof.previousCleanPublicEvidence,($state.previousClean | ConvertTo-Json -Depth 6))
    ./build.ps1 TestGroups --test-groups "$($hostProof.project):$($hostProof.cleanClass)" --test-run-id $hostProof.cleanRun 2>&1 |
        Tee-Object -FilePath "$output/$($hostProof.cleanRun).console.log"
    $cleanExit=$LASTEXITCODE
    $state.cleanResult=$cleanExit
    if ($cleanExit -ne 0) { throw "LocalService clean-exit qualification did not pass (Nuke exit $cleanExit)." }
    $cleanReceipt=[IO.File]::ReadAllText("$($hostProof.cleanRoot)/clean-exit.json") | ConvertFrom-Json
    if (-not $cleanReceipt.qualified -or -not $cleanReceipt.serviceUnregistered -or
            -not $cleanReceipt.ownedProcessesAbsent -or -not $cleanReceipt.eventSourceAbsent) {
        throw 'Terminal clean-probe observations did not authorize the SQL fixture leg.'
    }

    if ((Get-PSDrive F).Free -lt 10000000000) { throw 'F: below operator floor before SQL leg.' }
    ./build.ps1 TestGroups --test-groups "$($hostProof.project):$($hostProof.sqlClass)" --test-run-id $hostProof.sqlRun 2>&1 |
        Tee-Object -FilePath "$output/$($hostProof.sqlRun).console.log"
    $state.sqlResult=$LASTEXITCODE
    if ($state.sqlResult -ne 0) { throw "SQL SCM proof did not pass (Nuke exit $($state.sqlResult))." }
} finally {
    Pop-Location
    foreach ($variable in $previous.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($variable.Key,$variable.Value,'Process')
    }
    $state.finalScm=@(foreach ($name in $names) {
        $observed=Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'"
        [pscustomobject]@{ name=$name; state=if ($observed) { $observed.State } else { 'Absent' } }
    })
    $state.finalEventSources=@(foreach ($name in $names) {
        $observed=@(Get-ProbeEventSource -Name $name)
        [pscustomobject]@{ name=$name; state=if ($observed.Count) { 'Registered' } else { 'Absent' }
            channels=@($observed | ForEach-Object channel) }
    })
    if (Test-Path -LiteralPath "$($hostProof.cleanRoot)/clean-exit.json") {
        try {
            $state.freshClean=Get-ProbeCleanEvidence -Root $hostProof.cleanRoot -Name $names[0]
        } catch {
            $state.freshCleanProjectionError=$_.Exception.GetType().Name
        }
    }
    $state.sqlInstallEvidence=@(foreach ($suffix in 'H','A','B') {
        $peer="FED-ATLAS-$suffix"
        $name="QBrainDoltPh0$SqlId$suffix"
        $tools="$($hostProof.sqlRoot)/tools/$suffix"
        $exitPath="$tools/winsw-install-exit.json"
        $installPath="$($hostProof.sqlRoot)/$peer/winsw-install.log"
        $sourcePath="$tools/event-source-owned.json"
        $installExit=$null
        $signals=$null
        $actor=$null
        if (Test-Path -LiteralPath $exitPath) {
            try { $installExit=[int]([IO.File]::ReadAllText($exitPath) | ConvertFrom-Json) }
            catch { $installExit='Unavailable' }
        }
        if (Test-Path -LiteralPath $installPath) {
            try { $signals=Get-ProbeInstallSignal -Transcript ([IO.File]::ReadAllText($installPath)) }
            catch { $signals='Unavailable' }
        }
        if (Test-Path -LiteralPath $sourcePath) {
            try {
                $source=[IO.File]::ReadAllText($sourcePath) | ConvertFrom-Json
                if ($source.name -ceq $name -and $source.actor -cin @('WinSW','FixtureAdapter')) {
                    $actor=$source.actor
                }
            } catch { $actor='Unavailable' }
        }
        [pscustomobject]@{ name=$name; installExitCode=$installExit; install=$signals; sourceActor=$actor }
    })
    $state.completedLocal=(Get-Date).ToString('s')
    [IO.File]::WriteAllText($receipt, ($state | ConvertTo-Json -Depth 7))
    if (@($state.finalScm | Where-Object state -NE 'Absent').Count -or
            @($state.finalEventSources | Where-Object state -NE 'Absent').Count) {
        throw "A run-owned SCM or EventLog source registration remains. Final readback: $receipt"
    }
}
