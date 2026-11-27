using System.Diagnostics;
using System.Text.Json;
using QBrainAi.Tests.Shared;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Checks the safe configuration preview for the disposable Windows service-host proof.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008; FR-MCP-186 ac-RealHostAcceptanceMatrix;
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. Verify fixture scope and executable pins before
/// the separately authorized native SCM case can run.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmPreflightTests(ITestOutputHelper output)
{
    /// <summary>Uses the same Nuke test entry point with WhatIf to verify fresh, disjoint fixture targets.</summary>
    [Fact]
    public async Task CheckedPinsAndUniqueNamesPreviewWithoutCreatingFixtureAsync()
    {
        const string artifactRoot = "E:/CodexArtifacts/McpServer/task008-windows-scm-20261126T155527";
        var runId = Guid.NewGuid().ToString("N")[..12];
        var runRoot = $"{artifactRoot}/TestResults/{runId}";
        Assert.False(Directory.Exists(runRoot));

        using var json = await Phase0Task008WindowsScmScript.RunAsync(runId, cleanExit: false, whatIf: true, output);
        var root = json.RootElement;
        Assert.Equal(runId, root.GetProperty("runId").GetString());
        Assert.Equal(runRoot, root.GetProperty("runRoot").GetString());
        Assert.False(Directory.Exists(runRoot));
        Assert.Equal(Phase0Task008WindowsScmCandidateContract.WinSwSha256,
            root.GetProperty("winSwSha256").GetString());
        Assert.Equal("6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A",
            root.GetProperty("doltSha256").GetString());
        var peers = root.GetProperty("peers").EnumerateArray().ToArray();
        Assert.Equal(3, peers.Length);
        var suffixes = new[] { "H", "A", "B" };
        for (var i = 0; i < suffixes.Length; i++)
        {
            var peer = peers[i];
            var suffix = suffixes[i];
            Assert.Equal($"FED-ATLAS-{suffix}", peer.GetProperty("peer").GetString());
            Assert.Equal($"QBrainDoltPh0{runId}{suffix}", peer.GetProperty("service").GetString());
            Assert.Equal($"{runRoot}/FED-ATLAS-{suffix}", peer.GetProperty("dataRoot").GetString());
            Assert.Equal("127.0.0.1", peer.GetProperty("address").GetString());
            Assert.Equal("NT AUTHORITY/LocalService", peer.GetProperty("account").GetString());
            Assert.Equal("Manual", peer.GetProperty("startMode").GetString());
            Assert.Equal("UNRESTRICTED", peer.GetProperty("serviceSidType").GetString());
            Assert.Equal([10, 20, 60], peer.GetProperty("recoverySeconds").EnumerateArray().Select(delay => delay.GetInt32()));
            Assert.Equal(60, peer.GetProperty("stopSeconds").GetInt32());
        }
    }

    /// <summary>Previews the three LocalService SQL child configurations and distinct loopback endpoints.</summary>
    [Fact]
    public async Task NativeSqlPeersPreviewTheirScopedLoopbackConfigurationsAsync()
    {
        var runId = Guid.NewGuid().ToString("N")[..12];
        using var receipt = await Phase0Task008WindowsScmScript.RunSqlAsync(runId, "Initialize", "H",
            "53101,53102,53103", whatIf: true, output);
        var root = receipt.RootElement;
        Assert.True(root.GetProperty("readOnly").GetBoolean());
        Assert.Equal(Phase0Task008WindowsScmCandidateContract.WinSwSha256,
            root.GetProperty("winSwSha256").GetString());
        var runRoot = root.GetProperty("root").GetString();
        Assert.NotNull(runRoot);
        Assert.False(Directory.Exists(runRoot));
        var peers = root.GetProperty("peers").EnumerateArray().ToArray();
        Assert.Equal(3, peers.Length);
        var suffixes = new[] { "H", "A", "B" };
        for (var i = 0; i < suffixes.Length; i++)
        {
            var suffix = suffixes[i];
            var peer = peers[i];
            var service = $"QBrainDoltPh0{runId}{suffix}";
            var dataRoot = $"{runRoot}/FED-ATLAS-{suffix}";
            var expectedPort = 53101 + i;
            Assert.Equal(suffix, peer.GetProperty("suffix").GetString());
            Assert.Equal(service, peer.GetProperty("service").GetString());
            Assert.Equal(dataRoot, peer.GetProperty("root").GetString());
            Assert.Equal(expectedPort, peer.GetProperty("port").GetInt32());
            var xml = peer.GetProperty("previewXml").GetString();
            Assert.NotNull(xml);
            var plan = Assert.IsType<System.Xml.Linq.XElement>(System.Xml.Linq.XDocument.Parse(xml).Root);
            Phase0Task008WindowsScmXmlContract.AssertRequiredFields(plan);
            Assert.Equal(service, plan.Element("id")?.Value);
            Assert.Equal(service, plan.Element("name")?.Value);
            Assert.Equal($"Disposable Task008 Dolt SQL verification for {service}", plan.Element("description")?.Value);
            Assert.Equal($"{runRoot}/tools/{suffix}/dolt.exe", plan.Element("executable")?.Value);
            Assert.Equal($"sql-server --host 127.0.0.1 --port {expectedPort} --data-dir {dataRoot}/store --loglevel info",
                plan.Element("arguments")?.Value);
            Assert.Equal("LocalService", plan.Element("serviceaccount")?.Element("user")?.Value);
            Assert.Equal("Manual", plan.Element("startmode")?.Value);
            Assert.Equal("60sec", plan.Element("stoptimeout")?.Value);
            var scope = Assert.Single(plan.Elements("env"));
            Assert.Equal("DOLT_ROOT_PATH", (string?)scope.Attribute("name"));
            Assert.Equal($"{dataRoot}/profile", (string?)scope.Attribute("value"));
        }
    }

    /// <summary>Previews the independently scoped restricted-account probe and verifies the exact WinSW XML.</summary>
    [Fact]
    public async Task FiniteLocalServiceProbePreviewsWithoutRegisteringOrStartingAsync()
    {
        var runId = Guid.NewGuid().ToString("N")[..12];
        using var receipt = await Phase0Task008WindowsScmScript.RunAsync(runId, cleanExit: true, whatIf: true, output);
        var root = receipt.RootElement;
        var service = $"QBrainDoltPh0{runId}H";
        Assert.Equal(service, root.GetProperty("service").GetString());
        Assert.True(root.GetProperty("readOnly").GetBoolean());
        Assert.Equal(Phase0Task008WindowsScmCandidateContract.WinSwSha256,
            root.GetProperty("winSwSha256").GetString());
        var runRoot = root.GetProperty("runRoot").GetString();
        Assert.NotNull(runRoot);
        Assert.False(Directory.Exists(runRoot));

        var xml = root.GetProperty("xml").GetString();
        Assert.NotNull(xml);
        var plan = Xunit.Assert.IsType<System.Xml.Linq.XElement>(System.Xml.Linq.XDocument.Parse(xml).Root);
        Phase0Task008WindowsScmXmlContract.AssertRequiredFields(plan);
        Assert.Equal(service, plan.Element("id")?.Value);
        Assert.Equal(service, plan.Element("name")?.Value);
        Assert.Equal("Disposable Task008 finite Dolt version verification", plan.Element("description")?.Value);
        Assert.Equal($"{runRoot}/tools/dolt.exe", plan.Element("executable")?.Value);
        Assert.Equal("version", plan.Element("arguments")?.Value);
        Assert.Equal($"{runRoot}/FED-ATLAS-H", plan.Element("workingdirectory")?.Value);
        Assert.Equal("Manual", plan.Element("startmode")?.Value);
        Assert.Equal("60sec", plan.Element("stoptimeout")?.Value);
        Assert.Equal("NT AUTHORITY", plan.Element("serviceaccount")?.Element("domain")?.Value);
        Assert.Equal("LocalService", plan.Element("serviceaccount")?.Element("user")?.Value);
        Assert.Equal(["10 sec", "20 sec", "60 sec"], plan.Elements("onfailure").Select(action => (string?)action.Attribute("delay")));
        Assert.All(plan.Elements("onfailure"), action => Assert.Equal("restart", (string?)action.Attribute("action")));
    }

    /// <summary>Uses independent source observations to distinguish absence, ownership, and refusal.</summary>
    /// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
    /// TR-MCP-FEDERATION-013, TEST-MCP-234. Each refusal changes the observed ownership evidence.</remarks>
    [Theory]
    [InlineData("Absent", 0, "Absent", "", "")]
    [InlineData("Exact", 1, "Owned", "Application", "old-native-fingerprint")]
    [InlineData("Duplicate", 2, "Refused", "Application,System", "old-native-fingerprint,old-native-fingerprint")]
    [InlineData("Changed", 1, "Refused", "Application", "changed-native-fingerprint")]
    [InlineData("WrongChannel", 1, "Refused", "System", "old-native-fingerprint")]
    public async Task SourceObservationSeparatesAbsenceOwnershipAndRefusalAsync(
        string observation, int count, string disposition, string channels, string identities)
    {
        const string runId = "80bc2ed3b1f7";
        using var receipt = await Phase0Task008WindowsScmScript.RunSourceContractAsync(runId, observation, output);
        var result = receipt.RootElement;
        Assert.Equal($"QBrainDoltPh0{runId}H", result.GetProperty("name").GetString());
        Assert.Equal(observation, result.GetProperty("case").GetString());
        Assert.Equal(count, result.GetProperty("count").GetInt32());
        Assert.Equal(disposition, result.GetProperty("disposition").GetString());
        Assert.Equal(channels, string.Join(",", result.GetProperty("channel").EnumerateArray().Select(item => item.GetString())));
        Assert.Equal(identities, string.Join(",", result.GetProperty("identity").EnumerateArray().Select(item => item.GetString())));
    }
}

