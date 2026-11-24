namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>One exact dependency/image coordinate; synthetic mocks never establish adoption.</summary>
/// <param name="Role">Unique artifact role within its host.</param><param name="Version">Exact selected version.</param>
/// <param name="Sha256">Package, executable or immutable image digest bytes, in hexadecimal.</param>
/// <param name="License">Reviewed license identity.</param><param name="Source">Pinned artifact/source coordinate.</param>
/// <remarks>2026-11-18: Task001 B1; FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal sealed record Phase0B1Artifact(string Role, string Version, string Sha256, string License, string Source);

/// <summary>Independent per-host B1 inventory observations.</summary>
/// <param name="Host">Lab host identity.</param><param name="Platform">Native OS identity.</param>
/// <param name="Artifacts">Complete dependency, executable and image inventory.</param>
/// <param name="FixtureVersions">All four provider fixture versions.</param>
/// <param name="NativeFacts">Native SCM/ACL or container/mount facts, gathered independently.</param>
/// <remarks>2026-11-18: Task001 B1/TR-MCP-FEDERATION-013; lifecycle uses the separate lifecycle seam.</remarks>
internal sealed record Phase0B1HostEvidence(string Host, string Platform,
    IReadOnlyList<Phase0B1Artifact>? Artifacts, IReadOnlyDictionary<string, string>? FixtureVersions,
    IReadOnlyDictionary<string, string>? NativeFacts);

/// <summary>Read-only observation boundary, later bound to disposable native inventory.</summary>
/// <remarks>2026-11-18: Task001 B1; observations must not be copied from requested configuration.</remarks>
internal interface IPhase0B1EvidenceProbe
{
    /// <summary>Reads distinct Windows and Linux host observations.</summary>
    /// <returns>Complete observed rows, or null for a missing-evidence control.</returns>
    IReadOnlyList<Phase0B1HostEvidence>? Read();
}

/// <summary>Reads independently captured host observations through the existing evidence boundary.</summary>
/// <param name="readCapture">Reads observed inventory, independent of the expected policy.</param>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234. The same reader is used for mock and native captures.</remarks>
internal sealed class Phase0B1CapturedEvidenceProbe(Func<string> readCapture) : IPhase0B1EvidenceProbe
{
    /// <inheritdoc />
    public IReadOnlyList<Phase0B1HostEvidence>? Read() =>
        System.Text.Json.JsonSerializer.Deserialize<Phase0B1HostEvidence[]>(readCapture());
}

/// <summary>Exact B1 artifact/fixture/native-inventory assertions reused by mocks and later native binding.</summary>
/// <remarks>
/// 2026-11-18: FR-MCP-186 ac-FourProvidersResolve (supporting dependency evidence),
/// TR-MCP-FEDERATION-013 Ph0 B1 native-host/all-OS evidence; TEST-MCP-234; plan section5 B1.
/// These assertions establish evidence discrimination, not real dependency compatibility, ACL enforcement,
/// lifecycle, full criterion satisfaction or operator B1 acceptance. The expected policy is frozen before observation.
/// </remarks>
internal static class Phase0B1EvidenceContract
{
    /// <summary>Requires exact independent host, artifact, fixture and native-fact observations.</summary>
    /// <param name="expected">Independently reviewed fixture policy, never derived from the adapter's output.</param>
    /// <param name="probe">Independent scripted or later native observer.</param>
    internal static void AssertEvidence(IReadOnlyList<Phase0B1HostEvidence> expected, IPhase0B1EvidenceProbe probe)
    {
        // Freeze every mutable collection before the observer can mutate a shared cache.
        var frozen = expected.Select(host => host with
        {
            Artifacts = host.Artifacts!.ToArray(),
            FixtureVersions = host.FixtureVersions!.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            NativeFacts = host.NativeFacts!.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
        }).ToArray();
        Assert.Equal(new[] { "LAB-OMARCHY", "PAYTON-LEGION2" }, frozen.Select(host => host.Host).Order(StringComparer.Ordinal));
        var observed = probe.Read();
        Assert.NotNull(observed);
        Assert.Equal(frozen.Length, observed.Count);
        Assert.Equal(frozen.Select(host => host.Host).Order(StringComparer.Ordinal), observed.Select(host => host.Host).Order(StringComparer.Ordinal));
        foreach (var policy in frozen)
        {
            var row = Assert.Single(observed, host => host.Host == policy.Host);
            Assert.Equal(policy.Platform, row.Platform);
            Assert.NotEmpty(policy.Artifacts!);
            Assert.NotNull(row.Artifacts);
            Assert.Equal(policy.Artifacts!.Count, row.Artifacts.Count);
            Assert.Equal(policy.Artifacts.Select(artifact => artifact.Role).Order(StringComparer.Ordinal),
                row.Artifacts.Select(artifact => artifact.Role).Order(StringComparer.Ordinal));
            foreach (var pin in policy.Artifacts)
            {
                Assert.All(new[] { pin.Role, pin.Version, pin.License, pin.Source }, value => Assert.False(string.IsNullOrWhiteSpace(value)));
                Assert.Matches("^[0-9A-Fa-f]{64}$", pin.Sha256);
                var actual = Assert.Single(row.Artifacts, artifact => artifact.Role == pin.Role);
                Assert.Equal(pin.Version, actual.Version);
                Assert.Equal(pin.Sha256, actual.Sha256, ignoreCase: true);
                Assert.Equal(pin.License, actual.License);
                Assert.Equal(pin.Source, actual.Source);
            }
            Assert.Equal(new[] { "dolt", "postgresql", "sqlite", "sqlserver" }, policy.FixtureVersions!.Keys.Order(StringComparer.Ordinal));
            AssertFacts(policy.FixtureVersions, row.FixtureVersions);
            Assert.NotEmpty(policy.NativeFacts!);
            AssertFacts(policy.NativeFacts!, row.NativeFacts);
        }
    }

