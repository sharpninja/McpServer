namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Independent scripted outcomes discriminate mixed-schema direct synchronization assertions.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006 B7, FR-MCP-181/TR-MCP-FEDERATION-008/TEST-MCP-229,
/// ac-CompatibleSchemaDifferenceDoesNotBlockSync and ac-IncompatibleSchemaDoesNotApply. No service or engine is started.</remarks>
public sealed class Phase0SchemaSyncMockGateTests
{
    private static readonly string[] Cases = [
        "older-source", "newer-source-unused", "newer-source-value", "precision", "default", "unknown",
        "changed-schema", "schema-revalidated", "stale", "head", "fence", "dirty", "domain"
    ];

    /// <summary>Gets each fixture with normal and reversed unordered row observations.</summary>
    public static IEnumerable<object[]> CorrectCases => Cases.SelectMany(test => new[] { new object[] { test, false }, [test, true] });

    /// <summary>Exercises all exact mock scenarios using the same assertions intended for native binding.</summary>
    [Theory, MemberData(nameof(CorrectCases))]
    public void CorrectMixedSchemaEffectPasses(string fixture, bool reverse)
    {
        var probe = new ScriptedSync(fixture, reverse);
        Phase0SchemaSyncContract.AssertSync(fixture, probe);
        string[] expected = fixture == "changed-schema"
            ? ["prepare", "before", "apply", "admission", "assessment", "after", "apply-fresh", "admission-fresh", "assessment-fresh", "after-fresh", "reopen"]
            : ["prepare", "before", "apply", "admission", "assessment", "after", "reopen"];
        Assert.Equal(expected, probe.Calls);
    }

    /// <summary>Gets independent corruptions of data, protection, dispositions and operation evidence.</summary>
    public static IEnumerable<object[]> Faults
    {
        get
        {
            foreach (var test in Cases)
            {
                string[] snapshotStages = test == "changed-schema" ? ["before", "after", "after-fresh", "reopened"] : ["before", "after", "reopened"];
                foreach (var stage in snapshotStages)
                {
                    foreach (var member in new[] { "snapshot", "schema", "schema-fingerprint", "head", "fence", "working",
                                 "other-project", "feature", "draft", "candidate", "row-title", "row-amount", "row-time", "row-key",
                                 "row-note", "row-added", "row-duplicate", "link", "parents", "receipt", "migration", "binary", "reader",
                                 "scale", "default", "working-draft", "source-row", "review" })
                    {
                        yield return [test, stage, member];
                    }
                }

                if (test is "older-source" or "newer-source-unused" or "schema-revalidated")
                    foreach (var stage in new[] { "after", "reopened" })
                        foreach (var member in new[] { "request", "project", "branch", "source", "candidate", "result", "previous", "epoch", "outcome" })
                            yield return [test, stage, "receipt-" + member];

                foreach (var member in new[] { "missing", "status", "outcome", "required-schema" })
                {
                    yield return [test, "response", member];
                }

                foreach (var member in new[] { "missing", "wrong-target", "wrong-result" })
                {
                    yield return [test, "assessment", member];
                }

                yield return [test, "admission", "wrong-target"];
                if (test is "changed-schema" or "schema-revalidated" or "stale" or "head")
                {
                    yield return [test, "assessment", "wrong-revalidation-target"];
                    yield return [test, "assessment", "omitted-revalidation"];
                }

                if (test is "changed-schema" or "stale")
                {
                    yield return [test, "assessment", "reused-first-result"];
                    yield return [test, "response", "unsafe-apply"];
                }

                if (test == "changed-schema")
                {
                    yield return [test, "response", "wrong-refusal"];
                    foreach (var member in new[] { "missing", "status", "outcome", "required-schema", "wrong-refusal", "unsafe-apply" })
                        yield return [test, "response-fresh", member];
                    foreach (var member in new[] { "missing", "wrong-target", "wrong-result", "accepted-loss" })
                        yield return [test, "assessment-fresh", member];
                    yield return [test, "admission-fresh", "wrong-target"];
                }
            }
        }
    }

