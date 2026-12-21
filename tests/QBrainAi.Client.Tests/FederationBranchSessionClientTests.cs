using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using QBrainAi.Client.Models;
using Xunit;

namespace QBrainAi.Client.Tests;

/// <summary>Exercises version checks and editing lease validation through the actual federation HTTP client.</summary>
/// <remarks>2026-12-16: TASK-FEDPH7-001, FR-MCP-183 ac-OldServerReportsUnsupportedCapability and
/// ac-ReconnectRevalidatesContext, TR-MCP-FEDERATION-010 and TEST-MCP-231. The server replies are
/// scripted independently of the typed client and writes are observed at the transport boundary.</remarks>
public sealed class FederationBranchSessionClientTests
{
    private static readonly Guid ProjectId = Guid.Parse("b195b398-7135-4200-991f-4f9a9e7b3410");
    private static readonly FederationBranchSession Editing = new(ProjectId, "feature/atlas", "session-A", 4);
    private static readonly FederationBranchCommit Commit = new(
        Guid.Parse("d80c6803-2641-40ad-bddb-ed08a86046ec"), "C0", "W0", "agent-a", "Explicit commit");
    private static readonly QBrainAiClientOptions Options = new()
    {
        BaseUrl = new Uri("http://localhost:7147"),
        ApiKey = "test-key",
    };

    /// <summary>Proves an unavailable or unsupported contract issues only the read-only version probe.</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "{\"contractVersion\":2}")]
    public async Task CommitBranchAsync_BlocksUnsupportedServers(HttpStatusCode status, string reply)
    {
        using var handler = new ScriptedServer((status, reply));
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, Options);

        var refused = await Assert.ThrowsAsync<McpConflictException>(() => client.CommitBranchAsync(
            Editing, Commit, TestContext.Current.CancellationToken));

