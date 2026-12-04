using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using static QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0.Phase0Task004NativeStateStore;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Executes the existing additive DTO and traceability assertions against disposable native stores.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B3/B4; FR-MCP-182 ac-LegacyIdsRemainValid;
/// TR-MCP-FEDERATION-009/011 and TEST-MCP-230/232. All transport and schemas belong to the fixture.
/// 2026-12-04: TASK-FEDPH0-004 B3 binds the existing composition assertions to one disposable host
/// with distinct standalone SQLite, enrolled Dolt, and operational SQLite registrations.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task004NativeDtoBoundaryTests(ITestOutputHelper output)
{
    /// <summary>Checks all 15 typed requests and verifies independent durable readbacks after each request and reopen.</summary>
    [Fact]
    public void AllDtoRequestsPreserveTypesScopeAndHistory()
    {
        var ownership = Environment.GetEnvironmentVariable(OwnershipVariable);
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Start and supply the owned Task004 Dolt instance.");
        var stores = new Phase0Task004NativeStateStore(ownership);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        Phase0Task004NativeDtoProbe.RegisterComposition(builder.Services, stores);
        using var host = builder.Build();
        var probe = host.Services.GetRequiredService<Phase0Task004NativeDtoProbe>();

        Phase0IdentityDtoBoundaryContract.AssertBoundary(probe);

        Assert.Equal(15, probe.Requests);
        Assert.Equal(2, probe.Refusals);
        output.WriteLine("15 native-backed typed requests, two refusals before store access, independent reopened state.");
        output.WriteLine("Retained file-backed standalone and operational stores at " + stores.ControlRoot);
    }
}

/// <summary>Routes local typed reads to the fixture's SQLite standalone/control stores and Dolt project.</summary>
/// <remarks>2026-11-24: FR-MCP-182 ac-LegacyIdsRemainValid, TR-MCP-FEDERATION-009/011, TEST-MCP-230/232.
/// This adapter has no shell or external transport capability. Only its explicit, store-scoped query routes execute.</remarks>
internal sealed class Phase0Task004NativeDtoProbe(Phase0Task004NativeStateStore stores, IServiceProvider requestStores) : IPhase0IdentityDtoProbe
{
    private const string Standalone = "dtostandalone";
    private const string Operational = "dtooperational";
    private const string Project = "dtoproject";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Phase0Task004NativeGrammar _grammar = new(["UC", "FR-MCP", "EXEC-TODO", "MEMORY-FACT"]);
    private (string Standalone, string Operational, string Main, string Working, string Staged) _baseline;
    private string _standalonePath = string.Empty;
    private string _operationalPath = string.Empty;
    private int _requestQueries;
    private int _refusedStoreQueries;
    private int _projectRequestQueries;

    /// <summary>Registers the three independently owned request stores in one disposable host.</summary>
    /// <param name="services">The disposable host's service registrations.</param>
    /// <param name="stores">The owned Dolt and SQLite stores used for fixture setup and independent readback.</param>
    /// <remarks>2026-12-04: TASK-FEDPH0-004 B3, TR-MCP-FEDERATION-009 and TEST-MCP-230.
    /// Request factories open fresh nonpooled connections so each command owns its connection lifetime.</remarks>
    internal static void RegisterComposition(IServiceCollection services, Phase0Task004NativeStateStore stores)
    {
        services.AddKeyedSingleton<Func<DbConnection>>(Standalone, (_, _) => () => stores.OpenLocal(Standalone));
        services.AddKeyedSingleton<Func<DbConnection>>(Operational, (_, _) => () => stores.OpenLocal(Operational));
        services.AddKeyedSingleton<Func<DbConnection>>(Project, (_, _) => () => stores.OpenDolt(Project));
        services.AddSingleton(provider => new Phase0Task004NativeDtoProbe(stores, provider));
    }

    /// <summary>Gets the count of routed contract requests, excluding independent observations.</summary>
    internal int Requests { get; private set; }

    /// <summary>Gets the count of refused contract requests.</summary>
    internal int Refusals { get; private set; }

