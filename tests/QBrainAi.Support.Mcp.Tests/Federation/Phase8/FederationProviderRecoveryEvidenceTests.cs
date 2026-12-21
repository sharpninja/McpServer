using System.Security.Cryptography;
using QBrainAi.Support.Mcp.Tests.Federation.Phase3;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Validates the evidence inventory for Phase 8 provider, migration, and recovery acceptance.</summary>
/// <remarks>
/// 2026-12-11: TASK-FEDPH8-004, FR-MCP-186 ac-OriginalProviderMigrationsUnchanged and
/// ac-RealHostAcceptanceMatrix, FR-MCP-187 ac-ThreeSourceProviderRoundTrip and
/// ac-FullProjectRecoveryPreservesAllDomains, TR-MCP-FEDERATION-013/014, TEST-MCP-234/235.
/// Prove that the receipt assertions reject incomplete and cross-candidate evidence before binding
/// the native Phase 8 collection. Earlier phase tests retain ownership of the individual behaviors.
/// 2026-12-11: TASK-FEDPH8-004, FR-MCP-186 ac-RealHostAcceptanceMatrix and
/// FR-MCP-187 ac-FullProjectRecoveryPreservesAllDomains, TEST-MCP-234/235.
/// Correlate provider, join, export and restore readbacks with the acceptance run and require
/// every restored component to refer to the export's quiesced backup boundary. Match the export
/// manifest and restore component references to their evidence, and reject missing or swapped references.
/// 2026-12-11: TASK-FEDPH8-004, FR-MCP-187 ac-ThreeSourceProviderRoundTrip and
/// ac-FullProjectRecoveryPreservesAllDomains, TR-MCP-FEDERATION-014 and TEST-MCP-235.
/// Bind typed seed rows and exact recovered branch graphs to the existing Phase 3 contract
/// assertions. Pin both independently observed source hashes and reject one corrupt readback at a time.
/// </remarks>
public sealed class FederationProviderRecoveryEvidenceTests
{
    private const string Project = "mock-atlas-project";
    private const string BackupBoundary = "Q1";
    private const string RetainedSourceSha256 = "6E315BDAB31C3B6026E104E08144FA0F58329F4D6AB2C19B011DEE6021FC6AFC";
    private static readonly AcceptanceRun ExpectedRun =
        new("mock-integration-candidate", "PAYTON-LEGION2", "fixture-phase8-acceptance");

    /// <summary>Checks that the script produces evidence for every required provider and recovery operation.</summary>
    [Fact]
    public void CompleteEvidenceMatchesTheCandidate()
    {
        AssertEvidence(ReadScriptedEvidence());
    }

