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


function Get-CacheProbeExtent {
    <#
    .SYNOPSIS
    Reads the named executable's shared logical and physical extents.
    .NOTES
    2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    #>
    param([string]$Path)
    $output = & filefrag -sv $Path
    if ($LASTEXITCODE) { throw "Extent observation failed for $Path." }
    foreach ($line in $output) {
        $match = [regex]::Match($line,
            '^\s*\d+:\s*(\d+)\.\.\s*(\d+):\s*(\d+)\.\.\s*\d+:\s*\d+:.*\bshared\b')
        if ($match.Success) {
            [pscustomobject]@{
                Start=[long]$match.Groups[1].Value
                End=[long]$match.Groups[2].Value
                Offset=[long]$match.Groups[3].Value-[long]$match.Groups[1].Value
            }
        }
    }
}

function Test-CacheProbeSharedExtent {
    <#
    .SYNOPSIS
    Confirms overlap with the pinned image at the same logical and physical offsets.
    .NOTES
    2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    #>
    param([object[]]$PinnedExtents, [string]$Image)
    foreach ($owned in @(Get-CacheProbeExtent -Path $Image)) {
        foreach ($pinned in $PinnedExtents) {
            if ($owned.Offset -eq $pinned.Offset -and $owned.Start -le $pinned.End -and $pinned.Start -le $owned.End) {
                return $true
            }
        }
    }
    return $false
}