    /// <inheritdoc />
    public void Prepare()
    {
        using (var db = stores.OpenLocal(Standalone, create: true))
        {
            _standalonePath = db.DataSource;
            Phase0Task004NativeStateStore.Execute(db, "CREATE TABLE use_case (id INTEGER PRIMARY KEY, title TEXT NOT NULL)");
            Phase0Task004NativeStateStore.Execute(db, "CREATE TABLE use_case_fr (id INTEGER PRIMARY KEY REFERENCES use_case(id), fr_id TEXT NOT NULL)");
            Phase0Task004NativeStateStore.Execute(db, "INSERT INTO use_case VALUES (@p0, @p1)", long.MaxValue, "existing numeric standalone");
            Phase0Task004NativeStateStore.Execute(db, "INSERT INTO use_case_fr VALUES (@p0, @p1)", long.MaxValue, "FR-MCP-007");
        }

        using (var db = stores.OpenLocal(Operational, create: true))
        {
            _operationalPath = db.DataSource;
            Phase0Task004NativeStateStore.Execute(db, "CREATE TABLE enrollment (project_id TEXT PRIMARY KEY, origin_tag TEXT NOT NULL)");
            Phase0Task004NativeStateStore.Execute(db, "INSERT INTO enrollment VALUES ('Atlas', 'LA')");
            Phase0Task004NativeStateStore.Execute(db, "CREATE TABLE issue_metadata (issue_number INTEGER PRIMARY KEY, repository TEXT NOT NULL)");
            Phase0Task004NativeStateStore.Execute(db, "INSERT INTO issue_metadata VALUES (87, 'sharpninja/McpServer')");
            Phase0Task004NativeStateStore.Execute(db, """
                CREATE TABLE handoff (
                    run_id TEXT PRIMARY KEY, request_id TEXT NOT NULL, git_sha TEXT NOT NULL, audit_version INTEGER NOT NULL,
                    origin_tag TEXT NOT NULL, kind TEXT NOT NULL, legacy_type TEXT NOT NULL, legacy_value TEXT NOT NULL,
                    source_text BLOB NOT NULL
                )
                """);
            Phase0Task004NativeStateStore.Execute(db, "INSERT INTO handoff VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8)",
                "handoff-7", "req-20261119T171310Z-prompt-5c2d", "64f098b2bdd9cdd5c04a4e6eb6bf727eaf85292d", 2,
                "LA", "Todo", "string", "ISSUE-87", Utf8.GetBytes("commit/PR/session/memory/document UC-7\r\ncafé 雪\n"));
        }

        stores.CreateDoltDatabase(Project);
        using (var db = stores.OpenDolt(Project))
        {
            Phase0Task004NativeStateStore.Execute(db, """
                CREATE TABLE dto_ref (
                    project_id VARBINARY(64) NOT NULL, origin_tag VARBINARY(2) NOT NULL, kind VARBINARY(32) NOT NULL,
                    canonical_id VARBINARY(128) NOT NULL, legacy_type VARBINARY(16), legacy_value VARBINARY(128),
                    display_label VARCHAR(128) NOT NULL, provenance VARCHAR(128) NOT NULL,
                    PRIMARY KEY (project_id, canonical_id),
                    UNIQUE KEY scoped_legacy (project_id, origin_tag, kind, legacy_type, legacy_value)
                )
                """);
            var canonical = _grammar.Format("UC", "LA", long.MaxValue)
                ?? throw new InvalidOperationException("Cannot generate the fixture's canonical use-case identity.");
            InsertReference(db, "UseCase", canonical, null, null);
            InsertReference(db, "UseCase", "UC-LA-101", "string", "007");
            InsertReference(db, "UseCase", "UC-LA-102", "string", "7");
            InsertReference(db, "UseCase", "UC-LA-103", "int64", "7");
            InsertReference(db, "Todo", "TODO-LA-104", "string", "ISSUE-87");
            Phase0Task004NativeStateStore.Execute(db, """
                CREATE TABLE trace_edge (
                    project_id VARBINARY(64) NOT NULL, use_case_id VARBINARY(128) NOT NULL,
                    fr_id VARCHAR(128) NOT NULL, flow_id VARCHAR(128) NOT NULL, step_id VARCHAR(128) NOT NULL,
                    sequence_number INT NOT NULL, step_number INT NOT NULL, version_number INT NOT NULL,
                    link_order INT NOT NULL, diagram_node VARCHAR(128) NOT NULL,
                    PRIMARY KEY (project_id, use_case_id),
                    FOREIGN KEY (project_id, use_case_id) REFERENCES dto_ref(project_id, canonical_id)
                )
                """);
            Phase0Task004NativeStateStore.Execute(db, "INSERT INTO trace_edge VALUES (@p0, @p1, 'FR-MCP-LG-1000', 'UC-FLOW-LA-001', 'UC-STEP-LA-001', 1000, 7, 2, 1, 'node-7')",
                Utf8.GetBytes("Atlas"), Utf8.GetBytes(canonical));
            Phase0Task004NativeStateStore.Execute(db, """
                CREATE TABLE requirement_layer (
                    project_id VARBINARY(64) NOT NULL, origin_tag VARBINARY(2) NOT NULL,
                    layer_key VARCHAR(128) NOT NULL, layer_order INT NOT NULL, requirement_id VARCHAR(128) NOT NULL,
                    PRIMARY KEY (project_id, layer_key)
                )
                """);
            Phase0Task004NativeStateStore.Execute(db, "INSERT INTO requirement_layer VALUES (@p0, @p1, 'local-project', 7, 'FR-MCP-LG-1000')",
                Utf8.GetBytes("Atlas"), Utf8.GetBytes("LA"));
            Phase0Task004NativeStateStore.Execute(db, "CALL DOLT_COMMIT('-A', '-m', 'Seed Task004 disposable typed boundary')");
        }

        _baseline = ReadFingerprints();
    }

