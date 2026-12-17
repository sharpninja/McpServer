using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using QBrainAi.Support.Mcp.Storage.Entities;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Assembles an immutable seed manifest from independently inspected frozen source evidence.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected, FR-MCP-182 ac-LegacyCollisionPreservesReferences
/// and ac-DifferentIdsSameTodoDetected, FR-MCP-FED-BACKFILL-001 review20261110-1;
/// TR-MCP-FEDERATION-009/014, TR-MCP-FED-BACKFILL-001, TEST-MCP-230/235 and TEST-MCP-FED-BACKFILL-001.</remarks>
internal static class FederationSeedMigrationPlanner
{
    /// <summary>Builds the immutable seed manifest from the actual frozen source catalog and admitted rows.</summary>
    /// <param name="source">Read-only consistent snapshot opened by the migration host.</param>
    /// <param name="inputs">Resolved source and target metadata, writer policy and reviewed identity decisions.</param>
    /// <param name="catalog">Approved physical tables and columns reconciled to the legacy and project models.</param>
    /// <param name="projections">Reviewed ordered column projections and project scope for the selected source schema.</param>
    /// <param name="cancellationToken">Cancels read-only inspection before a plan is returned.</param>
    /// <returns>The plan with physical counts and the digests of admitted project or audit rows.</returns>
    /// <exception cref="InvalidOperationException">A table or writer cannot be classified, or a required mapping is missing.</exception>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected, FR-MCP-FED-BACKFILL-001 review20261110-1;
    /// TR-MCP-FEDERATION-014, TR-MCP-FED-BACKFILL-001; TEST-MCP-235 and TEST-MCP-FED-BACKFILL-001.</remarks>
    internal static async Task<FederationMigrationManifest> CreatePlanAsync(
        FederationFrozenMigrationSource source, FederationMigrationPlanInput inputs,
        ImmutableDictionary<string, FederationSeedTableRule> catalog,
        ImmutableDictionary<string, FederationMigrationProjection> projections, CancellationToken cancellationToken) =>
        (await InspectSourceAsync(source, inputs, catalog, projections, cancellationToken).ConfigureAwait(false)).Manifest;

