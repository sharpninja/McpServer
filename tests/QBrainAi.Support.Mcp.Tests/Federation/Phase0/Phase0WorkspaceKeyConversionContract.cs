using System.Text.Json.Nodes;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>One actual workspace-key converter and comparer observation for its declared entity property.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Preserves FR-MCP-PATHNORM-001 and TR-MCP-PATHNORM-001.</remarks>
internal sealed record Phase0WorkspaceKeyConversionObservation(string Entity, string Property, string ProviderClrType,
    string NormalizedWrite, string CanonicalRead, string RawRead, string OpaqueWrite, string BlankWrite,
    bool EquivalentPath, bool EquivalentHash, bool DistinctPath, string Snapshot);

/// <summary>Independent native stored row and query observations from the same workspace-key contract.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal sealed record Phase0WorkspaceKeyBehavior(string StoredPath, string RawQueryActor, string CanonicalQueryActor,
    int ForeignQueryMatches, int AffectedEntries, int CanonicalAuditRows);

/// <summary>Observes actual provider metadata and native workspace-key write and query behavior.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal interface IPhase0WorkspaceKeyConversionProbe
{
    /// <summary>Returns every configured string-to-string conversion and comparer observation.</summary>
    IReadOnlyList<Phase0WorkspaceKeyConversionObservation> ReadConversions(string raw, string canonical, string opaque, string blank, string foreign);

    /// <summary>Writes a tracked actor and reads it using independent raw SQL and raw/canonical/foreign EF query parameters.</summary>
    Phase0WorkspaceKeyBehavior ObserveWriteAndQueries(string raw, string canonical, string foreign, string actor);
}

/// <summary>Checks the exact persisted lexical workspace-key behavior that predates the original snapshot.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Original pinned metadata plus WorkspaceKeyConversion.cs independently define the affected property set.</remarks>
internal static class Phase0WorkspaceKeyConversionContract
{
    private const string Raw = @"Q:\Phase0\Atlas";
    private const string Canonical = "Q:/Phase0/Atlas";
    private const string Opaque = "東京 ";
    private const string Blank = " \t";
    private const string Foreign = "Q:/Phase0/Other";
    private const string Actor = "fixture-actor";
    internal const string ConversionName = "WorkspaceKeyCanonical";

    /// <summary>Enumerates directly configured properties and the independently pinned inherited foreign-key property.</summary>
    internal static (string Entity, string Property)[] ExpectedProperties(JsonObject original)
    {
        var keys = original["logicalModel"]!["entities"]!.AsArray()
            .SelectMany(entity => entity!["properties"]!.AsArray()
                .Where(property => property!["clrType"]!.GetValue<string>() == "System.String"
                    && property["name"]!.GetValue<string>() is "WorkspaceId" or "OwnerWorkspaceId" or "WorkspacePath")
                .Select(property => (Entity: entity["name"]!.GetValue<string>(), Property: property!["name"]!.GetValue<string>())))
            .ToArray();
        Assert.Equal(69, keys.Length);
        Assert.Equal(63, keys.Count(key => key.Property == "WorkspaceId"));
        Assert.Equal(5, keys.Count(key => key.Property == "WorkspacePath"));
        Assert.Single(keys, key => key.Property == "OwnerWorkspaceId");
        var federationWorkspace = Assert.Single(original["logicalModel"]!["entities"]!.AsArray(),
            entity => entity!["name"]!.GetValue<string>() == "FederationWorkspaceEntity")!;
        Assert.Single(federationWorkspace["foreignKeys"]!.AsArray(), key =>
            key!["principal"]!.GetValue<string>() == "WorkspaceEntity"
            && key["principalProperties"]!.AsArray().Select(property => property!.GetValue<string>()).SequenceEqual(["WorkspaceId"])
            && key["dependentProperties"]!.AsArray().Select(property => property!.GetValue<string>()).SequenceEqual(["CanonicalWorkspaceId"]));
        Assert.Single(federationWorkspace["properties"]!.AsArray(), property =>
            property!["name"]!.GetValue<string>() == "CanonicalWorkspaceId"
            && property["clrType"]!.GetValue<string>() == "System.String");
        Assert.Contains(("WorkspaceEntity", "WorkspaceId"), keys);
        // EF Core 10 resolves the converter and comparer from the FK principal (Property.cs, GetConversion/GetValueComparer).
        // https://github.com/dotnet/efcore/blob/v10.0.0/src/EFCore/Metadata/Internal/Property.cs#L785
        return [.. keys, ("FederationWorkspaceEntity", "CanonicalWorkspaceId")];
    }

    /// <summary>Discriminates every converter slot and its actual write, read and comparer semantics.</summary>
    internal static void AssertConversions(IPhase0WorkspaceKeyConversionProbe probe, JsonObject original)
    {
        var expected = ExpectedProperties(original);
        var actual = probe.ReadConversions(Raw, Canonical, Opaque, Blank, Foreign);
        Assert.Equal(expected.Length, actual.Count);
        foreach (var key in expected)
        {
            var observed = Assert.Single(actual, row => (row.Entity, row.Property) == key);
            Assert.Equal(new Phase0WorkspaceKeyConversionObservation(key.Entity, key.Property, "System.String",
                Canonical, Canonical, Raw, Opaque, "", true, true, true, Raw), observed);
        }
    }

    /// <summary>Checks the actual durable canonical value and consistent query matching for both path spellings.</summary>
    internal static void AssertWriteAndQueries(IPhase0WorkspaceKeyConversionProbe probe)
        => Assert.Equal(new Phase0WorkspaceKeyBehavior(Canonical, Actor, Actor, 0, 2, 1),
            probe.ObserveWriteAndQueries(Raw, Canonical, Foreign, Actor));
}