/// <summary>Proves the pinned WinSW XML validation with independent in-memory configurations.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. WinSW v2.14.0 XmlServiceConfig retains required lookups
/// for id, name, description and executable. Each negative control removes one of those fields.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmXmlContractTests
{
    /// <summary>Admits a complete fixture and rejects each exact omission with its field name.</summary>
    [Theory]
    [InlineData("id")]
    [InlineData("name")]
    [InlineData("description")]
    [InlineData("executable")]
    public void RequiredInstallFieldOmissionsAreRejected(string missing)
    {
        var example = System.Xml.Linq.XElement.Parse(
            """
            <service>
                <id>ExampleID</id>
                <name>Example name</name>
                <description>Example explicit description</description>
                <executable>E:/Example/version-probe.exe</executable>
            </service>
            """);
        Phase0Task008WindowsScmXmlContract.AssertRequiredFields(example);
        Assert.Single(example.Elements(missing)).Remove();

        var failure = Record.Exception(() => Phase0Task008WindowsScmXmlContract.AssertRequiredFields(example));
        Assert.NotNull(failure);
        Assert.Contains($"WinSW requires a nonempty <{missing}> element.", failure.Message, StringComparison.Ordinal);
    }
}

/// <summary>Validates all required elements read by the pinned WinSW XML configuration.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. Keep mocked and actual preview inputs on the same assertions.</remarks>
internal static class Phase0Task008WindowsScmXmlContract
{
    /// <summary>Requires one explicit, nonempty element for each mandatory pinned field.</summary>
    internal static void AssertRequiredFields(System.Xml.Linq.XElement service)
    {
        Assert.Equal("service", service.Name.LocalName);
        foreach (var field in new[] { "id", "name", "description", "executable" })
        {
            var values = service.Elements(field).ToArray();
            Assert.True(values.Length == 1 && !string.IsNullOrWhiteSpace(values[0].Value),
                $"WinSW requires a nonempty <{field}> element.");
        }
    }
}

