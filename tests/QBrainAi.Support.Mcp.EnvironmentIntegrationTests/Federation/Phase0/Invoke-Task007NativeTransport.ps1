<#
.SYNOPSIS
Publishes the measured B10 baseline through the retained same-schema transport path.
.DESCRIPTION
Checks the frozen Task003 scripts and executable inputs, then uses new owned copies
of the validated baseline and native fixtures for publication and three subscriber reads.
.NOTES
2026-11-26 TASK-FEDPH0-007, plan section 5 B10; FR-MCP-179/185,
TR-MCP-FEDERATION-006/012/013, TEST-MCP-227/233/234.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$CaptureRoot,
    [Parameter(Mandatory)][string]$Task003Receipts,
    [Parameter(Mandatory)][string]$Task003Runtime,
    [Parameter(Mandatory)][string]$Task003Helper,
    [Parameter(Mandatory)][string]$Dotnet,
    [Parameter(Mandatory)][string]$Pwsh,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-F]{64}$')][string]$StorageReceiptHash
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $CaptureRoot).ProviderPath
$rawPath = Join-Path $root 'sql-and-poll-observations.json'
$baseline = Join-Path $root 'baseline-objects'
$transport = Join-Path $root 'transport'
$localDolt = Join-Path $transport 'dolt.exe'
$uploadRuntime = Join-Path $transport 'upload'
$publisherRuntime = Join-Path $transport 'publisher'
$fetchRuntime = Join-Path $transport 'fetch'
$seed = Join-Path $transport 'baseline'
$runDolt = Join-Path $Task003Runtime 'dolt-task003-windows-amd64-r2.exe'

function Assert-PinnedFile {
    param([string]$Path,[string]$ExpectedHash)
    if (!(Test-Path -LiteralPath $Path -PathType Leaf) -or (Get-FileHash -LiteralPath $Path).Hash -cne $ExpectedHash) {
        throw "Missing or changed pinned source: $Path"
    }
}

