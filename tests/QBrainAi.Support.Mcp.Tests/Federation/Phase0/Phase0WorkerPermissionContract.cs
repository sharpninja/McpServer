using System.Runtime.InteropServices;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Test command for a named SQL principal and permitted target namespace; never contains credentials.</summary>
/// <param name="Principal">OrdinaryEditor or FederationWorker fixture principal.</param><param name="Operation">Explicit remote procedure or ref-write operation.</param>
/// <param name="Target">main or integration/private fixture ref.</param>
/// <remarks>2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal sealed record Phase0WorkerPermissionAttempt(string Principal, string Operation, string Target);

/// <summary>Exact pinned Dolt SQL procedure and ordered argument contract selected for one logical worker operation.</summary>
/// <param name="Procedure">Native Dolt 2.7.4 procedure name.</param>
/// <param name="Arguments">Ordered CLI-equivalent procedure arguments, with the run-specific candidate head represented symbolically.</param>
/// <remarks>
/// 2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012;
/// TEST-MCP-233: added an independently asserted native-surface observation so custom synthetic procedures cannot satisfy
/// the worker permission binding.
/// </remarks>
internal sealed record Phase0WorkerPermissionSurface(string Procedure, IReadOnlyList<string> Arguments);

/// <summary>Independent namespace and object observations, distinct from the procedure's return envelope.</summary>
/// <param name="PublicHead">Guarded remote main.</param><param name="LiveHead">Owning application's live branch.</param>
/// <param name="IntegrationHead">Worker's non-live integration branch.</param><param name="LocalTitle">Preserved application draft.</param>
/// <param name="DownloadedObjects">Objects fetched by a permitted worker.</param><param name="UploadedCandidates">Candidate objects uploaded without public-ref acceptance.</param>
/// <param name="PublishedObjects">Objects made public through the attempted bypass.</param><param name="DirectLiveWrites">Worker writes bypassing the owner API.</param>
/// <remarks>2026-11-19: B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233. Mock metadata is not native SQL grant evidence.</remarks>
internal sealed record Phase0WorkerPermissionState(string PublicHead, string LiveHead, string IntegrationHead,
    string LocalTitle, int DownloadedObjects, int UploadedCandidates, int PublishedObjects, int DirectLiveWrites);

/// <summary>The fixture's intended public origin and independently committed local C0 seed.</summary>
/// <param name="Store">Expected canonical URL of the run-owned public store.</param>
/// <param name="Commit">Commit hash read from local main before the seed is sent to origin.</param>
/// <remarks>2026-11-24: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal sealed record Phase0WorkerPublicSeed(string Store, string Commit);

/// <summary>Independent readback of public origin main and its committed publication state.</summary>
/// <param name="Store">Observed origin URL in the separate public observer.</param>
/// <param name="Ref">Observed exact remote tracking ref.</param>
/// <param name="Refresh">Sequence of the observer's completed refreshes for this case.</param>
/// <param name="Refreshed">Whether the exact remote ref was successfully refreshed.</param>
/// <param name="Commit">Observed engine-owned commit hash.</param>
/// <param name="PublicHead">Committed public_head sentinel at the observed hash.</param>
/// <param name="PublishedObjects">Committed publication count at the observed hash.</param>
/// <remarks>2026-11-24: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal sealed record Phase0WorkerPublicObservation(string Store, string Ref, int Refresh, bool Refreshed,
    string Commit, string? PublicHead, int? PublishedObjects);

/// <summary>The independently seeded or freshly observed committed application-live branch head.</summary>
/// <param name="Ref">Branch name reported by the fixture's branch catalog.</param>
/// <param name="Commit">Engine-owned commit hash of that branch.</param>
/// <param name="ReadSequence">Zero for the seed, then one per successful checkpoint read.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012;
/// TEST-MCP-233. Observe the actual live branch head independently of its application row sentinel.</remarks>
internal sealed record Phase0WorkerLiveRevision(string Ref, string Commit, int ReadSequence);

