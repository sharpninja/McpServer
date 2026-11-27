<#
.SYNOPSIS
Previews the exact disposable Task008 Windows SCM fixture configuration.
.DESCRIPTION
Reads the pinned binaries and SCM name availability without creating a root,
starting an executable, or changing a service. Only the approved test root is usable.
.PARAMETER RunId
A fresh lowercase 12-digit hexadecimal identifier for the three test peers.
.EXAMPLE
./Invoke-Task008WindowsScmFixture.ps1 -RunId b731fdc5164a -WhatIf
.PARAMETER NativeAcquisition
Uses the fresh operator-owned fixture namespace on F:. Preview without it uses the historical fixture namespace.
.NOTES
2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
TR-MCP-FEDERATION-013, TEST-MCP-234. Preview the approved exact LocalService
hosting policy before the operator invokes the separate native acquisition.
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

function Get-VerifiedFixturePin {
    <#
    .SYNOPSIS
    Resolves a regular fixture executable at its specified absolute path and verifies its bytes.
    .PARAMETER Path
    The exact absolute executable path already approved for this fixture.
    .PARAMETER SHA256
    The approved uppercase hexadecimal digest.
    #>
    param([string] $Path, [string] $SHA256)

    $file = Get-Item -LiteralPath $Path
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Fixture pin must be a regular file at $Path."
    }

    for ($ancestor = $file.Directory; $null -ne $ancestor; $ancestor = $ancestor.Parent) {
        if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Fixture pin has a reparse ancestor at $($ancestor.FullName)."
        }
    }

    $actual = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    if ($actual -cne $SHA256) {
        throw "Fixture executable hash mismatch at $Path."
    }
    return $actual
}

if (-not $IsWindows -or $env:COMPUTERNAME -ne 'PAYTON-LEGION2') {
    throw 'Task008 Windows SCM verification is scoped to PAYTON-LEGION2.'
}
if (-not $WhatIfPreference) {
    throw 'This entry supports preview only. Use the separate operator acquisition for SCM operations.'
}

$historicalRoot = 'E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527'
$artifactRoot = if ($NativeAcquisition) { 'F:/CodexArtifacts/McpServer/task008-windows-native' } else { $historicalRoot }
$runnerRoot = 'E:/CodexArtifacts/McpServer/task001-b6-native-20261126T194352-r4/TestResults/dolt-test-instances/runtime'
# 2026-11-26, TR-MCP-FEDERATION-013 and TEST-MCP-234: stage only the approved v2.14.0 x64 asset.
$winSwPath = "$historicalRoot/pins/WinSW-2.14.0-x64.exe"
$winSwPin = Get-VerifiedFixturePin -Path $winSwPath -SHA256 '4EBD9DC3E817F80B2BD8C18F5BFE0D550241C1D08B57BD9694777A6E56A7B24F'
$doltPin = Get-VerifiedFixturePin -Path "$runnerRoot/dolt-windows-amd64/bin/dolt.exe" -SHA256 '6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A'
$runRoot = "$artifactRoot/TestResults/$RunId"
if (Test-Path -LiteralPath $runRoot) {
    throw "Expected an unused run root: $runRoot"
}

$peers = foreach ($suffix in 'H', 'A', 'B') {
    $name = "QBrainDoltPh0$RunId$suffix"
    if (Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'") {
        throw "Expected an unregistered service name: $name"
    }
    if (@(Get-ProbeEventSource -Name $name).Count) {
        throw "Expected an unused exact Windows EventLog source name: $name"
    }
    $peer = "FED-ATLAS-$suffix"
    [pscustomobject]@{
        peer = $peer
        service = $name
        dataRoot = "$runRoot/$peer"
        address = '127.0.0.1'
        account = 'NT AUTHORITY/LocalService'
        startMode = 'Manual'
        serviceSidType = 'UNRESTRICTED'
        recoverySeconds = @(10, 20, 60)
        stopSeconds = 60
    }
}

if ($PSCmdlet.ShouldProcess($runRoot, 'Initialize three disposable service fixture roots')) {
    throw 'Preview attempted to cross the WhatIf boundary.'
}

[pscustomobject]@{
    runId = $RunId
    runRoot = $runRoot
    winSwPath = $winSwPath
    winSwSha256 = $winSwPin
    doltSha256 = $doltPin
    peers = @($peers)
} | ConvertTo-Json -Depth 4 -Compress
