namespace QBrainAi.Support.Mcp.Tests.Federation.Phase1;

/// <summary>Discriminating mocks for schema-compatible and schema-incompatible Dolt writes.</summary>
/// <remarks>2026-12-04: FR-MCP-186 ac-UnsupportedSchemaRejected; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Separate Phase 6 synchronization tests own cross-project transfer and published-ref advancement.</remarks>
public sealed class DoltSchemaWriteTests
{
    /// <summary>Checks both compatible directions and each prescribed refusal against mocks.</summary>
    /// <param name="operation">The exact operation scenario.</param>
    /// <param name="compatible">Expected durable outcome.</param>
    [Theory]
    [InlineData(DoltSchemaWriteCase.OlderApplicationSharedField, true)]
    [InlineData(DoltSchemaWriteCase.SharedFieldWithVerifiedConstraint, true)]
    [InlineData(DoltSchemaWriteCase.NewerApplicationSharedField, true)]
    [InlineData(DoltSchemaWriteCase.MissingStoredField, false)]
    [InlineData(DoltSchemaWriteCase.LostPrecision, false)]
    [InlineData(DoltSchemaWriteCase.ChangedDefault, false)]
    [InlineData(DoltSchemaWriteCase.UnmappedGeneratedValue, false)]
    [InlineData(DoltSchemaWriteCase.ChangedApplicableConstraint, false)]
    [InlineData(DoltSchemaWriteCase.MissingEvidence, false)]
    [InlineData(DoltSchemaWriteCase.StaleEvidence, false)]
    public void CorrectStorageObservationsPass(DoltSchemaWriteCase operation, bool compatible)
        => DoltSchemaWriteContract.AssertOperation(operation, compatible, new ScriptedProbe(operation, Fault.None));

    /// <summary>Gets independently corrupted responses for compatible and incompatible writes.</summary>
    public static IEnumerable<object[]> CorruptedResponses
    {
        get
        {
            foreach (var fault in Enum.GetValues<Fault>().Where(value => value != Fault.None))
            {
                yield return [DoltSchemaWriteCase.OlderApplicationSharedField, true, fault];
                yield return [DoltSchemaWriteCase.StaleEvidence, false, fault];
                yield return [DoltSchemaWriteCase.UnmappedGeneratedValue, false, fault];
                yield return [DoltSchemaWriteCase.ChangedApplicableConstraint, false, fault];
                yield return [DoltSchemaWriteCase.SharedFieldWithVerifiedConstraint, true, fault];
            }
        }
    }

    /// <summary>Checks that a false result, hidden mutation, or bad reopen fails the assertions.</summary>
    /// <param name="operation">Fixture whose outcome is corrupted.</param>
    /// <param name="compatible">Expected outcome before corruption.</param>
    /// <param name="fault">Independently selected observation to corrupt.</param>
    [Theory]
    [MemberData(nameof(CorruptedResponses))]
    public void CorruptedStorageObservationsAreRejected(DoltSchemaWriteCase operation, bool compatible, Fault fault)
        => Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            DoltSchemaWriteContract.AssertOperation(operation, compatible, new ScriptedProbe(operation, fault)));

    /// <summary>Individual corruptions used to demonstrate discrimination.</summary>
    public enum Fault
    {
        /// <summary>Return the scripted data without corruption.</summary>
        None,
        /// <summary>Replace the success or refusal code.</summary>
        ResultCode,
        /// <summary>Return a wrong shared value.</summary>
        SharedValue,
        /// <summary>Change an unrelated stored value.</summary>
        UnrelatedValue,
        /// <summary>Change an unrelated reference.</summary>
        ParentId,
        /// <summary>Advance a history ref during the operation.</summary>
        Head,
        /// <summary>Record an extra write.</summary>
        ExtraWrite,
        /// <summary>Lose the original value only on reopen.</summary>
        Reopen,
    }

    private sealed class ScriptedProbe(DoltSchemaWriteCase fixture, Fault fault) : IDoltSchemaWriteProbe
    {
        private DoltSchemaWriteState state = new(11.25m,
            fixture switch
            {
                DoltSchemaWriteCase.OlderApplicationSharedField => "existing new field",
                DoltSchemaWriteCase.UnmappedGeneratedValue => "1125",
                _ => null,
            },
            "parent-existing", "head-original", 0);

        public DoltSchemaWriteState Read(bool reopen)
            => reopen && fault == Fault.Reopen ? state with { SharedValue = 0m } : state;

        public string? Apply(DoltSchemaWriteCase operation)
        {
            Assert.Equal(fixture, operation);
            var supportsWrite = fixture is DoltSchemaWriteCase.OlderApplicationSharedField
                or DoltSchemaWriteCase.NewerApplicationSharedField
                or DoltSchemaWriteCase.SharedFieldWithVerifiedConstraint;

            if (supportsWrite)
            {
                state = state with { SharedValue = 19.75m, WriteCount = 1 };
            }

            state = fault switch
            {
                Fault.SharedValue => state with { SharedValue = 99m },
                Fault.UnrelatedValue => state with { UnrelatedValue = "changed" },
                Fault.ParentId => state with { ParentId = "parent-foreign" },
                Fault.Head => state with { Head = "head-changed" },
                Fault.ExtraWrite => state with { WriteCount = state.WriteCount + 1 },
                _ => state,
            };

            if (fault == Fault.ResultCode)
            {
                supportsWrite = !supportsWrite;
            }

            return supportsWrite ? null : "incompatible_schema";
        }
    }
}