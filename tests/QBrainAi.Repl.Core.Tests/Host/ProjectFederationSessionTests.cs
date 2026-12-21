using QBrainAi.Client;
using QBrainAi.Repl.Core;
using QBrainAi.Repl.Host;

namespace QBrainAi.Repl.Core.Tests.Host;

/// <summary>Checks that protected Phase 7 commands use only the signed-in project identity.</summary>
/// <remarks>2026-12-18: FR-MCP-181 ac-PluginRecoveryControls, FR-MCP-185 ac-PluginLeastPrivilegeDenial,
/// FR-MCP-189 ac-PluginEditingOwnership, FR-MCP-183 ac-ReconnectRevalidatesContext,
/// TEST-MCP-229/231/233/237. Includes origin, expiry, routing, and refusal controls.
/// FR-MCP-180 ac-StaleReviewRejected and FR-MCP-183 ac-EveryPluginUsesSameContract.
/// Fenced commit and review submission exercise the same exact-origin admission.</remarks>
public sealed class ProjectFederationSessionTests
{
    private const string Destination = "https://legion.example:7147";
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    /// <summary>Exercises an independent scripted credential boundary before binding the actual dispatcher.</summary>
    internal static async Task VerifyMockGateAsync()
    {
        var approved = new[] { "ResumeAuthoredPublicationAsync", "CancelAuthoredPublicationAsync", "RequestEditLeaseAsync",
            "ReleaseEditLeaseAsync", "PreviewEditTakeoverAsync", "TakeoverEditLeaseAsync", "RevalidateBranchSessionAsync",
            "CommitBranchAsync", "ResolveProjectReviewAsync", "ShareAuthoredPublicationAsync" };
        bool RequiresIdentity(string client, string method) =>
            string.Equals(client, "federation", StringComparison.OrdinalIgnoreCase) && approved.Contains(method, StringComparer.OrdinalIgnoreCase);

        IGenericClientPassthrough Build(RecordingClient workspace, Func<IGenericClientPassthrough?> signedIn) =>
            new ScriptedBinding((client, method) => RequiresIdentity(client, method)
                ? signedIn() ?? throw new McpUnauthorizedException("Scripted missing session.", "invalid_token")
                : workspace);

        await CheckBoundaryAsync(Build);
        var misrouted = await Record.ExceptionAsync(() => CheckBoundaryAsync((workspace, _) => workspace));
        Assert.NotNull(misrouted);
        var broadened = await Record.ExceptionAsync(() => CheckBoundaryAsync((_, signedIn) =>
            new ScriptedBinding((_, _) => signedIn() ?? throw new McpUnauthorizedException("Scripted missing session.", "invalid_token"))));
        Assert.NotNull(broadened);
        var fallback = await Record.ExceptionAsync(() => CheckBoundaryAsync((workspace, signedIn) =>
            new ScriptedBinding((client, method) => RequiresIdentity(client, method) ? signedIn() ?? workspace : workspace)));
        Assert.NotNull(fallback);
    }

    /// <summary>Runs the same mock-verified assertions against the actual wrapper method dispatcher.</summary>
    [Fact]
    public Task ProductionBinding() =>
        CheckBoundaryAsync((workspace, signedIn) => new OperatorMigrationPassthrough(workspace, signedIn));

