namespace QBrainAi.Support.Mcp.Tests.Federation.Phase4;

/// <summary>Defines shared Phase 4 assertions for mock and native provider bindings.</summary>
/// <remarks>2026-12-08: The linked assertions stay independent of the mock-only test roster.</remarks>
internal static class PublicationIntentRecoveryContract
{
    /// <summary>Checks the crash boundary, repeated offline scans and repeated reconnect handling.</summary>
    internal static async Task AssertRecoveryAsync(IPublicationRecoveryProbe probe)
    {
        await probe.CommitOfflineThenStopBeforeIntentAsync();
        var crashed = await probe.ReadAsync();
        Assert.Equal(new[] { "A1" }, crashed.LocalHistory);
        Assert.Empty(crashed.Pending);
        Assert.Empty(crashed.Published);

        await probe.RestartOfflineAsync();
        await probe.ScanAsync();
        await probe.ScanAsync();
        var recovered = await probe.ReadAsync();
        Assert.Equal(new[] { "A1" }, recovered.LocalHistory);
        Assert.Equal(new[] { "A1" }, recovered.Pending);
        Assert.Empty(recovered.Published);

        await probe.ReconnectAndImportAsync("B1");
        await probe.ScanAsync();
        await probe.ScanAsync();
        var delivered = await probe.ReadAsync();
        Assert.Equal(new[] { "A1", "B1" }, delivered.LocalHistory);
        Assert.Equal(new[] { "A1" }, delivered.Published);
        Assert.Equal(new[] { "A1" }, delivered.Receipts);
        Assert.Empty(delivered.Pending);
    }

    /// <summary>Exposes the process, clock-independent scan and remote fixture boundaries.</summary>
    internal interface IPublicationRecoveryProbe
    {
        /// <summary>Stops the process after Dolt commits and before the operational intent is written.</summary>
        Task CommitOfflineThenStopBeforeIntentAsync();
        /// <summary>Restarts with access to the same history and queue while the peer is unavailable.</summary>
        Task RestartOfflineAsync();
        /// <summary>Scans actual history and reconciles intents and publication receipts.</summary>
        Task ScanAsync();
        /// <summary>Makes the peer available and makes a fetched commit visible to the scanner.</summary>
        Task ReconnectAndImportAsync(string importedHead);
        /// <summary>Reads history, pending intents, delivered candidates and durable receipts.</summary>
        Task<PublicationRecoveryState> ReadAsync();
    }

    /// <summary>Independent data observed after each restart and scan boundary.</summary>
    internal sealed record PublicationRecoveryState(
        IReadOnlyList<string> LocalHistory,
        IReadOnlyList<string> Pending,
        IReadOnlyList<string> Published,
        IReadOnlyList<string> Receipts);
}
