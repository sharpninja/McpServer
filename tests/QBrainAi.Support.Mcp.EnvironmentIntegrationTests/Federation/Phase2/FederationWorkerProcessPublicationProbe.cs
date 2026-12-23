using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase5;
using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase2;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase2;

/// <summary>Runs a lost publication reply against two independently launched node worker processes.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix and TEST-MCP-229
/// ac-LostPushAckDoesNotDuplicateCommit. Both workers use the same disposable persisted stores.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8WorkerProcessPublicationTests
{
    internal const string ChildModeVariable = "QBRAIN_PHASE8_WORKER_PUBLICATION_CHILD";
    internal const string CommitBoundaryCase = "WorkerProcessCommit";

    /// <summary>Verifies that the replacement OS process recovers the exact hub receipt without creating another commit.</summary>
    [Fact]
    public Task WorkerProcessDeathAfterPublicationRecoversTheExistingIntent() =>
        Environment.GetEnvironmentVariable(ChildModeVariable) is { } mode
            ? FederationLocalExecutionBindingTests.RunPhase8WorkerPublicationChildAsync(mode)
            : FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync("HubDraft", nativeUpload: true,
                ordinaryUpload: true, restartOrdinaryPublisher: true, replaceOrdinaryPublisherProcess: true);

    /// <summary>Verifies worker replacement after the local commit and before the hub prepares publication.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix, commit boundary.</remarks>
    [Fact]
    public Task WorkerProcessDeathAfterLocalCommitPublishesTheExistingIntent() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(CommitBoundaryCase, nativeUpload: true,
            ordinaryUpload: true, restartOrdinaryPublisher: true, replaceOrdinaryPublisherProcess: true);
}

/// <summary>Exercises replacement of the node application while its ordinary publication worker stays live.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix and TEST-MCP-229.</remarks>
[Trait("Category", "Integration")]
public sealed class Phase8ApplicationProcessPublicationTests
{
    /// <summary>Identifies application replacement before the hub prepares publication.</summary>
    internal const string CommitBoundaryCase = "ApplicationProcessCommit";

    /// <summary>Identifies application replacement after acceptance and loss of the reply.</summary>
    internal const string PublicationBoundaryCase = "ApplicationProcessPublication";

    /// <summary>Verifies that the separately running worker publishes the original pending local commit.</summary>
    [Fact]
    public Task ApplicationReplacementAfterLocalCommitPreservesThePendingIntent() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(CommitBoundaryCase, nativeUpload: true, ordinaryUpload: true);

    /// <summary>Verifies that application replacement leaves the original durable publication receipt addressable.</summary>
    [Fact]
    public Task ApplicationReplacementAfterPublicationPreservesTheOriginalReceipt() =>
        FederationHubIdentityBindingTests.RunPublicationAcceptanceAsync(PublicationBoundaryCase, nativeUpload: true, ordinaryUpload: true);
}

public sealed partial class FederationLocalExecutionBindingTests
{
    /// <summary>Describes the private, disposable node configuration transferred to a child through stdin.</summary>
    private sealed record PublicationWorkerInput(
        string Workspace, string Node, string Owner, string Connection, Guid RequestId,
        string FixtureSecret, Dictionary<string, string?> Settings, bool StopBeforePublication, string? ReportHead = null);

    /// <summary>Captures the committed local branch, ancestry, row and origin acknowledgement at a process boundary.</summary>
    private sealed record PublicationWorkerSnapshot(
        FederationHistoryState Local, string Ancestors, string Title, bool Acknowledged);

    /// <summary>Replaces the publisher at the selected commit or publication boundary with its intent still pending.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix. Combines the
    /// independently observed hub boundary with the child's durable checkpoint and OS process replacement.</remarks>
    internal static async Task<string> VerifyPhase8WorkerProcessPublicationAsync(FederationProjectRoute route,
        string connection, FederationNativeCloneRemote remote, string pin, string secret, Guid requestId,
        Task hubCheckpoint, Func<string, Task> observeClosedNode, bool stopBeforePublication)
    {
        var workspace = Directory.CreateDirectory(Path.Combine(route.LocalPath, "publication-worker")).FullName;
        var input = new PublicationWorkerInput(workspace, route.NodeId, route.OwnerSubjectId, connection,
            requestId, secret, NativeWorkerSettings(route, remote, pin, secret), stopBeforePublication);
        return await ReplacePhase8WorkerAsync(input, hubCheckpoint, observeClosedNode);
    }

