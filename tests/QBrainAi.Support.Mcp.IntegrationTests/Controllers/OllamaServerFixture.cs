using System.Diagnostics;
using QBrainAi.TestSupport.Ollama;

namespace QBrainAi.Support.Mcp.IntegrationTests.Controllers;

/// <summary>
/// TEST-MCP-QBOLLAMA-001 / TEST-MCP-QBOLLAMA-002: xUnit fixture that guarantees a reachable Ollama server
/// for the live QuadBrain integration cases. Adopts an already-running server and leaves it alone at teardown,
/// or launches 'ollama serve' from a discovered executable and terminates that process at teardown.
/// Implements FR-MCP-QBOLLAMA-002 over <see cref="OllamaServerController"/>.
/// </summary>
public sealed class OllamaServerFixture : IAsyncLifetime
{
    private const string TagsEndpoint = "http://localhost:11434/api/tags";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(60);

    private readonly OllamaServerController _controller;
    private readonly Lazy<Task> _ready;

    /// <summary>Initializes the fixture with the real probe, executable resolver, and process launcher.</summary>
    /// <remarks>2026-12-11, TEST-MCP-QBOLLAMA-001 AC-001 through AC-004: start the shared fixture when a case uses live inference.</remarks>
    public OllamaServerFixture()
    {
        _controller = new OllamaServerController(
            probeAsync: ProbeAsync,
            resolveExecutable: ResolveExecutable,
            startProcess: StartServerProcess,
            pollInterval: PollInterval,
            startupTimeout: StartupTimeout);
        _ready = new Lazy<Task>(() => _controller.EnsureRunningAsync(CancellationToken.None));
    }

    /// <summary>Gets a value indicating whether this fixture launched the server it is using.</summary>
    public bool StartedByFixture => _controller.LastResult?.StartedByController ?? false;

    /// <inheritdoc />
    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <summary>Starts or adopts the server once when a live case needs it.</summary>
    /// <returns>The shared startup task for the live cases in the test class.</returns>
    internal Task EnsureRunningAsync() => _ready.Value;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
        => await _controller.StopAsync(CancellationToken.None).ConfigureAwait(false);

    private static async Task<bool> ProbeAsync(CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = ProbeTimeout };
        try
        {
            using var response = await client.GetAsync(new Uri(TagsEndpoint), cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private static string? ResolveExecutable()
    {
        var candidates = new List<string>();

        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                candidates.Add(Path.Combine(directory.Trim(), OperatingSystem.IsWindows() ? "ollama.exe" : "ollama"));
            }
            catch (ArgumentException)
            {
                // Ignore malformed PATH entries rather than failing discovery.
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(localAppData, "Programs", "Ollama", "ollama.exe"));
        // Matches the portable install locations used by the InstallOllama Nuke target (TR-MCP-NUKE-019):
        // the Windows zip puts the executable at the folder root, the Linux tarball under bin/.
        candidates.Add(Path.Combine(localAppData, "QBrainAi", "test-tools", "ollama", "ollama.exe"));
        candidates.Add(Path.Combine(localAppData, "QBrainAi", "test-tools", "ollama", "bin", "ollama"));

        return candidates.FirstOrDefault(File.Exists);
    }

    private static IOllamaProcessHandle StartServerProcess(string executablePath)
    {
        var process = Process.Start(new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = "serve",
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException($"Failed to start the Ollama server process from '{executablePath}'.");

        return new OllamaProcessHandle(process);
    }

    private sealed class OllamaProcessHandle : IOllamaProcessHandle
    {
        private readonly Process _process;

        internal OllamaProcessHandle(Process process) => _process = process;

        public bool HasExited => _process.HasExited;

        public void Kill() => _process.Kill(entireProcessTree: true);

        public void Dispose() => _process.Dispose();
    }
}
