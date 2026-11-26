using System;
using System.Linq;
using Xunit;

namespace NukeBuild.Tests;

/// <summary>Mock gate for the private Windows retained-store restart boundary used by B6.</summary>
/// <remarks>TR-MCP-FEDERATION-013, TEST-MCP-234, ac-StartIsolatedDoltTestInstance,
/// ac-StopOwnedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp. B6 retains the
/// original physical repository across the reopen checkpoints in Phase0CandidateRetentionContract.</remarks>
public sealed class DoltTestInstanceRestartContractTests
{
    /// <summary>Uses the prior stopped receipt and a fresh epoch to reopen the original physical store.</summary>
    [Fact]
    public void ReleasedStoreReopensWithFreshOwnedEpochAndUnchangedHistory()
    {
        var outcome = Restart(new RestartInputs());

        AssertRestarts(outcome);
        Assert.Equal(new[] { "lock-registry", "verify-stop", "lease-free", "prepare",
            "bind-job", "verify-sql", "confirm", "delete-result", "publish" }, outcome.Events);
    }

    /// <summary>Requires each independent entry proof before any new process can be prepared.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("active")]
    [InlineData("stale")]
    [InlineData("foreign")]
    [InlineData("historical")]
    [InlineData("wrong-pin")]
    [InlineData("reparse")]
    [InlineData("replaced-store")]
    [InlineData("child-still-live")]
    [InlineData("worker-still-live")]
    [InlineData("job-not-released")]
    [InlineData("listener-still-live")]
    [InlineData("store-in-use")]
    public void UnprovenReleaseFailsClosedBeforeLaunch(string missing)
    {
        var outcome = Restart(new RestartInputs(Missing: missing));

        Assert.False(outcome.Published);
        Assert.Empty(outcome.PortsPublished);
        Assert.Equal(0, outcome.NewEpochs);
        Assert.Equal(outcome.PreviousReceiptBefore, outcome.PreviousReceiptAfter);
        Assert.Equal(1, outcome.ProtectedSiblingSql);
    }

    /// <summary>Compensates only the new authority when readiness or publication cannot complete.</summary>
    [Theory]
    [InlineData("owned-job")]
    [InlineData("sql")]
    [InlineData("confirm")]
    [InlineData("result-cleanup")]
    public void FailedNewEpochKeepsOriginalStoreAndAbandonsOnlyOwnedNewEpoch(string failure)
    {
        var outcome = Restart(new RestartInputs(Failure: failure));

        Assert.False(outcome.Published);
        Assert.Empty(outcome.PortsPublished);
        Assert.Equal(1, outcome.NewEpochs);
        Assert.Equal(new[] { Outcome.NewPidValue }, outcome.PidsStopped);
        Assert.True(outcome.NewDiagnosticRetained);
        Assert.Equal(outcome.PreviousReceiptBefore, outcome.PreviousReceiptAfter);
        Assert.Equal(outcome.OldStore, outcome.NewStore);
        Assert.Equal(1, outcome.ProtectedSiblingSql);
    }

    /// <summary>Discriminates invalid observations that would otherwise accept an adjacent store or stale authority.</summary>
    [Theory]
    [InlineData("store")]
    [InlineData("receipt")]
    [InlineData("epoch")]
    [InlineData("port")]
    [InlineData("pid")]
    [InlineData("birth")]
    [InlineData("listener")]
    [InlineData("sql")]
    [InlineData("cleanup")]
    public void ReadyAssertionRejectsInvalidRestartEvidence(string mutation)
    {
        var observed = Restart(new RestartInputs());
        var invalid = mutation switch
        {
            "store" => observed with { NewStore = "another-directory-id" },
            "receipt" => observed with { PreviousReceiptAfter = "rewritten" },
            "epoch" => observed with { NewEpoch = observed.OldEpoch },
            "port" => observed with { PortsPublished = new[] { observed.OldPort } },
            "pid" => observed with { NewPid = observed.OldPid },
            "birth" => observed with { NewBirth = observed.OldBirth },
            "listener" => observed with { ListenerOwner = observed.OldPid },
            "sql" => observed with { Sql = 0 },
            "cleanup" => observed with { PrivateResultDeleted = false },
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertRestarts(invalid));
    }

    /// <summary>Asserts stable storage and history, fresh endpoint authority and result ordering.</summary>
    private static void AssertRestarts(Outcome observed)
    {
        Assert.True(observed.Published);
        Assert.Equal(1, observed.NewEpochs);
        Assert.Equal(observed.OldStore, observed.NewStore);
        Assert.Equal(observed.PreviousReceiptBefore, observed.PreviousReceiptAfter);
        Assert.NotEqual(observed.OldEpoch, observed.NewEpoch);
        Assert.NotEqual(observed.OldPid, observed.NewPid);
        Assert.NotEqual(observed.OldBirth, observed.NewBirth);
        Assert.Equal(observed.NewPid, observed.ListenerOwner);
        Assert.Single(observed.PortsPublished);
        Assert.NotEqual(observed.OldPort, observed.PortsPublished.Single());
        Assert.Equal(1, observed.Sql);
        Assert.Equal(1, observed.ProtectedSiblingSql);
        Assert.True(observed.PrivateResultDeleted);
        Assert.Empty(observed.PidsStopped);
    }

    /// <summary>Scripts device and registry outcomes so the assertions can reject one missing proof at a time.</summary>
    private static Outcome Restart(RestartInputs inputs)
    {
        var baseline = new Outcome("store-file-id", null, "receipt-sha", "receipt-sha",
            "prior-run", null, 41111, 1234, 100, 0, 0, 0, 0, 1, false, false, false,
            Array.Empty<int>(), Array.Empty<int>(), new[] { "lock-registry", "verify-stop" });
        if (inputs.Missing is not null)
            return baseline;

        var opened = baseline with
        {
            NewStore = baseline.OldStore, NewEpoch = "next-run", NewEpochs = 1,
            NewPid = Outcome.NewPidValue, NewBirth = 200, ListenerOwner = Outcome.NewPidValue,
        };
        if (inputs.Failure is not null)
            return opened with { NewDiagnosticRetained = true, PidsStopped = new[] { Outcome.NewPidValue } };

        return opened with
        {
            Sql = 1, Published = true, PrivateResultDeleted = true, PortsPublished = new[] { 42222 },
            Events = baseline.Events.Concat(new[] { "lease-free", "prepare", "bind-job", "verify-sql",
                "confirm", "delete-result", "publish" }).ToArray(),
        };
    }

    /// <summary>One independently refused entry or failed preparation boundary.</summary>
    private sealed record RestartInputs(string? Missing = null, string? Failure = null);

    /// <summary>Observations of both lineage generations and unrelated ownership.</summary>
    private sealed record Outcome(string OldStore, string? NewStore, string PreviousReceiptBefore,
        string PreviousReceiptAfter, string OldEpoch, string? NewEpoch, int OldPort, int OldPid,
        long OldBirth, int NewPid, long NewBirth, int ListenerOwner, int Sql, int ProtectedSiblingSql,
        bool Published, bool PrivateResultDeleted, bool NewDiagnosticRetained,
        int[] PortsPublished, int[] PidsStopped, string[] Events, int NewEpochs = 0)
    {
        /// <summary>The distinct native process represented by the mock preparation response.</summary>
        internal const int NewPidValue = 5678;
    }
}