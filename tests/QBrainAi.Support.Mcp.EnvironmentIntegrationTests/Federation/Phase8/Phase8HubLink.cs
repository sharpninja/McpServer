using System.Net;
using System.Net.Sockets;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Starts one isolated peer's hub link disconnected and restores it on the same loopback authority.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, FR-MCP-174/175/178/179/181/185, TEST-MCP-222/223/226/227/229/233.
/// The Atlas test workers keep their configured TLS pins and native authentication throughout the partition.</remarks>
internal sealed class Phase8HubLink : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _refused = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _serve;
    private int _connected;
    private int _upstreamPort;

    /// <summary>Reserves an isolated loopback port without allowing connections to the hub.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-227/ac-MissedNotificationReconciles. The advertised port never changes.</remarks>
    internal Phase8HubLink()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _serve = ServeAsync(_stop.Token);
    }

    /// <summary>Gets the stable port that the peer uses before and after recovery.</summary>
    internal int Port { get; }

    /// <summary>Waits until a real peer connection is rejected during the partition.</summary>
    internal Task WaitForRefusalAsync(CancellationToken cancellationToken) => _refused.Task.WaitAsync(cancellationToken);

    /// <summary>Allows future connections to reach the same isolated hub.</summary>
    internal void Restore() => Interlocked.Exchange(ref _connected, 1);

    /// <summary>Connects this fixed authority to its own active gateway listener or clears a retired listener.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-233/ac-UnknownCertificatePinRejected and TEST-MCP-227/ac-MissedNotificationReconciles.</remarks>
    internal void SetUpstream(int port) => Volatile.Write(ref _upstreamPort, port);

    /// <summary>Stops the isolated listener and drains its active connections.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await _serve.ConfigureAwait(false);
        }
        finally
        {
            _listener.Stop();
            _stop.Dispose();
        }
    }

    /// <summary>Refuses disconnected peers and forwards only to the test gateway after restoration.</summary>
    private async Task ServeAsync(CancellationToken token)
    {
        var connections = new List<Task>();
        try
        {
            while (true)
            {
                var peer = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                var connected = Volatile.Read(ref _connected) != 0;
                var port = Volatile.Read(ref _upstreamPort);
                if (!connected || port == 0)
                {
                    peer.Dispose();
                    if (!connected)
                        _refused.TrySetResult();
                    continue;
                }

                connections.Add(ForwardAsync(peer, port, token));
                connections.RemoveAll(connection => connection.IsCompletedSuccessfully);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The owning fixture is closing.
        }
        finally
        {
            await Task.WhenAll(connections).ConfigureAwait(false);
        }
    }

    /// <summary>Copies the peer's encrypted transport without terminating TLS.</summary>
    private static async Task ForwardAsync(TcpClient peer, int hubPort, CancellationToken token)
    {
        using (peer)
        using (var hub = new TcpClient(AddressFamily.InterNetwork))
        using (var transfer = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            try
            {
                await hub.ConnectAsync(IPAddress.Loopback, hubPort, token).ConfigureAwait(false);
                await using var peerStream = peer.GetStream();
                await using var hubStream = hub.GetStream();
                var request = peerStream.CopyToAsync(hubStream, transfer.Token);
                var response = hubStream.CopyToAsync(peerStream, transfer.Token);
                await Task.WhenAny(request, response).ConfigureAwait(false);
                await transfer.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(request, response).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (transfer.IsCancellationRequested)
            {
                // One direction or the fixture has closed.
            }
            catch (Exception error) when (error is IOException or SocketException)
            {
                // A peer or the disposable gateway closed the connection.
            }
        }
    }
}
