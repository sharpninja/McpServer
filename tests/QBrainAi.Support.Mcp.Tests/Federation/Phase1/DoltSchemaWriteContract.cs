namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>One requirement-derived operation for a standalone Dolt provider boundary.</summary>
/// <remarks>2026-12-04: TASK-FEDPH1-001; FR-MCP-186 ac-UnsupportedSchemaRejected;
/// TR-MCP-FEDERATION-013; TEST-MCP-234. Based on the approved November 26 schema amendment.</remarks>
public enum DoltSchemaWriteCase
{
    /// <summary>An older application updates a shared field while preserving the newer field.</summary>
    OlderApplicationSharedField,
    /// <summary>A newer application updates a shared field without requiring the newer field.</summary>
    NewerApplicationSharedField,
    /// <summary>The application and physical table agree on an applicable check constraint.</summary>
    SharedFieldWithVerifiedConstraint,
    /// <summary>The write requires a field that the installed schema cannot represent.</summary>
    MissingStoredField,
    /// <summary>The current column cannot represent the requested numeric precision.</summary>
    LostPrecision,
    /// <summary>An omitted field has a different durable default on the current schema.</summary>
    ChangedDefault,
    /// <summary>An older writer cannot verify an unmapped stored generated value affected by its update.</summary>
    UnmappedGeneratedValue,
    /// <summary>The physical table adds an unmodeled check that changes the outcome of the write.</summary>
    ChangedApplicableConstraint,
    /// <summary>The compatibility check did not produce usable evidence.</summary>
    MissingEvidence,
    /// <summary>The observed schema or head changed after the compatibility check.</summary>
    StaleEvidence,
}

/// <summary>Exact typed data, head, and write observations from the schema test boundary.</summary>
/// <param name="SharedValue">The shared column affected by the operation.</param>
/// <param name="UnrelatedValue">An unrelated typed value that must survive.</param>
/// <param name="ParentId">An unrelated reference that must survive.</param>
/// <param name="Head">Branch head before any explicit history authoring.</param>
/// <param name="WriteCount">Number of storage mutations admitted by the operation.</param>
internal sealed record DoltSchemaWriteState(decimal SharedValue, string? UnrelatedValue, string ParentId,
    string Head, int WriteCount);

/// <summary>The test seam shared by the mock and the Phase 1 native adapter.</summary>
internal interface IDoltSchemaWriteProbe
{
    /// <summary>Reads the state through a separate observer. Reopening must preserve that state.</summary>
    /// <param name="reopen">Whether to dispose and reopen the observer.</param>
    DoltSchemaWriteState Read(bool reopen);

    /// <summary>Applies the selected operation and returns its observed error code, or null on success.</summary>
    /// <param name="operation">Requirement-derived operation and compatibility case.</param>
    string? Apply(DoltSchemaWriteCase operation);
}

/// <summary>Reuses identical typed assertions when later bound to the real Dolt operation.</summary>
internal static class DoltSchemaWriteContract
{
    /// <summary>Verifies compatible persistence or refusal before any mutation.</summary>
    /// <param name="operation">The requirement and fixture case.</param>
    /// <param name="compatible">Expected outcome from the approved amendment.</param>
    /// <param name="probe">Independent mock or native storage boundary.</param>
    internal static void AssertOperation(DoltSchemaWriteCase operation, bool compatible, IDoltSchemaWriteProbe probe)
    {
        var before = probe.Read(reopen: false);
        Assert.Equal(11.25m, before.SharedValue);
        Assert.Equal("parent-existing", before.ParentId);
        Assert.Equal(0, before.WriteCount);
        Assert.False(string.IsNullOrWhiteSpace(before.Head));
        if (operation == DoltSchemaWriteCase.OlderApplicationSharedField)
        {
            Assert.Equal("existing new field", before.UnrelatedValue);
        }
        if (operation == DoltSchemaWriteCase.UnmappedGeneratedValue)
        {
            Assert.Equal("1125", before.UnrelatedValue);
        }

        var error = probe.Apply(operation);

        Assert.Equal(compatible ? null : "incompatible_schema", error);
        var expected = compatible ? before with { SharedValue = 19.75m, WriteCount = 1 } : before;
        Assert.Equal(expected, probe.Read(reopen: false));
        Assert.Equal(expected, probe.Read(reopen: true));
    }
}
