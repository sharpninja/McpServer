<#
.SYNOPSIS
Measures native TLS fetch through the Task003 typed gateway and owned private backend.
.DESCRIPTION
Uses only ephemeral IPv4 loopback, a current-user broker, and stdin fixture credentials.
.NOTES
2026-11-26 TASK-FEDPH0-003, FR-MCP-185, TR-MCP-FEDERATION-012, TEST-MCP-233.
2026-11-26 TASK-FEDPH0-007, plan section 5 B10; FR-MCP-179/185, TR-MCP-FEDERATION-006/012,
TEST-MCP-227/233. Adapted from the verified Task003 positive-source fetch predecessor
Invoke-OwnedDoltReadProof.ps1 (SHA256 558F45B15022E90737EFC65695FAB6E2B11FD012EC4D2DDCD07AAAD2D3E18DA2).
The readback verifies the B10 relation and ancestry.
2026-12-04 TASK-FEDPH0-007 B10, FR-MCP-185 ac-UnknownCertificatePinRejected,
TR-MCP-FEDERATION-012 and TEST-MCP-233. Binds the same readback to the Linux native
client and verifies ownership of the helper socket before serving a credential.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Runtime,
    [Parameter(Mandatory)][string]$Dolt,
    [Parameter(Mandatory)][string]$Pwsh,
    [Parameter(Mandatory)][string]$Helper,
    [Parameter(Mandatory)][string]$Seed,
    [Parameter(Mandatory)][string]$Baseline,
    [Parameter(Mandatory)][string]$Dotnet,
    [Parameter(Mandatory)][string]$Receipt,
    [Parameter(Mandatory)][ValidateRange(1,3)][int]$Ordinal,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-v]{32}$')][string]$ExpectedHead,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-v]{32}$')][string]$ExpectedBaseline,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-F]{64}$')][string]$ExpectedRows
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -and !$IsLinux) { throw 'Use the named native Linux or Windows fixture host.' }
$gatewayDll = Join-Path $Runtime 'gateway/bin/Release/net10.0/NativeLoopbackGateway.dll'
$backendExe = Join-Path $Runtime $(if ($IsWindows) { 'owned-read-backend.exe' } else { 'owned-read-backend' })
$expectedDoltHash = if ($IsWindows) { 'A14186182672279AAA5DF8E88ADFCCB56922A74B7BF1FFD40CB411D306E59820' }
    else { '17A1414D6887B6691E0D16CF344119FCEE47E050C961073BD1572101D0A75834' }
