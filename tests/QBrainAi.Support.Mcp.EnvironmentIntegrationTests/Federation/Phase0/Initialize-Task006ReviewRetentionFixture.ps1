#Requires -Version 7.0
<#
.SYNOPSIS
Builds the disposable typed Task006 review gateway from pinned Task003 fixture sources.
.DESCRIPTION
Leaves the donor byte-identical. The owned gateway admits one frozen review repository
and separates fixture-reader and fixture-writer credentials. The backend opens one
exact caller-owned Dolt noms directory. No production endpoint or role is configured.
.NOTES
2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Donor,
    [Parameter(Mandatory)][string]$OutputRoot,
    [Parameter(Mandatory)][string]$Dotnet,
    [Parameter(Mandatory)][string]$Go,
    [Parameter(Mandatory)][string]$GoCache
)

$ErrorActionPreference = 'Stop'
$repoName = 'review-35ce4ee2-297b-47e1-9df4-84555d8bc118'
$stage = Join-Path $Donor 'amended-native-private-upload'
$donorGateway = Join-Path $stage 'gateway'
$gateway = Join-Path $OutputRoot 'gateway'
$backend = Join-Path $OutputRoot 'owned-review-backend.go'
$pins = [ordered]@{
    (Join-Path $donorGateway 'NativeLoopbackGateway.csproj') = '16671BDEE443CE6FB59E49EBA87781C929C4BCE1470A986BAE692F62B590E6AA'
    (Join-Path $donorGateway 'Chunkstore.cs') = 'DE4691F630D1E5B344E7C778AE075C6E6370D2BF061757F1BBD3259BC455823F'
    (Join-Path $donorGateway 'ChunkstoreGrpc.cs') = '0F0064725A45E95EC50AFD386A405342B9626A492EEFF8CA8B6295EF8E4D98A6'
    (Join-Path $donorGateway 'WireObserver.cs') = '5031D6BEC25DCB5F6263CA85BB6961592F0DC18DCF7C58FE5FDB0B404D541B52'
    (Join-Path $donorGateway 'Program.cs') = 'D7CD431A902787F98D9A216B05056B0FA9404F8EAEE58B17C7693DC819188F58'
    (Join-Path $stage 'owned-read-backend.go') = 'D96274CB87986EE8332872B00EA2F2F26FF358B0C982657DAC8CA3FF16DE07CE'
    $Go = '83B7BA66215E696414FA49462D0DB2DA4F4CF15C7BEBD42F0B189FA04866999D'
}
foreach ($item in $pins.GetEnumerator()) {
    if ((Get-FileHash -LiteralPath $item.Key).Hash -cne $item.Value) {
        throw "The exact donor fixture source or tool changed: $($item.Key)"
    }
}
if (Test-Path -LiteralPath $OutputRoot) { throw 'The compiled fixture root must be new.' }
$goRoot = Join-Path $Donor 'dolt/go'
$moduleCache = (Resolve-Path -LiteralPath (Join-Path $Donor 'go-module-cache')).ProviderPath
$upstream = (& git -C $goRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $upstream -ne '9e4102e303610fc4681de16a9f7bbbc870d884a3') {
    throw 'Unexpected Dolt source pin.'
}
if (!$PSCmdlet.ShouldProcess($OutputRoot, 'Compile the dedicated disposable review gateway')) { return }

function Set-FixtureSource {
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Template,[string]$Path,[hashtable[]]$Edits)
    $text = [IO.File]::ReadAllText($Template).Replace([string][char]13, '')
    foreach ($edit in $Edits) {
        $before = $edit.Before.Replace([string][char]13, '')
        $after = $edit.After.Replace([string][char]13, '')
        $index = $text.IndexOf($before, [StringComparison]::Ordinal)
        if ($index -lt 0 -or $text.IndexOf($before, $index + $before.Length, [StringComparison]::Ordinal) -ge 0) {
            throw "A pinned review-fixture binding was missing or ambiguous: $before"
        }
        $text = $text.Remove($index, $before.Length).Insert($index, $after)
    }
    if ($PSCmdlet.ShouldProcess($Path, 'Write the isolated bound fixture source')) {
        [IO.File]::WriteAllText($Path, $text, [Text.UTF8Encoding]::new($false, $true))
    }
}

$null = New-Item -ItemType Directory -Path $gateway
foreach ($name in @('NativeLoopbackGateway.csproj','Chunkstore.cs','ChunkstoreGrpc.cs','WireObserver.cs')) {
    $source = Join-Path $donorGateway $name
    Copy-Item -LiteralPath $source -Destination $gateway
    if ((Get-FileHash -LiteralPath (Join-Path $gateway $name)).Hash -cne $pins[$source]) {
        throw 'Copied gateway source differs from its pin.'
    }
}

