using System.Text.Json;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase6.FederationMergeReviewContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase6;

/// <summary>Head-bound conflict review, ageing, publication isolation and defined TODO merge outcomes.</summary>
/// <remarks>2026-12-10, TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007, TEST-MCP-228.
/// Criteria: ac-SameCellConflictNeedsReview, ac-DeleteUpdateNeedsReview, ac-StaleReviewRejected,
/// ac-ReviewAgeVisible, ac-UnrelatedPublicationContinues and ac-SafeTodoMergeRules.</remarks>
internal static class FederationConflictReviewContract
{
    internal static readonly Guid ReviewId = Guid.Parse("bc2cb2a8-5810-4f11-aadb-3f84d1334d83");
    internal static readonly DateTimeOffset ReviewOpened = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    internal static readonly BranchKey Feature = new("Atlas", "feature");
    internal static readonly BranchKey Other = new("Borealis", "main");

    internal static Task VerifyConflictAsync(IConflictReviewProbe probe, string field) =>
        VerifyConflictAsync(probe.IntegrateConflictAsync, field);

    /// <summary>Runs the retained same-cell and delete/update assertions through an actual integration operation.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180, TR-MCP-FEDERATION-007 and TEST-MCP-228.</remarks>
    internal static async Task VerifyConflictAsync(Func<ConflictInput, Task<ConflictObservation>> integrate, string field)
    {
        var conflict = field == "T1.priority"
            ? new ConflictCell(field, new CellValue(false, "low"), new CellValue(false, "medium"), new CellValue(false, "high"))
            : new ConflictCell(field, new CellValue(false, "old"), new CellValue(false, "edited"), new CellValue(true, null));
        var input = new ConflictInput(Target, "C0", "B1", "A1", conflict);
        var observed = await integrate(input).ConfigureAwait(true);

        Assert.NotEqual(Guid.Empty, observed.ReviewId);
        Assert.Equal("needs_review", observed.Status);
        Assert.Equal(Target, observed.Target);
        Assert.Equal("C0", Assert.Single(observed.BaseHeads));
        Assert.Equal("B1", observed.LocalHead);
        Assert.Equal("A1", observed.IncomingHead);
        Assert.False(string.IsNullOrEmpty(observed.CandidateRef));
        Assert.Equal(conflict, Assert.Single(observed.Alternatives));
        Assert.Equal("B1", observed.LiveHeadAfter);
        Assert.Equal("B1", observed.PublicHeadAfter);
        Assert.Equal(0, observed.PublicRefWrites);
    }

    /// <summary>Verifies the typed API cell including row identity and an absent side distinct from a JSON null value.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SameCellConflictNeedsReview and ac-DeleteUpdateNeedsReview, TEST-MCP-228. 2026-12-20: ac-Phase8CompositeKeyConflictReview checks both TodoItems key columns.</remarks>
    internal static void VerifyWireCell(JsonElement cell, string column, CellValue @base, CellValue local, CellValue incoming) =>
        VerifyWireCell(cell, "TodoItems", new Dictionary<string, string> { ["WorkspaceId"] = "atlas", ["Id"] = "T1" }, column, @base, local, incoming);

    /// <summary>Checks every primary-key column without accepting duplicate, missing, or secondary-key fields.</summary>
    /// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-228/ac-SameCellConflictNeedsReview. Covers the Requirements composite key.</remarks>
    internal static void VerifyWireCell(JsonElement cell, string table, IReadOnlyDictionary<string, string> expectedKey,
        string column, CellValue @base, CellValue local, CellValue incoming)
    {
        Assert.Equal(table, cell.GetProperty("table").GetString(), ignoreCase: true);
        var properties = cell.GetProperty("rowKey").EnumerateObject().ToArray();
        Assert.Equal(expectedKey.Count, properties.Length);
        foreach (var entry in expectedKey)
        {
            var property = Assert.Single(properties, property => property.NameEquals(entry.Key));
            Assert.Equal(entry.Value, property.Value.GetString());
        }
        Assert.Equal(column, cell.GetProperty("column").GetString(), ignoreCase: true);
        VerifySide("base", @base);
        VerifySide("local", local);
        VerifySide("incoming", incoming);

        void VerifySide(string name, CellValue expected)
        {
            var side = cell.GetProperty(name);
            Assert.Equal(expected.Deleted, side.GetProperty("deleted").GetBoolean());
            Assert.Equal(expected.Value, side.GetProperty("value").GetString());
        }
    }

