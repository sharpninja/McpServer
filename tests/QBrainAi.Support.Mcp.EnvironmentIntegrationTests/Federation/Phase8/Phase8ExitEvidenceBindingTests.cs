using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Xml.Linq;
using QBrainAi.Support.Mcp.Tests.Federation.Phase8;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

#if MCP_PHASE8_EXIT_EVIDENCE
/// <summary>Reads retained native results and canonical criteria through the mock-proven Phase 8 exit assertion.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-001/002/004/006/007, FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-RealHostAcceptanceMatrix.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8ExitEvidenceBindingTests(ITestOutputHelper output)
{
    /// <summary>Binds the group roster to exact staged TRX files and candidate Markdown projections.</summary>
    [Fact]
    public void Phase8ExitRejectsAnIncompleteObservationOrCriterionRoster() => Phase8ExitEvidenceBinding.Bind(output);
}
#endif

/// <summary>Binds the canonical roster to original host receipts and checked-in requirement text.</summary>
/// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Compile receipt validation with ordinary integration project analyzers.</remarks>
internal static class Phase8ExitEvidenceBinding
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Reads and verifies pinned group-exit evidence when the explicit native evidence case runs.</summary>
    /// <param name="output">The integration test output for the verified roster and projection counts.</param>
    internal static void Bind(ITestOutputHelper output)
    {
        var repository = Require("MCP_REPOSITORY_ROOT");
        var found = JsonSerializer.Deserialize<ExitInput>(
            ReadPinned(Require("QBRAIN_PHASE8_EXIT_INPUT"), Require("QBRAIN_PHASE8_EXIT_INPUT_SHA256")), Json);
        var input = Assert.IsType<ExitInput>(found);
        using var canonical = JsonDocument.Parse(ReadPinned(input.CanonicalFile, input.CanonicalSha256));
        var snapshot = canonical.RootElement;
        var candidate = snapshot.GetProperty("Head").GetString()!;
        Assert.Equal(Require("QBRAIN_PHASE8_EXIT_EXPECTED_HEAD"), candidate);

        var requirements = new List<Phase8ExitCriterion>();
        var projected = new List<Phase8ExitCriterion>();
        string? canonicalMigrationBody = null;
        string? projectedMigrationBody = null;
        foreach (var kind in new[] { "functional", "technical", "testing" })
        {
            var filename = char.ToUpperInvariant(kind[0]) + kind[1..] + "-Requirements.md";
            var lines = File.ReadAllLines(Path.Combine(repository, "docs", "Project", "federation-dolt", filename));
            foreach (var record in snapshot.GetProperty(kind).EnumerateArray())
            {
                var id = record.GetProperty("id").GetString()!;
                if (!input.Requirements.Contains(id, StringComparer.Ordinal))
                    continue;

                var positions = lines.Select((line, index) => (line, index))
                    .Where(item => item.line.StartsWith($"## {id}:", StringComparison.Ordinal));
                var section = lines[(Assert.Single(positions).index + 1)..]
                    .TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal)).ToArray();
                if (id == "TR-MCP-FEDERATION-014")
                {
                    canonicalMigrationBody = record.GetProperty("body").GetString();
                    projectedMigrationBody = Phase8ExitEvidenceContract.ReadMigrationProjectionBody(section);
                }

                foreach (var criterion in record.GetProperty("acceptanceCriteria").EnumerateArray())
                {
                    var key = criterion.GetProperty("id").GetString()!;
                    var text = criterion.GetProperty("text").GetString()!;
                    var prefix = $" {key}: ";
                    var line = Assert.Single(section, item =>
                        item.StartsWith("- [ ]" + prefix, StringComparison.Ordinal) ||
                        item.StartsWith("- [x]" + prefix, StringComparison.Ordinal));
                    requirements.Add(new(id, key, text));
                    projected.Add(new(id, key, line[(5 + prefix.Length)..]));
                }
            }
        }
        Assert.Equal(input.Requirements.Order(StringComparer.Ordinal),
            requirements.Select(item => item.RequirementId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

        var fileLookup = input.Files.ToDictionary(file => file.Id, StringComparer.Ordinal);
        var parsed = new Dictionary<string, XElement[]>(StringComparer.Ordinal);
        var rows = new List<Phase8ExitCaseReadback>();
        foreach (var link in input.Links)
        {
            var file = fileLookup[link.FileId];
            if (!parsed.TryGetValue(file.Id, out var results))
            {
                using var contents = new MemoryStream(ReadPinned(file.Path, file.Sha256), writable: false);
                var trx = XDocument.Load(contents);
                var ns = trx.Root!.Name.Namespace;
                results = trx.Descendants(ns + "UnitTestResult").ToArray();
                Assert.NotEmpty(results);
                parsed.Add(file.Id, results);
            }

            var cell = Assert.Single(results, result => (string?)result.Attribute("testName") == link.TestName);
            var host = ((string?)cell.Attribute("computerName"))?.ToUpperInvariant();
            Assert.Equal(file.Host, host);
            var text = cell.Element(cell.Name.Namespace + "Output")?.Element(cell.Name.Namespace + "StdOut")?.Value;
            if (link.RequireStdOut)
                Assert.False(string.IsNullOrWhiteSpace(text), $"Missing captured state transitions for {link.CaseId} on {host}.");

            // When readbacks are asserted directly by provider tests, the named raw passing result is the observation.
            rows.Add(new(host!, link.CaseId, file.Candidate, link.TestName, (string)cell.Attribute("outcome")!,
                file.Sha256, string.IsNullOrWhiteSpace(text) ? cell.ToString(SaveOptions.DisableFormatting) : text)
                { ExecutionId = Guid.Parse((string)cell.Attribute("executionId")!) });
        }

        Phase8ExitEvidenceContract.AssertComplete(new(candidate, input.Rows, [.. requirements]),
            new(candidate, [.. rows], [.. projected]));
        GatewayReportRecoveryContract.AssertBothGatewayClaimStates(candidate, rows);
        string[] requiredHosts = ["PAYTON-LEGION2", "LAB-OMARCHY"];
        Phase8ExitEvidenceContract.AssertCompleteWorkflowProof(requiredHosts,
            requiredHosts.Select(host => ReadWorkflowProof(candidate, host, rows)).ToArray(),
            Assert.IsType<string>(canonicalMigrationBody), Assert.IsType<string>(projectedMigrationBody));
        output.WriteLine("Phase 8 candidate {0}, two-host scenario rows {1}, canonical criterion projections {2}, raw TRX files {3}.",
            candidate, rows.Count, projected.Count, parsed.Count);
    }

    /// <summary>Derives the group verdict inputs from each native test's original captured observations.</summary>
    /// <remarks>
    /// 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. A passing result without the workflow observations fails binding.
    /// 2026-12-22: FR-MCP-186, TR-MCP-FEDERATION-013 and TEST-MCP-234 ac-RealHostAcceptanceMatrix.
    /// Parse the in-flight deployment witnesses and require the original U12 ownership outcome.
    /// </remarks>
    private static Phase8ExitEvidenceContract.WorkflowProof ReadWorkflowProof(string candidate, string host, List<Phase8ExitCaseReadback> rows)
    {
        var deploy = Assert.Single(rows, row => row.Host == host && row.CaseId == "deployment/preflight");
        var recovery = Assert.Single(rows, row => row.Host == host && row.CaseId == "recovery/full-archive");
        var ownership = Assert.Single(rows, row => row.Host == host && row.CaseId == "workflow/U12");
        const string deploymentPrefix = "Phase8 deployment lifecycle v2: ";
        const string ownershipPrefix = "Phase8 workflow ownership v2: ";
        var deploymentWitnesses = deploy.Observation.Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(deploymentPrefix, StringComparison.Ordinal))
            .Select(line => Assert.IsType<Phase8ExitEvidenceContract.DeploymentWitness>(
                JsonSerializer.Deserialize<Phase8ExitEvidenceContract.DeploymentWitness>(line[deploymentPrefix.Length..],
                    JsonSerializerOptions.Web))).ToArray();
        const string dispatchPrefix = "Phase8 typed preflight dispatch: ";
        var dispatchWitnesses = deploy.Observation.Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(dispatchPrefix, StringComparison.Ordinal))
            .Select(line => Assert.IsType<Phase8DeploymentPreflightContract.DispatchWitness>(
                JsonSerializer.Deserialize<Phase8DeploymentPreflightContract.DispatchWitness>(
                    line[dispatchPrefix.Length..], Json))).ToArray();
        Assert.Equal(3, dispatchWitnesses.Length);
        Assert.Equal(3, deploymentWitnesses.Length);
        for (var index = 0; index < deploymentWitnesses.Length; index++)
            Phase8DeploymentPreflightContract.AssertDispatchPreserved(deploymentWitnesses[index].RequestId, dispatchWitnesses[index]);

        var ownershipLine = Assert.Single(ownership.Observation.Split('\n', StringSplitOptions.TrimEntries),
            line => line.StartsWith(ownershipPrefix, StringComparison.Ordinal));
        Phase8ExitEvidenceContract.AssertDeploymentAndOwnershipEvidence(candidate, host, deploy, deploymentWitnesses,
            ownership, ownershipLine[ownershipPrefix.Length..]);
        var serviceLines = Regex.Matches(deploy.Observation,
            @"^[ \t]*Phase8 deployment preservation v1: (ready|unattested|dirty) instance ([0-9a-f-]{36}), starts 1, stops 0, branch table definitions ([1-9][0-9]*)[ \t]*\r?$",
            RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        var instances = serviceLines.Select(line => Guid.ParseExact(line.Groups[2].Value, "D")).Distinct().ToArray();
        var lifecycle = serviceLines.Count == 3
            && serviceLines.Select(line => line.Groups[1].Value).Distinct(StringComparer.Ordinal).Count() == 3
            && instances is [var instance] && instance != Guid.Empty;
        var schema = serviceLines.Count == 3
            && serviceLines.Select(line => line.Groups[3].Value).Distinct(StringComparer.Ordinal).Count() == 1;
        var recoveryLines = recovery.Observation.Split('\n', StringSplitOptions.TrimEntries);
        var admission = recoveryLines.Contains("Phase8 incomplete restore routing v1: verified admission refused migration_verification_failed",
            StringComparer.Ordinal);
        var retained = recoveryLines.Contains("Phase8 incomplete restore routing v1: source route preserved and incomplete target writes refused",
            StringComparer.Ordinal);
        return new(host, lifecycle, schema, admission, retained);
    }

    /// <summary>Loads bytes only after verifying the pinned receipt digest.</summary>
    private static byte[] ReadPinned(string path, string expectedDigest)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(expectedDigest, Convert.ToHexString(SHA256.HashData(bytes)));
        return bytes;
    }

    /// <summary>Locates an explicit input from the provisioned group-exit lane.</summary>
    private static string Require(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"Missing group-exit input {name}.");

    /// <summary>Identifies the independent roster, native result receipt links, and live canonical snapshot.</summary>
    private sealed record ExitInput(string CanonicalFile, string CanonicalSha256, string[] Requirements,
        Phase8ExitCase[] Rows, TrxFile[] Files, CaseLink[] Links);

    /// <summary>Identifies a single raw result file from an already verified source-pinned lane.</summary>
    private sealed record TrxFile(string Id, string Host, string Candidate, string Path, string Sha256);

    /// <summary>Associates a scenario with the exact result and state output in its assigned raw TRX.</summary>
    private sealed record CaseLink(string FileId, string CaseId, string TestName, bool RequireStdOut);
}