    /// <summary>Replaces the local application process while its separately hosted ordinary worker holds its exact intent.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Both application instances and the worker
    /// share one disposable control store and one Dolt catalog. Only the application process terminates.</remarks>
    internal static async Task<string> VerifyPhase8ApplicationProcessPublicationAsync(FederationProjectRoute route,
        string connection, FederationNativeCloneRemote remote, string pin, string secret, Guid requestId, Task hubCheckpoint,
        Func<string, Func<Task>, Task> observeReplacement)
    {
        var workspace = Directory.CreateDirectory(Path.Combine(route.LocalPath, "publication-worker")).FullName;
        var localSettings = NativeProjectSettings(route);
        var input = new PublicationWorkerInput(workspace, route.NodeId, route.OwnerSubjectId, connection,
            requestId, string.Empty, localSettings, false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        using var original = StartPhase8PublicationChild(workspace, "application-commit");
        var stdout = original.StandardOutput.ReadToEndAsync();
        var stderr = original.StandardError.ReadToEndAsync();
        try
        {
            await SendAsync(original);
            var snapshotPath = Path.Combine(workspace, "application-before.json");
            while (!File.Exists(Path.Combine(workspace, "application-ready")) && !original.HasExited)
                await Task.Delay(TimeSpan.FromMilliseconds(50), token);
            await RequireRunningAsync(original, stdout, stderr);
            var before = await ReadSnapshotAsync(snapshotPath, token);
            Assert.False(before.Acknowledged);
            Assert.Equal("node candidate", before.Title);

            await using var worker = new NativeLocalExecutionProbe(route.NodeId, "LocalProxy", editingSession: null,
                issuer: new LocalTokenIssuer(), settings: NativeWorkerSettings(route, remote, pin, secret),
                externalProject: connection, existingWorkspace: workspace);
            await worker.PrepareAsync();
            worker.WakePhase8PublicationWorker();
            await hubCheckpoint.WaitAsync(token);
            await RequireRunningAsync(original, stdout, stderr);
            await observeReplacement(before.Local.Head, ReplaceApplicationAsync);
            // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Time recovery after the controlled hold.
            // The live worker retries on its own cadence once the hub path is released.
            var after = await worker.RecoverPublicationWorkerSnapshotAsync(requestId, wake: false).WaitAsync(token);
            Assert.Equal(before with { Acknowledged = true }, after);
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Independent worker host in process {Environment.ProcessId} stayed live while the application was replaced. " +
                $"It acknowledged original request {requestId}, head {after.Local.Head}, ancestry [{after.Ancestors}], row {after.Title}.");
            return before.Local.Head;

            async Task ReplaceApplicationAsync()
            {
                var originalId = original.Id;
                original.Kill(entireProcessTree: true);
                await original.WaitForExitAsync(token);
                Assert.NotEqual(0, original.ExitCode);
                var stopped = DateTimeOffset.Now;

                using var replacement = StartPhase8PublicationChild(workspace, "application-read");
                var replacementOutput = replacement.StandardOutput.ReadToEndAsync();
                var replacementError = replacement.StandardError.ReadToEndAsync();
                try
                {
                    Assert.NotEqual(originalId, replacement.Id);
                    Assert.NotEqual(Environment.ProcessId, replacement.Id);
                    await SendAsync(replacement);
                    await replacement.WaitForExitAsync(token);
                    Assert.True(replacement.ExitCode == 0, Redact(await replacementOutput + await replacementError));
                    Assert.Equal(before, await ReadSnapshotAsync(Path.Combine(workspace, "application-after.json"), token));
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"Node application process {originalId} stopped at {stopped:O}; replacement {replacement.Id} " +
                        $"read the original pending intent and unchanged state at {DateTimeOffset.Now:O}.");
                }
                finally
                {
                    await StopIfRunningAsync(replacement);
                }
            }
        }
        finally
        {
            await StopIfRunningAsync(original);
        }

