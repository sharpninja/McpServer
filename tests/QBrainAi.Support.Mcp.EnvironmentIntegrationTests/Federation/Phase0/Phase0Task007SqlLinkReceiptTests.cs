using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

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
        var probe = new RetainedProbe(root, output);
        Phase0SqlNetworkContract.AssertIsolation(probe, probe.Endpoints);
    }

    /// <summary>Reads actual completed operations and resolves each one against the original target health receipt.</summary>
    private sealed class RetainedProbe : IPhase0SqlNetworkProbe
    {
        private static readonly string[] Hosts = ["LAB-OMARCHY", "PAYTON-LEGION2"];
        private readonly string root;
        private readonly ITestOutputHelper output;
        private readonly Dictionary<string, Receipt> health = new(StringComparer.Ordinal);
        private Phase0SqlNetworkAttempt? current;

        /// <summary>Opens the two independent health receipts and freezes their exact port assignments.</summary>
        internal RetainedProbe(string root, ITestOutputHelper output)
        {
            this.root = root;
            this.output = output;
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
        private Receipt Read(string host, string kind)
        {
            var path = Path.Combine(root, $"{host}-{kind}.json");
            Assert.True(File.Exists(path + ".ready"), $"The {host} {kind} receipt is incomplete.");
            var bytes = File.ReadAllBytes(path);
            using var document = JsonDocument.Parse(bytes);
            return new(document.RootElement.Clone(), Convert.ToHexString(SHA256.HashData(bytes)));
        }

        /// <summary>Retains exact receipt identity beside the parsed observations.</summary>
        private sealed record Receipt(JsonElement Document, string Sha256);
    }
}
