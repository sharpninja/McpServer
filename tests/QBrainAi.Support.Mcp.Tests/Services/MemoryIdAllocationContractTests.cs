using QBrainAi.Support.Mcp.Services;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Services;

/// <summary>Verifies the generated ID contract against a fixed set of existing memory IDs.</summary>
/// <remarks>2026-11-26, TR-MCP-MEMORY-003 (globally unique category IDs), TEST-MCP-MEMORY-003:
/// establish the allocation assertions and rejection controls before changing the allocator.</remarks>
public sealed class MemoryIdAllocationContractTests
{
    /// <summary>The existing category reserves IDs across Global and Workspace scopes.</summary>
    private const string ExpectedId = "MEMORY-OPERATOR-NOTES-101";

    /// <summary>Existing IDs and their independently specified reservations for this category.</summary>
    private static readonly (string Id, bool ForeignWorkspace, int? Reservation)[] Existing =
    [
        ("MEMORY-OPERATOR-NOTES-42", false, 42),
        ("MEMORY-OPERATOR-NOTES-000100\n", true, 100),
        ("MEMORY-OPERATOR-NOTES-990-invalid", false, null),
        ("MEMORY-OPERATOR-NOTES-\u0669\u0669\u0669", false, null),
        ("MEMORY-OPERATOR-NOTES-EXTRA-999", false, null),
        ("MEMORY-OTHER-999", false, null),
    ];

    /// <summary>Creates the same implicit-ID request for the mock and production binding.</summary>
    private static MemoryAddRequest CreateRequest() => new()
    {
        Category = "operator notes",
        Scope = MemoryScope.Global,
        Text = "Generated ID regression fixture",
    };

    /// <summary>Accepts the scripted result of allocating and storing the next ID.</summary>
    [Fact]
    public void AllocationAssertions_AcceptExpectedMock()
    {
        var request = CreateRequest();
        var scriptedNumber = Existing.Max(row => row.Reservation).GetValueOrDefault() + 1;
        var returnedId = $"MEMORY-OPERATOR-NOTES-{scriptedNumber:000}";
        var mockStore = new Dictionary<string, string>(StringComparer.Ordinal) { [request.Text] = returnedId };
        AssertAllocation(returnedId, mockStore.Count, mockStore.GetValueOrDefault(request.Text));
    }

    /// <summary>Rejects incorrect allocation, a missing write, or a mismatched persisted ID.</summary>
    [Theory]
    [InlineData("MEMORY-OPERATOR-NOTES-043", 1, "MEMORY-OPERATOR-NOTES-043")]
    [InlineData("MEMORY-OPERATOR-NOTES-991", 1, "MEMORY-OPERATOR-NOTES-991")]
    [InlineData("MEMORY-OPERATOR-NOTES-101", 0, null)]
    [InlineData("MEMORY-OPERATOR-NOTES-101", 1, "MEMORY-OPERATOR-NOTES-043")]
    public void AllocationAssertions_RejectIncorrectMocks(string? returnedId, int storedCount, string? storedId)
    {
        Assert.IsAssignableFrom<XunitException>(Record.Exception(() => AssertAllocation(returnedId, storedCount, storedId)));
    }

    /// <summary>Binds the same fixture and assertions to the EF-backed allocator.</summary>
    /// <remarks>2026-11-26, TR-MCP-MEMORY-003 (globally unique category IDs) and TEST-MCP-MEMORY-003:
    /// bind the mock gate fixture to the service and verify the stored ID independently of the return value.</remarks>
    [Fact]
    public async Task AddAsync_PreservesLegacyCategoryReservations()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(true);
        var options = new DbContextOptionsBuilder<McpDbContext>().UseSqlite(connection).Options;
        await using var db = new McpDbContext(options, new WorkspaceContext());
        await db.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(true);
        await using var foreignDb = new McpDbContext(options, new WorkspaceContext
        {
            WorkspacePath = Path.Combine(Path.GetTempPath(), "memory-id-allocation-foreign"),
        });
        var workspaceSeed = await new MemoryService(foreignDb, NullLogger<MemoryService>.Instance)
            .AddAsync(new MemoryAddRequest
            {
                Category = "setup",
                Scope = MemoryScope.Workspace,
                Text = "Register fixture workspace",
            }, cancellationToken).ConfigureAwait(true);
        Assert.True(workspaceSeed.Success, workspaceSeed.Error);

        db.Memories.AddRange(Existing.Select(row => new MemoryEntity
        {
            Id = row.Id,
            Category = "OPERATOR-NOTES",
            Text = "Existing fixture row",
            Scope = row.ForeignWorkspace ? MemoryEntity.WorkspaceScope : MemoryEntity.GlobalScope,
            WorkspaceId = row.ForeignWorkspace ? foreignDb.CurrentWorkspaceId : null,
            CreatedAtUtc = DateTimeOffset.UnixEpoch,
            UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        }));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(true);

        var request = CreateRequest();
        var result = await new MemoryService(db, NullLogger<MemoryService>.Instance)
            .AddAsync(request, cancellationToken).ConfigureAwait(true);
        Assert.True(result.Success, result.Error);
        var stored = await db.Memories.AsNoTracking()
            .Where(row => row.Text == request.Text)
            .Select(row => row.Id).ToListAsync(cancellationToken).ConfigureAwait(true);
        AssertAllocation(result.Memory?.Id, stored.Count, stored.FirstOrDefault());
    }

    /// <summary>Checks that the next globally reserved ID was returned and stored once.</summary>
    private static void AssertAllocation(string? returnedId, int storedCount, string? storedId)
    {
        Assert.Equal(ExpectedId, returnedId);
        Assert.Equal(1, storedCount);
        Assert.Equal(ExpectedId, storedId);
    }
}
