using System.Data.Common;
using Xunit;
using Xunit.Sdk;

namespace NukeBuild.Tests;

/// <summary>Discriminates the approved Task 005 disposable SQL Server lifecycle before native binding.</summary>
/// <remarks>
/// 2026-11-24, TASK-FEDPH0-005; FR-MCP-185 ac-RevokedNodeCannotPublish and ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233: assert digest, ownership, authentication, Nuke order, and cleanup.
/// </remarks>
public sealed class Phase0IdentityLinuxLaneTests
{
    private const string Image = "mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04@sha256:05644dad1266ca3d445d1e8f6d2ebb9a6a03df9a39376e0f7b48917356dca9d9";
    private const string Owner = "7901f414f3224daf82ecc395e5505a37";
    private const string Label = "qbrain.phase0.identity.run=" + Owner;
    private const string Container = "09f1ca52d45b194e3cfbf62a841756d26c3c24fe77c513d741b04d91a1b80733";
    private const string FakePassword = "Mock-only-sentinel!63A";
    private const string Group = "QBrainAi.Support.Mcp.EnvironmentIntegrationTests:Phase0IdentityNativeBindingTests,Phase0WorkerPermissionNativeBindingTests";
    private const string ConnectionVariable = "MCP_TEST_SQLSERVER_CONNECTION";

    /// <summary>Proves each intended success or failure transcript satisfies the same ordered lifecycle assertions.</summary>
    /// <param name="scenario">Scripted lifecycle outcome.</param>
    [Theory]
    [InlineData("Success")]
    [InlineData("Retries")]
    [InlineData("CreateFailure")]
    [InlineData("RejectedPort")]
    [InlineData("ReadinessTimeout")]
    [InlineData("TestFailure")]
    [InlineData("AmbiguousOwner")]
    [InlineData("CleanupFailure")]
    public void ScriptedLifecycleMatchesContract(string scenario) =>
        AssertLifecycle(scenario, Script(scenario));

    /// <summary>Binds the same lifecycle assertions to the actual orchestrator behind a scripted child process.</summary>
    /// <param name="scenario">Expected success or failure sequence from the passed mock gate.</param>
    [Theory]
    [InlineData("Success")]
    [InlineData("Retries")]
    [InlineData("CreateFailure")]
    [InlineData("RejectedPort")]
    [InlineData("ReadinessTimeout")]
    [InlineData("TestFailure")]
    [InlineData("AmbiguousOwner")]
    [InlineData("CleanupFailure")]
    public void NativeOrchestratorBindsMockProvenLifecycle(string scenario)
    {
        var calls = new List<Call>();
        var probes = 0;
        var removed = false;
        var lane = new Phase0IdentityLinuxLane(command =>
        {
            calls.Add(new Call(command.File, command.Args, new Dictionary<string, string>(command.Variables)));
            return command.Args[3] switch
            {
                "create" => new(scenario == "CreateFailure" ? 1 : 0, Container),
                "start" => new(0, Container),
                "port" => new(0, scenario == "RejectedPort" ? "0.0.0.0:49153" : "127.0.0.1:49153"),
                "exec" => ReadinessResult(),
                "ls" => new(0, scenario == "AmbiguousOwner" ? Container + "\n" + new string('b', 64)
                    : removed ? string.Empty : Container),
                "rm" => RemoveResult(),
                _ => throw new InvalidOperationException("Unexpected child operation.")
            };
        }, _ => { }, _ => { });

        var error = Record.Exception(() =>
        {
            try
            {
                var connection = lane.Begin(Owner, FakePassword);
                calls.Add(new Call("Nuke", ["TestGroups", Group], new() { [ConnectionVariable] = connection }));
                if (scenario == "TestFailure")
                    throw new InvalidOperationException("Mock TestGroups failure.");
            }
            finally
            {
                lane.Stop();
            }
        });
        AssertLifecycle(scenario, new Trace(calls, error is null));

        Phase0IdentityLinuxLane.Result ReadinessResult()
        {
            probes++;
            return scenario == "ReadinessTimeout" || (scenario == "Retries" && probes == 1)
                ? new(1, string.Empty) : new(0, "1\n");
        }

        Phase0IdentityLinuxLane.Result RemoveResult()
        {
            removed = scenario != "CleanupFailure";
            return new(removed ? 0 : 1, string.Empty);
        }
    }

