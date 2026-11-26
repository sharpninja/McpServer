using System;
using System.IO;
using System.Text;
using Xunit;
using static NukeBuild.Tests.DoltPrivateResultDeleteContract;

namespace NukeBuild.Tests;

/// <summary>Exercises the private delete-denial evidence checks with independent scripted observations.</summary>
/// <remarks>2026-11-26, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234, ac-DoltTestInstanceStartupCleansUp.</remarks>
public sealed class DoltPrivateResultDeleteContractTests
{
    /// <summary>Accepts one exact Ready-to-failure handoff with the original sharing error and a surviving sibling.</summary>
    [Fact]
    public void AcceptsExactAfterConfirmDeleteDenial()
    {
        var (scope, actual) = Scripted();
        AssertDeleteDenial(scope, actual);
    }

    /// <summary>Accepts complete measured and drained membership when the exact job has a third member.</summary>
    [Fact]
    public void AcceptsExactThirdOwnedJobMember()
    {
        var (scope, actual) = Scripted();
        AssertDeleteDenial(scope, WithThirdMember(actual));
    }

    /// <summary>Rejects invalid phase order, scope, result bytes, compensation and release observations.</summary>
    [Theory]
    [InlineData("missing-prepared")]
    [InlineData("prepared-already-published")]
    [InlineData("missed-ready")]
    [InlineData("wrong-confirm-invocation")]
    [InlineData("confirm-after-delete")]
    [InlineData("wrong-caller-birth")]
    [InlineData("wrong-owner")]
    [InlineData("wrong-run-root")]
    [InlineData("wrong-ready-listener")]
    [InlineData("wrong-private-path")]
    [InlineData("holder-shares-delete")]
    [InlineData("holder-gone-at-failure")]
    [InlineData("wrong-delete-error")]
    [InlineData("lost-original-error")]
    [InlineData("wrong-private-selector")]
    [InlineData("held-bytes-changed")]
    [InlineData("disk-bytes-changed")]
    [InlineData("temp-still-present-after-release")]
    [InlineData("published-result")]
    [InlineData("missing-abandon")]
    [InlineData("duplicate-abandon")]
    [InlineData("wrong-abandon-invocation")]
    [InlineData("wrong-abandon-root")]
    [InlineData("wrong-abandon-path")]
    [InlineData("missing-terminal")]
    [InlineData("wrong-terminal-reason")]
    [InlineData("terminal-pid-changed")]
    [InlineData("no-owned-members")]
    [InlineData("kernel-inventory-missing")]
    [InlineData("kernel-accounting-count-mismatch")]
    [InlineData("kernel-process-omitted-from-handles")]
    [InlineData("third-kernel-member-left-alive")]
    [InlineData("kernel-pid-list-duplicates")]
    [InlineData("unexited-member")]
    [InlineData("recycled-member")]
    [InlineData("live-job")]
    [InlineData("live-listener")]
    [InlineData("lost-data")]
    [InlineData("lost-logs")]
    [InlineData("empty-server-log")]
    [InlineData("foreign-server-log")]
    [InlineData("linked-server-log")]
    [InlineData("worker-stderr-is-not-server-log")]
    [InlineData("same-run-sibling")]
    [InlineData("other-sibling-process")]
    [InlineData("lost-sibling-sql")]
    public void RejectsIncorrectAfterConfirmEvidence(string fault)
    {
        var (scope, actual) = Scripted();
        var invalid = fault switch
        {
            "missing-prepared" => actual with { Prepared = null },
            "prepared-already-published" => actual with { Prepared = actual.Prepared! with { Published = true } },
            "missed-ready" => actual with { Ready = actual.Prepared },
            "wrong-confirm-invocation" => actual with { Requests = [actual.Requests[0], actual.Requests[1] with { InvocationId = "foreign" }, actual.Requests[2]] },
            "confirm-after-delete" => actual with { Steps = ["Start", "Read", "Delete", "Confirm", "Abandon"] },
            "wrong-caller-birth" => actual with { Prepared = actual.Prepared! with { CallerBirth = 101 } },
            "wrong-owner" => actual with { Prepared = actual.Prepared! with { Owner = "foreign" } },
            "wrong-run-root" => actual with { Prepared = actual.Prepared! with { RunRoot = scope.FixtureRoot } },
            "wrong-ready-listener" => actual with { ReadyListenerOwner = 5000 },
            "wrong-private-path" => actual with { File = actual.File with { Path = Path.Combine(scope.FixtureRoot, "foreign.tmp") } },
            "holder-shares-delete" => actual with { File = actual.File with { HolderShare = FileShare.ReadWrite | FileShare.Delete } },
            "holder-gone-at-failure" => actual with { File = actual.File with { HolderOpenAtFailure = false } },
            "wrong-delete-error" => actual with { File = actual.File with { DeleteError = new IOException("Different native error", unchecked((int)0x80070005)) } },
            "lost-original-error" => actual with { File = actual.File with { HandoffError = new IOException("Replacement", SharingViolation) } },
            "wrong-private-selector" => actual with { File = FileBytes(actual.File, Encoded("{\"port\":20555,\"processId\":221}")) },
            "held-bytes-changed" => actual with { File = actual.File with { HeldBytesAtFailure = Encoded("{}") } },
            "disk-bytes-changed" => actual with { File = actual.File with { PathBytesAfterAbandon = Encoded("{}") } },
            "temp-still-present-after-release" => actual with { File = actual.File with { RemovedAfterRelease = false } },
            "published-result" => actual with { PublishedResults = ["{\"port\":20555,\"processId\":220}"] },
            "missing-abandon" => actual with { Requests = [actual.Requests[0], actual.Requests[1]] },
            "duplicate-abandon" => actual with { Requests = [..actual.Requests, actual.Requests[2]] },
            "wrong-abandon-invocation" => WithAbandon(actual, actual.Requests[2] with { InvocationId = "foreign" }),
            "wrong-abandon-root" => WithAbandon(actual, actual.Requests[2] with { FixtureRoot = Path.GetFullPath("other-fixture") }),
            "wrong-abandon-path" => WithAbandon(actual, actual.Requests[2] with { ResultPath = scope.ResultPath }),
            "missing-terminal" => actual with { Terminal = null },
            "wrong-terminal-reason" => actual with { Terminal = actual.Terminal! with { Failure = "interrupted-start" } },
            "terminal-pid-changed" => actual with { Terminal = actual.Terminal! with { ProcessId = 221 } },
            "no-owned-members" => actual with { JobMembersBefore = [], ExitedMembers = [] },
            "kernel-inventory-missing" => actual with { KernelJob = null },
            "kernel-accounting-count-mismatch" => actual with { KernelJob = new KernelJobInventory([220, 221], 3) },
            "kernel-process-omitted-from-handles" => actual with { KernelJob = new KernelJobInventory([220, 221, 222], 3) },
            "third-kernel-member-left-alive" => WithThirdMember(actual) with { ExitedMembers = actual.ExitedMembers },
            "kernel-pid-list-duplicates" => actual with { KernelJob = new KernelJobInventory([220, 220], 2) },
            "unexited-member" => actual with { ExitedMembers = [actual.JobMembersBefore[0]] },
            "recycled-member" => actual with { ExitedMembers = [actual.JobMembersBefore[0], new Member(221, 750)] },
            "live-job" => actual with { JobGone = false },
            "live-listener" => actual with { SelectedListenersAfter = [220] },
            "lost-data" => actual with { RetainedData = false },
            "lost-logs" => actual with { RetainedServerLog = null },
            "empty-server-log" => actual with { RetainedServerLog = actual.RetainedServerLog! with { Length = 0 } },
            "foreign-server-log" => actual with { RetainedServerLog = new ServerLogObservation(Path.Combine(scope.FixtureRoot, "foreign", "server.log"), 21, false) },
            "linked-server-log" => actual with { RetainedServerLog = actual.RetainedServerLog! with { IsReparsePoint = true } },
            "worker-stderr-is-not-server-log" => actual with { RetainedServerLog = new ServerLogObservation(Path.Combine(actual.Prepared!.RunRoot, "worker.stderr.log"), 15, false) },
            "same-run-sibling" => actual with { SiblingBefore = actual.SiblingBefore with { RunId = actual.Prepared!.RunId }, SiblingAfter = actual.SiblingAfter with { RunId = actual.Prepared!.RunId } },
            "other-sibling-process" => actual with { SiblingAfter = actual.SiblingAfter with { Process = new Member(901, 991) } },
            "lost-sibling-sql" => actual with { SiblingAfter = actual.SiblingAfter with { SqlResult = 0 } },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertDeleteDenial(scope, invalid));
    }

