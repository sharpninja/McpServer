namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Store and identity binding for the dedicated, disposable review repository.</summary>
/// <param name="Origin">TLS loopback origin.</param><param name="Repository">Remote repository path.</param>
/// <param name="Source">Source store identity.</param><param name="Remote">Retained remote store identity.</param>
/// <param name="Discovery">Fresh store for default discovery.</param><param name="Receiver">Distinct fresh store for explicit fetch.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Tests the dedicated authenticated retention fixture.</remarks>
internal sealed record Phase0ReviewTransportScope(
    Uri Origin, string Repository, string Source, string Remote, string Discovery, string Receiver);

/// <summary>Correlated subprocess, authorization and forwarded wire observations of one fixture transfer.</summary>
/// <param name="Command">Observed Dolt command.</param><param name="Ref">Exact full requested branch, or empty for default discovery.</param>
/// <param name="Store">Store the command opened.</param><param name="Origin">Origin independently observed by the fixture.</param>
/// <param name="Repository">Repository observed by the admission observer.</param><param name="Principal">Authenticated disposable role.</param>
/// <param name="ProcessId">Actual command subprocess.</param><param name="Exit">Actual process exit code.</param>
/// <param name="OperationId">Run-owned command and gateway observation correlation.</param>
/// <param name="GatewayFrames">Number of forwarded gateway frames for this command.</param>
/// <param name="BackendFrames">Number of corresponding backend frames.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228.</remarks>
internal sealed record Phase0ReviewTransferCommand(
    string Command, string Ref, string Store, Uri Origin, string Repository, string Principal,
    int ProcessId, int Exit, string OperationId, int GatewayFrames, int BackendFrames);

/// <summary>Private refs and protected state read independently of transport command exit and review display.</summary>
/// <param name="Store">Independently observed physical store identity.</param>
/// <param name="Refs">Physical heads or, for a fetch receiver, physical remote-tracking refs normalized to their source head names.</param>
/// <param name="Evidence">Immutable candidate evidence digest, including its raw artifact set.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228.
/// A checkout's dirty working set or control-table record cannot serve as immutable evidence.</remarks>
internal sealed record Phase0ReviewTransferRead(string Store, IReadOnlyDictionary<string, string> Refs, string? Evidence = null);

/// <summary>Supplemental transport observations, retaining raw candidate bytes separately from any reconstruction.</summary>
/// <param name="Source">Independent source read before transport.</param><param name="RemoteBefore">Independent remote read before seed.</param>
/// <param name="Seed">Four initial authenticated pushes.</param><param name="RemoteSeeded">Remote read after initial transfer.</param>
/// <param name="Repeat">Four authenticated ordinary pushes after both sides have their pins.</param>
/// <param name="RemoteRepeated">Remote read after repeat push.</param>
/// <param name="Discover">Authenticated default discovery in an independent fresh receiver.</param>
/// <param name="Discovered">Actual refs observed by default discovery.</param>
/// <param name="ReceiverBefore">Explicit receiver before any explicit fetch.</param><param name="Fetch">Four explicit authenticated fetches.</param>
/// <param name="ReceiverAfter">Explicit receiver read after the fetches.</param>
/// <param name="ProtectedBefore">Independent protected-store fingerprints before operations.</param>
/// <param name="ProtectedAfter">Independent protected-store fingerprints after operations.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228.</remarks>
internal sealed record Phase0ReviewTransportObservation(
    Phase0ReviewTransferRead Source, Phase0ReviewTransferRead RemoteBefore,
    Phase0ReviewTransferCommand[] Seed, Phase0ReviewTransferRead RemoteSeeded,
    Phase0ReviewTransferCommand[] Repeat, Phase0ReviewTransferRead RemoteRepeated,
    Phase0ReviewTransferCommand Discover, Phase0ReviewTransferRead Discovered,
    Phase0ReviewTransferRead ReceiverBefore, Phase0ReviewTransferCommand[] Fetch, Phase0ReviewTransferRead ReceiverAfter,
    IReadOnlyDictionary<string, string> ProtectedBefore, IReadOnlyDictionary<string, string> ProtectedAfter);

