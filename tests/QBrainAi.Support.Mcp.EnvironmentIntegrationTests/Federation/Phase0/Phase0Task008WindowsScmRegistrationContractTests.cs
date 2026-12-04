using System.Text.Json;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Verifies Task008 registration wire fields, rollback and scoped retirement before native binding.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Keep the observed service field and original cleanup evidence.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmRegistrationContractTests
{
    /// <summary>Accepts exact native service rows and rejects missing, duplicate and foreign service identities.</summary>
    [Theory]
    [InlineData("Correct", null)]
    [InlineData("MissingField", "service field")]
    [InlineData("MissingPeer", "peer count")]
    [InlineData("Duplicate", "Duplicate service")]
    [InlineData("Foreign", "Unexpected service")]
    public void RegistrationUsesExactServiceWireIdentity(string mode, string? error)
    {
        string[] wanted = ["owned-H", "owned-A", "owned-B"];
        Dictionary<string, object> MakeRow(string service) => new(StringComparer.Ordinal)
        {
            ["service"] = service,
            ["account"] = "NT AUTHORITY/LocalService",
            ["startMode"] = "Manual",
            ["binaryHash"] = "pinned-fixture-hash",
            ["recoveryDelaysMs"] = new[] { 10000, 20000, 60000 },
            ["rebootsMachine"] = false,
        };
        var rows = wanted.Select(MakeRow).ToList();
        switch (mode)
        {
            case "MissingField": rows[0].Remove("service"); break;
            case "MissingPeer": rows.RemoveAt(0); break;
            case "Duplicate": rows[2]["service"] = wanted[0]; break;
            case "Foreign": rows[2]["service"] = "different-scope"; break;
        }
        var receipt = JsonSerializer.SerializeToElement(new { root = "E:/Fixture", peers = rows });
        if (error is null)
        {
            var observed = Phase0Task008WindowsScmRegistrationContract.ReadRegistration(receipt, "E:/Fixture", wanted);
            Assert.Equal(wanted, observed.Keys);
            Assert.All(observed, pair =>
            {
                Assert.Equal(pair.Key, pair.Value.ServiceName);
                Assert.Equal("NT AUTHORITY/LocalService", pair.Value.Account);
                Assert.Equal("Manual", pair.Value.StartMode);
                Assert.Equal("pinned-fixture-hash", pair.Value.BinaryHash);
                Assert.Equal([10000, 20000, 60000], pair.Value.RecoveryDelaysMs);
                Assert.False(pair.Value.RebootsMachine);
            });
            return;
        }

        var observedError = Assert.Throws<InvalidDataException>(() =>
            Phase0Task008WindowsScmRegistrationContract.ReadRegistration(receipt, "E:/Fixture", wanted));
        Assert.Contains(error, observedError.Message, StringComparison.Ordinal);
    }

    /// <summary>Compensates partial setup and parse errors, continuing after an individual cleanup fault.</summary>
    [Theory]
    [InlineData("Initialization", false)]
    [InlineData("Parse", false)]
    [InlineData("Parse", true)]
    public void RegistrationRetainsOriginalFailureThroughCompensation(string stage, bool cleanupFails)
    {
        var original = new InvalidDataException(stage);
        var cleanupError = new InvalidOperationException("Exact peer cleanup failed");
        var registered = new HashSet<string>(StringComparer.Ordinal);
        var attempted = new List<string>();
        Action[] compensation = new[] { "H", "A", "B" }.Select(peer => new Action(() =>
        {
            attempted.Add(peer);
            if (cleanupFails && peer == "A") { throw cleanupError; }
            registered.Remove(peer);
        })).ToArray();
        var failure = Record.Exception(() => Phase0Task008WindowsScmRegistrationContract.Initialize(
            new Func<int>(() =>
            {
                registered.Add("H");
                if (stage == "Parse")
                {
                    registered.Add("A");
                    registered.Add("B");
                }
                throw original;
            }), compensation));
        Assert.Equal(["H", "A", "B"], attempted);
        if (cleanupFails)
        {
            var aggregate = Assert.IsType<AggregateException>(failure);
            Assert.Equal([original, cleanupError], aggregate.InnerExceptions);
            Assert.Equal(["A"], registered);
        }
        else
        {
            Assert.Same(original, failure);
            Assert.Empty(registered);
        }
    }

    /// <summary>Refuses a retirement preview that cannot independently attribute a stopped peer.</summary>
    [Theory]
    [InlineData("Valid", null)]
    [InlineData("WrongRoot", "root")]
    [InlineData("WrongService", "service")]
    [InlineData("WrongImage", "image")]
    [InlineData("ForeignSource", "sourceMatched")]
    [InlineData("LiveImage", "imagesAbsent")]
    [InlineData("LiveScm", "state")]
    public void RetirementRequiresExactStoppedIdentity(string fault, string? field)
    {
        var preview = JsonSerializer.SerializeToElement(new
        {
            root = fault == "WrongRoot" ? "E:/Different" : "E:/Fixture",
            service = fault == "WrongService" ? "unrelated" : "owned-H",
            image = fault == "WrongImage" ? "E:/Other.exe" : "E:/Fixture/H.exe",
            sourceMatched = fault != "ForeignSource",
            imagesAbsent = fault != "LiveImage",
            state = fault == "LiveScm" ? "Running" : "Stopped",
            scmPid = 0,
        });
        var failure = Record.Exception(() => Phase0Task008WindowsScmRegistrationContract.AssertRetirement(
            preview, "E:/Fixture", "owned-H", "E:/Fixture/H.exe"));
        if (field is null) { Assert.Null(failure); return; }
        Assert.NotNull(failure);
        Assert.Contains(field, failure.Message, StringComparison.Ordinal);
    }
}

