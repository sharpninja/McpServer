using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Records the Windows local SQL health operation from the four-operation B12 isolation contract.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B12; FR-MCP-185 ac-SqlPortUnreachableAcrossLink;
/// TR-MCP-FEDERATION-012 and TEST-MCP-233. This binding owns one host's loopback health query.
/// 2026-12-04: FR-MCP-185 ac-SqlPortUnreachableAcrossLink, TR-MCP-FEDERATION-012 and TEST-MCP-233.
/// Measures the second host's native local listener and SQL health under the same assertions.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase0Task007WindowsSqlLoopbackTests(ITestOutputHelper output)
{
    /// <summary>Confirms actual Windows loopback binding and a successful SELECT 1 against the owned server.</summary>
    [Fact]
    public void OwnedWindowsSqlLoopbackIsListeningAndHealthy()
    {
        Assert.Equal(OperatingSystem.IsWindows() ? "PAYTON-LEGION2" : "LAB-OMARCHY", Environment.MachineName);
        var ownership = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK007_HUB_OWNERSHIP");
        Assert.False(string.IsNullOrWhiteSpace(ownership), "Supply the Nuke-owned Dolt receipt.");
        var store = new Phase0Task004NativeStateStore(ownership);
        using var capture = File.OpenRead(ownership);
        var ownershipSha256 = Convert.ToHexString(SHA256.HashData(capture));
        capture.Position = 0;
        using var manifest = JsonDocument.Parse(capture);
        var owner = manifest.RootElement;
        var port = owner.GetProperty("port").GetInt32();
        var pid = owner.GetProperty("processId").GetInt32();

        var socket = Assert.Single(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(),
            listener => listener.Port == port);
        Assert.Equal(IPAddress.Loopback, socket.Address);
        using var connection = store.OpenDolt(null);
        var destination = new MySqlConnectionStringBuilder(connection.ConnectionString);
        Assert.Equal(IPAddress.Loopback.ToString(), destination.Server);
        Assert.Equal((uint)port, destination.Port);
        using var query = Phase0Task004NativeStateStore.Command(connection, "SELECT 1");
        var actual = Convert.ToInt32(Assert.IsAssignableFrom<IConvertible>(query.ExecuteScalar()), CultureInfo.InvariantCulture);
        Assert.Equal(1, actual);

        output.WriteLine(JsonSerializer.Serialize(new
        {
            sourceHost = Environment.MachineName, targetHost = Environment.MachineName,
            address = socket.Address.ToString(), port = socket.Port, pid, ownershipSha256,
            localHealth = true, connected = true, healthValue = actual, command = "SELECT 1",
            observedAt = DateTimeOffset.Now
        }));
    }
}
