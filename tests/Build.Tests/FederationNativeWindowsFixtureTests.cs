using Xunit.Sdk;
using static FederationProviderFixtures;

namespace NukeBuild.Tests;

/// <summary>Verifies the native Windows provider inputs independently of the database processes.</summary>
/// <remarks>2026-12-05, FR-MCP-186 ac-FourProvidersResolve, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// A native Windows invocation receives exact, private fixture identities for the full provider lane.</remarks>
public sealed class FederationNativeWindowsFixtureTests
{
    private const string Postgres = "postgres@sha256:1090bc3a8ccfb0b55f78a494d76f8d603434f7e4553543d6e807bc7bd6bbd17f";
    private const string SqlServer = "mcr.microsoft.com/mssql/server@sha256:05644dad1266ca3d445d1e8f6d2ebb9a6a03df9a39376e0f7b48917356dca9d9";
    private const string Dolt = "dolt-windows-amd64@sha256:6738042061e4802f2afcbe35a79b0591fb94891fb1b3e22bff25b8c58abe016a";
    private static readonly string s_imageId = "sha256:" + new string('a', 64);

    /// <summary>Accepts a complete native fixture observation with the two pinned standalone engines and native Dolt.</summary>
    [Fact]
    public void AcceptsPinnedNativeFixtureInputs()
    {
        var evidence = CreateFixtureEvidence();
        AssertNativeFixtureInputs(evidence);
        ValidateNativeWindowsFixtureEvidence(evidence);
    }

    /// <summary>Rejects incomplete, ambiguous or mismatched native fixture evidence.</summary>
    /// <param name="fault">The one invalid property in the independent observation.</param>
    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("wrong-provider")]
    [InlineData("different-postgres-image")]
    [InlineData("different-sql-readiness")]
    [InlineData("different-dolt-artifact")]
    [InlineData("different-dolt-version-label")]
    [InlineData("absent-image-id")]
    [InlineData("duplicate-port")]
    [InlineData("invalid-port")]
    public void RejectsInvalidNativeFixtureInputs(string fault)
    {
        var evidence = CreateFixtureEvidence();
        FixtureEvidence[] corrupted = fault switch
        {
            "missing" => evidence[..^1],
            "extra" => [.. evidence, evidence[0]],
            "wrong-provider" => [evidence[0], evidence[1] with { Provider = "sqlite" }, evidence[2]],
            "different-postgres-image" => [evidence[0] with { Identity = "postgres:latest" }, evidence[1], evidence[2]],
            "different-sql-readiness" => [evidence[0], evidence[1] with { SqlReadiness = "17.0.5065.9|0" }, evidence[2]],
            "different-dolt-artifact" => [evidence[0], evidence[1], evidence[2] with { Identity = "unpinned-dolt.exe" }],
            "different-dolt-version-label" => [evidence[0], evidence[1], evidence[2] with { Version = "dolt:2.7.3" }],
            "absent-image-id" => [evidence[0] with { ImageId = null }, evidence[1], evidence[2]],
            "duplicate-port" => [evidence[0], evidence[1] with { LoopbackPort = evidence[0].LoopbackPort }, evidence[2]],
            "invalid-port" => [evidence[0], evidence[1], evidence[2] with { LoopbackPort = 80 }],
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };
        Assert.ThrowsAny<XunitException>(() => AssertNativeFixtureInputs(corrupted));
        Assert.Throws<InvalidOperationException>(() => ValidateNativeWindowsFixtureEvidence(corrupted));
    }

    /// <summary>Supplies the acceptance inputs without obtaining them from the target under test.</summary>
    private static FixtureEvidence[] CreateFixtureEvidence() =>
    [
        new("postgresql", "postgres:18.1", Postgres, s_imageId, "180001|1", 15101),
        new("sqlserver", "mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04", SqlServer, s_imageId, "17.0.5065.9|1", 15102),
        new("dolt", "dolt:2.7.4", Dolt, null, "2.7.4|1", 15103),
    ];

    /// <summary>Checks the test lease inputs before executing real provider cases through both factory paths.</summary>
    /// <param name="actual">The results produced by an independent observation for the three configured fixtures.</param>
    private static void AssertNativeFixtureInputs(FixtureEvidence[] actual)
    {
        Assert.Equal(3, actual.Length);
        foreach (var expected in CreateFixtureEvidence())
        {
            var result = Assert.Single(actual, item => item.Provider == expected.Provider);
            Assert.Equal(expected.Version, result.Version);
            Assert.Equal(expected.Identity, result.Identity);
            Assert.Equal(expected.SqlReadiness, result.SqlReadiness);
            if (expected.ImageId is null)
                Assert.Null(result.ImageId);
            else
                Assert.Matches("^sha256:[a-f0-9]{64}$", result.ImageId!);
            Assert.InRange(result.LoopbackPort.GetValueOrDefault(), 1024, 65535);
        }

        Assert.Equal(3, actual.Select(item => item.LoopbackPort).Distinct().Count());
    }
}