using System.Threading;
using Microsoft.Data.SqlClient;
using QBrainAi.Support.Mcp.Tests.Storage;

/// <summary>Validates a Windows test SQL fixture before provisioning or discovery under the caller's token.</summary>
/// <remarks>
/// 2026-11-27, FR-MCP-BUILD-001, TR-MCP-NUKE-019 and TEST-MCP-NUKE-019,
/// ac-IntegrationRunsWithoutElevation and ac-InvalidSqlFixtureFailsBeforeDiscovery.
/// Uses the existing connection convention, checks the actual selected endpoint, and reports only safe fixture identifiers.
/// </remarks>
internal static class WindowsIntegrationSqlPreflight
{
    private static readonly Version MinimumLocalDbVersion = new(15, 0);

    /// <summary>Checks the chosen SQL fixture before invoking the next integration preparation step.</summary>
    /// <param name="configuredConnection">Optional explicit fixture setting. Whitespace selects the existing LocalDB default.</param>
    /// <param name="readServerVersion">Readiness probe for the chosen connection. Returns null for an invalid or unavailable endpoint.</param>
    /// <param name="prepareRemainingDependencies">Continuation used only after the selected fixture is ready.</param>
    /// <exception cref="InvalidOperationException">The selected fixture is missing, unsupported, or unavailable.</exception>
    internal static void BeforeProviderProvisioning(
        string? configuredConnection, Func<string, Version?> readServerVersion, Action prepareRemainingDependencies)
    {
        var version = readServerVersion(SqlServerTestConnection.Resolve(configuredConnection));
        if (string.IsNullOrWhiteSpace(configuredConnection))
        {
            if (version is null || version < MinimumLocalDbVersion)
                throw new InvalidOperationException(
                    "A reachable SQL Server LocalDB 15.0 or newer is required. Use an existing supported LocalDB or set MCP_TEST_SQLSERVER_CONNECTION to a usable test fixture.");
        }
        else if (version is null)
        {
            throw new InvalidOperationException(
                "MCP_TEST_SQLSERVER_CONNECTION did not identify a usable SQL Server test fixture. Check that the connection is valid and the configured endpoint accepts it.");
        }

        prepareRemainingDependencies();
    }

    /// <summary>Connects with the test client and reports the actual engine version without retaining provider diagnostics.</summary>
    /// <param name="connectionString">The exact test fixture connection supplied by the resolver.</param>
    /// <returns>The server version, or null when the fixture is invalid or unavailable.</returns>
    internal static Version? ReadServerVersion(string connectionString)
    {
        try
        {
            using var connection = new SqlConnection(connectionString);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(SqlServerTestConnection.ConnectTimeoutSeconds));
            connection.OpenAsync(deadline.Token).GetAwaiter().GetResult();
            return Version.TryParse(connection.ServerVersion, out var version) ? version : null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or
            SqlException or OperationCanceledException or NotSupportedException)
        {
            return null;
        }
    }
}