/// <summary>Exercises candidate qualification without starting SCM or any process.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Every failure changes one required observation.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmCandidateContractTests
{
    /// <summary>Checks the expected outcome and independently rejects each changed field.</summary>
    [Theory]
    [InlineData("winSwSha256")]
    [InlineData("qualified")]
    [InlineData("terminalScmState")]
    [InlineData("childExitedZero")]
    [InlineData("restrictedStopSignalError")]
    [InlineData("unregistered")]
    [InlineData("ownedProcessesAbsent")]
    [InlineData("eventSourceAbsent")]
    public void QualificationRejectsEachChangedObservation(string field)
    {
        var fixture = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["winSwSha256"] = "4EBD9DC3E817F80B2BD8C18F5BFE0D550241C1D08B57BD9694777A6E56A7B24F",
            ["qualified"] = true,
            ["terminalScmState"] = "Stopped",
            ["childExitedZero"] = true,
            ["restrictedStopSignalError"] = false,
            ["unregistered"] = true,
            ["ownedProcessesAbsent"] = true,
            ["eventSourceAbsent"] = true,
        };
        Phase0Task008WindowsScmCandidateContract.AssertQualifies(JsonSerializer.SerializeToElement(fixture));

        fixture[field] = field switch
        {
            "winSwSha256" => "05B82D46AD331CC16BDC00DE5C6332C1EF818DF8CEEFCD49C726553209B3A0DA",
            "terminalScmState" => "Running",
            "restrictedStopSignalError" => true,
            _ => false,
        };
        var failure = Record.Exception(() => Phase0Task008WindowsScmCandidateContract.AssertQualifies(
            JsonSerializer.SerializeToElement(fixture)));
        Assert.NotNull(failure);
        Assert.Contains(field, failure.Message, StringComparison.Ordinal);
    }
}

