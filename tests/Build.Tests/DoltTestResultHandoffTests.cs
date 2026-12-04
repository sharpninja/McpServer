using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;
using Xunit.Sdk;

namespace NukeBuild.Tests;

/// <summary>Checks the Dolt test target's private result handoff and exact compensation.</summary>
/// <remarks>
/// 2026-11-24, FR-MCP-186, TR-MCP-FEDERATION-013, TEST-MCP-234,
/// ac-StartIsolatedDoltTestInstance and ac-DoltTestInstanceStartupCleansUp.
/// Verify that a private result cleanup failure cannot publish selectors or lose the original error.
/// </remarks>
public sealed class DoltTestResultHandoffTests
{
    private const string Invocation = "eb5f76473bdd48afb8a690a703e6181f1";
    private const string Selector = """{"port":46171,"processId":30241}""";
    private static readonly string ResultPath = Path.GetFullPath("private-dolt-start-result.json");

    /// <summary>Publishes exactly once after Confirm and successful private file cleanup.</summary>
    [Fact]
    public void StartPublishesAfterConfirmationAndPrivateDeletion()
    {
        AssertStartSuccess(Observe(Script.StartSuccess));
    }

    /// <summary>Rejects observations that could falsely attest successful ordered publication.</summary>
    [Theory]
    [InlineData("premature-publication")]
    [InlineData("duplicate-selector")]
    [InlineData("different-receipt-path")]
    [InlineData("missing-confirmation")]
    public void StartSuccessRequiresExactOrderedEvidence(string fault)
    {
        var observed = Observe(Script.StartSuccess);
        var wrong = fault switch
        {
            "premature-publication" => observed with { Calls = [.. observed.Calls.Take(3), observed.Calls[4], observed.Calls[3]] },
            "duplicate-selector" => observed with { Selectors = [Selector, Selector] },
            "different-receipt-path" => observed with
            {
                Calls = [.. observed.Calls.Take(3), observed.Calls[3] with { Path = ResultPath + ".other" }, observed.Calls[4]],
            },
            "missing-confirmation" => observed with { Calls = [.. observed.Calls.Where(call => call.Operation != "Confirm")] },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        Assert.ThrowsAny<XunitException>(() => AssertStartSuccess(wrong));
    }

    /// <summary>Abandons the exact owned invocation when private deletion fails and retains the first exception.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedDeletionPublishesNothingAndAbandonsExactlyOnce(bool abandonAlsoFails)
    {
        var faults = CreateErrors();
        var observed = Observe(abandonAlsoFails ? Script.DeleteAndAbandonFail : Script.DeleteFails, faults);

        AssertDeletionFailure(observed, faults.Deletion, abandonAlsoFails ? faults.Abandonment : null);
    }

    /// <summary>Rejects missing, foreign, duplicated, or exception-masking compensation evidence.</summary>
    [Theory]
    [InlineData("unexpected-selector")]
    [InlineData("wrong-invocation")]
    [InlineData("abandon-with-result-path")]
    [InlineData("unattempted-abandon")]
    [InlineData("repeated-abandon")]
    [InlineData("repeated-delete")]
    [InlineData("replaced-primary")]
    [InlineData("stripped-primary-metadata")]
    [InlineData("discarded-abandonment-error")]
    public void FailedDeletionRequiresExactCompensationAndPrimaryError(string fault)
    {
        var faults = CreateErrors();
        var observed = Observe(Script.DeleteAndAbandonFail, faults);
        var wrong = fault switch
        {
            "unexpected-selector" => observed with { Selectors = [Selector] },
            "wrong-invocation" => ReplaceAbandon(observed, observed.Calls[^1] with { Invocation = Guid.Empty.ToString("N") }),
            "abandon-with-result-path" => ReplaceAbandon(observed, observed.Calls[^1] with { Path = ResultPath }),
            "unattempted-abandon" => observed with { Calls = [.. observed.Calls.SkipLast(1)] },
            "repeated-abandon" => observed with { Calls = [.. observed.Calls, observed.Calls[^1]] },
            "repeated-delete" => observed with { Calls = [.. observed.Calls, observed.Calls[^2]] },
            "replaced-primary" => observed with
            {
                Error = new AggregateException($"Private cleanup for {Invocation}.", faults.Abandonment.Cause, faults.Deletion.Cause),
            },
            "stripped-primary-metadata" => RemoveFaultMetadata(observed, faults.Deletion),
            "discarded-abandonment-error" => observed with { Error = faults.Deletion.Cause },
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        Assert.ThrowsAny<XunitException>(() => AssertDeletionFailure(wrong, faults.Deletion, faults.Abandonment));
    }

    /// <summary>Preserves the original read error and retains each subsequent cleanup error independently.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedReadRetainsPrimaryErrorEvenWhenCompensationAlsoFails(bool compensationFails)
    {
        var faults = CreateErrors();
        var observed = Observe(compensationFails ? Script.ReadAndBothCleanupsFail : Script.ReadFails, faults);

        AssertCalls(observed, "Start Read Abandon Delete");
        Assert.Empty(observed.Selectors);
        if (compensationFails)
            AssertErrors(observed, faults.Read, faults.Abandonment, faults.Deletion);
        else
            AssertErrors(observed, faults.Read);
    }

    /// <summary>Discards an unconfirmed staged result and cleans up the exact invocation.</summary>
    [Fact]
    public void FailedConfirmDoesNotPublishAndCleansUp()
    {
        var faults = CreateErrors();
        var observed = Observe(Script.ConfirmFails, faults);

        AssertCalls(observed, "Start Read Confirm Abandon Delete");
        Assert.Empty(observed.Selectors);
        AssertErrors(observed, faults.Confirmation);
    }

    /// <summary>Handles a failing result publisher through Abandon after the private file was cleaned up.</summary>
    [Fact]
    public void FailedPublisherDoesNotRepeatDeletion()
    {
        var faults = CreateErrors();
        var observed = Observe(Script.PublishFails, faults);

        AssertCalls(observed, "Start Read Confirm Delete Publish Abandon");
        AssertErrors(observed, faults.Publication);
    }

    /// <summary>Preserves Stop's existing result path, ordering, and exception behavior.</summary>
    [Theory]
    [InlineData("success")]
    [InlineData("read-failed")]
    [InlineData("delete-failed")]
    public void StopRetainsItsDirectHandoff(string outcome)
    {
        var faults = CreateErrors();
        var scenario = outcome switch
        {
            "success" => Script.StopSuccess,
            "read-failed" => Script.StopReadFails,
            "delete-failed" => Script.StopDeleteFails,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
        };
        var observed = Observe(scenario, faults);

        AssertCalls(observed, outcome == "read-failed" ? "Stop Read Delete" : "Stop Read Publish Delete");
        if (outcome == "read-failed")
            Assert.Empty(observed.Selectors);
        else
            Assert.Equal([Selector], observed.Selectors);
        if (outcome == "success")
            Assert.Null(observed.Error);
        else
            AssertErrors(observed, outcome == "read-failed" ? faults.Read : faults.Deletion);
    }

    private static void AssertStartSuccess(Observation actual)
    {
        AssertCalls(actual, "Start Read Confirm Delete Publish");
        Assert.Equal([Selector], actual.Selectors);
        Assert.Null(actual.Error);
    }

    private static void AssertDeletionFailure(Observation actual, Fault deletion, Fault? abandonment)
    {
        AssertCalls(actual, "Start Read Confirm Delete Abandon");
        Assert.Empty(actual.Selectors);
        if (abandonment is null)
            AssertErrors(actual, deletion);
        else
            AssertErrors(actual, deletion, abandonment);
    }

    private static void AssertCalls(Observation actual, string expectedOperations)
    {
        Assert.Equal(expectedOperations.Split(' '), actual.Calls.Select(call => call.Operation));
        foreach (var call in actual.Calls)
        {
            switch (call.Operation)
            {
                case "Start":
                case "Confirm":
                    Assert.Equal(ResultPath, call.Path);
                    Assert.Equal(Invocation, call.Invocation);
                    Assert.Equal(call.Operation == "Start" ? 180_000 : 30_000, call.Timeout);
                    break;
                case "Abandon":
                    Assert.Null(call.Path);
                    Assert.Equal(Invocation, call.Invocation);
                    Assert.Equal(30_000, call.Timeout);
                    break;
                case "Stop":
                    Assert.Equal(ResultPath, call.Path);
                    Assert.Null(call.Invocation);
                    Assert.Equal(180_000, call.Timeout);
                    break;
                case "Read":
                case "Delete":
                    Assert.Equal(ResultPath, call.Path);
                    Assert.Null(call.Invocation);
                    Assert.Null(call.Timeout);
                    break;
                case "Publish":
                    Assert.Null(call.Path);
                    Assert.Null(call.Invocation);
                    Assert.Null(call.Timeout);
                    break;
            }
        }
    }

    private static void AssertErrors(Observation actual, params Fault[] expected)
    {
        if (expected.Length == 1)
        {
            AssertFault(expected[0], actual.Error);
            return;
        }

        var combined = Assert.IsType<AggregateException>(actual.Error);
        Assert.Contains(Invocation, combined.Message, StringComparison.Ordinal);
        Assert.Equal(expected.Length, combined.InnerExceptions.Count);
        for (var index = 0; index < expected.Length; index++)
            AssertFault(expected[index], combined.InnerExceptions[index]);
    }

    private static void AssertFault(Fault expected, Exception? actual)
    {
        Assert.NotNull(actual);
        Assert.Same(expected.Cause, actual);
        Assert.Equal(expected.ResultCode, actual.HResult);
        Assert.Equal(expected.Receipt, actual.Data["receipt"]);
    }

    private static Observation RemoveFaultMetadata(Observation observation, Fault fault)
    {
        fault.Cause.Data.Remove("receipt");
        return observation;
    }

    private static Observation ReplaceAbandon(Observation actual, Call replacement) =>
        actual with { Calls = [.. actual.Calls.SkipLast(1), replacement] };

    private static Errors CreateErrors() => new(
        Failure("Could not delete the run-private result.", "file"),
        Failure("Could not abandon the exact run.", "authority"),
        Failure("The prepared result is invalid.", "parse"),
        Failure("Could not confirm the staged result.", "confirmation"),
        Failure("Could not publish the selectors.", "publication"));

    private static Fault Failure(string message, string receipt)
    {
        var exception = new IOException(message);
        exception.Data["receipt"] = receipt;
        return new Fault(exception, exception.HResult, receipt);
    }

    // The event inputs and contract checks above are unchanged from the pure mock gate.
    // Observe them here through the existing Build runtime handoff with controlled dependencies.
    private static Observation Observe(Script script, Errors? errors = null)
    {
        var faults = errors ?? CreateErrors();
        var operation = script is Script.StopSuccess or Script.StopReadFails or Script.StopDeleteFails ? "Stop" : "Start";
        var invocation = operation == "Start" ? Invocation : null;
        var calls = new List<Call>();
        var selectors = new List<string>();

        void Run(string action, string? path, string? owner, int timeout)
        {
            calls.Add(new Call(action, path, owner, timeout));
            if (action == "Confirm" && script == Script.ConfirmFails)
                throw faults.Confirmation.Cause;
            if (action == "Abandon" && script is (Script.DeleteAndAbandonFail or Script.ReadAndBothCleanupsFail))
                throw faults.Abandonment.Cause;
        }

        JsonElement Read(string path)
        {
            calls.Add(new Call("Read", path));
            if (script is Script.ReadFails or Script.ReadAndBothCleanupsFail or Script.StopReadFails)
                throw faults.Read.Cause;
            return JsonSerializer.Deserialize<JsonElement>(Selector);
        }

        void Delete(string path)
        {
            calls.Add(new Call("Delete", path));
            if (script is Script.DeleteFails or Script.DeleteAndAbandonFail or Script.ReadAndBothCleanupsFail or Script.StopDeleteFails)
                throw faults.Deletion.Cause;
        }

        void Publish(JsonElement result)
        {
            calls.Add(new Call("Publish"));
            if (script == Script.PublishFails)
                throw faults.Publication.Cause;
            selectors.Add(JsonSerializer.Serialize(result));
        }

        var failure = Record.Exception(() =>
            global::Build.RunDoltResultHandoff(operation, ResultPath, invocation, Run, Read, Delete, Publish));
        return new Observation([.. calls], [.. selectors], failure);
    }

    private enum Script
    {
        StartSuccess,
        DeleteFails,
        DeleteAndAbandonFail,
        ReadFails,
        ReadAndBothCleanupsFail,
        ConfirmFails,
        PublishFails,
        StopSuccess,
        StopReadFails,
        StopDeleteFails,
    }

    private sealed record Call(string Operation, string? Path = null, string? Invocation = null, int? Timeout = null);
    private sealed record Observation(Call[] Calls, string[] Selectors, Exception? Error);
    private sealed record Fault(Exception Cause, int ResultCode, string Receipt);
    private sealed record Errors(Fault Deletion, Fault Abandonment, Fault Read, Fault Confirmation, Fault Publication);
}
