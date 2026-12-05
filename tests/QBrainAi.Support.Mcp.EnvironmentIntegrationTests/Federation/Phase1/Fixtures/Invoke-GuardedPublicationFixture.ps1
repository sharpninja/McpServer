<#
.SYNOPSIS
Exercises the owned HTTPS publication.accept route and native Dolt compare-and-swap.
.DESCRIPTION
The fixture stages a real committed candidate in an owned file-backed upload repository.
The publisher alone advances the public ref. SQLite readback uses an independent process.
.NOTES
2026-11-26 TASK-FEDPH0-003, FR-MCP-178/181/185, TR-MCP-FEDERATION-005/008/012,
TEST-MCP-226/229/233. All identities, repos, and endpoints are disposable.
2026-12-05, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
Run the unchanged publication oracle against a fresh native Dolt seed and current build.
2026-12-05, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
Resolve the local upload repository as an absolute file URI on both supported platforms.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Runtime,
    [Parameter(Mandatory)][string]$Assembly,
    [Parameter(Mandatory)][string]$Dolt,
    [Parameter(Mandatory)][string]$Dotnet,
    [Parameter(Mandatory)][string]$Receipt,
    [ValidateSet('None','ReplyLost','BeforeMove','AfterMove','AfterReceipt')][string]$Fault='None',
    [switch]$SourceDirty,[switch]$HubDirty,[switch]$RejectStaleHead
)
$ErrorActionPreference='Stop'
foreach ($inputFile in @($Assembly,$Dolt,$Dotnet)) {
    if (!(Test-Path -LiteralPath $inputFile -PathType Leaf)) { throw 'A pinned fixture input is missing.' }
}
if (Test-Path -LiteralPath $Receipt) { throw 'Receipt already exists.' }
$run=Join-Path $Runtime ((Get-Date -Format 'yyyyMMddTHHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8))
if (!$PSCmdlet.ShouldProcess($run,'Exercise guarded publication on disposable committed data')) { return }
$null=New-Item -ItemType Directory -Path $run
$encoding=[Text.UTF8Encoding]::new($false,$true)
$config=Join-Path $run 'config'
$null=New-Item -ItemType Directory -Path (Join-Path $config '.dolt')
[IO.File]::WriteAllText((Join-Path $config '.dolt/config_global.json'),(@{'metrics.disabled'='true'}|ConvertTo-Json -Compress),$encoding)
$repos=@{seed=(Join-Path $run 'seed')}
[void][IO.Directory]::CreateDirectory($repos.seed)
$identity=[ordered]@{nodeId='a129208d-3fb4-43ee-987b-a09bc673643a';projectId='e16f1602-07df-4438-9e20-3495a8262ef1';hubEpoch=71}
$requestId='19533c65-c792-4f2b-9970-9c18e7e76cab'
[IO.File]::WriteAllText((Join-Path $run 'seed.json'),($identity|ConvertTo-Json -Compress),$encoding)
$reference=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
$events=[Collections.Generic.List[object]]::new()
$children=[Collections.Generic.List[Diagnostics.Process]]::new()
$publishers=[Collections.Generic.List[object]]::new()
$publisherHandles=[Collections.Generic.List[object]]::new()
$passed=$false
$stage='prepare'
$failure=$null

function Start-OwnedFixtureProcess {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Executable,[string]$Directory,[string[]]$Arguments,[switch]$Native)
    if (!$PSCmdlet.ShouldProcess($Executable,'Start owned fixture child')) {return}
    $info=[Diagnostics.ProcessStartInfo]::new($Executable)
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardInput=$true
    $info.RedirectStandardOutput=$true
    $info.RedirectStandardError=$true
    $info.WorkingDirectory=$Directory
    foreach ($arg in $Arguments) {$info.ArgumentList.Add($arg)}
    foreach ($name in @($info.Environment.Keys|Where-Object {$_ -like 'DOLT_*' -or $_ -like 'QBRAIN_PHASE0_*'})) {
        [void]$info.Environment.Remove($name)
    }
    $info.Environment['DOTNET_CLI_TELEMETRY_OPTOUT']='1'
    $info.Environment['TEMP']=$run
    $info.Environment['TMP']=$run
    $info.Environment['TMPDIR']=$run
    if ($Native) {
        $info.Environment['DOLT_ROOT_PATH']=$config
        $info.Environment['DOLT_DISABLE_VERSION_CHECKS']='true'
        $info.Environment['DOLT_DISABLE_EVENT_FLUSH']='true'
        $info.Environment['DOLT_DISABLE_CHUNK_JOURNAL']='true'
    }
    $p=[Diagnostics.Process]::Start($info)
    $children.Add($p)
    $p
}

function Get-SafeOutput {
    param([AllowEmptyString()][string]$Text)
    if ($Text.Contains($reference,[StringComparison]::Ordinal)) {throw 'Fixture credential appeared in a public capture.'}
    $Text
}

function Read-OwnedResult {
    param([Diagnostics.Process]$Process,[switch]$AllowNativeProgress)
    $output=$Process.StandardOutput.ReadToEndAsync()
    $errors=$Process.StandardError.ReadToEndAsync()
    if (!$Process.WaitForExit(45000)) {throw 'Owned child timed out.'}
    $stdout=Get-SafeOutput $output.Result
    $stderr=Get-SafeOutput $errors.Result
    if ($Process.ExitCode -ne 0 -or (!$AllowNativeProgress -and ![string]::IsNullOrEmpty($stderr))) {
        throw ('Fixture command failed. Exit={0}; text={1}' -f $Process.ExitCode,$stderr)
    }
    if (![string]::IsNullOrEmpty($stderr)) {
        $events.Add([ordered]@{kind='native-progress';pid=$Process.Id;stderr=$stderr})
    }
    $stdout
}

function Invoke-LocalDolt {
    param([string]$Repository,[string[]]$Arguments)
    $process=Start-OwnedFixtureProcess -Executable $Dolt -Directory $repos[$Repository] -Arguments $Arguments -Native
    $process.StandardInput.Close()
    $output=Read-OwnedResult $process -AllowNativeProgress
    $events.Add([ordered]@{kind='dolt';repository=$Repository;command=$Arguments[0];pid=$process.Id;exit=$process.ExitCode})
    $output
}

function Read-LocalDoltValue {
    param([string]$Repository,[string]$Query)
    $text=Invoke-LocalDolt $Repository @('sql','-r','csv','-q',$Query)
    $lines=@($text.Trim() -split '\r?\n')
    if ($lines.Count -ne 2) {throw 'Expected exactly one native scalar row.'}
    $lines[1]
}

function Read-PublicationState {
    param([string]$Name)
    $state=[ordered]@{kind='state';name=$Name}
    foreach ($key in @('source','public','hub','other')) {
        $state[$key+'Head']=Read-LocalDoltValue $key "SELECT DOLT_HASHOF('HEAD') AS head"
        $state[$key+'Value']=Read-LocalDoltValue $key 'SELECT val FROM fixture WHERE id=1'
    }
    $state.sourceCommittedValue=Read-LocalDoltValue 'source' "SELECT val FROM fixture AS OF 'main' WHERE id=1"
    $state.featureHead=Read-LocalDoltValue 'public' "SELECT DOLT_HASHOF('fixture-branch') AS head"
    $state.ancestry=(Invoke-LocalDolt 'public' @('sql','-r','csv','-q','SELECT commit_hash FROM dolt_log')).Trim() -split '\r?\n'
    if (Test-Path -LiteralPath (Join-Path $run 'publication.db')) {
        $reader=Start-OwnedFixtureProcess -Executable $Dotnet -Directory $run -Arguments @($Assembly,'--federation-publication','read',$run)
        $reader.StandardInput.Close()
        $state.durable=(Read-OwnedResult $reader)|ConvertFrom-Json -AsHashtable
    }
    $events.Add($state)
    $state
}

function Start-PublicationFixture {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Boundary)
    if (!$PSCmdlet.ShouldProcess($run,'Start owned TLS publication fixture')) {return}
    $p=Start-OwnedFixtureProcess -Executable $Dotnet -Directory $run -Arguments @($Assembly,'--federation-publication',$run,$Dolt,$Boundary)
    $errors=$p.StandardError.ReadToEndAsync()
    $p.StandardInput.WriteLine($reference)
    $p.StandardInput.Flush()
    $timeout=[Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(15))
    try {$line=$p.StandardOutput.ReadLineAsync($timeout.Token).AsTask().GetAwaiter().GetResult()}
    finally {$timeout.Dispose()}
    $hint=(Get-SafeOutput $line)|ConvertFrom-Json -AsHashtable
    if ($hint.pid -ne $p.Id -or ([uri]$hint.origin).Host -cne '127.0.0.1') {throw 'Publication fixture origin or PID differs.'}
    $publishers.Add([ordered]@{pid=$p.Id;mode=$Boundary;origin=$hint.origin})
    $handle=[pscustomobject]@{Process=$p;Hint=$hint;Errors=$errors}
    $publisherHandles.Add($handle)
    $handle
}

