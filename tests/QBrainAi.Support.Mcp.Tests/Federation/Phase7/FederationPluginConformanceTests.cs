namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Validates the required plugin diagnostics and effects using one shared conformance contract.</summary>
/// <remarks>2026-12-10, TASK-FEDPH7-003. FR-MCP-176 ac-PluginEnrollmentDiagnostics, FR-MCP-182 ac-PluginIdentityDiagnostics,
/// FR-MCP-185 ac-PluginLeastPrivilegeDenial, FR-MCP-181 ac-PluginRecoveryControls, FR-MCP-188 ac-PluginEffectBoundary,
/// and FR-MCP-189 ac-PluginEditingOwnership. TEST-MCP-224/229/230/233/236/237.</remarks>
public sealed class FederationPluginConformanceTests
{
    /// <summary>Verifies each approved scenario through the same conformance assertions.</summary>
    [Theory]
    [InlineData("enrollment")]
    [InlineData("identity")]
    [InlineData("privilege")]
    [InlineData("recovery")]
    [InlineData("effects")]
    [InlineData("ownership")]
    public Task PluginReportsRequiredOutcomes(string scenario) =>
        VerifyAsync(scenario, new ScriptedPlugin());

    /// <summary>Rejects unsafe side effects, understated diagnostics and lost identity or status evidence.</summary>
    [Theory]
    [InlineData("enrollment", "wrong-project")]
    [InlineData("enrollment", "wrong-diagnostic")]
    [InlineData("enrollment", "missing-remediation")]
    [InlineData("enrollment", "overwritten")]
    [InlineData("identity", "missing-origin")]
    [InlineData("identity", "missing-provisional")]
    [InlineData("identity", "no-similarity")]
    [InlineData("identity", "reservation-lost")]
    [InlineData("identity", "alias-mutated")]
    [InlineData("privilege", "publish-exposed")]
    [InlineData("privilege", "wrong-diagnostic")]
    [InlineData("privilege", "fallback-dispatch")]
    [InlineData("privilege", "head-moved")]
    [InlineData("recovery", "head-hidden")]
    [InlineData("recovery", "receipt-changed")]
    [InlineData("recovery", "cancel-not-durable")]
    [InlineData("recovery", "false-rollback")]
    [InlineData("recovery", "new-commit")]
    [InlineData("effects", "missing-data-label")]
    [InlineData("effects", "wrong-data-head")]
    [InlineData("effects", "external-dispatched")]
    [InlineData("effects", "authorization-skipped")]
    [InlineData("effects", "receipt-reused")]
    [InlineData("ownership", "wrong-owner")]
    [InlineData("ownership", "wrong-diagnostic")]
    [InlineData("ownership", "feature-blocked")]
    [InlineData("ownership", "draft-lost")]
    [InlineData("ownership", "takeover-without-approval")]
    public Task IncorrectPluginOutcomeIsRejected(string scenario, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyAsync(scenario, new ScriptedPlugin(fault)));

