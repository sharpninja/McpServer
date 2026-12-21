using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase3;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Storage.Database;
using QBrainAi.Support.Mcp.Tests.Federation.Phase8;
using QBrainAi.Support.Mcp.Tests.Storage;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase8;

/// <summary>Restores an isolated project and operational stores from one immutable native export.</summary>
/// <remarks>2026-12-21: TASK-FEDPH8-007, FR-MCP-187, TR-MCP-FEDERATION-014, TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains.</remarks>
[Trait("Category", "Integration")]
[Collection(SqlServerLocalDbCollection.Name)]
public sealed class Phase8FullProjectRecoveryBindingTests
{
    /// <summary>Reopens the captured data, restores the private ref and reconciles the exact pending audit receipt.</summary>
    [Fact]
    public Task RestoreOneCompleteFixtureBackupAndReconcileAllStores() =>
        Phase3ProjectRecoveryBindingTests.VerifyWholeBackupAsync(TestContext.Current.CancellationToken);

    /// <summary>Verifies all operational artifacts, native refs and audit records from the existing fixture's exact manifest.</summary>
    /// <remarks>2026-12-21: TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains.</remarks>
    internal static async Task AssertRestoredArtifactsAsync(FederationProjectRoute route,
        ImmutableArray<FederationArchiveBranch> before, string authorConnection, string restoreConnection, string identityConnection,
        string retainedSource, string output, FederationAuditLedger receiver, CancellationToken token)
    {
        var path = Path.Combine(output, "manifest.json");
        var originalManifest = await HashAsync(path, token);
        using var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(path, token));
        var root = manifest.RootElement;
        var operational = root.GetProperty("operational");
        var archive = root.GetProperty("archive").GetProperty("path").GetString()!;
        var captureRoot = Path.GetDirectoryName(output)!;
        var controlPath = operational.GetProperty("controlAndAuditPath").GetString()!;
        var identityPath = operational.GetProperty("identityPath").GetString()!;
        var controlCopy = Path.Combine(captureRoot, "restored-control.sqlite");
        var refs = before.Select(RefIdentity).ToArray();
        var boundary = root.GetProperty("boundary").GetString()!;
        var expected = new Phase8FullProjectRecoveryContract.Observation(boundary, boundary, refs, 1, "TODO-7",
            ["delivered", "pending"], ["pending"], ["delivered", "pending"], [], originalManifest,
            operational.GetProperty("controlAndAuditSha256").GetString()!,
            operational.GetProperty("identitySha256").GetString()!,
            root.GetProperty("retainedSourceSha256").GetString()!, "migration_verification_failed", refs);

        Assert.Equal(expected.IdentitySha256, await HashAsync(identityPath, token));
        var restoredIdentity = await Phase3RecoveryOperationalBackupTests.ReadRestoredIdentityAsync(
            identityConnection, identityPath, output, "dbo.RecoveryIdentity WHERE Id = 1", "Id", token);
        Assert.Equal(expected.ControlSha256, await HashAsync(controlPath, token));
        File.Copy(controlPath, controlCopy);
        await using var workingControl = Phase3RecoveryOperationalBackupTests.BuildControl(controlCopy);
        var alias = await workingControl.GetRequiredService<FederationIdentityStore>()
            .ResolveAliasAsync(route.ProjectId, "EXEC-TODO", "older-7", "LA", token);
        var ledger = workingControl.GetRequiredService<FederationAuditLedger>();
        var audit = await ledger.ReadAsync(route.ProjectId, route.NodeId, token);
        var pending = await ledger.ReadOutboxAsync(route.ProjectId, route.NodeId, token);
        Assert.Equal(audit[0], Assert.Single(await receiver.ReadAsync(route.ProjectId, route.NodeId, token)));
        var replay = Assert.Single(pending);
        Assert.Equal(audit[1], replay);
        var receipt = await receiver.ReceiveAsync(replay, token);
        Assert.Equal(receipt, await receiver.ReceiveAsync(replay, token));
        await ledger.AcknowledgeAsync(replay, receipt, token);
        var replayed = await receiver.ReadAsync(route.ProjectId, route.NodeId, token);
        Assert.Equal(audit.ToArray(), replayed.ToArray());
        var afterReplay = await ledger.ReadOutboxAsync(route.ProjectId, route.NodeId, token);

        var originalArchive = await MeasureArchiveAsync(archive, token);
        var (reopened, error) = await RestoreArchiveAndRefuseOmissionAsync(route, before, authorConnection, restoreConnection, archive,
            Path.Combine(captureRoot, "refused-incomplete-archive"), token);
        Assert.Equal(originalArchive, await MeasureArchiveAsync(archive, token));

