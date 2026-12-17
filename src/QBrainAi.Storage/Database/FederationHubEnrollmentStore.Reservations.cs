using Microsoft.EntityFrameworkCore;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Stores the first writer of a project human ID in the unversioned hub control database.</summary>
/// <remarks>2026-12-11: TASK-FEDPH5-005, FR-MCP-182 ac-SimultaneousHumanIdReservation/ac-OfflineHumanIdPublicationDenied,
/// TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
public sealed partial class FederationHubEnrollmentStore
{
    /// <summary>Creates one reservation or returns the exact durable receipt for a repeated request.</summary>
    public async Task<(FederationHumanIdReservation Receipt, bool Created)> ReserveHumanIdAsync(
        FederationHumanIdReservationRequest request, string ownerSubjectId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.IsValid())
            throw new FederationHistoryException("invalid_request");

        var project = request.ProjectId.ToString("D");
        var membershipKey = Fingerprint(project, request.NodeId);
        var requestKey = Fingerprint(membershipKey, request.RequestId.ToString("D"));
        var humanKey = HumanIdKey(request.ProjectId, request.EntityKind, request.HumanId);
        await using var db = FederationHubControlDbContext.Open(provider);
        var membership = await ReadMembershipAsync(db, membershipKey, cancellationToken).ConfigureAwait(false);
        if (membership is null || !string.Equals(membership.OwnerSubjectId, ownerSubjectId, StringComparison.Ordinal))
            throw new FederationHistoryException("unauthorized_project");

