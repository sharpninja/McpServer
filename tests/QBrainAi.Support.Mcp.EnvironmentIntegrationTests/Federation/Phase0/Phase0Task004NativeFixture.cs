using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Transactions;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Persists the complete Task004 reference graph in an isolated native topology.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004 B2/B3; FR-MCP-182 ac-LegacyIdsRemainValid and FR-MCP-184
/// ac-BackgroundWritersDoNotDirtyVersionedBranch; TR-MCP-FEDERATION-009/011; TEST-MCP-230/232.
/// This feasibility schema tests the approved routing and reference shape ahead of the product contexts and migrations.</remarks>
internal sealed class Phase0Task004NativeFixture(Phase0Task004NativeStateStore stores) : IPhase0ReferenceManifestProbe
{
    private static readonly string[] Destinations = ["project", "control", "identity", "transaction"];
    private string? _unrelatedBaseline;
    private int _joins;
    private int _distributedTransactions;

    /// <summary>Stores the ordering, durable row data, and optional reference coordinates from a native read.</summary>
    private sealed record StoredRow(int Ordinal, JsonNode Body, string? ParentStore, string? ParentKey);

    /// <inheritdoc />
    public void Prepare(JsonObject source, JsonArray reviewedParents)
    {
        stores.CreateDoltDatabase("project");
        stores.CreateDoltDatabase("unrelated");
        foreach (var name in Destinations.Append("source").Append("unrelated"))
        {
            using var connection = Open(name, create: true);
            Write(connection, """
                CREATE TABLE fixture_rows (
                    area VARCHAR(32) NOT NULL,
                    row_key CHAR(64) NOT NULL,
                    ordinal INTEGER NOT NULL,
                    body LONGTEXT NOT NULL,
                    parent_store VARCHAR(16),
                    parent_key CHAR(64),
                    local_parent_area VARCHAR(32),
                    local_parent_key CHAR(64),
                    PRIMARY KEY (area, row_key),
                    FOREIGN KEY (local_parent_area, local_parent_key) REFERENCES fixture_rows (area, row_key)
                )
                """);
        }

        using var intake = Open("source");
        var manifest = source["manifest"]!.AsObject();
        SeedList(intake, "entities", manifest["entities"]!.AsArray());
        SeedList(intake, "relationships", manifest["relationships"]!.AsArray());
        Save(intake, "topology", "topology", 0, manifest["topology"]!);
        foreach (var (name, text) in source["history"]!.AsObject())
        {
            Save(intake, "history", name, 0, new JsonObject { ["name"] = name, ["text"] = text!.DeepClone() });
        }

        SeedList(intake, "original", source["references"]!.AsArray());
        var contextByEdge = source["references"]!.AsArray().ToDictionary(
            edge => Text(edge!, "edge"), edge => Text(edge!, "sourceContext"), StringComparer.Ordinal);
        var reviewIndex = 0;
        foreach (var reviewed in reviewedParents.Select(value => value!.AsObject()))
        {
            var target = reviewed["parent"]!.AsObject();
            var edge = Text(reviewed, "edge");
            var context = contextByEdge[edge];
            var destination = Destination(context, Text(target, "destination"));
            using var parentStore = Open(destination);
            Save(parentStore, "parent", Text(target, "rowHandle"), reviewIndex, target);
            Save(intake, "reviewed", edge, reviewIndex++, new JsonObject
            {
                ["store"] = destination,
                ["handle"] = Text(target, "rowHandle")
            });
        }

        using var unrelated = Open("unrelated");
        Save(unrelated, "unrelated", "sentinel", 0, new JsonObject
        {
            ["projectId"] = "Unrelated",
            ["content"] = "unrelated fixture content"
        });
        _unrelatedBaseline = Fingerprint(AsArray(Read(unrelated, "unrelated")));
    }

    /// <inheritdoc />
    public JsonObject ReadManifest()
    {
        using var intake = Open("source");
        return new JsonObject
        {
            ["entities"] = AsArray(Read(intake, "entities")),
            ["relationships"] = AsArray(Read(intake, "relationships")),
            ["topology"] = ReadOne(intake, "topology", "topology").Body
        };
    }