/// <summary>Maps native registration and preserves primary versus compensation failure evidence.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. Bind the existing host configuration contract without changing its schema.</remarks>
internal static class Phase0Task008WindowsScmRegistrationContract
{
    /// <summary>Maps the existing registration protocol's exact service field to the common observer.</summary>
    internal static IReadOnlyDictionary<string, Phase0HostConfiguration> ReadRegistration(
        JsonElement receipt, string root, IReadOnlyList<string> expected)
    {
        if (receipt.GetProperty("root").GetString() != root) { throw new InvalidDataException("Wrong registration root."); }
        var peers = receipt.GetProperty("peers");
        if (peers.GetArrayLength() != expected.Count) { throw new InvalidDataException("Unexpected registration peer count."); }
        var result = new Dictionary<string, Phase0HostConfiguration>(StringComparer.Ordinal);
        foreach (var peer in peers.EnumerateArray())
        {
            if (!peer.TryGetProperty("service", out var field) || field.GetString() is not { Length: > 0 } name)
            {
                throw new InvalidDataException("Missing registration service field.");
            }
            if (!expected.Contains(name, StringComparer.Ordinal)) { throw new InvalidDataException($"Unexpected service: {name}."); }
            var value = new Phase0HostConfiguration(name,
                peer.GetProperty("account").GetString()!, peer.GetProperty("startMode").GetString()!,
                peer.GetProperty("binaryHash").GetString()!,
                peer.GetProperty("recoveryDelaysMs").EnumerateArray().Select(delay => delay.GetInt32()).ToArray(),
                peer.GetProperty("rebootsMachine").GetBoolean());
            if (!result.TryAdd(name, value)) { throw new InvalidDataException($"Duplicate service: {name}."); }
        }
        return result;
    }

    /// <summary>Attempts every exact cleanup and preserves any original and cleanup exceptions in order.</summary>
    internal static T Initialize<T>(Func<T> initialize, IReadOnlyList<Action> compensate)
    {
        try { return initialize(); }
        catch (Exception original)
        {
            var failures = new List<Exception>();
            foreach (var cleanup in compensate)
            {
                try { cleanup(); }
                catch (Exception failure) { failures.Add(failure); }
            }
            if (failures.Count > 0)
            {
                throw new AggregateException("Task008 initialization failed and exact cleanup reported errors.",
                    [original, .. failures]);
            }
            throw;
        }
    }

    /// <summary>Checks a retired peer's exact root, executable and source, with a stopped and drained SCM scope.</summary>
    internal static void AssertRetirement(JsonElement item, string root, string service, string image)
    {
        Assert.True(item.GetProperty("root").GetString() == root, "Wrong retirement root.");
        Assert.True(item.GetProperty("service").GetString() == service, "Wrong retirement service.");
        Assert.True(string.Equals(item.GetProperty("image").GetString(), image, StringComparison.OrdinalIgnoreCase),
            "Wrong retirement image.");
        Assert.True(item.GetProperty("sourceMatched").GetBoolean(), "Retirement sourceMatched must be true.");
        Assert.True(item.GetProperty("imagesAbsent").GetBoolean(), "Retirement imagesAbsent must be true.");
        Assert.True(item.GetProperty("state").GetString() == "Stopped", "Retirement state must be Stopped.");
        Assert.True(item.GetProperty("scmPid").GetInt32() == 0, "Retirement scmPid must be zero.");
    }
}