        var existing = await ReadExistingReservationAsync(db, requestKey, humanKey, request, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
            return (existing, false);

        var row = new FederationHubHumanIdReservation
        {
            Key = humanKey,
            RequestKey = requestKey,
            ReservationId = Guid.NewGuid().ToString("D"),
            ProjectId = project,
            RequestId = request.RequestId.ToString("D"),
            NodeId = request.NodeId,
            EntityKind = request.EntityKind,
            HumanId = request.HumanId,
        };
        db.Set<FederationHubHumanIdReservation>().Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return (ToHumanIdReceipt(row), true);
        }
        catch (DbUpdateException)
        {
            await using var observer = FederationHubControlDbContext.Open(provider);
            existing = await ReadExistingReservationAsync(observer, requestKey, humanKey, request, cancellationToken)
                .ConfigureAwait(false);
            if (existing is null)
                throw;
            return (existing, false);
        }
    }

    /// <summary>Checks whether a newly published human ID belongs to its originating node in the same project.</summary>
    public async Task<bool> HasHumanIdReservationAsync(Guid projectId, string entityKind, string humanId,
        string nodeId, CancellationToken cancellationToken)
    {
        await using var db = FederationHubControlDbContext.Open(provider);
        return await ReadReservationOutcomeAsync(db, projectId, entityKind, humanId, nodeId, cancellationToken)
            .ConfigureAwait(false) == "reserved";
    }

    /// <summary>Reads the reservation relative to an authenticated project member without disclosing another holder.</summary>
    /// <remarks>2026-12-16: FR-MCP-182 ac-PluginIdentityDiagnostics; TR-MCP-FEDERATION-009; TEST-MCP-230.</remarks>
    /// <param name="projectId">Authorized logical project.</param>
    /// <param name="entityKind">Entity family for the human ID.</param>
    /// <param name="humanId">The requested human ID.</param>
    /// <param name="nodeId">Node bound to the authenticated reference token.</param>
    /// <param name="ownerSubjectId">Owner bound to the authenticated reference token.</param>
    /// <param name="cancellationToken">Cancels the control store reads.</param>
    /// <returns>The reservation state relative to the current member.</returns>
    /// <exception cref="FederationHistoryException">The identity is invalid or the node's bound owner does not match.</exception>
    internal async Task<string> ReadHumanIdReservationOutcomeAsync(Guid projectId, string entityKind, string humanId,
        string nodeId, string ownerSubjectId, CancellationToken cancellationToken)
    {
        if (!FederationHumanIdReservationRequest.IsValidIdentity(projectId, entityKind, humanId, nodeId))
            throw new FederationHistoryException("invalid_request");

        await using var db = FederationHubControlDbContext.Open(provider);
        var membership = await ReadMembershipAsync(db, Fingerprint(projectId.ToString("D"), nodeId), cancellationToken)
            .ConfigureAwait(false);
        if (membership is null || !string.Equals(membership.OwnerSubjectId, ownerSubjectId, StringComparison.Ordinal))
            throw new FederationHistoryException("unauthorized_project");

        return await ReadReservationOutcomeAsync(db, projectId, entityKind, humanId, nodeId, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Uses the same project identity key as reservation and returns only its state relative to the caller.</summary>
    private static async Task<string> ReadReservationOutcomeAsync(FederationHubControlDbContext db, Guid projectId,
        string entityKind, string humanId, string nodeId, CancellationToken cancellationToken)
    {
        var key = HumanIdKey(projectId, entityKind, humanId);
        var holder = await db.Set<FederationHubHumanIdReservation>().AsNoTracking().Where(item => item.Key == key)
            .Select(item => item.NodeId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (holder is null)
            return "human_id_unreserved";

        return string.Equals(holder, nodeId, StringComparison.Ordinal) ? "reserved" : "human_id_reserved";
    }

    /// <summary>Checks immutable request replay before checking the independently unique human ID.</summary>
    private static async Task<FederationHumanIdReservation?> ReadExistingReservationAsync(FederationHubControlDbContext db,
        string requestKey, string humanKey, FederationHumanIdReservationRequest request, CancellationToken cancellationToken)
    {
        var reservations = db.Set<FederationHubHumanIdReservation>().AsNoTracking();
        var original = await reservations.SingleOrDefaultAsync(item => item.RequestKey == requestKey, cancellationToken)
            .ConfigureAwait(false);
        if (original is not null)
        {
            var receipt = ToHumanIdReceipt(original);
            return receipt.Request == request ? receipt : throw new FederationHistoryException("request_id_conflict");
        }

        if (await reservations.AnyAsync(item => item.Key == humanKey, cancellationToken).ConfigureAwait(false))
            throw new FederationHistoryException("human_id_reserved");

        return null;
    }

    /// <summary>Builds an ordinal, provider-independent unique key for the canonical ID.</summary>
    private static string HumanIdKey(Guid projectId, string entityKind, string humanId) =>
        Fingerprint(Fingerprint(projectId.ToString("D"), entityKind.ToUpperInvariant()), humanId.ToUpperInvariant());

    /// <summary>Reconstructs the original immutable receipt from the stored fields.</summary>
    private static FederationHumanIdReservation ToHumanIdReceipt(FederationHubHumanIdReservation row) =>
        new(1, Guid.Parse(row.ReservationId), new(Guid.Parse(row.RequestId), Guid.Parse(row.ProjectId),
            row.EntityKind, row.HumanId, row.NodeId));
}

/// <summary>Defines the typed request for a human ID scoped to one logical project and entity kind.</summary>
/// <remarks>2026-12-11: TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
public sealed record FederationHumanIdReservationRequest(Guid RequestId, Guid ProjectId, string EntityKind, string HumanId,
    string NodeId)
{
    /// <summary>Accepts canonical identity components that cannot alias a generated ID or a different ledger key.</summary>
    internal bool IsValid() =>
        RequestId != Guid.Empty && IsValidIdentity(ProjectId, EntityKind, HumanId, NodeId);

    /// <summary>Validates the shared identity tuple for reservation and read-only diagnostics.</summary>
    internal static bool IsValidIdentity(Guid projectId, string entityKind, string humanId, string nodeId) =>
        projectId != Guid.Empty && !string.IsNullOrWhiteSpace(nodeId) &&
        entityKind is { Length: > 0 and <= 64 } &&
        entityKind.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') &&
        humanId is { Length: > 0 and <= 256 } &&
        humanId.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.') &&
        !FederationGeneratedIdentity.TryParse(humanId, out _);
}

/// <summary>Returns the original identity and tuple for a durable reservation.</summary>
/// <remarks>2026-12-11: TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
public sealed record FederationHumanIdReservation(int ContractVersion, Guid ReservationId, FederationHumanIdReservationRequest Request);

/// <summary>Maps immutable reservation identity and its separate, unique replay key.</summary>
/// <remarks>2026-12-11: TR-MCP-FEDERATION-009, TEST-MCP-230.</remarks>
internal sealed class FederationHubHumanIdReservation
{
    public required string Key { get; init; }
    public required string RequestKey { get; init; }
    public required string ReservationId { get; init; }
    public required string ProjectId { get; init; }
    public required string RequestId { get; init; }
    public required string NodeId { get; init; }
    public required string EntityKind { get; init; }
    public required string HumanId { get; init; }

    /// <summary>Applies identical unique constraints across all supported control providers.</summary>
    internal static void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FederationHubHumanIdReservation>(reservation =>
        {
            reservation.ToTable("FederationHubHumanIds");
            reservation.HasKey(row => row.Key);
            reservation.Property(row => row.Key).HasMaxLength(64);
            reservation.Property(row => row.RequestKey).HasMaxLength(64);
            reservation.Property(row => row.ReservationId).HasMaxLength(36);
            reservation.Property(row => row.ProjectId).HasMaxLength(36);
            reservation.Property(row => row.RequestId).HasMaxLength(36);
            reservation.Property(row => row.EntityKind).HasMaxLength(64);
            reservation.Property(row => row.HumanId).HasMaxLength(256);
            reservation.HasIndex(row => row.RequestKey).IsUnique();
        });
    }
}
