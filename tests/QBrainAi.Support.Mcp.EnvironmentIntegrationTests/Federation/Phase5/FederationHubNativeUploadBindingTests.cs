using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationEnrollmentContract;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase5.FederationPublicationContract;
using FixtureProcess = QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5.FederationPinnedCloneBindingTests.FixtureProcess;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;

public sealed partial class FederationHubIdentityBindingTests
{
    /// <summary>Runs an owned native remotesapi server over one physically separate archive root.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227. Tests keep the recovery backend
    /// entirely separate from public or legacy upload paths. The backend credential travels over redirected standard input.</remarks>
    private sealed class NativeBackendFixture(FixtureProcess process, string grpc, string objects, string credential) : IAsyncDisposable
    {
        internal FixtureProcess Process { get; } = process;
        internal string Grpc { get; } = grpc;
        internal string Objects { get; } = objects;
        internal string Credential { get; } = credential;

        /// <summary>Starts the pinned backend and resolves the exact private loopback endpoints it announced.</summary>
        internal static async Task<NativeBackendFixture> StartAsync(string executable, string root, Uri publicOrigin,
            CancellationToken cancellationToken)
        {
            var credential = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var backend = new FixtureProcess(executable, root, root, publicOrigin.GetLeftPart(UriPartial.Authority));
            try
            {
                await backend.Input.WriteLineAsync(credential);
                await backend.Input.FlushAsync(cancellationToken);
                using var descriptor = JsonDocument.Parse(await backend.ReadLineAsync(cancellationToken));
                return new(backend, FederationPinnedCloneBindingTests.ReadPrivateOrigin(descriptor, "grpc"),
                    FederationPinnedCloneBindingTests.ReadPrivateOrigin(descriptor, "object"), credential);
            }
            catch
            {
                await backend.DisposeAsync();
                throw;
            }
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync() => Process.DisposeAsync();
    }

    /// <summary>Provides the approved native remotesapi backend behind the real hub gateway.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-003, FR-MCP-178 ac-HubDraftDoesNotBlockRemote,
    /// FR-MCP-185 ac-RawRemoteCannotBypassPublicationPolicy, TR-MCP-FEDERATION-005/012, TEST-MCP-226/233.</remarks>
    private sealed class NativeCandidateUpload(FixtureProcess backend, string directory, string archive, string source,
        Uri origin, string grpc, string objects, string credential, FederationNativeCloneRemote remote) : IAsyncDisposable
    {
        internal string Archive { get; } = archive;
        internal Uri Origin { get; } = origin;
        internal string Grpc { get; } = grpc;
        internal string Objects { get; } = objects;
        internal string Credential { get; } = credential;

        /// <summary>Seeds isolated native stores and a committed node snapshot from the disposable SQL fixtures.</summary>
        /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup, TEST-MCP-227. Legacy upload and automatic
        /// recovery use separate process roots so archive-relative paths stay independent.</remarks>
        internal static async Task<NativeCandidateUpload> StartAsync(DirectoryInfo directory, string published, string candidate,
            X509Certificate2 certificate, X509Certificate2 authority, CancellationToken cancellationToken)
        {
            var files = FederationPinnedCloneBindingTests.GetPinnedUploadInputs();
            var root = directory.CreateSubdirectory("native-backend");
            var publicArchive = root.CreateSubdirectory("atlas-public").FullName;
            var candidateArchive = root.CreateSubdirectory("atlas-upload").FullName;
            var nodeArchive = directory.CreateSubdirectory("node-archive").FullName;
            await ExportFixtureAsync(published, publicArchive, cancellationToken);
            await ExportFixtureAsync(published, candidateArchive, cancellationToken);
            await ExportFixtureAsync(candidate, nodeArchive, cancellationToken);

            var source = Path.Combine(directory.FullName, "node-snapshot");
            await CloneArchiveAsync(files.Dolt, directory.FullName, nodeArchive, source, cancellationToken);
            var port = ReserveLoopbackPort();
            var origin = new UriBuilder(Uri.UriSchemeHttps, "127.0.0.1", port).Uri;
            var backend = await NativeBackendFixture.StartAsync(files.Backend, root.FullName, origin, cancellationToken);
            try
            {
                var ca = Path.Combine(directory.FullName, "gateway-ca.pem");
                await File.WriteAllTextAsync(ca, authority.ExportCertificatePem(), cancellationToken);
                var policy = Path.Combine(directory.FullName, "native-transport.json");
                var pin = Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));
                await FederationPinnedCloneBindingTests.WritePolicyAsync(policy, origin, ca, pin, files.Helper, files.Pwsh, cancellationToken);
                var remote = new FederationNativeCloneRemote(new Uri(origin, "atlas/upload"), files.Dolt, files.ClientSha, policy);
                return new(backend.Process, directory.FullName, candidateArchive, source, origin, backend.Grpc,
                    backend.Objects, backend.Credential, remote);
            }
            catch
            {
                await backend.DisposeAsync();
                throw;
            }
        }