/// <summary>Asserts the same receipt contract for a fixture observation and real SCM readback.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Qualify only the approved WinSW 2.14.0 x64 pin.</remarks>
internal static class Phase0Task008WindowsScmCandidateContract
{
    /// <summary>Publisher SHA-256 for the approved WinSW 2.14.0 x64 release asset.</summary>
    internal const string WinSwSha256 = "4EBD9DC3E817F80B2BD8C18F5BFE0D550241C1D08B57BD9694777A6E56A7B24F";

    /// <summary>Requires the correct binary, native stopped result, child exit, and terminal cleanup.</summary>
    internal static void AssertQualifies(JsonElement result)
    {
        Assert.True(result.GetProperty("winSwSha256").GetString() == WinSwSha256,
            $"winSwSha256 must match the approved candidate. {result}");
        Assert.True(result.GetProperty("terminalScmState").GetString() == "Stopped",
            $"terminalScmState must be Stopped. {result}");
        Assert.False(result.GetProperty("restrictedStopSignalError").GetBoolean(),
            $"restrictedStopSignalError must be absent. {result}");
        foreach (var field in new[] { "childExitedZero", "unregistered", "ownedProcessesAbsent", "eventSourceAbsent", "qualified" })
        {
            Assert.True(result.GetProperty(field).GetBoolean(), $"{field} must be true. {result}");
        }
    }
}

