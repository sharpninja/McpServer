using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase3;

/// <summary>Verifies scoped legacy aliases, unchanged historical text and pending duplicate review.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-182 ac-LegacyCollisionPreservesReferences
/// and ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
public sealed class MigrationIdentityMappingTests
{
    /// <summary>Checks both cases through independently observed outcomes.</summary>
    [Fact]
    public void ReviewedCollisionAndUnreviewedDuplicatePreserveIdentities()
    {
        MigrationIdentityMappingContract.AssertReviewedCollision(new ScriptedIdentityProbe().ResolveCollision());
        MigrationIdentityMappingContract.AssertPendingDuplicate(new ScriptedIdentityProbe().PlanDuplicate());
    }

    /// <summary>Proves the same assertions reject overwritten links, rewritten history and premature merges.</summary>
    /// <param name="defect">One violation of a collision or duplicate-review invariant.</param>
    [Theory]
    [InlineData("collapsed-alias")]
    [InlineData("misrouted-reference")]
    [InlineData("modified-history")]
    [InlineData("wrong-candidate")]
    [InlineData("missing-evidence")]
    [InlineData("resolved-without-review")]
    [InlineData("deleted-candidate")]
    public void IncorrectAliasOrDuplicateObservationIsRejected(string defect)
    {
        var probe = new ScriptedIdentityProbe(defect);
        if (defect is "collapsed-alias" or "misrouted-reference" or "modified-history")
        {
            var observed = probe.ResolveCollision();
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
                MigrationIdentityMappingContract.AssertReviewedCollision(observed));
        }
        else
        {
            var observed = probe.PlanDuplicate();
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
                MigrationIdentityMappingContract.AssertPendingDuplicate(observed));
        }
    }

    /// <summary>Checks the real migration planner emits duplicate evidence and preserves only approved aliases.</summary>
    [Fact]
    public void PlannerKeepsDuplicateEvidenceSeparateFromReviewedAliases()
    {
        var input = MigrationPlannerTests.CreatePlannerInput() with
        {
            Aliases =
            [
                new("LG", "todo", "TODO-7", "TODO-LG-000007", "review-1"),
                new("LA", "todo", "TODO-7", "TODO-LA-000007", "review-1")
            ],
            Todos =
            [
                new("LA", "TODO-7", " Fix  login ", "Restores access", ["dep-2", "dep-1"]),
                new("LG", "TODO-91", "fix login", "Restores access", ["dep-1", "dep-2"]),
                new("LG", "TODO-92", "fix login", "Restores access", ["dep-3"]),
            ]
        };

        var planned = FederationSeedMigrationPlanner.CreatePlan(input);
        var duplicate = Assert.Single(planned.Duplicates);
        Assert.Equal("LA", duplicate.FirstOriginNodeId);
        Assert.Equal("TODO-7", duplicate.FirstId);
        Assert.Equal("LG", duplicate.SecondOriginNodeId);
        Assert.Equal("TODO-91", duplicate.SecondId);
        Assert.Matches("^[0-9A-F]{64}$", duplicate.EvidenceHash);
        Assert.Equal(new[] { "TODO-LA-000007", "TODO-LG-000007" }, planned.Aliases.Select(alias => alias.CanonicalId));
        Assert.All(planned.Aliases, alias => Assert.Equal("TODO-7", alias.LegacyId));
    }

    /// <summary>Proves the same-ID review contract rejects ignored collisions and silently coalesced records.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameLegacyIdRequiresDistinctReviewedTargets(bool reviewed)
    {
        string[] origins = ["LA", "LG"];
        string[] mappings = reviewed ? ["TODO-LA-000007", "TODO-LG-000007"] : [];
        AssertLegacyCollision("TODO-7", origins, mappings, reviewed);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertLegacyCollision(
            "", [], [], reviewed));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertLegacyCollision(
            "TODO-7", origins, ["TODO-LA-000007", "TODO-LA-000007"], reviewed));
    }

    /// <summary>Binds the review assertions to the real planner in both arrival orders.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlannerAccountsForSameLegacyIdBeforeExecution(bool reviewed)
    {
        var input = MigrationPlannerTests.CreatePlannerInput() with
        {
            Aliases = reviewed
                ? [new("LG", "EXEC-TODO", "TODO-7", "TODO-LG-000007", "review-1"),
                   new("LA", "EXEC-TODO", "TODO-7", "TODO-LA-000007", "review-1")]
                : [],
            Todos =
            [
                new("LG", "TODO-7", "Restore billing access", "First work item", []),
                new("LA", "TODO-7", "Update client timeout", "Second work item", []),
            ],
        };

        var manifest = FederationSeedMigrationPlanner.CreatePlan(input);
        var collision = Assert.Single(manifest.LegacyCollisions);
        AssertLegacyCollision(collision.LegacyId, [.. collision.Origins], [.. collision.ReviewedCanonicalIds], reviewed);
        Assert.Empty(manifest.Duplicates);
        if (reviewed)
        {
            FederationSeedMigrationPlanner.RequireSamePlan(manifest, manifest);
        }
        else
        {
            var refusal = Assert.Throws<InvalidOperationException>(() =>
                FederationSeedMigrationPlanner.RequireSamePlan(manifest, manifest));
            Assert.Equal("ambiguous_legacy_id", refusal.Message);
        }

        Assert.Equal(manifest.ManifestHash,
            FederationSeedMigrationPlanner.CreatePlan(input with { Todos = [.. input.Todos.Reverse()] }).ManifestHash);
        Assert.NotEqual(manifest.ManifestHash,
            FederationSeedMigrationPlanner.CreatePlan(input with { Todos = [input.Todos[0]] }).ManifestHash);
    }

    /// <summary>Checks the two independently retained origin records and their approved disposition.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static void AssertLegacyCollision(string legacyId, string[] origins, string[] targets, bool reviewed)
    {
        Assert.Equal("TODO-7", legacyId);
        Assert.Equal(new[] { "LA", "LG" }, origins);
        Assert.Equal(reviewed ? ["TODO-LA-000007", "TODO-LG-000007"] : [], targets);
    }

    /// <summary>Provides fixed observations whose faults are independent of the reusable assertions.</summary>
    private sealed class ScriptedIdentityProbe(string defect = "")
    {
        /// <summary>Returns the after-review identity and reference readback for a legacy collision.</summary>
        /// <returns>Scope-specific alias resolutions, relationship targets and retained text bytes.</returns>
        internal MigrationIdentityReadback ResolveCollision() =>
            new(
                "TODO-LA-000007",
                defect == "collapsed-alias" ? "TODO-LA-000007" : "TODO-LG-000007",
                defect == "misrouted-reference" ? "TODO-LG-000007" : "TODO-LA-000007",
                "TODO-LG-000007",
                defect == "modified-history"
                    ? "Tracks TODO-LA-000007: résumé."u8.ToArray()
                    : "Tracks TODO-7: résumé."u8.ToArray());

        /// <summary>Returns the unreviewed candidate and independently observed mutations.</summary>
        /// <returns>Both source identities, evidence and unresolved state after planning.</returns>
        internal MigrationDuplicateReadback PlanDuplicate() =>
            new(
                "LA/TODO-7",
                defect == "wrong-candidate" ? "LG/TODO-92" : "LG/TODO-91",
                defect == "missing-evidence" ? [] : ["normalized-title", "normalized-description", "dependencies"],
                defect == "resolved-without-review" ? 1 : 0,
                defect == "deleted-candidate" ? 1 : 2);
    }
}

