namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>One portable child in a promoted sanitized session, with stable graph references.</summary>
/// <param name="Kind">The source child family.</param>
/// <param name="Id">Independently observed stable child identity.</param>
/// <param name="Parent">Original logical parent identity.</param>
/// <param name="Value">Sanitized text or portable reference.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-003; FR-MCP-184 ac-FullProjectSessionGraphPreserved;
/// TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
internal sealed record PromotedSessionChild(string Kind, string Id, string Parent, string Value);

/// <summary>Project and operational observations from the promotion fixture.</summary>
/// <param name="PlanFile">Portable plan reference on the promoted session.</param>
/// <param name="TodoId">Original linked TODO.</param>
/// <param name="VersionedSessionIds">Sessions read independently from project storage.</param>
/// <param name="AutomaticSessionIds">Sessions retained by automatic local capture.</param>
/// <param name="Children">Complete promoted project session graph.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-003; FR-MCP-184 ac-FullProjectSessionGraphPreserved;
/// TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
internal sealed record SessionPromotionReadback(
    string PlanFile,
    string TodoId,
    IReadOnlyList<string> VersionedSessionIds,
    IReadOnlyList<string> AutomaticSessionIds,
    IReadOnlyList<PromotedSessionChild> Children);

/// <summary>Compares the entire selected session fixture graph and the automatic capture boundary.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-003; FR-MCP-184 ac-FullProjectSessionGraphPreserved;
/// TR-MCP-FEDERATION-011; TEST-MCP-232.</remarks>
internal static class SessionPromotionContract
{
    /// <summary>Checks the sanitized snapshot retains the exact relationships and portable values.</summary>
    /// <param name="observed">Application readback from project and local operational stores.</param>
    internal static void AssertPromoted(SessionPromotionReadback observed)
    {
        Assert.Equal("plan-a", observed.PlanFile);
        Assert.Equal("TODO-7", observed.TodoId);
        Assert.Equal("S1", Assert.Single(observed.VersionedSessionIds));
        Assert.Equal("auto-1", Assert.Single(observed.AutomaticSessionIds));
        Assert.Collection(
            observed.Children.OrderBy(child => child.Kind, StringComparer.Ordinal),
            child => Assert.Equal(new("action", "action-1", "turn-1", "read plan"), child),
            child => Assert.Equal(new("commit", "commit-1", "turn-1", "sha-a"), child),
            child => Assert.Equal(new("commit-file", "commit-file-1", "commit-1", "src/Workspace.cs"), child),
            child => Assert.Equal(new("context", "context-1", "turn-1", "src/Workspace.cs"), child),
            child => Assert.Equal(new("dialog", "dialog-1", "turn-1", "safe context"), child),
            child => Assert.Equal(new("string-list", "summary-1", "turn-1", "verified"), child),
            child => Assert.Equal(new("tag", "tag-1", "S1", "recovery"), child),
            child => Assert.Equal(new("turn", "turn-1", "S1", "recover"), child),
            child => Assert.Equal(new("turn-tag", "turn-tag-1", "turn-1", "phase-3"), child));
    }
}