        async Task SendAsync(Process child)
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(input).AsMemory(), token);
            child.StandardInput.Close();
        }

        async Task RequireRunningAsync(Process child, Task<string> output, Task<string> error)
        {
            if (child.HasExited)
                Assert.Fail($"Application exited before its checkpoint with status {child.ExitCode}. {Redact(await output + await error)}");
        }

        string Redact(string output) => output.Replace(connection, "[redacted connection]", StringComparison.Ordinal)
            .Replace(secret, "[redacted]", StringComparison.Ordinal);
    }

    /// <summary>Replaces only the node application while the ordinary receiver's authenticated report is held.</summary>
    /// <remarks>2026-12-21: TASK-FEDPH8-003, TEST-MCP-234 ac-RealHostAcceptanceMatrix. Independently
    /// reopens the persisted receiver from the new application PID while the receiving worker remains live.</remarks>
    internal static async Task VerifyPhase8ApplicationProcessReportAsync(FederationProjectRoute route, string connection,
        FederationNativeCloneRemote remote, string pin, string secret, string publishedHead,
        Func<Func<Task>, CancellationToken, Task<bool>> observeReport)
    {
        var workspace = Directory.CreateDirectory(Path.Combine(route.LocalPath, "publication-worker")).FullName;
        var input = new PublicationWorkerInput(workspace, route.NodeId, route.OwnerSubjectId, connection, Guid.Empty,
            string.Empty, NativeProjectSettings(route), false, publishedHead);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var token = deadline.Token;

        using var original = StartPhase8PublicationChild(workspace, "application-commit");
        var output = original.StandardOutput.ReadToEndAsync();
        var error = original.StandardError.ReadToEndAsync();
        try
        {
            await SendAsync(original);
            await WaitForFileAsync("application-ready");
            await VerifyPhase6IncomingOriginAsync(route, connection, remote, pin, secret, publishedHead,
                cancellation => observeReport(ReplaceApplicationAsync, cancellation),
                () => $"Application process {original.Id}; worker host {Environment.ProcessId}");
        }
        finally
        {
            await StopIfRunningAsync(original);
        }

        async Task ReplaceApplicationAsync()
        {
            await File.WriteAllTextAsync(Path.Combine(workspace, "hub-checkpoint"), string.Empty, token);
            await WaitForFileAsync("application-snapshot-ready");
            var before = await ReadSnapshotAsync(Path.Combine(workspace, "application-before.json"), token);
            Assert.Equal(publishedHead, before.Local.Head);
            Assert.False(before.Local.Dirty);
            Assert.False(original.HasExited);
            var originalId = original.Id;
            Assert.NotEqual(Environment.ProcessId, originalId);
            await StopIfRunningAsync(original);
            var stopped = DateTimeOffset.Now;

            using var replacement = StartPhase8PublicationChild(workspace, "application-read");
            var replacementOutput = replacement.StandardOutput.ReadToEndAsync();
            var replacementError = replacement.StandardError.ReadToEndAsync();
            try
            {
                Assert.NotEqual(originalId, replacement.Id);
                Assert.NotEqual(Environment.ProcessId, replacement.Id);
                await SendAsync(replacement);
                await replacement.WaitForExitAsync(token);
                Assert.True(replacement.ExitCode == 0, Redact(await replacementOutput + await replacementError));
                Assert.Equal(before, await ReadSnapshotAsync(Path.Combine(workspace, "application-after.json"), token));
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"Receiver application process {originalId} stopped at {stopped:O}; replacement {replacement.Id} " +
                    $"reopened head {publishedHead} at {DateTimeOffset.Now:O} while worker process {Environment.ProcessId} stayed live.");
            }
            finally
            {
                await StopIfRunningAsync(replacement);
            }
        }

        async Task WaitForFileAsync(string name)
        {
            while (!File.Exists(Path.Combine(workspace, name)) && !original.HasExited)
                await Task.Delay(TimeSpan.FromMilliseconds(50), token);
            if (original.HasExited)
                Assert.Fail($"Application exited before {name}: {Redact(await output + await error)}");
        }

        async Task SendAsync(Process child)
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(input).AsMemory(), token);
            child.StandardInput.Close();
        }

        string Redact(string text) => text.Replace(connection, "[redacted connection]", StringComparison.Ordinal)
            .Replace(secret, "[redacted]", StringComparison.Ordinal);
    }

    /// <summary>Runs the normal receiving worker in two OS processes and verifies unchanged local branch data at report.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix and TEST-MCP-229 ac-OldWorkerEpochCannotReportSuccess.
    /// The hub independently observes the old and replacement worker fences.
    /// 2026-12-22: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Permit the independently pinned control listener.</remarks>
    internal static async Task VerifyPhase8WorkerProcessReportAsync(FederationProjectRoute route, string connection,
        FederationNativeCloneRemote remote, string pin, string secret, string publishedHead,
        Task<FederationSyncCommand> firstReport, Func<string, Task> observeClosedNode,
        Func<CancellationToken, Task> verifyReplacementReport, Uri? controlOrigin = null)
    {
        var workspace = Directory.CreateDirectory(Path.Combine(route.LocalPath, "publication-worker")).FullName;
        var settings = NativeWorkerSettings(route, remote, pin, secret);
        settings[$"Mcp:Federation:InitialClone:{route.ProjectId:D}:Endpoint"] = remote.Endpoint.AbsoluteUri;
        if (controlOrigin is not null)
            settings["Mcp:Federation:HubGatewayOrigin"] = controlOrigin.GetLeftPart(UriPartial.Authority);
        var input = new PublicationWorkerInput(workspace, route.NodeId, route.OwnerSubjectId, connection,
            Guid.Empty, secret, settings, false, publishedHead);
        await ReplacePhase8WorkerAsync(input, firstReport, observeClosedNode, verifyReplacementReport);
    }

    /// <summary>Terminates the first owned process at its recorded checkpoint and runs a second on the same fixture.</summary>
    private static async Task<string> ReplacePhase8WorkerAsync(PublicationWorkerInput input,
        Task hubCheckpoint, Func<string, Task> observeClosedNode, Func<CancellationToken, Task>? verifyReplacementReport = null)
    {
        var workspace = input.Workspace;
        var token = TestContext.Current.CancellationToken;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var originalSnapshot = Path.Combine(workspace, "before-exit.json");
        var secondSnapshot = Path.Combine(workspace, "after-recovery.json");
        PublicationWorkerSnapshot before;
        int originalPid;

        using (var original = StartPhase8PublicationChild(workspace, "commit"))
        {
            var stdout = original.StandardOutput.ReadToEndAsync();
            var stderr = original.StandardError.ReadToEndAsync();
            try
            {
                originalPid = original.Id;
                await SendInputAsync(original);
                var exit = original.WaitForExitAsync(deadline.Token);
                var observed = await Task.WhenAny(hubCheckpoint.WaitAsync(deadline.Token), exit);
                await observed;
                await RequireRunningAsync(original, stdout, stderr, "hub checkpoint");
                await File.WriteAllTextAsync(Path.Combine(workspace, "hub-checkpoint"), string.Empty, deadline.Token);
                while (!File.Exists(Path.Combine(workspace, "pending-confirmed")) && !original.HasExited)
                    await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
                await RequireRunningAsync(original, stdout, stderr, "pending-intent checkpoint");
                before = await ReadSnapshotAsync(originalSnapshot, deadline.Token);
                Assert.False(before.Acknowledged);
                Assert.Equal(input.ReportHead is null ? "node candidate" : "Explicitly published", before.Title);
                original.Kill(entireProcessTree: true);
                await original.WaitForExitAsync(deadline.Token);
                Assert.NotEqual(0, original.ExitCode);
            }
            finally
            {
                await StopIfRunningAsync(original);
            }
        }

        var terminated = DateTimeOffset.Now;
        await observeClosedNode(before.Local.Head);
        using (var replacement = StartPhase8PublicationChild(workspace, "recover"))
        {
            var stdout = replacement.StandardOutput.ReadToEndAsync();
            var stderr = replacement.StandardError.ReadToEndAsync();
            try
            {
                Assert.NotEqual(originalPid, replacement.Id);
                await SendInputAsync(replacement);
                var exit = replacement.WaitForExitAsync(deadline.Token);
                if (verifyReplacementReport is not null)
                {
                    var report = verifyReplacementReport(deadline.Token);
                    var observed = await Task.WhenAny(report, exit);
                    await observed;
                    await RequireRunningAsync(replacement, stdout, stderr, "replacement report");
                    await File.WriteAllTextAsync(Path.Combine(workspace, "report-verified"), string.Empty, deadline.Token);
                }
                await exit;
                Assert.True(replacement.ExitCode == 0, SafeOutput(await stdout + await stderr));
                var after = await ReadSnapshotAsync(secondSnapshot, deadline.Token);
                Assert.True(after.Acknowledged);
                Assert.Equal(before with { Acknowledged = true }, after);
                var operation = input.ReportHead is null ? $"recovered request {input.RequestId}" : "reported the retained commit";
                TestContext.Current.TestOutputHelper?.WriteLine(
                    $"Worker process {originalPid} exited at {terminated:s}. Replacement process {replacement.Id} " +
                    $"{operation} by {DateTimeOffset.Now:s}. " +
                    $"Head {after.Local.Head}, committed root {after.Local.CommittedRoot}, working set {after.Local.WorkingSet}, " +
                    $"staged root {after.Local.StagedRoot}, ancestry [{after.Ancestors}], row {after.Title}.");
            }
            finally
            {
                await StopIfRunningAsync(replacement);
            }
        }

        return before.Local.Head;

        async Task SendInputAsync(Process child)
        {
            await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(input).AsMemory(), deadline.Token);
            child.StandardInput.Close();
        }

        async Task RequireRunningAsync(Process child, Task<string> stdout, Task<string> stderr, string boundary)
        {
            if (child.HasExited)
                Assert.Fail($"Worker exited before {boundary} with status {child.ExitCode}. {SafeOutput(await stdout + await stderr)}");
        }

        string SafeOutput(string output) => output.Replace(input.FixtureSecret, "[redacted]", StringComparison.Ordinal)
            .Replace(input.Connection, "[redacted connection]", StringComparison.Ordinal);
    }

    /// <summary>Starts the existing fixture entry point as a separately owned node process.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Pass fixture settings over stdin.</remarks>
    private static Process StartPhase8PublicationChild(string workspace, string mode)
    {
        var fixture = typeof(Phase8WorkerProcessPublicationTests);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = workspace,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(fixture.Assembly.Location);
        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(fixture.FullName + "." +
            nameof(Phase8WorkerProcessPublicationTests.WorkerProcessDeathAfterPublicationRecoversTheExistingIntent));
        start.Environment[Phase8WorkerProcessPublicationTests.ChildModeVariable] = mode;
        start.Environment["QBRAIN_PHASE8_WORKER_OWNED_WORKSPACE"] = workspace;
        return Assert.IsType<Process>(Process.Start(start));
    }

    /// <summary>Stops a process owned by this fixture if a failed observation leaves it running.</summary>
    private static async Task StopIfRunningAsync(Process child)
    {
        if (!child.HasExited)
        {
            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync(CancellationToken.None);
        }
    }

    /// <summary>Reads a completed snapshot of the retained node data.</summary>
    private static async Task<PublicationWorkerSnapshot> ReadSnapshotAsync(string path, CancellationToken token) =>
        Assert.IsType<PublicationWorkerSnapshot>(
            JsonSerializer.Deserialize<PublicationWorkerSnapshot>(await File.ReadAllTextAsync(path, token)));

    /// <summary>Starts the ordinary node graph and either creates the pending intent or recovers that exact intent.</summary>
    /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The replacement reads the original
    /// intent from durable history and waits for ordinary worker acknowledgement.</remarks>
    internal static async Task RunPhase8WorkerPublicationChildAsync(string mode)
    {
        Assert.True(mode is "commit" or "recover" or "application-commit" or "application-read");
        var token = TestContext.Current.CancellationToken;
        var line = Assert.IsType<string>(await Console.In.ReadLineAsync(token));
        var input = Assert.IsType<PublicationWorkerInput>(JsonSerializer.Deserialize<PublicationWorkerInput>(line));
        var ownedWorkspace = Environment.GetEnvironmentVariable("QBRAIN_PHASE8_WORKER_OWNED_WORKSPACE");
        Assert.Equal(ownedWorkspace, input.Workspace);
        Assert.True(Path.IsPathFullyQualified(input.Workspace));
        Assert.True(Directory.Exists(input.Workspace));
        Assert.Equal("publication-worker", Path.GetFileName(input.Workspace));
        var project = Guid.Parse(Assert.IsType<string>(input.Settings["Mcp:Federation:Projects:0:ProjectId"]));
        var issuer = new LocalTokenIssuer($"fed.project.{project:D}.read fed.project.{project:D}.publish");
        await using var node = new NativeLocalExecutionProbe(input.Node, "LocalProxy",
            editingSession: input.ReportHead is null && mode != "application-read" ? input.Owner : null,
            issuer: issuer, settings: input.Settings, externalProject: input.Connection, existingWorkspace: input.Workspace);
        await node.PrepareAsync();
        if (mode is "application-commit" or "application-read")
        {
            await RunApplicationChildAsync();
        }
        else if (input.ReportHead is { } reportHead)
        {
            await node.RunReceivingWorkerCheckpointAsync(input.Workspace, reportHead, mode == "recover");
        }
        else if (mode == "commit")
        {
            await node.SeedPhase8ProtectedStoresAsync();
            await node.VerifyPhase8ProtectedStoresAsync(input.FixtureSecret, "before-command");
            var head = await node.CommitPhase5CandidateAsync(input.RequestId, Task.CompletedTask,
                WaitForHubCheckpointAsync(), observeBeforePublication: null);
            var before = await node.ReadPublicationWorkerSnapshotAsync(input.RequestId);
            Assert.Equal(head, before.Local.Head);
            Assert.False(before.Acknowledged);
            var boundary = input.StopBeforePublication ? "local-commit-pending" : "acceptance-reply-lost";
            await node.VerifyPhase8ProtectedStoresAsync(input.FixtureSecret, boundary);
            await File.WriteAllTextAsync(Path.Combine(input.Workspace, "before-exit.json"), JsonSerializer.Serialize(before), token);
            await File.WriteAllTextAsync(Path.Combine(input.Workspace, "pending-confirmed"), string.Empty, token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }
        else
        {
            var after = await node.RecoverPublicationWorkerSnapshotAsync(input.RequestId);
            await node.VerifyPhase8ProtectedStoresAsync(input.FixtureSecret, "after-retry");
            await File.WriteAllTextAsync(Path.Combine(input.Workspace, "after-recovery.json"), JsonSerializer.Serialize(after), token);
        }

        // 2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. These app instances do not have a hub transport.
        async Task RunApplicationChildAsync()
        {
            var before = mode == "application-commit";
            node.AssertPublicationTransportDisabled();
            PublicationWorkerSnapshot snapshot;
            if (input.ReportHead is { } expectedHead)
            {
                if (before)
                {
                    await File.WriteAllTextAsync(Path.Combine(input.Workspace, "application-ready"), string.Empty, token);
                    await WaitForHubCheckpointAsync();
                }

                snapshot = await node.ReadReceiverApplicationSnapshotAsync(expectedHead);
            }
            else
            {
                if (before)
                    await node.CommitPhase5CandidateLocallyAsync(input.RequestId);
                snapshot = await node.ReadPublicationWorkerSnapshotAsync(input.RequestId);
            }
            var file = before ? "application-before.json" : "application-after.json";
            await File.WriteAllTextAsync(Path.Combine(input.Workspace, file), JsonSerializer.Serialize(snapshot), token);
            if (before)
            {
                var ready = input.ReportHead is null ? "application-ready" : "application-snapshot-ready";
                await File.WriteAllTextAsync(Path.Combine(input.Workspace, ready), string.Empty, token);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        }

        async Task WaitForHubCheckpointAsync()
        {
            var marker = Path.Combine(input.Workspace, "hub-checkpoint");
            while (!File.Exists(marker))
                await Task.Delay(TimeSpan.FromMilliseconds(50), token);
        }
    }

    private sealed partial class NativeLocalExecutionProbe
    {
        /// <summary>Verifies that the local application cannot publish through the worker's hub transport.</summary>
        /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Only the separately hosted worker can publish.</remarks>
        internal void AssertPublicationTransportDisabled() =>
            Assert.False(Host.Services.GetService<FederationNodeControlClient>()?.HasPublicationTransport(Route.ProjectId) ?? false);

        /// <summary>Reads the local branch, data, ancestry and acknowledgement without creating an edit or a commit.</summary>
        internal async Task<PublicationWorkerSnapshot> ReadPublicationWorkerSnapshotAsync(Guid requestId)
        {
            var intent = await CommitHistory.ReadPublicationIntentAsync(Route, requestId, CommitToken);
            var acknowledged = await Host.Services.GetRequiredService<FederationCommitIntentStore>()
                .IsAcknowledgedAsync(intent, CommitToken);
            return await ReadWorkerBranchSnapshotAsync(intent.Head, acknowledged);
        }

        /// <summary>Waits for the parent to verify the actual authenticated report state, then reads the persisted receiver.</summary>
        /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Only the parent can confirm acceptance on the hub.</remarks>
        internal async Task RunReceivingWorkerCheckpointAsync(string workspace, string expectedHead, bool replacement)
        {
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();
            var marker = Path.Combine(workspace, replacement ? "report-verified" : "hub-checkpoint");
            while (!File.Exists(marker))
                await Task.Delay(TimeSpan.FromMilliseconds(50), CommitToken);

            var snapshot = await ReadWorkerBranchSnapshotAsync(expectedHead, replacement);
            var snapshotName = replacement ? "after-recovery.json" : "before-exit.json";
            await File.WriteAllTextAsync(Path.Combine(workspace, snapshotName), JsonSerializer.Serialize(snapshot), CommitToken);
            if (!replacement)
            {
                await File.WriteAllTextAsync(Path.Combine(workspace, "pending-confirmed"), string.Empty, CommitToken);
                await Task.Delay(Timeout.InfiniteTimeSpan, CommitToken);
            }
        }

        /// <summary>Reads the receiver through its current application while report delivery is held.</summary>
        /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. The hub independently verifies acknowledgment.</remarks>
        internal Task<PublicationWorkerSnapshot> ReadReceiverApplicationSnapshotAsync(string expectedHead) =>
            ReadWorkerBranchSnapshotAsync(expectedHead, acknowledged: false);

        /// <summary>Reads the ordinary local branch state, reachable hashes and fixture row through the reopened host.</summary>
        private async Task<PublicationWorkerSnapshot> ReadWorkerBranchSnapshotAsync(string expectedHead, bool acknowledged)
        {
            var local = (await CommitHistory.StatusAsync(Route, CommitToken)).Local;
            Assert.Equal(expectedHead, local.Head);
            await using var database = Route.CreateUntrackedContext();
            await database.Database.OpenConnectionAsync(CommitToken);
            await using var command = database.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT Title FROM TodoItems WHERE Id='T1'";
            var title = Assert.IsType<string>(await command.ExecuteScalarAsync(CommitToken));
            command.CommandText = "SELECT commit_hash FROM dolt_log ORDER BY commit_hash";
            await using var reader = await command.ExecuteReaderAsync(CommitToken);
            var ancestors = new List<string>();
            while (await reader.ReadAsync(CommitToken))
                ancestors.Add(reader.GetString(0));
            Assert.Contains(local.Head, ancestors);
            return new(local, string.Join(",", ancestors), title, acknowledged);
        }

        /// <summary>Starts the ordinary poll schedule for a newly hosted worker.</summary>
        /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. Notification only, with no publication mutation.</remarks>
        internal void WakePhase8PublicationWorker() =>
            Host.Services.GetRequiredService<FederationNodePollCadence>().Wake();

        /// <summary>Reads the existing commit after worker acknowledgment, optionally waking the initial poll.</summary>
        /// <remarks>2026-12-21: TEST-MCP-234 ac-RealHostAcceptanceMatrix. A live worker observes recovery on its own cadence.</remarks>
        internal async Task<PublicationWorkerSnapshot> RecoverPublicationWorkerSnapshotAsync(Guid requestId, bool wake = true)
        {
            var intent = await CommitHistory.ReadPublicationIntentAsync(Route, requestId, CommitToken);
            if (wake)
                WakePhase8PublicationWorker();
            await ObservePhase8PublicationAsync(intent);
            return await ReadPublicationWorkerSnapshotAsync(requestId);
        }
    }
}