    /// <inheritdoc />
    public void ApplyReviewedMapping()
    {
        using var intake = Open("source");
        var entities = Read(intake, "entities").Select(row => row.Body).ToDictionary(
            entity => (Text(entity, "inputModel"), Text(entity, "name")),
            entity => Text(entity, "destination"));
        foreach (var original in Read(intake, "original"))
        {
            var edge = original.Body.AsObject();
            var context = Text(edge, "sourceContext");
            var destination = Destination(context, entities[(context, Text(edge, "dependent"))]);
            var originalParent = edge["target"];
            string? parentStore = null;
            string? parentHandle = null;
            if (originalParent is not null)
            {
                var review = ReadOne(intake, "reviewed", Text(edge, "edge")).Body;
                parentStore = Text(review, "store");
                parentHandle = Text(review, "handle");
                using var parentConnection = Open(parentStore);
                var parent = ReadOne(parentConnection, "parent", parentHandle).Body;
                if (!JsonNode.DeepEquals(originalParent["originalTypedKey"], parent["originalTypedKey"])
                    || Text(edge, "projectId") != Text(parent, "projectId")
                    || Text(edge, "originNodeId") != Text(parent, "originNodeId"))
                {
                    throw new InvalidOperationException("The reviewed parent's keys or scope do not match the source reference.");
                }
            }
            else if (edge["required"]!.GetValue<bool>()
                || !edge["sourceTypedValues"]!.AsArray().Any(part => part!["value"] is null))
            {
                throw new InvalidOperationException("Only an optional relationship with a nullable component may have no parent.");
            }

            edge.Remove("target");
            using var target = Open(destination);
            var localParent = parentStore == destination && Text(edge, "routing").StartsWith("Retain FK", StringComparison.Ordinal);
            Save(target, "target", Text(edge, "edge"), original.Ordinal, edge, parentStore, parentHandle, localParent);
        }
    }

    /// <inheritdoc />
    public JsonObject ReadReferences()
    {
        using var source = Open("source");
        var originals = AsArray(Read(source, "original"));
        var history = new JsonObject(Read(source, "history").Select(row =>
            new KeyValuePair<string, JsonNode?>(Text(row.Body, "name"), row.Body["text"]!.DeepClone())));
        var sourceFingerprint = Fingerprint(new JsonObject
        {
            ["manifest"] = ReadManifest(),
            ["references"] = originals.DeepClone(),
            ["history"] = history.DeepClone()
        });

        var classification = ReadManifest()["entities"]!.AsArray().ToDictionary(
            entity => (Text(entity!, "inputModel"), Text(entity!, "name")),
            entity => Text(entity!, "destination"));
        var imported = new List<StoredRow>();
        var crossDatabaseForeignKeys = 0;
        foreach (var destination in Destinations)
        {
            using var target = Open(destination);
            foreach (var edge in Read(target, "target"))
            {
                var context = Text(edge.Body, "sourceContext");
                var disposition = classification[(context, Text(edge.Body, "dependent"))];
                if (destination != Destination(context, disposition))
                {
                    throw new InvalidOperationException("A reopened reference was found in the wrong physical store.");
                }

                imported.Add(edge);
            }

            if (destination == "project")
            {
                using var command = Observe(target, """
                    SELECT COUNT(*) FROM information_schema.KEY_COLUMN_USAGE
                    WHERE TABLE_SCHEMA = DATABASE() AND REFERENCED_TABLE_SCHEMA <> TABLE_SCHEMA
                    """);
                crossDatabaseForeignKeys += Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            else
            {
                using var command = Observe(target, "PRAGMA database_list");
                using var readers = command.ExecuteReader();
                while (readers.Read())
                {
                    if (readers.GetString(1) is not ("main" or "temp"))
                    {
                        throw new InvalidOperationException("An independent local context unexpectedly has another database attached.");
                    }
                }
            }
        }

        foreach (var row in imported)
        {
            if (row.ParentStore is { } parentStore && row.ParentKey is { } parentKey)
            {
                using var parentConnection = Open(parentStore);
                var parent = ReadOneByKey(parentConnection, "parent", parentKey).Body;
                if (parentStore != Destination(Text(row.Body, "sourceContext"), Text(parent, "destination")))
                {
                    throw new InvalidOperationException("A reopened parent was found in the wrong physical store.");
                }

                row.Body["target"] = parent;
            }
            else
            {
                row.Body["target"] = null;
            }
        }

        using var unrelated = Open("unrelated");
        var unrelatedActual = Fingerprint(AsArray(Read(unrelated, "unrelated")));
        return new JsonObject
        {
            ["references"] = imported.Count == 0 ? originals : AsArray(imported.OrderBy(row => row.Ordinal)),
            ["history"] = history,
            ["sourceFingerprint"] = sourceFingerprint,
            ["unrelatedProjectFingerprint"] = unrelatedActual == _unrelatedBaseline ? "unrelated-project-unchanged" : unrelatedActual,
            ["crossDatabaseForeignKeys"] = crossDatabaseForeignKeys,
            ["crossDatabaseJoins"] = _joins,
            ["distributedTransactions"] = _distributedTransactions
        };
    }

    /// <inheritdoc />
    public void Reopen()
    {
        // Every previous operation disposed its nonpooled connection. Validate that all databases still open
        // independently and expose the existing table without invoking setup or resetting any row.
        foreach (var name in Destinations.Append("source").Append("unrelated"))
        {
            using var connection = Open(name);
            using var command = Observe(connection, "SELECT COUNT(*) FROM fixture_rows");
            Assert.NotNull(command.ExecuteScalar());
        }
    }

    /// <summary>Resolves an entity disposition to its physical fixture context.</summary>
    private static string Destination(string context, string disposition) => context switch
    {
        "identity-ef-model.json" => "identity",
        "transaction-ef-model.json" => "transaction",
        _ when disposition == "ProjectVersioned" => "project",
        _ => "control"
    };

    /// <summary>Opens exactly one server or file database for a store-local operation.</summary>
    private DbConnection Open(string name, bool create = false) => name is "project" or "unrelated"
        ? stores.OpenDolt(name)
        : stores.OpenLocal(name, create);

    /// <summary>Writes all members in their original sequence.</summary>
    private void SeedList(DbConnection connection, string area, JsonArray values)
    {
        for (var index = 0; index < values.Count; index++)
        {
            Save(connection, area, index.ToString(CultureInfo.InvariantCulture), index, values[index]!);
        }
    }

    /// <summary>Persists one row and the appropriate local foreign key or soft-reference coordinates.</summary>
    private void Save(DbConnection connection, string area, string key, int ordinal, JsonNode body,
        string? parentStore = null, string? parentHandle = null, bool localParent = false)
    {
        var parentKey = parentHandle is null ? null : Hash(parentHandle);
        Write(connection, """
            INSERT INTO fixture_rows (area, row_key, ordinal, body, parent_store, parent_key, local_parent_area, local_parent_key)
            VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7)
            """, area, Hash(key), ordinal, body.ToJsonString(), parentStore, parentKey,
            localParent ? "parent" : null, localParent ? parentKey : null);
    }

    /// <summary>Reads all rows from one store in the persisted order.</summary>
    private IReadOnlyList<StoredRow> Read(DbConnection connection, string area)
    {
        using var command = Observe(connection,
            "SELECT ordinal, body, parent_store, parent_key FROM fixture_rows WHERE area = @p0 ORDER BY ordinal", area);
        using var reader = command.ExecuteReader();
        var rows = new List<StoredRow>();
        while (reader.Read())
        {
            rows.Add(Materialize(reader));
        }

        return rows;
    }

    /// <summary>Reads a uniquely identified row from one independently opened store.</summary>
    private StoredRow ReadOne(DbConnection connection, string area, string key) => ReadOneByKey(connection, area, Hash(key));

    /// <summary>Reads a row using its persisted key and rejects a missing reference.</summary>
    private StoredRow ReadOneByKey(DbConnection connection, string area, string key)
    {
        using var command = Observe(connection,
            "SELECT ordinal, body, parent_store, parent_key FROM fixture_rows WHERE area = @p0 AND row_key = @p1", area, key);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException($"Task004 fixture row missing from {area}.");
        }

        return Materialize(reader);
    }