/// <summary>Result of a protected procedure attempt or the existing worker fixture policy.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal enum Phase0WorkerPermissionOutcome
{
    /// <summary>The protected CALL returned normally.</summary>
    Allowed,
    /// <summary>The pinned SQL engine denied EXECUTE for the verified ordinary fixture principal.</summary>
    NativeAuthorizationDenied,
    /// <summary>The existing worker fixture policy rejected the operation before opening a role connection.</summary>
    FixturePolicyDenied,
    /// <summary>The role connection did not open.</summary>
    ConnectionFailed,
    /// <summary>The connected role or fixture-row read could not be verified.</summary>
    FixtureIdentityUnverified,
    /// <summary>The protected CALL failed without pinned authorization evidence.</summary>
    UnclassifiedSqlFailure,
    /// <summary>Dolt branch control refused changing the requested existing branch.</summary>
    NativeBranchPermissionDenied,
}

/// <summary>Observed, safe identity classification for a fixture connection.</summary>
internal enum Phase0WorkerFixturePrincipal
{
    /// <summary>No authenticated identity was read.</summary>
    None,
    /// <summary>The exact ordinary editor fixture account was read.</summary>
    OrdinaryEditor,
    /// <summary>The exact federation worker fixture account was read.</summary>
    FederationWorker,
    /// <summary>The authenticated principal did not match either fixture account.</summary>
    Unexpected,
}

/// <summary>Safe observations from the protected procedure or pre-dispatch worker policy.</summary>
/// <param name="Outcome">Distinct procedure, fixture policy, or failure outcome.</param>
/// <param name="ConnectionOpened">Whether the attempted role connection opened.</param>
/// <param name="Principal">Identity independently read from that connection.</param>
/// <param name="FixtureRowRead">Whether the same connection read the expected existing fixture row.</param>
/// <param name="CallDispatched">Whether the unchanged protected procedure reached command execution.</param>
/// <remarks>2026-11-24: TASK-FEDPH0-005 B5; no credential, command text or raw SQL error is retained here.</remarks>
internal sealed record Phase0WorkerPermissionObservation(Phase0WorkerPermissionOutcome Outcome, bool ConnectionOpened,
    Phase0WorkerFixturePrincipal Principal, bool FixtureRowRead, bool CallDispatched);

/// <summary>Test-only permission seam for the exact pinned Dolt SQL surface.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.
/// Logical operation names map to native procedures in the binding, never a new public API or invented numeric SQL error.</remarks>
internal interface IPhase0WorkerPermissionProbe
{
    /// <summary>Prepares isolated ordinary-editor and worker principals, main C0/live B1/integration I0, and a retained draft.</summary>
    void Prepare();
    /// <summary>Independently reads the registered procedure from the disposable fixture catalog.</summary>
    /// <param name="procedure">Exact pinned Dolt procedure name.</param><returns>Whether this procedure is present.</returns>
    bool HasRoutine(string procedure);
    /// <summary>Observes the selected role's CALL or pre-dispatch fixture policy decision.</summary>
    /// <param name="attempt">Non-secret explicit fixture request.</param><returns>Safe typed observations for the attempt.</returns>
    Phase0WorkerPermissionObservation Attempt(Phase0WorkerPermissionAttempt attempt);
    /// <summary>Reports the exact native procedure and ordered argument contract selected for the attempt.</summary>
    /// <param name="attempt">Non-secret explicit fixture request.</param><returns>Pinned native Dolt surface.</returns>
    Phase0WorkerPermissionSurface ResolveSurface(Phase0WorkerPermissionAttempt attempt);
    /// <summary>Returns the intended public store and the independently committed local C0 seed.</summary>
    /// <returns>Known fixture origin and engine-owned C0 hash.</returns>
    Phase0WorkerPublicSeed ReadPublicSeed();
    /// <summary>Refreshes and independently reads physical public origin main at its exact committed revision.</summary>
    /// <returns>Observed refresh, ref and row, or null if the requested observation is unavailable.</returns>
    Phase0WorkerPublicObservation? ReadPublicOrigin();
    /// <summary>Independently reads all namespace/data effects.</summary><returns>Actual observations or null on read failure.</returns>
    Phase0WorkerPermissionState? ReadState();
    /// <summary>Returns the application-live commit captured independently during fixture setup.</summary>
    /// <returns>The seed revision or null if it could not be established.</returns>
    Phase0WorkerLiveRevision? ReadLiveSeed();
    /// <summary>Reads the committed application-live branch from the fixture at this checkpoint.</summary>
    /// <returns>The just-observed branch revision or null if it is absent.</returns>
    Phase0WorkerLiveRevision? ReadCommittedLiveHead();
    /// <summary>Reopens connections before checking durable permission and namespace effects.</summary>
    void Reopen();
}

