using Xunit.Sdk;
using static QBrainAi.Support.Mcp.Tests.Federation.Phase8.FederationThreePeerAcceptanceContract;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase8;

/// <summary>Validates the first-share admission and retry decisions using independently defined data.</summary>
/// <remarks>2026-12-20: TASK-FEDPH8-001, TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.
/// The fixture starts without a shared feature ref or subscription.</remarks>
public sealed class FederationFirstShareUnitTests
{
    private static readonly ShareRequest Expected = new(
        "https://author.example.test", "atlas", "owner-a", "publisher", "feature/search", 17, "F1",
        Guid.Parse("10000000-0000-0000-0000-000000000011"));

    private static readonly Guid Receipt = Guid.Parse("10000000-0000-0000-0000-000000000012");

    /// <summary>Validates one exact admission and independently denies every changed input.</summary>
    [Theory]
    [InlineData("exact", true)]
    [InlineData("origin", false)]
    [InlineData("project", false)]
    [InlineData("owner", false)]
    [InlineData("role", false)]
    [InlineData("branch", false)]
    [InlineData("lease", false)]
    [InlineData("missing-lease", false)]
    [InlineData("head", false)]
    [InlineData("missing-action", false)]
    public async Task RequiresExactAdmission(string changedInput, bool admitted)
    {
        var request = ChangeInput(changedInput);
        var probe = new ScriptedShareProbe();
        await AssertAdmissionAsync(probe, request, admitted);
    }

    /// <summary>Verifies the identical request retries before publication and recovers the exact receipt afterward.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplaysWithoutLosingOrRepeatingPublication(bool committedBeforeInterruption)
    {
        var probe = new ScriptedShareProbe();
        await AssertRetryAsync(probe, committedBeforeInterruption);
    }

    /// <summary>Proves the pre-test rejects incorrect admission, dispatch and retry observations.</summary>
    [Theory]
    [InlineData("allow-wrong-origin")]
    [InlineData("deny-exact")]
    [InlineData("publish-before-worker")]
    [InlineData("publish-without-admission")]
    [InlineData("prepared-without-admission")]
    [InlineData("changed-dispatch")]
    [InlineData("changed-receipt")]
    [InlineData("duplicate-effect")]
    public async Task RejectsFaultyBehavior(string fault)
    {
        var probe = new ScriptedShareProbe(fault);
        await Assert.ThrowsAnyAsync<XunitException>(() => fault switch
        {
            "allow-wrong-origin" => AssertAdmissionAsync(probe, ChangeInput("origin"), admitted: false),
            "changed-receipt" or "duplicate-effect" => AssertRetryAsync(probe, committedBeforeInterruption: true),
            "publish-without-admission" or "prepared-without-admission" => AssertAdmissionAsync(probe, null, admitted: false),
            _ => AssertAdmissionAsync(probe, Expected, admitted: true)
        });
    }

    /// <summary>Checks the public result, worker dispatch and retained local data for each admission outcome.</summary>
    internal static async Task AssertAdmissionAsync(IFirstShareProbe probe, ShareRequest? request, bool admitted)
    {
        AssertFirstFeatureShare("C0", "F1", Expected.Id, await probe.ReadAsync(), published: false);
        if (request is not null)
            Assert.Equal(admitted, await probe.RequestShareAsync(request));

        AssertFirstFeatureShare("C0", "F1", Expected.Id, await probe.ReadAsync(), published: false);
        Guid? receipt = await probe.RunWorkerAsync(Interruption.None);
        Assert.Equal(admitted ? Receipt : (Guid?)null, receipt);
        Assert.Equal(admitted ? new[] { Expected } : [], probe.Dispatches);
        var state = await probe.ReadAsync();
        AssertFirstFeatureShare("C0", "F1", Expected.Id, state, published: admitted);
        Assert.Equal(receipt, state.ReceiptId);
        if (!admitted)
            Assert.False(await probe.HasPreparedPublicationAsync());
    }

    /// <summary>Checks committed and uncommitted interruption points through the same dispatch and durable readback seam.</summary>
    internal static async Task AssertRetryAsync(IFirstShareProbe probe, bool committedBeforeInterruption)
    {
        Assert.True(await probe.RequestShareAsync(Expected));
        AssertFirstFeatureShare("C0", "F1", Expected.Id, await probe.ReadAsync(), published: false);
        Assert.Null(await probe.RunWorkerAsync(committedBeforeInterruption ? Interruption.AfterCommit : Interruption.BeforeCommit));
        var interrupted = await probe.ReadAsync();
        AssertFirstFeatureShare("C0", "F1", Expected.Id, interrupted, committedBeforeInterruption);

        Assert.Equal(Receipt, await probe.RunWorkerAsync(Interruption.None));
        var retried = await probe.ReadAsync();
        AssertFirstFeatureShare("C0", "F1", Expected.Id, retried, published: true);
        Assert.Equal(Receipt, retried.ReceiptId);
        if (committedBeforeInterruption)
            AssertFirstFeatureReplay("C0", "F1", Expected.Id, interrupted, retried);
        Assert.Equal([Expected, Expected], probe.Dispatches);
    }

