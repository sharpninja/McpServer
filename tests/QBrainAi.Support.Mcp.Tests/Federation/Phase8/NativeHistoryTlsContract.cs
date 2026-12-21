using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Defines the observation contract for native history certificate refusal.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan.</remarks>
internal static class NativeHistoryTlsContract
{
    /// <summary>Checks native history transport observations against the certificate failure contract.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan.</remarks>
    internal static void AssertRefusal(string fault, Readback observation)
    {
        Assert.Equal(fault, observation.Defect);
        Assert.Equal("tls_peer_untrusted", observation.Error);
        Assert.Equal(1, observation.RequestsBefore);
        Assert.True(observation.RefusedHandshakes > 0);
        Assert.Equal(observation.RequestsBefore, observation.RequestsAfter);
        Assert.Equal(0, observation.BearerSends);
    }

    /// <summary>Records the calibrated endpoint and the native client's certificate refusal without recording the bearer.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-006, TEST-MCP-233 ac-Phase8NativeRemoteRejectsWrongPinAndSan.</remarks>
    internal sealed record Readback(string Defect, int RequestsBefore, int RefusedHandshakes,
        int RequestsAfter, int BearerSends, string Error);
}
