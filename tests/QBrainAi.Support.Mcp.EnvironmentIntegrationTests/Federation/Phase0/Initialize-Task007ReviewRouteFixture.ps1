<#
.SYNOPSIS
Creates the owned B11 private-upload and guarded-publication fixture runtimes.
.DESCRIPTION
Copies the exact tested Task003 fixture sources and applies only the immutable
project namespace / target branch bindings needed for the disposable B11 case.
.NOTES
2026-11-26 TASK-FEDPH0-007 B11, FR-MCP-180 ac-UnrelatedPublicationContinues,
TR-MCP-FEDERATION-007, TEST-MCP-228. The original source and runtime remain retained.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Task003Runtime,
    [Parameter(Mandatory)][string]$FixtureRoot,
    [Parameter(Mandatory)][string]$Dotnet,
    [Parameter(Mandatory)][string]$Go
)

$ErrorActionPreference = 'Stop'
$runtime = (Resolve-Path -LiteralPath $Task003Runtime).ProviderPath
$root = (Resolve-Path -LiteralPath $FixtureRoot).ProviderPath
$target = Join-Path $root 'review-runtimes'
if (Test-Path -LiteralPath $target) { throw 'The B11 runtime output must be newly owned.' }

function Test-Pin {
    param([string]$Path, [string]$Hash)
    if (!(Test-Path -LiteralPath $Path -PathType Leaf) -or (Get-FileHash -LiteralPath $Path).Hash -cne $Hash) {
        throw "The exact B11 donor fixture source changed: $Path"
    }
}

function Convert-ExactFragment {
    param([string]$Content, [string]$Before, [string]$After)
    $index = $Content.IndexOf($Before, [StringComparison]::Ordinal)
    if ($index -lt 0 -or $Content.IndexOf($Before, $index + $Before.Length, [StringComparison]::Ordinal) -ge 0) {
        throw "A B11 source binding anchor was missing or ambiguous: $Before"
    }
    $Content.Remove($index, $Before.Length).Insert($index, $After)
}

function Write-BoundSource {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Path, [string]$Destination, [object[]]$Bindings)
    $content = [IO.File]::ReadAllText($Path)
    foreach ($binding in $Bindings) { $content = Convert-ExactFragment $content $binding.before $binding.after }
    if ($PSCmdlet.ShouldProcess($Destination, 'Write isolated fixture source')) {
        [IO.File]::WriteAllText($Destination, $content, [Text.UTF8Encoding]::new($false, $true))
    }
}

$stageSource = Join-Path $runtime 'amended-native-private-upload'
$publisherSource = Join-Path $runtime 'amended-native-publication'
$gate = Join-Path $stageSource 'gateway'
$up = Join-Path $target 'upload'
$gateway = Join-Path $up 'gateway'
$pub = Join-Path $target 'publisher'
$publisherDependencies = Join-Path $publisherSource 'bin/Release/net10.0'
$publisherReferencePins = [ordered]@{
    'Microsoft.Data.Sqlite.dll' = '1DFBF0E7BC0ACE8F9D411ABDBC64362D5225BDF53AD68444B792AF35AC611E29'
    'SQLitePCLRaw.batteries_v2.dll' = '94AC800C6B93AE50A025F247547781DEBE18391110667C5E242F51D8AC188FFB'
    'SQLitePCLRaw.core.dll' = '3D2ED8E186F124F988EBDB45D0354185B424357BE2433BBA0033AB9EC31BD25B'
    'SQLitePCLRaw.provider.e_sqlite3.dll' = '232990C8372AFF30574EEF9CC280B486EE6F39F8A66F83EA495DD0DBAE98740C'
    'e_sqlite3.dll' = 'B7385D722C83FB52142A00477A726723745916D22A555711EE89834C1111FB2E'
}
$pins = [ordered]@{
    (Join-Path $gate 'NativeLoopbackGateway.csproj') = '16671BDEE443CE6FB59E49EBA87781C929C4BCE1470A986BAE692F62B590E6AA'
    (Join-Path $gate 'Chunkstore.cs') = 'DE4691F630D1E5B344E7C778AE075C6E6370D2BF061757F1BBD3259BC455823F'
    (Join-Path $gate 'ChunkstoreGrpc.cs') = '0F0064725A45E95EC50AFD386A405342B9626A492EEFF8CA8B6295EF8E4D98A6'
    (Join-Path $gate 'WireObserver.cs') = '5031D6BEC25DCB5F6263CA85BB6961592F0DC18DCF7C58FE5FDB0B404D541B52'
    (Join-Path $gate 'Program.cs') = 'D7CD431A902787F98D9A216B05056B0FA9404F8EAEE58B17C7693DC819188F58'
    (Join-Path $stageSource 'owned-read-backend.go') = 'D96274CB87986EE8332872B00EA2F2F26FF358B0C982657DAC8CA3FF16DE07CE'
    (Join-Path $stageSource 'Invoke-NativePrivateUploadFixture.ps1') = 'D9076F4303D2AF487E153A4C8A46AACAC9B747580AF613CDB6D5CDB3CB087C4E'
    (Join-Path $publisherSource 'PublicationFixture.csproj') = 'AB0AA9322BB648A1A8C5FC5865580EDE0CAE75F20300C954BE3F194DB758269F'
    (Join-Path $publisherSource 'PublicationObserver.cs') = 'D111BFB99DFCAAB35FA2C7DD2E6D30D046BE7D037D8D0A784580FD981CD8D083'
    (Join-Path $publisherSource 'Program.cs') = '4617DCC8393F63AF675D1F49B2E049DB4391BAAFDA6179C05877336F79B91370'
}
foreach ($item in $pins.GetEnumerator()) { Test-Pin $item.Key $item.Value }
foreach ($item in $publisherReferencePins.GetEnumerator()) { Test-Pin (Join-Path $publisherDependencies $item.Key) $item.Value }
Test-Pin $Go '83B7BA66215E696414FA49462D0DB2DA4F4CF15C7BEBD42F0B189FA04866999D'
$moduleCache = (Resolve-Path -LiteralPath (Join-Path $runtime 'go-module-cache')).ProviderPath
if (!$PSCmdlet.ShouldProcess($target, 'Prepare exact owned copies of the Task003 fixture')) { return }