    /// <summary>Requires exact complete facts while accepting harmless enumeration-order variation.</summary>
    private static void AssertFacts(IReadOnlyDictionary<string, string> expected, IReadOnlyDictionary<string, string>? observed)
    {
        Assert.NotNull(observed);
        Assert.All(expected, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value)));
        Assert.Equal(expected.OrderBy(pair => pair.Key, StringComparer.Ordinal), observed.OrderBy(pair => pair.Key, StringComparer.Ordinal));
    }
}


/// <summary>Observed Dolt image, bind mount, SQL state, and identity from one disposable container.</summary>
/// <param name="ContainerId">Full container ID read from Docker.</param>
/// <param name="ImageDigest">Immutable digest read from the running container.</param>
/// <param name="MountSource">Physical host path reported by Docker.</param>
/// <param name="MountTarget">Container path reported by Docker.</param>
/// <param name="ReadWrite">Whether Docker reports a read/write bind.</param>
/// <param name="ListenerIp">Host address of the single published SQL port.</param>
/// <param name="ListenerPort">Host port of the SQL listener.</param>
/// <param name="Head">Exact HEAD queried over SQL.</param>
/// <param name="Marker">Committed marker value queried over SQL.</param>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1; FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-013; TEST-MCP-234.</remarks>
internal sealed record Phase0DoltMountWitness(
    string ContainerId, string ImageDigest, string MountSource, string MountTarget, bool ReadWrite,
    string ListenerIp, int ListenerPort, string Head, int Marker);

/// <summary>Verifies the Linux B1 fixture retains committed history across replacement of its run-owned container.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-001 B1; FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// The same assertions evaluate scripted observations before binding to Docker and SQL in the integration suite.</remarks>
internal static class Phase0DoltMountReplacementContract
{
    /// <summary>Verifies the new instance reads the same committed row and head from the exact owned bind.</summary>
    /// <param name="expectedImageDigest">Approved immutable image digest.</param>
    /// <param name="expectedMountSource">Physical data path allocated by the caller before launch.</param>
    /// <param name="expectedMarker">Known marker value supplied by the caller before writing.</param>
    /// <param name="committedHead">Hash returned by the original SQL commit operation.</param>
    /// <param name="original">Observed initial container state after commit.</param>
    /// <param name="replacement">Observed replacement after the original was removed.</param>
    /// <param name="originalAbsentDuringReplacement">Exact-ID readback confirmed the original was absent before replacement.</param>
    /// <param name="remainingOwnedContainers">Count from the Docker run-label readback after teardown.</param>
    internal static void AssertRetainedCommit(
        string expectedImageDigest, string expectedMountSource, int expectedMarker, string committedHead,
        Phase0DoltMountWitness original, Phase0DoltMountWitness replacement,
        bool originalAbsentDuringReplacement, int remainingOwnedContainers)
    {
        Assert.True(originalAbsentDuringReplacement);
        Assert.NotEqual(original.ContainerId, replacement.ContainerId);
        Assert.Matches("^[0-9a-v]{32}$", committedHead);
        foreach (var observed in new[] { original, replacement })
        {
            Assert.Matches("^[0-9a-f]{64}$", observed.ContainerId);
            Assert.Equal(expectedImageDigest, observed.ImageDigest);
            Assert.Equal(expectedMountSource, observed.MountSource);
            Assert.Equal("/var/lib/dolt", observed.MountTarget);
            Assert.True(observed.ReadWrite);
            Assert.Equal("127.0.0.1", observed.ListenerIp);
            Assert.InRange(observed.ListenerPort, 1, 65535);
            Assert.Equal(committedHead, observed.Head);
            Assert.Equal(expectedMarker, observed.Marker);
        }

        Assert.Equal(0, remainingOwnedContainers);
    }
}
