namespace QBrainAi.Support.Mcp.Tests.Federation.Phase5;

/// <summary>Specifies server enrollment, clone refusal and project authorization at the typed boundaries.</summary>
/// <remarks>2026-12-08: TASK-FEDPH5-001, FR-MCP-176 ac-CloneRefusesNonemptyTarget/ac-UnauthorizedProjectDenied,
/// FR-MCP-185 ac-ForeignProjectCloneDenied/ac-RevokedNodeCannotPublish,
/// TR-MCP-FEDERATION-003/012 and TEST-MCP-224/233.</remarks>
internal static class FederationEnrollmentContract
{
    internal static readonly Guid Atlas = Guid.Parse("6475d2e8-827a-4f36-b44c-086358d67b29");
    internal static readonly Guid Secret = Guid.Parse("067bb96a-63a2-4a5f-926e-d8731f7abe0a");
    private static readonly Guid MissingProject = Guid.Parse("e06a2e7e-7f25-4d8c-9b28-2171132d7607");
    internal static readonly Guid EnrollmentRequestId = Guid.Parse("f7969a93-8ed3-4191-bf32-2d151506b851");

    /// <summary>Exercises one contract against mocked inputs or the actual server and independent observers.</summary>
    internal static async Task AssertScenarioAsync(EnrollmentScenario scenario, IEnrollmentProbe probe)
    {
        var baseline = await probe.ReadAsync();
        Assert.Equal("C0", baseline.PublishedHead);
        switch (scenario)
        {
            case EnrollmentScenario.AuthorizedEnrollment:
                var request = new EnrollmentRequest(EnrollmentRequestId, Atlas, "node-a", "owner-a", "feature/search", "schema1");
                var initialized = await probe.EnrollAsync(request);
                var retry = await probe.EnrollAsync(request);
                Assert.Equal(201, initialized.Status);
                Assert.Equal(200, retry.Status);
                Assert.Equal(initialized.Enrollment, retry.Enrollment);
                Assert.Equal(request, initialized.Enrollment);
                var enrolled = await probe.ReadAsync();
                Assert.Equal(new[] { request }, enrolled.Enrollments);
                Assert.Equal(new[] { "node-a/feature/search" }, enrolled.Subscriptions);
                Assert.Equal("C0", enrolled.PublishedHead);
                return;
            case EnrollmentScenario.NonemptyClone:
                Assert.Equal(new[] { "Todo:X", "file:hold-note" }, baseline.TargetManifest);
                AssertDenied(409, "target_not_empty", await probe.CloneAsync(Atlas));
                break;
            case EnrollmentScenario.UnauthorizedProject:
                foreach (var project in new[] { Secret, MissingProject })
                {
                    AssertDenied(403, "unauthorized_project", await probe.EnrollAsync(
                        new EnrollmentRequest(EnrollmentRequestId, project, "node-a", "owner-a", "main", "schema1")));
                    AssertDenied(403, "unauthorized_project", await probe.CloneAsync(project));
                }
                break;
            case EnrollmentScenario.ForeignProjectFetch:
                foreach (var project in new[] { Secret, MissingProject })
                {
                    AssertDenied(403, "unauthorized_project", await probe.FetchAsync(project, native: false));
                    AssertDenied(200, "unauthorized_project", await probe.FetchAsync(project, native: true), "PermissionDenied");
                }
                break;
            case EnrollmentScenario.RevokedPublication:
                await probe.RevokeNodeAsync("node-a");
                AssertDenied(401, "invalid_token", await probe.PublishAsync(Atlas, "main", "C0", "A1"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        var after = await probe.ReadAsync();
        Assert.Equal(baseline.TargetManifest, after.TargetManifest);
        Assert.Equal(baseline.PublishedHead, after.PublishedHead);
        Assert.Equal(baseline.Enrollments, after.Enrollments);
        Assert.Equal(baseline.Subscriptions, after.Subscriptions);
        Assert.Equal(baseline.NativeTransfers, after.NativeTransfers);
    }

    /// <summary>Requires the exact denial with no project, enrollment or object details.</summary>
    private static void AssertDenied(int? status, string code, EnrollmentResponse response, string? nativeStatus = null)
    {
        Assert.Equal(status, response.Status);
        Assert.Equal(nativeStatus, response.NativeStatus);
        Assert.Equal(code, response.Code);
        Assert.Null(response.Enrollment);
        Assert.Equal(0, response.ObjectCount);
        Assert.Empty(response.VisibleProjectDetails);
    }

    internal enum EnrollmentScenario
    {
        AuthorizedEnrollment,
        NonemptyClone,
        UnauthorizedProject,
        ForeignProjectFetch,
        RevokedPublication,
    }

    /// <summary>Represents the canonical identity fields sent by an authorized pre-provisioned node.</summary>
    internal sealed record EnrollmentRequest(Guid RequestId, Guid ProjectId, string Node, string Owner, string Branch, string SchemaVersion);

    /// <summary>Captures the API response and any object bytes independently observed by the caller.</summary>
    internal sealed record EnrollmentResponse(int? Status, string? Code, EnrollmentRequest? Enrollment, int ObjectCount,
        IReadOnlyList<string> VisibleProjectDetails, string? NativeStatus = null);

    /// <summary>Reads the actual destination, enrollments, subscriptions and published state as independent evidence.</summary>
    internal sealed record EnrollmentState(IReadOnlyList<string> TargetManifest, string PublishedHead,
        IReadOnlyList<EnrollmentRequest> Enrollments, IReadOnlyList<string> Subscriptions, int NativeTransfers);

    /// <summary>Supplies deterministic actions and independent observer snapshots at the scope and lifecycle boundaries.</summary>
    internal interface IEnrollmentProbe
    {
        Task<EnrollmentResponse> EnrollAsync(EnrollmentRequest request);
        Task<EnrollmentResponse> CloneAsync(Guid project);
        Task<EnrollmentResponse> FetchAsync(Guid project, bool native);
        Task RevokeNodeAsync(string node);
        Task<EnrollmentResponse> PublishAsync(Guid project, string branch, string expectedHead, string candidate);
        Task<EnrollmentState> ReadAsync();
    }
}