/// <summary>Discriminates natural image drain, a terminal timeout and an image reappearing after absence.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. SCM Stopped may precede WinSW process exit.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmDrainContractTests(ITestOutputHelper output)
{
    /// <summary>Runs the real polling observer with exact scripted image identities and bounded timing.</summary>
    [Theory]
    [InlineData("Delayed", "Drained", 3, 2)]
    [InlineData("Timeout", "Timeout", -1, 0)]
    [InlineData("Reappeared", "Reappeared", 3, 1)]
    public async Task ExactImageDrainBindsScriptedProcessReadsAsync(
        string observation, string expectedState, int expectedSamples, int expectedEmptySamples)
    {
        using var receipt = await Phase0Task008WindowsScmScript.RunDrainContractAsync("291d13c05734", observation, output);
        var result = receipt.RootElement;
        Assert.Equal(expectedState, result.GetProperty("state").GetString());
        Assert.Equal(expectedEmptySamples, result.GetProperty("consecutiveEmptySamples").GetInt32());
        var samples = result.GetProperty("samples").GetInt32();
        Assert.Equal(samples, result.GetProperty("fixtureSamples").GetInt32());
        var firstWrapper = Assert.Single(result.GetProperty("firstWrappers").EnumerateArray());
        Assert.Equal(6201, firstWrapper.GetProperty("ProcessId").GetInt32());

        if (expectedSamples > 0)
        {
            Assert.Equal(expectedSamples, samples);
        }
        if (observation == "Delayed")
        {
            Phase0Task008WindowsScmDrainContract.AssertDrained(result);
            Assert.Equal(6203, Assert.Single(result.GetProperty("firstChildren").EnumerateArray())
                .GetProperty("ProcessId").GetInt32());
        }
        else
        {
            var rejected = Record.Exception(() => Phase0Task008WindowsScmDrainContract.AssertDrained(result));
            Assert.NotNull(rejected);
            Assert.Contains("state", rejected.Message, StringComparison.Ordinal);
            var remaining = Assert.Single(result.GetProperty("finalWrappers").EnumerateArray());
            Assert.Equal(observation == "Timeout" ? 6201 : 6202, remaining.GetProperty("ProcessId").GetInt32());
        }
    }

    /// <summary>Accepts two stable exact-image empty samples and rejects each distinct unsafe outcome.</summary>
    [Theory]
    [InlineData("Drained", 2, 0, 0, null)]
    [InlineData("Timeout", 0, 1, 0, "state")]
    [InlineData("Reappeared", 1, 1, 0, "state")]
    [InlineData("Drained", 1, 0, 0, "consecutiveEmptySamples")]
    [InlineData("Drained", 2, 1, 0, "wrapperRemaining")]
    [InlineData("Drained", 2, 0, 1, "childRemaining")]
    public void ExactImageDrainRejectsUnsafeTerminalObservations(
        string state, int emptySamples, int wrapperRemaining, int childRemaining, string? expectedField)
    {
        var fixture = JsonSerializer.SerializeToElement(new
        {
            state,
            consecutiveEmptySamples = emptySamples,
            wrapperRemaining,
            childRemaining,
        });
        var failure = Record.Exception(() => Phase0Task008WindowsScmDrainContract.AssertDrained(fixture));
        if (expectedField is null)
        {
            Assert.Null(failure);
            return;
        }

        Assert.NotNull(failure);
        Assert.Contains(expectedField, failure.Message, StringComparison.Ordinal);
    }
}

/// <summary>Requires stable natural absence of both exact staged images before proceeding.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Reuse the same contract for mocks and Windows SCM receipts.</remarks>
internal static class Phase0Task008WindowsScmDrainContract
{
    /// <summary>Rejects timeout, reappearance and incomplete or inconsistent empty-sample claims.</summary>
    internal static void AssertDrained(JsonElement result)
    {
        Assert.True(result.GetProperty("state").GetString() == "Drained", $"state must be Drained. {result}");
        Assert.True(result.GetProperty("consecutiveEmptySamples").GetInt32() == 2,
            $"consecutiveEmptySamples must be 2. {result}");
        foreach (var field in new[] { "wrapperRemaining", "childRemaining" })
        {
            Assert.True(result.GetProperty(field).GetInt32() == 0, $"{field} must be zero. {result}");
        }
    }
}

/// <summary>Runs the reviewed test-only PowerShell scripts from the current checkout.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008; FR-MCP-186 ac-RealHostAcceptanceMatrix;
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. Both cases use the same script path for native and WhatIf.</remarks>
internal static class Phase0Task008WindowsScmScript
{
    /// <summary>Returns the single structured receipt for either of the two owned scripts.</summary>
    internal static Task<JsonDocument> RunAsync(string runId, bool cleanExit, bool whatIf, ITestOutputHelper output)
        => InvokeAsync(runId, cleanExit
            ? "Invoke-Task008WindowsScmCleanExit.ps1"
            : "Invoke-Task008WindowsScmFixture.ps1", [], whatIf, output);