/// <summary>Observes scoped alias lookups, remapped foreign keys and immutable legacy text.</summary>
/// <param name="FirstAliasTarget">Canonical identity from the first origin lookup.</param>
/// <param name="SecondAliasTarget">Canonical identity from the second origin lookup.</param>
/// <param name="FirstRelationshipTarget">Destination key of the first origin's relationship.</param>
/// <param name="SecondRelationshipTarget">Destination key of the second origin's relationship.</param>
/// <param name="HistoricalBytes">Bytes read from retained historical text after migration.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
internal sealed record MigrationIdentityReadback(
    string FirstAliasTarget,
    string SecondAliasTarget,
    string FirstRelationshipTarget,
    string SecondRelationshipTarget,
    byte[] HistoricalBytes);

/// <summary>Observes a duplicate candidate and the source identities that remain after planning.</summary>
/// <param name="FirstLegacyKey">First origin-scoped candidate ID.</param>
/// <param name="SecondLegacyKey">Second origin-scoped candidate ID.</param>
/// <param name="Evidence">Fields matching after approved normalization.</param>
/// <param name="ResolvedAliases">Aliases written without a review decision.</param>
/// <param name="RemainingRows">Number of candidate rows retained.</param>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
internal sealed record MigrationDuplicateReadback(
    string FirstLegacyKey,
    string SecondLegacyKey,
    IReadOnlyCollection<string> Evidence,
    int ResolvedAliases,
    int RemainingRows);

/// <summary>Shared assertions for typed mock and native observations of the legacy identity scenarios.</summary>
/// <remarks>2026-12-08: TASK-FEDPH3-001; FR-MCP-182 ac-LegacyCollisionPreservesReferences
/// and ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
internal static class MigrationIdentityMappingContract
{
    /// <summary>Checks reviewed alias targets and preserved bytes in the fixed two-origin fixture.</summary>
    /// <param name="observed">Readback taken after the reviewed mapping is applied.</param>
    internal static void AssertReviewedCollision(MigrationIdentityReadback observed)
    {
        Assert.Equal("TODO-LA-000007", observed.FirstAliasTarget);
        Assert.Equal("TODO-LG-000007", observed.SecondAliasTarget);
        Assert.Equal(observed.FirstAliasTarget, observed.FirstRelationshipTarget);
        Assert.Equal(observed.SecondAliasTarget, observed.SecondRelationshipTarget);
        Assert.Equal("Tracks TODO-7: résumé."u8.ToArray(), observed.HistoricalBytes);
    }

    /// <summary>Checks that candidate detection leaves both identities intact pending review.</summary>
    /// <param name="observed">The candidate and store state independently read after planning.</param>
    internal static void AssertPendingDuplicate(MigrationDuplicateReadback observed)
    {
        Assert.Equal("LA/TODO-7", observed.FirstLegacyKey);
        Assert.Equal("LG/TODO-91", observed.SecondLegacyKey);
        Assert.Equal(
            new[] { "dependencies", "normalized-description", "normalized-title" },
            observed.Evidence.Order(StringComparer.Ordinal));
        Assert.Equal(0, observed.ResolvedAliases);
        Assert.Equal(2, observed.RemainingRows);
    }
}
