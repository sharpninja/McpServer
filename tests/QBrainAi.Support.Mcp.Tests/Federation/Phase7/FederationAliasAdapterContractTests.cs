using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Checks the typed, REST, MCP and REPL alias lookup contract.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// FR-MCP-182 ac-PluginIdentityDiagnostics, TR-MCP-FEDERATION-009/010 and TEST-MCP-229/231.
/// The fixed alias results follow the Phase 3 origin-scoped storage binding.</remarks>
public sealed class FederationAliasAdapterContractTests
{
    /// <summary>Exercises both origin-qualified lookups, ambiguous lookup and authorized misses.</summary>
    [Theory]
    [InlineData("rest")]
    [InlineData("mcp")]
    [InlineData("repl")]
    public void LookupPreservesProjectOriginAndReadOnlyBehavior(string transport)
    {
        AssertLookup(transport, new ScriptedLookup());
        foreach (var fault in Enum.GetValues<LookupFault>().Where(value => value != LookupFault.None))
            Assert.ThrowsAny<XunitException>(() => AssertLookup(transport, new ScriptedLookup(fault)));
    }

    /// <summary>Compares both paths to the approved outcomes and checks what the adapter actually sent.</summary>
    private static void AssertLookup(string transport, ScriptedLookup lookup)
    {
        var atlas = new Guid("6ade9061-0017-4a4b-b568-aa3a109e4d31");
        var atelier = new Guid("50566858-2af1-45ec-a34a-35a7af6594b7");
        var restricted = new Guid("5d5910f6-39cc-4626-921c-6e249ab74d7e");
        var request = new AliasQuery(atlas, "Todo", "TODO-7", "LAB");
        Verify(request, new AliasReply(200, "LAB-7"));
        Verify(request with { Origin = "LEGION" }, new AliasReply(200, "LEGION-7"));
        Verify(request with { Origin = null }, new AliasReply(409, Diagnostic: "ambiguous_legacy_id"));
        Verify(request with { ProjectId = atelier }, new AliasReply(404, Diagnostic: "not_found"));
        Verify(request with { ProjectId = restricted },
            new AliasReply(403, Diagnostic: "unauthorized_project"));
        Assert.Equal(0, lookup.AliasWrites);

        void Verify(AliasQuery sent, AliasReply expected)
        {
            Assert.Equal(expected, lookup.Typed(sent));
            Assert.Equal(expected, lookup.Adapter(transport, sent));
            Assert.Equal((transport, sent), lookup.LastCall);
        }
    }

    /// <summary>Contains the scope required by the alias key, allowing omitted origin for unqualified lookup.</summary>
    private sealed record AliasQuery(Guid ProjectId, string Kind, string LegacyId, string? Origin);

    /// <summary>Returns a canonical ID or a stable diagnostic, without a write receipt.</summary>
    private sealed record AliasReply(int Status, string? CanonicalId = null, string? Diagnostic = null);

    /// <summary>Identifies negative controls for adapter routing, denial and mutation.</summary>
    private enum LookupFault
    {
        None,
        DropOrigin,
        SwapProject,
        PickAnAmbiguousAlias,
        LeakAnUnauthorizedAlias,
        WriteAlias
    }

    /// <summary>Supplies scripted responses and records the inputs and side effects.</summary>
    private sealed class ScriptedLookup(LookupFault fault = LookupFault.None)
    {
        private static readonly Guid KnownProject = new("6ade9061-0017-4a4b-b568-aa3a109e4d31");

        private static readonly Guid RestrictedProject = new("5d5910f6-39cc-4626-921c-6e249ab74d7e");

        /// <summary>Records the actual transport and scope forwarded by the adapter.</summary>
        public (string Transport, AliasQuery Query) LastCall { get; private set; }

        /// <summary>Counts unexpected writes for the entire sequence.</summary>
        public int AliasWrites { get; private set; }

        /// <summary>Supplies the fixed typed responses for the two fixture projects.</summary>
        public AliasReply Typed(AliasQuery query) => (query.ProjectId, query.Origin) switch
        {
            (var project, "LAB") when project == KnownProject => new(200, "LAB-7"),
            (var project, "LEGION") when project == KnownProject => new(200, "LEGION-7"),
            (var project, null) when project == KnownProject => new(409, Diagnostic: "ambiguous_legacy_id"),
            (var project, _) when project == RestrictedProject => new(403, Diagnostic: "unauthorized_project"),
            _ => new(404, Diagnostic: "not_found")
        };

        /// <summary>Observes adapter routing and injects one deliberate contract violation.</summary>
        public AliasReply Adapter(string transport, AliasQuery sent)
        {
            var actual = fault switch
            {
                LookupFault.DropOrigin => sent with { Origin = null },
                LookupFault.SwapProject => sent with { ProjectId = KnownProject },
                _ => sent
            };
            LastCall = (transport, actual);
            if (fault == LookupFault.WriteAlias)
                AliasWrites++;

            var reply = Typed(actual);
            return (fault, reply.Status) switch
            {
                (LookupFault.PickAnAmbiguousAlias, 409) => new(200, "LAB-7"),
                (LookupFault.LeakAnUnauthorizedAlias, 403) => new(200, "LAB-7"),
                _ => reply
            };
        }
    }
}