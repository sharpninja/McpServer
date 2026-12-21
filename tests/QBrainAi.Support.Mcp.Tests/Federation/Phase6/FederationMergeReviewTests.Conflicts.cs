using System.Text.Json;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationConflictReviewContract;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <remarks>2026-12-10, TASK-FEDPH6-002. Independent passing and rejected observations for TEST-MCP-228.</remarks>
public sealed partial class FederationMergeReviewTests
{
    /// <summary>Retains the base, local and incoming priority values without publishing a result.</summary>
    [Fact]
    public Task SameCellConflictNeedsReview() => VerifyConflictAsync(new ScriptedConflict(), "T1.priority");

    /// <summary>Retains the deleted and edited alternatives against the original head.</summary>
    [Fact]
    public Task DeleteUpdateNeedsReview() => VerifyConflictAsync(new ScriptedConflict(), "T1.row");

    /// <summary>Rejects incomplete alternatives, unbound reviews and unexpected ref writes.</summary>
    [Theory]
    [InlineData("T1.priority", "base-lost")]
    [InlineData("T1.priority", "local-lost")]
    [InlineData("T1.priority", "wrong-head")]
    [InlineData("T1.priority", "wrong-branch")]
    [InlineData("T1.priority", "missing-candidate")]
    [InlineData("T1.priority", "public-head-moved")]
    [InlineData("T1.priority", "ref-write-hidden")]
    [InlineData("T1.row", "delete-lost")]
    [InlineData("T1.row", "local-lost")]
    public Task IncorrectConflictIsRejected(string field, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyConflictAsync(new ScriptedConflict(fault), field));

