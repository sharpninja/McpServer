using System.Collections.Immutable;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.DatabaseMaintenance;

/// <summary>Addresses identity diagnostics for one exact frozen seed plan.</summary>
/// <param name="MigrationId">The stable migration identifier from the plan.</param>
/// <param name="ProjectId">The authorized project identifier.</param>
/// <param name="Source">The configured frozen source reference.</param>
/// <param name="ManifestHash">The expected manifest digest, including both frozen origins.</param>
public sealed record FederationMigrationIdentityReviewRequest(Guid MigrationId, Guid ProjectId, string Source, string ManifestHash);

/// <summary>Returns the evidence for reviewing duplicate identities without making a decision.</summary>
/// <param name="ContractVersion">Identity diagnostics contract version.</param>
/// <param name="ProjectId">The authorized project.</param>
/// <param name="MigrationId">The exact planned migration.</param>
/// <param name="ManifestHash">The verified frozen manifest digest.</param>
/// <param name="Candidates">The ordered duplicate candidates from that manifest.</param>
internal sealed record FederationMigrationIdentityReview(int ContractVersion, Guid ProjectId, Guid MigrationId, string ManifestHash,
    ImmutableArray<FederationMigrationIdentityCandidate> Candidates);

/// <summary>Pairs both origin-qualified identities with their immutable similarity evidence.</summary>
/// <param name="First">The first independently recorded source identity.</param>
/// <param name="Second">The second independently recorded source identity.</param>
/// <param name="EvidenceHash">The frozen normalized similarity evidence digest.</param>
internal sealed record FederationMigrationIdentityCandidate(FederationMigrationIdentitySide First,
    FederationMigrationIdentitySide Second, string EvidenceHash)
{
    /// <summary>All compared features matched exactly after normalization.</summary>
    public int SimilarityScore => 100;

    /// <summary>Names the features that produced the matching digest.</summary>
    public string SimilarityBasis => "normalized_title_description_linked_dependencies";
}

/// <summary>Separates the original spelling, reviewed canonical alias, and any recorded offline provisional ID.</summary>
/// <param name="OriginNodeId">The registered source origin.</param>
/// <param name="LegacyId">The exact ID in the frozen source.</param>
/// <param name="CanonicalId">The reviewed alias when recorded.</param>
/// <param name="ProvisionalId">The generated ID of a row carrying a requested human label.</param>
/// <param name="RequestedHumanId">The requested label, when the source recorded one.</param>
/// <param name="ReservationOutcome">The hub outcome relative to the observing node, or not requested or unavailable.</param>
/// <param name="ReservationDiagnostic">The stable failure code when an outcome could not be read.</param>
internal sealed record FederationMigrationIdentitySide(string OriginNodeId, string LegacyId, string? CanonicalId,
    string? ProvisionalId, string? RequestedHumanId, string ReservationOutcome, string? ReservationDiagnostic);

internal static partial class FederationMigrationAdministration
{
    /// <summary>Reads frozen identity evidence after the transport has admitted the exact project.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics, FR-MCP-185 ac-PluginLeastPrivilegeDenial;
    /// TR-MCP-FEDERATION-009/012 and TEST-MCP-230/233. REST and MCP use the same error codes.</remarks>
    /// <param name="request">Exact project, migration, source and manifest.</param>
    /// <param name="project">Already authorized project route.</param>
    /// <param name="services">Services for the authorized request.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Identity evidence for the pinned manifest.</returns>
    internal static async Task<FederationMigrationIdentityReview> ReadProjectIdentityReviewAsync(
        FederationMigrationIdentityReviewRequest request, FederationProjectRoute project, IServiceProvider services,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ReadIdentityReviewAsync(request, project, services.GetRequiredService<IConfiguration>(),
                services.GetRequiredService<FederationIdentityStore>(), services.GetService<FederationHubEnrollmentStore>(),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ArgumentException or System.Data.Common.DbException or IOException
            or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException)
        {
            throw new FederationHistoryException(GetFailureCode(exception));
        }
    }

