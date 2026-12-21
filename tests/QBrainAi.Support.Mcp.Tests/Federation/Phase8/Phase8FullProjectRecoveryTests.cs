using Xunit.Sdk;
using Observation = QBrainAi.Support.Mcp.Tests.Federation.Phase8.Phase8FullProjectRecoveryContract.Observation;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Proves the full project restoration assertions distinguish the original capture from partial evidence.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-007, TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains.</remarks>
public sealed class Phase8FullProjectRecoveryTests
{
    private static readonly string[] Refs = ["feature:F1:staged:dirty:A1", "main:A1:ready:ready:S0"];
    private static readonly Observation Expected = new("fixture-boundary", "fixture-boundary", Refs, 17,
        "TODO-7", ["delivered", "pending"], ["pending"], ["delivered", "pending"], [],
        "manifest-bytes", "control-bytes", "identity-bytes", "source-bytes", "migration_verification_failed", Refs);

    /// <summary>Accepts the complete fixture observation at the original boundary.</summary>
    [Fact]
    public void RestoreOneCompleteFixtureBackupAndReconcileAllStores() =>
        Phase8FullProjectRecoveryContract.AssertComplete(Expected, Expected with
        {
            Refs = [.. Expected.Refs],
            AuditOrder = [.. Expected.AuditOrder],
            PendingBeforeReplay = [.. Expected.PendingBeforeReplay],
            ReceiptsAfterReplay = [.. Expected.ReceiptsAfterReplay],
            RefsAfterRefusal = [.. Expected.RefsAfterRefusal],
        });

    /// <summary>Rejects any independently missing, wrong or modified component.</summary>
    [Theory]
    [InlineData("different-boundary")]
    [InlineData("missing-feature")]
    [InlineData("cleaned-draft")]
    [InlineData("wrong-identity")]
    [InlineData("wrong-control-alias")]
    [InlineData("missing-audit")]
    [InlineData("lost-outbox")]
    [InlineData("duplicate-replay")]
    [InlineData("pending-after-replay")]
    [InlineData("changed-manifest")]
    [InlineData("changed-control")]
    [InlineData("changed-identity")]
    [InlineData("changed-source")]
    [InlineData("accepted-omission")]
    [InlineData("changed-source-ref")]
    public void PartialOrModifiedRestoreIsRejected(string fault)
    {
        var actual = fault switch
        {
            "different-boundary" => Expected with { OperationalBoundary = "independent-boundary" },
            "missing-feature" => Expected with { Refs = [Refs[1]] },
            "cleaned-draft" => Expected with { Refs = ["feature:F1:staged:staged:A1", Refs[1]] },
            "wrong-identity" => Expected with { IdentityValue = 18 },
            "wrong-control-alias" => Expected with { ControlAlias = "" },
            "missing-audit" => Expected with { AuditOrder = ["pending"] },
            "lost-outbox" => Expected with { PendingBeforeReplay = [] },
            "duplicate-replay" => Expected with { ReceiptsAfterReplay = ["delivered", "pending", "pending"] },
            "pending-after-replay" => Expected with { PendingAfterReplay = ["pending"] },
            "changed-manifest" => Expected with { ManifestSha256 = "changed" },
            "changed-control" => Expected with { ControlSha256 = "changed" },
            "changed-identity" => Expected with { IdentitySha256 = "changed" },
            "changed-source" => Expected with { RetainedSourceSha256 = "changed" },
            "accepted-omission" => Expected with { MissingBranchError = "" },
            "changed-source-ref" => Expected with { RefsAfterRefusal = [Refs[1]] },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => Phase8FullProjectRecoveryContract.AssertComplete(Expected, actual));
    }
}