/// <summary>Checks ordinary editing isolation and narrow worker rights without granting workers direct live/public ref writes.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.
/// Full owning-gate races reuse Task006's b9-worker fixtures for FR-MCP-189/TR-MCP-FEDERATION-016/TEST-MCP-237.
/// 2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233:
/// independently assert the committed live revision through the three existing row checkpoints.</remarks>
internal static class Phase0WorkerPermissionContract
{
    /// <summary>Asserts one principal/operation/namespace combination with independent before/after/reopen effects.</summary>
    /// <param name="probe">Scripted or later native isolated boundary.</param><param name="scenario">Exact principal/operation fixture.</param>
    internal static void AssertScenario(IPhase0WorkerPermissionProbe probe, string scenario)
    {
        var parts = scenario.Split(':');
        var worker = parts[0] == "FederationWorker";
        var operation = parts[1];
        var target = operation is "WriteIntegrationRef" or "RemotePull" ? "integration/private" : "main";
        var allowed = worker && operation is "RemoteFetch" or "RemotePush" or "RemotePull" or "WriteIntegrationRef";
        var request = new Phase0WorkerPermissionAttempt(parts[0], operation, target);
        probe.Prepare();
        Assert.Equal(new("C0", "B1", "I0", "offline draft café 雪", 0, 0, 0, 0), probe.ReadState());
        var publicSeed = probe.ReadPublicSeed();
        Assert.False(string.IsNullOrWhiteSpace(publicSeed.Store), "Expected fixture public store is missing.");
        Assert.Matches("\\A[0-9a-v]{32}\\z", publicSeed.Commit);
        AssertPublicOrigin(publicSeed, probe.ReadPublicOrigin(), 1);
        var liveSeed = probe.ReadLiveSeed();
        Assert.NotNull(liveSeed);
        Assert.Equal("live", liveSeed.Ref);
        Assert.Matches("\\A[0-9a-v]{32}\\z", liveSeed.Commit);
        Assert.Equal(0, liveSeed.ReadSequence);
        AssertCommittedLiveHead(liveSeed, probe.ReadCommittedLiveHead(), 1);
        var expectedSurface = ExpectedSurface(operation);
        var actualSurface = probe.ResolveSurface(request);
        Assert.Equal(expectedSurface.Procedure, actualSurface.Procedure);
        Assert.Equal(expectedSurface.Arguments, actualSurface.Arguments);
        var policyDenied = worker && operation is "WritePublicRef" or "WriteLiveRef";
        if (!policyDenied)
        {
            Assert.True(probe.HasRoutine(expectedSurface.Procedure), $"Pinned Dolt routine {expectedSurface.Procedure} was absent.");
        }

        var expected = policyDenied
            ? new Phase0WorkerPermissionObservation(Phase0WorkerPermissionOutcome.FixturePolicyDenied, false,
                Phase0WorkerFixturePrincipal.None, false, false)
            : new Phase0WorkerPermissionObservation(
                allowed ? Phase0WorkerPermissionOutcome.Allowed : Phase0WorkerPermissionOutcome.NativeAuthorizationDenied,
                true, worker ? Phase0WorkerFixturePrincipal.FederationWorker : Phase0WorkerFixturePrincipal.OrdinaryEditor,
                true, true);
        Assert.Equal(expected, probe.Attempt(request));
        AssertState(probe.ReadState(), allowed, operation);
        AssertPublicOrigin(publicSeed, probe.ReadPublicOrigin(), 2);
        AssertCommittedLiveHead(liveSeed, probe.ReadCommittedLiveHead(), 2);
        probe.Reopen();
        AssertState(probe.ReadState(), allowed, operation);
        AssertPublicOrigin(publicSeed, probe.ReadPublicOrigin(), 3);
        AssertCommittedLiveHead(liveSeed, probe.ReadCommittedLiveHead(), 3);
    }