    /// <inheritdoc />
    public Phase0DtoReply Execute(Phase0DtoCommand command)
    {
        Requests++;
        var queriesBefore = _requestQueries;
        var reply = command.ContractVersion == 1
            ? Dispatch(command)
            : new Phase0DtoReply(409, "unsupported_contract", null);
        if (reply.Status is 409 or 501)
        {
            Refusals++;
            _refusedStoreQueries += _requestQueries - queriesBefore;
        }

        return reply;
    }

    /// <inheritdoc />
    public Phase0DtoState ReadState()
    {
        long numeric;
        string history;
        using (var standalone = stores.OpenLocal(Standalone))
        using (var operational = stores.OpenLocal(Operational))
        {
            numeric = ReadOne(standalone, "SELECT id FROM use_case", row => row.GetInt64(0));
            history = ReadOne(operational, "SELECT source_text FROM handoff", row => Text(row, 0));
        }

        using var project = stores.OpenDolt(Project);
        var canonical = ReadOne(project, "SELECT canonical_id FROM dto_ref WHERE legacy_type IS NULL", row => Text(row, 0));
        var writes = ReadFingerprints() == _baseline ? 0 : 1;
        // The fixture has no shell executor. Negative dispatches are also required to leave every store untouched.
        return new Phase0DtoState(numeric, canonical, history, writes, _refusedStoreQueries, 0);
    }

    /// <inheritdoc />
    public void Reopen()
    {
        // Each read uses new, nonpooled connections. This extra full read disallows reseeding on reopen.
        Assert.Equal(_baseline, ReadFingerprints());
    }

    /// <summary>Chooses the explicit local query for each established command and rejects an unknown command.</summary>
    private Phase0DtoReply Dispatch(Phase0DtoCommand input)
    {
        if (input.Operation is "ReadVersioned" or "ResolveLegacy" or "ReadVersionedTraceability" or "ReadLayerProjection"
            or "ReadMixedOperationalReferences" or "ReadVersionedGuidance" or "ReadComposition")
        {
            var authorized = ReadRequest(Operational, "SELECT COUNT(*) FROM enrollment WHERE project_id = @p0",
                row => row.GetInt64(0), input.Project);
            if (authorized != 1)
            {
                return new Phase0DtoReply(403, "unauthorized_project", null);
            }
        }

        // The enrolled fixture has no legacy replay route.
        var body = input.Operation switch
        {
            "ReadStandalone" => ReadStandalone(input.NumericId, traceability: false),
            "ReadVersioned" => ReadReference(input, legacy: false),
            "ResolveLegacy" => ReadReference(input, legacy: true),
            "ReadExternalIssue" => ReadRequest(Operational, "SELECT issue_number, repository FROM issue_metadata WHERE issue_number = @p0",
                row => new JsonObject { ["issueNumber"] = row.GetInt64(0), ["repository"] = row.GetString(1) }, input.NumericId),
            "ReadStandaloneTraceability" => ReadStandalone(input.NumericId, traceability: true),
            "ReadVersionedTraceability" => ReadVersionedTraceability(input),
            "ReadLayerProjection" => ReadLayer(input),
            "ReadMixedOperationalReferences" => ReadHandoff(input),
            "ReadVersionedGuidance" => ReadGuidance(input),
            "ReadComposition" => ReadComposition(input),
            _ => null
        };
        return body is null ? new Phase0DtoReply(501, "unsupported_capability", null) : new Phase0DtoReply(200, null, body);
    }

