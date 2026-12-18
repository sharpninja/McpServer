using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation;

/// <summary>Connects the enrollment and identity assertions to an installed wrapper and a disposable native host.</summary>
/// <remarks>2026-12-18: FR-MCP-176 ac-PluginEnrollmentDiagnostics and FR-MCP-182 ac-PluginIdentityDiagnostics, TEST-MCP-224/230.</remarks>
internal sealed class InstalledDiagnosticWrapper
{
    private const string LayoutVariable = "QBRAIN_FEDERATION_PHASE7_PROJECT_DIAGNOSTIC_LAYOUT";
    internal const string ScriptVariable = "QBRAIN_FEDERATION_PHASE7_PROJECT_DIAGNOSTIC_PROBE";

    private readonly string _script;
    private readonly string _workspace;
    private readonly string _home;

    private InstalledDiagnosticWrapper(string script, string workspace, string home)
    {
        _script = script;
        _workspace = workspace;
        _home = home;
    }

    /// <summary>Writes a signed loopback marker and, when supplied, a private exact-origin fixture session.</summary>
    /// <remarks>2026-12-18: TEST-MCP-224/230. The temporary home and wrapper caches are outside the observed workspace.</remarks>
    internal static async Task<InstalledDiagnosticWrapper> CreateAsync(string script, string workspace, string home,
        Uri origin, string apiKey, string? bearer, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The installed wrapper fixture requires Linux child home isolation.");

        Assert.True(origin.IsLoopback && !origin.IsDefaultPort);
        Directory.CreateDirectory(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (bearer is not null)
        {
            var tokens = Path.Combine(home, ".mcpserver");
            Directory.CreateDirectory(tokens, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var cache = Path.Combine(tokens, "tokens.json");
            await File.WriteAllTextAsync(cache, JsonSerializer.Serialize(new
            {
                AccessToken = bearer,
                ApiOrigin = origin.GetLeftPart(UriPartial.Authority),
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5),
            }), cancellationToken);
            File.SetUnixFileMode(cache, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        await MarkerFileService.WriteMarkerAsync(workspace, origin.Port, "Isolated federation diagnostic fixture",
            ct: cancellationToken, globalPromptTemplate: "Isolated federation diagnostic fixture.",
            apiKey: apiKey, overrideBaseUrl: origin.GetLeftPart(UriPartial.Authority));
        return new InstalledDiagnosticWrapper(script, workspace, home);
    }

    /// <summary>Gets the bound socket origin for a fixture exercised by a separate process.</summary>
    /// <remarks>2026-12-18: TEST-MCP-224/230/231. Use the dynamic Kestrel address for typed and installed clients.</remarks>
    internal static Uri GetSocketOrigin(IServiceProvider services) =>
        new(services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());

    /// <summary>Lists the pinned layouts, with an optional focused reproduction for one layout.</summary>
    internal static IEnumerable<string> SelectLayouts()
    {
        string[] layouts = ["claude-code", "claude-cowork", "cline", "cline-v2", "codex", "copilot", "grok-bot", "grok", "opencode"];
        var selected = Environment.GetEnvironmentVariable(LayoutVariable);
        Assert.True(selected is null || layouts.Contains(selected, StringComparer.Ordinal));
        return layouts.Where(layout => selected is null || layout == selected);
    }

    /// <summary>Returns the wrapper's exact result or structured refusal without returning credentials.</summary>
    internal async Task<JsonElement> InvokeAsync(string layout, string operation, Guid projectId, CancellationToken ct, params string[] arguments)
    {
        var cache = Path.Combine(_home, "cache-" + layout);
        Directory.CreateDirectory(cache);
        var start = new ProcessStartInfo("pwsh")
        {
            WorkingDirectory = _workspace,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment["HOME"] = _home;
        foreach (var value in new[] { "-NoProfile", "-NonInteractive", "-File", _script, "-Workspace", _workspace,
                     "-Cache", cache, "-Layout", layout, "-Operation", operation, "-Project", projectId.ToString("D") }.Concat(arguments))
            start.ArgumentList.Add(value);
        using var process = Assert.IsType<Process>(Process.Start(start));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var errors = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            Assert.True(process.ExitCode == 0, await errors);
            using var json = JsonDocument.Parse(await output);
            return json.RootElement.Clone();
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }
}