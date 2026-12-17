namespace QBrainAi.Client.Models;

/// <summary>Contains the exact hub reservation and whether the invocation created it.</summary>
/// <remarks>2026-12-17: FR-MCP-182 ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
/// <param name="ContractVersion">Federation contract version.</param>
/// <param name="ReservationId">Stable reservation ID retained on replay.</param>
/// <param name="Request">Exact project, node and identity tuple recorded by the hub.</param>
/// <param name="Created">Whether this invocation created the reservation.</param>
public sealed record FederationProjectHumanIdReservation(int ContractVersion, Guid ReservationId,
    FederationHumanIdReservationIdentity Request, bool Created);

/// <summary>Identifies the project and enrolled node bound to a human ID reservation.</summary>
/// <remarks>2026-12-17: FR-MCP-182 ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
/// <param name="RequestId">Stable client request ID.</param>
/// <param name="ProjectId">Project owning the reservation.</param>
/// <param name="EntityKind">Identity family.</param>
/// <param name="HumanId">Reserved human ID.</param>
/// <param name="NodeId">Enrolled node bound by the hub.</param>
public sealed record FederationHumanIdReservationIdentity(Guid RequestId, Guid ProjectId, string EntityKind, string HumanId,
    string NodeId);

/// <summary>Sends a human ID reservation without permitting the caller to supply a node identity.</summary>
/// <remarks>2026-12-17: FR-MCP-182 ac-SimultaneousHumanIdReservation, TR-MCP-FEDERATION-009 and TEST-MCP-230.</remarks>
public sealed record FederationProjectHumanIdRequestBody(Guid RequestId, string EntityKind, string HumanId);