    /// <summary>Checks that each missing or incorrect observation fails the same assertion.</summary>
    /// <param name="fault">One deliberate mutation to a valid evidence set.</param>
    [Theory]
    [InlineData("missing-dolt-regression")]
    [InlineData("substituted-regression")]
    [InlineData("missing-sql-server-seed")]
    [InlineData("changed-migration-chain")]
    [InlineData("changed-typed-rows")]
    [InlineData("wrong-candidate")]
    [InlineData("wrong-project")]
    [InlineData("missing-receipt")]
    [InlineData("unreviewed-join")]
    [InlineData("unrelated-join-root")]
    [InlineData("omitted-unpublished-feature")]
    [InlineData("changed-draft")]
    [InlineData("omitted-workspace-memory")]
    [InlineData("missing-restored-identity")]
    [InlineData("missing-restored-outbox")]
    [InlineData("changed-restored-audit")]
    [InlineData("changed-source")]
    public void IncompleteOrMismatchedEvidenceIsRejected(string fault)
    {
        var valid = ReadScriptedEvidence();
        if (fault == "wrong-candidate")
        {
            AssertCrossRunEvidenceIsRejected(valid);
            return;
        }

        if (fault == "changed-typed-rows")
        {
            AssertTypedSeedRejections(valid);
            return;
        }

        var first = valid.Runs[0];
        var seed = valid.Runs[^1];
        var export = valid.Export;
        var invalid = fault switch
        {
            "missing-dolt-regression" => valid with { Runs = [.. valid.Runs.Where(run => run.Provider != "dolt")] },
            "substituted-regression" => valid with { Runs = [first with { Provider = "postgresql" }, .. valid.Runs[1..]] },
            "missing-sql-server-seed" => valid with { Runs = valid.Runs[..^1] },
            "changed-migration-chain" => valid with { Runs = [first with { After = "different-chain" }, .. valid.Runs[1..]] },
            "wrong-project" => valid with { Runs = [.. valid.Runs[..^1], seed with { Project = "other-project" }] },
            "missing-receipt" => valid with { Runs = [first with { Receipt = "" }, .. valid.Runs[1..]] },
            "unreviewed-join" => valid with { Join = valid.Join with { ReviewReceipt = "" } },
            "unrelated-join-root" => valid with { Join = valid.Join with { MainAncestors = ["J1", "foreign-root"] } },
            "omitted-unpublished-feature" => valid with { Export = export with { Branches = [export.Branches[0]] } },
            "changed-draft" => valid with { Export = export with { Branches = [export.Branches[0], export.Branches[1] with { Draft = "committed" }] } },
            "omitted-workspace-memory" => valid with { Export = export with { Domains = export.Domains[..^1] } },
            "missing-restored-identity" => valid with { Restored = [.. valid.Restored.Where(item => item.Component != "identity")] },
            "missing-restored-outbox" => valid with { Restored = [.. valid.Restored.Where(item => item.Component != "outbox")] },
            "changed-restored-audit" => valid with { Restored = [valid.Restored[0] with { Observation = "missing-audit-E1" }, .. valid.Restored[1..]] },
            "changed-source" => valid with { Export = export with { Source = export.Source with { AfterSha256 = MeasureSourceBytes([0xff]) } } },
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown evidence fault."),
        };

        Assert.ThrowsAny<XunitException>(() => AssertEvidence(invalid));
        if (fault == "missing-receipt")
        {
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Export = export with { Receipt = "" },
            }));
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Export = export with { Receipt = valid.Join.ReviewReceipt },
            }));
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Restored = [valid.Restored[0] with { Receipt = "" }, .. valid.Restored[1..]],
            }));
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Restored = [valid.Restored[0] with { Receipt = valid.Restored[1].Receipt }, .. valid.Restored[1..]],
            }));
        }

        if (fault == "changed-restored-audit")
        {
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Restored = [valid.Restored[0] with { Boundary = "Q2" }, .. valid.Restored[1..]],
            }));
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Export = export with { Boundary = "Q2" },
                Restored = [.. valid.Restored.Select(component => component with { Boundary = "Q2" })],
            }));
        }

        if (fault is "omitted-unpublished-feature" or "changed-draft" or "omitted-workspace-memory")
        {
            AssertBranchReadbackRejections(valid, fault);
        }
        else if (fault == "changed-source")
        {
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Export = export with { Source = export.Source with { BeforeSha256 = MeasureSourceBytes([0xff]) } },
            }));
        }
    }

    /// <summary>Rejects each corrupted source-to-target observation independently for all three providers.</summary>
    private static void AssertTypedSeedRejections(Evidence valid)
    {
        foreach (var seed in valid.Runs.Where(run => run.Kind == "seed"))
        {
            var observed = Assert.IsType<SeedTypedReadback>(seed.TypedSeed);
            var source = observed.SourceInventory[0];
            var target = observed.TargetInventory[0];
            SeedTypedReadback[] corruptions =
            [
                observed with { ItemCount = 2 },
                observed with { ItemId = "different-id" },
                observed with { ParentId = "missing-parent" },
                observed with { Title = "resume" },
                observed with { OptionalNotes = "" },
                observed with { Amount = 123.45m },
                observed with { RecordedAt = observed.RecordedAt.AddTicks(-10) },
                observed with { RecordedAt = observed.RecordedAt.ToOffset(TimeSpan.FromHours(1)) },
                observed with { Payload = [0, 254, 1] },
                observed with { SourceInventory = [source with { Rows = 2 }, .. observed.SourceInventory.Skip(1)] },
                observed with { TargetInventory = [target with { Sha256 = source.Sha256 }, .. observed.TargetInventory.Skip(1)] },
            ];
            foreach (var corrupted in corruptions)
            {
                var invalid = valid with
                {
                    Runs = [.. valid.Runs.Select(run => run == seed ? seed with { TypedSeed = corrupted } : run)],
                };
                Assert.ThrowsAny<XunitException>(() => AssertEvidence(invalid));
            }
        }
    }

    /// <summary>Applies one corruption at a time to the recovered branch graph under the existing recovery cases.</summary>
    private static void AssertBranchReadbackRejections(Evidence valid, string fault)
    {
        var snapshots = valid.Export.BranchSnapshots;
        var feature = snapshots[0];
        if (fault == "omitted-unpublished-feature")
        {
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Export = valid.Export with { BranchSnapshots = snapshots[1..] },
            }));
            AssertFeatureSnapshotIsRejected(valid, feature with
            {
                Rows = [.. feature.Rows.Select(row => row.Key == "S1/turn/1/action/1" ? row with { Parent = "S1" } : row)],
            });
            AssertFeatureSnapshotIsRejected(valid, feature with { ForeignKeyViolations = ["TodoRequirementLinks/R1"] });
        }
        else if (fault == "changed-draft")
        {
            AssertFeatureSnapshotIsRejected(valid, feature with
            {
                Rows = [.. feature.Rows.Select(row => row.Key == "T2" ? row with { Value = "accepted" } : row)],
            });
        }
        else
        {
            AssertFeatureSnapshotIsRejected(valid, feature with
            {
                Rows = [.. feature.Rows.Where(row => row.Key != "W1")],
            });
            AssertFeatureSnapshotIsRejected(valid, feature with
            {
                Rows = [.. feature.Rows.Select(row => row.Key == "W1" ? row with { Deleted = false } : row)],
            });
            AssertFeatureSnapshotIsRejected(valid, feature with
            {
                Rows = [.. feature.Rows.Select(row => row.Key == "W1" ? row with { Version = 3 } : row)],
            });
        }
    }

    /// <summary>Keeps the rest of the frozen and restored evidence fixed for one changed feature snapshot.</summary>
    private static void AssertFeatureSnapshotIsRejected(Evidence valid, RecoveryBranchSnapshot feature) =>
        Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
        {
            Export = valid.Export with { BranchSnapshots = [feature, .. valid.Export.BranchSnapshots[1..]] },
        }));

    /// <summary>Rejects a mismatch in each origin field on each kind of readback independently.</summary>
    private static void AssertCrossRunEvidenceIsRejected(Evidence valid)
    {
        AcceptanceRun[] mismatches =
        [
            ExpectedRun with { Candidate = "previous-commit" },
            ExpectedRun with { Host = "LAB-OMARCHY" },
            ExpectedRun with { RunId = "previous-fixture-run" },
        ];

        foreach (var mismatch in mismatches)
        {
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Runs = [valid.Runs[0] with { Origin = mismatch }, .. valid.Runs[1..]],
            }));
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with { Join = valid.Join with { Origin = mismatch } }));
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with { Export = valid.Export with { Origin = mismatch } }));
            Assert.ThrowsAny<XunitException>(() => AssertEvidence(valid with
            {
                Restored = [valid.Restored[0] with { Origin = mismatch }, .. valid.Restored[1..]],
            }));
        }
    }

    /// <summary>Supplies deterministic observations through the future evidence collector's readback boundary.</summary>
    private static Evidence ReadScriptedEvidence() =>
        new(
        [
            new("regression", "sqlite", ExpectedRun, Project, "sqlite-chain", "sqlite-chain", "fixture/sqlite-regression.trx"),
            new("regression", "postgresql", ExpectedRun, Project, "postgresql-chain", "postgresql-chain", "fixture/pg-regression.trx"),
            new("regression", "sqlserver", ExpectedRun, Project, "sqlserver-chain", "sqlserver-chain", "fixture/mssql-regression.trx"),
            new("regression", "dolt", ExpectedRun, Project, "schema1-rows", "schema2-preserved-rows", "fixture/dolt-regression.trx"),
            ScriptedSeed("sqlite", "fixture/sqlite-seed.trx"),
            ScriptedSeed("postgresql", "fixture/pg-seed.trx"),
            ScriptedSeed("sqlserver", "fixture/mssql-seed.trx"),
        ],
        new(ExpectedRun, "J1", "M1", ["C0"], ["J1", "C0"], "fixture/join-review"),
        new(ExpectedRun, BackupBoundary,
            [new("main", "A1", "clean"), new("feature", "F1", "T2.title=draft")],
            ["todos", "requirements", "use-cases", "portable-config", "promoted-sessions", "aliases", "workspace-memories"],
            ReadScriptedBranchSnapshots(),
            new("original.sqlite",
                MeasureSourceBytes([0x53, 0x51, 0x4c, 0x69, 0x74, 0x65, 0x00, 0xff]),
                MeasureSourceBytes([0x53, 0x51, 0x4c, 0x69, 0x74, 0x65, 0x00, 0xff])),
            "fixture/recovery-export.json"),
        [
            new("audit", "E1-reconciled", ExpectedRun, BackupBoundary, "fixture/isolated-restore.json#audit"),
            new("objects-and-refs", "A1-and-F1-ancestry", ExpectedRun, BackupBoundary, "fixture/isolated-restore.json#objects-and-refs"),
            new("identity", "identity-configuration-and-operational-state", ExpectedRun, BackupBoundary, "fixture/isolated-restore.json#identity"),
            new("control", "isolated-control-state", ExpectedRun, BackupBoundary, "fixture/isolated-restore.json#control"),
            new("outbox", "pending-outbox-retained", ExpectedRun, BackupBoundary, "fixture/isolated-restore.json#outbox"),
            new("permissions", "permissions-retained", ExpectedRun, BackupBoundary, "fixture/isolated-restore.json#permissions"),
        ]);

    /// <summary>Supplies the independently observed typed rows and table inventories from the existing seed fixture.</summary>
    private static ProviderRun ScriptedSeed(string provider, string receipt) =>
        new("seed", provider, ExpectedRun, Project, null, null, receipt,
            new(provider, 1, "T1", "P1", "résumé κόσμος", null, 123.450m,
                new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1234560),
                [0, 255, 1],
                [
                    new("FixtureParents", 1, "AB030C5A48AACD943795EC9034246BAAB6B0C587C6F6F080169859C7E6A2CE8A"),
                    new("FixtureItems", 1, "1032CA14D37FDFA1E5D3666C9626F3303260B588083BB08286FAD98CD971B9D6"),
                ],
                [
                    new("FixtureItems", 1, "1032CA14D37FDFA1E5D3666C9626F3303260B588083BB08286FAD98CD971B9D6"),
                    new("FixtureParents", 1, "AB030C5A48AACD943795EC9034246BAAB6B0C587C6F6F080169859C7E6A2CE8A"),
                ]));

    /// <summary>Supplies the existing Phase 3 branch fixture as independently restored application rows.</summary>
    private static RecoveryBranchSnapshot[] ReadScriptedBranchSnapshots()
    {
        RecoveryGraphRow[] feature =
        [
            new("aliases", "Atlas/LA/todo/legacy-1", "T1", "legacy-1"),
            new("promoted-sessions", "S1/turn/1/action/1", "S1/turn/1", "local action"),
            new("promoted-sessions", "S1/turn/1", "S1", "restore request"),
            new("promoted-sessions", "S1", null, "sanitized session"),
            new("portable-settings", "K1", null, "user-defined prompt"),
            new("memories", "W1/version/3", "W1", "previous mémoire", 3),
            new("memories", "W1", null, "workspace mémoire", 4, true),
            new("use-cases", "U1/flow/F/step/1", "U1/flow/F", "verify"),
            new("use-cases", "U1/flow/F", "U1", "restore flow"),
            new("use-cases", "U1/actor/A", "U1", "operator"),
            new("use-cases", "U1", null, "operator recovery", 1),
            new("requirements", "R1/map/TR1", "R1", "TR1"),
            new("requirements", "R1/ac/1", "R1", "observable requirement"),
            new("requirements", "R1", null, "functional requirement", 3),
            new("todos", "T2", null, "draft", 2),
            new("todos", "T1/requirement/R1", "T1", "R1"),
            new("todos", "T1/document", "T1", "external document"),
            new("todos", "T1/task/0", "T1", "native recovery test"),
            new("todos", "T1/list/0", "T1", "list value"),
            new("todos", "T1", null, "post-cutover", 2),
        ];
        var main = feature.Select(row => row.Key == "T2" ? row with { Value = "accepted", Version = 1 } : row).ToArray();
        return
        [
            new("feature", "F1", "F1-draft", "recovery-feature.sqlite", "F1", "A1", feature, []),
            new("main", "A1", "A1-clean", "recovery-main.sqlite", "A1", "C0", main, []),
        ];
    }

    /// <summary>Hashes bytes from the scripted original SQLite source without opening or modifying a file.</summary>
    private static string MeasureSourceBytes(byte[] observed) => Convert.ToHexString(SHA256.HashData(observed));

    /// <summary>Checks the complete evidence set against expectations derived from plan section 13 and U10.</summary>
    private static void AssertEvidence(Evidence actual)
    {
        Assert.Equal(
            new[] { "regression/dolt", "regression/postgresql", "regression/sqlite", "regression/sqlserver",
                "seed/postgresql", "seed/sqlite", "seed/sqlserver" },
            actual.Runs.Select(run => run.Kind + "/" + run.Provider).Order(StringComparer.Ordinal));
        foreach (var run in actual.Runs)
        {
            Assert.Equal(ExpectedRun, run.Origin);
            Assert.Equal(Project, run.Project);
            Assert.False(string.IsNullOrWhiteSpace(run.Receipt), run.Provider);
            if (run.Kind == "seed")
            {
                ThreeProviderSeedContract.AssertRoundTrip(run.Provider, Assert.IsType<SeedTypedReadback>(run.TypedSeed));
                continue;
            }

            var expected = run.Provider == "dolt"
                ? ("schema1-rows", "schema2-preserved-rows")
                : (run.Provider + "-chain", run.Provider + "-chain");
            Assert.Equal(expected, (run.Before, run.After));
        }

        Assert.Equal(ExpectedRun, actual.Join.Origin);
        Assert.Equal("J1", actual.Join.ImportHead);
        Assert.Equal("M1", actual.Join.MainHead);
        Assert.Equal(new[] { "C0" }, actual.Join.ImportAncestors);
        Assert.Equal(new[] { "C0", "J1" }, actual.Join.MainAncestors.Order(StringComparer.Ordinal));
        Assert.False(string.IsNullOrWhiteSpace(actual.Join.ReviewReceipt));

        Assert.Equal(ExpectedRun, actual.Export.Origin);
        Assert.Equal(BackupBoundary, actual.Export.Boundary);
        Assert.Equal(new Branch[] { new("feature", "F1", "T2.title=draft"), new("main", "A1", "clean") },
            actual.Export.Branches.OrderBy(branch => branch.Name, StringComparer.Ordinal));
        Assert.Equal(new[] { "aliases", "portable-config", "promoted-sessions", "requirements", "todos", "use-cases", "workspace-memories" },
            actual.Export.Domains.Order(StringComparer.Ordinal));
        Assert.Equal("original.sqlite", actual.Export.Source.Path);
        Assert.Equal(RetainedSourceSha256, actual.Export.Source.BeforeSha256);
        Assert.Equal(actual.Export.Source.BeforeSha256, actual.Export.Source.AfterSha256);
        Assert.Equal("fixture/recovery-export.json", actual.Export.Receipt);
        ProjectRecoveryBranchContract.AssertBranchSnapshots(actual.Export.BranchSnapshots, actual.Export.Source.Path);

        Assert.Equal(new (string Component, string Observation, string Receipt)[]
        {
            ("audit", "E1-reconciled", "fixture/isolated-restore.json#audit"),
            ("control", "isolated-control-state", "fixture/isolated-restore.json#control"),
            ("identity", "identity-configuration-and-operational-state", "fixture/isolated-restore.json#identity"),
            ("objects-and-refs", "A1-and-F1-ancestry", "fixture/isolated-restore.json#objects-and-refs"),
            ("outbox", "pending-outbox-retained", "fixture/isolated-restore.json#outbox"),
            ("permissions", "permissions-retained", "fixture/isolated-restore.json#permissions"),
        }, actual.Restored.OrderBy(component => component.Component, StringComparer.Ordinal)
            .Select(component => (component.Component, component.Observation, component.Receipt)));
        Assert.All(actual.Restored, component =>
        {
            Assert.Equal(ExpectedRun, component.Origin);
            Assert.Equal(actual.Export.Boundary, component.Boundary);
        });
    }

    /// <summary>Identity of the accepted candidate, source host and acceptance run that produced the evidence.</summary>
    private sealed record AcceptanceRun(string Candidate, string Host, string RunId);

    /// <summary>Evidence collected from provider runs, reviewed join, recovery export, and verified restore.</summary>
    private sealed record Evidence(ProviderRun[] Runs, JoinReadback Join, RecoveryCapture Export,
        RestoredComponent[] Restored);

    /// <summary>One candidate-bound regression or source migration result.</summary>
    private sealed record ProviderRun(string Kind, string Provider, AcceptanceRun Origin, string Project,
        string? Before, string? After, string Receipt, SeedTypedReadback? TypedSeed = null);

    /// <summary>Reviewed join commit and main readback from the frozen source test.</summary>
    private sealed record JoinReadback(AcceptanceRun Origin, string ImportHead, string MainHead,
        string[] ImportAncestors, string[] MainAncestors, string ReviewReceipt);

    /// <summary>Correlated export manifest data captured from one frozen project and its unchanged source.</summary>
    private sealed record RecoveryCapture(AcceptanceRun Origin, string Boundary, Branch[] Branches,
        string[] Domains, RecoveryBranchSnapshot[] BranchSnapshots, RetainedSource Source, string Receipt);

    /// <summary>Independently measured original SQLite source hashes across the recovery operation.</summary>
    private sealed record RetainedSource(string Path, string BeforeSha256, string AfterSha256);

    /// <summary>Preserved branch head and working-set observation.</summary>
    private sealed record Branch(string Name, string Head, string Draft);

    /// <summary>Independently read restored state with the identity, boundary and receipt of its source backup.</summary>
    private sealed record RestoredComponent(string Component, string Observation, AcceptanceRun Origin,
        string Boundary, string Receipt);
}