    /// <summary>Supplies the authored phase witnesses and native sharing-failure values without using a real fixture.</summary>
    private static (Scope Scope, Observation Actual) Scripted()
    {
        var fixtureRoot = Path.GetFullPath("scripted-dolt-fixture");
        var scope = new Scope(fixtureRoot, "3bd79020e70f4dd68ba28284656b2df3",
            Path.Combine(fixtureRoot, "private-result.tmp"), 101, 600, "scripted-owner");
        const string run = "de61ba3d4d2346aa8c30ea3c7b73f1c8";
        var root = Path.Combine(fixtureRoot, "TestResults", "dolt-test-instances", run);
        var prepared = new Journal(run, root, scope.InvocationId, 101, 600, "scripted-owner", "Prepared", false, null, 20555, 220, 750);
        var ready = prepared with { State = "Ready", Published = true };
        var terminal = ready with { State = "Failed", Failure = "invalid-result" };
        var error = new IOException("Mocked Windows deletion error", SharingViolation);
        var original = Encoded("{\"port\":20555,\"processId\":220}");
        var file = new Deletion(scope.ResultPath, FileAccess.Read, FileShare.ReadWrite, true, original, original,
            original, error, error, true);
        Member[] members = [new Member(220, 750), new Member(221, 751)];
        var sibling = new Sibling("06ca4efd8d9445ed83b9fc271cabe0a9", new Member(900, 991), 21555, 1);
        return (scope, new Observation(["Start", "Read", "Confirm", "Delete", "Abandon"],
            [new Request("Start", fixtureRoot, scope.InvocationId, scope.ResultPath, 101),
             new Request("Confirm", fixtureRoot, scope.InvocationId, scope.ResultPath, 101),
             new Request("Abandon", fixtureRoot, scope.InvocationId, null, 101)],
            prepared, ready, terminal, file, [], members, [..members], true, 220, [], true,
            new ServerLogObservation(Path.Combine(root, "server.log"), 14, false), sibling, sibling,
            new KernelJobInventory([220, 221], 2)));
    }

    /// <summary>Adds a real third identity to the authored exact job membership and its teardown.</summary>
    private static Observation WithThirdMember(Observation actual)
    {
        var member = new Member(222, 752);
        return actual with
        {
            JobMembersBefore = [..actual.JobMembersBefore, member],
            ExitedMembers = [..actual.ExitedMembers, member],
            KernelJob = new KernelJobInventory([220, 221, 222], 3)
        };
    }

    /// <summary>Replaces the recorded compensation without modifying the earlier operations.</summary>
    private static Observation WithAbandon(Observation actual, Request replacement) =>
        actual with { Requests = [actual.Requests[0], actual.Requests[1], replacement] };

    /// <summary>Replaces all file bytes together when testing independent selector validation.</summary>
    private static Deletion FileBytes(Deletion file, string bytes) =>
        file with { PreparedBytes = bytes, HeldBytesAtFailure = bytes, PathBytesAfterAbandon = bytes };

    /// <summary>Preserves exact UTF-8 bytes in a scripted result observation.</summary>
    private static string Encoded(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
}