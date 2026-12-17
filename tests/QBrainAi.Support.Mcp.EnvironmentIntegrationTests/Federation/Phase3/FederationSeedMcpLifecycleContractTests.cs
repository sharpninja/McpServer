using System.Text.Json;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;

/// <summary>Checks the exact seed attempt and transition returned by each authorized MCP execution operation.</summary>
/// <remarks>2026-12-17: FR-MCP-183 ac-EveryPluginUsesSameContract, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// FR-MCP-187 ac-ResumeAfterBatchCommit, TR-MCP-FEDERATION-010/012/014, TEST-MCP-231/233/235.</remarks>
public sealed class FederationSeedMcpLifecycleContractTests
{
    /// <summary>Exercises the success and deliberately incorrect receipts against a known migration identity.</summary>
    [Theory]
    [InlineData("copied", "state")]
    [InlineData("copied", "manifestHash")]
    [InlineData("aborted", "migrationId")]
    [InlineData("aborted", "appliedBatches")]
    public void ExactAttemptAndTransitionRejectWrongReceipt(string state, string wrongField)
    {
        var project = new Guid("94fdbc12-3a77-40a7-b2af-b7c500d40d63");
        var attempt = new Guid("993a9739-d5e2-46ac-afbd-13452f2d04e4");
        const string manifest = "D3";
        var fields = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["projectId"] = project, ["migrationId"] = attempt, ["manifestHash"] = manifest,
            ["state"] = state, ["appliedBatches"] = 0,
        };
        AssertTransition(JsonSerializer.SerializeToElement(fields), project, attempt, manifest, state);
        fields[wrongField] = wrongField switch
        {
            "migrationId" => project, "appliedBatches" => 1, _ => "wrong",
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            AssertTransition(JsonSerializer.SerializeToElement(fields), project, attempt, manifest, state));
    }

    /// <summary>Rejects changed evidence in plan and dry-run results using an independent frozen manifest.</summary>
    [Theory]
    [InlineData("manifestHash")]
    [InlineData("sourceFingerprint")]
    [InlineData("migrationId")]
    [InlineData("tables")]
    public void ExactPlanEvidenceRejectsChangedManifest(string wrongField)
    {
        var fields = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["projectId"] = "4bae1450-9a93-48f1-8542-93361f24deea",
            ["migrationId"] = "4203dc24-fc72-4d7c-9a50-49990dfcae0a",
            ["sourceFingerprint"] = "F1",
            ["manifestHash"] = "M1",
            ["tables"] = new[] { "Todos" },
        };
        var expected = JsonSerializer.SerializeToElement(fields);
        AssertSamePlan(expected, JsonSerializer.SerializeToElement(fields));
        fields[wrongField] = wrongField == "tables" ? Array.Empty<string>() : "incorrect";
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSamePlan(expected, JsonSerializer.SerializeToElement(fields)));
    }

    /// <summary>Requires the same frozen manifest evidence across planning transports.</summary>
    internal static void AssertSamePlan(JsonElement expected, JsonElement actual) =>
        Assert.True(JsonElement.DeepEquals(expected, actual), "The transports returned different frozen manifest evidence.");

    /// <summary>Requires the exact seed identity and state with zero newly applied batches.</summary>
    internal static void AssertTransition(JsonElement receipt, Guid project, Guid attempt, string manifest, string state)
    {
        Assert.Equal(project, receipt.GetProperty("projectId").GetGuid());
        Assert.Equal(attempt, receipt.GetProperty("migrationId").GetGuid());
        Assert.Equal(manifest, receipt.GetProperty("manifestHash").GetString());
        Assert.Equal(state, receipt.GetProperty("state").GetString());
        Assert.Equal(0L, receipt.GetProperty("appliedBatches").GetInt64());
    }

    /// <summary>Rejects a changed reviewed head, seed parent or hub audit receipt across join transports.</summary>
    [Theory]
    [InlineData("seedHead")]
    [InlineData("importedHead")]
    [InlineData("reviewedMain")]
    [InlineData("cutoverReadiness")]
    public void ExactJoinReceiptRejectsWrongEvidence(string field)
    {
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["seedHead"] = "S1", ["importedHead"] = "J1", ["reviewedMain"] = "M1",
            ["cutoverReadiness"] = new { receiptHash = "H1", todoRows = 2 },
        };
        var expected = JsonSerializer.SerializeToElement(fields);
        AssertSamePlan(expected, JsonSerializer.SerializeToElement(fields));
        fields[field] = null;
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSamePlan(expected, JsonSerializer.SerializeToElement(fields)));
    }

    /// <summary>Rejects a changed export mode, archive origin, branch hash or capture boundary.</summary>
    [Theory]
    [InlineData("mode")]
    [InlineData("retainedSourceSha256")]
    [InlineData("branches")]
    [InlineData("boundary")]
    public void ExactExportReceiptRejectsChangedRecoverableEvidence(string field)
    {
        var evidence = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = "project", ["retainedSourceSha256"] = "S1", ["boundary"] = "B1",
            ["branches"] = new[] { new { branch = "main", head = "M1", sqliteSha256 = "R1" } },
        };
        var pinned = JsonSerializer.SerializeToElement(evidence);
        AssertSamePlan(pinned, JsonSerializer.SerializeToElement(evidence));
        evidence[field] = null;
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSamePlan(pinned, JsonSerializer.SerializeToElement(evidence)));
    }
}