    /// <summary>Requires the reusable assertions to reject one wrong observation for each isolation boundary.</summary>
    /// <param name="mutation">Single intentionally incorrect observation.</param>
    [Theory]
    [InlineData("FloatingImage")]
    [InlineData("ForeignDaemon")]
    [InlineData("PublicPort")]
    [InlineData("WrongStartupId")]
    [InlineData("SidecarMount")]
    [InlineData("RawCredential")]
    [InlineData("UnauthenticatedReadiness")]
    [InlineData("WrongTestGroup")]
    [InlineData("WrongSqlEndpoint")]
    [InlineData("WrongCleanupId")]
    [InlineData("ForeignCleanupLabel")]
    [InlineData("MissingFinalReadback")]
    [InlineData("SuccessAfterFailure")]
    public void RejectsWrongTranscript(string mutation)
    {
        var scenario = mutation == "SuccessAfterFailure" ? "TestFailure" : "Success";
        var trace = Script(scenario);
        var calls = trace.Calls.ToList();
        switch (mutation)
        {
            case "FloatingImage": calls[0] = Substitute(calls[0], Image, "mcr.microsoft.com/mssql/server:2025-latest"); break;
            case "ForeignDaemon": calls[0] = Substitute(calls[0], "unix:///var/run/docker.sock", "tcp://remote:2375"); break;
            case "PublicPort": calls[0] = Substitute(calls[0], "127.0.0.1::1433", "0.0.0.0::1433"); break;
            case "WrongStartupId": calls[1] = Substitute(calls[1], Container, new string('b', 64)); break;
            case "SidecarMount": calls[0] = calls[0] with { Args = [.. calls[0].Args, "--mount", "/outside"] }; break;
            case "RawCredential": calls[0] = Substitute(calls[0], "MSSQL_SA_PASSWORD", "MSSQL_SA_PASSWORD=" + FakePassword); break;
            case "UnauthenticatedReadiness": calls[3] = calls[3] with { Variables = new Dictionary<string, string>() }; break;
            case "WrongTestGroup": calls[4] = Substitute(calls[4], Group, "Build.Tests:SomeOtherClass"); break;
            case "WrongSqlEndpoint": calls[4].Variables[ConnectionVariable] = "Server=example.invalid,1433;Password=" + FakePassword; break;
            case "ForeignCleanupLabel": calls[5] = Substitute(calls[5], "label=" + Label, "label=qbrain.phase0.identity.run=another-run"); break;
            case "WrongCleanupId": calls[6] = Substitute(calls[6], Container, new string('b', 64)); break;
            case "MissingFinalReadback": calls.RemoveAt(7); break;
            case "SuccessAfterFailure": trace = trace with { Succeeded = true }; break;
            default: throw new InvalidOperationException(mutation);
        }

        Assert.ThrowsAny<XunitException>(() => AssertLifecycle(scenario, trace with { Calls = calls }));
    }