    /// <summary>Checks both native review shapes, rejecting a wrong side or an incomplete or substituted TodoItems key.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228. 2026-12-20: ac-Phase8CompositeKeyConflictReview.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReviewCellWireAssertionsDiscriminateRowDeletion(bool deleted)
    {
        var expectedBase = new CellValue(false, "original");
        var expectedLocal = new CellValue(false, "edited");
        var expectedIncoming = new CellValue(deleted, deleted ? null : "incoming");
        var fullKey = new Dictionary<string, string> { ["WorkspaceId"] = "atlas", ["Id"] = "T1" };
        JsonElement Encode(IReadOnlyDictionary<string, string> key, bool discardDeletion = false) => JsonSerializer.SerializeToElement(new
        {
            table = "TodoItems",
            rowKey = key,
            column = "Title",
            @base = new { deleted = false, value = "original" },
            local = new { deleted = false, value = "edited" },
            incoming = new { deleted = deleted && !discardDeletion, value = deleted || discardDeletion ? null : "incoming" },
        });

        Check(Encode(fullKey));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check(Encode(fullKey, discardDeletion: true)));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            Check(Encode(new Dictionary<string, string> { ["Id"] = "T1" })));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            Check(Encode(new Dictionary<string, string>(fullKey) { ["WorkspaceId"] = "other-atlas" })));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            Check(Encode(new Dictionary<string, string>(fullKey) { ["Priority"] = "high" })));

        void Check(JsonElement cell) => VerifyWireCell(cell, "Title", expectedBase, expectedLocal, expectedIncoming);
    }

    /// <summary>Proves that a requirement review must identify the complete row while preserving all priority alternatives.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-228/ac-SameCellConflictNeedsReview. Secondary indexes cannot define the row key.</remarks>
    [Fact]
    public void ReviewCellWireAssertionsDiscriminateCompositeRequirementIdentity()
    {
        var expectedKey = new Dictionary<string, string>
        {
            ["WorkspaceId"] = "project-atlas",
            ["Kind"] = "fr",
            ["Id"] = "FR-ATLAS-001",
        };
        Check(Encode(expectedKey));
        var changed = new Dictionary<string, string>(expectedKey) { ["Kind"] = "test" };
        var secondaryIndex = new Dictionary<string, string>(expectedKey) { ["Priority"] = "medium" };
        var incomplete = new Dictionary<string, string> { ["WorkspaceId"] = "project-atlas", ["Id"] = "FR-ATLAS-001" };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check(Encode(changed)));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check(Encode(secondaryIndex)));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Check(Encode(incomplete)));

        void Check(JsonElement cell) => VerifyWireCell(cell, "Requirements", expectedKey, "Priority",
            new(false, "medium"), new(false, "low"), new(false, "high"));

        static JsonElement Encode(IReadOnlyDictionary<string, string> key) => JsonSerializer.SerializeToElement(new
        {
            table = "Requirements",
            rowKey = key,
            column = "Priority",
            @base = new { deleted = false, value = "medium" },
            local = new { deleted = false, value = "low" },
            incoming = new { deleted = false, value = "high" },
        });
    }

    /// <summary>Rejects a previously issued resolution after the incoming head advances.</summary>
    [Fact]
    public Task StaleReviewRejected() => VerifyStaleReviewAsync(new ScriptedConflict());

    /// <summary>Discriminates stale responses from success, a head mismatch and a hidden merge.</summary>
    [Theory]
    [InlineData("accepted-stale")]
    [InlineData("wrong-preview")]
    [InlineData("head-not-advanced")]
    [InlineData("stale-commit")]
    public Task IncorrectStaleReviewOutcomeIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyStaleReviewAsync(new ScriptedConflict(fault)));

    /// <summary>Verifies the status and inbox at 15 minutes and 24 hours.</summary>
    [Fact]
    public Task ReviewAgeVisible() => VerifyReviewAgeAsync(new ScriptedConflict());

    /// <summary>Rejects bad age, missing inbox evidence, excess repetition and implicit external sends.</summary>
    [Theory]
    [InlineData("wrong-warning-age")]
    [InlineData("no-escalation")]
    [InlineData("inbox-omitted")]
    [InlineData("repeat-too-soon")]
    [InlineData("implicit-external-send")]
    public Task IncorrectAgeIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyReviewAgeAsync(new ScriptedConflict(fault)));

    /// <summary>Allows publication on another branch and another project while keeping the original review pending.</summary>
    [Fact]
    public Task UnrelatedPublicationContinues() => VerifyUnrelatedPublicationAsync(new ScriptedConflict());

    /// <summary>Rejects accidental scope coupling and a move of the blocked ref.</summary>
    [Theory]
    [InlineData("feature-blocked")]
    [InlineData("wrong-project")]
    [InlineData("review-cleared")]
    [InlineData("blocked-head-moved")]
    public Task IncorrectPublicationIsRejected(string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifyUnrelatedPublicationAsync(new ScriptedConflict(fault)));

    /// <summary>Allows different cells to survive and requires review for competing priority or completion values.</summary>
    [Theory]
    [InlineData("T1.title+T1.description")]
    [InlineData("T1.priority")]
    [InlineData("T1.done")]
    public Task SafeTodoMergeRules(string field) => VerifySafeTodoMergeAsync(new ScriptedConflict(), field);

    /// <summary>Rejects a discarded safe value and clock-selected conflicting edits.</summary>
    [Theory]
    [InlineData("T1.title+T1.description", "discard-safe-value")]
    [InlineData("T1.priority", "choose-later")]
    [InlineData("T1.done", "choose-later")]
    public Task IncorrectTodoMergeIsRejected(string field, string fault) =>
        Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => VerifySafeTodoMergeAsync(new ScriptedConflict(fault), field));

    /// <summary>Supplies separately scripted review, history, notifications and publication observations.</summary>
    private sealed class ScriptedConflict(string? fault = null) : IConflictReviewProbe
    {
        public Task<ConflictObservation> IntegrateConflictAsync(ConflictInput input)
        {
            var expected = input.Cell.Field == "T1.priority"
                ? new ConflictCell("T1.priority", new CellValue(false, "low"), new CellValue(false, "medium"), new CellValue(false, "high"))
                : new ConflictCell("T1.row", new CellValue(false, "old"), new CellValue(false, "edited"), new CellValue(true, null));
            Assert.Equal(new ConflictInput(new BranchKey("Atlas", "main"), "C0", "B1", "A1", expected), input);
            var observed = fault switch
            {
                "base-lost" => expected with { Base = new CellValue(false, null) },
                "local-lost" => expected with { Local = new CellValue(false, null) },
                "delete-lost" => expected with { Incoming = new CellValue(false, null) },
                _ => expected,
            };
            return Task.FromResult(new ConflictObservation(ReviewId, "needs_review",
                fault == "wrong-branch" ? new BranchKey("Atlas", "feature") : new BranchKey("Atlas", "main"),
                ["C0"], "B1", fault == "wrong-head" ? "A2" : "A1",
                fault == "missing-candidate" ? "" : "refs/heads/review/R1", [observed],
                "B1", fault == "public-head-moved" ? "M1" : "B1", fault == "ref-write-hidden" ? 1 : 0));
        }

        public Task<ResolutionObservation> ResolveAfterIncomingAdvanceAsync(ResolutionInput input)
        {
            Assert.Equal(new ResolutionInput(new BranchKey("Atlas", "main"), ReviewId, "B1", "A1", "A2"), input);
            return Task.FromResult(new ResolutionObservation(ReviewId, "B1",
                fault == "wrong-preview" ? "A2" : "A1", fault == "head-not-advanced" ? "A1" : "A2",
                fault == "accepted-stale" ? 200 : 409,
                fault == "accepted-stale" ? "applied" : "stale_review",
                "B1", fault == "stale-commit" ? 1 : 0));
        }

        public Task<AgeObservation> ObserveReviewAgeAsync(AgeInput input)
        {
            var warningAt = ReviewOpened.AddMinutes(15);
            var criticalAt = ReviewOpened.AddHours(24);
            Assert.Equal(new AgeInput(new BranchKey("Atlas", "main"), ReviewId, ReviewOpened, warningAt, criticalAt), input);
            List<InboxEntry> inbox = [new(ReviewId, "critical", criticalAt)];
            if (fault != "inbox-omitted")
            {
                inbox.Add(new InboxEntry(ReviewId, "warning", warningAt));
            }

            if (fault == "repeat-too-soon")
            {
                inbox.Add(new InboxEntry(ReviewId, "warning", warningAt.AddMinutes(59)));
            }

            return Task.FromResult(new AgeObservation(new AgeStatus(ReviewId, "warning", fault == "wrong-warning-age" ? 899 : 900),
                new AgeStatus(ReviewId, fault == "no-escalation" ? "warning" : "critical", 86400),
                inbox, fault == "implicit-external-send" ? ["email"] : []));
        }

        public Task<PublicationObservation> PublishWhileReviewPendingAsync(PublicationInput input)
        {
            Assert.Equal(new PublicationInput(new BranchKey("Atlas", "main"), ReviewId,
                new BranchKey("Atlas", "feature"), "F2", new BranchKey("Borealis", "main"), "X1"), input);
            var other = new Release(fault == "wrong-project" ? new BranchKey("Atlas", "main") : new BranchKey("Borealis", "main"), "X1");
            var feature = new Release(new BranchKey("Atlas", "feature"), "F2");
            return Task.FromResult(new PublicationObservation(fault == "blocked-head-moved" ? "M1" : "B1",
                fault == "review-cleared" ? Guid.Empty : ReviewId, fault == "feature-blocked" ? [other] : [feature, other]));
        }

        public Task<TodoMergeObservation> ApplyTodoMergePolicyAsync(TodoMergeInput input)
        {
            Assert.Equal(new BranchKey("Atlas", "main"), input.Target);
            Assert.Equal(new TodoValues("old", "old", "low"), input.BaseValues);
            var observed = input.Fields switch
            {
                "T1.title+T1.description" => new TodoMergeObservation("applied", "M1",
                    new TodoValues("A", fault == "discard-safe-value" ? "old" : "B", "low"), []),
                "T1.priority" or "T1.done" when fault == "choose-later" =>
                    new TodoMergeObservation("applied", "M1", new TodoValues("old", "old", "high"), []),
                "T1.priority" or "T1.done" => new TodoMergeObservation("needs_review", "B1", input.BaseValues, [input.Fields]),
                _ => throw new InvalidOperationException("Unknown TODO field in a conflict fixture."),
            };
            return Task.FromResult(observed);
        }
    }
}