    /// <summary>Decodes native row columns without consulting the expected fixture snapshot.</summary>
    private static StoredRow Materialize(DbDataReader reader) => new(reader.GetInt32(0), JsonNode.Parse(reader.GetString(1))!,
        reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3));

    /// <summary>Executes a covered native write and collects its boundary observations.</summary>
    private void Write(DbConnection connection, string sql, params object?[] values)
    {
        using var command = Observe(connection, sql, values);
        command.ExecuteNonQuery();
    }

    /// <summary>Records whether a routed statement asks for a join or participates in an ambient distributed transaction.</summary>
    private DbCommand Observe(DbConnection connection, string sql, params object?[] values)
    {
        // All fixture commands are single-store statements; a newly introduced SQL join must be explicitly accounted for.
        if (sql.Contains(" JOIN ", StringComparison.OrdinalIgnoreCase))
        {
            _joins++;
        }

        if (Transaction.Current?.TransactionInformation.DistributedIdentifier is { } distributedId && distributedId != Guid.Empty)
        {
            _distributedTransactions++;
        }

        return Phase0Task004NativeStateStore.Command(connection, sql, values);
    }

    /// <summary>Projects independently read rows back into the pinned observation order.</summary>
    private static JsonArray AsArray(IEnumerable<StoredRow> rows) => new(rows.Select(row => row.Body).ToArray());

    /// <summary>Reads one required string member from a stored fixture row.</summary>
    private static string Text(JsonNode node, string name) => node[name]!.GetValue<string>();

    /// <summary>Computes the canonical hash from the current persisted native rows.</summary>
    private static string Fingerprint(JsonNode node) => Hash(Phase0ReferenceManifestContract.Canonical(node));

    /// <summary>Creates a fixed-width SQL row key, retaining the original identity inside the row.</summary>
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
