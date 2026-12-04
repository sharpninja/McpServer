namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Validates exact Windows disposable Git and refusal-preview capture assertions using scripted observations.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-007 B12, FR-MCP-184 ac-ReceiptsAndLogsContainNoCredentials and
/// ac-CommitPreviewBlocksSecret, TR-MCP-FEDERATION-011, TEST-MCP-232. These deterministic controls use no Git or credentials.</remarks>
public sealed class Phase0WindowsGitPreviewMockGateTests
{
    private const string Canary = "synthetic-invocation-value";
    private const string Reference = "opaque-disposable-reference";
    private const string Baseline = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Published = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Blob = "cccccccccccccccccccccccccccccccccccccccc";
    private static readonly string BaselineIndex = new('A', 64);
    private static readonly string PublishedIndex = new('B', 64);
    private const string Text = "approved preview fixture\n";

    /// <summary>Accepts full actual-shape captures with one command commit, an identical retry and protected refusal.</summary>
    [Fact]
    public void VerifiesExactSafeCaptures()
        => Phase0WindowsGitPreviewContract.AssertCaptured(CreateCaptures(), Reference, Canary);

    /// <summary>Rejects one deliberate loss, leak, or integrity defect per case independently.</summary>
    /// <param name="defect">The exact observation to corrupt.</param>
    [Theory]
    [InlineData("reference")]
    [InlineData("missing-preview")]
    [InlineData("extra-preview-command")]
    [InlineData("extra-preview-retry")]
    [InlineData("wrong-preview")]
    [InlineData("wrong-status")]
    [InlineData("wrong-operation")]
    [InlineData("command-head")]
    [InlineData("retry-head")]
    [InlineData("failure-head")]
    [InlineData("dirty-working-tree")]
    [InlineData("wrong-working-text")]
    [InlineData("command-no-index-read")]
    [InlineData("retry-no-index-read")]
    [InlineData("failure-no-index-read")]
    [InlineData("failure-changed-index")]
    [InlineData("command-no-history-read")]
    [InlineData("retry-no-history-read")]
    [InlineData("failure-no-history-read")]
    [InlineData("missing-commit")]
    [InlineData("retry-added-commit")]
    [InlineData("failure-added-commit")]
    [InlineData("wrong-commit-id")]
    [InlineData("wrong-parent")]
    [InlineData("wrong-tree")]
    [InlineData("wrong-blob")]
    [InlineData("leak-index-label")]
    [InlineData("leak-index-blob")]
    [InlineData("leak-commit-id")]
    [InlineData("leak-commit-object")]
    [InlineData("leak-tree")]
    [InlineData("leak-tree-blob")]
    [InlineData("leak-operation")]
    [InlineData("leak-preview")]
    [InlineData("retry-index-bytes")]
    [InlineData("failure-index-bytes")]
    [InlineData("failure-mutation-read-missing")]
    [InlineData("command-wrong-mutation-order")]
    [InlineData("retry-mutation")]
    [InlineData("failure-mutation")]
    [InlineData("leak-mutation")]
    public void RejectsCorruptOrLeakingObservation(string defect)
    {
        var rows = CreateCaptures();
        var reference = Reference;
        var command = rows[0];
        var retry = rows[1];
        var failure = rows[2];
        var stage = Assert.Single(command.Staged!);
        var commit = Assert.Single(command.NewCommits!);
        switch (defect)
        {
            case "reference": reference = Canary; break;
            case "missing-preview": rows[2] = failure with { RejectedPreview = null }; break;
            case "extra-preview-command": rows[0] = command with { RejectedPreview = failure.RejectedPreview }; break;
            case "extra-preview-retry": rows[1] = retry with { RejectedPreview = failure.RejectedPreview }; break;
            case "wrong-preview": rows[2] = failure with { RejectedPreview = "{}" }; break;
            case "wrong-status": rows[2] = failure with { Status = 200 }; break;
            case "wrong-operation": rows[1] = retry with { Operation = "failure" }; break;
            case "command-head": rows[0] = command with { AfterHead = Baseline }; break;
            case "retry-head": rows[1] = retry with { BeforeHead = Baseline }; break;
            case "failure-head": rows[2] = failure with { AfterHead = Baseline }; break;
            case "dirty-working-tree": rows[2] = failure with { GitStatus = " M payload.txt" }; break;
            case "wrong-working-text": rows[2] = failure with { WorkingText = "unexpected payload" }; break;
            case "command-no-index-read": rows[0] = command with { Staged = null }; break;
            case "retry-no-index-read": rows[1] = retry with { Staged = null }; break;
            case "failure-no-index-read": rows[2] = failure with { Staged = null }; break;
            case "failure-changed-index": rows[2] = failure with { Staged = [stage with { Text = "unexpected payload" }] }; break;
            case "command-no-history-read": rows[0] = command with { NewCommits = null }; break;
            case "retry-no-history-read": rows[1] = retry with { NewCommits = null }; break;
            case "failure-no-history-read": rows[2] = failure with { NewCommits = null }; break;
            case "missing-commit": rows[0] = command with { NewCommits = [] }; break;
            case "retry-added-commit": rows[1] = retry with { NewCommits = [commit] }; break;
            case "failure-added-commit": rows[2] = failure with { NewCommits = [commit] }; break;
            case "wrong-commit-id": rows[0] = command with { NewCommits = [commit with { Id = Baseline }] }; break;
            case "wrong-parent": rows[0] = command with { NewCommits = [commit with { Object = commit.Object.Replace(Baseline, Published, StringComparison.Ordinal) }] }; break;
            case "wrong-tree": rows[0] = command with { NewCommits = [commit with { TreeEntry = "wrong tree" }] }; break;
            case "wrong-blob": rows[0] = command with { NewCommits = [commit with { Text = "unexpected payload" }] }; break;
            case "leak-index-label": rows[0] = command with { Staged = [stage with { IndexEntry = Canary }] }; break;
            case "leak-index-blob": rows[1] = retry with { Staged = [stage with { Text = Canary }] }; break;
            case "leak-commit-id": rows[0] = command with { NewCommits = [commit with { Id = Canary }] }; break;
            case "leak-commit-object": rows[0] = command with { NewCommits = [commit with { Object = Canary }] }; break;
            case "leak-tree": rows[0] = command with { NewCommits = [commit with { TreeEntry = Canary }] }; break;
            case "leak-tree-blob": rows[0] = command with { NewCommits = [commit with { Text = Canary }] }; break;
            case "leak-operation": rows[2] = failure with { Operation = Canary }; break;
            case "leak-preview": rows[2] = failure with { RejectedPreview = Canary }; break;
            case "retry-index-bytes": rows[1] = retry with { AfterIndexHash = BaselineIndex }; break;
            case "failure-index-bytes": rows[2] = failure with { AfterIndexHash = BaselineIndex }; break;
            case "failure-mutation-read-missing": rows[2] = failure with { MutationCommands = null }; break;
            case "command-wrong-mutation-order": rows[0] = command with { MutationCommands = ["commit", "add"] }; break;
            case "retry-mutation": rows[1] = retry with { MutationCommands = ["add"] }; break;
            case "failure-mutation": rows[2] = failure with { MutationCommands = ["add", "commit"] }; break;
            case "leak-mutation": rows[2] = failure with { MutationCommands = [Canary] }; break;
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }

        var failureMessage = Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(Record.Exception(
            () => Phase0WindowsGitPreviewContract.AssertCaptured(rows, reference, Canary)));

        Assert.False(failureMessage.Message.Contains(Canary, StringComparison.Ordinal), "An assertion exposed the protected fixture value.");
    }

    /// <summary>Constructs safe raw Git-shaped captures from independent constants.</summary>
    /// <returns>The three required operation observations in order.</returns>
    private static Phase0GitPreviewCapture[] CreateCaptures()
    {
        Phase0GitStagedBlob staged = new($"100644 {Blob} 0\tpayload.txt\0", Text);
        Phase0GitNewCommit commit = new(Published, $"tree {Blob}\nparent {Baseline}\nauthor Fixture\ncommitter Fixture\n\nPublish disposable preview fixture\n",
            $"100644 blob {Blob}\tpayload.txt\0", Text);
        return
        [
            new("command", 200, Baseline, Published, Text, "", BaselineIndex, PublishedIndex, [staged], [commit], ["add", "commit"], null),
            new("retry", 200, Published, Published, Text, "", PublishedIndex, PublishedIndex, [staged], [], [], null),
            new("failure", 422, Published, Published, Text, "", PublishedIndex, PublishedIndex, [staged], [], [], "{\"status\":422,\"code\":\"secret_detected\"}")
        ];
    }
}