$pins = [ordered]@{
    $rawPath = $StorageReceiptHash
    $runDolt = 'A14186182672279AAA5DF8E88ADFCCB56922A74B7BF1FFD40CB411D306E59820'
    $Task003Helper = '65CC9BD606C7DE06854B25ABF8C978B7AD077EA31FC11F91192D56FA778C2A72'
    (Join-Path $Task003Receipts 'upload-source/Invoke-NativePrivateUploadFixture.ps1.txt') = 'D9076F4303D2AF487E153A4C8A46AACAC9B747580AF613CDB6D5CDB3CB087C4E'
    (Join-Path $Task003Receipts 'tls-publication-source/Invoke-TlsStagedPublicationFixture.ps1.txt') = '14010FAEFE9C1648C1AF8A97E428EA8BD4F41CB391A8CB5A5440C40E80823C93'
    (Join-Path $Task003Runtime 'amended-native-private-upload/owned-read-backend.exe') = '95695E8274E47A5494997AF7EB7707C825570F47C2A2ED4FB2B3C178DF0906CE'
    (Join-Path $Task003Runtime 'amended-native-private-upload/gateway/bin/Release/net10.0/NativeLoopbackGateway.dll') = 'BE1A1AB494A75B9333242D243B887BC24447AD50B0F649DD5ABB6B2D9B3644E7'
    (Join-Path $Task003Runtime 'amended-native-publication/bin/Release/net10.0/PublicationFixture.dll') = '1BA9587E467CDF301010AA143BA01A4FD5F511738565A3F86BBF6766FBC57EE5'
    (Join-Path $Task003Runtime 'amended-native-positive/owned-read-backend.exe') = '463794245292990D348C965866ECDE4EB2D6E26787E62EA40CC520EE95CC9297'
    (Join-Path $Task003Runtime 'amended-native-positive/gateway/bin/Release/net10.0/NativeLoopbackGateway.dll') = 'B56C32A77421E0D7BFFC4C1C2FAF17C2F099ADF49C31F162A8F5A3300E429F8D'
}
foreach ($pin in $pins.GetEnumerator()) { Assert-PinnedFile $pin.Key $pin.Value }
$shellFile = Get-Item -LiteralPath $Pwsh -ErrorAction Stop
if (![IO.Path]::IsPathFullyQualified($Pwsh) -or $shellFile.Name -ine 'pwsh.exe' -or
    $shellFile.Length -le 0 -or ($shellFile.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'The native broker requires the absolute regular pwsh.exe executable, outside Windows App execution aliases.'
}
$shellHash = (Get-FileHash -LiteralPath $shellFile.FullName).Hash
if (Test-Path -LiteralPath $transport) { throw 'The transport path must be new and owned by this run.' }
if (!(Test-Path -LiteralPath (Join-Path $baseline 'manifest') -PathType Leaf)) { throw 'The consistent native baseline is missing.' }
$raw = [IO.File]::ReadAllText($rawPath) | ConvertFrom-Json -AsHashtable
if ($raw.Host -cne 'PAYTON-LEGION2' -or $raw.FailureType -or $raw.Samples.Count -ne 12 -or
    @($raw.Samples | Where-Object { !$_.Succeeded }).Count -ne 0 -or $raw.FinalOwnedSqlHeads.Count -ne 3) {
    throw 'The storage receipt lacks the Windows baseline and all native storage/poll observations.'
}
if (!$PSCmdlet.ShouldProcess($transport, 'Exercise the retained Windows publication path and three TLS fetches')) { return }

$null = New-Item -ItemType Directory -Path $transport,$uploadRuntime,$publisherRuntime,$fetchRuntime
$encoding = [Text.UTF8Encoding]::new($false,$true)
Copy-Item -LiteralPath $runDolt -Destination $localDolt
Assert-PinnedFile $localDolt $pins[$runDolt]
$helper = Join-Path $transport 'owned-helper.ps1'
Copy-Item -LiteralPath $Task003Helper -Destination $helper
Assert-PinnedFile $helper $pins[$Task003Helper]
foreach ($entry in @(@('amended-native-private-upload',$uploadRuntime),@('amended-native-positive',$fetchRuntime))) {
    $sourceRuntime = Join-Path $Task003Runtime $entry[0]
    $targetRuntime = $entry[1]
    $gatewayBin = 'gateway/bin/Release/net10.0'
    $targetParent = Join-Path $targetRuntime 'gateway/bin/Release'
    $null = New-Item -ItemType Directory -Path $targetParent
    Copy-Item -LiteralPath (Join-Path $sourceRuntime $gatewayBin) -Destination $targetParent -Recurse
    Copy-Item -LiteralPath (Join-Path $sourceRuntime 'owned-read-backend.exe') -Destination $targetRuntime
    Assert-PinnedFile (Join-Path $targetRuntime "$gatewayBin/NativeLoopbackGateway.dll") $pins[(Join-Path $sourceRuntime "$gatewayBin/NativeLoopbackGateway.dll")]
    Assert-PinnedFile (Join-Path $targetRuntime 'owned-read-backend.exe') $pins[(Join-Path $sourceRuntime 'owned-read-backend.exe')]
}
$publisherParent = Join-Path $publisherRuntime 'bin/Release'
$null = New-Item -ItemType Directory -Path $publisherParent
$publisherSource = Join-Path $Task003Runtime 'amended-native-publication/bin/Release/net10.0'
Copy-Item -LiteralPath $publisherSource -Destination $publisherParent -Recurse
$publisherPins = [IO.File]::ReadAllText((Join-Path $Task003Receipts 'publication-source/source-pins.json')) | ConvertFrom-Json
foreach ($binary in $publisherPins.binaries) {
    Assert-PinnedFile (Join-Path $publisherRuntime "bin/Release/net10.0/$($binary.file)") $binary.sha256
}
$uploadScript = Join-Path $uploadRuntime 'Invoke-Upload.ps1'
$publishScript = Join-Path $publisherRuntime 'Invoke-Publication.ps1'
foreach ($entry in @(
    @('upload-source/Invoke-NativePrivateUploadFixture.ps1.txt',$uploadScript),
    @('tls-publication-source/Invoke-TlsStagedPublicationFixture.ps1.txt',$publishScript)
)) {
    $sourceScript = Join-Path $Task003Receipts $entry[0]
    Copy-Item -LiteralPath $sourceScript -Destination $entry[1]
    Assert-PinnedFile $entry[1] $pins[$sourceScript]
}

$config = Join-Path $transport 'config'
$null = New-Item -ItemType Directory -Path (Join-Path $config '.dolt')
[IO.File]::WriteAllText((Join-Path $config '.dolt/config_global.json'),(@{'metrics.disabled'='true'}|ConvertTo-Json -Compress),$encoding)

function Invoke-LocalDolt {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Directory,[string[]]$Arguments)
    $info = [Diagnostics.ProcessStartInfo]::new($localDolt)
    $info.WorkingDirectory = $Directory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($value in $Arguments) { $info.ArgumentList.Add($value.Replace('\','/')) }
    foreach ($key in @($info.Environment.Keys | Where-Object { $_ -like 'DOLT_*' -or $_ -like 'QBRAIN_PHASE0_*' })) {
        [void]$info.Environment.Remove($key)
    }
    $info.Environment['PATH'] = 'C:/msys64/mingw64/bin;' + $info.Environment['PATH']
    $info.Environment['DOLT_ROOT_PATH'] = $config
    $info.Environment['DOLT_DISABLE_CHUNK_JOURNAL'] = 'true'
    $info.Environment['DOLT_DISABLE_VERSION_CHECKS'] = 'true'
    $info.Environment['DOLT_DISABLE_EVENT_FLUSH'] = 'true'
    if (!$PSCmdlet.ShouldProcess($localDolt, "Run owned local fixture command $($Arguments[0])")) { return }
    $process = [Diagnostics.Process]::Start($info)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $errorOutput = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(30000)) { $process.Kill($true); throw 'Owned local Dolt command timed out.' }
        if ($process.ExitCode -ne 0) { throw "Owned local Dolt command failed ($($Arguments[0])): $($errorOutput.Result)" }
        return $output.Result
    } finally {
        $process.Dispose()
    }
}

function Get-ObservedLine {
    param([string]$Repository,[string]$Query)
    $result = Invoke-LocalDolt $Repository @('sql','-r','csv','-q',$Query)
    return @($result.Trim() -split '\r?\n' | Select-Object -Skip 1)
}

$null = Invoke-LocalDolt $transport @('clone',([uri]$baseline).AbsoluteUri,$seed)
$baselineHead = @(Get-ObservedLine $seed "SELECT DOLT_HASHOF('HEAD') AS head")[0]
$expectedBaseline = $raw.FinalOwnedSqlHeads[-1]
if ($baselineHead -cne $expectedBaseline) { throw 'Seed is not the independently measured SQL commit.' }
$branches = @(Get-ObservedLine $seed 'SELECT name FROM dolt_branches ORDER BY name')
if ($branches -cnotcontains 'feature') {
    $null = Invoke-LocalDolt $seed @('branch','feature','origin/feature')
}
$featureHead = @(Get-ObservedLine $seed "SELECT DOLT_HASHOF('feature') AS head")[0]
if ($featureHead -cnotmatch '^[0-9a-v]{32}$') { throw 'The retained SQL fixture branch is missing.' }
if ($branches -cnotcontains 'fixture-branch') {
    $null = Invoke-LocalDolt $seed @('branch','fixture-branch',$featureHead)
}
if (@(Get-ObservedLine $seed "SELECT DOLT_HASHOF('fixture-branch') AS head")[0] -cne $featureHead) {
    throw 'The required publisher fixture ref differs from the original SQL feature branch.'
}
$stagingReceipt = Join-Path $transport 'private-stage.json'
& $uploadScript -Runtime $uploadRuntime -Dolt $localDolt -Pwsh $pwsh -Helper $helper -Seed $seed -Dotnet $Dotnet -Receipt $stagingReceipt
$staged = [IO.File]::ReadAllText($stagingReceipt) | ConvertFrom-Json -AsHashtable
if (!$staged.passed -or !$staged.allOwnedProcessesExited) { throw 'The unchanged Task003 private stage did not succeed.' }
$publicationReceipt = Join-Path $transport 'guarded-publication.json'
$stageHash = (Get-FileHash -LiteralPath $stagingReceipt).Hash
& $publishScript -Runtime $publisherRuntime -Seed $seed -Dolt $localDolt -Dotnet $Dotnet -Receipt $publicationReceipt `
    -TlsUploadRoot $uploadRuntime -TlsUploadReceipt $stagingReceipt -TlsUploadReceiptSha256 $stageHash
$published = [IO.File]::ReadAllText($publicationReceipt) | ConvertFrom-Json -AsHashtable
if (!$published.passed -or !$published.allOwnedProcessesExited) { throw 'The unchanged Task003 guarded publication did not succeed.' }

$public = Join-Path $published.run 'public'
$publicRoot = Join-Path $public '.dolt/noms'
$publicHead = @(Get-ObservedLine $public "SELECT DOLT_HASHOF('HEAD') AS head")[0]
$publishedRows = @(Get-ObservedLine $public 'SELECT CONCAT(Id,'':'',Notes) AS row_content FROM compat_rows ORDER BY Id')
$rowsHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($encoding.GetBytes($publishedRows -join "`n")))
$publicHistory = [int](@(Get-ObservedLine $public 'SELECT COUNT(*) AS count FROM dolt_log')[0])
$parent = @(Get-ObservedLine $public "SELECT parent_hash FROM dolt_commit_ancestors WHERE commit_hash='$publicHead'")
if ($publicHead -cne $staged.observations.stagedHead -or $publicHistory -ne 10 -or
    $parent.Count -ne 1 -or $parent[0] -cne $expectedBaseline -or
    $publishedRows.Count -ne 100 -or $rowsHash -cne $raw.RowDigests[-1]) {
    throw 'The published native head, typed workload ancestry or measured relation did not survive.'
}

$fetchRunner = Join-Path $PSScriptRoot 'Invoke-Task007NativeFetch.ps1'
$fetchReceipts = foreach ($ordinal in 1..3) {
    $receiptPath = Join-Path $transport "fetch-$ordinal.json"
    $output = & $fetchRunner -Runtime $fetchRuntime -Dolt $localDolt -Pwsh $pwsh -Helper $helper -Seed $publicRoot `
        -Baseline $baseline -Dotnet $Dotnet -Receipt $receiptPath -Ordinal $ordinal `
        -ExpectedHead $publicHead -ExpectedBaseline $expectedBaseline -ExpectedRows $rowsHash
    if (!$output) { throw "Native fetch $ordinal did not return a receipt." }
    [ordered]@{file=$receiptPath;sha256=(Get-FileHash -LiteralPath $receiptPath).Hash}
}

$summary = [ordered]@{
    storageReceiptSha256 = $StorageReceiptHash
    privateStageSha256 = $stageHash
    publicationSha256 = (Get-FileHash -LiteralPath $publicationReceipt).Hash
    measuredRowsSha256 = $rowsHash
    rowCount = $publishedRows.Count
    publicHead = $publicHead
    publicHistoryCount = $publicHistory
    publicObjectBytes = (Get-ChildItem -LiteralPath $publicRoot -File -Recurse | Measure-Object -Property Length -Sum).Sum
    expectedParent = $expectedBaseline
    featureHead = $featureHead
    pwshExecutableSha256 = $shellHash
    fetches = @($fetchReceipts)
}
[IO.File]::WriteAllText((Join-Path $transport 'transport-observations.json'), ($summary | ConvertTo-Json -Depth 7), $encoding)
