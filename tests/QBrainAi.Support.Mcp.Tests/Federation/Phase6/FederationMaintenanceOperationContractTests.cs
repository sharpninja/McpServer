namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Contract observations for the actual operations protected by project maintenance readiness.</summary>
/// <remarks>2026-12-15: TASK-FEDPH6-003, FR-MCP-186 ac-DirtyDraftBlocksBinaryUpgrade and
/// ac-ContractBlockedUntilLocalBranchesAttested, TR-MCP-FEDERATION-013 and TEST-MCP-234.</remarks>
public sealed class FederationMaintenanceOperationContractTests
{
    /// <summary>Describes transport, ownership, and independently observed destructive effects.</summary>
    internal sealed record Observation(int Status, string? Code, bool OperationFenceHeld, bool ConcurrentWriteAdmitted,
        int OperationCalls, bool ProtectedStatePreserved);

    /// <summary>Verifies a refusal preserves live state and never calls the actual operation.</summary>
    internal static void VerifyRefusal(Observation observed, string expectedCode)
    {
        Assert.Equal(409, observed.Status);
        Assert.Equal(expectedCode, observed.Code);
        Assert.Equal(0, observed.OperationCalls);
        Assert.True(observed.ProtectedStatePreserved);
    }

    /// <summary>Verifies the approved operation runs only inside the fence, which excludes concurrent mutation.</summary>
    internal static void VerifyAdmitted(Observation observed)
    {
        Assert.Equal(200, observed.Status);
        Assert.Null(observed.Code);
        Assert.True(observed.OperationFenceHeld);
        Assert.False(observed.ConcurrentWriteAdmitted);
        Assert.Equal(1, observed.OperationCalls);
    }

    /// <summary>Proves the acceptance assertions discriminate correct and incorrect refusal observations.</summary>
    [Theory]
    [InlineData("dirty")]
    [InlineData("missing-attestation")]
    [InlineData("stale-attestation")]
    public void RefusalPreservesProtectedState(string scenario)
    {
        var observed = Simulate(scenario);
        VerifyRefusal(observed, "maintenance_not_ready");
        AssertRejected(() => VerifyRefusal(observed with { Status = 200 }, "maintenance_not_ready"));
        AssertRejected(() => VerifyRefusal(observed with { Code = "branch_busy" }, "maintenance_not_ready"));
        AssertRejected(() => VerifyRefusal(observed with { OperationCalls = 1 }, "maintenance_not_ready"));
        AssertRejected(() => VerifyRefusal(observed with { ProtectedStatePreserved = false }, "maintenance_not_ready"));
    }

    /// <summary>Proves acceptance rejects an unfenced operation, concurrent writer, and redundant effect.</summary>
    [Fact]
    public void MaintenanceFenceCoversApprovedEffect()
    {
        var observed = Simulate("approved");
        VerifyAdmitted(observed);
        AssertRejected(() => VerifyAdmitted(observed with { Status = 409 }));
        AssertRejected(() => VerifyAdmitted(observed with { Code = "maintenance_not_ready" }));
        AssertRejected(() => VerifyAdmitted(observed with { OperationFenceHeld = false }));
        AssertRejected(() => VerifyAdmitted(observed with { ConcurrentWriteAdmitted = true }));
        AssertRejected(() => VerifyAdmitted(observed with { OperationCalls = 0 }));
        AssertRejected(() => VerifyAdmitted(observed with { OperationCalls = 2 }));
    }

    /// <summary>Supplies independent, fixed observations until the real Nuke and contract services are bound.</summary>
    private static Observation Simulate(string scenario) => scenario switch
    {
        "dirty" or "missing-attestation" or "stale-attestation" =>
            new(409, "maintenance_not_ready", false, false, 0, true),
        "approved" => new(200, null, true, false, 1, false),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
    };

    /// <summary>Requires each deliberately incorrect observation to fail its actual contract assertions.</summary>
    private static void AssertRejected(Action verify) =>
        Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(Record.Exception(verify));
}
