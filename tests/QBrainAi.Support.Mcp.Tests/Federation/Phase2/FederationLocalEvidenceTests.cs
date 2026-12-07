using Xunit;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase2;

/// <summary>Proves the corrective assertions against independently scripted observations before implementation.</summary>
/// <remarks>2026-12-07: TASK-FEDPH2-009/010, FR-MCP-184 ac-SecondAgentLoggingNeedsNoLease,
/// TR-MCP-FEDERATION-011, TR-MCP-TODO-006 and TEST-MCP-232.</remarks>
public sealed class FederationLocalEvidenceTests
{
    /// <summary>Proves a distinct agent action and audit with the original lease intact.</summary>
    [Fact]
    public void SecondAgentActionPersistsWithoutAcquiringBranchLease() =>
        FederationLocalEvidenceContract.AssertSecondAgentAction(SessionEvidence());

    /// <summary>Rejects action substitution, audit omission, and projection onto versioned state.</summary>
    [Theory]
    [InlineData("owner action")]
    [InlineData("bare turn")]
    [InlineData("unrelated audit")]
    [InlineData("lease changed")]
    [InlineData("root changed")]
    public void IncompleteSecondAgentActionIsRejected(string fault)
    {
        var evidence = SessionEvidence();
        evidence = fault switch
        {
            "owner action" => evidence with { SessionId = evidence.Before.LeaseOwner },
            "bare turn" => evidence with { Actions = [] },
            "unrelated audit" => evidence with { AuditedActions = ["Session opened"] },
            "lease changed" => evidence with { AfterWrite = evidence.Before with { LeaseReceipt = "agent1-fence-2" } },
            "root changed" => evidence with { AfterReopen = evidence.Before with { WorkingRoot = "committed-background-write" } },
            _ => throw new ArgumentException("Unknown scripted action fault.", nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => FederationLocalEvidenceContract.AssertSecondAgentAction(evidence));
    }

    /// <summary>Proves projection status and repair without another authoritative mutation.</summary>
    [Fact]
    public void EnrolledProjectionFailureAndRepairReadBackControlMetadata() =>
        FederationLocalEvidenceContract.AssertProjectionRepair(ProjectionRepair());

    /// <summary>Rejects missing diagnostics, wrong storage, stale repair, and mutation replay.</summary>
    [Theory]
    [InlineData("wrong store")]
    [InlineData("missing diagnostic")]
    [InlineData("stale diagnostic")]
    [InlineData("stale projection time")]
    [InlineData("wrong projected title")]
    [InlineData("replayed mutation")]
    [InlineData("ref moved")]
    public void BrokenProjectionRepairIsRejected(string fault)
    {
        var evidence = ProjectionRepair();
        evidence = fault switch
        {
            "wrong store" => evidence with { Failed = evidence.Failed with { AuthoritativeSource = "sqlite" } },
            "missing diagnostic" => evidence with { Failed = evidence.Failed with { Diagnostic = null } },
            "stale diagnostic" => evidence with { Repaired = evidence.Repaired with { Diagnostic = evidence.Failed.Diagnostic } },
            "stale projection time" => evidence with { Repaired = evidence.Repaired with { ProjectionTime = evidence.Failed.FailureTime } },
            "wrong projected title" => evidence with { ProjectedTitle = "old" },
            "replayed mutation" => evidence with { AuditCountAfterRepair = 2 },
            "ref moved" => evidence with { AfterRepair = evidence.BeforeRepair with { Main = "C1" } },
            _ => throw new ArgumentException("Unknown scripted projection fault.", nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => FederationLocalEvidenceContract.AssertProjectionRepair(evidence));
    }

    /// <summary>Supplies a fixed two-agent observation independent of any product writer.</summary>
    private static SessionActionEvidence SessionEvidence()
    {
        var currentBranch = new SessionActionBranchState("agent1", "agent1-fence-1", "draft-root");
        return new SessionActionEvidence("agent2", ["Second agent observed the offline edit"],
            ["Second agent observed the offline edit"], currentBranch, currentBranch, currentBranch);
    }

    /// <summary>Supplies the boundary observations for an offline projection failure and repair.</summary>
    private static ProjectionRepairEvidence ProjectionRepair()
    {
        const string diagnostic = "The projection target is a directory.";
        const string failedAt = "2026-12-07T11:01:00Z";
        const string repairedAt = "2026-12-07T11:02:00Z";
        var branch = new BranchProjectionState("C0", "C0", "edited-root");
        return new ProjectionRepairEvidence(
            new ProjectionEvidence("dolt", true, false, diagnostic, failedAt, null),
            new ProjectionEvidence("dolt", false, true, null, null, repairedAt),
            "local", "local", diagnostic, failedAt, repairedAt, branch, branch, 1, 1);
    }
}
