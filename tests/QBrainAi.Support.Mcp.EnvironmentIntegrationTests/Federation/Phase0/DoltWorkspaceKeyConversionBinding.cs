using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using QBrainAi.Support.Mcp.Storage.Entities;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Runs the original workspace-key semantics through the actual candidate context and native store.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
public sealed partial class DoltProviderCompatibilityTests
{
    /// <summary>Checks the independently pinned inventory and value semantics of every actual workspace-key converter.</summary>
    [Fact]
    public void PreservesAllHistoricalWorkspaceKeyConversions()
    {
        using var probe = new Phase0Task002FullModelProbe(Phase0Task002SchemaFixture.Load(), NativeOutput);
        Phase0WorkspaceKeyConversionContract.AssertConversions(probe, Phase0Task002SchemaFixture.LoadOriginal());
    }

    /// <summary>Exercises a tracked actor insertion and captured LINQ parameter against its canonical stored key.</summary>
    [Fact]
    public void PersistsAndQueriesCanonicalWorkspaceKeys()
    {
        using var probe = new Phase0Task002FullModelProbe(Phase0Task002SchemaFixture.Load(), NativeOutput);
        Phase0WorkspaceKeyConversionContract.AssertWriteAndQueries(probe);
    }
}

/// <summary>Observes EF metadata directly and reads the persisted canonical actor key on a separate native connection.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-DoltBaselineAndUpgrade; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal sealed partial class Phase0Task002FullModelProbe : IPhase0WorkspaceKeyConversionProbe
{
    /// <inheritdoc/>
    public IReadOnlyList<Phase0WorkspaceKeyConversionObservation> ReadConversions(string raw, string canonical, string opaque, string blank, string foreign)
    {
        var suffix = store.Create();
        using var context = OpenCandidateContext(suffix);
        var model = context.GetService<IDesignTimeModel>().Model;
        var observed = model.GetEntityTypes().SelectMany(entity => entity.GetDeclaredProperties())
            .Where(property => property.ClrType == typeof(string) && property.GetValueConverter() is not null)
            .Select(property =>
            {
                var converter = property.GetValueConverter()!;
                var comparer = property.GetValueComparer();
                return new Phase0WorkspaceKeyConversionObservation(property.DeclaringType.ClrType.Name, property.Name,
                    converter.ProviderClrType.FullName!,
                    (string)converter.ConvertToProvider(raw)!, (string)converter.ConvertFromProvider(canonical)!,
                    (string)converter.ConvertFromProvider(raw)!, (string)converter.ConvertToProvider(opaque)!,
                    (string)converter.ConvertToProvider(blank)!, comparer.Equals(raw, canonical),
                    comparer.GetHashCode(raw) == comparer.GetHashCode(canonical), !comparer.Equals(raw, foreign),
                    (string)comparer.Snapshot(raw)!);
            }).ToArray();
        NativeWorkspaceKeyObservation(observed);
        return observed;
    }

    /// <inheritdoc/>
    public Phase0WorkspaceKeyBehavior ObserveWriteAndQueries(string raw, string canonical, string foreign, string actor)
    {
        var suffix = store.Create();
        var workspaces = DesiredTable("Workspaces");
        var actors = DesiredTable("Actors");
        var audit = DesiredTable("DataAuditLogs");
        using (var create = store.Native.OpenDolt(suffix))
        {
            ApplyTable(create, workspaces);
            ApplyTable(create, actors);
            ApplyTable(create, audit);
            ApplyForeignKeys(create, actors);
            ApplyForeignKeys(create, audit);
            InsertCandidateRow(create, workspaces, new() { ["WorkspaceId"] = canonical, ["WorkspacePath"] = canonical });
        }

        var row = new ActorEntity { WorkspaceId = raw, Name = actor, Type = "Primary" };
        int affected;
        using (var writer = OpenCandidateContext(suffix))
        {
            writer.Actors.Add(row);
            affected = writer.SaveChanges();
        }

        using var reopened = store.Native.OpenDolt(suffix);
        var storedPath = Assert.Single(Read(reopened, "SELECT WorkspaceId FROM Actors WHERE ActorId = @p0",
            result => result.GetString(0), row.ActorId));
        var auditPaths = Read(reopened, "SELECT WorkspaceId FROM DataAuditLogs WHERE EntityKind = @p0 AND Action = @p1",
            result => result.GetString(0), nameof(ActorEntity), "create");
        Assert.Equal(canonical, Assert.Single(auditPaths));

        using var reader = OpenCandidateContext(suffix);
        var rows = reader.Actors.IgnoreQueryFilters().AsNoTracking();
        string[] Query(string parameter) => rows.Where(item => item.WorkspaceId == parameter).Select(item => item.Name).ToArray();
        var observed = new Phase0WorkspaceKeyBehavior(storedPath, Assert.Single(Query(raw)), Assert.Single(Query(canonical)),
            Query(foreign).Length, affected, auditPaths.Count);
        NativeWorkspaceKeyObservation(observed);
        return observed;
    }

    /// <summary>Preserves exact native observations in the class's raw TRX.</summary>
    private void NativeWorkspaceKeyObservation<T>(T value) => output.WriteLine(JsonSerializer.Serialize(value));
}