    internal static async Task VerifyStaleReviewAsync(IConflictReviewProbe probe)
    {
        var input = new ResolutionInput(Target, ReviewId, "B1", "A1", "A2");
        var observed = await probe.ResolveAfterIncomingAdvanceAsync(input).ConfigureAwait(true);

        Assert.Equal(ReviewId, observed.ReviewId);
        Assert.Equal("B1", observed.PreviewLocal);
        Assert.Equal("A1", observed.PreviewIncoming);
        Assert.Equal("A2", observed.CurrentIncoming);
        Assert.Equal(409, observed.HttpStatus);
        Assert.Equal("stale_review", observed.Diagnostic);
        Assert.Equal("B1", observed.LiveHeadAfter);
        Assert.Equal(0, observed.NewMergeCommits);
    }

    internal static Task VerifyReviewAgeAsync(IConflictReviewProbe probe) => VerifyReviewAgeAsync(probe.ObserveReviewAgeAsync);

    /// <summary>Runs the retained age and inbox assertions through the selected control store.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-ReviewAgeVisible and TEST-MCP-228.</remarks>
    internal static async Task VerifyReviewAgeAsync(Func<AgeInput, Task<AgeObservation>> observe)
    {
        var observed = await observe(new AgeInput(Target, ReviewId, ReviewOpened,
            ReviewOpened.AddMinutes(15), ReviewOpened.AddHours(24))).ConfigureAwait(true);

        Assert.Equal(new AgeStatus(ReviewId, "warning", 900), observed.Warning);
        Assert.Equal(new AgeStatus(ReviewId, "critical", 86400), observed.Critical);
        Assert.Contains(observed.Inbox, entry => entry.Id == ReviewId &&
            entry.Severity == "warning" && entry.ObservedAt == ReviewOpened.AddMinutes(15));
        Assert.Contains(observed.Inbox, entry => entry.Id == ReviewId &&
            entry.Severity == "critical" && entry.ObservedAt == ReviewOpened.AddHours(24));
        Assert.All(observed.Inbox, entry => Assert.Equal(ReviewId, entry.Id));
        foreach (var severity in observed.Inbox.GroupBy(entry => entry.Severity, StringComparer.Ordinal))
        {
            var times = severity.Select(entry => entry.ObservedAt).Order().ToArray();
            Assert.All(times.Zip(times.Skip(1)), pair => Assert.True(pair.Second - pair.First >= TimeSpan.FromHours(1)));
        }

        Assert.Empty(observed.ExternalNotifications);
    }

    internal static async Task VerifyUnrelatedPublicationAsync(IConflictReviewProbe probe)
    {
        var input = new PublicationInput(Target, ReviewId, Feature, "F2", Other, "X1");
        var observed = await probe.PublishWhileReviewPendingAsync(input).ConfigureAwait(true);

        Assert.Equal("B1", observed.BlockedHead);
        Assert.Equal(ReviewId, observed.PendingReview);
        Assert.Equal(2, observed.Published.Count);
        Assert.Contains(new Release(Feature, "F2"), observed.Published);
        Assert.Contains(new Release(Other, "X1"), observed.Published);
    }

    internal static Task VerifySafeTodoMergeAsync(IConflictReviewProbe probe, string field) =>
        VerifySafeTodoMergeAsync(probe.ApplyTodoMergePolicyAsync, field);