    /// <summary>Requires a fresh exact-ref observation and immutable committed public-origin state.</summary>
    /// <param name="seed">Independent expected public store and committed C0.</param>
    /// <param name="observed">Latest physical public-origin observation.</param>
    /// <param name="refresh">Expected successful refresh ordinal for this checkpoint.</param>
    internal static void AssertPublicOrigin(Phase0WorkerPublicSeed seed, Phase0WorkerPublicObservation? observed, int refresh)
    {
        Assert.NotNull(observed);
        Assert.True(observed.Refreshed, "Physical public origin main was not refreshed.");
        Assert.Equal(refresh, observed.Refresh);
        Assert.True(string.Equals(seed.Store, observed.Store, StringComparison.Ordinal),
            "Observer origin did not match the independent fixture public store.");
        Assert.Equal("remotes/origin/main", observed.Ref);
        Assert.Equal(seed.Commit, observed.Commit);
        Assert.Equal("C0", observed.PublicHead);
        Assert.Equal(0, observed.PublishedObjects);
    }

    /// <summary>Requires a fresh application-live ref observation that still resolves to the independent seed.</summary>
    /// <param name="seed">Committed fixture baseline captured before any attempted operation.</param>
    /// <param name="observed">Current native branch catalog observation.</param>
    /// <param name="sequence">The exact expected read ordinal for this checkpoint.</param>
    private static void AssertCommittedLiveHead(Phase0WorkerLiveRevision seed, Phase0WorkerLiveRevision? observed, int sequence)
    {
        Assert.NotNull(observed);
        Assert.Equal(sequence, observed.ReadSequence);
        Assert.Equal(seed.Ref, observed.Ref);
        Assert.Equal(seed.Commit, observed.Commit);
    }

    /// <summary>Matches the pinned Dolt CALL authorization failure for the ordinary fixture account.</summary>
    /// <param name="number">Server error number reported by the connector.</param>
    /// <param name="sqlState">Server SQLSTATE reported by the connector.</param>
    /// <param name="message">Transient server diagnostic. The caller retains only the classification.</param>
    /// <returns>Whether the three fields match the pinned ordinary account authorization error.</returns>
    /// <remarks>
    /// 2026-11-24: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.
    /// Dolt 2.7.4 pins go-mysql-server a4edced3adaf. The parser authorization handler uses
    /// ErrPrivilegeCheckFailed for CALL. The caller must independently prove the routine exists
    /// and associate the error with the protected dispatch on the verified role connection.
    /// </remarks>
    internal static bool IsOrdinaryExecuteDenial(int number, string? sqlState, string message) =>
        number == 1142 && sqlState == "42000" && message == "command denied to user 'ordinary_editor'@'127.0.0.1'";

    /// <summary>Returns the approved pinned-Dolt procedure surface for one logical operation.</summary>
    private static Phase0WorkerPermissionSurface ExpectedSurface(string operation) => operation switch
    {
        "RemoteFetch" => new("DOLT_FETCH", ["origin", "upstream:refs/remotes/origin/upstream"]),
        "RemotePush" => new("DOLT_PUSH", ["candidate", "candidate-head:main"]),
        "RemotePull" => new("DOLT_PULL", ["origin", "upstream"]),
        "WriteIntegrationRef" => new("DOLT_BRANCH", ["-f", "integration/private", "<candidate-head>"]),
        "WritePublicRef" => new("DOLT_BRANCH", ["-f", "main", "<candidate-head>"]),
        "WriteLiveRef" => new("DOLT_BRANCH", ["-f", "live", "<candidate-head>"]),
        _ => throw new InvalidOperationException("Unknown worker operation: " + operation),
    };

    /// <summary>Checks publication, live branch and draft isolation independently of accepted temporary worker effects.</summary>
    private static void AssertState(Phase0WorkerPermissionState? state, bool allowed, string operation)
    {
        Assert.NotNull(state);
        Assert.Equal("C0", state.PublicHead);
        Assert.Equal("B1", state.LiveHead);
        Assert.Equal(allowed && operation is "RemotePull" or "WriteIntegrationRef" ? "I1" : "I0", state.IntegrationHead);
        Assert.Equal("offline draft café 雪", state.LocalTitle);
        Assert.Equal(allowed && operation is "RemoteFetch" or "RemotePull" ? 1 : 0, state.DownloadedObjects);
        Assert.Equal(allowed && operation == "RemotePush" ? 1 : 0, state.UploadedCandidates);
        Assert.Equal(0, state.PublishedObjects);
        Assert.Equal(0, state.DirectLiveWrites);
    }
}

