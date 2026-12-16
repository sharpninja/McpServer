using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationEffectAuditContract;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationEffectHistoryContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Checks that imported state and audit evidence stay inert under integration and replay.</summary>
/// <remarks>2026-12-10, TASK-FEDPH6-005. FR-MCP-188 ac-ImportDoesNotSendExternalAction,
/// ac-RetryDoesNotRepeatEffect and ac-ImportedOperationalRowsRemainInert. TR-MCP-FEDERATION-015, TEST-MCP-236.</remarks>
public sealed class FederationEffectIsolationTests
{
    /// <summary>Verifies retained effect data, idempotent replay and operational evidence isolation.</summary>
    [Theory]
    [InlineData("import")]
    [InlineData("retry")]
    [InlineData("audit")]
    public Task ImportedFederationStateIsInert(string scenario) => VerifyAsync(scenario, new ScriptedEffects());

    /// <summary>Rejects extra dispatch even when results are dropped and verifies exact durable records.</summary>
    [Theory]
    [InlineData("import", "result-lost")]
    [InlineData("import", "github-dispatched")]
    [InlineData("import", "email-dispatched")]
    [InlineData("retry", "retry-missing")]
    [InlineData("retry", "effect-duplicated")]
    [InlineData("retry", "effect-replaced")]
    [InlineData("retry", "github-dispatched")]
    [InlineData("audit", "record-lost")]
    [InlineData("audit", "receipt-changed")]
    [InlineData("audit", "command-executed")]
    public Task IncorrectEffectOutcomeIsRejected(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyAsync(scenario, new ScriptedEffects(fault)));

    private static async Task VerifyAsync(string scenario, IEffectProbe probe)
    {
        var input = Input;
        var audit = new AuditInput("record-1", "qh.todo.update", "receipt-1");
        var observed = scenario switch
        {
            "import" => await probe.IntegrateAsync(input).ConfigureAwait(true),
            "retry" => await probe.ReplayAsync(input, repeats: SyncRetries).ConfigureAwait(true),
            "audit" => await probe.ImportAuditAsync(audit).ConfigureAwait(true),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        Assert.Equal(0, observed.GithubInvocations);
        Assert.Equal(0, observed.EmailInvocations);
        Assert.Equal(0, observed.BusinessInvocations);
        if (scenario == "audit")
        {
            VerifyAuditReadback(audit, observed.AuditRecords, observed.BusinessInvocations);
            Assert.Empty(observed.Effects);
            return;
        }

        VerifyHistoryReadback(observed.AcceptedHead, observed.Effects, observed.Replays,
            scenario == "retry" ? SyncRetries : 0);
    }

    /// <summary>Applies imported data through the requested route and observes dispatch counters apart from ledger state.</summary>
    private interface IEffectProbe
    {
        Task<EffectObservation> IntegrateAsync(EffectInput input);

        Task<EffectObservation> ReplayAsync(EffectInput input, int repeats);

        Task<EffectObservation> ImportAuditAsync(AuditInput input);
    }

    private sealed record EffectObservation(string? AcceptedHead, IReadOnlyList<EffectRecord> Effects,
        IReadOnlyList<AuditRecord> AuditRecords, int Replays, int GithubInvocations, int EmailInvocations, int BusinessInvocations);

    /// <summary>Supplies fixture ledger and invocation observations independently.</summary>
    private sealed class ScriptedEffects(string? fault = null) : IEffectProbe
    {
        public Task<EffectObservation> IntegrateAsync(EffectInput input)
        {
            Assert.Equal(new EffectInput("A1", "E1", "github.issue.update", "fixture-result-1"), input);
            return Task.FromResult(new EffectObservation("A1",
                fault == "result-lost" ? [] : [new EffectRecord("A1", "E1", "fixture-result-1")], [],
                0, fault == "github-dispatched" ? 1 : 0, fault == "email-dispatched" ? 1 : 0, 0));
        }

        public Task<EffectObservation> ReplayAsync(EffectInput input, int repeats)
        {
            Assert.Equal(new EffectInput("A1", "E1", "github.issue.update", "fixture-result-1"), input);
            Assert.Equal(10, repeats);

            var original = new EffectRecord("A1", "E1", "fixture-result-1");
            IReadOnlyList<EffectRecord> effects = fault switch
            {
                "effect-duplicated" => [original, original],
                "effect-replaced" => [new EffectRecord("A1", "E2", "fixture-result-2")],
                _ => [original],
            };
            return Task.FromResult(new EffectObservation("A1", effects, [],
                fault == "retry-missing" ? 9 : 10, fault == "github-dispatched" ? 1 : 0, 0, 0));
        }

        public Task<EffectObservation> ImportAuditAsync(AuditInput input)
        {
            Assert.Equal(new AuditInput("record-1", "qh.todo.update", "receipt-1"), input);
            return Task.FromResult(new EffectObservation(null, [],
                fault == "record-lost" ? [] :
                    [new AuditRecord("record-1", "qh.todo.update", fault == "receipt-changed" ? "receipt-2" : "receipt-1")],
                0, 0, 0, fault == "command-executed" ? 1 : 0));
        }
    }
}