$oldAdmission = @'
        if (MatchesRepository(id, path, token, "public"))
        {
            if (write) throw identity == Identity.Publisher
                ? Deny(StatusCode.FailedPrecondition, "publication_required")
                : Deny(StatusCode.PermissionDenied, "unauthorized_project");
            return Repository.Public;
        }
        if (MatchesRepository(id, path, token, "upload") && identity == Identity.Publisher)
            return Repository.Upload;
'@
$newAdmission = @'
        if (MatchesRepository(id, path, token, "__REPO__") && (!write || identity == Identity.Publisher))
        {
            var counters = identity == Identity.Publisher ? writer : reader;
            Interlocked.Increment(ref counters.RepositoryAdmissions);
            return Repository.Upload;
        }
'@.Replace('__REPO__', $repoName)
$oldControl = @'
var rpc = await Console.In.ReadLineAsync(limit.Token);
var objects = await Console.In.ReadLineAsync(limit.Token);
if (rpc is null || objects is null) return 2;
using var channel = GrpcChannel.ForAddress(Loopback(rpc),
    new GrpcChannelOptions { HttpHandler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false } });
state.ConfigureBackend(new ChunkStoreService.ChunkStoreServiceClient(channel), Loopback(objects));
Console.WriteLine("ready");
await Console.In.ReadLineAsync(limit.Token);
'@
$newControl = @'
GrpcChannel? channel = null;
try
{
    while (await Console.In.ReadLineAsync(limit.Token) is { } control && control != "stop")
    {
        switch (control)
        {
            case "attach" when channel is null:
                var rpc = await Console.In.ReadLineAsync(limit.Token);
                var objects = await Console.In.ReadLineAsync(limit.Token);
                if (rpc is null || objects is null) return 2;
                channel = GrpcChannel.ForAddress(Loopback(rpc),
                    new GrpcChannelOptions { HttpHandler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false } });
                state.ConfigureBackend(new ChunkStoreService.ChunkStoreServiceClient(channel), Loopback(objects));
                Console.WriteLine("ready");
                break;
            case "snapshot" when channel is not null:
                Console.WriteLine(JsonSerializer.Serialize(state.Observation()));
                break;
            case "detach" when channel is not null:
                state.Detach();
                channel.Dispose();
                channel = null;
                Console.WriteLine("detached");
                break;
            default:
                return 2;
        }
    }
}
finally
{
    channel?.Dispose();
}
'@
Set-FixtureSource -Template (Join-Path $donorGateway 'Program.cs') -Path (Join-Path $gateway 'Program.cs') -Edits @(
    @{Before='    private int objectReads;'; After=@'
    private int objectReads;
    private sealed class AdmissionCounter { public int RepositoryAdmissions; }
    private readonly AdmissionCounter reader = new();
    private readonly AdmissionCounter writer = new();
'@},
    @{Before='advertised = locations.Count };'; After='advertised = locations.Count, readerAdmissions = reader.RepositoryAdmissions, writerAdmissions = writer.RepositoryAdmissions };'},
    @{Before=$oldAdmission; After=$newAdmission},
    @{Before=$oldControl; After=$newControl},
    @{Before='new CancellationTokenSource(TimeSpan.FromMinutes(4))'; After='new CancellationTokenSource(TimeSpan.FromMinutes(8))'},
    @{Before='    public object Observation()'; After=@'
    /// <summary>Closes the completed phase before a fresh observer opens the owned store.</summary>
    public void Detach()
    {
        Interlocked.Exchange(ref backend, null);
        locations.Clear();
    }

    public object Observation()
'@},
    @{Before='(location.Repo == Repository.Upload && identity != Identity.Publisher)'; After='(writes && identity != Identity.Publisher)'}
)

$oldRouting = @'
	var physical string
	switch path {
	case "atlas/public":
		physical = "atlas-public"
	case "atlas/upload":
		physical = "atlas-upload"
	default:
		return nil, status.Error(codes.NotFound, "fixture_repository_unavailable")
	}
'@
$newRouting = @'
	if path != "atlas/__REPO__" {
		return nil, status.Error(codes.NotFound, "fixture_repository_unavailable")
	}
'@.Replace('__REPO__', $repoName)
$oldBackendControl = @'
	stop := make(chan struct{})
	go func() {
		_, _ = control.ReadString('\n')
		close(stop)
	}()
	select {
	case <-stop:
	case <-time.After(4 * time.Minute):
	}
	responses.mu.Lock()
	defer responses.mu.Unlock()
	return json.NewEncoder(os.Stdout).Encode(map[string]any{
		"rpcCalls": rpcCalls.Load(), "objectCalls": objectCalls.Load(), "streamFrames": streamFrames.Load(), "streamResponseHashes": responses.hashes, "objectWrites": objectWrites.Load(),
	})
'@
$newBackendControl = @'
	commands := make(chan string, 1)
	go func() {
		defer close(commands)
		for {
			command, err := control.ReadString('\n')
			if err != nil { return }
			commands <- strings.TrimSpace(command)
			if strings.TrimSpace(command) != "snapshot" { return }
		}
	}()
	deadline := time.NewTimer(8 * time.Minute)
	defer deadline.Stop()
	snapshot := func() error {
		responses.mu.Lock()
		defer responses.mu.Unlock()
		return json.NewEncoder(os.Stdout).Encode(map[string]any{
			"rpcCalls": rpcCalls.Load(), "unaryCalls": unaryCalls.Load(),
			"streamFrames": streamFrames.Load(), "objectCalls": objectCalls.Load(), "objectWrites": objectWrites.Load(),
		})
	}
	for {
		select {
		case <-deadline.C:
			return nil
		case command, open := <-commands:
			if !open { return nil }
			if command == "stop" { return snapshot() }
			if command != "snapshot" { return errors.New("invalid fixture control") }
			if err := snapshot(); err != nil { return err }
		}
	}
'@
Set-FixtureSource -Template (Join-Path $stage 'owned-read-backend.go') -Path $backend -Edits @(
    @{Before='"path/filepath"'; After=('"errors"' + [char]10 + [char]9 + '"path/filepath"')},
    @{Before='filesys.LocalFilesysWithWorkingDir(root)'; After='filesys.LocalFilesysWithWorkingDir(filepath.Dir(root))'},
    @{Before=$oldRouting; After=$newRouting},
    @{Before='dir := filepath.Join(r.root, physical)'; After='dir := r.root'},
    @{Before='path != "atlas/upload"'; After="path != ""atlas/$repoName"""},
    @{Before='id.RepoName != "upload"'; After="id.RepoName != ""$repoName"""},
    @{Before='"atlas/upload/")'; After="""atlas/$repoName/"")"},
    @{Before='var rpcCalls, streamFrames, objectCalls, objectWrites'; After='var rpcCalls, unaryCalls, streamFrames, objectCalls, objectWrites'},
    @{Before='return next(ctx, req)'; After=('unaryCalls.Add(1)' + [char]10 + [char]9 + [char]9 + [char]9 + 'return next(ctx, req)')},
    @{Before=$oldBackendControl; After=$newBackendControl}
)

# Compiled help stays in the TestGroups child fixture root. Network dependency
# fallback is disabled for the pinned Go build.
& $Dotnet build (Join-Path $gateway 'NativeLoopbackGateway.csproj') --configuration Release --nologo -p:UseArtifactsOutput=false
if ($LASTEXITCODE -ne 0) { throw 'The owned review gateway failed to compile.' }
$temp = Join-Path $OutputRoot 'go-temp'
$null = New-Item -ItemType Directory -Path $temp
$settings = @{
    PATH = 'C:/msys64/mingw64/bin;' + $env:PATH
    GOPROXY = 'off'
    GOTOOLCHAIN = 'local'
    GOOS = 'windows'
    GOARCH = 'amd64'
    CGO_ENABLED = '1'
    CC = 'C:/msys64/mingw64/bin/x86_64-w64-mingw32-gcc.exe'
    CXX = 'C:/msys64/mingw64/bin/x86_64-w64-mingw32-g++.exe'
    GOCACHE = (Resolve-Path -LiteralPath $GoCache).ProviderPath
    GOMODCACHE = $moduleCache
    GOTMPDIR = $temp
}
$previous = @{}
Push-Location -LiteralPath $goRoot
try {
    foreach ($item in $settings.GetEnumerator()) {
        $previous[$item.Key] = [Environment]::GetEnvironmentVariable($item.Key)
        [Environment]::SetEnvironmentVariable($item.Key, $item.Value)
    }
    & $Go build -mod=readonly -p=3 '-tags=icu_static,timetzdata' -trimpath -o (Join-Path $OutputRoot 'owned-review-backend.exe') $backend
    if ($LASTEXITCODE -ne 0) { throw 'The owned review backend failed to compile.' }
} finally {
    foreach ($item in $previous.GetEnumerator()) { [Environment]::SetEnvironmentVariable($item.Key, $item.Value) }
    Pop-Location
}