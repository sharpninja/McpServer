using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.DatabaseMaintenance;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

/// <summary>Verifies initial clone with the pinned Dolt client and the accepted native TLS fixture.</summary>
/// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject, FR-MCP-185 ac-UnknownCertificatePinRejected,
/// TR-MCP-FEDERATION-003/012, TEST-MCP-224/233. The fixture has retained immutable seed data and two isolated repositories.</remarks>
[Trait("Category", "FederationPinnedNative")]
public sealed class FederationPinnedCloneBindingTests
{
    private const string LinuxClientSha = "17A1414D6887B6691E0D16CF344119FCEE47E050C961073BD1572101D0A75834";
    private const string LinuxGatewaySha = "3829FBA809770D79F16DA383FE98B867B0113798462BCB137FBA2FCD0C30839F";
    private const string LinuxBackendSha = "2E66DDE855090D69A4D5FCBA2CAAD5BA7ADBD052A7276B09C6CA9182656B273D";
    private const string WindowsClientSha = "A14186182672279AAA5DF8E88ADFCCB56922A74B7BF1FFD40CB411D306E59820";
    private const string WindowsGatewaySha = "BE1A1AB494A75B9333242D243B887BC24447AD50B0F649DD5ABB6B2D9B3644E7";
    private const string WindowsBackendSha = "95695E8274E47A5494997AF7EB7707C825570F47C2A2ED4FB2B3C178DF0906CE";
    private const string SeedSha = "7D499B9D245ED71DA51583027F91EF167EE80C89ED6AF10E02558889B78BAAE8";

    /// <summary>Clones the committed seed and refuses an unapproved pin before creating a repository.</summary>
    /// <remarks>2026-12-11: TEST-MCP-224/233, TR-MCP-NUKE-019 AC-7: The pinned CLI case uses an integration fixture.
    /// 2026-12-15: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence and TEST-MCP-226: opens the independent
    /// incoming SQL stage with the same fixture, and proves that closing it leaves the enrolled clone intact.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task ApprovedNativeClientClonesThroughTheCurrentUserBroker()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        var runtime = RequiredPath("QBRAIN_FEDERATION_PHASE5_NATIVE_FIXTURE");
        var dolt = RequiredPath("QBRAIN_FEDERATION_PHASE5_PATCHED_DOLT");
        var helper = RequiredPath("QBRAIN_FEDERATION_PHASE5_HELPER");
        var pwsh = RequiredPath("QBRAIN_FEDERATION_PHASE5_PWSH");
        var windows = OperatingSystem.IsWindows();
        var gateway = Path.Combine(runtime, windows ? "gateway/bin/Release/net10.0/NativeLoopbackGateway.dll" :
            "src/gateway/bin/Release/net10.0/NativeLoopbackGateway.dll");
        var backend = Path.Combine(runtime, windows ? "owned-read-backend.exe" : "owned-read-backend");
        var seed = Path.Combine(runtime, windows ? "20261126T081751-40e9aa56/backend-data/atlas-public" : "seed");
        var clientSha = windows ? WindowsClientSha : LinuxClientSha;
        AssertHash(dolt, clientSha);
        AssertHash(gateway, windows ? WindowsGatewaySha : LinuxGatewaySha);
        AssertHash(backend, windows ? WindowsBackendSha : LinuxBackendSha);
        AssertHash(Path.Combine(seed, "manifest"), SeedSha);