    /// <summary>Reopens the frozen manifest, reads exact origin aliases and confirms the current recorded reservation.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.
    /// The review performs no writes and reports unavailable outcomes explicitly.</remarks>
    internal static async Task<FederationMigrationIdentityReview> ReadIdentityReviewAsync(
        FederationMigrationIdentityReviewRequest request, FederationProjectRoute project, IConfiguration configuration,
        FederationIdentityStore aliases, FederationHubEnrollmentStore? hub, CancellationToken cancellationToken)
    {
        var plan = new FederationMigrationPlanRequest(request.MigrationId, request.ProjectId, request.Source);
        ValidateScope(plan, project);
        var registration = await LoadFrozenSourceAsync(plan, project, configuration, cancellationToken).ConfigureAwait(false);
        var source = await InspectAsync(registration, project, cancellationToken).ConfigureAwait(false);
        var manifest = source.Manifest;
        if (!string.Equals(manifest.ManifestHash, request.ManifestHash, StringComparison.Ordinal))
            throw new InvalidOperationException("migration_source_changed");

        var facts = registration.Input.Todos.AddRange(source.SourceTodos)
            .ToDictionary(row => (row.OriginNodeId, row.Id));
        var reviewedAliases = manifest.Aliases.ToDictionary(alias => (alias.OriginNodeId, alias.EntityKind, alias.LegacyId));
        var sides = new Dictionary<(string Origin, string Id), FederationMigrationIdentitySide>();
        var observedReservations = new Dictionary<string, (string Outcome, string? Diagnostic)>(StringComparer.Ordinal);
        var options = configuration.GetSection(FederationOptions.SectionName).Get<FederationOptions>();
        using var transport = hub is null && options is { Enabled: true } && !string.IsNullOrWhiteSpace(options.HubGatewayOrigin)
            ? new FederationNodeControlClient(options, configuration)
            : null;
        var candidates = ImmutableArray.CreateBuilder<FederationMigrationIdentityCandidate>(manifest.Duplicates.Length);
        foreach (var candidate in manifest.Duplicates)
        {
            var first = await ReadSideAsync(candidate.FirstOriginNodeId, candidate.FirstId).ConfigureAwait(false);
            var second = await ReadSideAsync(candidate.SecondOriginNodeId, candidate.SecondId).ConfigureAwait(false);
            candidates.Add(new(first, second, candidate.EvidenceHash));
        }

        return new(1, manifest.ProjectId, manifest.MigrationId, manifest.ManifestHash, candidates.MoveToImmutable());

        async Task<FederationMigrationIdentitySide> ReadSideAsync(string origin, string id)
        {
            if (sides.TryGetValue((origin, id), out var previous))
                return previous;

            const string family = "EXEC-TODO";
            var canonical = await aliases.ResolveAliasAsync(project.ProjectId, family, id, origin, cancellationToken)
                .ConfigureAwait(false);
            canonical ??= reviewedAliases.GetValueOrDefault((origin, family, id))?.CanonicalId;
            var recorded = facts[(origin, id)].RequestedHumanIds;
            var provisional = recorded.Length != 0 && FederationGeneratedIdentity.TryParse(id, out _) ? id : null;
            var label = recorded.Length == 1 ? recorded[0] : null;
            var (outcome, diagnostic) = recorded.Length switch
            {
                0 => ("not_requested", null),
                1 when provisional is not null => await ReadReservationAsync(recorded[0]).ConfigureAwait(false),
                _ => ("unavailable", "invalid_request"),
            };
            var side = new FederationMigrationIdentitySide(origin, id, canonical, provisional, label, outcome, diagnostic);
            sides.Add((origin, id), side);
            return side;
        }

        async Task<(string Outcome, string? Diagnostic)> ReadReservationAsync(string label)
        {
            if (observedReservations.TryGetValue(label, out var previous))
                return previous;

            (string Outcome, string? Diagnostic) result;
            try
            {
                result = (hub, transport) switch
                {
                    ({ } local, _) => (await local.ReadHumanIdReservationOutcomeAsync(project.ProjectId, "Todo", label,
                        project.NodeId, project.OwnerSubjectId, cancellationToken).ConfigureAwait(false), null),
                    (_, { } remote) => (await remote.ReadHumanIdReservationAsync(project, "Todo", label, cancellationToken)
                        .ConfigureAwait(false), null),
                    _ => ("unavailable", "remote_unavailable"),
                };
            }
            catch (FederationHistoryException error)
            {
                result = ("unavailable", error.Code);
            }

            observedReservations.Add(label, result);
            return result;
        }
    }
}