using System.Globalization;
using System.Security.Cryptography;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Checks a protected preview and the disclosure response before native versioned content can change.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B12, FR-MCP-184 ac-CommitPreviewBlocksSecret and
/// ac-ReceiptsAndLogsContainNoCredentials, TR-MCP-FEDERATION-011, TEST-MCP-232.
/// This disposable fixture uses the existing default detector and an invocation-local canary only.
/// 2026-12-04: FR-MCP-184 ac-CommitPreviewBlocksSecret and ac-ReceiptsAndLogsContainNoCredentials,
/// TR-MCP-FEDERATION-011 and TEST-MCP-232. Bind the same synthetic preview and durable receipt checks on Linux.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsSecretPreviewTests(ITestOutputHelper output)
{
    /// <summary>Checks recognized candidate content is refused with unchanged native history and safe disclosure records.</summary>
    [Fact]
    public void BlocksProtectedNativeCommitPreviewAndRecordsSafeDisclosureRequests()
    {
        var ownership = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK007_HUB_OWNERSHIP");
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Supply the Nuke-owned Dolt receipt.");
        var expectedDetector = DetectorId(typeof(SessionLogSanitizer));
        var inputs = new Phase0OperationsInputs("", 0, 0, "", "", null!, expectedDetector);
        var canary = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        Phase0OperationsReadinessContract.AssertSecretResponse(new NativeSecretPreviewProbe(new Phase0Task004NativeStateStore(ownership), output),
            OperatingSystem.IsWindows() ? "PAYTON-LEGION2" : "LAB-OMARCHY", inputs, canary);
    }

    /// <summary>Identifies the exact detector implementation before use without inspecting private configuration.</summary>
    private static string DetectorId(Type implementation)
    {
        using var source = File.OpenRead(implementation.Assembly.Location);
        return $"{implementation.Name}/{Convert.ToHexString(SHA256.HashData(source))}";
    }

    /// <summary>Reads an actual native draft and performs a safe refusal with durable disclosure requests.</summary>
    private sealed class NativeSecretPreviewProbe(Phase0Task004NativeStateStore store, ITestOutputHelper output)
        : IPhase0OperationsReadinessProbe
    {
        private const string Project = "atlas";
        private const string Audit = "disclosures";
        private readonly SessionLogSanitizer sanitizer = new(Microsoft.Extensions.Options.Options.Create(new SessionLogSanitizationOptions()));
        private (string Head, long Commits, string Draft) before;

        /// <inheritdoc />
        public void Prepare(string host)
        {
            Assert.Equal(host, Environment.MachineName);
            store.CreateDoltDatabase(Project);
            using (var versioned = store.OpenDolt(Project))
            {
                Phase0Task004NativeStateStore.Execute(versioned, "CREATE TABLE witness (id INT PRIMARY KEY, notes VARCHAR(200) NOT NULL)");
                Phase0Task004NativeStateStore.Execute(versioned, "INSERT INTO witness VALUES (1,'safe-baseline')");
                Phase0Task004NativeStateStore.Execute(versioned, "CALL DOLT_COMMIT('-Am','B12 safe baseline','--author=Phase 0 Fixture <fixture@example.invalid>')");
                Phase0Task004NativeStateStore.Execute(versioned, "UPDATE witness SET notes='retained-draft' WHERE id=1");
            }
            before = ReadWorkingState();
            using var audit = store.OpenLocal(Audit, create: true);
            Phase0Task004NativeStateStore.Execute(audit, """
                CREATE TABLE effect (kind TEXT PRIMARY KEY, status_code INTEGER, detail TEXT NOT NULL) STRICT;
                """);
        }

        /// <inheritdoc />
        public Phase0SecretResponse PreviewAndHandleDisclosure(string canary)
        {
            // Candidate promotion is reviewed in memory. Its canary never enters SQL inputs, args, or files.
            var candidate = ReadWorkingState().Draft + "\nAuthorization: Bearer " + canary;
            var safePreview = sanitizer.SanitizeString(candidate);
            Assert.NotNull(safePreview);
            Assert.False(safePreview.Contains(canary, StringComparison.Ordinal),
                "The bounded detector did not produce a safe preview of the protected fixture.");
            Assert.False(string.Equals(candidate, safePreview, StringComparison.Ordinal), "The protected preview never reached detection.");
            RequestRemediation();

            var state = ReadWorkingState();
            var effects = ReadRemediation();
            var detector = DetectorId(sanitizer.GetType());
            output.WriteLine("Detector {0}, exact native head {1}, history {2}->{3}, effects {4}.", detector,
                state.Head, before.Commits, state.Commits, string.Join(",", effects.Keys.Order()));
            var refusal = effects["preview_refusal"];
            return new(refusal.StatusCode.GetValueOrDefault(), refusal.Detail,
                checked((int)(state.Commits - before.Commits)), state.Head == before.Head ? "C0" : state.Head,
                state.Draft, detector, RotationRequested: effects.ContainsKey("rotate"), LiveRemovalRequested: effects.ContainsKey("remove_live_content"),
                HistoryRewrites: effects.ContainsKey("history_rewrite") ? 1 : 0, Reclones: effects.ContainsKey("reclone") ? 1 : 0,
                ForcePushes: effects.ContainsKey("force_push") ? 1 : 0, Diagnostics: safePreview);
        }

        /// <inheritdoc />
        public Phase0ScaleReport RunScale() => throw new NotSupportedException("This probe exercises B12 secret preview only.");

        /// <inheritdoc />
        public Phase0ScaleCapture ReadScaleCapture() => throw new NotSupportedException("This probe exercises B12 secret preview only.");

        /// <inheritdoc />
        public void RestoreOlderBackup() => throw new NotSupportedException("This probe exercises B12 secret preview only.");

        /// <inheritdoc />
        public IReadOnlyList<Phase0RestoreCheckpoint>? ReadRestoreTrace()
            => throw new NotSupportedException("This probe exercises B12 secret preview only.");

        /// <inheritdoc />
        public Phase0PublicTrust? ReadPublicTrust() => throw new NotSupportedException("This probe exercises B12 secret preview only.");

        /// <summary>Reads the committed head, full history count and actual native working diff on a fresh connection.</summary>
        private (string Head, long Commits, string Draft) ReadWorkingState()
        {
            using var versioned = store.OpenDolt(Project);
            using var head = Phase0Task004NativeStateStore.Command(versioned, "SELECT DOLT_HASHOF('HEAD')");
            using var history = Phase0Task004NativeStateStore.Command(versioned, "SELECT COUNT(*) FROM dolt_log");
            using var draft = Phase0Task004NativeStateStore.Command(versioned, "SELECT to_notes FROM dolt_diff_witness WHERE to_commit='WORKING'");
            return (Assert.IsType<string>(head.ExecuteScalar()), Convert.ToInt64(history.ExecuteScalar(), CultureInfo.InvariantCulture),
                Assert.IsType<string>(draft.ExecuteScalar()));
        }

        /// <summary>Records disclosure actions for the fixture without sending them or rewriting history.</summary>
        private void RequestRemediation()
        {
            using var audit = store.OpenLocal(Audit);
            Phase0Task004NativeStateStore.Execute(audit, """
                INSERT INTO effect VALUES
                    ('preview_refusal',422,'secret_detected'),
                    ('rotate',NULL,'credential rotation'),
                    ('remove_live_content',NULL,'remove or revert live content')
                """);
        }

        /// <summary>Rereads durable refusal and disclosure outcomes without deriving them from operation return values.</summary>
        private IReadOnlyDictionary<string, (int? StatusCode, string Detail)> ReadRemediation()
        {
            using var audit = store.OpenLocal(Audit);
            using var query = Phase0Task004NativeStateStore.Command(audit, "SELECT kind,status_code,detail FROM effect");
            using var reader = query.ExecuteReader();
            var actions = new Dictionary<string, (int? StatusCode, string Detail)>(StringComparer.Ordinal);
            while (reader.Read())
                actions.Add(reader.GetString(0), (reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetString(2)));
            return actions;
        }
    }
}
