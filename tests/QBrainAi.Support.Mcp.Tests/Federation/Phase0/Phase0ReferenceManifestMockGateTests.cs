using System.Text.Json.Nodes;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Complete valid manifest gate plus single-field and whole-inventory rejection controls.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-004 B2-B4; FR-MCP-182 ac-LegacyIdsRemainValid;
/// FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch; TR-MCP-FEDERATION-009/011; TEST-MCP-230/232.
/// These are design/mock observations, not database routing, SQL enforcement or migration acceptance.</remarks>
public sealed class Phase0ReferenceManifestMockGateTests
{
    /// <summary>Runs the full 88-entity,1079-property,126-relationship fixture through all adapter checkpoints.</summary>
    [Fact]
    public void CompleteManifestAndReviewedGraphPass() => Phase0ReferenceManifestContract.AssertComplete(new ScriptedProbe());

    /// <summary>Proves the wrong-project assertion admits only the expected refusal with an unchanged reopened graph.</summary>
    /// <remarks>2026-11-24: TASK-FEDPH0-004 B3; FR-MCP-182 ac-LegacyIdsRemainValid;
    /// TR-MCP-FEDERATION-009/011; TEST-MCP-230/232. Test acceptance, unrelated errors and writes after refusal.</remarks>
    /// <param name="mappingOutcome">The scripted return or exception at the actual mapping checkpoint.</param>
    /// <param name="reopenedFault">An unexpected write exposed by the reopened read.</param>
    [Theory]
    [InlineData("scope-refusal", "")]
    [InlineData("accepted", "")]
    [InlineData("unrelated-error", "")]
    [InlineData("unsupported", "")]
    [InlineData("scope-refusal", "source")]
    [InlineData("scope-refusal", "target-inserted")]
    public void WrongProjectMappingProofDiscriminates(string mappingOutcome, string reopenedFault)
    {
        var probe = new ScriptedProbe(reopenedFault.Length == 0 ? -1 : 3, reopenedFault, mappingOutcome);
        var failure = Record.Exception(() => Phase0ReferenceManifestContract.AssertWrongProjectRejected(probe));
        Assert.True(probe.MappingAttempted);
        Assert.Equal(mappingOutcome == "scope-refusal", probe.Reopened);
        Assert.Equal(reopenedFault.Length > 0, probe.Injected);
        if (mappingOutcome == "scope-refusal" && reopenedFault.Length == 0)
            Assert.Null(failure);
        else
            Assert.IsAssignableFrom<XunitException>(failure);
    }

    /// <summary>Enumerates independently discriminated entries, including each classified property and ordered relationship cell.</summary>
    /// <returns>Every entry field, with complete references and topology included.</returns>
    public static IEnumerable<object[]> EntryFields()
    {
        var fixture = Phase0ReferenceManifestContract.Fixture();
        foreach (var area in new[] { "entities", "relationships" })
        {
            var entries = fixture["manifest"]![area]!.AsArray();
            for (var index = 0; index < entries.Count; index++)
            {
                foreach (var key in entries[index]!.AsObject().Select(pair => pair.Key).Where(key => key != "properties"))
                    yield return [area, index, -1, key];
                if (area == "entities")
                {
                    var properties = entries[index]!["properties"]!.AsArray();
                    for (var property = 0; property < properties.Count; property++)
                        foreach (var key in properties[property]!.AsObject().Select(pair => pair.Key)) yield return [area, index, property, key];
                }
            }
        }
        var references = fixture["after"]!["references"]!.AsArray();
        for (var index = 0; index < references.Count; index++)
            foreach (var key in references[index]!.AsObject().Select(pair => pair.Key)) yield return ["references", index, -1, key];
        foreach (var key in fixture["manifest"]!["topology"]!.AsObject().Select(pair => pair.Key)) yield return ["topology", 0, -1, key];
    }

    /// <summary>Mutates one exact entry field and runs the same assertion called by the full observation contract.</summary>
    /// <param name="area">Pinned inventory.</param><param name="index">Exact entry.</param><param name="property">Optional property index.</param>
    /// <param name="field">Single deliberately wrong observation.</param>
    [Theory]
    [MemberData(nameof(EntryFields))]
    public void WrongEntryFieldIsRejected(string area, int index, int property, string field)
    {
        var fixture = Phase0ReferenceManifestContract.Fixture();
        var expected = area switch
        {
            "references" => fixture["after"]!["references"]![index]!,
            "topology" => fixture["manifest"]!["topology"]!,
            _ => property < 0 ? fixture["manifest"]![area]![index]! : fixture["manifest"]![area]![index]!["properties"]![property]!
        };
        var actual = expected.DeepClone().AsObject();
        actual[field] = actual[field] is null ? JsonValue.Create("wrong") : null;
        Assert.IsAssignableFrom<XunitException>(Record.Exception(() => Phase0ReferenceManifestContract.AssertObservation(expected, actual)));
    }

    /// <summary>Enumerates full-seam omissions, extras, duplicates, ordered vectors, history and source/effect failures.</summary>
    /// <returns>One full adapter-bound fault per checkpoint.</returns>
    public static IEnumerable<object[]> WrongSnapshots()
    {
        for (var checkpoint = 0; checkpoint < 5; checkpoint++)
        {
            yield return [checkpoint, "missing"];
            foreach (var fault in checkpoint is 0 or 3 ? new[] { "entity-missing", "property-missing", "relation-missing", "relation-extra", "relation-duplicate", "vector-order", "topology" } :
                new[] { "reference-missing", "reference-extra", "reference-duplicate", "typed-key", "target", "history", "source", "other", "fk", "join", "transaction" })
                yield return [checkpoint, fault];
        }
    }

