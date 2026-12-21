using System.Globalization;
using System.Net;
using MySqlConnector;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.Services;

/// <summary>Resolves the separately provisioned public Dolt repository for an authorized logical project.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-001, FR-MCP-176 ac-UnauthorizedProjectDenied,
/// FR-MCP-178 ac-HubDraftDoesNotBlockRemote and FR-MCP-185 ac-SqlPortUnreachableAcrossLink,
/// TR-MCP-FEDERATION-003/005/012, TEST-MCP-224/226/233.
/// The hub accepts named loopback connections. Network callers supply a project ID and branch.</remarks>
internal sealed partial class FederationHubPublicRepositories
{
    private readonly Dictionary<Guid, string> _connections = [];
    private readonly Dictionary<Guid, (string Version, string Head, string Migration)> _schemaReleases = [];
    private readonly Dictionary<FederationNativeRemoteCatalog.UploadKey, Candidate> _candidates = [];
    private readonly Dictionary<FederationNativeRemoteCatalog.UploadKey, Candidate> _reviewIngress = [];
    private readonly Dictionary<Guid, (string Root, string InspectionConnection)> _recovery = [];
    private readonly FederationHubMembershipOptions[] _memberships;

    /// <summary>Validates separation of public repositories from each other, working copies and control storage.</summary>
    internal FederationHubPublicRepositories(FederationOptions federation, IConfiguration configuration,
        McpDatabaseRuntimeOptions runtime)
    {
        if (!runtime.StartupOwnsSchema)
            throw new InvalidOperationException("A Federation hub requires a separate control store.");

        var privateConnections = federation.Projects
            .Select(project => configuration.GetConnectionString(project.ConnectionName))
            .OfType<string>().ToList();
        if (runtime.ProviderOptions.ProviderKind == McpDatabaseProviderKind.Dolt)
            privateConnections.Add(runtime.ProviderOptions.ConnectionString);

        var catalogs = new HashSet<(uint Port, string Catalog)>();
        foreach (var connection in privateConnections.Select(value => new MySqlConnectionStringBuilder(value)))
        {
            if (IsLoopback(connection.Server))
                catalogs.Add(CatalogKey(connection));
        }

        foreach (var repository in federation.HubPublicRepositories)
        {
            var configured = string.IsNullOrWhiteSpace(repository.ConnectionName) ? null :
                configuration.GetConnectionString(repository.ConnectionName);
            if (repository.ProjectId == Guid.Empty || string.IsNullOrWhiteSpace(configured))
                throw new InvalidOperationException("Federation public repositories require a project ID and a named hub connection.");

            var connection = new MySqlConnectionStringBuilder(configured);
            if (!IsLoopback(connection.Server) || string.IsNullOrWhiteSpace(connection.Database) ||
                connection.Database.Contains('/') || connection.ConnectionProtocol != MySqlConnectionProtocol.Sockets)
                throw new InvalidOperationException("Federation public repositories require a loopback Dolt catalog.");

            if (!catalogs.Add(CatalogKey(connection)))
                throw new InvalidOperationException("A Federation public repository requires a distinct Dolt catalog.");

            if (!_connections.TryAdd(repository.ProjectId, connection.ConnectionString))
                throw new InvalidOperationException("A logical project can have only one Federation public repository.");

            if (repository.SchemaRelease is { } release)
            {
                if (!FederationSchemaReleaseProof.IsIdentity(release.Version, release.Head, release.MigrationId))
                    throw new InvalidOperationException("The designated project schema release requires a valid version, native hash and migration ID.");

                _schemaReleases.Add(repository.ProjectId, (release.Version, release.Head, release.MigrationId));
            }
        }

        var archives = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        RegisterPrivateCatalogs(federation.HubUploadRepositories, _candidates, configuration, catalogs, archives);
        RegisterPrivateCatalogs(federation.HubReviewIngressRepositories, _reviewIngress, configuration, catalogs, archives);

        foreach (var recovery in federation.HubRecoveryRepositories)
        {
            var configured = configuration.GetConnectionString(recovery.InspectionConnectionName);
            if (string.IsNullOrWhiteSpace(configured) || !Path.IsPathFullyQualified(recovery.ArchiveRoot))
                throw new InvalidOperationException("A Federation recovery backend requires an absolute archive root and a separate inspection server.");

            var inspection = new MySqlConnectionStringBuilder(configured) { Pooling = false };
            if (!IsLoopback(inspection.Server) || inspection.ConnectionProtocol != MySqlConnectionProtocol.Sockets ||
                catalogs.Any(catalog => catalog.Port == inspection.Port))
                throw new InvalidOperationException("A Federation recovery inspection server must be a separate loopback Dolt instance.");

            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(recovery.ArchiveRoot));
            if (Path.GetDirectoryName(root) is null ||
                archives.Any(archive => IsWithin(root, archive) || IsWithin(archive, root)) ||
                !_recovery.TryAdd(recovery.ProjectId, (root, inspection.ConnectionString)))
                throw new InvalidOperationException("Recovery archives require a separate private root for each project.");

            archives.Add(root);
        }