        var root = Directory.CreateTempSubdirectory("qbrain-fed-native-test-");
        try
        {
            var nativeData = root.CreateSubdirectory("native");
            foreach (var repository in new[] { "atlas-public", "atlas-upload" })
            {
                var destination = nativeData.CreateSubdirectory(repository).FullName;
                foreach (var file in Directory.EnumerateFiles(seed, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(destination, Path.GetRelativePath(seed, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target);
                }

                AssertHash(Path.Combine(destination, "manifest"), SeedSha);
            }

            var reference = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var backendCredential = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await using var listener = new FixtureProcess("dotnet", root.FullName, gateway, root.FullName);
            await listener.Input.WriteLineAsync(backendCredential);
            await listener.Input.WriteLineAsync(reference);
            await listener.Input.FlushAsync(ct);
            using var descriptor = JsonDocument.Parse(await listener.ReadLineAsync(ct));
            var origin = new Uri(descriptor.RootElement.GetProperty("origin").GetString()!);
            Assert.True(origin.IsLoopback && origin.Scheme == Uri.UriSchemeHttps);
            var ca = descriptor.RootElement.GetProperty("caPath").GetString()!;
            Assert.Equal(Path.Combine(root.FullName, "gateway-ca.pem"), ca);
            var pin = descriptor.RootElement.GetProperty("pin").GetString()!;

            await using var source = new FixtureProcess(backend, root.FullName, nativeData.FullName, origin.GetLeftPart(UriPartial.Authority));
            await source.Input.WriteLineAsync(backendCredential);
            await source.Input.FlushAsync(ct);
            using var privateAddresses = JsonDocument.Parse(await source.ReadLineAsync(ct));
            await listener.Input.WriteLineAsync(ReadPrivateOrigin(privateAddresses, "grpc"));
            await listener.Input.WriteLineAsync(ReadPrivateOrigin(privateAddresses, "object"));
            await listener.Input.FlushAsync(ct);
            Assert.Equal("ready", await listener.ReadLineAsync(ct));

            var policy = Path.Combine(root.FullName, "transport.json");
            await WritePolicyAsync(policy, origin, ca, pin, helper, pwsh, ct);
            var remote = new FederationNativeCloneRemote(new Uri(origin, "/atlas/public"), dolt, clientSha, policy);
            await using var services = new ServiceCollection().BuildServiceProvider();
            var gate = new FederationBranchEditLeaseStore(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
                Path.Combine(root.FullName, "gates"));
            var clone = new FederationInitialCloneService(gate);
            var targetPath = root.CreateSubdirectory("clone").FullName;
            var nodeDirectory = root.CreateSubdirectory("node");
            await WriteNodeConfigurationAsync(nodeDirectory.FullName, targetPath, remote, ct);
            await using (var local = new FixtureProcess("dotnet", nodeDirectory.FullName,
                typeof(FederationCloneCommand).Assembly.Location, "database", "clone",
                "--project-id", Atlas.ToString("D"), "--workspace", targetPath))
            {
                await local.Input.WriteLineAsync(reference);
                local.Input.Close();
                var status = await local.WaitAsync(ct);
                if (status != 0)
                    Assert.Fail($"Clone command exited {status} ({await local.DiagnosticAsync() ?? "unclassified"}).");
                Assert.Empty(await local.ReadOutputAsync(ct));
            }

            await using var sql = new FixtureProcess(dolt, targetPath, "sql", "-r", "csv", "-q", "SELECT * FROM fixture ORDER BY id");
            sql.Input.Close();
            var rows = await sql.ReadOutputAsync(ct);
            Assert.Equal(0, await sql.WaitAsync(ct));
            Assert.Equal(new[] { "id,val", "1,base", "2,branch", "3,main" },
                rows.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            Assert.True(Directory.Exists(Path.Combine(targetPath, ".dolt")));

            var stagingDirectory = root.CreateSubdirectory("incoming");
            var stagedClone = await FederationInitialCloneService.CloneIncomingAsync("main", stagingDirectory, remote,
                _ => ValueTask.FromResult<string?>(reference), ct);
            Assert.Equal(stagingDirectory.FullName, stagedClone.Parent?.FullName);
            await using (var stage = await FederationIncomingStage.OpenAsync(remote, stagedClone, "main", ct))
            {
                var selector = new MySqlConnectionStringBuilder(stage.ConnectionString);
                selector.Database += "/main";
                await using var candidate = new MySqlConnection(selector.ConnectionString);
                await candidate.OpenAsync(ct);
                Assert.Equal("main", await FederationDetachedRefTransfer.ScalarAsync(candidate, "SELECT ACTIVE_BRANCH()", ct));
                Assert.Equal("main", await FederationDetachedRefTransfer.ScalarAsync(candidate, "SELECT val FROM fixture WHERE id=3", ct));
            }

            Assert.True(Directory.Exists(Path.Combine(targetPath, ".dolt")));
            var refusedPath = root.CreateSubdirectory("refused").FullName;
            var rejectedPin = Convert.ToBase64String(SHA256.HashData("Rejected pin"u8));
            await WritePolicyAsync(policy, origin, ca, rejectedPin, helper, pwsh, ct);
            var rejected = await Assert.ThrowsAsync<FederationHistoryException>(
                () => clone.CloneAsync(CreateRoute(refusedPath), remote, _ => ValueTask.FromResult<string?>(reference), ct));
            Assert.Equal("tls_peer_untrusted", rejected.Code);
            Assert.False(Directory.Exists(Path.Combine(refusedPath, ".dolt")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Pushes pinned candidates through the guarded product gateway and verifies acceptance and receipt replay.</summary>
    /// <remarks>
    /// 2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote and FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy.
    /// 2026-12-11: FR-MCP-181 ac-LostPushAckDoesNotDuplicateCommit, TR-MCP-FEDERATION-008, TEST-MCP-229.
    /// Bind the existing lost-acknowledgment scenario to a fresh native upload through the same API.
    /// </remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task PinnedNativePushReachesOnlyAuthorizedCandidateBeforeGuardedAcceptance()
    {
        await FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true);
        await FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("LostAcknowledgment", nativeUpload: true);
    }

    /// <summary>Delivers a local commit through the ordinary node worker and the pinned native transport.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-175 ac-VersionCommitTriggersSync, FR-MCP-178 ac-HubDraftDoesNotBlockRemote, TEST-MCP-226/229.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OrdinaryNodePublishesACommittedCandidateAndRetainsItsReceipt() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true, ordinaryUpload: true);

    /// <summary>Recovers a genuinely lost native publication reply through the plugin's typed commands.</summary>
    /// <remarks>2026-12-17: FR-MCP-181 ac-PluginRecoveryControls and ac-LostPushAckDoesNotDuplicateCommit,
    /// TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OrdinaryNodeRecoversLostReplyThroughPluginCommands() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true,
            ordinaryUpload: true, loseOrdinaryReply: true);

    /// <summary>Publishes only a compatible mixed-schema merge with verified stored effects.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-CompatibleSchemaDifferenceDoesNotBlockSync, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    [Theory]
    [InlineData("SenderReconciledSchema")]
    [InlineData("SenderReconciledSchemaChangedStoredValue")]
    [Trait("Category", "Integration")]
    public Task PinnedMixedSchemaUploadVerifiesExactEffectsBeforePublication(string scenario) =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(scenario, nativeUpload: true);

    /// <summary>Checks the detached fetch and durable warning for an owner with an outstanding draft.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-DirtyBranchDefersApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task DirtyReceiverFetchesExactTargetAndWarnsWithoutApplying() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("DirtyReceiver", nativeUpload: true, ordinaryReceive: true);

    /// <summary>Checks the pinned required schema diagnostic and preserved old branch on incompatible data.</summary>
    /// <remarks>2026-12-15: FR-MCP-181 ac-IncompatibleSchemaDoesNotApply, TR-MCP-FEDERATION-008 and TEST-MCP-229.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OlderReceiverReportsRequiredSchemaWithoutApplying() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("RequireReceiverSchema", nativeUpload: true,
            ordinaryReceive: true);

    /// <summary>Transfers the four reserved review refs over pinned authenticated native transport.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.
    /// Uses an isolated fixture upload slot to check the wire transfer and independent readback of exact refs.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task ProtectedNativeTransportRetainsEveryPrivateReviewRef() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("ReviewPins", nativeUpload: true);

    /// <summary>Exercises the ordinary node conflict path with a pinned hub and a same-cell native divergence.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    [Fact]
    [Trait("Category", "Integration")]
    public Task OrdinaryNodeReportsConflictAfterBothPrivateArchivesAreDurable() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("ReviewWorker", nativeUpload: true);

    /// <summary>Returns the exact retained native client and backend whose hashes were reviewed in the transport gate.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, TR-MCP-FEDERATION-005/012 and TEST-MCP-226/233.</remarks>
    internal static (string Dolt, string Backend, string ClientSha, string Helper, string Pwsh) GetPinnedUploadInputs()
    {
        var runtime = RequiredPath("QBRAIN_FEDERATION_PHASE5_NATIVE_FIXTURE");
        var dolt = RequiredPath("QBRAIN_FEDERATION_PHASE5_PATCHED_DOLT");
        var backend = Path.Combine(runtime, OperatingSystem.IsWindows() ? "owned-read-backend.exe" : "owned-read-backend");
        var clientSha = OperatingSystem.IsWindows() ? WindowsClientSha : LinuxClientSha;
        AssertHash(dolt, clientSha);
        AssertHash(backend, OperatingSystem.IsWindows() ? WindowsBackendSha : LinuxBackendSha);
        return (dolt, backend, clientSha, RequiredPath("QBRAIN_FEDERATION_PHASE5_HELPER"), RequiredPath("QBRAIN_FEDERATION_PHASE5_PWSH"));
    }

    /// <summary>Configures the ordinary clone command against the owned hub transport and local project.</summary>
    private static Task WriteNodeConfigurationAsync(string directory, string target, FederationNativeCloneRemote remote,
        CancellationToken cancellationToken)
    {
        var configuration = new
        {
            ConnectionStrings = new { CloneFixture = "Server=127.0.0.1;Database=clone_fixture;User ID=fixture" },
            Mcp = new
            {
                Federation = new
                {
                    Enabled = true,
                    Projects = new[]
                    {
                        new { ProjectId = Atlas, NodeId = "node-a", OwnerSubjectId = "owner-a", LocalPath = target,
                            SchemaVersion = "schema1", Branch = "main", ConnectionName = "CloneFixture" },
                    },
                    InitialClone = new Dictionary<string, FederationNativeCloneRemote> { [Atlas.ToString("D")] = remote },
                },
            },
        };
        return File.WriteAllTextAsync(Path.Combine(directory, "appsettings.json"), JsonSerializer.Serialize(configuration),
            cancellationToken);
    }

    /// <summary>Creates the fixture's exact locally provisioned project route.</summary>
    private static FederationProjectRoute CreateRoute(string path) =>
        new(Atlas, "node-a", "owner-a", path, "schema1", "main", "Server=127.0.0.1;Database=clone_fixture;User ID=fixture");

    /// <summary>Requires a checked runner path rather than discovering mutable fixture sources.</summary>
    private static string RequiredPath(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        Assert.NotNull(path);
        Assert.True(Path.IsPathFullyQualified(path));
        return path;
    }

    /// <summary>Checks the pinned source and executable bytes.</summary>
    private static void AssertHash(string file, string expected)
    {
        using var stream = File.OpenRead(file);
        Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(stream)));
    }

    /// <summary>Reads the HTTP origin reported by the owned native backend.</summary>
    /// <param name="document">Endpoint descriptor emitted by the owned fixture process.</param>
    /// <param name="name">Endpoint field in the descriptor.</param>
    /// <returns>The HTTP origin of the endpoint.</returns>
    /// <remarks>2026-12-11: TR-MCP-FEDERATION-012 and TEST-MCP-233. Remove the native backend loopback check while retaining the fixture's HTTP origin validation.</remarks>
    internal static string ReadPrivateOrigin(JsonDocument document, string name)
    {
        var uri = new Uri(document.RootElement.GetProperty(name).GetString()!);
        Assert.Equal(Uri.UriSchemeHttp, uri.Scheme);
        return uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>Writes the pinned native driver's nonsecret transport policy for one owned invocation.</summary>
    internal static Task WritePolicyAsync(string path, Uri origin, string ca, string pin, string helper,
        string pwsh, CancellationToken cancellationToken)
    {
        var policy = new
        {
            schemaVersion = 1,
            gatewayOrigin = origin.GetLeftPart(UriPartial.Authority),
            caBundlePath = ca,
            spkiSha256Pins = new[] { pin },
            helperExecutable = pwsh,
            helperArguments = new[] { "-NoProfile", "-NonInteractive", "-File", helper },
        };
        return File.WriteAllTextAsync(path, JsonSerializer.Serialize(policy), cancellationToken);
    }

    /// <summary>Owns and drains the disposable fixture process, without forwarding private diagnostics.</summary>
    internal sealed class FixtureProcess : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly Task<string?> _drainError;

        internal FixtureProcess(string executable, string workingDirectory, params string[] arguments)
        {
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("DOLT_", StringComparison.Ordinal)).ToArray())
                start.Environment.Remove(key);
            start.Environment["DOLT_ROOT_PATH"] = workingDirectory;
            start.Environment["DOLT_DISABLE_VERSION_CHECKS"] = "true";
            start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "true";
            _process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch an owned native fixture.");
            _drainError = ReadDiagnosticAsync(_process.StandardError);
        }

