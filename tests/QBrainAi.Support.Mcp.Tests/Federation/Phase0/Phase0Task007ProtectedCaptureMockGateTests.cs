namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Proves the protected-publication subset assertion rejects missing evidence and leaked values.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B12, FR-MCP-184 ac-ReceiptsAndLogsContainNoCredentials,
/// TR-MCP-FEDERATION-011, TEST-MCP-232. The original full recovery security assertion remains unchanged.</remarks>
public sealed class Phase0Task007ProtectedCaptureMockGateTests
{
    private static readonly string[] Operations = ["command", "retry", "failure"];
    private static readonly string[] Channels = ["argv", "receipts", "logs", "generated_files", "dolt_working_sets", "dolt_new_history"];

    /// <summary>Enumerates a distinct missing, unread and leaked response for each required cell.</summary>
    public static TheoryData<string, string, string> InvalidCells =>
        new(from operation in Operations from channel in Channels from fault in new[] { "missing", "unread", "leak" } select (operation, channel, fault));

    /// <summary>Accepts only collected, safe capture text with a separate opaque reference.</summary>
    [Fact]
    public void ScopedCapturePassesAndObservedEmptyHistoryIsPermitted()
    {
        var captures = SafeCaptures();
        captures["retry"]["dolt_new_history"] = "";
        Phase0WindowsProtectedPublicationCaptureContract.AssertCaptured(Snapshot(captures), "opaque-reference", Guid.NewGuid().ToString("N"));
    }

    /// <summary>Rejects missing, unread and leaked observations without including the leaked fixture in the diagnostic.</summary>
    /// <param name="operation">Command, exact retry, or deliberate failure.</param>
    /// <param name="channel">Named required capture.</param>
    /// <param name="fault">An absent key, an unread value, or a leaking value.</param>
    [Theory]
    [MemberData(nameof(InvalidCells))]
    public void RejectsInvalidCellWithoutDisclosingCanary(string operation, string channel, string fault)
    {
        var canary = Guid.NewGuid().ToString("N");
        var captures = SafeCaptures();
        if (fault == "missing")
            captures[operation].Remove(channel);
        else
            captures[operation][channel] = fault == "unread" ? null : $"before {canary} after";
        AssertPrivateFailure(Snapshot(captures), "opaque-reference", canary);
    }

    /// <summary>Rejects a missing operation or a leak in a reference, capture label, or additional channel.</summary>
    /// <param name="fault">The defective reference or observation.</param>
    [Theory]
    [InlineData("missing-operation")]
    [InlineData("reference")]
    [InlineData("operation-label")]
    [InlineData("channel-label")]
    [InlineData("extra-channel")]
    public void RejectsAdditionalLeakWithoutDisclosingCanary(string fault)
    {
        var canary = Guid.NewGuid().ToString("N");
        var captures = SafeCaptures();
        switch (fault)
        {
            case "missing-operation": captures.Remove("retry"); break;
            case "operation-label": captures.Add(canary, new(StringComparer.Ordinal)); break;
            case "channel-label": captures["command"].Add(canary, "safe"); break;
            case "extra-channel": captures["failure"].Add("supplemental", canary); break;
        }
        AssertPrivateFailure(Snapshot(captures), fault == "reference" ? canary : "opaque-reference", canary);
    }

    /// <summary>Builds deterministic content and exact names independently of the tested assertion.</summary>
    private static Dictionary<string, Dictionary<string, string?>> SafeCaptures() =>
        Operations.ToDictionary(operation => operation,
            operation => Channels.ToDictionary(channel => channel, channel => (string?)$"measured {operation}/{channel}", StringComparer.Ordinal),
            StringComparer.Ordinal);

    /// <summary>Exposes mock responses through the native assertion's read-only parameter.</summary>
    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> Snapshot(Dictionary<string, Dictionary<string, string?>> captures) =>
        captures.ToDictionary(entry => entry.Key, entry => (IReadOnlyDictionary<string, string?>)entry.Value, StringComparer.Ordinal);

    /// <summary>Asserts rejection with a diagnostic that never prints the protected fixture.</summary>
    private static void AssertPrivateFailure(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> captures, string reference, string canary)
    {
        var failure = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            Phase0WindowsProtectedPublicationCaptureContract.AssertCaptured(captures, reference, canary));
        Assert.False(failure.Message.Contains(canary, StringComparison.Ordinal), "Failure diagnostic exposed the protected fixture.");
    }
}