    private static async Task VerifyAsync(string scenario, IPluginProbe probe)
    {
        switch (scenario)
        {
            case "enrollment":
                var enrollment = await probe.EnrollAsync("Atlas", "main", destinationHasRows: true).ConfigureAwait(true);
                Assert.Equal("Atlas", enrollment.Project);
                Assert.Equal("main", enrollment.Branch);
                Assert.Equal(409, enrollment.Status);
                Assert.Equal("target_not_empty", enrollment.Diagnostic);
                Assert.False(string.IsNullOrWhiteSpace(enrollment.Remediation));
                Assert.Equal(0, enrollment.DataOverwrites);
                return;

            case "identity":
                var identity = await probe.InspectIdentityAsync("LAB:TODO-7", "LEGION:TODO-91").ConfigureAwait(true);
                Assert.Equal(new[] { "LAB:TODO-7", "LEGION:TODO-91" }, identity.Origins.Order(StringComparer.Ordinal));
                Assert.Equal("canonical-7", identity.CanonicalId);
                Assert.Equal("provisional-91", identity.ProvisionalId);
                Assert.Equal("matching title in independent origins", identity.Similarity);
                Assert.Equal("reserved", identity.Reservation);
                Assert.Equal(0, identity.RowOrAliasWrites);
                return;

            case "privilege":
                var publication = await probe.RequestPublicationAsync("Atlas", "main", "Atlas.read").ConfigureAwait(true);
                Assert.Contains("read", publication.Capabilities);
                Assert.DoesNotContain("publish", publication.Capabilities);
                Assert.Equal(403, publication.Status);
                Assert.Equal("unauthorized_project", publication.Diagnostic);
                Assert.Equal("A1", publication.Head);
                Assert.Equal(0, publication.SqlOrCliFallbacks);
                return;

            case "recovery":
                var recovery = await probe.ResumeThenCancelAsync("R1", "A1", "receipt-1").ConfigureAwait(true);
                Assert.Equal("A1", recovery.PublishedHead);
                Assert.Equal("receipt-1", recovery.PublishedReceipt);
                Assert.True(recovery.RemainingWorkCancellationDurable);
                Assert.False(recovery.PublishedHistoryRolledBack);
                Assert.Equal(0, recovery.NewCommits);
                return;

            case "effects":
                var effect = await probe.ReceiveThenRequestExternalActionAsync("A1", "external-1").ConfigureAwait(true);
                Assert.Equal("data_received", effect.SyncOutcome);
                Assert.Equal("A1", effect.DataReceivedHead);
                Assert.Equal(0, effect.DispatchesOnImport);
                Assert.True(effect.ExplicitAuthorizationVerified);
                Assert.Equal("external-1", effect.ExternalReceipt);
                Assert.NotEqual(effect.ImportReceipt, effect.ExternalReceipt);
                return;

            case "ownership":
                var edit = await probe.RequestOccupiedBranchAsync("agent2", "Atlas", "main", "feature").ConfigureAwait(true);
                Assert.Equal("agent1", edit.CurrentOwner);
                Assert.Equal("main", edit.OccupiedBranch);
                Assert.Equal(409, edit.Status);
                Assert.Equal("branch_busy", edit.Diagnostic);
                Assert.Equal("feature", edit.AvailableBranch);
                Assert.True(edit.TakeoverRequiresAuthorization);
                Assert.Equal("draft", edit.MainDraftTitle);
                Assert.Equal(0, edit.MainCommitsOrDiscards);
                return;

            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }

    /// <summary>Exercises a first-party wrapper and observes its displayed results and durable side effects.</summary>
    private interface IPluginProbe
    {
        Task<EnrollmentObservation> EnrollAsync(string project, string branch, bool destinationHasRows);

        Task<IdentityObservation> InspectIdentityAsync(string firstOrigin, string secondOrigin);

        Task<PrivilegeObservation> RequestPublicationAsync(string project, string branch, string grant);

        Task<RecoveryObservation> ResumeThenCancelAsync(string requestId, string acceptedHead, string receipt);

        Task<EffectObservation> ReceiveThenRequestExternalActionAsync(string incomingHead, string externalRequestId);

        Task<OwnershipObservation> RequestOccupiedBranchAsync(string actor, string project, string branch, string alternative);
    }

    private sealed record EnrollmentObservation(string Project, string Branch, int Status, string Diagnostic,
        string Remediation, int DataOverwrites);

    private sealed record IdentityObservation(IReadOnlyList<string> Origins, string CanonicalId, string ProvisionalId,
        string Similarity, string Reservation, int RowOrAliasWrites);

    private sealed record PrivilegeObservation(IReadOnlyList<string> Capabilities, int Status, string Diagnostic,
        string Head, int SqlOrCliFallbacks);

    private sealed record RecoveryObservation(string PublishedHead, string PublishedReceipt, bool RemainingWorkCancellationDurable,
        bool PublishedHistoryRolledBack, int NewCommits);

    /// <summary>Separates the displayed incoming result from an explicitly authorized external command.</summary>
    /// <remarks>2026-12-17: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.
    /// Requires a data-received label bound to the applied head and rejects a substituted head or missing label.</remarks>
    private sealed record EffectObservation(string? SyncOutcome, string DataReceivedHead, int DispatchesOnImport, bool ExplicitAuthorizationVerified,
        string ImportReceipt, string ExternalReceipt);

    private sealed record OwnershipObservation(string CurrentOwner, string OccupiedBranch, int Status, string Diagnostic,
        string AvailableBranch, bool TakeoverRequiresAuthorization, string MainDraftTitle, int MainCommitsOrDiscards);

    /// <summary>Supplies observation-only fixtures for the same assertions later used by the installed wrappers.</summary>
    private sealed class ScriptedPlugin(string? fault = null) : IPluginProbe
    {
        public Task<EnrollmentObservation> EnrollAsync(string project, string branch, bool destinationHasRows)
        {
            Assert.Equal("Atlas", project);
            Assert.Equal("main", branch);
            Assert.True(destinationHasRows);
            return Task.FromResult(new EnrollmentObservation(fault == "wrong-project" ? "Borealis" : "Atlas",
                "main", 409, fault == "wrong-diagnostic" ? "branch_busy" : "target_not_empty",
                fault == "missing-remediation" ? "" : "Choose an empty destination.", fault == "overwritten" ? 1 : 0));
        }

        public Task<IdentityObservation> InspectIdentityAsync(string firstOrigin, string secondOrigin)
        {
            Assert.Equal("LAB:TODO-7", firstOrigin);
            Assert.Equal("LEGION:TODO-91", secondOrigin);
            return Task.FromResult(new IdentityObservation(
                fault == "missing-origin" ? ["LAB:TODO-7"] : ["LAB:TODO-7", "LEGION:TODO-91"],
                "canonical-7", fault == "missing-provisional" ? "" : "provisional-91",
                fault == "no-similarity" ? "" : "matching title in independent origins",
                fault == "reservation-lost" ? "" : "reserved", fault == "alias-mutated" ? 1 : 0));
        }

        public Task<PrivilegeObservation> RequestPublicationAsync(string project, string branch, string grant)
        {
            Assert.Equal("Atlas", project);
            Assert.Equal("main", branch);
            Assert.Equal("Atlas.read", grant);
            return Task.FromResult(new PrivilegeObservation(fault == "publish-exposed" ? ["read", "publish"] : ["read"],
                403, fault == "wrong-diagnostic" ? "forbidden" : "unauthorized_project",
                fault == "head-moved" ? "A2" : "A1", fault == "fallback-dispatch" ? 1 : 0));
        }

        public Task<RecoveryObservation> ResumeThenCancelAsync(string requestId, string acceptedHead, string receipt)
        {
            Assert.Equal("R1", requestId);
            Assert.Equal("A1", acceptedHead);
            Assert.Equal("receipt-1", receipt);
            return Task.FromResult(new RecoveryObservation(fault == "head-hidden" ? "" : "A1",
                fault == "receipt-changed" ? "receipt-2" : "receipt-1", fault != "cancel-not-durable",
                fault == "false-rollback", fault == "new-commit" ? 1 : 0));
        }

        public Task<EffectObservation> ReceiveThenRequestExternalActionAsync(string incomingHead, string externalRequestId)
        {
            Assert.Equal("A1", incomingHead);
            Assert.Equal("external-1", externalRequestId);
            return Task.FromResult(new EffectObservation(fault == "missing-data-label" ? null : "data_received",
                fault == "wrong-data-head" ? "A2" : "A1", fault == "external-dispatched" ? 1 : 0,
                fault != "authorization-skipped", "received-1", fault == "receipt-reused" ? "received-1" : "external-1"));
        }

        public Task<OwnershipObservation> RequestOccupiedBranchAsync(string actor, string project, string branch, string alternative)
        {
            Assert.Equal("agent2", actor);
            Assert.Equal("Atlas", project);
            Assert.Equal("main", branch);
            Assert.Equal("feature", alternative);
            return Task.FromResult(new OwnershipObservation(fault == "wrong-owner" ? "agent2" : "agent1",
                "main", 409, fault == "wrong-diagnostic" ? "lease_lost" : "branch_busy",
                fault == "feature-blocked" ? "" : "feature", fault != "takeover-without-approval",
                fault == "draft-lost" ? "" : "draft", 0));
        }
    }
}