    /// <summary>Reads the existing numeric identity or its stored requirement link from standalone SQLite.</summary>
    private JsonObject ReadStandalone(long? id, bool traceability)
        => traceability
            ? ReadRequest(Standalone, "SELECT use_case.id, use_case_fr.fr_id FROM use_case JOIN use_case_fr USING (id) WHERE use_case.id = @p0",
                row => new JsonObject { ["useCaseId"] = row.GetInt64(0), ["frId"] = row.GetString(1) }, id)
            : ReadRequest(Standalone, "SELECT id, title FROM use_case WHERE id = @p0",
                row => new JsonObject { ["id"] = row.GetInt64(0), ["title"] = row.GetString(1) }, id);

    /// <summary>Resolves one exact canonical or typed alias key from its project and origin scope.</summary>
    private JsonObject ReadReference(Phase0DtoCommand input, bool legacy)
    {
        const string select = """
            SELECT project_id, origin_tag, kind, canonical_id, legacy_type, legacy_value, display_label, provenance
            FROM dto_ref WHERE project_id = @p0 AND origin_tag = @p1 AND kind = @p2
            """;
        var project = Utf8.GetBytes(input.Project);
        var origin = Utf8.GetBytes(input.Origin);
        var kind = Utf8.GetBytes(input.Kind);
        return legacy
            ? ReadRequest(Project, select + " AND legacy_type = @p3 AND legacy_value = @p4",
                ReadReferenceRow, project, origin, kind, Bytes(input.LegacyType), Bytes(input.LegacyValue))
            : ReadRequest(Project, select + " AND canonical_id = @p3",
                ReadReferenceRow, project, origin, kind, Bytes(input.CanonicalId));
    }

    /// <summary>Builds the wire-shaped reference from the exact values returned by the native reader.</summary>
    private static JsonObject ReadReferenceRow(DbDataReader row) => new()
    {
        ["contractVersion"] = 1,
        ["projectId"] = Text(row, 0),
        ["originNodeId"] = Text(row, 1),
        ["entityKind"] = Text(row, 2),
        ["canonicalId"] = Text(row, 3),
        ["legacyType"] = row.IsDBNull(4) ? null : Text(row, 4),
        ["legacyValue"] = row.IsDBNull(5) ? null : Text(row, 5),
        ["displayLabel"] = row.GetString(6),
        ["provenance"] = row.GetString(7)
    };

    /// <summary>Reads the stored canonical graph link while preserving numeric content ordinals.</summary>
    private JsonObject ReadVersionedTraceability(Phase0DtoCommand input)
        => ReadRequest(Project, """
            SELECT project_id, use_case_id, fr_id, flow_id, step_id, sequence_number,
                   step_number, version_number, link_order, diagram_node
            FROM trace_edge WHERE project_id = @p0 AND use_case_id = @p1
            """, row => new JsonObject
        {
            ["projectId"] = Text(row, 0), ["useCaseId"] = Text(row, 1), ["frId"] = row.GetString(2),
            ["flowId"] = row.GetString(3), ["stepId"] = row.GetString(4), ["sequenceNumber"] = row.GetInt32(5),
            ["stepNumber"] = row.GetInt32(6), ["versionNumber"] = row.GetInt32(7), ["linkOrder"] = row.GetInt32(8),
            ["diagramNodeId"] = row.GetString(9)
        }, Utf8.GetBytes(input.Project), Bytes(input.CanonicalId));

    /// <summary>Reads the local layer key and derives creator metadata from the linked generated requirement ID.</summary>
    private JsonObject ReadLayer(Phase0DtoCommand input)
        => ReadRequest(Project, """
            SELECT project_id, origin_tag, layer_key, layer_order, requirement_id
            FROM requirement_layer WHERE project_id = @p0 AND origin_tag = @p1 AND layer_key = @p2
            """, row =>
        {
            var id = row.GetString(4);
            var requirement = _grammar.Parse(id) ?? throw new InvalidOperationException("Invalid linked requirement identity.");
            var family = requirement.Family.Split('-', 3);
            return new JsonObject
            {
                ["projectId"] = Text(row, 0), ["originNodeId"] = Text(row, 1), ["layerKey"] = row.GetString(2),
                ["order"] = row.GetInt32(3), ["requirementId"] = id, ["area"] = family[1],
                ["subarea"] = family.Length == 3 ? family[2] : null, ["creatorTag"] = requirement.Tag
            };
        }, Utf8.GetBytes(input.Project), Utf8.GetBytes(input.Origin), input.LegacyValue);