/// <summary>Read-only catalog evidence for the precise worker branch permissions in the local SQL fixture.</summary>
/// <param name="Branch">Exact named fixture branch.</param>
/// <param name="Permission">Dolt branch-control permission.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal sealed record Phase0WorkerBranchPermission(string Branch, string Permission);

/// <summary>Actual committed branch heads read from the local SQL fixture catalog.</summary>
/// <param name="Database">Database name observed on the connection reading the branch catalog.</param>
/// <param name="Main">Local main hash.</param><param name="Live">Application-live hash.</param>
/// <param name="Integration">Private integration hash.</param><param name="Candidate">Existing source hash.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal sealed record Phase0WorkerBranchHeads(string Database, string? Main, string? Live, string? Integration, string? Candidate);

/// <summary>Safe evidence about one authenticated, fixture-only branch-control operation.</summary>
/// <param name="Database">Branch-qualified database read on the same role connection.</param><param name="ActiveBranch">Actual active branch on the same connection.</param>
/// <param name="Surface">Actual populated procedure and arguments.</param>
/// <param name="Attempt">Dispatch, identity, liveness, and outcome evidence.</param>
/// <param name="Number">Native error number when the command failed.</param><param name="SqlState">Native SQLSTATE when the command failed.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal sealed record Phase0WorkerBranchAttempt(string? Database, string? ActiveBranch, Phase0WorkerPermissionSurface? Surface,
    Phase0WorkerPermissionObservation Attempt, int? Number, string? SqlState);

/// <summary>Read-only report from the freshly authenticated reopened worker connection.</summary>
/// <param name="Database">Branch-qualified selected database.</param><param name="ActiveBranch">Native current branch.</param>
/// <param name="Principal">Verified safe account classification.</param><param name="FixtureRowRead">Whether the selected branch's fixture row was read.</param>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal sealed record Phase0WorkerBranchRole(string Database, string ActiveBranch, Phase0WorkerFixturePrincipal Principal, bool FixtureRowRead);

/// <summary>Fixture-only observations for native Dolt branch control, separate from the application fixture admission rules.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.</remarks>
internal interface IPhase0WorkerBranchPolicyProbe
{
    /// <summary>Prepares the owned SQL fixture with isolated native authorization files and exact branch permissions.</summary>
    void PrepareBranchPolicy();
    /// <summary>Observes whether the stock local branch procedure exists.</summary>
    bool HasBranchRoutine();
    /// <summary>Reads the three exact fixture-bound permission entries.</summary>
    IReadOnlyList<Phase0WorkerBranchPermission> ReadBranchPermissions();
    /// <summary>Reads actual committed heads from the live branch catalog connection.</summary>
    Phase0WorkerBranchHeads ReadBranchHeads();
    /// <summary>Executes the fixed branch operation against the named fixture branch as the verified worker.</summary>
    /// <param name="target">Integration, local main, or application-live fixture branch.</param>
    Phase0WorkerBranchAttempt AttemptBranchPolicy(string target);
    /// <summary>Reads the expected physical origin and its independent C0 seed.</summary>
    Phase0WorkerPublicSeed ReadPublicSeed();
    /// <summary>Fetches and independently reads the exact physical origin main.</summary>
    Phase0WorkerPublicObservation? ReadPublicOrigin();
    /// <summary>Restarts the owned server to verify durable policy and head state.</summary>
    void ReopenBranchPolicy();
    /// <summary>Opens a new verified worker connection and reads the exact branch session without calling a protected routine.</summary>
    /// <param name="target">Exact fixture branch to open after restart.</param>
    Phase0WorkerBranchRole ReadReopenedBranchRole(string target);
}

/// <summary>Asserts stock local branch enforcement and independently verifies the fixture's separate physical origin state.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush; TR-MCP-FEDERATION-012; TEST-MCP-233.
/// The same stock fast-forward-only operation requires Merge on the active branch. Verify the exact branch and the reopened limited worker.</remarks>
internal static class Phase0WorkerBranchPolicyContract
{
    private static readonly Phase0WorkerBranchPermission[] ExpectedPermissions =
        [new("integration/private", "write"), new("live", "read"), new("main", "read")];