        var sourceAfter = await FederationRecoveryDoltArchive.InspectAsync(route, token);
        Phase8FullProjectRecoveryContract.AssertComplete(expected, new(boundary, operational.GetProperty("boundary").GetString()!,
            reopened.Select(RefIdentity).ToArray(), Assert.IsType<int>(restoredIdentity), alias!,
            audit.Select(item => item.EntityId).ToArray(), pending.Select(item => item.EntityId).ToArray(),
            replayed.Select(item => item.EntityId).ToArray(), afterReplay.Select(item => item.EntityId).ToArray(),
            await HashAsync(path, token), await HashAsync(controlPath, token), await HashAsync(identityPath, token),
            await HashAsync(retainedSource, token), error, sourceAfter.Select(RefIdentity).ToArray()));
    }

    /// <summary>Physically restores the archive and confirms the captured private draft and ref inventory survive.</summary>
    /// <remarks>2026-12-21: TEST-MCP-235 ac-FullProjectRecoveryPreservesAllDomains. Omit the private ref only on the writable copy.</remarks>
    private static async Task<(ImmutableArray<FederationArchiveBranch> Inventory, string Refusal)> RestoreArchiveAndRefuseOmissionAsync(
        FederationProjectRoute route, ImmutableArray<FederationArchiveBranch> expected, string authorConnection, string restoreConnection,
        string archive, string refusedOutput, CancellationToken token)
    {
        var catalog = "qbrain_phase8_reopened_" + Guid.NewGuid().ToString("N");
        await using var restoreOwner = new MySqlConnection(restoreConnection);
        await restoreOwner.OpenAsync(token);
        await using var statement = restoreOwner.CreateCommand();
        statement.CommandText = "CALL DOLT_BACKUP('restore', @archive, @name)";
        statement.Parameters.AddWithValue("@archive", new Uri(Path.GetFullPath(archive)).AbsoluteUri);
        statement.Parameters.AddWithValue("@name", catalog);
        Assert.Equal(0, Convert.ToInt32(Assert.IsAssignableFrom<object>(await statement.ExecuteScalarAsync(token)), CultureInfo.InvariantCulture));
        try
        {
            var selected = new MySqlConnectionStringBuilder(restoreConnection) { Database = catalog };
            var copied = new FederationProjectRoute(route.ProjectId, route.NodeId, route.OwnerSubjectId, route.LocalPath,
                route.SchemaVersion, route.Branch, selected.ConnectionString, route.CreatorTag);
            var reopened = await FederationRecoveryDoltArchive.InspectAsync(copied, token);
            var verifier = new MySqlConnectionStringBuilder(authorConnection) { Database = "" }.ConnectionString;
            var root = Path.GetDirectoryName(refusedOutput)!;
            var activeHead = Assert.Single(expected, item => item.Branch == route.Branch).Head;
            await using (var connection = new MySqlConnection(selected.ConnectionString))
            {
                await connection.OpenAsync(token);
                await using var witness = connection.CreateCommand();
                witness.CommandText = "SELECT Title FROM TodoItems WHERE Id = 'TODO-7'";
                Assert.Equal("post-cutover", await witness.ExecuteScalarAsync(token));
                witness.CommandText = "CALL DOLT_CHECKOUT('feature')";
                await witness.ExecuteNonQueryAsync(token);
                witness.CommandText = "SELECT Title FROM TodoItems WHERE Id = 'ISSUE-2'";
                Assert.Equal("draft", await witness.ExecuteScalarAsync(token));
                witness.CommandText = "CALL DOLT_CHECKOUT('main')";
                await witness.ExecuteNonQueryAsync(token);

            }

            var completeRoute = new Phase8RecoveryRouteFixture(Path.Combine(root, "complete-recovery-route.sqlite"), route, copied);
            await completeRoute.InitializeAsync(activeHead, token);
            await completeRoute.AdmitAsync(() => FederationRecoveryDoltArchive.CaptureAsync(copied,
                Path.Combine(root, "verified-complete-archive"), verifier, expected, token), token);
            Assert.Equal(("restored", activeHead, 2L), await completeRoute.ReadRouteAsync(token));
            Assert.True(await completeRoute.TryWriteAsync("restored", token));

            var refusedRoute = new Phase8RecoveryRouteFixture(Path.Combine(root, "incomplete-recovery-route.sqlite"), route, copied);
            await refusedRoute.InitializeAsync(activeHead, token);
            await using (var connection = new MySqlConnection(selected.ConnectionString))
            {
                await connection.OpenAsync(token);
                await using var omit = new MySqlCommand("CALL DOLT_BRANCH('-D', 'feature')", connection);
                await omit.ExecuteNonQueryAsync(token);
            }

            var incomplete = Assert.Single(await FederationRecoveryDoltArchive.InspectAsync(copied, token));
            Assert.Equal("main", incomplete.Branch);

            var expectedRoute = new Phase8FullProjectRecoveryContract.RoutingBoundary(
                "source:" + activeHead + ":1", "post-cutover", true, false);
            var before = await refusedRoute.ObserveAsync(token);
            var attempted = false;
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                refusedRoute.AdmitAsync(() =>
                {
                    attempted = true;
                    return FederationRecoveryDoltArchive.CaptureAsync(copied, refusedOutput, verifier, expected, token);
                }, token));
            var after = await refusedRoute.ObserveAsync(token);
            Phase8FullProjectRecoveryContract.AssertIncompleteRestoreRefused(expectedRoute, before, after,
                new(attempted, refused.Message, (await refusedRoute.ReadRouteAsync(token)).Destination == "restored"));
            TestContext.Current.TestOutputHelper?.WriteLine(
                "Phase8 incomplete restore routing v1: verified admission refused migration_verification_failed");
            TestContext.Current.TestOutputHelper?.WriteLine(
                "Phase8 incomplete restore routing v1: source route preserved and incomplete target writes refused");
            return (reopened, refused.Message);
        }
        finally
        {
            statement.CommandText = "DROP DATABASE " + catalog;
            await statement.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    /// <summary>Reads physical file digests independently of the archive writer and archive manifest.</summary>
    private static async Task<string[]> MeasureArchiveAsync(string root, CancellationToken token)
    {
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var path in files)
            result.Add(Path.GetRelativePath(root, path) + ":" + await HashAsync(path, token));
        Assert.NotEmpty(result);
        return result.ToArray();
    }

    /// <summary>Measures the exact artifact bytes without retaining any database content.</summary>
    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token));
    }

    /// <summary>Preserves ref, commit, staged and working roots, and ordered parents for exact comparison.</summary>
    private static string RefIdentity(FederationArchiveBranch branch) =>
        string.Join(':', branch.Branch, branch.Head, branch.CommittedRoot, branch.StagedRoot, branch.WorkingRoot,
            string.Join(',', branch.Parents));
}