foreach ($file in @($Dolt,$Pwsh,$Helper,$Dotnet,$gatewayDll,$backendExe,(Join-Path $Seed 'manifest'),(Join-Path $Baseline 'manifest'))) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw 'A run input is absent.' }
}
if ($ExpectedHead -ceq $ExpectedBaseline -or (Get-FileHash -LiteralPath $Dolt).Hash -cne $expectedDoltHash) {
    throw 'The native runtime or distinct baseline and published heads are invalid.'
}
if (Test-Path -LiteralPath $Receipt) { throw 'The receipt already exists.' }
$run = Join-Path $Runtime ((Get-Date -Format 'yyyyMMddTHHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
if (!$PSCmdlet.ShouldProcess($run,'Measure one owned subscriber fetch')) { return }
$null = New-Item -ItemType Directory -Path $run
$config = Join-Path $run 'client-config'
$null = New-Item -ItemType Directory -Path (Join-Path $config '.dolt')
$backendRoot = Join-Path $run 'backend-data'
$null = New-Item -ItemType Directory -Path $backendRoot
$publicStore = Join-Path $backendRoot 'atlas-public'
Copy-Item -LiteralPath $Seed -Destination $publicStore -Recurse
$manifest = (Get-FileHash -LiteralPath (Join-Path $Seed 'manifest')).Hash
if ($manifest -ne (Get-FileHash -LiteralPath (Join-Path $publicStore 'manifest')).Hash) { throw 'Seed manifest mismatch.' }
$helperCopy = Join-Path $run 'credential helper & broker.ps1'
Copy-Item -LiteralPath $Helper -Destination $helperCopy
$helperHash = (Get-FileHash -LiteralPath $Helper).Hash
if ($helperHash -ne (Get-FileHash -LiteralPath $helperCopy).Hash) { throw 'Helper copy mismatch.' }
$encoding = [Text.UTF8Encoding]::new($false,$true)
[IO.File]::WriteAllText((Join-Path $config '.dolt/config_global.json'),(@{'metrics.disabled'='true'}|ConvertTo-Json -Compress),$encoding)
$backendKey = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$reference = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
$deadline = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(75))
$pipeOptions = [IO.Pipes.PipeOptions]::Asynchronous -bor [IO.Pipes.PipeOptions]::CurrentUserOnly
$pipeName = 'qb-phase0-task007-' + [guid]::NewGuid().ToString('N')
$policy = Join-Path $run 'policy.json'
$clonePath = Join-Path $run 'subscriber'
$ownerSid = if ($IsWindows) { [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
$brokerRoot = $null
$ownerUid = if ($IsLinux) { & /usr/bin/id -u }
$commands = [Collections.Generic.List[object]]::new()
$children = [Collections.Generic.List[Diagnostics.Process]]::new()
$gateway = $null
$backend = $null
$pipe = $null
$stage = 'gateway'
$passed = $false
$fetchStart = $null
$fetchMilliseconds = $null
$fetchSucceeded = $false
$forbiddenCapture = '[fixture credential in output]'
$seen = [ordered]@{helperCalls=0;brokerCurrentUserOnly=$false;brokerCallerMatches=$false}

function Start-FixtureChild {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$File,[string[]]$Argument,[string]$Directory,[switch]$DoltRuntime,[switch]$Strict,[switch]$KeepInput)
    $info = [Diagnostics.ProcessStartInfo]::new($File)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.WorkingDirectory = $Directory
    foreach ($value in $Argument) { $info.ArgumentList.Add($value.Replace('\','/')) }
    foreach ($name in @($info.Environment.Keys|Where-Object {$_ -like 'DOLT_*' -or $_ -like 'QBRAIN_PHASE0_*'})) {
        [void]$info.Environment.Remove($name)
    }
    $info.Environment['TEMP'] = $run
    $info.Environment['TMP'] = $run
    $info.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    if ($DoltRuntime) {
        if ($IsWindows) { $info.Environment['PATH'] = 'C:/msys64/mingw64/bin;' + $info.Environment['PATH'] }
        $info.Environment['DOLT_ROOT_PATH'] = $config
        $info.Environment['DOLT_DISABLE_VERSION_CHECKS'] = 'true'
        $info.Environment['DOLT_DISABLE_EVENT_FLUSH'] = 'true'
        $info.Environment['DOLT_DISABLE_CHUNK_JOURNAL'] = 'true'
    }
    if ($Strict) {
        $info.Environment['DOLT_FEDERATION_TRANSPORT_POLICY'] = $policy
        $info.Environment['QBRAIN_PHASE0_TOKEN_PIPE'] = $pipeName
    }
    if (!$PSCmdlet.ShouldProcess($File, "Start owned fixture process")) { return }
    $child = [Diagnostics.Process]::Start($info)
    $children.Add($child)
    if (!$KeepInput) { $child.StandardInput.Close() }
    return $child
}

function Read-FixtureLine {
    param([Diagnostics.Process]$Child)
    $Child.StandardOutput.ReadLineAsync($deadline.Token).AsTask().GetAwaiter().GetResult()
}

function Get-FixtureSafeText {
    param([AllowEmptyString()][string]$Value)
    if ($Value.Contains($reference,[StringComparison]::Ordinal) -or $Value.Contains($backendKey,[StringComparison]::Ordinal)) {
        return $forbiddenCapture
    }
    return [regex]::Replace($Value,'/single_symmetric_key_sealed_request/\S+','/single_symmetric_key_sealed_request/[fixture-location-omitted]')
}

function Get-FixtureResult {
    param([Diagnostics.Process]$Child,[Threading.Tasks.Task[string]]$Output,[Threading.Tasks.Task[string]]$ErrorOutput)
    [void]$Child.WaitForExitAsync($deadline.Token).GetAwaiter().GetResult()
    [ordered]@{pid=$Child.Id;exitCode=$Child.ExitCode;stdout=(Get-FixtureSafeText $Output.Result);stderr=(Get-FixtureSafeText $ErrorOutput.Result)}
}

function Invoke-OwnedReadCommand {
    param([string]$Directory,[string[]]$Arguments)
    $child = Start-FixtureChild -File $Dolt -Argument $Arguments -Directory $Directory -DoltRuntime
    $result = Get-FixtureResult $child $child.StandardOutput.ReadToEndAsync() $child.StandardError.ReadToEndAsync()
    $commands.Add($result)
    if ($result.exitCode -ne 0) { throw "Owned subscriber command failed ($($Arguments[0]))." }
    return $result.stdout
}

function Get-ObservedLine {
    param([string]$Query)
    $result = Invoke-OwnedReadCommand $clonePath @('sql','-r','csv','-q',$Query)
    return @($result.Trim() -split '\r?\n' | Select-Object -Skip 1)
}

function Test-FixtureLoopback {
    param([string]$Origin,[string]$Scheme)
    $address = [uri]$Origin
    if ($address.Scheme -cne $Scheme -or $address.Host -cne '127.0.0.1' -or $address.Port -lt 1024 -or
        $address.UserInfo -or $address.AbsolutePath -ne '/' -or $address.Query -or $address.Fragment) {
        throw 'The process did not supply an owned IPv4 loopback origin.'
    }
}

try {
    $stage = 'prepare-subscriber'
    $baselinePath = [IO.Path]::GetFullPath($Baseline)
    $baselineUri = if ($IsWindows) { ([uri]$baselinePath).AbsoluteUri }
        else { ([UriBuilder]::new('file','',-1,$baselinePath)).Uri.AbsoluteUri }
    $null = Invoke-OwnedReadCommand $run @('clone',$baselineUri,$clonePath)
    $seen.baselineHead = @(Get-ObservedLine "SELECT DOLT_HASHOF('HEAD') AS head")[0]
    if ($seen.baselineHead -cne $ExpectedBaseline) { throw 'Subscriber started at a different baseline.' }
    $stage = 'gateway'
    $gateway = Start-FixtureChild -File $Dotnet -Argument @($gatewayDll,$run) -Directory $run -KeepInput
    $gatewayError = $gateway.StandardError.ReadToEndAsync()
    $gateway.StandardInput.WriteLine($backendKey)
    $gateway.StandardInput.WriteLine($reference)
    $gateway.StandardInput.Flush()
    $hint = Read-FixtureLine $gateway | ConvertFrom-Json -AsHashtable
    Test-FixtureLoopback $hint.origin 'https'
    if ([IO.Path]::GetFullPath($hint.caPath) -cne [IO.Path]::GetFullPath((Join-Path $run 'gateway-ca.pem'))) {
        throw 'CA file is outside run root.'
    }
    if ([Convert]::FromBase64String($hint.pin).Length -ne 32) { throw 'Gateway pin width is invalid.' }
    $seen.gatewayOrigin = $hint.origin
    $seen.gatewayCaHash = (Get-FileHash -LiteralPath $hint.caPath).Hash
    $seen.gatewayPin = $hint.pin
    $seen.gatewayPid = $gateway.Id
    $stage = 'backend'
    $backend = Start-FixtureChild -File $backendExe -Argument @((Join-Path $run 'backend-data'),$hint.origin) -Directory $run -DoltRuntime -KeepInput
    $backendError = $backend.StandardError.ReadToEndAsync()
    $backend.StandardInput.WriteLine($backendKey)
    $backend.StandardInput.Flush()
    $behind = Read-FixtureLine $backend | ConvertFrom-Json -AsHashtable
    Test-FixtureLoopback $behind.grpc 'http'
    Test-FixtureLoopback $behind.object 'http'
    $seen.backendGrpcOrigin = $behind.grpc
    $seen.backendObjectOrigin = $behind.object
    $seen.backendPid = $backend.Id
    $gateway.StandardInput.WriteLine($behind.grpc)
    $gateway.StandardInput.WriteLine($behind.object)
    $gateway.StandardInput.Flush()
    if ((Read-FixtureLine $gateway) -cne 'ready') { throw 'Gateway did not configure its private backend.' }
    $stage = 'fetch'
    $null = Invoke-OwnedReadCommand $clonePath @('remote','add','measure',"$($hint.origin)/atlas/public")
    $document = [ordered]@{schemaVersion=1;gatewayOrigin=$hint.origin;caBundlePath=$hint.caPath.Replace('\','/');spkiSha256Pins=@($hint.pin);
        helperExecutable=$Pwsh.Replace('\','/');helperArguments=@('-NoProfile','-NonInteractive','-File',$helperCopy.Replace('\','/'))}
    [IO.File]::WriteAllText($policy,($document|ConvertTo-Json -Depth 5),$encoding)
    if ($IsLinux) {
        if ($ownerUid -cnotmatch '^[1-9][0-9]*$') { throw 'Use an ordinary Linux fixture user.' }
        $brokerRoot = Join-Path '/tmp' ('qb3-' + [guid]::NewGuid().ToString('N').Substring(0,24))
        $mode = [IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite -bor [IO.UnixFileMode]::UserExecute
        [void][IO.Directory]::CreateDirectory($brokerRoot,$mode)
        $pipeName = Join-Path $brokerRoot 'broker'
    }
    $pipe = [IO.Pipes.NamedPipeServerStream]::new($pipeName,[IO.Pipes.PipeDirection]::InOut,1,[IO.Pipes.PipeTransmissionMode]::Byte,$pipeOptions)
    if ($IsWindows) {
        $acl = [IO.Pipes.PipesAclExtensions]::GetAccessControl($pipe)
        $rules = @($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
        $seen.brokerCurrentUserOnly = $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -ceq $ownerSid -and
            $rules.Count -eq 1 -and $rules[0].IdentityReference.Value -ceq $ownerSid -and $rules[0].AccessControlType -eq 'Allow'
    } else {
        [IO.File]::SetUnixFileMode($pipeName,([IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite))
        $folder = & /usr/bin/stat --format='%u:%a' -- $brokerRoot
        $socket = & /usr/bin/stat --format='%u:%a' -- $pipeName
        $seen.brokerCurrentUserOnly = $LASTEXITCODE -eq 0 -and $folder -ceq "$($ownerUid):700" -and $socket -ceq "$($ownerUid):600"
    }
    if (!$seen.brokerCurrentUserOnly) { throw 'The broker transport was not current-user only.' }
    $connected = $pipe.WaitForConnectionAsync($deadline.Token)
    $fetchStart = [Diagnostics.Stopwatch]::GetTimestamp()
    $client = Start-FixtureChild -File $Dolt -Argument @('fetch','measure','main') -Directory $clonePath -DoltRuntime -Strict
    $clientOut = $client.StandardOutput.ReadToEndAsync()
    $clientError = $client.StandardError.ReadToEndAsync()
    while (!$client.HasExited) {
        if ($deadline.IsCancellationRequested) { throw 'Owned fetch time budget exceeded.' }
        if (!$connected.Wait(100)) { continue }
        $connected.GetAwaiter().GetResult()
        $reader = [IO.StreamReader]::new($pipe,$encoding,$false,1024,$true)
        try {
            $request = $reader.ReadLineAsync($deadline.Token).AsTask().GetAwaiter().GetResult() | ConvertFrom-Json -AsHashtable
            if ($IsWindows) {
                $account = [Security.Principal.NTAccount]::new($pipe.GetImpersonationUserName())
                $seen.brokerCallerMatches = $account.Translate([Security.Principal.SecurityIdentifier]).Value -ceq $ownerSid
            } else {
                $seen.brokerCallerMatches = $pipe.GetImpersonationUserName() -ceq [Environment]::UserName
            }
            if (!$seen.brokerCallerMatches -or $request.Count -ne 1 -or $request.uri -cne $hint.origin) {
                throw 'Broker saw an unexpected caller or origin.'
            }
            $seen.helperCalls++
            $reply = @{headers=@{'Proxy-Authorization'=@('Bearer '+$reference)}} | ConvertTo-Json -Compress
            $buffer = $encoding.GetBytes($reply + [char]10)
            $pipe.Write($buffer,0,$buffer.Length)
            [Array]::Clear($buffer)
        } finally {
            $reader.Dispose()
            $pipe.Disconnect()
        }
        $connected = $pipe.WaitForConnectionAsync($deadline.Token)
    }
    $fetch = Get-FixtureResult $client $clientOut $clientError
    $fetchMilliseconds = [Diagnostics.Stopwatch]::GetElapsedTime($fetchStart).TotalMilliseconds
    $commands.Add($fetch)
    if ($fetch.exitCode -ne 0 -or $seen.helperCalls -lt 1) { throw 'Pinned CLI fetch failed.' }
    $stage = 'fetched-readback'
    $seen.checkedOutHead = @(Get-ObservedLine "SELECT DOLT_HASHOF('HEAD') AS head")[0]
    $seen.fetchedHead = @(Get-ObservedLine "SELECT DOLT_HASHOF('measure/main') AS head")[0]
    $seen.fetchedHistoryCount = [int](@(Get-ObservedLine "SELECT COUNT(*) AS count FROM dolt_log AS OF 'measure/main'")[0])
    $rows = @(Get-ObservedLine "SELECT CONCAT(Id,':',Notes) AS row_content FROM compat_rows AS OF 'measure/main' ORDER BY Id")
    $seen.fetchedRowCount = $rows.Count
    $seen.fetchedRowsSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($encoding.GetBytes($rows -join "`n")))
    if ($seen.checkedOutHead -cne $ExpectedBaseline -or $seen.fetchedHead -cne $ExpectedHead -or
        $seen.fetchedHistoryCount -ne 10 -or $seen.fetchedRowCount -ne 100 -or $seen.fetchedRowsSha256 -cne $ExpectedRows) {
        throw 'Independent fetch readback differs in source data, ancestry, or checked-out head.'
    }
    $stage = 'observations'
    $seen.processUsage = @($gateway,$backend | ForEach-Object {
        [ordered]@{processId=$_.Id;peakWorkingSet=$_.PeakWorkingSet64;cpuMilliseconds=$_.TotalProcessorTime.TotalMilliseconds}
    })
    $gateway.StandardInput.WriteLine('stop')
    $gateway.StandardInput.Flush()
    $seen.gateway = Read-FixtureLine $gateway | ConvertFrom-Json -AsHashtable
    $backend.StandardInput.WriteLine('stop')
    $backend.StandardInput.Flush()
    $seen.backend = Read-FixtureLine $backend | ConvertFrom-Json -AsHashtable
    if ($seen.gateway.rpcFrames -lt 1 -or $seen.gateway.objectReads -lt 1 -or $seen.backend.rpcCalls -lt 1 -or
        $seen.backend.objectCalls -ne $seen.gateway.objectReads) { throw 'Both transfer boundaries did not observe the requests.' }
    $seen.manifestAfter = (Get-FileHash -LiteralPath (Join-Path $publicStore 'manifest')).Hash
    if ($seen.manifestAfter -ne $manifest) { throw 'Read-only fetch changed backend manifest.' }
    $fetchSucceeded = $true
    $passed = $true
} catch {
    $seen.failure = Get-FixtureSafeText $_.Exception.Message
    $seen.failureLine = $_.InvocationInfo.ScriptLineNumber
} finally {
    if ($null -ne $fetchStart -and $null -eq $fetchMilliseconds) {
        $fetchMilliseconds = [Diagnostics.Stopwatch]::GetElapsedTime($fetchStart).TotalMilliseconds
    }
    if ($null -ne $pipe) { $pipe.Dispose() }
    if ($null -ne $brokerRoot -and [IO.Directory]::Exists($brokerRoot)) { [IO.Directory]::Delete($brokerRoot) }
    foreach ($child in $children) {
        if (!$child.HasExited) {
            try { $child.StandardInput.Close() } catch [ObjectDisposedException] { $seen.controlInputWasAlreadyClosed = $true }
            if (!$child.WaitForExit(1000)) { $child.Kill($true); [void]$child.WaitForExit(2500) }
        }
    }
    if ($null -ne $gateway -and $gateway.HasExited) {
        $seen.gatewayExit = $gateway.ExitCode
        $seen.gatewayStderr = Get-FixtureSafeText $gatewayError.Result
    }
    if ($null -ne $backend -and $backend.HasExited) {
        $seen.backendExit = $backend.ExitCode
        $seen.backendStderr = Get-FixtureSafeText $backendError.Result
    }
    $deadline.Dispose()
}
$secretCapture = @($commands|Where-Object {$_.stdout -eq $forbiddenCapture -or $_.stderr -eq $forbiddenCapture}).Count -gt 0 -or
    $seen.gatewayStderr -eq $forbiddenCapture -or $seen.backendStderr -eq $forbiddenCapture
$receiptObject = [ordered]@{timeLocal=(Get-Date -Format s);passed=($passed -and !$secretCapture -and $seen.gatewayExit -eq 0 -and $seen.backendExit -eq 0);
    stage=$stage;run=$run.Replace('\','/');doltSha256=(Get-FileHash -LiteralPath $Dolt).Hash;helperSha256=$helperHash;seedManifest=$manifest;
    sample=[ordered]@{operation='fetch';ordinal=$Ordinal;milliseconds=$fetchMilliseconds;succeeded=$fetchSucceeded};
    observations=$seen;commands=$commands.ToArray();allOwnedProcessesExited=(@($children|Where-Object {!$_.HasExited}).Count -eq 0);
    fixtureCredentialsDetectedInCapturedOutput=$secretCapture}
[IO.File]::WriteAllText($Receipt,($receiptObject|ConvertTo-Json -Depth 10),$encoding)
[ordered]@{passed=$receiptObject.passed;stage=$stage;receipt=$Receipt;sha256=(Get-FileHash -LiteralPath $Receipt).Hash}|ConvertTo-Json -Compress
