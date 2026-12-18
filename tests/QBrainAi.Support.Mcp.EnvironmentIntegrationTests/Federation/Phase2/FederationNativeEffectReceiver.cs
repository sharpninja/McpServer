using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Runs B through the pinned HTTPS and native Dolt paths and observes the real external command boundaries.</summary>
    /// <remarks>2026-12-16: TASK-FEDPH6-005, FR-MCP-188 ac-ImportDoesNotSendExternalAction and
    /// ac-RetryDoesNotRepeatEffect, TR-MCP-FEDERATION-015 and TEST-MCP-236. Only the external effect dependencies are observed substitutes.</remarks>
    internal static async Task WithPhase6EffectPollingNodeAsync(FederationProjectRoute route, string receiverConnection,
        FederationNativeCloneRemote remote,
        string pin, string secret, Func<Func<Guid, Task<(long Generation, Guid ReceiptId)>>, Func<string, Task>, Task> verify)
    {
        var wrapperProbe = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_PHASE7_EFFECT_WRAPPER_PROBE");
        var dependencies = new ObservedEffectDependencies();
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        await using var receiver = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
            issuer: new LocalTokenIssuer(), effects: dependencies, settings: settings, externalProject: receiverConnection,
            exposeWrapperFixture: !string.IsNullOrWhiteSpace(wrapperProbe));
        await receiver.PrepareAsync();

        await receiver.VerifyEffectDeliveryAsync(verify, route);
        Assert.Empty(dependencies.GitHub.ReceivedCalls());
        Assert.Equal(0, dependencies.ApplyCalls);
        Assert.Equal(0, receiver.LegacyOutboundInvocations);
        await receiver.VerifyExplicitExternalEffectAsync(route, dependencies.GitHub);
        if (!string.IsNullOrWhiteSpace(wrapperProbe))
        {
            dependencies.GitHub.ClearReceivedCalls();
            await receiver.VerifyInstalledEffectWrappersAsync(route, dependencies.GitHub, wrapperProbe);
        }
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Wakes the normal worker after the fixture is ready and captures safe state if its receipt does not arrive.</summary>
        /// <remarks>2026-12-16: FR-MCP-188 ac-ImportDoesNotSendExternalAction and ac-RetryDoesNotRepeatEffect,
        /// TR-MCP-FEDERATION-015, TEST-MCP-236. Reuses the production poll cadence and fixture diagnostics.</remarks>
        internal async Task VerifyEffectDeliveryAsync(
            Func<Func<Guid, Task<(long Generation, Guid ReceiptId)>>, Func<string, Task>, Task> verify,
            FederationProjectRoute route)
        {
            using var diagnostics = new PublicationWorkerDiagnostics();
            Host.Services.GetRequiredService<ILoggerFactory>().AddProvider(diagnostics);
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            try
            {
                await verify(requestId => RequestImmediateSyncAsync(route, requestId),
                    head => VerifyPluginDataReceivedAsync(route, head));
            }
            catch (TimeoutException exception)
            {
                var state = await DescribeWorkerAsync(diagnostics, () => exception.Message);
                throw new TimeoutException(state, exception);
            }
        }

        /// <summary>Separately requests a synthetic external command through the authenticated client and checks its result.</summary>
        /// <remarks>2026-12-17: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.
        /// Only the fixture GitHub dependency handles the outbound call, and only after an explicit authenticated request.</remarks>
        internal async Task VerifyExplicitExternalEffectAsync(FederationProjectRoute route, IGitHubCliService github)
        {
            const string title = "Explicit fixture operation after receiving history";
            const string url = "https://example.invalid/federation-fixture/issues/271";
            const int number = 271;
            var token = TestContext.Current.CancellationToken;
            var command = new QBrainAi.Client.Models.GitHubIssueRequest { Title = title };
            github.CreateIssueAsync(title, null, Arg.Any<CancellationToken>())
                .Returns(new GitHubCreateIssueResult(true, number, url, null));

            using var denied = CreateRequest(HttpMethod.Post, string.Empty);
            denied.RequestUri = new Uri("/qbrainai/gh/issues", UriKind.Relative);
            denied.Headers.Remove("X-Api-Key");
            denied.Content = System.Net.Http.Json.JsonContent.Create(command);
            using var deniedResponse = await Client.SendAsync(denied, token);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, deniedResponse.StatusCode);
            Assert.Empty(github.ReceivedCalls());

            using var authorized = CreateRequest(HttpMethod.Post, string.Empty, subject: route.OwnerSubjectId);
            var client = new QBrainAi.Client.QBrainAiClient(Client, new QBrainAi.Client.QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = authorized.Headers.GetValues("X-Workspace-Path").Single(),
                BearerToken = authorized.Headers.Authorization?.Parameter,
            });
            var repl = new QBrainAi.Repl.Core.GenericClientPassthrough(client);
            var arguments = new Dictionary<string, object?> { ["request"] = command };
            var result = Assert.IsType<QBrainAi.Client.Models.GitHubCreateIssueResult>(await repl.InvokeAsync(
                "github", nameof(QBrainAi.Client.GitHubClient.CreateIssueAsync), arguments, token));

            Assert.Equal((number, url), (result.Number, result.Url));
            Assert.Single(github.ReceivedCalls());
            await github.Received(1).CreateIssueAsync(title, null, Arg.Any<CancellationToken>());
        }

        /// <summary>Runs the installed wrappers on the same native receiver after import and replay, with a local substitute for the external command.</summary>
        /// <remarks>2026-12-18: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.</remarks>
        internal async Task VerifyInstalledEffectWrappersAsync(FederationProjectRoute route, IGitHubCliService github, string script)
        {
            const string title = "Explicit installed wrapper effect witness";
            const string url = "https://example.invalid/federation-fixture/issues/272";
            const int number = 272;
            var ct = TestContext.Current.CancellationToken;
            var origin = Assert.IsType<Uri>(Client.BaseAddress);
            Assert.True(origin.IsLoopback && !origin.IsDefaultPort);
            const string nonce = "effect-wrapper-native-health";
            using var healthTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            healthTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            var timer = Stopwatch.StartNew();
            using var health = await Client.GetAsync(new Uri($"/health?nonce={nonce}", UriKind.Relative), healthTimeout.Token);
            var healthBody = await health.Content.ReadAsStringAsync(healthTimeout.Token);
            TestContext.Current.TestOutputHelper?.WriteLine($"Native fixture health response: {(int)health.StatusCode} in {timer.ElapsedMilliseconds} ms.");
            health.EnsureSuccessStatusCode();
            using var healthJson = JsonDocument.Parse(healthBody);
            Assert.Equal(nonce, healthJson.RootElement.GetProperty("nonce").GetString());
            var tokenService = Host.Services.GetRequiredService<WorkspaceTokenService>();
            var apiKey = tokenService.GetToken(_workspace) ?? tokenService.GenerateToken(_workspace);
            await MarkerFileService.WriteMarkerAsync(_workspace, origin.Port, "Atlas effect fixture",
                ct: ct, globalPromptTemplate: "Isolated Atlas effect fixture.", apiKey: apiKey,
                overrideBaseUrl: origin.GetLeftPart(UriPartial.Authority));
            var branchState = (await CommitHistory.StatusAsync(route, ct)).Local;
            github.CreateIssueAsync(Arg.Is<string>(name => name != null && name.StartsWith(title, StringComparison.Ordinal)),
                    Arg.Is<string?>(body => body == null), Arg.Any<CancellationToken>())
                .Returns(new GitHubCreateIssueResult(true, number, url, null));

            var pwsh = Environment.GetEnvironmentVariable("QBRAIN_FEDERATION_PHASE5_PWSH");
            Assert.False(string.IsNullOrWhiteSpace(pwsh));
            var start = new ProcessStartInfo(pwsh)
            {
                WorkingDirectory = _workspace,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-Workspace", _workspace,
                         "-Project", route.ProjectId.ToString("D"), "-Branch", route.Branch, "-ExpectedHead", branchState.Head, "-Title", title })
                start.ArgumentList.Add(argument);

            using var process = Assert.IsType<Process>(Process.Start(start));
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(ct);
                var stderr = process.StandardError.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);
                var error = await stderr;
                Assert.True(process.ExitCode == 0, error);
                var response = await stdout;
                using var json = JsonDocument.Parse(response);
                var rows = json.RootElement.EnumerateArray().ToArray();
                Assert.Equal(9, rows.Length);
                Assert.Equal(9, rows.Select(static row => row.GetProperty("layout").GetString()).Distinct().Count());
                Assert.Equal(9, github.ReceivedCalls().Count());
                foreach (var row in rows)
                {
                    Assert.Equal(number, row.GetProperty("resultNumber").GetInt32());
                    Assert.Equal(url, row.GetProperty("resultUrl").GetString());
                    Assert.Equal(branchState.Head, row.GetProperty("head").GetString());
                    Assert.Equal("data_received", row.GetProperty("outcome").GetString());
                    Assert.Equal(0, row.GetProperty("importEffects").GetInt32());
                    await github.Received(1).CreateIssueAsync(row.GetProperty("title").GetString()!, null, Arg.Any<CancellationToken>());
                }
                Assert.Equal(branchState, (await CommitHistory.StatusAsync(route, ct)).Local);
                TestContext.Current.TestOutputHelper?.WriteLine(response);
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
        }

        /// <summary>Reads synchronization success through the typed client used by the installed wrappers.</summary>
        /// <remarks>2026-12-17: FR-MCP-188 ac-PluginEffectBoundary, TR-MCP-FEDERATION-015 and TEST-MCP-236.
        /// The outer fixture pins the branch head and independently observes the external dispatch boundary.</remarks>
        private async Task VerifyPluginDataReceivedAsync(FederationProjectRoute route, string head)
        {
            using var request = CreateRequest(HttpMethod.Get, string.Empty, subject: route.OwnerSubjectId);
            var client = new QBrainAi.Client.QBrainAiClient(Client, new QBrainAi.Client.QBrainAiClientOptions
            {
                BaseUrl = Client.BaseAddress!,
                WorkspacePath = request.Headers.GetValues("X-Workspace-Path").Single(),
                BearerToken = request.Headers.Authorization?.Parameter,
            });
            var repl = new QBrainAi.Repl.Core.GenericClientPassthrough(client);
            var arguments = new Dictionary<string, object?>
            {
                ["projectId"] = route.ProjectId.ToString("D"),
                ["branch"] = route.Branch,
            };
            var result = Assert.IsType<QBrainAi.Client.Models.FederationProjectBranchStatus>(await repl.InvokeAsync(
                "federation", nameof(QBrainAi.Client.FederationClient.GetProjectBranchStatusAsync),
                arguments, TestContext.Current.CancellationToken));

            Assert.Equal((route.ProjectId, route.Branch, head), (result.ProjectId, result.Branch, result.LocalHead));
            Assert.Equal("data_received", result.SyncOutcome);
            Assert.Equal(head, result.DataReceivedHead);
            Assert.Equal(0, result.ExternalOperationsExecuted);
        }
    }
}