    /// <summary>Invokes a named SQL fixture operation against an exact logical peer.</summary>
    internal static Task<JsonDocument> RunSqlAsync(string runId, string operation, string peer,
        string? ports, bool whatIf, ITestOutputHelper output)
    {
        string[] arguments = ports is null ? ["-Operation", operation, "-Peer", peer]
            : ["-Operation", operation, "-Peer", peer, "-Ports", ports];
        return InvokeAsync(runId, "Invoke-Task008WindowsScmSql.ps1", arguments, whatIf, output);
    }

    /// <summary>Previews or unregisters the one previously identified retired peer through TestGroups.</summary>
    internal static Task<JsonDocument> RunSqlRetirementAsync(string runId, string peer, bool whatIf, ITestOutputHelper output)
        => InvokeAsync(runId, "Invoke-Task008WindowsScmSql.ps1", ["-Operation", "Unregister", "-Peer", peer, "-Retired"],
            whatIf, output);

    /// <summary>Supplies an independent ownership observation to the Task008 safety contract.</summary>
    internal static Task<JsonDocument> RunSourceContractAsync(string runId, string observation, ITestOutputHelper output)
        => InvokeAsync(runId, "Test-Task008WindowsScmEventSourceContract.ps1", ["-Case", observation], false, output);

    /// <summary>Runs the exact-image drain observer with isolated scripted process reads.</summary>
    internal static Task<JsonDocument> RunDrainContractAsync(string runId, string observation, ITestOutputHelper output)
        => InvokeAsync(runId, "Test-Task008WindowsScmImageDrainContract.ps1", ["-Case", observation], false, output);

    /// <summary>Collects the script's single JSON receipt without invoking a shell command string.</summary>
    private static async Task<JsonDocument> InvokeAsync(string runId, string fileName, string[] args,
        bool whatIf, ITestOutputHelper output)
    {
        var source = Path.Combine(TestRepositoryRoot.Resolve(), "tests",
            "QBrainAi.Support.Mcp.EnvironmentIntegrationTests", "Federation", "Phase0", fileName);
        var start = new ProcessStartInfo("pwsh.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-File", source, "-RunId", runId })
        {
            start.ArgumentList.Add(argument);
        }
        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }
        if (whatIf)
        {
            start.ArgumentList.Add("-WhatIf");
        }
        start.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";

        using var process = Process.Start(start);
        Assert.NotNull(process);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        var text = await stdout;
        Assert.True(process.ExitCode == 0, await stderr);
        output.WriteLine(text);
        var receipt = Assert.Single(text.Split('\n', StringSplitOptions.TrimEntries),
            line => line.StartsWith('{'));
        return JsonDocument.Parse(receipt);
    }
}

/// <summary>Checks that the pinned WinSW SCM service reports the successful finite Dolt exit.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008; FR-MCP-186 ac-RealHostAcceptanceMatrix;
/// TR-MCP-FEDERATION-013 and TEST-MCP-234. This is the LocalService half of the candidate qualification.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmCleanExitTests(ITestOutputHelper output)
{
    /// <summary>Requires the actual bounded clean exit and exact terminal cleanup before the SQL-host verification.</summary>
    [Fact]
    public async Task RestrictedServiceReportsCleanChildExitToScmAsync()
    {
        var runId = Environment.GetEnvironmentVariable("QBRAIN_PHASE0_TASK008_CLEAN_RUN_ID");
        Assert.False(string.IsNullOrWhiteSpace(runId));
        using var receipt = await Phase0Task008WindowsScmScript.RunAsync(runId, cleanExit: true, whatIf: false, output);
        var result = receipt.RootElement;
        Phase0Task008WindowsScmCandidateContract.AssertQualifies(result);
        Phase0Task008WindowsScmDrainContract.AssertDrained(result.GetProperty("qualificationImageDrain"));
        Phase0Task008WindowsScmDrainContract.AssertDrained(result.GetProperty("cleanupImageDrain"));
    }
}