    /// <summary>Evaluates the unchanged TODO policy assertions against a selected merge provider.</summary>
    /// <remarks>2026-12-13: TASK-FEDPH6-002, FR-MCP-180 ac-SafeTodoMergeRules and TEST-MCP-228.</remarks>
    internal static async Task VerifySafeTodoMergeAsync(Func<TodoMergeInput, Task<TodoMergeObservation>> merge, string field)
    {
        var input = new TodoMergeInput(Target, field, new TodoValues("old", "old", "low"));
        var observed = await merge(input).ConfigureAwait(true);

        if (field == "T1.title+T1.description")
        {
            Assert.Equal(new TodoValues("A", "B", "low"), observed.LiveTodo);
            Assert.Equal("M1", observed.LiveHead);
            Assert.Empty(observed.ReviewedFields);
        }
        else
        {
            Assert.Equal("needs_review", observed.Status);
            Assert.Equal("B1", observed.LiveHead);
            Assert.Equal(field, Assert.Single(observed.ReviewedFields));
        }
    }

    /// <summary>Performs contract operations and observes persisted review and history state independently.</summary>
    internal interface IConflictReviewProbe
    {
        Task<ConflictObservation> IntegrateConflictAsync(ConflictInput input);

        Task<ResolutionObservation> ResolveAfterIncomingAdvanceAsync(ResolutionInput input);

        Task<AgeObservation> ObserveReviewAgeAsync(AgeInput input);

        Task<PublicationObservation> PublishWhileReviewPendingAsync(PublicationInput input);

        Task<TodoMergeObservation> ApplyTodoMergePolicyAsync(TodoMergeInput input);
    }

    internal sealed record CellValue(bool Deleted, string? Value);

    internal sealed record ConflictCell(string Field, CellValue Base, CellValue Local, CellValue Incoming);

    internal sealed record ConflictInput(BranchKey Target, string Baseline, string Local, string Incoming, ConflictCell Cell);

    internal sealed record ConflictObservation(Guid ReviewId, string Status, BranchKey Target, IReadOnlyList<string> BaseHeads,
        string LocalHead, string IncomingHead, string CandidateRef, IReadOnlyList<ConflictCell> Alternatives,
        string LiveHeadAfter, string PublicHeadAfter, int PublicRefWrites);

    internal sealed record ResolutionInput(BranchKey Target, Guid ReviewId, string PreviewLocal, string PreviewIncoming, string CurrentIncoming);

    internal sealed record ResolutionObservation(Guid ReviewId, string PreviewLocal, string PreviewIncoming, string CurrentIncoming,
        int HttpStatus, string Diagnostic, string LiveHeadAfter, int NewMergeCommits);

    internal sealed record AgeInput(BranchKey Target, Guid ReviewId, DateTimeOffset Opened, DateTimeOffset WarningAt, DateTimeOffset CriticalAt);

    internal sealed record AgeStatus(Guid Id, string Severity, int AgeSeconds);

    internal sealed record InboxEntry(Guid Id, string Severity, DateTimeOffset ObservedAt);

    internal sealed record AgeObservation(AgeStatus Warning, AgeStatus Critical, IReadOnlyList<InboxEntry> Inbox,
        IReadOnlyList<string> ExternalNotifications);

    internal sealed record PublicationInput(BranchKey Blocked, Guid ReviewId, BranchKey Feature, string FeatureHead, BranchKey Other, string OtherHead);

    internal sealed record Release(BranchKey Target, string Head);

    internal sealed record PublicationObservation(string BlockedHead, Guid PendingReview, IReadOnlyList<Release> Published);

    internal sealed record TodoMergeInput(BranchKey Target, string Fields, TodoValues BaseValues);

    internal sealed record TodoMergeObservation(string Status, string LiveHead, TodoValues LiveTodo, IReadOnlyList<string> ReviewedFields);
}
