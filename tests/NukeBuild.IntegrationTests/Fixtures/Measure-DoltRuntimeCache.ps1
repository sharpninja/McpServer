#Requires -Version 7.4
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [Parameter(Mandatory)][string]$EvidenceRoot,
    [string]$ArchiveSource
)

<#
.SYNOPSIS
Observes the real Linux runner's pinned cache and process-image lifecycle.
.NOTES
2026-12-21, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsLinux) { throw 'The runtime cache binding requires Linux.' }

$runner = Join-Path $RepositoryRoot 'tools/powershell/federation/Invoke-DoltTestInstance.ps1'
$pin = 'EFD76F2FC49872949BE32DC925D695E6A73BCD0402BEC874A8BBF90912A3A9D4'
$runtime = Join-Path $EvidenceRoot 'TestResults/dolt-test-instances/runtime'
$cache = Join-Path $runtime "dolt-linux-$pin"
if (Test-Path -LiteralPath $EvidenceRoot) { throw "The evidence root must be fresh: $EvidenceRoot" }
if (-not $PSCmdlet.ShouldProcess($EvidenceRoot, 'measure isolated Dolt image reuse and teardown')) { return }

[void][IO.Directory]::CreateDirectory($runtime)
if ($ArchiveSource) {
    $archive = Join-Path $runtime 'dolt-linux-amd64.tar.gz'
    & (Get-Command cp -CommandType Application -ErrorAction Stop | Select-Object -First 1) --reflink=auto -- $ArchiveSource $archive
    if ($LASTEXITCODE) { throw 'Could not stage the pinned test archive.' }
}
[IO.File]::WriteAllText("$cache.partial", 'interrupted extraction')
$source = & $runner -Operation ResolveBinary -RepositoryRoot $EvidenceRoot | ConvertFrom-Json
$originalInode = & stat --format '%i:%z' -- $source.path
if ($LASTEXITCODE) { throw 'Could not identify the cached executable inode.' }
$secondSource = & $runner -Operation ResolveBinary -RepositoryRoot $EvidenceRoot | ConvertFrom-Json
$noPartial = -not (Test-Path -LiteralPath "$cache.partial")
$roots = @{}
$jobs = @()
try {
    foreach ($instance in 1..2) {
        $jobs += Start-Job -ScriptBlock {
            & $using:runner -Operation Start -RepositoryRoot $using:EvidenceRoot
        }
    }
    $null = Wait-Job -Job $jobs -Timeout 90
    foreach ($job in $jobs) {
        if ($job.State -cne 'Completed') { throw "Concurrent Dolt start did not complete: $($job.State)" }
        $selector = Receive-Job -Job $job | ConvertFrom-Json
        $matching = @(Get-ChildItem -LiteralPath (Split-Path -Parent $runtime) -Directory |
            ForEach-Object {
                $journal = Join-Path $_.FullName 'ownership.json'
                if (Test-Path -LiteralPath $journal) { Get-Content -Raw -LiteralPath $journal | ConvertFrom-Json }
            } | Where-Object { $_.processId -eq $selector.processId -and $_.state -ceq 'Ready' })
        if ($matching.Count -ne 1) { throw 'A concurrent selector could not be bound to its exact run.' }
        $roots.Add($selector.processId, $matching[0])
    }
    $first,$other = @($roots.Values)
    $actualPaths = @($first,$other | ForEach-Object {
        [IO.FileInfo]::new("/proc/$($_.processId)/exe").LinkTarget
    })
    $distinct = $first.binary -cne $other.binary -and $first.binary -cne $cache -and $other.binary -cne $cache -and
        $first.binary -cin $actualPaths -and $other.binary -cin $actualPaths
    $cacheInode = & stat --format '%i' -- $source.path
    $firstInode = & stat --format '%i' -- $first.binary
    $otherInode = & stat --format '%i' -- $other.binary
    $probe = Join-Path $runtime 'reflink-capability.probe'
    try {
        & (Get-Command cp -CommandType Application -ErrorAction Stop | Select-Object -First 1) --reflink=always -- $source.path $probe 2>$null
        $reflinkSupported = $LASTEXITCODE -eq 0
    } finally { [IO.File]::Delete($probe) }
    $independentInodes = $cacheInode -ne $firstInode -and $cacheInode -ne $otherInode -and $firstInode -ne $otherInode
    $sharedWhenSupported = $independentInodes
    if ($reflinkSupported) {
        $extentOutput = @(& filefrag -v $source.path $first.binary $other.binary)
        if ($LASTEXITCODE) { throw 'Could not inspect Dolt extent sharing.' }
        $sharedWhenSupported = $independentInodes -and @($extentOutput | Where-Object { $_ -match '\bshared\b' }).Count -ge 3
    }
    $badPinRoot = Join-Path $EvidenceRoot 'bad-pin'
    $badCache = Join-Path $badPinRoot "TestResults/dolt-test-instances/runtime/dolt-linux-$pin"
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $badCache))
    [IO.File]::WriteAllText($badCache, 'wrong image')
    $badPin = $false
    try { $null = & $runner -Operation ResolveBinary -RepositoryRoot $badPinRoot }
    catch { $badPin = $_.Exception.Message -like '*runtime checksum mismatch*' }
    $linkedRoot = Join-Path $EvidenceRoot 'linked-image'
    $linkedCache = Join-Path $linkedRoot "TestResults/dolt-test-instances/runtime/dolt-linux-$pin"
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $linkedCache))
    $null = [IO.File]::CreateSymbolicLink($linkedCache, $cache)
    $linked = $false
    try { $null = & $runner -Operation ResolveBinary -RepositoryRoot $linkedRoot }
    catch { $linked = $_.Exception.Message -like '*not a regular file*' }
    $failed = $false
    try { $null = & $runner -Operation Start -RepositoryRoot $EvidenceRoot -ResultPath $EvidenceRoot }
    catch { $failed = $_.Exception.Message -like '*Dolt result handoff failed*' }
    $failedReceipts = @(Get-ChildItem -LiteralPath (Split-Path -Parent $runtime) -Directory |
        ForEach-Object {
            $journal = Join-Path $_.FullName 'ownership.json'
            if (Test-Path -LiteralPath $journal) { Get-Content -Raw -LiteralPath $journal | ConvertFrom-Json }
        } | Where-Object { $_.state -ceq 'Failed' -and $_.failure -ceq 'result-write' })
    $failedClean = $failed -and $failedReceipts.Count -eq 1 -and -not (Test-Path -LiteralPath $failedReceipts[0].binary)
    $null = & $runner -Operation Stop -RepositoryRoot $EvidenceRoot -ProcessId $first.processId
    $stopped = Get-Content -Raw -LiteralPath (Join-Path $first.root 'ownership.json') | ConvertFrom-Json
    $retained = $stopped.state -ceq 'Stopped' -and (Test-Path -LiteralPath (Join-Path $first.root 'data') -PathType Container)
    $witness = @(& $other.binary --host 127.0.0.1 --port "$($other.port)" --no-tls sql -q 'SELECT 1 AS ready' -r csv)
    $siblingReady = $LASTEXITCODE -eq 0 -and $witness -contains '1'
    $interrupted = [guid]::NewGuid().ToString('N')
    $privateResult = Join-Path $EvidenceRoot 'pending.json'
    $caller = Start-Job -ScriptBlock {
        & $using:runner -Operation Start -RepositoryRoot $using:EvidenceRoot -InvocationId $using:interrupted -CallerProcessId ([Environment]::ProcessId) -ResultPath $using:privateResult
    }
    $jobs += $caller
    $null = Wait-Job -Job $caller -Timeout 90
    if ($caller.State -cne 'Completed') { throw 'The private caller did not prepare a result.' }
    $null = Receive-Job -Job $caller
    $prepared = Get-Content -Raw -LiteralPath $privateResult | ConvertFrom-Json
    $pending = @(Get-ChildItem -LiteralPath (Split-Path -Parent $runtime) -Directory |
        ForEach-Object {
            $journal = Join-Path $_.FullName 'ownership.json'
            if (Test-Path -LiteralPath $journal) { Get-Content -Raw -LiteralPath $journal | ConvertFrom-Json }
        } | Where-Object invocation -CEQ $interrupted)
    if ($pending.Count -ne 1 -or $pending[0].state -cne 'Prepared' -or
            $pending[0].processId -ne $prepared.processId -or -not (Test-Path -LiteralPath $pending[0].binary)) {
        throw 'The expected private run or its live image was missing.'
    }
    Remove-Job -Job $caller
    $jobs = @($jobs | Where-Object Id -NE $caller.Id)
    $priorCaller = Get-Process -Id $pending[0].callerId -ErrorAction Ignore
    if ($priorCaller -and -not $priorCaller.WaitForExit(10000)) { throw 'The private startup caller is still running.' }
    $replacement = & $runner -Operation Start -RepositoryRoot $EvidenceRoot | ConvertFrom-Json
    $null = & $runner -Operation Stop -RepositoryRoot $EvidenceRoot -ProcessId $replacement.processId
    $reconciled = Get-Content -Raw -LiteralPath (Join-Path $pending[0].root 'ownership.json') | ConvertFrom-Json
    $interruptedClean = $reconciled.state -ceq 'Failed' -and $reconciled.failure -ceq 'interrupted-start' -and
        -not (Test-Path -LiteralPath $pending[0].binary)

    # A cross-filesystem, known byte fixture proves the copy fallback without staging another Dolt image.
    $syntax = [System.Management.Automation.Language.Parser]::ParseFile($runner,[ref]$null,[ref]$null)
    $helpers = @('Assert-DoltRuntimeFile','Copy-DoltRunImage','Remove-DoltRunImage')
    foreach ($definition in $syntax.FindAll({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -cin $helpers
    }, $false)) { . ([scriptblock]::Create($definition.Extent.Text)) }

    $fallbackSource = Join-Path $EvidenceRoot 'fallback-source'
    [IO.File]::WriteAllText($fallbackSource,'abc')
    [IO.File]::SetUnixFileMode($fallbackSource,[IO.UnixFileMode]'UserRead, UserExecute')
    $fallbackPin = 'BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD'
    $cloneId = [guid]::NewGuid().ToString('N')
    $fallbackRoot = Join-Path '/dev/shm' "dolt-cache-probe-$cloneId"
    $fallbackRuntime = Join-Path $fallbackRoot 'runtime'
    [void][IO.Directory]::CreateDirectory($fallbackRuntime)
    $fallbackImage = Join-Path $fallbackRuntime "$cloneId.dolt"
    $devices = & stat --format '%d' -- $fallbackSource $fallbackRoot
    if ($LASTEXITCODE -or $devices[0] -ceq $devices[1]) { throw 'The fallback probe needs distinct source and destination filesystems.' }
    Copy-DoltRunImage -Source $fallbackSource -Image $fallbackImage -Hash $fallbackPin
    $fallbackVerified = (Get-FileHash -LiteralPath $fallbackImage).Hash -ceq $fallbackPin
    Remove-DoltRunImage -Registry $fallbackRoot -Record @{
        runId=$cloneId;binary=$fallbackImage;state='Stopped';processId=0
    }
    $fallbackRetired = -not (Test-Path -LiteralPath $fallbackImage)
    [IO.Directory]::Delete($fallbackRuntime)
    [IO.Directory]::Delete($fallbackRoot)
    $observation = [ordered]@{
        PublishedCacheImages = @(Get-ChildItem -LiteralPath $runtime -File -Filter 'dolt-linux-*' | Where-Object Name -ceq "dolt-linux-$pin").Count
        StableResolvePath = $source.path -ceq $cache -and $secondSource.path -ceq $cache -and
            $originalInode -ceq (& stat --format '%i:%z' -- $cache)
        CacheBytesPreserved = (Get-FileHash -LiteralPath $cache).Hash -ceq $pin
        NoPartialPublication = $noPartial -and -not (Test-Path -LiteralPath "$cache.partial")
        ConcurrentStartsSucceeded = $roots.Count -eq 2
        DistinctLiveImages = $distinct
        CloneUsesSharedExtentsWhenSupported = $sharedWhenSupported
        ReflinkSupported = $reflinkSupported
        WrongPinRefused = $badPin
        LinkedImageRefused = $linked
        FailedLaunchImageRetired = $failedClean
        InterruptedLaunchImageRetired = $interruptedClean
        FallbackImageVerifiedAndRetired = $fallbackVerified -and $fallbackRetired
        StoppedImageRetired = -not (Test-Path -LiteralPath $first.binary)
        OtherLiveImagePreserved = $siblingReady
        DataAndReceiptsPreserved = $retained
    }
    $observation | ConvertTo-Json -Compress
} finally {
    foreach ($job in $jobs) { Remove-Job -Job $job -Force }
    foreach ($run in @(Get-ChildItem -LiteralPath (Split-Path -Parent $runtime) -Directory | ForEach-Object {
        $journal = Join-Path $_.FullName 'ownership.json'
        if (Test-Path -LiteralPath $journal) { Get-Content -Raw -LiteralPath $journal | ConvertFrom-Json }
    } | Where-Object state -CEQ 'Ready')) {
        $null = & $runner -Operation Stop -RepositoryRoot $EvidenceRoot -ProcessId $run.processId
    }
}