    /// <summary>Requires the intended complete-read mutation to execute and fail a shared xUnit assertion.</summary>
    /// <param name="checkpoint">Actual adapter read position.</param><param name="fault">Single fault.</param>
    [Theory]
    [MemberData(nameof(WrongSnapshots))]
    public void WrongSnapshotIsRejected(int checkpoint, string fault)
    {
        var probe = new ScriptedProbe(checkpoint, fault);
        var failure = Record.Exception(() => Phase0ReferenceManifestContract.AssertComplete(probe));
        Assert.True(probe.Injected);
        Assert.IsAssignableFrom<XunitException>(failure);
    }

    /// <summary>Finite independent observation script, with no import algorithm, SQL, context or native implementation.</summary>
    private sealed class ScriptedProbe(int faultCheckpoint = -1, string fault = "", string? mappingOutcome = null)
        : IPhase0ReferenceManifestProbe
    {
        private JsonObject script = null!;
        private int checkpoint;
        private bool applied;
        /// <summary>Whether the exact requested fault reached its intended read.</summary>
        internal bool Injected { get; private set; }
        /// <summary>Whether the shared assertion reached the scripted mapping checkpoint.</summary>
        internal bool MappingAttempted { get; private set; }
        /// <summary>Whether the shared assertion reopened the scripted stores.</summary>
        internal bool Reopened { get; private set; }
        /// <inheritdoc/>
        public void Prepare(JsonObject source, JsonArray reviewedParents)
        {
            script = Phase0ReferenceManifestContract.Fixture();
            Phase0ReferenceManifestContract.AssertObservation(script["source"]!, source);
            if (mappingOutcome is not null)
                script["parents"]![0]!["parent"]!["projectId"] = "OtherProject";
            Phase0ReferenceManifestContract.AssertObservation(script["parents"]!, reviewedParents);
            checkpoint = 0;
            applied = false;
            MappingAttempted = false;
            Reopened = false;
        }
        /// <inheritdoc/>
        public JsonObject? ReadManifest() => Observe(script["manifest"]!.DeepClone().AsObject());
        /// <inheritdoc/>
        public void ApplyReviewedMapping()
        {
            Assert.Equal(2, checkpoint);
            MappingAttempted = true;
            switch (mappingOutcome)
            {
                case "scope-refusal":
                    throw new InvalidOperationException("The reviewed parent's keys or scope do not match the source reference.");
                case "unrelated-error":
                    throw new InvalidOperationException("Task004 fixture row missing from parent.");
                case "unsupported":
                    throw new NotSupportedException("Unsupported fixture operation.");
            }

            applied = true;
        }
        /// <inheritdoc/>
        public JsonObject? ReadReferences() => Observe(script[applied ? "after" : "before"]!.DeepClone().AsObject());
        /// <inheritdoc/>
        public void Reopen()
        {
            Assert.Equal(mappingOutcome == "scope-refusal" ? 2 : 3, checkpoint);
            Assert.Equal(mappingOutcome != "scope-refusal", applied);
            Reopened = true;
        }
        /// <summary>Mutates one complete observation while retaining all unrelated fields.</summary>
        private JsonObject? Observe(JsonObject actual)
        {
            if (checkpoint >= 3) Assert.True(Reopened);
            var current = checkpoint++;
            if (current != faultCheckpoint) return actual;
            Injected = true;
            if (fault == "missing") return null;
            switch (fault)
            {
                case "entity-missing": actual["entities"]!.AsArray().RemoveAt(0); break;
                case "property-missing": actual["entities"]![0]!["properties"]!.AsArray().RemoveAt(0); break;
                case "relation-missing": actual["relationships"]!.AsArray().RemoveAt(0); break;
                case "relation-extra": actual["relationships"]!.AsArray().Add(new JsonObject { ["extra"] = true }); break;
                case "relation-duplicate": actual["relationships"]!.AsArray().Add(actual["relationships"]![0]!.DeepClone()); break;
                case "vector-order":
                    var composite = actual["relationships"]!.AsArray().First(item => item!["dependentProperties"]!.AsArray().Count > 1)!;
                    var vector = composite["dependentProperties"]!.AsArray();
                    var first = vector[0]!.DeepClone(); vector[0] = vector[1]!.DeepClone(); vector[1] = first; break;
                case "topology": actual["topology"]!["crossStore"] = "cross-database FK"; break;
                case "reference-missing": actual["references"]!.AsArray().RemoveAt(0); break;
                case "reference-extra": actual["references"]!.AsArray().Add(new JsonObject { ["extra"] = true }); break;
                case "reference-duplicate": actual["references"]!.AsArray().Add(actual["references"]![0]!.DeepClone()); break;
                case "typed-key": actual["references"]![0]!["sourceTypedValues"]![0]!["value"] = "7"; break;
                case "target": actual["references"]![0]!["target"] = null; break;
                case "target-inserted": actual["references"] = new JsonArray(script["after"]!["references"]![0]!.DeepClone()); break;
                case "history": actual["history"]!["commit"] = "rewritten"; break;
                case "source": actual["sourceFingerprint"] = "mutated"; break;
                case "other": actual["unrelatedProjectFingerprint"] = "mutated"; break;
                case "fk": actual["crossDatabaseForeignKeys"] = 1; break;
                case "join": actual["crossDatabaseJoins"] = 1; break;
                case "transaction": actual["distributedTransactions"] = 1; break;
                default: throw new InvalidOperationException(fault);
            }
            return actual;
        }
    }
}