    /// <summary>Resolves a stored operational handoff's explicit alias in a separate project query.</summary>
    private JsonObject ReadHandoff(Phase0DtoCommand input)
    {
        var handoff = ReadRequest(Operational, """
            SELECT run_id, request_id, git_sha, audit_version, origin_tag, kind, legacy_type, legacy_value, source_text
            FROM handoff WHERE run_id = @p0
            """, row => (
                Body: new JsonObject
                {
                    ["runId"] = row.GetString(0), ["requestId"] = row.GetString(1), ["gitSha"] = row.GetString(2),
                    ["auditVersion"] = row.GetInt32(3), ["sourceText"] = Text(row, 8)
                },
                Reference: input with { Origin = row.GetString(4), Kind = row.GetString(5),
                    LegacyType = row.GetString(6), LegacyValue = row.GetString(7) }
            ), input.LegacyValue);
        handoff.Body["todoRef"] = ReadReference(handoff.Reference, legacy: true);
        return handoff.Body;
    }

    /// <summary>Shows numeric ordering from the existing fixture formatter and sorter using stored origin scope.</summary>
    private JsonObject ReadGuidance(Phase0DtoCommand input)
    {
        var origin = ReadRequest(Operational, "SELECT origin_tag FROM enrollment WHERE project_id = @p0",
            row => row.GetString(0), input.Project);
        var todo = SortedExamples("EXEC-TODO", origin);
        var memory = SortedExamples("MEMORY-FACT", origin);
        return new JsonObject
        {
            ["todo999"] = todo[0], ["todo1000"] = todo[1], ["memory999"] = memory[0], ["memory1000"] = memory[1],
            ["sort"] = "parsed-family/tag/numeric-sequence",
            ["legacyGuidanceRetained"] = ReadStandalone(long.MaxValue, traceability: false)["id"]?.GetValue<long>() == long.MaxValue,
            ["newNodeImplementation"] = false
        };
    }

    /// <summary>Runs generated guidance examples through the same numeric sorter as the fixture's identity contract.</summary>
    private IReadOnlyList<string> SortedExamples(string family, string origin)
        => _grammar.Sort([_grammar.Format(family, origin, 1000)!, _grammar.Format(family, origin, 999)!])
            ?? throw new InvalidOperationException("The guidance examples did not resolve in scope.");

    /// <summary>Observes the selected provider, scoped enrollment, separate stores and project replay refusal.</summary>
    private JsonObject ReadComposition(Phase0DtoCommand input)
    {
        using var project = OpenRequestStore(Project);
        using var standalone = OpenRequestStore(Standalone);
        using var operational = OpenRequestStore(Operational);
        var enrolled = ReadOne(operational, "SELECT project_id FROM enrollment WHERE project_id = @p0",
            row => row.GetString(0), input.Project);
        var standaloneCount = ReadOne(standalone, "SELECT COUNT(*) FROM use_case", row => row.GetInt64(0));
        var canonicalCount = ReadOne(project, "SELECT COUNT(*) FROM dto_ref WHERE project_id = @p0 AND legacy_type IS NULL",
            row => row.GetInt64(0), Utf8.GetBytes(enrolled));
        var handoffCount = ReadOne(operational, "SELECT COUNT(*) FROM handoff", row => row.GetInt64(0));
        var footprint = ReadOne(project, """
            SELECT COUNT(*) FROM information_schema.KEY_COLUMN_USAGE
            WHERE TABLE_SCHEMA = DATABASE() AND REFERENCED_TABLE_SCHEMA <> TABLE_SCHEMA
            """, row => row.GetInt64(0));
        var independent = ReadOne(standalone, "SELECT COUNT(*) FROM pragma_database_list WHERE name NOT IN ('main','temp')",
            row => row.GetInt64(0)) + ReadOne(operational, "SELECT COUNT(*) FROM pragma_database_list WHERE name NOT IN ('main','temp')",
            row => row.GetInt64(0));
        var projectReads = _projectRequestQueries;
        var denied = Dispatch(input with { Operation = "ReadVersioned", Project = "Unenrolled" });
        var rejectedBeforeProject = denied.Status == 403 && _projectRequestQueries == projectReads;
        var readsBeforeReplay = _requestQueries;
        var replay = Dispatch(input with { Operation = "LegacyApply" });
        _refusedStoreQueries += _requestQueries - readsBeforeReplay;
        return new JsonObject
        {
            ["projectId"] = enrolled,
            ["versionedProjectProvider"] = ReadOne(project, "SELECT DOLT_HASHOF_DB('WORKING')", row => row.GetString(0)).Length > 0 ? "Dolt" : null,
            ["standaloneProvider"] = ReadOne(standalone, "SELECT sqlite_version()", row => row.GetString(0)).Length > 0 ? "SQLite" : null,
            ["canonicalBoundaryBound"] = canonicalCount == 1,
            ["legacyReplayAllowedForVersionedProject"] = replay.Status == 200,
            ["localReads"] = standaloneCount == 1 && canonicalCount == 1 && project.DataSource == "127.0.0.1",
            ["workspaceAuthorizationRetained"] = enrolled == input.Project && rejectedBeforeProject,
            ["operationalStoresRetained"] = handoffCount == 1 && standalone.DataSource != operational.DataSource,
            ["crossStoreJoinCount"] = checked((int)(footprint + independent))
        };
    }