/// <summary>Checks authenticated review transport without substituting for the canonical retention lifecycle suite.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
/// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Checks both private directions and independent readback.</remarks>
internal static class Phase0ReviewTransportContract
{
    internal const string ReviewId = "35ce4ee2-297b-47e1-9df4-84555d8bc118";
    internal const string Repository = "atlas/review-" + ReviewId;
    internal const string Writer = "review-retainer";
    internal const string Reader = "review-observer";
    internal const string Main = "refs/heads/main";
    private static readonly string[] Roles = ["base", "local", "incoming", "candidate"];
    private static readonly string[] Protected = ["atlas/local-main", "atlas/public-main", "atlas/feature", "other/main", "foreign/review"];

    /// <summary>Returns the ordinary Dolt head for one of the fixed source or candidate roles.</summary>
    /// <param name="role">Base, local, incoming or candidate.</param><returns>Full physical ref name.</returns>
    internal static string Ref(string role) => "refs/heads/review/" + ReviewId + "/" + role;

    /// <summary>Checks the process environment for transport/setup or the offline retention phase.</summary>
    /// <param name="environment">Child environment captured before process launch.</param>
    /// <param name="offlineRetention">Whether stock GC or a required post-GC read opens a retained store.</param>
    /// <remarks>2026-11-26 TASK-FEDPH0-006/B6, FR-MCP-180/TR-MCP-FEDERATION-007/TEST-MCP-228,
    /// ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview. Stock GC and its verification reads use the installed
    /// default journal mode on the stopped stores. Transport and setup continue to use the compatible override.</remarks>
    internal static void AssertJournalEnvironment(IDictionary<string, string?> environment, bool offlineRetention)
    {
        var overrides = environment.Where(pair =>
            pair.Key.Equals("DOLT_DISABLE_CHUNK_JOURNAL", StringComparison.OrdinalIgnoreCase));
        if (offlineRetention)
            Assert.Empty(overrides);
        else
            Assert.Equal("true", Assert.Single(overrides).Value);
    }

