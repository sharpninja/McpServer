namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Checks that Windows preview-boundary assertions require genuinely observed zero output.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B12; FR-MCP-184 ac-ReceiptsAndLogsContainNoCredentials and
/// ac-CommitPreviewBlocksSecret, TR-MCP-FEDERATION-011, TEST-MCP-232. All source observations are independently scripted.</remarks>
public sealed class Phase0WindowsPreviewBoundaryMockGateTests
{
    private const string Canary = "fixture-synthetic-secret";
    private const string Refusal = "{\"status\":422,\"code\":\"secret_detected\"}";

    /// <summary>Accepts a calibrated scanner with no events and a connected refusal reader with zero, zero and one responses.</summary>
    [Fact]
    public void AcceptsMeasuredOutputAndSilence()
        => Phase0WindowsPreviewBoundaryContract.AssertCaptured(HealthyRows(), HealthyCalibration(), Canary);

    /// <summary>Rejects missing, leaking or inconsistent observer evidence one field at a time.</summary>
    /// <param name="defect">Independent deliberate defect applied to otherwise correct data.</param>
    [Theory]
    [InlineData("missing-calibration")]
    [InlineData("omitted-calibration")]
    [InlineData("leaking-calibration")]
    [InlineData("reversed-calibration")]
    [InlineData("disabled-command-logger")]
    [InlineData("disabled-retry-logger")]
    [InlineData("disabled-failure-logger")]
    [InlineData("unread-logger")]
    [InlineData("unexpected-diagnostic")]
    [InlineData("leaking-diagnostic")]
    [InlineData("premature-calibration")]
    [InlineData("in-window-calibration")]
    [InlineData("observer-count-inconsistent")]
    [InlineData("disconnected-command-preview")]
    [InlineData("disconnected-retry-preview")]
    [InlineData("disconnected-failure-preview")]
    [InlineData("unread-command-preview")]
    [InlineData("unread-retry-preview")]
    [InlineData("unread-failure-preview")]
    [InlineData("unexpected-command-refusal")]
    [InlineData("unexpected-retry-refusal")]
    [InlineData("leaking-preview")]
    [InlineData("wrong-preview")]
    [InlineData("wrong-offset")]
    [InlineData("wrong-status")]
    [InlineData("wrong-operation")]
    public void RejectsUnavailableOrCorruptObservation(string defect)
    {
        var rows = HealthyRows();
        string[]? calibration = HealthyCalibration();
        var command = rows[0];
        var retry = rows[1];
        var failure = rows[2];
        switch (defect)
        {
            case "missing-calibration": calibration = null; break;
            case "omitted-calibration": calibration = []; break;
            case "leaking-calibration": calibration = [Canary, calibration[1]]; break;
            case "reversed-calibration": Array.Reverse(calibration); break;
            case "disabled-command-logger": rows[0] = command with { ScannerObserverEnabled = false }; break;
            case "disabled-retry-logger": rows[1] = retry with { ScannerObserverEnabled = false }; break;
            case "disabled-failure-logger": rows[2] = failure with { ScannerObserverEnabled = false }; break;
            case "unread-logger": rows[1] = retry with { ScannerEvents = null }; break;
            case "unexpected-diagnostic": rows[0] = command with { ScannerEvents = ["unexpected warning"] }; break;
            case "leaking-diagnostic": rows[2] = failure with { ScannerEvents = [Canary] }; break;
            case "premature-calibration": rows[0] = command with { ScannerCountBefore = 0 }; break;
            case "in-window-calibration": rows[1] = retry with { ScannerEvents = [calibration[1]] }; break;
            case "observer-count-inconsistent": rows[2] = failure with { ScannerCountAfter = 2 }; break;
            case "disconnected-command-preview": rows[0] = command with { PreviewReaderConnected = false }; break;
            case "disconnected-retry-preview": rows[1] = retry with { PreviewReaderConnected = false }; break;
            case "disconnected-failure-preview": rows[2] = failure with { PreviewReaderConnected = false }; break;
            case "unread-command-preview": rows[0] = command with { PreviewBody = null }; break;
            case "unread-retry-preview": rows[1] = retry with { PreviewBody = null }; break;
            case "unread-failure-preview": rows[2] = failure with { PreviewBody = null }; break;
            case "unexpected-command-refusal": rows[0] = command with { PreviewBody = Refusal }; break;
            case "unexpected-retry-refusal": rows[1] = retry with { PreviewBody = Refusal }; break;
            case "leaking-preview": rows[2] = failure with { PreviewBody = Canary }; break;
            case "wrong-preview": rows[2] = failure with { PreviewBody = "{}" }; break;
            case "wrong-offset": rows[2] = failure with { PreviewOffsetAfter = 1 }; break;
            case "wrong-status": rows[2] = failure with { Status = 200 }; break;
            case "wrong-operation": rows[1] = retry with { Operation = "failure" }; break;
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }

        var error = Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(Record.Exception(
            () => Phase0WindowsPreviewBoundaryContract.AssertCaptured(rows, calibration, Canary)));
        Assert.False(error.Message.Contains(Canary, StringComparison.Ordinal), "A failed assertion exposed the protected fixture.");
    }

    /// <summary>Provides exact independent mock results for the two connected observers.</summary>
    private static Phase0PreviewBoundaryObservation[] HealthyRows()
        =>
        [
            new("command", 200, true, 1, 1, [], true, 0, 0, ""),
            new("retry", 200, true, 1, 1, [], true, 0, 0, ""),
            new("failure", 422, true, 1, 1, [], true, 0, 39, Refusal)
        ];

    /// <summary>Provides the independent output of each outside-window calibration event.</summary>
    private static string[] HealthyCalibration()
        => ["fixture scanner observer before operations", "fixture scanner observer after operations"];
}
