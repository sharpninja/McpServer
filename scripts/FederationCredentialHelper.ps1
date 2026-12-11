<#
.SYNOPSIS
Relays a native Dolt request over the Federation caller's private current-user pipe.
.DESCRIPTION
The broker validates the exact gateway origin and supplies a short-lived reference
grant. The helper exchanges the pinned upstream request and response through private
stdin and stdout. Its process environment holds only the invocation pipe name.
.PARAMETER Operation
The upstream credential-helper operation. Federation accepts get only.
.NOTES
2026-12-11 FR-MCP-184 ac-ReceiptsAndLogsContainNoCredentials, FR-MCP-185
ac-UnknownCertificatePinRejected, TR-MCP-FEDERATION-012, TEST-MCP-232/233.
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string] $Operation
)

$ErrorActionPreference = 'Stop'
$client = $null
$reader = $null
$deadline = $null

try {
    if ($Operation -cne 'get' -or $args.Count -ne 0) {
        exit 1
    }

    $pipeName = [Environment]::GetEnvironmentVariable('QBRAIN_PHASE0_TOKEN_PIPE', 'Process')
    if ($IsWindows) {
        if ($pipeName -cnotmatch '^qbrain-federation-[0-9a-f]{32}$') {
            exit 1
        }
    }
    elseif ([string]::IsNullOrEmpty($pipeName) -or ![IO.Path]::IsPathFullyQualified($pipeName) -or
        $pipeName -cnotmatch '/qbrain-fed-clone-[0-9A-Za-z]+/broker$') {
        exit 1
    }

    $inputText = [Console]::In.ReadToEnd()
    if ($inputText.Length -gt 4096) {
        exit 1
    }
    $request = ConvertFrom-Json -InputObject $inputText -AsHashtable
    if ($request -isnot [System.Collections.IDictionary] -or $request.Count -ne 1 -or
        @($request.Keys)[0] -cne 'uri' -or $request['uri'] -isnot [string]) {
        exit 1
    }

    $origin = $null
    if (![Uri]::TryCreate($request['uri'], [UriKind]::Absolute, [ref] $origin) -or
        $origin.Scheme -cne 'https' -or $origin.UserInfo -or $origin.AbsolutePath -cne '/' -or
        $origin.Query -or $origin.Fragment) {
        exit 1
    }

    $encoding = [Text.UTF8Encoding]::new($false, $true)
    $options = [IO.Pipes.PipeOptions]::Asynchronous -bor [IO.Pipes.PipeOptions]::CurrentUserOnly
    $client = [IO.Pipes.NamedPipeClientStream]::new(
        '.', $pipeName, [IO.Pipes.PipeDirection]::InOut, $options,
        [Security.Principal.TokenImpersonationLevel]::Identification)
    $deadline = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(5))
    [void] $client.ConnectAsync($deadline.Token).GetAwaiter().GetResult()
    $reader = [IO.StreamReader]::new($client, $encoding, $false, 1024, $true)
    $requestLine = @{ uri = $request['uri'] } | ConvertTo-Json -Compress
    $requestBytes = $encoding.GetBytes($requestLine + [char]10)
    [void] $client.WriteAsync($requestBytes, 0, $requestBytes.Length, $deadline.Token).GetAwaiter().GetResult()

    $response = $reader.ReadLineAsync($deadline.Token).AsTask().GetAwaiter().GetResult()
    if ([string]::IsNullOrEmpty($response) -or $response.Length -gt 65536) {
        exit 1
    }
    [Console]::Out.WriteLine($response)
    exit 0
}
catch {
    exit 1
}
finally {
    if ($null -ne $reader) { $reader.Dispose() }
    if ($null -ne $client) { $client.Dispose() }
    if ($null -ne $deadline) { $deadline.Dispose() }
}