    /// <summary>Checks fixture authorization and precise physical before/after observations.</summary>
    /// <param name="scope">Dedicated test-run scope.</param><param name="pins">Four independently pinned source/candidate hashes.</param>
    /// <param name="remoteMain">Original private repository default head.</param>
    /// <param name="seen">Independent observations from command, gateway, backend and stores.</param>
    internal static void AssertRoundTrip(Phase0ReviewTransportScope scope, IReadOnlyDictionary<string, string> pins,
        string remoteMain, Phase0ReviewTransportObservation seen)
    {
        Assert.True(scope.Origin.IsLoopback);
        Assert.Equal("https", scope.Origin.Scheme);
        Assert.Equal("/", scope.Origin.AbsolutePath);
        Assert.Empty(scope.Origin.UserInfo);
        Assert.Empty(scope.Origin.Query);
        Assert.Empty(scope.Origin.Fragment);
        Assert.Equal(Repository, scope.Repository);
        string[] stores = [scope.Source, scope.Remote, scope.Discovery, scope.Receiver];
        Assert.All(stores, store => Assert.False(string.IsNullOrWhiteSpace(store)));
        Assert.Equal(stores.Length, stores.Distinct(StringComparer.Ordinal).Count());

        Assert.Equal(Roles.Select(Ref).Order(), pins.Keys.Order());
        Assert.Equal(Roles.Length, pins.Values.Distinct(StringComparer.Ordinal).Count());
        Assert.All(pins.Values.Append(remoteMain), value => Assert.Matches("^[0-9a-v]{32}$", value));
        var privateHeads = pins.ToDictionary(StringComparer.Ordinal);
        privateHeads.Add(Main, remoteMain);

        Assert.Equal(scope.Source, seen.Source.Store);
        AssertRefs(pins, seen.Source.Refs);
        Assert.Matches("^[0-9A-F]{64}$", Assert.IsType<string>(seen.Source.Evidence));

        Assert.Equal(scope.Remote, seen.RemoteBefore.Store);
        AssertRefs(new Dictionary<string, string> { [Main] = remoteMain }, seen.RemoteBefore.Refs);
        Assert.Null(seen.RemoteBefore.Evidence);
        Assert.Equal(scope.Remote, seen.RemoteSeeded.Store);
        AssertRefs(privateHeads, seen.RemoteSeeded.Refs);
        Assert.Equal(seen.Source.Evidence, seen.RemoteSeeded.Evidence);
        Assert.Equal(scope.Remote, seen.RemoteRepeated.Store);
        AssertRefs(privateHeads, seen.RemoteRepeated.Refs);
        Assert.Equal(seen.Source.Evidence, seen.RemoteRepeated.Evidence);

        Assert.Equal(scope.Discovery, seen.Discovered.Store);
        Assert.NotEmpty(seen.Discovered.Refs);
        foreach (var (name, hash) in seen.Discovered.Refs)
        {
            Assert.True(privateHeads.TryGetValue(name, out var expectedHash));
            Assert.Equal(expectedHash, hash);
        }
        Assert.Equal(scope.Receiver, seen.ReceiverBefore.Store);
        Assert.Empty(seen.ReceiverBefore.Refs);
        Assert.Null(seen.ReceiverBefore.Evidence);
        Assert.Equal(scope.Receiver, seen.ReceiverAfter.Store);
        AssertRefs(pins, seen.ReceiverAfter.Refs);
        Assert.Equal(seen.Source.Evidence, seen.ReceiverAfter.Evidence);

        var operationIds = new HashSet<string>(StringComparer.Ordinal);
        CheckCommands(seen.Seed, "push", Writer, scope.Source);
        CheckCommands(seen.Repeat, "push", Writer, scope.Source);
        CheckCommand(seen.Discover, "fetch", "", Reader, scope.Discovery);
        CheckCommands(seen.Fetch, "fetch", Reader, scope.Receiver);
        Assert.Equal(Protected.Order(), seen.ProtectedBefore.Keys.Order());
        Assert.All(seen.ProtectedBefore.Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        AssertRefs(seen.ProtectedBefore, seen.ProtectedAfter);

        void CheckCommands(Phase0ReviewTransferCommand[] commands, string command, string principal, string store)
        {
            Assert.Equal(Roles.Length, commands.Length);
            for (var index = 0; index < Roles.Length; index++)
                CheckCommand(commands[index], command, Ref(Roles[index]), principal, store);
        }

        void CheckCommand(Phase0ReviewTransferCommand actual, string command, string reference, string principal, string store)
        {
            Assert.Equal(command, actual.Command);
            Assert.Equal(reference, actual.Ref);
            Assert.Equal(store, actual.Store);
            Assert.Equal(scope.Origin, actual.Origin);
            Assert.Equal(scope.Repository, actual.Repository);
            Assert.Equal(principal, actual.Principal);
            Assert.True(actual.ProcessId > 0);
            Assert.Equal(0, actual.Exit);
            Assert.False(string.IsNullOrWhiteSpace(actual.OperationId));
            Assert.True(operationIds.Add(actual.OperationId));
            Assert.True(actual.GatewayFrames > 0);
            Assert.Equal(actual.GatewayFrames, actual.BackendFrames);
        }
    }

    /// <summary>Compares all observed physical refs and target hashes with their independent expected map.</summary>
    /// <param name="expected">Pinned map.</param><param name="seen">Fresh map.</param>
    private static void AssertRefs(IReadOnlyDictionary<string, string> expected, IReadOnlyDictionary<string, string> seen)
    {
        Assert.Equal(expected.OrderBy(pair => pair.Key, StringComparer.Ordinal), seen.OrderBy(pair => pair.Key, StringComparer.Ordinal));
    }
}