        _memberships = federation.HubMemberships.ToArray();
        if (_memberships.Any(membership => !_connections.ContainsKey(membership.ProjectId) ||
            string.IsNullOrWhiteSpace(membership.NodeId) || string.IsNullOrWhiteSpace(membership.OwnerSubjectId) ||
            string.IsNullOrWhiteSpace(membership.SchemaVersion)))
            throw new InvalidOperationException("A Federation hub membership requires a registered project, node, owner and schema.");
    }

    /// <summary>Registers operation-specific private catalogs without allowing physical aliases across roles.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228. Review inspection is separate from publication and live catalogs.</remarks>
    private static void RegisterPrivateCatalogs(IEnumerable<FederationHubUploadRepositoryOptions> repositories,
        Dictionary<FederationNativeRemoteCatalog.UploadKey, Candidate> resolved, IConfiguration configuration,
        HashSet<(uint Port, string Catalog)> catalogs, HashSet<string> archives)
    {
        foreach (var upload in repositories)
        {
            if (string.IsNullOrEmpty(upload.ConnectionName))
                continue;

            var configured = configuration.GetConnectionString(upload.ConnectionName);
            if (string.IsNullOrWhiteSpace(configured))
                throw new InvalidOperationException("Publication inspection requires an isolated SQL catalog.");

            var connection = new MySqlConnectionStringBuilder(configured);
            if (!IsLoopback(connection.Server) || string.IsNullOrWhiteSpace(connection.Database) ||
                connection.Database.Contains('/') || connection.ConnectionProtocol != MySqlConnectionProtocol.Sockets ||
                !catalogs.Add(CatalogKey(connection)))
                throw new InvalidOperationException("Each publication requires a separate loopback Dolt upload catalog.");

            string? archive = null;
            if (upload.UploadArchiveDirectory is { } path)
            {
                if (!Path.IsPathFullyQualified(path))
                    throw new InvalidOperationException("Each native upload archive requires an absolute local path.");
                archive = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (Path.GetDirectoryName(archive) is null || !archives.Add(archive))
                    throw new InvalidOperationException("Each request requires its own native upload archive.");
            }

            var key = new FederationNativeRemoteCatalog.UploadKey(upload.ProjectId, upload.NodeId, upload.RequestId);
            if (!resolved.TryAdd(key, new(connection.ConnectionString, archive)))
                throw new InvalidOperationException("A Federation private operation can only have one isolated upload catalog.");
        }
    }

    /// <summary>Persists the configured operator approvals before accepting node requests.</summary>
    internal async Task ProvisionMembershipsAsync(FederationHubEnrollmentStore enrollment, CancellationToken cancellationToken)
    {
        foreach (var membership in _memberships)
            await enrollment.ProvisionAsync(membership.ProjectId, membership.NodeId, membership.OwnerSubjectId,
                membership.SchemaVersion, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns a project branch gate shared by hub admission and publication, independent of local edits.</summary>
    internal static FederationBranchScope Scope(Guid projectId, string branch) =>
        new(projectId, "hub/public", branch);

    /// <summary>Reads the native public head for the exact branch after the caller's admission checks.</summary>
    internal async Task<string> ReadHeadAsync(Guid projectId, string branch, CancellationToken cancellationToken) =>
        await TryReadHeadAsync(projectId, branch, cancellationToken).ConfigureAwait(false) ??
        throw new FederationHistoryException("not_found");

    /// <summary>Distinguishes an absent native branch from an unavailable repository.</summary>
    /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    internal async Task<string?> TryReadHeadAsync(Guid projectId, string branch, CancellationToken cancellationToken)
    {
        if (!FederationBranchLifecycleService.IsOrdinaryBranch(branch))
            throw new FederationHistoryException("invalid_request");
        if (!_connections.TryGetValue(projectId, out var connectionString))
            throw new FederationHistoryException("not_found");

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, hash FROM dolt_branches WHERE name = @branch";
        command.Parameters.AddWithValue("@branch", branch);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.Equals(branch, reader.GetString(0), StringComparison.Ordinal))
                return reader.GetString(1);
        }

        return null;
    }


    /// <summary>Checks whether a reported head contains the original target within known public history.</summary>
    /// <remarks>2026-12-11: TASK-FEDPH5-004, FR-MCP-179 ac-AckOldGenerationPreservesNewRequest,
    /// TR-MCP-FEDERATION-006 and TEST-MCP-227.</remarks>
    internal async Task<bool> ContainsPublishedTargetAsync(Guid projectId, string branch, string target, string accepted,
        CancellationToken cancellationToken)
    {
        if (string.Equals(target, accepted, StringComparison.Ordinal))
            return true;

        await using var connection = CreatePublicConnection(projectId, branch);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dolt_log WHERE commit_hash = @accepted";
        command.Parameters.AddWithValue("@accepted", accepted);
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture) != 1)
            return false;

        command.CommandText = "SELECT DOLT_MERGE_BASE(@target, @accepted)";
        command.Parameters.AddWithValue("@target", target);
        var common = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return string.Equals(common as string, target, StringComparison.Ordinal);
    }

    /// <summary>Reads maintenance provenance for the exact authenticated work item without changing any ref.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-003, FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and TEST-MCP-229.</remarks>
    internal async Task<FederationSchemaRelease?> ReadSchemaReleaseAsync(FederationSyncWork work, Guid epoch,
        CancellationToken cancellationToken)
    {
        if (!_schemaReleases.TryGetValue(work.ProjectId, out var approved))
            return null;

        var release = new FederationSchemaRelease(work.ProjectId, work.Branch, epoch, work.PublishedHead,
            approved.Version, approved.Head, approved.Migration);
        await using var connection = CreatePublicConnection(work.ProjectId, work.Branch);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, hash FROM dolt_branches WHERE name = @ref";
        command.Parameters.AddWithValue("@ref", release.Ref);
        await using (var refs = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await refs.ReadAsync(cancellationToken).ConfigureAwait(false) ||
                refs.GetString(0) != release.Ref || refs.GetString(1) != release.Commit)
                return null;
        }

        return await FederationSchemaReleaseProof.MatchesTargetAsync(connection, release, cancellationToken)
            .ConfigureAwait(false) ? release : null;
    }

    /// <summary>Opens a new branch-bound SQL connection using the public publisher's private credentials.</summary>
    internal MySqlConnection CreatePublicConnection(Guid projectId, string branch)
    {
        if (!FederationBranchLifecycleService.IsOrdinaryBranch(branch))
            throw new FederationHistoryException("invalid_request");
        if (!_connections.TryGetValue(projectId, out var configured))
            throw new FederationHistoryException("not_found");

        var connection = new MySqlConnectionStringBuilder(configured) { Pooling = false };
        connection.Database += "/" + branch;
        return new(connection.ConnectionString);
    }

    /// <summary>Gets only the registered inspection SQL connection for this request.</summary>
    internal Candidate ResolveCandidate(FederationNativeRemoteCatalog.UploadKey key) =>
        _candidates.TryGetValue(key, out var candidate) ? candidate : throw new FederationHistoryException("remote_unavailable");

    /// <summary>Creates or reopens the exact private native staging archive and its isolated SQL inspection catalog.</summary>
    /// <remarks>2026-12-16: FR-MCP-179 ac-HubRestoreFromOlderBackup and TEST-MCP-227.
    /// The publication endpoint holds the public and private gates while seeding the detached repository.</remarks>
    internal async Task PrepareRecoveryCandidateAsync(FederationNativeRemoteCatalog.Backend backend,
        FederationPublicationRequest request, CancellationToken cancellationToken, string? seedBranch = null)
    {
        var candidate = ResolveRecoveryCandidate(backend);
        var archive = new DirectoryInfo(candidate.UploadArchiveDirectory!);
        if (!File.Exists(Path.Combine(archive.FullName, "manifest")))
        {
            var parent = archive.Parent ?? throw new FederationHistoryException("remote_unavailable");
            parent.Create();
            var seed = new DirectoryInfo(Path.Combine(parent.FullName, ".seed-" + Guid.NewGuid().ToString("N")));
            seed.Create();
            try
            {
                var sourceBranch = seedBranch ?? request.Branch;
                await using var source = CreatePublicConnection(request.ProjectId, sourceBranch);
                await source.OpenAsync(cancellationToken).ConfigureAwait(false);
                var state = await FederationHistorySql.ReadStateAsync(source, cancellationToken).ConfigureAwait(false);
                if (state.Head != request.ExpectedPublishedHead)
                    throw new FederationHistoryException("head_changed");

                await using var transfer = new FederationDetachedRefTransfer(source, seed, ownsSnapshot: false);
                await transfer.PushAsync(source, sourceBranch + ":main", cancellationToken).ConfigureAwait(false);
                if (!File.Exists(Path.Combine(seed.FullName, "manifest")))
                    throw new FederationHistoryException("remote_unavailable");

                // Both are names inside the same trusted, checked private root. The final name only receives a complete seed.
                Directory.Move(seed.FullName, archive.FullName);
            }
            finally
            {
                if (Directory.Exists(seed.FullName))
                    seed.Delete(recursive: true);
            }
        }

        var (_, connection) = _recovery[backend.ProjectId];
        var inspection = new MySqlConnectionStringBuilder(connection) { Database = "" };
        await using var owner = new MySqlConnection(inspection.ConnectionString);
        await owner.OpenAsync(cancellationToken).ConfigureAwait(false);
        var database = new MySqlConnectionStringBuilder(candidate.ConnectionString).Database;
        var exists = await FederationDetachedRefTransfer.ScalarAsync(owner,
            "SELECT SCHEMA_NAME FROM INFORMATION_SCHEMA.SCHEMATA WHERE SCHEMA_NAME = @name",
            cancellationToken, ("@name", database)).ConfigureAwait(false);
        if (exists is null)
        {
            var result = await FederationDetachedRefTransfer.ScalarAsync(owner, "CALL DOLT_BACKUP('restore', @url, @name)",
                cancellationToken, ("@url", new Uri(archive.FullName).AbsoluteUri), ("@name", database)).ConfigureAwait(false);
            if (result is null || Convert.ToInt64(result, CultureInfo.InvariantCulture) != 0)
                throw new FederationHistoryException("remote_unavailable");
        }
    }

    /// <summary>Derives only server-owned inspection coordinates from an admitted recovery repository.</summary>
    internal Candidate ResolveRecoveryCandidate(FederationNativeRemoteCatalog.Backend backend)
    {
        if (backend.Recovery is not { } request || !_recovery.TryGetValue(request.ProjectId, out var configured))
            throw new FederationHistoryException("remote_unavailable");

        var archiveName = backend.Path[(backend.Path.IndexOf('/') + 1)..];
        var archive = Path.Combine(configured.Root, archiveName);
        for (DirectoryInfo? part = new(archive); part is not null; part = part.Parent)
        {
            if (part.Exists && (part.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new FederationHistoryException("remote_unavailable");
        }

        var connection = new MySqlConnectionStringBuilder(configured.InspectionConnection)
        {
            Database = "qbrain_fed_recovery_" + request.RequestId.ToString("N"),
        };
        return new(connection.ConnectionString, archive);
    }

    /// <summary>Checks that one configured archive cannot alias or contain another.</summary>
    private static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>Gets the private inspection coordinates matching the native review ingress grant.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview,
    /// TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal Candidate ResolveReviewIngress(FederationNativeRemoteCatalog.UploadKey key) =>
        _reviewIngress.TryGetValue(key, out var candidate) && candidate.UploadArchiveDirectory is not null
            ? candidate : throw new FederationHistoryException("remote_unavailable");

    /// <summary>Physical inspection coordinates controlled by the hub operator.</summary>
    internal sealed record Candidate(string ConnectionString, string? UploadArchiveDirectory);

    /// <summary>Recognizes only a local host name or numeric loopback address.</summary>
    private static bool IsLoopback(string server) =>
        string.Equals(server, "localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(server, out var address) && IPAddress.IsLoopback(address));

    /// <summary>Conservatively treats local catalogs with the same port and unqualified name as identical.</summary>
    private static (uint Port, string Catalog) CatalogKey(MySqlConnectionStringBuilder connection) =>
        (connection.Port, connection.Database.Split('/', 2)[0].ToUpperInvariant());
}