$null = New-Item -ItemType Directory -Path $gateway,$pub
foreach ($name in @('NativeLoopbackGateway.csproj','Chunkstore.cs','ChunkstoreGrpc.cs','WireObserver.cs')) {
    $source = Join-Path $gate $name
    Copy-Item -LiteralPath $source -Destination $gateway
    Test-Pin (Join-Path $gateway $name) $pins[$source]
}
Copy-Item -LiteralPath (Join-Path $publisherSource 'PublicationObserver.cs') -Destination $pub
Test-Pin (Join-Path $pub 'PublicationObserver.cs') $pins[(Join-Path $publisherSource 'PublicationObserver.cs')]
$library = Join-Path $pub 'lib'
$null = New-Item -ItemType Directory -Path $library
foreach ($item in $publisherReferencePins.GetEnumerator()) {
    Copy-Item -LiteralPath (Join-Path $publisherDependencies $item.Key) -Destination $library
    Test-Pin (Join-Path $library $item.Key) $item.Value
}
$previousReference = 'F:/GitHub/McpServer/.worktrees/task003-windows-20261126T120951Z/tests/QBrainAi.Support.Mcp.Tests/bin/Debug/net10.0'
$projectBindings = foreach ($item in $publisherReferencePins.GetEnumerator()) {
    $source = if ($item.Key -ceq 'e_sqlite3.dll') { "$previousReference/runtimes/win-x64/native/$($item.Key)" } else { "$previousReference/$($item.Key)" }
    @{before=$source;after="lib/$($item.Key)"}
}
Write-BoundSource (Join-Path $publisherSource 'PublicationFixture.csproj') (Join-Path $pub 'PublicationFixture.csproj') $projectBindings

