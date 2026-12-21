using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using QBrainAi.Support.Mcp.Tests.Federation.Phase8;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Applies the unchanged B12 SQL isolation assertion to actual operations retained by both lab hosts.</summary>
/// <remarks>2026-12-04: TASK-FEDPH0-007, FR-MCP-185 ac-SqlPortUnreachableAcrossLink,
/// TR-MCP-FEDERATION-012 and TEST-MCP-233. The proof consumes native SQL health and failed TCP connection receipts.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007SqlLinkReceiptTests(ITestOutputHelper output)
{
    /// <summary>Checks both healthy SQL selectors and each refusal from the other host's lab interface.</summary>
    [Fact]
    public void ReciprocalLabLinkRefusalsReferenceBothHealthyOwnedSqlInstances()
    {
        var root = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK007_SQL_EXCHANGE");
        Assert.False(string.IsNullOrWhiteSpace(root));
        AssertExchange(root, output, requiredHead: null);
    }

    /// <summary>Validates the reciprocal host observations and optionally requires the exact acceptance candidate.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8ReciprocalSqlLinkIsolation.</remarks>
    internal static void AssertExchange(string root, ITestOutputHelper output, string? requiredHead)
    {
        var probe = new RetainedProbe(root, output, requiredHead);
        Phase0SqlNetworkContract.AssertIsolation(probe, probe.Endpoints);
        if (requiredHead is not null)
            probe.AssertListenersAfterBothProbes();
    }

    /// <summary>Reads actual completed operations and resolves each one against the original target health receipt.</summary>
    private sealed class RetainedProbe : IPhase0SqlNetworkProbe
    {
        private static readonly string[] Hosts = ["LAB-OMARCHY", "PAYTON-LEGION2"];
        private readonly string root;
        private readonly ITestOutputHelper output;
        private readonly string? requiredHead;
        private readonly Dictionary<string, Receipt> health = new(StringComparer.Ordinal);
        private Phase0SqlNetworkAttempt? current;

        /// <summary>Opens the two independent health receipts and freezes their exact port assignments.</summary>
        /// <remarks>2026-12-21: TEST-MCP-233 ac-Phase8ReciprocalSqlLinkIsolation. Pin the source when used at Phase 8 exit.</remarks>
        internal RetainedProbe(string root, ITestOutputHelper output, string? requiredHead)
        {
            this.root = root;
            this.output = output;
            this.requiredHead = requiredHead;
            foreach (var host in Hosts)
                health.Add(host, Read(host, "health"));
            Endpoints = Hosts.Select(host => new Phase0SqlNetworkEndpoint(host,
                health[host].Document.GetProperty("networkAddress").GetString()!,
                health[host].Document.GetProperty("port").GetInt32())).ToArray();
        }

        /// <summary>Gets the exact two observed target assignments from the native SQL runs.</summary>
        internal IReadOnlyList<Phase0SqlNetworkEndpoint> Endpoints { get; }

        /// <inheritdoc />
        public void Prepare()
        {
            Assert.Equal(health[Hosts[0]].Document.GetProperty("runId").GetString(), health[Hosts[1]].Document.GetProperty("runId").GetString());
            Assert.Equal(health[Hosts[0]].Document.GetProperty("head").GetString(), health[Hosts[1]].Document.GetProperty("head").GetString());
            foreach (var host in Hosts)
            {
                var local = health[host].Document;
                if (requiredHead is not null)
                    Assert.Equal(requiredHead, local.GetProperty("head").GetString());
                Assert.Matches("^[0-9A-F]{64}$", local.GetProperty("receipt").GetString()!);
                Assert.True(local.GetProperty("pid").GetInt32() > 0);
                var refusal = Read(host, "refusal").Document;
                Assert.Equal(local.GetProperty("runId").GetString(), refusal.GetProperty("runId").GetString());
                Assert.Equal(local.GetProperty("head").GetString(), refusal.GetProperty("head").GetString());
                Assert.Equal(local.GetProperty("networkAddress").GetString(), refusal.GetProperty("sourceAddress").GetString());
                Assert.Contains(refusal.GetProperty("socketError").GetString(), new[] { "ConnectionRefused", "TimedOut" });
                var other = Hosts.Single(target => target != host);
                Assert.Equal(health[other].Document.GetProperty("receipt").GetString(), refusal.GetProperty("targetHealthReceipt").GetString());
            }
        }

        /// <summary>Checks that both calibrated SQL listeners stayed healthy after both remote probes.</summary>
        /// <remarks>2026-12-21: TEST-MCP-233 ac-Phase8ReciprocalSqlLinkIsolation.</remarks>
        internal void AssertListenersAfterBothProbes()
        {
            var after = ReadDocument("listeners-after-both-probes.json");
            Phase8SqlListenerWindowContract.AssertUnchanged(
                Hosts.Select(host => ToListener(health[host].Document)).ToArray(),
                after.Document.EnumerateArray().Select(ToListener).ToArray());
            output.WriteLine("Post-probe listener health receipt {0}", after.Sha256);
        }

        /// <summary>Reads an independent local SQL result and the original process identity.</summary>
        /// <remarks>2026-12-21: TEST-MCP-233 ac-Phase8ReciprocalSqlLinkIsolation.</remarks>
        private static Phase8SqlListenerWindowContract.Listener ToListener(JsonElement record) =>
            new(record.GetProperty("host").GetString()!, record.GetProperty("runId").GetString()!,
                record.GetProperty("head").GetString()!, record.GetProperty("pid").GetInt32(),
                record.GetProperty("address").GetString()!, record.GetProperty("port").GetInt32(),
                record.GetProperty("receipt").GetString()!,
                record.GetProperty("localHealth").GetBoolean() && record.GetProperty("connected").GetBoolean(),
                record.GetProperty("healthValue").GetInt32());

        /// <inheritdoc />
        public void Probe(string sourceHost, string targetHost, bool localHealth)
        {
            var receipt = localHealth ? health[sourceHost] : Read(sourceHost, "refusal");
            var record = receipt.Document;
            var value = record.GetProperty("healthValue");
            current = new(record.GetProperty("sourceHost").GetString()!, record.GetProperty("targetHost").GetString()!,
                record.GetProperty("address").GetString()!, record.GetProperty("port").GetInt32(),
                record.GetProperty("localHealth").GetBoolean(), record.GetProperty("connected").GetBoolean(),
                value.ValueKind == JsonValueKind.Null ? null : value.GetInt32(), receipt.Sha256);
            Assert.Equal(targetHost, current.TargetHost);
            output.WriteLine("B12 {0} {1} to {2} port {3} receipt {4}", localHealth ? "SQL" : "TCP", current.SourceHost,
                current.TargetHost, current.Port.ToString(CultureInfo.InvariantCulture), receipt.Sha256);
        }

        /// <inheritdoc />
        public Phase0SqlNetworkAttempt? ReadAttempt() => current;

        /// <summary>Reads the complete exchange record after its matching completion notice appears.</summary>
        private Receipt Read(string host, string kind) => ReadDocument($"{host}-{kind}.json");

        /// <summary>Opens the completed exchange document and verifies its attached digest for current Phase 8 runs.</summary>
        /// <remarks>2026-12-21: TEST-MCP-233 ac-Phase8ReciprocalSqlLinkIsolation.</remarks>
        private Receipt ReadDocument(string file)
        {
            var path = Path.Combine(root, file);
            Assert.True(File.Exists(path + ".ready"), $"The {file} receipt is incomplete.");
            var bytes = File.ReadAllBytes(path);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (requiredHead is not null)
                Assert.Equal(hash, File.ReadAllText(path + ".ready").Trim());
            using var document = JsonDocument.Parse(bytes);
            return new(document.RootElement.Clone(), hash);
        }

        /// <summary>Retains exact receipt identity beside the parsed observations.</summary>
        private sealed record Receipt(JsonElement Document, string Sha256);
    }
}
