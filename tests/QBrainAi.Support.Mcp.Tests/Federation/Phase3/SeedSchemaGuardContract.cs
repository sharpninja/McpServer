namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Observed journal, source and Dolt state after an incompatible target schema is refused.</summary>
/// <param name="ErrorCode">Reported stable application error.</param>
/// <param name="HeadBefore">Original target branch head.</param>
/// <param name="HeadAfter">Branch head after rejection.</param>
/// <param name="AttemptState">Migration journal state after rejection.</param>
/// <param name="VerifiedHead">Any verified head recorded in the journal.</param>
/// <param name="SourceFingerprintBefore">Original frozen source file hash.</param>
/// <param name="SourceFingerprintAfter">Frozen source file hash after rejection.</param>
/// <param name="CopiedRows">Physical target project row count after rejection.</param>
/// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal sealed record SeedSchemaRefusal(string ErrorCode, string HeadBefore, string HeadAfter, string AttemptState,
    string? VerifiedHead, string SourceFingerprintBefore, string SourceFingerprintAfter, int CopiedRows);

/// <summary>Requires a schema refusal to preserve the frozen source, copied rows and pre-C0 state.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-FailedVerifyCannotCutover; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal static class SeedSchemaGuardContract
{
    /// <summary>Checks the observable state at every step that could authorize cutover.</summary>
    /// <param name="observed">Independently measured result of the failed verification.</param>
    internal static void AssertRefused(SeedSchemaRefusal observed)
    {
        Assert.Equal("incompatible_schema", observed.ErrorCode);
        Assert.Equal(observed.HeadBefore, observed.HeadAfter);
        Assert.Equal("copied", observed.AttemptState);
        Assert.Null(observed.VerifiedHead);
        Assert.Equal(observed.SourceFingerprintBefore, observed.SourceFingerprintAfter);
        Assert.Equal(1, observed.CopiedRows);
    }
}