# Both TLS layers admit exactly one preconfigured synthetic project. Client input
# never chooses a project for a running publisher or broadens its upload namespace.
Write-BoundSource (Join-Path $gate 'Program.cs') (Join-Path $gateway 'Program.cs') @(
    @{before='if (args is not [var root])'; after='if (args is not [var root, var scope] || scope is not ("atlas" or "other"))'},
    @{before='new FixtureState(http, backendKey, reference)'; after='new FixtureState(http, backendKey, reference, scope)'},
    @{before='FixtureState(HttpClient http, string key, string reference)'; after='FixtureState(HttpClient http, string key, string reference, string scope)'},
    @{before='static bool MatchesRepository('; after='bool MatchesRepository('},
    @{before='id.Org == "atlas"'; after='id.Org == scope'},
    @{before='$"atlas/{name}"'; after='$"{scope}/{name}"'},
    @{before='$"rt-atlas-{name}"'; after='$"rt-{scope}-{name}"'}
)
Write-BoundSource (Join-Path $stageSource 'owned-read-backend.go') (Join-Path $up 'owned-read-backend.go') @(
    @{before='root string'; after="root string`n`tscope string"},
    @{before='case "atlas/public":'; after='case r.scope + "/public":'},
    @{before='physical = "atlas-public"'; after='physical = r.scope + "-public"'},
    @{before='case "atlas/upload":'; after='case r.scope + "/upload":'},
    @{before='physical = "atlas-upload"'; after='physical = r.scope + "-upload"'},
    @{before='func privateUpload(input any)'; after='func privateUpload(input any, scope string)'},
    @{before='path != "atlas/upload"'; after='path != scope + "/upload"'},
    @{before='id.Org != "atlas"'; after='id.Org != scope'},
    @{before='func serve(root, expected, publicHost string'; after='func serve(root, expected, publicHost, scope string'},
    @{before='repositoryCache{root: root, data:'; after='repositoryCache{root: root, scope: scope, data:'},
    @{before='privateUpload(req)'; after='privateUpload(req, scope)'},
    @{before='"atlas/upload/")'; after='scope + "/upload/")'},
    @{before='if len(os.Args) != 3 {'; after='if len(os.Args) != 4 || (os.Args[3] != "atlas" && os.Args[3] != "other") {'},
    @{before='public.Host, keyReader)'; after='public.Host, os.Args[3], keyReader)'}
)
Write-BoundSource (Join-Path $stageSource 'Invoke-NativePrivateUploadFixture.ps1') (Join-Path $up 'Invoke-Upload.ps1') @(
    @{before='[string]$Receipt)'; after='[string]$Receipt,[ValidateSet(''atlas'',''other'')][string]$ProjectNamespace)'},
    @{before='''atlas-public'''; after='"$ProjectNamespace-public"'},
    @{before='''atlas-upload'''; after='"$ProjectNamespace-upload"'},
    @{before='@($gatewayDll,$run)'; after='@($gatewayDll,$run,$ProjectNamespace)'},
    @{before='(Join-Path $run ''backend-data''),$hint.origin)'; after='(Join-Path $run ''backend-data''),$hint.origin,$ProjectNamespace)'},
    @{before='/atlas/upload"'; after='/$ProjectNamespace/upload"'}
)
Write-BoundSource (Join-Path $publisherSource 'Program.cs') (Join-Path $pub 'Program.cs') @(
    @{before='record Seed(Guid NodeId, Guid ProjectId, long HubEpoch);'; after='record Seed(Guid NodeId, Guid ProjectId, long HubEpoch, string TargetBranch);'},
    @{before='    public void Initialize()'; after="    private Task<string> ActiveBranchAsync() => SingleAsync(`"SELECT ACTIVE_BRANCH() AS branch`");`n`n    public void Initialize()"},
    @{before='publisher.Initialize();'; after="publisher.Initialize();`nawait publisher.AssertTargetBranchAsync();"},
    @{before='    public async Task<IResult> AcceptAsync'; after=@'
    /// <summary>Confirms the exclusively owned repository is on its immutable permitted branch.</summary>
    public async Task AssertTargetBranchAsync()
    {
        if (seed.TargetBranch is not ("main" or "feature") || await ActiveBranchAsync() != seed.TargetBranch)
            throw new InvalidOperationException("The owned publication branch does not match its frozen target.");
    }

    public async Task<IResult> AcceptAsync
'@},
    @{before='input.Branch != "main"'; after='input.Branch != seed.TargetBranch'},
    @{before='            using var connection = Open();'; after="            await AssertTargetBranchAsync();`n            using var connection = Open();"}
)

# Compiled helper work stays in this owned subtree. The command is invoked from
# the scoped native Nuke test and uses only the existing pinned dependency cache.
& $Dotnet build (Join-Path $gateway 'NativeLoopbackGateway.csproj') --configuration Release --nologo -p:UseArtifactsOutput=false
if ($LASTEXITCODE -ne 0) { throw 'The owned B11 gateway fixture failed to compile.' }
& $Dotnet build (Join-Path $pub 'PublicationFixture.csproj') --configuration Release --nologo -p:UseArtifactsOutput=false
if ($LASTEXITCODE -ne 0) { throw 'The owned B11 publication fixture failed to compile.' }
$goRoot = Join-Path $runtime 'dolt/go'
$tempRoot = Join-Path $target 'go-temp'
$null = New-Item -ItemType Directory -Path $tempRoot
$nativeEnvironment = @{
    PATH = 'C:/msys64/mingw64/bin;' + $env:PATH
    GOPROXY = 'off'
    GOTOOLCHAIN = 'local'
    GOOS = 'windows'
    GOARCH = 'amd64'
    CGO_ENABLED = '1'
    CC = 'C:/msys64/mingw64/bin/x86_64-w64-mingw32-gcc.exe'
    CXX = 'C:/msys64/mingw64/bin/x86_64-w64-mingw32-g++.exe'
    GOCACHE = Join-Path $target 'go-cache'
    GOMODCACHE = $moduleCache
    GOTMPDIR = $tempRoot
}
$previousEnvironment = @{}
Push-Location -LiteralPath $goRoot
try {
    foreach ($item in $nativeEnvironment.GetEnumerator()) {
        $previousEnvironment[$item.Key] = [Environment]::GetEnvironmentVariable($item.Key)
        [Environment]::SetEnvironmentVariable($item.Key, $item.Value)
    }
    & $Go build -mod=readonly -p=3 '-tags=icu_static,timetzdata' -trimpath -o (Join-Path $up 'owned-read-backend.exe') (Join-Path $up 'owned-read-backend.go')
    if ($LASTEXITCODE -ne 0) { throw 'The owned B11 native backend fixture failed to compile.' }
} finally {
    foreach ($item in $previousEnvironment.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($item.Key, $item.Value)
    }
    Pop-Location
}
