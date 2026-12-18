using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Compares workspace-key admission with a signed project read-only grant against the ordinary node routes.</summary>
    /// <remarks>2026-12-18: FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-012 and TEST-MCP-233.</remarks>
    internal static async Task VerifyPublicationWorkspaceAuthorizationAsync()
    {
        var issuer = new LocalTokenIssuer($"fed.project.{FederationLocalExecutionContract.Atlas:D}.read");
        var wrapper = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_PHASE7_PROJECT_WRAPPER_PROBE");
        await using var probe = new NativeLocalExecutionProbe("LG", "LocalProxy", issuer: issuer,
            exposeWrapperFixture: !string.IsNullOrWhiteSpace(wrapper));
        await probe.PrepareAsync();
        await probe.VerifyPublicationWorkspaceAuthorizationCoreAsync();
        if (!string.IsNullOrWhiteSpace(wrapper))
            await probe.VerifyReadOnlyInstalledWrappersAsync(wrapper, issuer);
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Uses the installed wrappers and the real bearer handler with only a signed Atlas read grant.</summary>
        /// <remarks>2026-12-18: FR-MCP-185 ac-PluginLeastPrivilegeDenial and TEST-MCP-233.
        /// The credential is synthetic, confined to the child process home, and absent from process arguments and receipts.</remarks>
        internal async Task VerifyReadOnlyInstalledWrappersAsync(string script, LocalTokenIssuer tokenIssuer)
        {
            await WriteInstalledWrapperMarkerAsync();
            var home = await WriteInstalledWrapperSessionAsync("read", tokenIssuer.Issue(Route.OwnerSubjectId));
            var expected = ReadBranchState();
            var receipt = await RunInstalledWrapperProbeAsync(script, home, "-Branch", Route.Branch, "-RequestId", Guid.NewGuid().ToString("D"));
            var observations = receipt.EnumerateArray().ToArray();
            Assert.Equal(9, observations.Select(static observation => observation.GetProperty("layout").GetString()).Distinct().Count());
            Assert.Equal(9, observations.Length);
            Assert.All(observations, observation =>
            {
                Assert.Equal(403, observation.GetProperty("status").GetInt32());
                Assert.Equal("unauthorized_project", observation.GetProperty("code").GetString());
                Assert.False(observation.GetProperty("publish").GetBoolean());
            });
            Assert.Equal(expected, ReadBranchState());
            Assert.Equal(0, LegacyOutboundInvocations);
            TestContext.Current.TestOutputHelper?.WriteLine(receipt.GetRawText());
        }

        /// <summary>Writes a signed test marker for the native node's real loopback listener.</summary>
        /// <remarks>2026-12-18: TEST-MCP-233/237. The marker registers only the disposable receiver workspace.</remarks>
        private async Task WriteInstalledWrapperMarkerAsync()
        {
            var origin = Assert.IsType<Uri>(Client.BaseAddress);
            Assert.True(origin.IsLoopback && !origin.IsDefaultPort);
            var tokenService = Host.Services.GetRequiredService<WorkspaceTokenService>();
            var apiKey = tokenService.GetToken(_workspace) ?? tokenService.GenerateToken(_workspace);
            await MarkerFileService.WriteMarkerAsync(_workspace, origin.Port, "Atlas project identity fixture",
                ct: TestContext.Current.CancellationToken, globalPromptTemplate: "Isolated Atlas project identity fixture.",
                apiKey: apiKey, overrideBaseUrl: origin.GetLeftPart(UriPartial.Authority));
        }

        /// <summary>Creates a private process-local home with the supplied synthetic exact-origin login.</summary>
        /// <remarks>2026-12-18: TEST-MCP-233/237. The credential stays out of process arguments and receipts.</remarks>
        private async Task<string> WriteInstalledWrapperSessionAsync(string label, string token)
        {
            if (!OperatingSystem.IsLinux())
                throw new PlatformNotSupportedException("The installed wrapper fixture needs child-process .NET home isolation.");

            var origin = Assert.IsType<Uri>(Client.BaseAddress);
            var home = Path.Combine(_workspace, $"fixture-home-{label}");
            var tokens = Path.Combine(home, ".mcpserver");
            Directory.CreateDirectory(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.CreateDirectory(tokens, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var cache = Path.Combine(tokens, "tokens.json");
            await File.WriteAllTextAsync(cache, JsonSerializer.Serialize(new
            {
                AccessToken = token,
                ApiOrigin = origin.GetLeftPart(UriPartial.Authority),
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10),
            }), TestContext.Current.CancellationToken);
            File.SetUnixFileMode(cache, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return home;
        }

        /// <summary>Runs a receipt-emitting installed wrapper probe in an isolated signed-in home.</summary>
        /// <remarks>2026-12-18: TEST-MCP-233/237. Only non-credential fixture inputs are passed as arguments.</remarks>
        private async Task<JsonElement> RunInstalledWrapperProbeAsync(string script, string home, params string[] arguments)
        {
            var ct = TestContext.Current.CancellationToken;
            var start = new ProcessStartInfo("pwsh")
            {
                WorkingDirectory = _workspace,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.Environment["HOME"] = home;
            foreach (var value in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-Workspace", _workspace,
                         "-Project", Route.ProjectId.ToString("D") }.Concat(arguments))
                start.ArgumentList.Add(value);

            using var process = Assert.IsType<Process>(Process.Start(start));
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(ct);
                var errors = process.StandardError.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);
                Assert.True(process.ExitCode == 0, await errors);
                using var receipt = JsonDocument.Parse(await output);
                return receipt.RootElement.Clone();
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
        }

        /// <summary>Verifies capabilities and exact operation refusal before any publication side effect.</summary>
        internal async Task VerifyPublicationWorkspaceAuthorizationCoreAsync()
        {
            var ct = TestContext.Current.CancellationToken;
            var projectPath = $"/qbrainai/federation/projects/{Route.ProjectId:D}";
            var mutation = $"{projectPath}/branches/main/publication/{Guid.NewGuid():D}/resume";
            var before = ReadBranchState();
            await AssertAuthorizationAsync(null, HttpStatusCode.Unauthorized, "invalid_token");
            await AssertAuthorizationAsync(Route.OwnerSubjectId, HttpStatusCode.Forbidden, "unauthorized_project");
            Assert.Equal(before, ReadBranchState());

            async Task AssertAuthorizationAsync(string? subject, HttpStatusCode expectedStatus, string expectedCode)
            {
                using var capabilities = CreateRequest(HttpMethod.Get, string.Empty, subject: subject);
                capabilities.RequestUri = new Uri($"/qbrainai/federation/capabilities?projectId={Route.ProjectId:D}", UriKind.Relative);
                using var advertised = await Client.SendAsync(capabilities, ct);
                Assert.Equal(HttpStatusCode.OK, advertised.StatusCode);
                var capabilityList = (await advertised.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("capabilities");
                var verbs = capabilityList.EnumerateArray().Select(static item => item.GetString()).ToArray();
                Assert.DoesNotContain("publish", verbs);

                using var resume = CreateRequest(HttpMethod.Post, string.Empty, subject: subject);
                resume.RequestUri = new Uri(mutation, UriKind.Relative);
                using var response = await Client.SendAsync(resume, ct);
                Assert.Equal(expectedStatus, response.StatusCode);
                var error = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                Assert.Equal(expectedCode, error.GetProperty("code").GetString());
            }
        }
    }
}

/// <summary>Verifies the current REST authorization boundary with the credential shapes available to plugin callers.</summary>
/// <remarks>2026-12-18: FR-MCP-185 ac-PluginLeastPrivilegeDenial and TEST-MCP-233.</remarks>
public sealed class FederationWorkspacePublicationAuthorizationTests
{
    /// <summary>Verifies the key-only and project read-only paths distinctly before treating a wrapper fixture as native evidence.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public Task WorkspaceKeyAndProjectReadGrantCannotResumePublication() =>
        FederationLocalExecutionBindingTests.VerifyPublicationWorkspaceAuthorizationAsync();
}
