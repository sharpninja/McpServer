using System.Globalization;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Checks exact input identity and ancestry before binding the common host lifecycle oracle.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Independently mutate only one chain observation per case.</remarks>
[Trait("Category", "Integration")]
[Trait("Platform", "Windows")]
public sealed class Phase0Task008WindowsScmAncestryContractTests
{
    /// <summary>Admits direct and naturally nested wrapper chains and rejects each incomplete identity.</summary>
    [Theory]
    [InlineData("Direct", null)]
    [InlineData("Nested", null)]
    [InlineData("WrongScmPid", "SCM PID")]
    [InlineData("ExtraWrapper", "wrapper count")]
    [InlineData("ForeignHelper", "parentPid")]
    [InlineData("WrongSid", "sid")]
    [InlineData("WrongWrapperImage", "image")]
    [InlineData("WrongChildImage", "image")]
    [InlineData("WrongBirthOrder", "birth")]
    [InlineData("WrongChildParent", "parentPid")]
    [InlineData("DuplicatePid", "distinct PID")]
    [InlineData("RootCycle", "SCM parentPid")]
    [InlineData("WrongOwner", "owner")]
    [InlineData("WrongAccount", "account")]
    public void ExactFixtureChainRejectsDisputedOwnership(string observation, string? expectedField)
    {
        const string run = "fixture-owner";
        const string wrapper = "E:/Task008Fixture/peer.exe";
        const string child = "E:/Task008Fixture/dolt.exe";
        var root = new Task008ProcessObservation(50, 5, "2026-11-26T12:00:00.0000000Z",
            wrapper, "S-1-5-19", run, "NT AUTHORITY/LocalService");
        var helper = root with { Pid = 51, ParentPid = root.Pid, Birth = "2026-11-26T12:00:01.0000000Z" };
        var dolt = root with { Pid = 52, ParentPid = helper.Pid, Birth = "2026-11-26T12:00:02.0000000Z", Image = child };
        var scmPid = root.Pid;

        switch (observation)
        {
            case "Direct": dolt = dolt with { ParentPid = root.Pid }; break;
            case "WrongScmPid": scmPid = 53; break;
            case "ForeignHelper": helper = helper with { ParentPid = 99 }; break;
            case "WrongSid": helper = helper with { Sid = "S-1-5-20" }; break;
            case "WrongWrapperImage": helper = helper with { Image = "E:/DifferentScope/peer.exe" }; break;
            case "WrongChildImage": dolt = dolt with { Image = "E:/DifferentScope/dolt.exe" }; break;
            case "WrongBirthOrder": helper = helper with { Birth = root.Birth }; break;
            case "WrongChildParent": dolt = dolt with { ParentPid = root.Pid }; break;
            case "DuplicatePid": helper = helper with { Pid = root.Pid }; break;
            case "RootCycle": root = root with { ParentPid = helper.Pid }; break;
            case "WrongOwner": helper = helper with { Owner = "foreign-owner" }; break;
            case "WrongAccount": helper = helper with { Account = "NT AUTHORITY/NetworkService" }; break;
        }

        Task008ProcessObservation[] wrappers = observation switch
        {
            "Direct" => [root],
            "ExtraWrapper" => [root, helper, helper with { Pid = 53 }],
            _ => [helper, root],
        };

        if (expectedField is null)
        {
            var graph = Phase0Task008WindowsScmAncestryContract.Bind(scmPid, wrappers, dolt, run, wrapper, child);
            Assert.Equal(wrappers.Length + 1, graph.Count);
            string[] expectedRoles = observation == "Direct" ? ["host", "dolt"] : ["host", "helper", "dolt"];
            Assert.Equal(expectedRoles, graph.Select(process => process.Role));
            for (var index = 1; index < graph.Count; index++)
            {
                Assert.Equal(graph[index - 1].Identity, graph[index].Parent);
            }
            return;
        }

        var failure = Record.Exception(() => Phase0Task008WindowsScmAncestryContract.Bind(scmPid, wrappers, dolt, run, wrapper, child));
        Assert.NotNull(failure);
        Assert.Contains(expectedField, failure.Message, StringComparison.Ordinal);
    }
}