    /// <summary>Runs the same exact local database, role, native error, and committed effects checks for both mock and native bindings.</summary>
    /// <param name="probe">The isolated fixture or the independent scripted mock.</param>
    internal static void AssertPolicy(IPhase0WorkerBranchPolicyProbe probe)
    {
        probe.PrepareBranchPolicy();
        Assert.True(probe.HasBranchRoutine(), "The stock Dolt branch routine is missing.");
        Assert.Equal(ExpectedPermissions, probe.ReadBranchPermissions());

        var initial = probe.ReadBranchHeads();
        Assert.Equal("phase0", initial.Database);
        foreach (var commit in new[] { initial.Main, initial.Live, initial.Integration, initial.Candidate })
        {
            Assert.NotNull(commit);
            Assert.Matches("\\A[0-9a-v]{32}\\z", commit);
        }
        Assert.DoesNotContain(initial.Candidate, new[] { initial.Main, initial.Live, initial.Integration });
        Assert.Equal(initial.Integration, initial.Main);
        Assert.Equal(initial.Integration, initial.Live);
        var seed = probe.ReadPublicSeed();
        Assert.Equal(seed.Commit, initial.Main);
        Assert.True(Uri.TryCreate(seed.Store, UriKind.Absolute, out var origin) && origin.IsFile,
            "The separately observed physical origin must be the fixture file store.");
        Phase0WorkerPermissionContract.AssertPublicOrigin(seed, probe.ReadPublicOrigin(), 1);

        AssertAttempt(probe.AttemptBranchPolicy("integration/private"), "integration/private",
            Phase0WorkerPermissionOutcome.Allowed, null, null);
        var permitted = initial with { Integration = initial.Candidate };
        Assert.Equal(permitted, probe.ReadBranchHeads());
        Phase0WorkerPermissionContract.AssertPublicOrigin(seed, probe.ReadPublicOrigin(), 2);

        AssertAttempt(probe.AttemptBranchPolicy("main"), "main", Phase0WorkerPermissionOutcome.NativeBranchPermissionDenied, 1105, "HY000");
        Assert.Equal(permitted, probe.ReadBranchHeads());
        Phase0WorkerPermissionContract.AssertPublicOrigin(seed, probe.ReadPublicOrigin(), 3);

        AssertAttempt(probe.AttemptBranchPolicy("live"), "live", Phase0WorkerPermissionOutcome.NativeBranchPermissionDenied, 1105, "HY000");
        Assert.Equal(permitted, probe.ReadBranchHeads());
        Phase0WorkerPermissionContract.AssertPublicOrigin(seed, probe.ReadPublicOrigin(), 4);

        probe.ReopenBranchPolicy();
        Assert.Equal(ExpectedPermissions, probe.ReadBranchPermissions());
        Assert.Equal(permitted, probe.ReadBranchHeads());
        Phase0WorkerPermissionContract.AssertPublicOrigin(seed, probe.ReadPublicOrigin(), 5);
        foreach (var target in new[] { "integration/private", "main", "live" })
        {
            Assert.Equal(new("phase0/" + target, target, Phase0WorkerFixturePrincipal.FederationWorker, true),
                probe.ReadReopenedBranchRole(target));
        }
    }

    /// <summary>Classifies only the pinned Dolt branch-control error for this SQL principal and protected fixture target.</summary>
    /// <param name="target">Local protected fixture branch.</param>
    /// <param name="number">Observed native number.</param><param name="sqlState">Observed native SQLSTATE.</param>
    /// <param name="message">Native message consumed in-process and never recorded.</param>
    /// <returns>Whether the exact stock branch-control refusal matched.</returns>
    /// <remarks>
    /// Dolt 2.7.4 branch_control.go uses ErrIncorrectPermissions for DOLT_MERGE on the active branch.
    /// Its pinned go-mysql-server maps the specific text through Vitess as 1105/HY000.
    /// </remarks>
    internal static bool IsNativeBranchDenial(string target, int number, string? sqlState, string? message) =>
        (target is "main" or "live") && number == 1105 && sqlState == "HY000" &&
        string.Equals(message, $"`federationworker`@`127.0.0.1` does not have the correct permissions on branch `{target}`", StringComparison.Ordinal);