function Invoke-CacheProbeFallbackLifetime {
    <#
    .SYNOPSIS
    Starts and stops an owned Dolt image on a filesystem without clone support.
    .NOTES
    2026-12-22: TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestRuntimeReusesVerifiedImage.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Runner, [string]$Pinned, [string]$Pin, [string]$Root)
    if (!$PSCmdlet.ShouldProcess($Root, 'start, verify and stop the disposable non-reflink Dolt fixture')) { return }
    $registry = Join-Path $Root 'TestResults/dolt-test-instances'
    $runtimePath = Join-Path $registry 'runtime'
    [void][IO.Directory]::CreateDirectory($runtimePath)
    $cached = Join-Path $runtimePath "dolt-linux-$Pin"
    $selector = $null
    $stoppedChild = $false
    $binary = $null
    try {
        [IO.File]::Copy($Pinned, $cached)
        [IO.File]::SetUnixFileMode($cached, [IO.UnixFileMode]'UserRead, UserExecute')
        $probe = Join-Path $runtimePath 'reflink-capability.probe'
        try {
            & (Get-Command cp -CommandType Application -ErrorAction Stop | Select-Object -First 1) --reflink=always -- $cached $probe 2>$null
            if ($LASTEXITCODE -eq 0) { throw "The fallback fixture filesystem unexpectedly supports clones: $Root." }
        } finally { [IO.File]::Delete($probe) }

        $selector = & $Runner -Operation Start -RepositoryRoot $Root | ConvertFrom-Json
        $records = @(Get-ChildItem -LiteralPath $registry -Directory | ForEach-Object {
            $journal = Join-Path $_.FullName 'ownership.json'
            if (Test-Path -LiteralPath $journal) { Get-Content -LiteralPath $journal -Raw | ConvertFrom-Json -AsHashtable }
        } | Where-Object { $_.processId -eq $selector.processId -and $_.state -ceq 'Ready' })
        if ($records.Count -ne 1) { throw 'The fallback runner has no exact ready ownership receipt.' }
        $record = $records[0]
        $binary = $record.binary
        $actualPath = [IO.FileInfo]::new("/proc/$($record.processId)/exe").LinkTarget
        $alias = & stat --format '%d:%i:%h' -- $cached $binary
        $verified = $LASTEXITCODE -eq 0 -and $alias.Count -eq 2 -and
            $alias[0] -cne $alias[1] -and $alias[1].EndsWith(':1', [StringComparison]::Ordinal) -and
            $actualPath -ceq $binary -and (Get-FileHash -LiteralPath $binary).Hash -ceq $Pin
        $query = @(& $binary --host 127.0.0.1 --port "$($record.port)" --no-tls sql -q 'SELECT 1 AS ready' -r csv)
        $ready = $LASTEXITCODE -eq 0 -and $query -contains '1'

        $null = & $Runner -Operation Stop -RepositoryRoot $Root -ProcessId $record.processId
        $stoppedChild = $true
        $retained = Get-Content -Raw -LiteralPath (Join-Path $record.root 'ownership.json') | ConvertFrom-Json
        $exited = -not [IO.FileInfo]::new("/proc/$($record.processId)/exe").LinkTarget
        [ordered]@{
            VerifiedPrivateCopy=$verified
            Ready=$ready
            ProcessExitedBeforeRetirement=$exited -and $retained.state -ceq 'Stopped'
            ExecutableRetired=-not (Test-Path -LiteralPath $binary)
            DataAndReceiptsPreserved=$retained.processId -eq $record.processId -and $retained.binary -ceq $binary -and
                (Test-Path -LiteralPath (Join-Path $record.root 'data') -PathType Container)
        }
    } finally {
        if ($selector -and -not $stoppedChild) {
            $null = & $Runner -Operation Stop -RepositoryRoot $Root -ProcessId $selector.processId
        }
        if ($stoppedChild -or -not $selector) { [IO.Directory]::Delete($Root, $true) }
    }
}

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
    if (-not $reflinkSupported) { throw 'The primary native cache fixture requires a clone-capable filesystem.' }
    $pinnedExtents = @(Get-CacheProbeExtent -Path $source.path)
    $cloneImages = @(
        foreach ($owned in @($first, $other)) {
            [ordered]@{
                Path=$owned.binary
                IndependentFile=$independentInodes
                SharedExtentsWithPin=(Test-CacheProbeSharedExtent -PinnedExtents $pinnedExtents -Image $owned.binary)
            }
        }
    )
    $sharedWhenSupported = @($cloneImages | Where-Object { $_.IndependentFile -and $_.SharedExtentsWithPin }).Count -eq 2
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
    $hardRoot = Join-Path $EvidenceRoot 'hard-linked-image'
    $hardCache = Join-Path $hardRoot "TestResults/dolt-test-instances/runtime/dolt-linux-$pin"
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $hardCache))
    $hardSource = Join-Path $hardRoot 'regular-pinned-source'
    & (Get-Command cp -CommandType Application -ErrorAction Stop | Select-Object -First 1) --reflink=always -- $cache $hardSource
    if ($LASTEXITCODE) { throw 'Could not stage a distinct source for the hard-link refusal.' }
    $null = New-Item -ItemType HardLink -Path $hardCache -Target $hardSource
    $hardLinked = $false
    try { $null = & $runner -Operation ResolveBinary -RepositoryRoot $hardRoot }
    catch { $hardLinked = $_.Exception.Message -like '*not an independently owned regular file*' }
    finally {
        [IO.File]::Delete($hardCache)
        [IO.File]::Delete($hardSource)
    }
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

    $fallbackRoot = Join-Path '/dev/shm' ("dolt-cache-lifetime-" + [guid]::NewGuid().ToString('N'))
    $fallback = Invoke-CacheProbeFallbackLifetime -Runner $runner -Pinned $cache -Pin $pin -Root $fallbackRoot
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
        FallbackImageVerifiedAndRetired = $fallback.VerifiedPrivateCopy -and $fallback.ExecutableRetired
        ImageOwnership = [ordered]@{
            SymbolicLinkRefused=$linked
            HardLinkRefused=$hardLinked
            CloneImages=$cloneImages
            Fallback=$fallback
        }
        StoppedImageRetired = -not (Test-Path -LiteralPath $first.binary)
        OtherLiveImagePreserved = $siblingReady
        DataAndReceiptsPreserved = $retained
    }
    $observation | ConvertTo-Json -Depth 6 -Compress
} finally {
    foreach ($job in $jobs) { Remove-Job -Job $job -Force }
    foreach ($run in @(Get-ChildItem -LiteralPath (Split-Path -Parent $runtime) -Directory | ForEach-Object {
        $journal = Join-Path $_.FullName 'ownership.json'
        if (Test-Path -LiteralPath $journal) { Get-Content -Raw -LiteralPath $journal | ConvertFrom-Json }
    } | Where-Object state -CEQ 'Ready')) {
        $null = & $runner -Operation Stop -RepositoryRoot $EvidenceRoot -ProcessId $run.processId
    }
}