/// <summary>Exact process inventory read from one staged image path and independently checked by PID and birth.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed record Task008ProcessObservation(
    int Pid, int ParentPid, string Birth, string Image, string Sid, string Owner, string Account);

/// <summary>Binds an actual SCM PID and direct or one-helper ancestry to the existing common lifecycle contract.</summary>
/// <remarks>2026-11-26: TASK-FEDPH0-008, FR-MCP-186 ac-RealHostAcceptanceMatrix,
/// TR-MCP-FEDERATION-013, TEST-MCP-234. Keep full image, account and process-creation identity.</remarks>
internal static class Phase0Task008WindowsScmAncestryContract
{
    /// <summary>Requires one SCM root, an optional same-image helper and the exact Dolt child.</summary>
    internal static IReadOnlyList<Phase0HostProcess> Bind(int scmPid, IReadOnlyList<Task008ProcessObservation> wrappers,
        Task008ProcessObservation child, string owner, string wrapperImage, string childImage)
    {
        Assert.True(wrappers.Count is 1 or 2, "wrapper count must be one or two.");
        var inventory = wrappers.Append(child).ToArray();
        Assert.True(inventory.Select(process => process.Pid).Distinct().Count() == inventory.Length
            && inventory.All(process => process.Pid > 0), "Every owned process must have a distinct PID.");
        var scmCandidates = wrappers.Where(process => process.Pid == scmPid).ToArray();
        Assert.True(scmCandidates.Length == 1, "The SCM PID must match one exact wrapper row.");
        var root = scmCandidates[0];
        Assert.True(inventory.All(process => process.Pid != root.ParentPid), "SCM parentPid must be outside the owned chain.");
        foreach (var process in wrappers) { CheckIdentity(process, owner, wrapperImage); }
        CheckIdentity(child, owner, childImage);

        var graph = new List<Phase0HostProcess> { ToProcess(root, "host", null) };
        var parent = root;
        if (wrappers.Count == 2)
        {
            var helper = Assert.Single(wrappers, process => process.Pid != scmPid);
            CheckDescent(helper, root);
            graph.Add(ToProcess(helper, "helper", graph[0].Identity));
            parent = helper;
        }

        CheckDescent(child, parent);
        graph.Add(ToProcess(child, "dolt", graph[^1].Identity));
        return graph;
    }

    /// <summary>Checks exact staged image, local service user and run owner observed at the selected process birth.</summary>
    private static void CheckIdentity(Task008ProcessObservation process, string owner, string image)
    {
        Assert.True(string.Equals(process.Image, image, StringComparison.OrdinalIgnoreCase), "Wrong staged image.");
        Assert.True(process.Sid == "S-1-5-19", "Wrong sid for LocalService.");
        Assert.True(process.Account == "NT AUTHORITY/LocalService", "Wrong account.");
        Assert.True(process.Owner == owner, "Wrong owner.");
    }

    /// <summary>Checks real parent PID and strict chronological creation order.</summary>
    private static void CheckDescent(Task008ProcessObservation process, Task008ProcessObservation parent)
    {
        Assert.True(process.ParentPid == parent.Pid, "Wrong parentPid.");
        Assert.True(DateTimeOffset.Parse(process.Birth, CultureInfo.InvariantCulture)
            > DateTimeOffset.Parse(parent.Birth, CultureInfo.InvariantCulture), "Child birth must follow parent birth.");
    }

    /// <summary>Uses the independently captured PID and birth as the lifecycle identity.</summary>
    internal static Phase0HostProcess ToProcess(Task008ProcessObservation process, string role, string? parent)
        => new(process.Pid.ToString(CultureInfo.InvariantCulture) + ":" + process.Birth,
            parent, role, process.Owner, process.Account);
}