        Assert.Equal("unsupported_contract", refused.ErrorCode);
        var attempted = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, attempted.Method);
        Assert.EndsWith("/status", attempted.Uri.AbsolutePath, StringComparison.Ordinal);
        Assert.Null(attempted.Body);
    }

    /// <summary>Proves reconnect preserves the branch and the old fence cannot emit a commit before reacquisition.</summary>
    [Fact]
    public async Task CommitBranchAsync_ValidatesReacquiredFenceBeforeWriting()
    {
        var branchStatus = JsonSerializer.Serialize(new
        {
            contractVersion = 1,
            projectId = ProjectId,
            branch = Editing.Branch,
            localHead = "C0",
        });
        var stale = JsonSerializer.Serialize(new
        {
            code = "lease_lost",
            details = new { currentFence = 5, suppliedFence = 4, referenceToken = "test-reference" },
        });
        var selected = JsonSerializer.Serialize(new
        {
            contractVersion = 1,
            projectId = ProjectId,
            branch = Editing.Branch,
            sessionId = Editing.SessionId,
            head = "C0",
        });
        var committed = JsonSerializer.Serialize(new
        {
            contractVersion = 1,
            projectId = ProjectId,
            branch = Editing.Branch,
            commitHash = "C1",
            publicationState = "committed_locally",
        });
        using var handler = new ScriptedServer((HttpStatusCode.OK, branchStatus), (HttpStatusCode.Conflict, stale),
            (HttpStatusCode.OK, branchStatus), (HttpStatusCode.OK, selected), (HttpStatusCode.Created, committed));
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, Options);
        var cancellationToken = TestContext.Current.CancellationToken;

        var refused = await Assert.ThrowsAsync<McpConflictException>(() => client.CommitBranchAsync(Editing, Commit, cancellationToken));

        Assert.Equal("lease_lost", refused.ErrorCode);
        Assert.Equal(new FederationBranchSession(ProjectId, "feature/atlas", "session-A", 4), Editing);
        Assert.Equal(2, handler.Requests.Count);
        AssertSelection(handler.Requests[1], 4);
        Assert.DoesNotContain(handler.Requests, item => item.Uri.AbsolutePath.EndsWith("/commits", StringComparison.Ordinal));

        var result = await client.CommitBranchAsync(Editing with { LeaseFence = 5 }, Commit, cancellationToken);

        Assert.Equal("C1", result.CommitHash);
        Assert.Equal("committed_locally", result.PublicationState);
        Assert.Equal(5, handler.Requests.Count);
        AssertSelection(handler.Requests[3], 5);
        var commit = handler.Requests[4];
        Assert.Equal(HttpMethod.Post, commit.Method);
        Assert.EndsWith("/branches/feature%2Fatlas/commits", commit.Uri.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal("session-A", commit.Session);
        Assert.Equal("5", commit.Fence);
        using var json = JsonDocument.Parse(Assert.IsType<string>(commit.Body));
        Assert.Equal(5, json.RootElement.GetProperty("leaseFence").GetInt64());
        Assert.Equal(Commit.RequestId, json.RootElement.GetProperty("requestId").GetGuid());
        Assert.Equal("C0", json.RootElement.GetProperty("expectedHead").GetString());
        Assert.Equal("W0", json.RootElement.GetProperty("expectedWorkingSet").GetString());
    }

    /// <summary>Verifies the signed-in first-share request and exact receipt through the production JSON client.</summary>
    /// <remarks>2026-12-20: TEST-MCP-225 ac-Phase8FirstFeatureShareThroughWorker.</remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShareAuthoredPublicationAsync_UsesTheExactWireContract(bool changedReceipt)
    {
        var ct = TestContext.Current.CancellationToken;
        const string head = "11111111111111111111111111111111";
        var status = JsonSerializer.Serialize(new { contractVersion = 1, projectId = ProjectId, branch = Editing.Branch, localHead = head });
        var selected = JsonSerializer.Serialize(new
        {
            contractVersion = 1, projectId = ProjectId, branch = Editing.Branch, sessionId = Editing.SessionId, head,
        });
        var receipt = JsonSerializer.Serialize(new
        {
            contractVersion = 1, projectId = ProjectId, branch = Editing.Branch, requestId = Commit.RequestId,
            expectedHead = changedReceipt ? "22222222222222222222222222222222" : head,
        });
        using var handler = new ScriptedServer((HttpStatusCode.OK, status), (HttpStatusCode.OK, selected), (HttpStatusCode.Accepted, receipt));
        using var http = new HttpClient(handler);
        var client = new FederationClient(http, new QBrainAiClientOptions
        {
            BaseUrl = new Uri("https://node.example.test"), BearerToken = "fixture-project-identity",
        });

        if (changedReceipt)
        {
            var refused = await Assert.ThrowsAsync<McpConflictException>(() =>
                client.ShareAuthoredPublicationAsync(Editing, Commit.RequestId, head, ct));
            Assert.Equal("invalid_request", refused.ErrorCode);
        }
        else
        {
            Assert.Equal(new FederationFirstShareAdmission(1, ProjectId, Editing.Branch, Commit.RequestId, head),
                await client.ShareAuthoredPublicationAsync(Editing, Commit.RequestId, head, ct));
        }

        Assert.Equal(3, handler.Requests.Count);
        AssertSelection(handler.Requests[1], Editing.LeaseFence);
        var share = handler.Requests[2];
        Assert.Equal(HttpMethod.Post, share.Method);
        Assert.Equal(new Uri($"https://node.example.test/qbrainai/federation/projects/{ProjectId:D}/branches/feature%2Fatlas/publication/{Commit.RequestId:D}/share"),
            share.Uri);
        Assert.Equal(Editing.SessionId, share.Session);
        Assert.Equal("4", share.Fence);
        using var body = JsonDocument.Parse(Assert.IsType<string>(share.Body));
        Assert.Equal(head, body.RootElement.GetProperty("expectedHead").GetString());
    }


    /// <summary>Verifies the exact selection request sent to the owner before any branch mutation.</summary>
    private static void AssertSelection(WireRequest request, long expectedFence)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.EndsWith("/branches/select", request.Uri.AbsolutePath, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(Assert.IsType<string>(request.Body));
        Assert.Equal(Editing.SessionId, json.RootElement.GetProperty("sessionId").GetString());
        Assert.Equal(Editing.Branch, json.RootElement.GetProperty("branch").GetString());
        Assert.Equal(expectedFence, json.RootElement.GetProperty("leaseFence").GetInt64());
    }

    /// <summary>Captures a request before the client disposes it, without retaining headers unrelated to branch editing.</summary>
    private sealed record WireRequest(HttpMethod Method, Uri Uri, string? Body, string? Session, string? Fence);

    /// <summary>Replays authored protocol replies and captures the client's wire calls in order.</summary>
    private sealed class ScriptedServer(params (HttpStatusCode Status, string Body)[] replies) : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _replies = new(replies);

        /// <summary>Gets the read and write operations that reached the transport.</summary>
        internal List<WireRequest> Requests { get; } = [];

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var session = ReadSingleHeader(request, "X-Session-Id");
            var fence = ReadSingleHeader(request, "X-Federation-Lease-Fence");
            Requests.Add(new(request.Method, request.RequestUri!, body, session, fence));
            Assert.True(_replies.TryDequeue(out var response));
            return new HttpResponseMessage(response.Status)
            {
                Content = new StringContent(response.Body, System.Text.Encoding.UTF8, "application/json"),
            };
        }

        /// <summary>Reads one header value and detects accidental duplicate session or fence headers.</summary>
        private static string? ReadSingleHeader(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out var values) ? values.Single() : null;
    }
}