    /// <summary>Changes exactly one input from the authorized fixture.</summary>
    private static ShareRequest? ChangeInput(string field) => field switch
    {
        "exact" => Expected,
        "origin" => Expected with { Origin = "https://other.example.test" },
        "project" => Expected with { Project = "other-project" },
        "owner" => Expected with { Subject = "other-owner" },
        "role" => Expected with { Role = "reader" },
        "branch" => Expected with { Branch = "feature/other" },
        "lease" => Expected with { Fence = 16 },
        "missing-lease" => Expected with { Fence = 0 },
        "head" => Expected with { Head = "F0" },
        "missing-action" => null,
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    /// <summary>The signed-in request and exact branch lease and commit observed by the adapter.</summary>
    internal sealed record ShareRequest(string Origin, string Project, string Subject, string Role,
        string Branch, long Fence, string Head, Guid Id);

    /// <summary>Controlled interruption at a boundary of the worker's publication.</summary>
    internal enum Interruption { None, BeforeCommit, AfterCommit }

    /// <summary>Drives the share command and normal worker and observes durable outcomes independently.</summary>
    internal interface IFirstShareProbe
    {
        /// <summary>Effective request bindings observed at worker dispatch.</summary>
        IReadOnlyList<ShareRequest> Dispatches { get; }

        /// <summary>Invokes the signed-in share action.</summary>
        Task<bool> RequestShareAsync(ShareRequest request);

        /// <summary>Runs one worker attempt, optionally dropping the response.</summary>
        Task<Guid?> RunWorkerAsync(Interruption interruption);

        /// <summary>Reads local and public refs and the durable receipt.</summary>
        Task<FirstFeatureShareReadback> ReadAsync();

        /// <summary>Reads whether the hub durably prepared the candidate for the exact request.</summary>
        Task<bool> HasPreparedPublicationAsync();
    }

    /// <summary>Scripted boundary responses with independent ref and receipt readback.</summary>
    private sealed class ScriptedShareProbe(string? fault = null) : IFirstShareProbe
    {
        private readonly List<ShareRequest> dispatches = [];
        private ShareRequest? pending;
        private bool prepared;
        private FirstFeatureShareReadback state = new("F1", null, ["C0", "C0", "C0", "C0"], null, null, 0);

        /// <inheritdoc />
        public IReadOnlyList<ShareRequest> Dispatches => dispatches;

        /// <inheritdoc />
        public Task<bool> RequestShareAsync(ShareRequest request)
        {
            bool admitted = fault == "allow-wrong-origin" || (fault != "deny-exact" && request == Expected);
            if (admitted)
                pending = request;

            if (fault == "publish-before-worker")
                RecordCommit(request);

            return Task.FromResult(admitted);
        }

        /// <inheritdoc />
        public Task<Guid?> RunWorkerAsync(Interruption interruption)
        {
            var request = fault == "publish-without-admission" ? Expected : pending;
            prepared = request is not null || fault == "prepared-without-admission";
            if (request is null)
                return Task.FromResult<Guid?>(null);

            dispatches.Add(fault == "changed-dispatch" ? request with { Branch = "feature/other" } : request);
            if (interruption == Interruption.BeforeCommit)
                return Task.FromResult<Guid?>(null);

            if (state.ReceiptId is null || fault == "duplicate-effect")
                RecordCommit(request);
            if (interruption == Interruption.AfterCommit)
                return Task.FromResult<Guid?>(null);

            return Task.FromResult(fault == "changed-receipt" ? Guid.Empty : state.ReceiptId);
        }

        /// <inheritdoc />
        public Task<FirstFeatureShareReadback> ReadAsync() => Task.FromResult(state);

        /// <inheritdoc />
        public Task<bool> HasPreparedPublicationAsync() => Task.FromResult(prepared);

        /// <summary>Records the publication's externally observable effect in the scripted store.</summary>
        private void RecordCommit(ShareRequest request) => state = state with
        {
            PublicFeature = request.Head,
            RequestId = request.Id,
            ReceiptId = Receipt,
            DurableReceiptCount = state.DurableReceiptCount + 1,
        };
    }
}