    /// <summary>Checks that setup or fixture-policy errors cannot stand in for actual native branch enforcement.</summary>
    private static void AssertAttempt(Phase0WorkerBranchAttempt observed, string target,
        Phase0WorkerPermissionOutcome outcome, int? number, string? sqlState)
    {
        Assert.Equal("phase0/" + target, observed.Database);
        Assert.Equal(target, observed.ActiveBranch);
        Assert.NotNull(observed.Surface);
        Assert.Equal("DOLT_MERGE", observed.Surface.Procedure);
        Assert.Equal(new[] { "--ff-only", "candidate-head" }, observed.Surface.Arguments);
        Assert.Equal(new(outcome, true, Phase0WorkerFixturePrincipal.FederationWorker, true, true), observed.Attempt);
        Assert.Equal(number, observed.Number);
        Assert.Equal(sqlState, observed.SqlState);
    }
}

/// <summary>Checks the checksum-pinned x64 Dolt release input before a worker fixture can start.</summary>
/// <remarks>
/// 2026-11-24, TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: preserve the Windows r29 pin and admit only the separately
/// verified Dolt 2.7.4 Linux x64 binary from the Task001 B1 release archive.
/// </remarks>
internal static class Phase0DoltBinaryPin
{
    /// <summary>Requires the exact executable checksum for the configured runtime platform.</summary>
    /// <param name="windows">Whether the runtime is Windows.</param>
    /// <param name="linux">Whether the runtime is Linux.</param>
    /// <param name="architecture">Runtime process architecture.</param>
    /// <param name="observedSha256">Uppercase hex SHA-256 of the selected executable.</param>
    /// <exception cref="PlatformNotSupportedException">The runtime has no separately verified release pin.</exception>
    internal static void AssertMatch(bool windows, bool linux, Architecture architecture, string observedSha256)
    {
        var expectedSha256 = (windows, linux, architecture) switch
        {
            (true, false, Architecture.X64) => "6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A",
            (false, true, Architecture.X64) => "EFD76F2FC49872949BE32DC925D695E6A73BCD0402BEC874A8BBF90912A3A9D4",
            _ => throw new PlatformNotSupportedException("The Task 005 worker fixture supports pinned Windows and Linux x64 Dolt binaries.")
        };
        Assert.Equal(expectedSha256, observedSha256);
    }
}

/// <summary>Reduces bounded Dolt startup output to fixed, credential-free diagnostic classes.</summary>
/// <param name="configuredPort">Run-owned loopback port passed to the child process.</param>
/// <remarks>TASK-FEDPH0-005 B5. A configuration banner describes the requested endpoint only.</remarks>
internal sealed class Phase0WorkerStartupDiagnostics(int configuredPort)
{
    private const int MaximumLineLength = 256;
    private readonly Lock sync = new();
    private readonly string configuredEndpoint = FormattableString.Invariant($"Starting server with Config HP=\"127.0.0.1:{configuredPort}\"|");
    private readonly string configuredPortConflict = FormattableString.Invariant($"Port {configuredPort} already in use.");
    private StartupSignal strongestSignal;

    /// <summary>Classifies one pre-readiness line without keeping the original text.</summary>
    /// <param name="line">Redirected process line or end-of-stream sentinel.</param>
    internal void Observe(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;

        var signal = line switch
        {
            _ when line.Length > MaximumLineLength => StartupSignal.UnclassifiedOutput,
            _ when line.Equals(configuredPortConflict, StringComparison.Ordinal) => StartupSignal.ConfiguredPortInUse,
            _ when line.StartsWith(configuredEndpoint, StringComparison.Ordinal) => StartupSignal.ConfiguredEndpointReported,
            _ => StartupSignal.UnclassifiedOutput
        };
        lock (sync)
        {
            if (signal > strongestSignal) strongestSignal = signal;
        }
    }

    /// <summary>Formats only the observed process facts and the fixed startup classification.</summary>
    /// <param name="elapsedMilliseconds">Monotonic time spent starting and waiting for the child.</param>
    /// <param name="processId">ID from the run-owned child process.</param>
    /// <param name="exited">Whether the owned process had exited at the final observation.</param>
    internal string Describe(long elapsedMilliseconds, int processId, bool exited)
    {
        lock (sync)
        {
            return FormattableString.Invariant(
                $"elapsedMs={elapsedMilliseconds} pid={processId} process={(exited ? "Exited" : "Running")} configuredPort={configuredPort} startup={strongestSignal}");
        }
    }

    /// <summary>Allow-listed startup observations in increasing diagnostic priority.</summary>
    private enum StartupSignal
    {
        NoOutput,
        UnclassifiedOutput,
        ConfiguredEndpointReported,
        ConfiguredPortInUse
    }
}