function Invoke-PublicationFixture {
    param($Server,[System.Collections.IDictionary]$InputTuple)
    $p=Start-OwnedFixtureProcess -Executable $Dotnet -Directory $run -Arguments @($Assembly,'--federation-publication','request',$Server.Hint.origin,$Server.Hint.caPath,$Server.Hint.pin)
    $p.StandardInput.WriteLine($reference)
    $p.StandardInput.WriteLine(($InputTuple|ConvertTo-Json -Compress))
    $p.StandardInput.Close()
    $response=(Read-OwnedResult $p)|ConvertFrom-Json -AsHashtable
    $events.Add([ordered]@{kind='request';publisherPid=$Server.Process.Id;clientPid=$p.Id;result=$response})
    $response
}

try {
    $stage='seed'
    $null=Invoke-LocalDolt 'seed' @('init','--name','Publication Fixture','--email','publication@example.invalid')
    $null=Invoke-LocalDolt 'seed' @('sql','-q',"CREATE TABLE fixture (id INT PRIMARY KEY, val VARCHAR(32)); INSERT INTO fixture VALUES (1,'base'),(2,'branch'),(3,'main')")
    $null=Invoke-LocalDolt 'seed' @('add','fixture')
    $null=Invoke-LocalDolt 'seed' @('commit','-m','fixture baseline')
    $null=Invoke-LocalDolt 'seed' @('branch','fixture-branch')
    foreach ($name in @('source','upload','public','hub','other')) {
        $repo=Join-Path $run $name
        Copy-Item -LiteralPath $repos.seed -Destination $repo -Recurse
        $repos[$name]=$repo
    }
    $before=Read-PublicationState 'baseline'
    $baseline=$before.publicHead
    if ($baseline -cnotmatch '^[0-9a-v]{32}$' -or $before.publicValue -cne 'base' -or $before.sourceHead -ne $baseline) {
        throw 'Unexpected native publication baseline.'
    }
    $uploadPath=[IO.Path]::GetFullPath((Join-Path $repos.upload '.dolt/noms'))
    $uploadUri=[Uri]::new($uploadPath,[UriKind]::Absolute)
    if (!$uploadUri.IsFile -or $uploadUri.Host -ne '' -or $uploadUri.LocalPath -cne $uploadPath) {
        throw 'The publication fixture upload path must resolve to the owned local repository.'
    }
    $remote=$uploadUri.AbsoluteUri
    $null=Invoke-LocalDolt 'source' @('config','--local','--add','user.name','Task003 Fixture')
    $null=Invoke-LocalDolt 'source' @('config','--local','--add','user.email','task003@example.invalid')
    $null=Invoke-LocalDolt 'public' @('config','--local','--add','user.name','Task003 Publisher Fixture')
    $null=Invoke-LocalDolt 'public' @('config','--local','--add','user.email','task003-publisher@example.invalid')
    $null=Invoke-LocalDolt 'source' @('sql','-q',"UPDATE fixture SET val='published' WHERE id=1")
    $null=Invoke-LocalDolt 'source' @('add','fixture')
    $null=Invoke-LocalDolt 'source' @('commit','-m','fixture publication candidate')
    $candidate=Read-LocalDoltValue 'source' "SELECT DOLT_HASHOF('HEAD') AS head"
    if ($candidate -eq $baseline -or $candidate -cnotmatch '^[0-9a-v]{32}$') {throw 'Candidate was not independently committed.'}
    if ($SourceDirty) {$null=Invoke-LocalDolt 'source' @('sql','-q',"UPDATE fixture SET val='source-draft' WHERE id=1")}
    if ($HubDirty) {$null=Invoke-LocalDolt 'hub' @('sql','-q',"UPDATE fixture SET val='hub-draft' WHERE id=1")}
    $null=Invoke-LocalDolt 'source' @('remote','add','candidate-upload',$remote)
    $null=Invoke-LocalDolt 'public' @('remote','add','candidate-upload',$remote)
    $stage='upload'
    $null=Invoke-LocalDolt 'source' @('push','candidate-upload','main')
    $uploadBefore=Read-LocalDoltValue 'upload' "SELECT DOLT_HASHOF('HEAD') AS head"
    if ($uploadBefore -ne $candidate) {throw 'Candidate was not retained in the isolated upload store.'}
    $afterUpload=Read-PublicationState 'after-upload'
    if ($afterUpload.publicHead -ne $baseline -or $afterUpload.publicValue -ne 'base') {throw 'Upload changed public state.'}
    $inputTuple=[ordered]@{requestId=$requestId;projectId=$identity.projectId;branch='main';hubEpoch=$identity.hubEpoch;
        candidateHead=$candidate;expectedPublishedHead=$baseline}

    $stage='first-publication'
    $server=Start-PublicationFixture $Fault
    if ($RejectStaleHead) {
        $stage='stale-head'
        $beforeStale=Read-PublicationState 'before-stale-head'
        $stale=[ordered]@{}
        foreach($entry in $inputTuple.GetEnumerator()) {$stale[$entry.Key]=$entry.Value}
        $stale.requestId=[guid]::NewGuid().ToString()
        $stale.expectedPublishedHead=$candidate
        $reply=Invoke-PublicationFixture $server $stale
        $afterStale=Read-PublicationState 'after-stale-head'
        if ($reply.status -ne 409 -or $reply.version -cne '2.0' -or $reply.reply.code -cne 'published_head_conflict') {
            throw 'Stale expected head was not rejected by the live guarded route.'
        }
        $beforeStale=[ordered]@{} + $beforeStale
        $afterStale=[ordered]@{} + $afterStale
        $beforeStale.Remove('name')
        $afterStale.Remove('name')
        if (($beforeStale | ConvertTo-Json -Depth 10 -Compress) -cne ($afterStale | ConvertTo-Json -Depth 10 -Compress) -or
            $afterStale.durable.generation -ne 7 -or $afterStale.durable.intents.Count -ne 0) {
            throw 'Stale rejection changed protected state or the durable ledger.'
        }
        $stage='first-publication'
    }

    $first=Invoke-PublicationFixture $server $inputTuple
    if ($Fault -eq 'None') {
        if ($first.status -ne 200 -or $first.version -ne '2.0') {throw 'Initial canonical endpoint acceptance failed.'}
    } else {
        if (!$first.connectionLost) {throw 'First reply did not fail at the configured boundary.'}
        if ($Fault -ne 'ReplyLost' -and (!$server.Process.WaitForExit(10000) -or $server.Process.ExitCode -ne 85)) {
            throw 'Publisher did not die at the designated boundary.'
        }
        $timer=[Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(5))
        try {$marker=$server.Process.StandardOutput.ReadLineAsync($timer.Token).AsTask().GetAwaiter().GetResult()|ConvertFrom-Json -AsHashtable}
        finally {$timer.Dispose()}
        if ($marker.boundary -cne $Fault -or $marker.pid -ne $server.Process.Id) {throw 'Real fault boundary did not match.'}
        $events.Add([ordered]@{kind='fault';marker=$marker;processExited=$server.Process.HasExited})
    }
    $afterFirst=Read-PublicationState 'after-first-attempt'
    $beforeMove=$Fault -eq 'BeforeMove'
    $pending=$Fault -in @('BeforeMove','AfterMove')
    if ($afterFirst.publicHead -ne $(if ($beforeMove) {$baseline} else {$candidate}) -or
        $afterFirst.durable.intents.Count -ne 1 -or $afterFirst.durable.intents[0].state -ne $(if ($pending) {'Prepared'} else {'Completed'})) {
        throw 'The protected ref and durable intent did not match the interruption boundary.'
    }
    if ($pending -and ($null -ne $afterFirst.durable.intents[0].receiptId -or $afterFirst.durable.generation -ne 7)) {
        throw 'An incomplete publication has a completed receipt or incremented generation.'
    }
    if ($Fault -notin @('None','ReplyLost')) {$server=Start-PublicationFixture 'None'}

    $stage='recovery-and-retry'
    $recovered=Invoke-PublicationFixture $server $inputTuple
    $afterRecovery=Read-PublicationState 'after-recovery'
    if ($afterRecovery.publicHead -ne $candidate -or $afterRecovery.durable.generation -ne 8 -or
        $afterRecovery.durable.intents.Count -ne 1 -or $afterRecovery.durable.intents[0].state -ne 'Completed') {
        throw 'Native protected ref and durable generation did not converge before publisher reopen.'
    }
    $previousPublisherPid=$server.Process.Id
    $server.Process.StandardInput.WriteLine('stop')
    $server.Process.StandardInput.Flush()
    if (!$server.Process.WaitForExit(10000) -or $server.Process.ExitCode -ne 0) {throw 'Publisher did not stop before durable reopen.'}
    $server=Start-PublicationFixture 'None'
    if ($server.Process.Id -eq $previousPublisherPid) {throw 'Reopen did not use a fresh publisher process.'}
    $again=Invoke-PublicationFixture $server $inputTuple
    $expectedReply=if ($Fault -eq 'None') {$first.reply} else {$recovered.reply}
    foreach ($result in @($recovered,$again)) {
        if ($result.status -ne 200 -or $result.reply.publishedHead -ne $candidate -or
            $result.reply.requestId -cne $requestId -or $result.reply.hubEpoch -ne $identity.hubEpoch -or
            $result.reply.publishedGeneration -ne 8 -or [guid]$result.reply.receiptId -eq [guid]::Empty -or
            (($result.reply|ConvertTo-Json -Compress) -cne ($expectedReply|ConvertTo-Json -Compress))) {
            throw 'Recovered and retried response did not identify one stable publication.'
        }
    }

    $stage='conflicting-retry'
    $conflict=[ordered]@{}
    foreach($entry in $inputTuple.GetEnumerator()) {$conflict[$entry.Key]=$entry.Value}
    $conflict.candidateHead=$baseline
    $different=Invoke-PublicationFixture $server $conflict
    if ($different.status -ne 409 -or $different.version -ne '2.0' -or $different.reply.code -cne 'request_id_conflict') {throw 'Conflicting request reuse was not rejected.'}
    $final=Read-PublicationState 'final'
    $intent=$final.durable.intents[0]
    if ($final.publicHead -ne $candidate -or $final.publicValue -cne 'published' -or
        $final.sourceValue -ne $(if ($SourceDirty) {'source-draft'} else {'published'}) -or
        $final.hubValue -ne $(if ($HubDirty) {'hub-draft'} else {'base'}) -or
        $final.sourceCommittedValue -cne 'published' -or $final.hubHead -ne $baseline -or
        $final.otherHead -ne $before.otherHead -or $final.otherValue -ne $before.otherValue -or
        $final.featureHead -ne $before.featureHead -or
        (($final.ancestry -join '|') -cne (@($before.ancestry[0],$candidate)+@($before.ancestry|Select-Object -Skip 1) -join '|')) -or
        $final.durable.intents.Count -ne 1 -or $intent.state -ne 'Completed' -or
        $intent.receiptId -ne $again.reply.receiptId -or $intent.generation -ne $again.reply.publishedGeneration -or
        $intent.requestId -ne $requestId -or $intent.nodeId -ne $identity.nodeId -or $intent.projectId -ne $identity.projectId -or
        $intent.candidate -ne $candidate -or $intent.expected -ne $baseline -or $intent.publishedHead -ne $candidate -or
        $intent.epoch -ne $identity.hubEpoch -or $intent.branch -ne 'main' -or
        (Read-LocalDoltValue 'upload' "SELECT DOLT_HASHOF('HEAD') AS head") -ne $candidate) {
        throw 'Final durable receipt, ancestry, isolated candidate, or protected working-state readback differs.'
    }
    $server.Process.StandardInput.WriteLine('stop')
    $server.Process.StandardInput.Flush()
    if (!$server.Process.WaitForExit(10000) -or $server.Process.ExitCode -ne 0) {throw 'Recovered publisher did not stop cleanly.'}
    $passed=$true
} catch {
    $failure=Get-SafeOutput $_.Exception.Message
} finally {
    foreach ($child in $children) {
        if (!$child.HasExited) {
            try {$child.StandardInput.Close()} catch [ObjectDisposedException] {$events.Add([ordered]@{kind='closed-input';pid=$child.Id})}
            if (!$child.WaitForExit(1000)) {$child.Kill($true);[void]$child.WaitForExit(2500)}
        }
    }
    foreach ($handle in $publisherHandles) {
        if ($handle.Process.HasExited) {
            $events.Add([ordered]@{kind='publisher-exit';pid=$handle.Process.Id;exit=$handle.Process.ExitCode;
                stderr=(Get-SafeOutput $handle.Errors.Result)})
        }
    }
}
$record=[ordered]@{timestampLocal=(Get-Date -Format s);passed=$passed;stage=$stage;failure=$failure;fault=$Fault;
    sourceDirty=$SourceDirty.IsPresent;hubDirty=$HubDirty.IsPresent;rejectStaleHead=$RejectStaleHead.IsPresent;run=$run.Replace('\','/');publisherProcesses=$publishers.ToArray();
    candidateIngress='native Dolt local file remote';events=$events.ToArray();allOwnedProcessesExited=(@($children|Where-Object {!$_.HasExited}).Count -eq 0);
    doltSha256=(Get-FileHash -LiteralPath $Dolt).Hash;fixtureSha256=(Get-FileHash -LiteralPath $Assembly).Hash}
[IO.File]::WriteAllText($Receipt,($record|ConvertTo-Json -Depth 12),$encoding)
[ordered]@{passed=$passed;stage=$stage;failure=$failure;sha256=(Get-FileHash -LiteralPath $Receipt).Hash;receipt=$Receipt}|ConvertTo-Json -Compress
