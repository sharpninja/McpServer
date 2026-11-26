using System.Text.Json.Nodes;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Discriminating correct/wrong observations for the additive identity boundary.</summary>
/// <remarks>2026-11-19: TASK-FEDPH0-004; FR-MCP-182 ac-LegacyIdsRemainValid; TR-MCP-FEDERATION-009; TEST-MCP-230.
/// Mock proof validates assertions and input shape, not current product compatibility or native transport.</remarks>
public sealed class Phase0IdentityDtoBoundaryMockGateTests
{
    /// <summary>Runs every exact request and complete readback through a finite independent script.</summary>
    [Fact]
    public void CorrectAdditiveDtoObservationsPass() => Phase0IdentityDtoBoundaryContract.AssertBoundary(new ScriptedProbe());

    /// <summary>JSON object ordering is presentation only and is not a new compatibility constraint.</summary>
    [Fact]
    public void EquivalentObjectMemberOrderingPasses() =>
        Phase0IdentityDtoBoundaryContract.AssertBoundary(new ScriptedProbe(reverseBodyMembers: true));

    /// <summary>Enumerates every response field, omissions and every persisted field/checkpoint.</summary>
    /// <returns>One deliberately wrong observation per test row.</returns>
    public static IEnumerable<object[]> WrongObservations()
    {
        var replies = Phase0IdentityDtoBoundaryContract.Replies();
        for (var index = 0; index < replies.Length; index++)
        {
            foreach (var field in new[] { "missing", "status", "code", "body" }) yield return ["reply", index, field];
            if (replies[index].Body is { } body)
                foreach (var key in body.Select(pair => pair.Key)) yield return ["reply", index, "body:" + key];
        }
        for (var index = 0; index < replies.Length + 2; index++)
            foreach (var field in new[] { "missing", "numeric", "canonical", "history", "writes", "sql", "shell" })
                yield return ["state", index, field];
    }

    /// <summary>Requires the intended mutation to execute and the shared contract to reject it with an xUnit assertion.</summary>
    /// <param name="target">Response or independent state.</param><param name="index">Checkpoint.</param><param name="field">Single fault.</param>
    [Theory]
    [MemberData(nameof(WrongObservations))]
    public void WrongObservationIsRejected(string target, int index, string field)
    {
        var probe = new ScriptedProbe(target, index, field);
        var failure = Record.Exception(() => Phase0IdentityDtoBoundaryContract.AssertBoundary(probe));
        Assert.True(probe.Injected);
        Assert.IsAssignableFrom<XunitException>(failure);
    }

    /// <summary>Finite response/readback script with independent wrong observations and exact command checks.</summary>
    private sealed class ScriptedProbe(string? target = null, int faultIndex = -1, string field = "", bool reverseBodyMembers = false) : IPhase0IdentityDtoProbe
    {
        private int commandIndex;
        private int readIndex;
        private bool reopened;
        /// <summary>Whether the requested negative control reached its intended seam.</summary>
        internal bool Injected { get; private set; }
        /// <inheritdoc/>
        public void Prepare() { commandIndex = 0; readIndex = 0; reopened = false; }
        /// <inheritdoc/>
        public Phase0DtoReply? Execute(Phase0DtoCommand command)
        {
            Assert.Equal(Phase0IdentityDtoBoundaryContract.Commands()[commandIndex], command);
            var index = commandIndex++;
            var reply = Phase0IdentityDtoBoundaryContract.Replies()[index];
            if (reverseBodyMembers && reply.Body is { } body)
                reply = reply with { Body = new JsonObject(body.Reverse().Select(pair =>
                    new KeyValuePair<string, JsonNode?>(pair.Key, pair.Value?.DeepClone()))) };
            if (target != "reply" || index != faultIndex) return reply;
            Injected = true;
            return field switch
            {
                "missing" => null,
                "status" => reply with { Status = -1 },
                "code" => reply with { Code = "wrong" },
                "body" => reply with { Body = reply.Body is null ? new() : null },
                _ => MutateBody(reply, field[5..])
            };
        }
        /// <summary>Changes exactly one response DTO field without changing its expected counterpart.</summary>
        private static Phase0DtoReply MutateBody(Phase0DtoReply reply, string key)
        {
            var body = reply.Body!.DeepClone().AsObject();
            body[key] = "wrong";
            return reply with { Body = body };
        }
        /// <inheritdoc/>
        public Phase0DtoState? ReadState()
        {
            if (readIndex == Phase0IdentityDtoBoundaryContract.Commands().Length + 1) Assert.True(reopened);
            var index = readIndex++;
            var state = new Phase0DtoState(long.MaxValue, Phase0IdentityDtoBoundaryContract.Canonical,
                Phase0IdentityDtoBoundaryContract.Historical, 0, 0, 0);
            if (target != "state" || index != faultIndex) return state;
            Injected = true;
            return field switch
            {
                "missing" => null, "numeric" => state with { NumericId = 9007199254740992 },
                "canonical" => state with { CanonicalId = "1" }, "history" => state with { History = "rewritten" },
                "writes" => state with { Writes = 1 }, "sql" => state with { SqlFallbacks = 1 },
                "shell" => state with { ShellFallbacks = 1 }, _ => throw new InvalidOperationException(field)
            };
        }
        /// <inheritdoc/>
        public void Reopen() { Assert.Equal(Phase0IdentityDtoBoundaryContract.Commands().Length, commandIndex); reopened = true; }
    }
}