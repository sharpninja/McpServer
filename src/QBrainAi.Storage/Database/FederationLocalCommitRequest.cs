using System.Security.Cryptography;
using System.Text.Json;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Defines the reviewed inputs to one explicit project history commit.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, FR-MCP-175 ac-VersionCommitTriggersSync and
/// FR-MCP-189 ac-CommitRetryReturnsSameHash/ac-PreviewChangeRequiresReview. TR-MCP-FEDERATION-002/016.
/// The UUID and payload identity survive an interrupted acknowledgement in Dolt history.</remarks>
public sealed record FederationLocalCommitRequest(
    Guid RequestId, string ExpectedHead, string ExpectedWorkingSet, long LeaseFence, string Author, string Message);

/// <summary>Describes a successful local commit and whether the request was already applied.</summary>
/// <remarks>2026-12-08: FR-MCP-175 ac-VersionCommitTriggersSync and FR-MCP-189 ac-CommitRetryReturnsSameHash.</remarks>
public sealed record FederationLocalCommitResult(string CommitHash, bool AlreadyApplied)
{
    /// <summary>Reports the durable local outcome without claiming remote acceptance.</summary>
    public string PublicationState => "committed_locally";
}

/// <summary>Provides a safe stable error code for a refused history operation.</summary>
/// <remarks>2026-12-08: TASK-FEDPH4-001, TR-MCP-FEDERATION-002/010/016.</remarks>
public sealed class FederationHistoryException(string code) : InvalidOperationException(code)
{
    /// <summary>Gets the stable contract error code.</summary>
    public string Code { get; } = code;
}

/// <summary>Identifies an authored branch commit and the exact request that produced it.</summary>
/// <remarks>2026-12-08: FR-MCP-175 ac-OfflineCommitDiscoveredAfterRestart and FR-MCP-189
/// ac-CommitRetryReturnsSameHash. TR-MCP-FEDERATION-002/016 and TEST-MCP-223/237.</remarks>
internal sealed record FederationCommitTrailer(
    Guid ProjectId, string NodeId, string Branch, Guid RequestId, string Parent, string PayloadHash)
{
    private const string Prefix = "\n\nMCP-Federation: ";

    /// <summary>Identifies owner-generated integration commits in recovered native history.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, TEST-MCP-226. Older commit trailers omit this optional flag.</remarks>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncomingIntegration { get; init; }

    /// <summary>Creates a trailer from the trusted scope and the complete immutable request tuple.</summary>
    internal static FederationCommitTrailer Create(
        FederationBranchScope scope, FederationBranchEditToken token, FederationLocalCommitRequest request)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { scope, token.SessionId, request });
        return new(scope.ProjectId, scope.NodeId, scope.Branch, request.RequestId,
            request.ExpectedHead, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// <summary>Separates explicit merge replay from a single-parent commit with the same UUID.</summary>
    /// <remarks>2026-12-08: TASK-FEDPH4-002, FR-MCP-177 ac-BranchMergeRequiresExpectedHeads and TEST-MCP-225.</remarks>
    internal static FederationCommitTrailer CreateMerge(
        FederationBranchScope scope, FederationBranchEditToken token, string actor, FederationBranchMergeRequest request)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { kind = "merge", scope, token.SessionId, actor, request });
        return new(scope.ProjectId, scope.NodeId, scope.Branch, request.RequestId,
            request.ExpectedTargetHead, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// <summary>Binds an automatic integration commit to its owner route and both immutable parents for publication recovery.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-001, FR-MCP-178 ac-ThreeWriterCleanConvergence, TR-MCP-FEDERATION-005 and TEST-MCP-226.</remarks>
    internal static FederationCommitTrailer CreateIncoming(FederationBranchScope scope, string localHead, string incomingHead)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { kind = "incoming", scope, localHead, incomingHead });
        var hash = SHA256.HashData(bytes);
        return new(scope.ProjectId, scope.NodeId, scope.Branch, new Guid(hash.AsSpan(0, 16)), localHead, Convert.ToHexString(hash))
        {
            IncomingIntegration = true,
        };
    }

    /// <summary>Formats one trailing metadata record. The user message cannot supply reserved trailer text.</summary>
    internal string AppendTo(string message)
    {
        if (message.Contains("MCP-Federation:", StringComparison.Ordinal))
            throw new FederationHistoryException("invalid_request");

        return string.Concat(message, Prefix, JsonSerializer.Serialize(this));
    }

    /// <summary>Reads a well-formed trailer from an authored history entry without returning the raw commit message.</summary>
    internal static FederationCommitTrailer? Read(string message)
    {
        var marker = message.LastIndexOf(Prefix, StringComparison.Ordinal);
        if (marker < 0)
            return null;

        try
        {
            var trailer = JsonSerializer.Deserialize<FederationCommitTrailer>(message[(marker + Prefix.Length)..]);
            return trailer is not null && trailer.ProjectId != Guid.Empty && trailer.RequestId != Guid.Empty &&
                !string.IsNullOrEmpty(trailer.NodeId) && !string.IsNullOrEmpty(trailer.Branch) &&
                !string.IsNullOrEmpty(trailer.Parent) && trailer.PayloadHash is { Length: 64 }
                ? trailer : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Checks the originating node, project and exact branch before replay or recovery.</summary>
    internal bool BelongsTo(FederationBranchScope scope) =>
        ProjectId == scope.ProjectId && string.Equals(NodeId, scope.NodeId, StringComparison.Ordinal) &&
        string.Equals(Branch, scope.Branch, StringComparison.Ordinal);
}