    /// <summary>Reads actual project refs through a fresh connection and hashes the closed SQLite files.</summary>
    private (string, string, string, string, string) ReadFingerprints()
    {
        using var project = stores.OpenDolt(Project);
        return (HashFile(_standalonePath), HashFile(_operationalPath),
            ReadOne(project, "SELECT DOLT_HASHOF('main')", row => row.GetString(0)),
            ReadOne(project, "SELECT DOLT_HASHOF_DB('WORKING')", row => row.GetString(0)),
            ReadOne(project, "SELECT DOLT_HASHOF_DB('STAGED')", row => row.GetString(0)));
    }

    /// <summary>Executes an explicit store-scoped request query and accounts for its effects at dispatch.</summary>
    private T ReadRequest<T>(string name, string sql, Func<DbDataReader, T> projectRow, params object?[] parameters)
    {
        using var db = OpenRequestStore(name);
        return ReadOne(db, sql, projectRow, parameters);
    }

    /// <summary>Records a request's store access independently of durable state readbacks.</summary>
    private DbConnection OpenRequestStore(string name)
    {
        _requestQueries++;
        if (string.Equals(name, Project, StringComparison.Ordinal))
        {
            _projectRequestQueries++;
        }

        return requestStores.GetRequiredKeyedService<Func<DbConnection>>(name)();
    }

    /// <summary>Reads exactly one native result, exposing missing or extra rows to the test.</summary>
    private static T ReadOne<T>(DbConnection db, string sql, Func<DbDataReader, T> projectRow, params object?[] parameters)
    {
        using var command = Command(db, sql, parameters);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read(), "The typed native query did not find a row.");
        var result = projectRow(reader);
        Assert.False(reader.Read(), "The typed native query returned an ambiguous second row.");
        return result;
    }

    /// <summary>Seeds the independent typed alias and canonical values into the native project schema.</summary>
    private static void InsertReference(DbConnection db, string kind, string id, string? legacyType, string? legacyValue)
        => Phase0Task004NativeStateStore.Execute(db, "INSERT INTO dto_ref VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7)",
            Utf8.GetBytes("Atlas"), Utf8.GetBytes("LA"), Utf8.GetBytes(kind), Utf8.GetBytes(id),
            Bytes(legacyType), Bytes(legacyValue), "User label UC-7", "reviewed-import-LA");

    /// <summary>Preserves typed legacy-key bytes when preparing native SQL parameters.</summary>
    private static byte[]? Bytes(string? text) => text is null ? null : Utf8.GetBytes(text);

    /// <summary>Decodes binary identifiers and history without using the SQL collation.</summary>
    private static string Text(DbDataReader row, int ordinal) => Utf8.GetString(row.GetFieldValue<byte[]>(ordinal));

    /// <summary>Fingerprints one retained SQLite file without opening a write handle.</summary>
    private static string HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
}