    /// <summary>Creates an independent script for the expected native command sequence and final outcome.</summary>
    private static Trace Script(string scenario)
    {
        var create = Docker(["container", "create", "--pull", "never", "--name", "qbrain-phase0-b5-" + Owner,
            "--label", Label, "--publish", "127.0.0.1::1433", "--env", "ACCEPT_EULA=Y",
            "--env", "MSSQL_PID=Developer", "--env", "MSSQL_SA_PASSWORD", Image],
            "MSSQL_SA_PASSWORD");
        var start = Docker(["container", "start", Container]);
        var port = Docker(["container", "port", Container, "1433/tcp"]);
        var probe = Docker(["container", "exec", "--env", "SQLCMDPASSWORD", Container,
            "/opt/mssql-tools18/bin/sqlcmd", "-S", "localhost", "-U", "sa", "-C", "-b", "-l", "3",
            "-h", "-1", "-W", "-Q", "SET NOCOUNT ON; SELECT 1"], "SQLCMDPASSWORD");
        var test = new Call("Nuke", ["TestGroups", Group],
            new()
            {
                [ConnectionVariable] = "Data Source=127.0.0.1,49153;User ID=sa;Password=" + FakePassword +
                    ";Encrypt=True;TrustServerCertificate=True;Connect Timeout=120"
            });
        var list = Docker(["container", "ls", "--all", "--quiet", "--no-trunc", "--filter", "label=" + Label]);
        var remove = Docker(["container", "rm", "--force", "--volumes", Container]);
        return scenario switch
        {
            "Success" => new([create, start, port, probe, test, list, remove, list], true),
            "Retries" => new([create, start, port, probe, probe, test, list, remove, list], true),
            "CreateFailure" => new([create, list, remove, list], false),
            "RejectedPort" => new([create, start, port, list, remove, list], false),
            "ReadinessTimeout" => new([create, start, port, .. Enumerable.Repeat(probe, 30), list, remove, list], false),
            "TestFailure" => new([create, start, port, probe, test, list, remove, list], false),
            "AmbiguousOwner" => new([create, start, port, probe, test, list], false),
            "CleanupFailure" => new([create, start, port, probe, test, list, remove, list], false),
            _ => throw new InvalidOperationException(scenario)
        };
    }

    /// <summary>Asserts the exact boundary calls and safe SQL endpoint without printing secrets.</summary>
    private static void AssertLifecycle(string scenario, Trace actual)
    {
        var expected = Script(scenario);
        Assert.Equal(expected.Succeeded, actual.Succeeded);
        Assert.Equal(expected.Calls.Count, actual.Calls.Count);
        foreach (var (wanted, found) in expected.Calls.Zip(actual.Calls))
        {
            Assert.Equal(wanted.File, found.File);
            Assert.Equal(wanted.Args, found.Args);
            Assert.Equal(wanted.Variables.Keys.Order(), found.Variables.Keys.Order());
            Assert.DoesNotContain(FakePassword, string.Join(' ', found.Args), StringComparison.Ordinal);
            foreach (var key in wanted.Variables.Keys)
            {
                if (key == ConnectionVariable)
                {
                    var expectedSql = new DbConnectionStringBuilder { ConnectionString = wanted.Variables[key] };
                    var actualSql = new DbConnectionStringBuilder { ConnectionString = found.Variables[key] };
                    Assert.Equal(expectedSql.Count, actualSql.Count);
                    foreach (string sqlKey in expectedSql.Keys)
                        Assert.Equal(expectedSql[sqlKey], actualSql[sqlKey]);
                }
                else
                {
                    Assert.Equal(FakePassword, found.Variables[key]);
                }
            }
        }
    }

    /// <summary>Builds a scripted command on the lab host's local Docker daemon.</summary>
    private static Call Docker(string[] words, string? variable = null) =>
        new("docker", ["--host", "unix:///var/run/docker.sock", .. words],
            variable is null ? new() : new() { [variable] = FakePassword });

    /// <summary>Changes one literal command argument for an expected rejection.</summary>
    private static Call Substitute(Call call, string value, string replacement) =>
        call with { Args = call.Args.Select(arg => arg == value ? replacement : arg).ToArray() };

    /// <summary>Command and isolated process environment captured by the scripted test probe.</summary>
    private sealed record Call(string File, string[] Args, Dictionary<string, string> Variables);

    /// <summary>Lifecycle evidence and outcome examined by both mock and adapter-bound tests.</summary>
    private sealed record Trace(IReadOnlyList<Call> Calls, bool Succeeded);
}