    /// <summary>Collects native source TODO facts alongside the manifest for authorized peer comparison.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    internal static async Task<FederationSeedSourceInspection> InspectSourceAsync(
        FederationFrozenMigrationSource source, FederationMigrationPlanInput inputs,
        ImmutableDictionary<string, FederationSeedTableRule> catalog,
        ImmutableDictionary<string, FederationMigrationProjection> projections, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(projections);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputs.SourceWorkspaceId);
        if (source.Provider != inputs.Provider || !inputs.Tables.IsDefaultOrEmpty)
            throw new InvalidOperationException("Frozen source inventory must come from the selected snapshot.");
        if (inputs.Writers.IsDefault || inputs.Aliases.IsDefault || inputs.Todos.IsDefault)
            throw new ArgumentException("Writer inventory and identity evidence must be explicitly supplied.", nameof(inputs));

        if (source.Provider == McpDatabaseProviderKind.Sqlite)
            await source.VerifySqliteFingerprintAsync(inputs.SourceFingerprint, cancellationToken).ConfigureAwait(false);

        // Reject unknown application writers, triggers, tables and columns before reading any table content.
        var triggers = await source.ReadTriggerWritersAsync(cancellationToken).ConfigureAwait(false);
        var writers = inputs.Writers.AddRange(triggers);
        _ = ClassifyWriters(writers, inputs.WriterPolicies);
        var tables = await source.ReadTablesAsync(cancellationToken).ConfigureAwait(false);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            var name = table.QualifiedName;
            if (!names.Add(name))
                throw new InvalidOperationException($"Ambiguous physical source table '{name}'.");
            if (!catalog.TryGetValue(name, out var rule))
                throw new InvalidOperationException($"Unclassified migration table '{name}'.");

            await source.VerifyColumnRosterAsync(table, rule.PhysicalColumns, cancellationToken).ConfigureAwait(false);
            if (rule.Policy.Disposition is FederationMigrationDisposition.Project or FederationMigrationDisposition.Audit &&
                (!projections.TryGetValue(name, out var projection) ||
                 !projection.Columns.SequenceEqual(rule.AdmittedColumns) ||
                 (rule.Projection is { } approved &&
                  (approved.ProjectColumn != projection.ProjectColumn ||
                   approved.RowScope != projection.RowScope || approved.SchemaIdentity != projection.SchemaIdentity))))
                throw new InvalidOperationException($"Missing or unapproved migration projection for table '{name}'.");
        }

        var missing = catalog.Where(pair => !pair.Value.MayBeAbsent && !names.Contains(pair.Key))
            .Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray();
        if (missing.Length != 0)
            throw new InvalidOperationException($"Missing required frozen source tables: {string.Join(", ", missing)}.");

        foreach (var table in tables.Where(table => catalog[table.QualifiedName].MustBeEmpty))
        {
            if (await source.CountRowsAsync(table, cancellationToken).ConfigureAwait(false) != 0)
                throw new InvalidOperationException($"Frozen source has an active writer in '{table.QualifiedName}'.");
        }

        if (source.Provider != McpDatabaseProviderKind.Sqlite)
        {
            var observed = await source.ReadContentFingerprintAsync(
                tables.Select(table => (table, catalog[table.QualifiedName].PhysicalColumns)), cancellationToken).ConfigureAwait(false);
            if (!string.Equals(inputs.SourceFingerprint, observed, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("migration_source_changed");
        }

        var history = tables.Where(table => table.Table == "__EFMigrationsHistory").ToArray();
        string? historyDigest = null;
        if (history.Length != 0 || !inputs.ExpectedSourceMigrations.IsDefault)
        {
            if (history.Length != 1 || inputs.ExpectedSourceMigrations.IsDefaultOrEmpty)
                throw new InvalidOperationException("An owned migration history is required for the frozen source.");

            historyDigest = await VerifySourceHistoryAsync(source, history[0], inputs, cancellationToken).ConfigureAwait(false);
        }

        foreach (var workspaces in tables.Where(table => table.Table == "Workspaces"))
        {
            var scope = new FederationMigrationSourceScope("WorkspaceId", inputs.SourceWorkspaceId);
            var observed = await source.ReadProjectionAsync(
                workspaces, "legacy-workspace-key-v1", [new("WorkspaceId", FederationMigrationValueKind.Text)],
                scope, cancellationToken).ConfigureAwait(false);
            if (observed.Rows != 1)
                throw new InvalidOperationException("The registered workspace is missing or ambiguous in the frozen source.");
        }

        var memoryProjections = tables
            .Where(table => projections.TryGetValue(table.QualifiedName, out var projection) &&
                projection.RowScope != FederationMigrationRowScope.Workspace)
            .Select(table => (Table: table, Projection: projections[table.QualifiedName]))
            .ToDictionary(item => item.Projection.RowScope);
        var memoryRows = ImmutableDictionary<FederationMigrationTableName, ImmutableArray<object?[]>>.Empty;
        if (memoryProjections.Count != 0)
        {
            var canMigrate = inputs.IsPortableMemoryValue
                ?? throw new InvalidOperationException("A server memory portability policy is required.");
            memoryRows = await FederationSeedMemoryScope.ReadAsync(
                source, memoryProjections, inputs.SourceWorkspaceId, canMigrate, cancellationToken).ConfigureAwait(false);
        }

        var inventory = ImmutableArray.CreateBuilder<FederationMigrationSourceTable>(tables.Length);
        var emptyDigest = FederationMigrationRowDigest.HashTable([]);
        foreach (var table in tables)
        {
            var name = table.QualifiedName;
            var count = await source.CountRowsAsync(table, cancellationToken).ConfigureAwait(false);
            var rule = catalog[name];
            if (rule.Policy.Disposition is FederationMigrationDisposition.Project or FederationMigrationDisposition.Audit)
            {
                var projection = projections[name];
                var hasSelectedRows = memoryRows.TryGetValue(table, out var selected);
                if (table.Table == FederationPortableWorkspace.TableName)
                {
                    // 2026-12-08: FR-MCP-FED-WSSYNC-001 review20261110-3; TEST-MCP-235.
                    selected = await FederationPortableWorkspace.ReadAsync(source, table, projection,
                        inputs.SourceWorkspaceId, inputs.SanitizePortableText, cancellationToken).ConfigureAwait(false);
                    hasSelectedRows = true;
                }
                if (hasSelectedRows)
                {
                    var digest = FederationMigrationRowDigest.HashTable(selected.Select(
                        row => FederationMigrationRowDigest.HashRow(projection.SchemaIdentity, row)));
                    inventory.Add(new(name, count, selected.Length, digest, projection, rule.PhysicalColumns));
                    continue;
                }

                var column = projection.ProjectColumn
                    ?? throw new InvalidOperationException($"No direct workspace projection for table '{name}'.");
                var scope = new FederationMigrationSourceScope(column, inputs.SourceWorkspaceId);
                var (rows, typedDigest) = await source.ReadProjectionAsync(
                    table, projection.SchemaIdentity, projection.Columns, scope, cancellationToken).ConfigureAwait(false);
                inventory.Add(new(name, count, rows, typedDigest, projection, rule.PhysicalColumns));
            }
            else
            {
                var digest = table.Table == "__EFMigrationsHistory" ? historyDigest! : emptyDigest;
                inventory.Add(new(name, count, 0, digest, PhysicalColumns: rule.PhysicalColumns));
            }
        }

        var candidates = inputs.Todos;
        ImmutableArray<FederationMigrationTodo> facts = [];
        if (inputs.SourceOriginNodeId is { } origin)
        {
            if (candidates.Any(todo => string.Equals(todo.OriginNodeId, origin, StringComparison.Ordinal)))
                throw new InvalidOperationException("The current source TODO inventory must come from the frozen snapshot.");

            var todo = tables.Single(table => table.Table == "TodoItems");
            var lists = tables.Single(table => table.Table == "TodoItemListItems");
            facts = await ReadTodoFactsAsync(source, todo, lists, inputs.SourceWorkspaceId, origin,
                inputs.Aliases, cancellationToken).ConfigureAwait(false);
            candidates = candidates.AddRange(facts);
        }

        if (source.Provider == McpDatabaseProviderKind.Sqlite)
            await source.VerifySqliteFingerprintAsync(inputs.SourceFingerprint, cancellationToken).ConfigureAwait(false);

        return new(CreatePlan(inputs with
        {
            Tables = inventory.MoveToImmutable(),
            TablePolicies = catalog.ToImmutableDictionary(pair => pair.Key, pair => pair.Value.Policy, StringComparer.Ordinal),
            Writers = writers,
            Todos = candidates,
        }), facts);
    }

    /// <summary>Verifies the frozen provider history and hashes its observed rows for the manifest.</summary>
    /// <param name="source">The same transaction used to verify the physical catalog.</param>
    /// <param name="history">Verified table holding the original EF migration history.</param>
    /// <param name="inputs">Selected legacy schema and its ordered installed migrations.</param>
    /// <param name="cancellationToken">Cancels the provider history read.</param>
    /// <returns>The canonical digest of the preserved provider migration rows.</returns>
    /// <exception cref="InvalidOperationException">The actual history is invalid or selects another schema.</exception>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    private static async Task<string> VerifySourceHistoryAsync(
        FederationFrozenMigrationSource source, FederationMigrationTableName history,
        FederationMigrationPlanInput inputs, CancellationToken cancellationToken)
    {
        ImmutableArray<FederationMigrationColumn> columns =
        [
            new("MigrationId", FederationMigrationValueKind.Text),
            new("ProductVersion", FederationMigrationValueKind.Text),
        ];
        var observed = new SortedDictionary<string, string>(StringComparer.Ordinal);
        await foreach (var row in source.ReadRowsAsync(history, columns, null, cancellationToken).ConfigureAwait(false))
        {
            if (row[0] is not string id || string.IsNullOrWhiteSpace(id) ||
                row[1] is not string version || string.IsNullOrWhiteSpace(version) ||
                !observed.TryAdd(id, FederationMigrationRowDigest.HashRow("legacy-ef-history-v1", row)))
                throw new InvalidOperationException("The frozen source migration history contains an invalid row.");
        }

        if (!observed.Keys.SequenceEqual(inputs.ExpectedSourceMigrations, StringComparer.Ordinal) ||
            !string.Equals(inputs.SourceSchema, observed.Keys.Last(), StringComparison.Ordinal))
            throw new InvalidOperationException("The frozen source migration history does not match the selected schema.");

        return FederationMigrationRowDigest.HashTable(observed.Values);
    }

    /// <summary>Reads the duplicate-candidate facts directly from one preserved legacy TODO graph.</summary>
    /// <param name="source">Read-only source whose physical table roster has been validated.</param>
    /// <param name="todoTable">Physical table mapped to the legacy TODO entity.</param>
    /// <param name="listTable">Physical table mapped to the TODO child list entity.</param>
    /// <param name="workspaceId">Exact workspace controlling which rows are eligible.</param>
    /// <param name="origin">Source node used to qualify legacy IDs.</param>
    /// <param name="reviewedAliases">Previously reviewed identity decisions for the project.</param>
    /// <param name="cancellationToken">Cancels reads before returning candidate data.</param>
    /// <returns>TODO identities and authored title, description, and dependencies for comparison.</returns>
    /// <remarks>2026-12-08: FR-MCP-182 ac-DifferentIdsSameTodoDetected; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    internal static async Task<ImmutableArray<FederationMigrationTodo>> ReadTodoFactsAsync(
        FederationFrozenMigrationSource source, FederationMigrationTableName todoTable, FederationMigrationTableName listTable,
        string workspaceId, string origin, ImmutableArray<FederationMigrationAlias> reviewedAliases,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);
        var scope = new FederationMigrationSourceScope("WorkspaceId", workspaceId);
        var aliases = OrderReviewedAliases(reviewedAliases).ToDictionary(
            alias => (alias.OriginNodeId, alias.EntityKind, alias.LegacyId), alias => alias.CanonicalId);
        var facts = new Dictionary<string, (string Title, SortedDictionary<int, string> Description,
            List<string> Dependencies, List<string> RequestedHumanIds)>(StringComparer.Ordinal);
        await foreach (var row in source.ReadRowsAsync(todoTable,
            [new("Id", FederationMigrationValueKind.Text), new("Title", FederationMigrationValueKind.Text)],
            scope, cancellationToken).ConfigureAwait(false))
        {
            var id = RequireTodoField<string>(row[0], "Id");
            var title = RequireTodoField<string>(row[1], "Title");
            if (!facts.TryAdd(id, (title, [], [], [])))
                throw new InvalidOperationException("ambiguous_legacy_id");
        }

        await foreach (var row in source.ReadRowsAsync(listTable,
            [
                new("TodoId", FederationMigrationValueKind.Text),
                new("ListType", FederationMigrationValueKind.Text),
                new("Ordinal", FederationMigrationValueKind.Int32),
                new("Value", FederationMigrationValueKind.Text),
            ], scope, cancellationToken).ConfigureAwait(false))
        {
            var id = RequireTodoField<string>(row[0], "TodoId");
            var kind = RequireTodoField<string>(row[1], "ListType");
            if (!facts.TryGetValue(id, out var todo))
                throw new InvalidOperationException($"The source TODO '{id}' has an orphaned list reference.");

            if (kind == "Description")
            {
                var ordinal = RequireTodoField<int>(row[2], "Ordinal");
                if (!todo.Description.TryAdd(ordinal, RequireTodoField<string>(row[3], "Value")))
                    throw new InvalidOperationException($"The source TODO '{id}' has conflicting description ordinals.");
            }
            else if (kind == "DependsOn")
            {
                var dependency = RequireTodoField<string>(row[3], "Value");
                todo.Dependencies.Add(aliases.GetValueOrDefault((origin, "EXEC-TODO", dependency), dependency));
            }
            else if (kind == TodoItemListItemEntity.FederationHumanIdListType)
            {
                todo.RequestedHumanIds.Add(RequireTodoField<string>(row[3], "Value"));
            }
        }

        return [.. facts.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
            new FederationMigrationTodo(origin, pair.Key, pair.Value.Title,
                string.Join('\n', pair.Value.Description.Values), [.. pair.Value.Dependencies])
            {
                RequestedHumanIds = [.. pair.Value.RequestedHumanIds],
            })];
    }

    private static T RequireTodoField<T>(object? value, string column) =>
        value is T typed ? typed : throw new InvalidOperationException($"Missing source TODO value in '{column}'.");

    /// <summary>Classifies the complete inventory, validates reviewed aliases and emits duplicate evidence.</summary>
    /// <param name="input">Frozen provider facts and explicitly approved transformation policy.</param>
    /// <returns>The deterministic immutable plan.</returns>
    /// <exception cref="InvalidOperationException">The original provider or frozen source classification is invalid.</exception>
    internal static FederationMigrationManifest CreatePlan(FederationMigrationPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.ProjectId == Guid.Empty || input.MigrationId == Guid.Empty)
            throw new ArgumentException("A project and a migration identifier are required.", nameof(input));
        if (input.Provider is not (McpDatabaseProviderKind.Sqlite or McpDatabaseProviderKind.PostgreSql or McpDatabaseProviderKind.SqlServer))
            throw new InvalidOperationException("unsupported_provider");

        ArgumentException.ThrowIfNullOrWhiteSpace(input.SourceWorkspaceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.SourceSchema);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TargetSchema);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.SourceFingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.TransformationRevision);
        if (input.Tables.IsDefaultOrEmpty || input.Writers.IsDefault || input.Aliases.IsDefault || input.Todos.IsDefault)
            throw new ArgumentException("Source inventory and policy must be explicitly supplied.", nameof(input));

        var tables = ClassifyTables(input.Tables, input.TablePolicies);
        var writers = ClassifyWriters(input.Writers, input.WriterPolicies);
        var aliases = OrderReviewedAliases(input.Aliases);
        var duplicates = FindDuplicates(input.Todos);
        var collisions = FindLegacyCollisions(input.Todos, aliases);
        return new(
            input.MigrationId,
            input.ProjectId,
            input.SourceWorkspaceId,
            input.Provider,
            input.SourceSchema,
            input.TargetSchema,
            input.SourceFingerprint,
            input.TransformationRevision,
            HashManifest(input, tables, writers, aliases, duplicates, collisions),
            tables,
            writers,
            aliases,
            duplicates)
        {
            SourceOriginNodeId = input.SourceOriginNodeId,
            SourceBackupFingerprint = input.SourceBackupFingerprint,
            LegacyCollisions = collisions,
            PromotedSessions = input.PromotedSessionReceipts,
            PeerSnapshots = [.. input.PeerSnapshots.OrderBy(peer => peer.OriginNodeId, StringComparer.Ordinal)],
        };
    }

    /// <summary>Rechecks the source and manifest revision before any target batch can be admitted.</summary>
    /// <param name="original">The retained manifest approved for the attempt.</param>
    /// <param name="observed">A newly planned view of the selected source and transformation revision.</param>
    /// <exception cref="InvalidOperationException">Selection changed after the attempt was created.</exception>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ChangedSnapshotRejected; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static void RequireSamePlan(FederationMigrationManifest original, FederationMigrationManifest observed)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(observed);
        if (!string.Equals(original.SourceFingerprint, observed.SourceFingerprint, StringComparison.Ordinal))
            throw new InvalidOperationException("migration_source_changed");
        if (!string.Equals(original.ManifestHash, observed.ManifestHash, StringComparison.Ordinal))
            throw new InvalidOperationException("migration_verification_failed");
        RequireReviewedCollisions(observed);
    }

    /// <summary>Refuses a seed when multiple retained source origins still share an ambiguous legacy ID.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    internal static void RequireReviewedCollisions(FederationMigrationManifest manifest)
    {
        if (manifest.LegacyCollisions.Any(collision => collision.ReviewedCanonicalIds.IsEmpty))
            throw new InvalidOperationException("ambiguous_legacy_id");
    }

    private static ImmutableArray<FederationMigrationTablePlan> ClassifyTables(
        ImmutableArray<FederationMigrationSourceTable> tables,
        ImmutableDictionary<string, FederationMigrationPolicy> policies)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = ImmutableArray.CreateBuilder<FederationMigrationTablePlan>(tables.Length);
        foreach (var table in tables.OrderBy(table => table.Name, StringComparer.Ordinal))
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(table.Name);
            ArgumentException.ThrowIfNullOrWhiteSpace(table.TypedHash);
            if (!seen.Add(table.Name) || table.Rows < 0 || table.ProjectRows < 0 || table.ProjectRows > table.Rows)
                throw new InvalidOperationException($"Invalid migration inventory for table '{table.Name}'.");

            var policy = ReadPolicy(policies, "table", table.Name);
            result.Add(new(table, policy));
        }

        return result.MoveToImmutable();
    }

    private static ImmutableSortedDictionary<string, FederationMigrationPolicy> ClassifyWriters(
        ImmutableArray<string> writers,
        ImmutableDictionary<string, FederationMigrationPolicy> policies)
    {
        var result = ImmutableSortedDictionary.CreateBuilder<string, FederationMigrationPolicy>(StringComparer.Ordinal);
        foreach (var writer in writers)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(writer);
            if (result.ContainsKey(writer))
                throw new InvalidOperationException($"Duplicate migration writer '{writer}'.");

            result.Add(writer, ReadPolicy(policies, "writer", writer));
        }

        return result.ToImmutable();
    }

    private static FederationMigrationPolicy ReadPolicy(
        ImmutableDictionary<string, FederationMigrationPolicy> policies,
        string kind,
        string name)
    {
        if (!policies.TryGetValue(name, out var policy) || !Enum.IsDefined(policy.Disposition) ||
            string.IsNullOrWhiteSpace(policy.Reason))
            throw new InvalidOperationException($"Unclassified migration {kind} '{name}'.");

        return policy;
    }

    private static ImmutableArray<FederationMigrationAlias> OrderReviewedAliases(
        ImmutableArray<FederationMigrationAlias> aliases)
    {
        var seen = new HashSet<(string Origin, string Entity, string Legacy)>();
        foreach (var alias in aliases)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(alias.OriginNodeId);
            ArgumentException.ThrowIfNullOrWhiteSpace(alias.EntityKind);
            ArgumentException.ThrowIfNullOrWhiteSpace(alias.LegacyId);
            ArgumentException.ThrowIfNullOrWhiteSpace(alias.CanonicalId);
            ArgumentException.ThrowIfNullOrWhiteSpace(alias.ReviewId);
            if (!seen.Add((alias.OriginNodeId, alias.EntityKind, alias.LegacyId)))
                throw new InvalidOperationException("ambiguous_legacy_id");
        }

        return [.. aliases.OrderBy(alias => alias.OriginNodeId, StringComparer.Ordinal)
            .ThenBy(alias => alias.EntityKind, StringComparer.Ordinal)
            .ThenBy(alias => alias.LegacyId, StringComparer.Ordinal)];
    }

    /// <summary>Accounts for same-ID source rows before any seed writes are eligible.</summary>
    /// <remarks>2026-12-08: FR-MCP-182 ac-LegacyCollisionPreservesReferences; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    private static ImmutableArray<FederationMigrationCollision> FindLegacyCollisions(
        ImmutableArray<FederationMigrationTodo> todos, ImmutableArray<FederationMigrationAlias> aliases)
    {
        var reviewed = aliases.Where(alias => alias.EntityKind == "EXEC-TODO")
            .ToDictionary(alias => (alias.OriginNodeId, alias.LegacyId), alias => alias.CanonicalId);
        var collisions = ImmutableArray.CreateBuilder<FederationMigrationCollision>();
        foreach (var group in todos.GroupBy(todo => todo.Id, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var origins = group.Select(todo => todo.OriginNodeId).Order(StringComparer.Ordinal).ToImmutableArray();
            var distinctOrigins = origins.Distinct(StringComparer.Ordinal).Count();
            if (distinctOrigins != origins.Length)
                throw new InvalidOperationException("ambiguous_legacy_id");
            if (origins.Length < 2)
                continue;

            var targets = origins.Select(origin => reviewed.GetValueOrDefault((origin, group.Key))).OfType<string>()
                .Distinct(StringComparer.Ordinal).ToImmutableArray();
            collisions.Add(new(group.Key, origins, targets.Length == origins.Length ? targets : []));
        }

        return collisions.ToImmutable();
    }

    private static ImmutableArray<FederationMigrationDuplicate> FindDuplicates(ImmutableArray<FederationMigrationTodo> todos)
    {
        foreach (var todo in todos)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(todo.OriginNodeId);
            ArgumentException.ThrowIfNullOrWhiteSpace(todo.Id);
            ArgumentException.ThrowIfNullOrWhiteSpace(todo.Title);
            if (todo.Dependencies.IsDefault)
                throw new ArgumentException("TODO dependencies must be explicitly supplied.", nameof(todos));
        }

        var result = ImmutableArray.CreateBuilder<FederationMigrationDuplicate>();
        var ordered = todos.OrderBy(todo => todo.OriginNodeId, StringComparer.Ordinal)
            .ThenBy(todo => todo.Id, StringComparer.Ordinal);
        foreach (var group in ordered.GroupBy(DuplicateEvidenceHash, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var rows = group.ToArray();
            for (var left = 0; left < rows.Length; left++)
            {
                for (var right = left + 1; right < rows.Length; right++)
                {
                    var first = rows[left];
                    var second = rows[right];
                    if (string.Equals(first.OriginNodeId, second.OriginNodeId, StringComparison.Ordinal) ||
                        string.Equals(first.Id, second.Id, StringComparison.Ordinal))
                        continue;

                    result.Add(new(first.OriginNodeId, first.Id, second.OriginNodeId, second.Id, group.Key));
                }
            }
        }

        return result.ToImmutable();
    }

    private static string DuplicateEvidenceHash(FederationMigrationTodo todo)
    {
        var parts = new List<string> { "todo-duplicate-v1", NormalizeText(todo.Title), NormalizeText(todo.Description) };
        parts.AddRange(todo.Dependencies.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return Hash(parts);
    }

    private static string NormalizeText(string? value) =>
        value is null
            ? ""
            : string.Join(' ', value.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private static string HashManifest(
        FederationMigrationPlanInput input,
        ImmutableArray<FederationMigrationTablePlan> tables,
        ImmutableSortedDictionary<string, FederationMigrationPolicy> writers,
        ImmutableArray<FederationMigrationAlias> aliases,
        ImmutableArray<FederationMigrationDuplicate> duplicates,
        ImmutableArray<FederationMigrationCollision> collisions)
    {
        var parts = new List<string>
        {
            "federation-seed-manifest-v1",
            "seed",
            input.ProjectId.ToString("D"),
            input.MigrationId.ToString("D"),
            input.SourceWorkspaceId,
            input.SourceOriginNodeId ?? "",
            input.Provider.ToString(),
            input.SourceSchema,
            input.TargetSchema,
            input.SourceFingerprint,
            input.SourceBackupFingerprint ?? "",
            input.TransformationRevision,
            "tables",
            tables.Length.ToString(CultureInfo.InvariantCulture),
        };
        foreach (var (table, policy) in tables)
        {
            parts.AddRange([table.Name, table.Rows.ToString(CultureInfo.InvariantCulture),
                table.ProjectRows.ToString(CultureInfo.InvariantCulture), table.TypedHash,
                policy.Disposition.ToString(), policy.Reason]);
            var physicalColumns = table.PhysicalColumns.IsDefault ? [] : table.PhysicalColumns;
            parts.Add(physicalColumns.Length.ToString(CultureInfo.InvariantCulture));
            parts.AddRange(physicalColumns);

            if (table.Projection is { } projection)
            {
                parts.AddRange(["projection", projection.SchemaIdentity, projection.ProjectColumn ?? "",
                    projection.RowScope.ToString(), projection.Columns.Length.ToString(CultureInfo.InvariantCulture)]);
                foreach (var column in projection.Columns)
                    parts.AddRange([column.Name, column.ValueKind.ToString()]);
            }
            else
            {
                parts.Add("no-projection");
            }
        }

        parts.AddRange(["writers", writers.Count.ToString(CultureInfo.InvariantCulture)]);
        foreach (var (name, policy) in writers)
            parts.AddRange([name, policy.Disposition.ToString(), policy.Reason]);

        parts.AddRange(["aliases", aliases.Length.ToString(CultureInfo.InvariantCulture)]);
        foreach (var alias in aliases)
            parts.AddRange([alias.OriginNodeId, alias.EntityKind, alias.LegacyId, alias.CanonicalId, alias.ReviewId]);

        parts.AddRange(["peers", input.PeerSnapshots.Length.ToString(CultureInfo.InvariantCulture)]);
        foreach (var peer in input.PeerSnapshots.OrderBy(peer => peer.OriginNodeId, StringComparer.Ordinal))
            parts.AddRange([peer.OriginNodeId, peer.Provider.ToString(), peer.ContentFingerprint, peer.BackupFingerprint]);

        if (!input.PromotedSessionReceipts.IsEmpty)
        {
            // 2026-12-08: FR-MCP-184 ac-FullProjectSessionGraphPreserved; TEST-MCP-232.
            parts.AddRange(["promoted-sessions", input.PromotedSessionReceipts.Length.ToString(CultureInfo.InvariantCulture)]);
            foreach (var promoted in input.PromotedSessionReceipts)
                parts.AddRange([promoted.OriginNodeId, promoted.SourceType, promoted.SessionId,
                    promoted.Rows.ToString(CultureInfo.InvariantCulture), promoted.PayloadHash]);
        }

        parts.AddRange(["duplicates", duplicates.Length.ToString(CultureInfo.InvariantCulture)]);
        foreach (var duplicate in duplicates)
            parts.AddRange([duplicate.FirstOriginNodeId, duplicate.FirstId, duplicate.SecondOriginNodeId, duplicate.SecondId, duplicate.EvidenceHash]);

        parts.AddRange(["legacy-collisions", collisions.Length.ToString(CultureInfo.InvariantCulture)]);
        foreach (var collision in collisions)
        {
            parts.AddRange([collision.LegacyId, collision.Origins.Length.ToString(CultureInfo.InvariantCulture)]);
            parts.AddRange(collision.Origins);
            parts.Add(collision.ReviewedCanonicalIds.Length.ToString(CultureInfo.InvariantCulture));
            parts.AddRange(collision.ReviewedCanonicalIds);
        }

        return Hash(parts);
    }

    private static string Hash(IEnumerable<string> parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (var part in parts)
        {
            var value = Encoding.UTF8.GetBytes(part);
            BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
            hash.AppendData(length);
            hash.AppendData(value);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