        /// <summary>Discards fixture diagnostics except exact application status codes.</summary>
        private static async Task<string?> ReadDiagnosticAsync(StreamReader error)
        {
            string? code = null;
            while (await error.ReadLineAsync(CancellationToken.None) is { } line)
            {
                if (line is "remote_unavailable" or "unauthorized_project" or "invalid_token" or "target_not_empty" or
                    "tls_peer_untrusted" or "credential_helper_failed" or "credential_helper_response_invalid" or
                    "credential_helper_cancelled" or "invalid_request" or "unsupported_capability")
                    code = line;
            }
            return code;
        }

        internal Task<string?> DiagnosticAsync() => _drainError;

        internal StreamWriter Input => _process.StandardInput;

        internal async Task<string> ReadLineAsync(CancellationToken cancellationToken) =>
            await _process.StandardOutput.ReadLineAsync(cancellationToken) ??
                throw new InvalidOperationException("An owned native fixture exited before producing its readiness signal.");

        internal Task<string> ReadOutputAsync(CancellationToken cancellationToken) =>
            _process.StandardOutput.ReadToEndAsync(cancellationToken);

        internal async Task<int> WaitAsync(CancellationToken cancellationToken)
        {
            await _process.WaitForExitAsync(cancellationToken);
            return _process.ExitCode;
        }

        public async ValueTask DisposeAsync()
        {
            using (_process)
            {
                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(CancellationToken.None);
                await _drainError;
            }
        }
    }
}