    /// <summary>Checks one wrong result is injected and then rejected by the shared assertions.</summary>
    [Theory, MemberData(nameof(Faults))]
    public void WrongMixedSchemaEffectIsRejected(string fixture, string stage, string fault)
    {
        var probe = new ScriptedSync(fixture, false, stage, fault);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Phase0SchemaSyncContract.AssertSync(fixture, probe));
        Assert.True(probe.Injected);
    }

    /// <summary>Independent script, with no shared fixture factory or compatibility evaluator from the contract.</summary>
    private sealed class ScriptedSync(string fixture, bool reverse, string faultStage = "", string fault = "") : IPhase0SchemaSyncProbe
    {
        private int _reads;
        private bool _fresh;

        /// <summary>Gets the chronological recorded operation names.</summary>
        internal List<string> Calls { get; } = [];

        /// <summary>Gets whether the exact negative control actually reached the assertion seam.</summary>
        internal bool Injected { get; private set; }

        /// <inheritdoc />
        public void Prepare(string name)
        {
            Assert.Equal(fixture, name);
            Assert.Empty(Calls);
            Calls.Add("prepare");
        }

        /// <inheritdoc />
        public Phase0SchemaSyncReply? Apply(Phase0SchemaSyncChange change)
        {
            _fresh = _reads == 2;
            if (_fresh)
            {
                Assert.Equal("changed-schema", fixture);
                Assert.Equal(new[] { "prepare", "before", "apply", "admission", "assessment", "after" }, Calls);
            }
            else
            {
                Assert.Equal(new[] { "prepare", "before" }, Calls);
            }

            Calls.Add(_fresh ? "apply-fresh" : "apply");
            var request = _fresh ? "c9f1e809-03f3-4247-b504-9014b8f35631" : "733477c8-974b-4877-9356-3a8b2ddcb948";
            Assert.Equal((request, "Atlas", "main", "node-source", "A1", 4L, 9),
                (change.Request, change.Project, change.Branch, change.Source, change.CandidateHead, change.Fence, change.HubEpoch));
            Assert.Equal(DestinationBefore().Schema == 2 ? 1 : 2, change.SourceSchema);
            Assert.Equal(fixture == "newer-source-value" ? 2 : 1, change.RequiredSchema);
            Assert.Equal("actual-κ", change.IntendedTitle);
            Assert.Equal(fixture is "precision" or "changed-schema" ? 12.3456m : 12.34m, change.IntendedAmount);
            Assert.Equal(fixture == "newer-source-value" ? "source-only-value" : null, change.AddedValue);
            Assert.Equal(fixture == "default" ? "source-persisted-default" : null, change.PersistedDefault);
            Assert.Equal(fixture == "domain" ? "TODO-008->TODO-007" : null, change.ProposedLink);

            var response = (_fresh ? "fresh" : fixture) switch
            {
                "dirty" => new Phase0SchemaSyncReply(409, "waiting_local_work", null),
                "fence" => new Phase0SchemaSyncReply(409, "lease_lost", null),
                "head" or "changed-schema" => new Phase0SchemaSyncReply(409, "head_changed", null),
                "domain" => new Phase0SchemaSyncReply(202, "needs_review", null),
                "older-source" or "newer-source-unused" or "schema-revalidated" => new Phase0SchemaSyncReply(200, "applied", null),
                "newer-source-value" => new Phase0SchemaSyncReply(409, "incompatible_schema", 2),
                _ => new Phase0SchemaSyncReply(409, "incompatible_schema", null),
            };
            return Inject(_fresh ? "response-fresh" : "response") switch
            {
                "missing" => null,
                "status" => response with { Status = 418 },
                "outcome" => response with { Outcome = "incorrect" },
                "required-schema" => response with { RequiredSchema = 99 },
                "wrong-refusal" => response with { Outcome = _fresh ? "head_changed" : "incompatible_schema" },
                "unsafe-apply" => new(200, "applied", null),
                _ => response,
            };
        }

        /// <inheritdoc />
        public Phase0SchemaSyncSnapshot? Read()
        {
            var stage = _reads++ switch { 0 => "before", 1 => "after", _ => "after-fresh" };
            Calls.Add(stage);
            return Snapshot(stage);
        }

        /// <inheritdoc />
        public Phase0SchemaSyncTarget? ReadTargetAtGate()
        {
            Calls.Add(_fresh ? "admission-fresh" : "admission");
            var target = DestinationAtGate();
            return Inject(_fresh ? "admission-fresh" : "admission") == "wrong-target" ? target with { SchemaFingerprint = "wrong" } : target;
        }

        /// <inheritdoc />
        public Phase0SchemaSyncAssessment[] ReadAssessments()
        {
            Calls.Add(_fresh ? "assessment-fresh" : "assessment");
            var first = DestinationBefore();
            var second = DestinationAtGate();
            Phase0SchemaSyncAssessment[] assessment = (_fresh ? "fresh" : fixture) switch
            {
                "unknown" => [new(first, null)],
                "newer-source-value" or "precision" or "default" => [new(first, "unrepresentable")],
                "changed-schema" => [new(first, "equivalent"), new(second, "unrepresentable")],
                "fresh" => [new(second, "unrepresentable")],
                "stale" => [new(first, "equivalent"), new(second, null)],
                "schema-revalidated" or "head" => [new(first, "equivalent"), new(second, "equivalent")],
                _ => [new(first, "equivalent")],
            };

            return Inject(_fresh ? "assessment-fresh" : "assessment") switch
            {
                "missing" => [],
                "wrong-target" => [assessment[0] with { Target = first with { Head = "wrong" } }, .. assessment.Skip(1)],
                "wrong-result" => [assessment[0] with { Result = "incorrect" }, .. assessment.Skip(1)],
                "wrong-revalidation-target" => [assessment[0], assessment[1] with { Target = first }],
                "omitted-revalidation" => [assessment[0]],
                "reused-first-result" => [assessment[0], assessment[1] with { Result = assessment[0].Result }],
                "accepted-loss" => [assessment[0] with { Result = "equivalent" }],
                _ => assessment,
            };
        }

        /// <inheritdoc />
        public Phase0SchemaSyncSnapshot? ReopenAndRead()
        {
            Assert.Equal(fixture == "changed-schema" ? 3 : 2, _reads);
            Calls.Add("reopen");
            return Snapshot("reopened");
        }

        /// <summary>Supplies independent typed values and complete durable destination state.</summary>
        private Phase0SchemaSyncSnapshot? Snapshot(string stage)
        {
            var target = stage == "before" ? DestinationBefore() : DestinationAtGate();
            var success = stage != "before" && (fixture is "older-source" or "newer-source-unused" or "schema-revalidated");
            var utc = DateTimeOffset.Parse("2026-01-02T03:04:05.1234567+00:00", System.Globalization.CultureInfo.InvariantCulture);
            var v2 = target.Schema == 2;
            var changed = new Phase0SchemaEvolutionRow("TODO-007", success ? "actual-κ" : "original", 12.34m, utc, null, v2 ? "populated-local-v2" : null);
            var neighbor = new Phase0SchemaEvolutionRow("TODO-008", "unrelated-π", 99.98m, utc, "résumé", v2 ? "neighbor" : null);
            var receipt = success ? new Phase0SchemaSyncReceipt("733477c8-974b-4877-9356-3a8b2ddcb948",
                "Atlas", "main", "node-source", "A1", "D1", "D0", 9, "applied") : null;
            var rows = reverse ? new[] { neighbor, changed } : [changed, neighbor];
            var snapshot = new Phase0SchemaSyncSnapshot(success ? target with { Head = "D1" } : target,
                success ? "working-D1" : fixture == "dirty" ? "working-draft" : "working-" + target.Head,
                "other-project-exact", "feature-unpublished-F1", "protected-draft-β", "A1", rows,
                ["TODO-007->TODO-008"], success ? ["D0", "A1"] : target.Head == "D-new" ? ["D0"] : ["C0"],
                receipt, 0, 0, stage == "reopened" ? "reader-2" : "reader-1",
                fixture == "dirty" ? changed with { Title = "local unsynced draft" } : null,
                new("TODO-007", "actual-κ", fixture is "precision" or "changed-schema" ? 12.3456m : 12.34m, utc,
                    fixture == "default" ? "source-persisted-default" : null, fixture == "newer-source-value" ? "source-only-value" : null),
                fixture == "domain" && stage != "before" ? new("D0", "A1", "TODO-008->TODO-007", "dependency_cycle") : null);
            return Inject(stage) switch
            {
                "snapshot" => null,
                "schema" => snapshot with { Target = snapshot.Target with { Schema = 99 } },
                "schema-fingerprint" => snapshot with { Target = snapshot.Target with { SchemaFingerprint = "changed" } },
                "head" => snapshot with { Target = snapshot.Target with { Head = "wrong" } },
                "fence" => snapshot with { Target = snapshot.Target with { Fence = 8 } },
                "scale" => snapshot with { Target = snapshot.Target with { DecimalScale = 0 } },
                "default" => snapshot with { Target = snapshot.Target with { NoteDefault = "damaged" } },
                "working" => snapshot with { WorkingHash = "damaged" },
                "other-project" => snapshot with { OtherProjectHash = "changed" },
                "feature" => snapshot with { ProtectedFeatureHead = "wrong" },
                "draft" => snapshot with { ProtectedDraft = "overwritten" },
                "working-draft" => snapshot with { WorkingDraft = snapshot.WorkingDraft is null ? changed : null },
                "source-row" => snapshot with { SourceRow = snapshot.SourceRow with { Amount = 0m } },
                "candidate" => snapshot with { CandidateHead = "missing" },
                "row-title" => snapshot with { Rows = [changed with { Title = "wrong" }, neighbor] },
                "row-amount" => snapshot with { Rows = [changed, neighbor with { Amount = 99.9m }] },
                "row-time" => snapshot with { Rows = [changed, neighbor with { Created = utc.AddTicks(1) }] },
                "row-key" => snapshot with { Rows = [changed, neighbor with { Id = "TODO-009" }] },
                "row-note" => snapshot with { Rows = [changed, neighbor with { Note = "" }] },
                "row-added" => snapshot with { Rows = [changed with { Added = changed.Added is null ? "unexpected" : null }, neighbor] },
                "row-duplicate" => snapshot with { Rows = [changed, changed] },
                "link" => snapshot with { Links = [] },
                "parents" => snapshot with { Parents = ["wrong"] },
                "receipt" => snapshot with { Receipt = success ? null : new("wrong", "Atlas", "main", "node-source", "A1", "D0", "D0", 9, "applied") },
                "receipt-request" => snapshot with { Receipt = receipt! with { Request = "wrong" } },
                "receipt-project" => snapshot with { Receipt = receipt! with { Project = "wrong" } },
                "receipt-branch" => snapshot with { Receipt = receipt! with { Branch = "wrong" } },
                "receipt-source" => snapshot with { Receipt = receipt! with { Source = "wrong" } },
                "receipt-candidate" => snapshot with { Receipt = receipt! with { CandidateHead = "wrong" } },
                "receipt-result" => snapshot with { Receipt = receipt! with { ResultHead = "wrong" } },
                "receipt-previous" => snapshot with { Receipt = receipt! with { PreviousHead = "wrong" } },
                "receipt-epoch" => snapshot with { Receipt = receipt! with { HubEpoch = 99 } },
                "receipt-outcome" => snapshot with { Receipt = receipt! with { Outcome = "wrong" } },
                "review" => snapshot with { Review = snapshot.Review is not null ? null : new("D0", "A1", "wrong", "dependency_cycle") },
                "migration" => snapshot with { Migrations = 1 },
                "binary" => snapshot with { BinaryReplacements = 1 },
                "reader" => snapshot with { Reader = "cached" },
                _ => snapshot,
            };
        }

        /// <summary>Supplies the exact separately scripted destination observed before compatibility checks.</summary>
        private Phase0SchemaSyncTarget DestinationBefore() => fixture switch
        {
            "older-source" or "schema-revalidated" or "dirty" or "fence" or "head" => new(2, "schema-v2", "D0", 4, 4, null),
            "default" => new(1, "schema-v1", "D0", 4, 2, "destination-persisted-default"),
            "changed-schema" => new(1, "schema-v1", "D0", 4, 4, null),
            _ => new(1, "schema-v1", "D0", 4, 2, null),
        };

        /// <summary>Supplies the independent destination state after any racing schema, head or fence event.</summary>
        private Phase0SchemaSyncTarget DestinationAtGate()
        {
            var prior = DestinationBefore();
            return fixture switch
            {
                "changed-schema" => new(1, "v1-narrowed", "D-new", 4, 2, null),
                "schema-revalidated" => new(2, "v2-unrelated-metadata", "D0", 4, 4, null),
                "stale" => new(1, "v1-evidence-withdrawn", "D0", 4, 2, null),
                "head" => new(2, "schema-v2", "D-new", 4, 4, null),
                "fence" => new(2, "schema-v2", "D0", 5, 4, null),
                _ => prior,
            };
        }

        /// <summary>Marks the exact requested error injection before delivering its observation.</summary>
        private string Inject(string stage)
        {
            if (stage != faultStage)
            {
                return "";
            }

            Injected = true;
            return fault;
        }
    }
}