    /// <summary>Checks each literal command, alternate scopes, origin refusal, and preservation of server denial.</summary>
    private static async Task CheckBoundaryAsync(Func<RecordingClient, Func<IGenericClientPassthrough?>, IGenericClientPassthrough> bind)
    {
        var protectedMethods = new[] { "ResumeAuthoredPublicationAsync", "CancelAuthoredPublicationAsync", "RequestEditLeaseAsync",
            "ReleaseEditLeaseAsync", "PreviewEditTakeoverAsync", "TakeoverEditLeaseAsync", "RevalidateBranchSessionAsync",
            "CommitBranchAsync", "ResolveProjectReviewAsync", "ShareAuthoredPublicationAsync" };
        var ct = TestContext.Current.CancellationToken;
        var arguments = new Dictionary<string, object?> { ["requestId"] = Guid.Parse("b3bc9dee-dcb4-4a79-9eb4-9b9a94d81b47") };
        var ordinary = new RecordingClient("workspace");
        var signedIn = new RecordingClient("project");
        var origin = Destination;
        var lifetime = 31;
        var sessionLookups = 0;

        var dispatcher = bind(ordinary, () =>
        {
            sessionLookups++;
            var cached = new LoginHandler.CachedToken
            {
                ApiOrigin = origin,
                AccessToken = "synthetic-project-identity",
                ExpiresAtUtc = Now.UtcDateTime.AddSeconds(lifetime),
            };
            return LoginHandler.GetOperatorAccessToken(cached, new Uri(Destination), Now) is null ? null : signedIn;
        });

        foreach (var method in protectedMethods)
            Assert.Equal("project", await dispatcher.InvokeAsync("Federation", method, arguments, ct));

        Assert.Empty(ordinary.Calls);
        Assert.Equal(protectedMethods.Select(method => ("Federation", method, arguments, ct)), signedIn.Calls);
        Assert.Equal(protectedMethods.Length, sessionLookups);

        foreach (var (client, method) in new[]
        {
            ("federation", "GetProjectBranchStatusAsync"), ("federation", "GetAuthoredPublicationStatusAsync"),
            ("federation", "ResumeAuthoredPublicationAsyncExtra"), ("todo", "RequestEditLeaseAsync"),
        })
            Assert.Equal("workspace", await dispatcher.InvokeAsync(client, method, arguments, ct));
        Assert.Equal(4, ordinary.Calls.Count);
        Assert.Equal(protectedMethods.Length, sessionLookups);

        foreach (var (testOrigin, seconds) in new[]
        {
            ("", 31), ("https://other.example:7147", 31), ("https://legion.example:7443", 31),
            ("http://legion.example:7147", 31), (Destination, 30),
        })
        {
            origin = testOrigin;
            lifetime = seconds;
            foreach (var method in new[] { "ResumeAuthoredPublicationAsync", "ShareAuthoredPublicationAsync" })
            {
                var failure = await Assert.ThrowsAsync<McpUnauthorizedException>(() =>
                    dispatcher.InvokeAsync("federation", method, arguments, ct));
                Assert.Equal("invalid_token", failure.ErrorCode);
            }
        }

        Assert.Equal(4, ordinary.Calls.Count);
        Assert.Equal(protectedMethods.Length, signedIn.Calls.Count);
        origin = Destination;
        lifetime = 31;
        var denial = new McpConflictException("The server no longer recognizes this lease.", "lease_lost", false);
        signedIn.Failure = denial;
        Assert.Same(denial, await Assert.ThrowsAsync<McpConflictException>(() =>
            dispatcher.InvokeAsync("federation", "RevalidateBranchSessionAsync", arguments, ct)));
        Assert.Equal(4, ordinary.Calls.Count);
    }

    /// <summary>Records commands without a network request or a real token cache.</summary>
    private sealed class RecordingClient(string name) : IGenericClientPassthrough
    {
        internal List<(string Client, string Method, Dictionary<string, object?> Arguments, CancellationToken Token)> Calls { get; } = [];
        internal Exception? Failure { get; set; }

        /// <inheritdoc />
        public Task<object?> InvokeAsync(string clientName, string methodName, Dictionary<string, object?> arguments,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((clientName, methodName, arguments, cancellationToken));
            return Failure is { } failure ? Task.FromException<object?>(failure) : Task.FromResult<object?>(name);
        }
    }

    /// <summary>Supplies a deterministic credential selection for the mock and negative controls.</summary>
    private sealed class ScriptedBinding(Func<string, string, IGenericClientPassthrough> select) : IGenericClientPassthrough
    {
        /// <inheritdoc />
        public async Task<object?> InvokeAsync(string clientName, string methodName, Dictionary<string, object?> arguments,
            CancellationToken cancellationToken = default) =>
            await select(clientName, methodName).InvokeAsync(clientName, methodName, arguments, cancellationToken);
    }
}

/// <summary>Runs the signed project credential assertions independently from the production binding.</summary>
/// <remarks>2026-12-18: FR-MCP-183 ac-EveryPluginUsesSameContract and TEST-MCP-231. Exercises the exact-origin mock first.</remarks>
public sealed class ProjectFederationSessionMockTests
{
    /// <summary>Proves the test accepts the expected routing and rejects misrouting, fallback, and broadened admission.</summary>
    [Fact]
    public Task MockGate() => ProjectFederationSessionTests.VerifyMockGateAsync();
}