        /// <summary>Binds the real client, pinned certificate, and independently observed native refs to the shared assertions.</summary>
        internal ICandidateUploadProbe Observe(HttpClient client, string secret, string published, string foreign, string initial,
            string candidate, CancellationToken cancellationToken) =>
            new NativeCandidateProbe(this, client, secret, published, foreign, initial, candidate, cancellationToken);

        /// <summary>Transfers and seals a real divergent candidate without exposing private refs through publication.</summary>
        /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
        internal async Task VerifyReviewPinTransportAsync(HttpClient client, string secret, string fixture, string incomingCatalog,
            string baseHead, string localHead, string retention, CancellationToken cancellationToken)
        {
            var route = new FederationProjectRoute(Atlas, Node, Owner, Directory,
                FederationProjectRoute.SeedRecoverySchema, "main", fixture);
            var detached = System.IO.Directory.CreateDirectory(Path.Combine(Directory, "review-archive"));
            var ownerArchive = System.IO.Directory.CreateDirectory(Path.Combine(Directory, "owner-archive"));
            await ExportFixtureAsync(fixture, ownerArchive.FullName, cancellationToken);
            var incomingHead = await ReadHeadAsync(incomingCatalog, "main", cancellationToken);
            var review = await FederationIncomingCandidateBuilder.ArchiveConflictAsync(route, incomingCatalog, ownerArchive,
                localHead, incomingHead, detached, cancellationToken);
            Assert.Equal(baseHead, review.BaseHead);
            Assert.Equal(4, review.ReadPins().Select(pin => pin.Head).Distinct(StringComparer.Ordinal).Count());

            var command = new FederationReviewRetentionRequest(Atlas, "main", review.Id, baseHead, localHead,
                incomingHead, review.CandidateHead);
            var control = await IssueAsync(client, $"fed.project.{Atlas:D}.control", secret, cancellationToken);
            using var unauthorized = await SendReviewControlAsync(client, control, FederationReviewRetentionEndpoint.PrepareRoute,
                command with { ProjectId = Guid.NewGuid() }, cancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);
            using var prepared = await SendReviewControlAsync(client, control, FederationReviewRetentionEndpoint.PrepareRoute,
                command, cancellationToken);
            var ingress = await prepared.Content.ReadFromJsonAsync(FederationReviewRetentionJsonContext.Default.FederationReviewIngress,
                cancellationToken);
            Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
            Assert.Equal(new FederationReviewIngress("atlas/upload", RequestA), ingress);

            var denied = await IssueAsync(client, $"fed.project.{Atlas:D}.publish", secret, cancellationToken, RequestB);
            await Assert.ThrowsAsync<FederationHistoryException>(() => FederationInitialCloneService.PushArchivedReviewAsync(
                detached.FullName, review, Remote, _ => ValueTask.FromResult<string?>(denied), cancellationToken));

            var token = await IssueAsync(client, $"fed.project.{Atlas:D}.publish", secret, cancellationToken, RequestA);
            await FederationInitialCloneService.PushArchivedReviewAsync(detached.FullName, review, Remote,
                _ => ValueTask.FromResult<string?>(token), cancellationToken);
            await AssertNativeReviewRefsAsync(Archive, "review-ingress-inspection", review, cancellationToken);

            using var retained = await SendReviewControlAsync(client, control, FederationReviewRetentionEndpoint.RetainRoute,
                command, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
            var type = FederationReviewRetentionJsonContext.Default.FederationRetainedReviewReceipt;
            var receipt = Assert.IsType<FederationRetainedReviewReceipt>(await retained.Content.ReadFromJsonAsync(type, cancellationToken));
            Assert.NotEqual(Guid.Empty, receipt.ReceiptId);
            Assert.Equal(new FederationReviewReceiptBinding(Atlas, Node, "main", review.Id, baseHead, localHead,
                incomingHead, review.CandidateHead), receipt.Binding);
            using var replay = await SendReviewControlAsync(client, control, FederationReviewRetentionEndpoint.RetainRoute,
                command, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync(type, cancellationToken));
            using var changed = await SendReviewControlAsync(client, control, FederationReviewRetentionEndpoint.RetainRoute,
                command with { LocalHead = incomingHead }, cancellationToken);
            Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
            Assert.Equal("request_id_conflict", (await changed.Content.ReadFromJsonAsync(
                FederationEnrollmentJsonContext.Default.FederationEnrollmentError, cancellationToken))?.Code);

            var operation = Assert.Single(new DirectoryInfo(Path.Combine(retention, Atlas.ToString("N"))).EnumerateDirectories());
            var archive = Assert.Single(operation.EnumerateDirectories());
            await AssertNativeReviewRefsAsync(archive.FullName, "review-retained-inspection", review, cancellationToken);
        }

        /// <summary>Posts the review command over the fixture's pinned connection.</summary>
        private static async Task<HttpResponseMessage> SendReviewControlAsync(HttpClient client, string token, string path,
            FederationReviewRetentionRequest command, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(command, FederationReviewRetentionJsonContext.Default.FederationReviewRetentionRequest),
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            return await client.SendAsync(request, cancellationToken);
        }

        /// <summary>Reads exact archive refs through a fresh native client repository.</summary>
        private async Task AssertNativeReviewRefsAsync(string archivePath, string inspectionName, FederationArchivedConflict review,
            CancellationToken cancellationToken)
        {
            var observation = Path.Combine(Directory, inspectionName);
            await CloneArchiveAsync(Remote.ExecutablePath, Directory, archivePath, observation, cancellationToken);
            await using var sql = new FixtureProcess(Remote.ExecutablePath, observation, "sql", "-r", "csv", "-q",
                "SELECT name,hash FROM dolt_remote_branches ORDER BY name");
            sql.Input.Close();
            var rows = (await sql.ReadOutputAsync(cancellationToken))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(0, await sql.WaitAsync(cancellationToken));
            Assert.Equal(review.ReadPins().Select(pin => "remotes/origin/" + pin.Branch + "," + pin.Head).Order(StringComparer.Ordinal),
                rows.Where(row => row.StartsWith("remotes/origin/review/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        }

        /// <summary>Pushes the committed node snapshot to the exact selector returned by the authenticated prepare call.</summary>
        /// <remarks>2026-12-16: FR-MCP-187 ac-MigrationJoinPreservesCommonAncestor, TR-MCP-FEDERATION-014 and TEST-MCP-235.</remarks>
        internal Task PushPreparedAsync(string selector, string token, CancellationToken cancellationToken) =>
            FederationInitialCloneService.PushCandidateAsync(Source, "main", Remote with { Endpoint = new Uri(Origin, selector) },
                _ => ValueTask.FromResult<string?>(token), cancellationToken);

        /// <summary>Mirrors the fixture's newly accepted SQL ref into its owned native public transport store.</summary>
        /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-StaleReviewRejected and TEST-MCP-228.</remarks>
        internal Task MirrorPublicHeadAsync(string published, CancellationToken cancellationToken, string branch = "main") =>
            ExportFixtureAsync(published, Path.Combine(Directory, "native-backend", "atlas-public"), cancellationToken, branch);

        /// <summary>Exports one exact committed branch to the detached native Dolt fixture.</summary>
        /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8SharedFeatureContinuationAndMerge.</remarks>
        private static async Task ExportFixtureAsync(string from, string destination, CancellationToken cancellationToken,
            string branch = "main")
        {
            var alias = "native-fixture-" + Guid.NewGuid().ToString("N");
            await RunPublicationFixtureSqlAsync(from, $"CALL DOLT_REMOTE('add', '{alias}', @url)", cancellationToken,
                new Uri(destination).AbsoluteUri);
            try
            {
                var result = await RunPublicationFixtureSqlAsync(from, $"CALL DOLT_PUSH('{alias}', @url)", cancellationToken, branch);
                Assert.Equal(0, Convert.ToInt32(result, CultureInfo.InvariantCulture));
            }
            finally
            {
                await RunPublicationFixtureSqlAsync(from, $"CALL DOLT_REMOTE('remove', '{alias}')", CancellationToken.None);
            }
        }

        /// <summary>Clones the owned detached archive without opening a live server repository.</summary>
        private static async Task CloneArchiveAsync(string dolt, string root, string source, string destination,
            CancellationToken cancellationToken)
        {
            await using var process = new FixtureProcess(dolt, root, "clone", new Uri(source).AbsoluteUri, destination);
            process.Input.Close();
            var exit = await process.WaitAsync(cancellationToken);
            var diagnostic = await process.DiagnosticAsync();
            Assert.True(exit == 0, $"Native detached clone exited {exit} ({diagnostic ?? "unclassified"}).");
        }

        /// <summary>Selects an ephemeral local port before programming the backend's single object URL origin.</summary>
        /// <summary>Allocates a loopback port for an owned native fixture listener.</summary>
        /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Used by the separate gateway process fixture.</remarks>
        internal static int ReserveLoopbackPort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync() => backend.DisposeAsync();

        /// <summary>Pushes the exact node snapshot and reads each private, public and foreign head independently.</summary>
        private sealed class NativeCandidateProbe(NativeCandidateUpload owner, HttpClient client, string secret, string published,
            string foreign, string initial, string candidate, CancellationToken cancellationToken) : ICandidateUploadProbe
        {
            private readonly FederationNativeCloneRemote _remote = owner.Remote;

            public async Task<bool> PushAsync(Guid authorizedRequest)
            {
                var token = await IssueAsync(client, $"fed.project.{Atlas:D}.publish", secret, cancellationToken, authorizedRequest);
                var push = () => FederationInitialCloneService.PushCandidateAsync(owner.Source, "main", _remote,
                    _ => ValueTask.FromResult<string?>(token), cancellationToken);
                if (authorizedRequest != RequestA)
                {
                    var error = await Assert.ThrowsAsync<FederationHistoryException>(push);
                    Assert.Equal("remote_unavailable", error.Code);
                    return false;
                }

                await push();
                return true;
            }

            public async Task<UploadState> ReadUploadAsync()
            {
                var destination = Path.Combine(owner.Directory, "observe-" + Guid.NewGuid().ToString("N"));
                await CloneArchiveAsync(_remote.ExecutablePath, owner.Directory, owner.Archive, destination, cancellationToken);
                await using var sql = new FixtureProcess(_remote.ExecutablePath, destination, "sql", "-r", "csv", "-q",
                    "SELECT DOLT_HASHOF('HEAD') AS head");
                sql.Input.Close();
                var rows = await sql.ReadOutputAsync(cancellationToken);
                Assert.Equal(0, await sql.WaitAsync(cancellationToken));
                var uploaded = rows.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[1];
                return new(Label(uploaded), Label(await ReadHeadAsync(published, "main", cancellationToken)),
                    Label(await ReadHeadAsync(foreign, "main", cancellationToken)));
            }

            private string Label(string hash) => hash == initial ? "C0" : hash == candidate ? "A1" : hash;
        }

        private string Directory { get; } = directory;
        private string Source { get; } = source;
        internal FederationNativeCloneRemote Remote { get; } = remote;
    }
}
