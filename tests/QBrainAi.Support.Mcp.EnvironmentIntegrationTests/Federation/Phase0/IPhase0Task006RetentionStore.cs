using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Owns native engine lifetimes over one physically pinned disposable review store.</summary>
/// <remarks>
/// 2026-12-04 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview.
/// The platform owners use the same transfer and retention assertions.
/// </remarks>
internal interface IPhase0Task006RetentionStore
{
    /// <summary>Gets the physical database directory used by offline readers.</summary>
    string Repository { get; }

    /// <summary>Gets the independent observations of every engine epoch.</summary>
    IReadOnlyList<JsonElement> Evidence { get; }

    /// <summary>Gets whether this fixture currently owns an online engine.</summary>
    bool IsRunning { get; }

    /// <summary>Verifies exclusive offline ownership before another process opens the store.</summary>
    /// <param name="held">The lease acquired from this owner.</param>
    void AssertOfflineLease(FileStream held);

    /// <summary>Acquires exclusive offline ownership of the physical store.</summary>
    /// <returns>The lease that must cover the caller's entire access.</returns>
    FileStream LeaseOffline();

    /// <summary>Counts other native sessions independently of the probe connection.</summary>
    /// <returns>The number of sessions other than the observer.</returns>
    int ObserveOtherSessions();

    /// <summary>Opens a fresh SQL reader in the current verified engine epoch.</summary>
    /// <param name="branch">An optional branch in this repository.</param>
    /// <returns>The caller-owned, nonpooled connection.</returns>
    MySqlConnection ReadSql(string? branch = null);

    /// <summary>Drains and verifies the currently owned epoch.</summary>
    Task StopAsync();

    /// <summary>Reopens the same store under a fresh process identity.</summary>
    Task ReopenAsync();
}
