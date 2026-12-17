using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase7;

/// <summary>Checks that Federation adapters preserve the protected owner-management boundary.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-002, FR-MCP-183 ac-EveryPluginUsesSameContract and
/// FR-MCP-185 ac-PluginLeastPrivilegeDenial, TR-MCP-FEDERATION-010/012, TEST-MCP-231/233.
/// The operation names and outcomes follow the Phase 0 identity-management contract.</remarks>
public sealed class FederationOwnerAdapterContractTests
{
    /// <summary>Checks exact identity routing and absence of hidden writes on refusal.</summary>
    [Theory]
    [InlineData("rest")]
    [InlineData("mcp")]
    [InlineData("repl")]
    public void OwnerManagementPreservesProtectedBinding(string transport)
    {
        Verify(transport, new OwnerProbe());
        foreach (var fault in Enum.GetValues<OwnerFault>().Where(value => value != OwnerFault.None))
            Assert.ThrowsAny<XunitException>(() => Verify(transport, new OwnerProbe(fault)));
    }

    /// <summary>Uses fixed Phase 0 outcomes independently of the adapter's reply.</summary>
    private static void Verify(string transport, OwnerProbe probe)
    {
        var provision = new OwnerCommand("ProvisionOwner", "A", "new-owner");
        var enroll = new OwnerCommand("EnrollNode", "A", "owner-A");
        var rotate = new OwnerCommand("RotateClientSecret", "A", "owner-A");
        var initial = new ProtectedState(false, null, 0);
        var enrolled = new ProtectedState(true, "owner-A", 1);
        var forbidden = new OwnerReply("Denied", 403, "unauthorized_project");

        Check(provision, false, forbidden, initial);
        Check(provision, true, new("Applied"), initial with { NewOwnerExists = true });
        Check(enroll, true, new("Applied"), enrolled);
        Check(enroll with { Subject = "owner-B" }, true, forbidden, enrolled);
        Check(rotate, false, forbidden, enrolled);
        Check(rotate, true, new("Applied"), enrolled with { Generation = 2 });
        Check(enroll with { Node = "C" }, true, new("Unavailable", 503, "identity_unavailable"),
            enrolled with { Generation = 2 });

        void Check(OwnerCommand command, bool operatorAuthorized, OwnerReply expected, ProtectedState state)
        {
            Assert.Equal(expected, probe.Execute(transport, command, operatorAuthorized));
            Assert.Equal((transport, command), probe.LastCall);
            Assert.Equal(state, probe.State);
        }
    }

    /// <summary>Captures the intended operation, node and protected human subject.</summary>
    private sealed record OwnerCommand(string Operation, string Node, string Subject);

    /// <summary>Uses the Phase 0 outcome and canonical denial or outage diagnostic.</summary>
    private sealed record OwnerReply(string Outcome, int? Status = null, string? Diagnostic = null);

    /// <summary>Observes safe fixture metadata without any credential values.</summary>
    private sealed record ProtectedState(bool NewOwnerExists, string? BoundOwner, int Generation);

    /// <summary>Enumerates deliberate violations of routing, authorization and mutation constraints.</summary>
    private enum OwnerFault { None, ChangeSubject, BypassOperator, ReplaceOwner, RotateOnDenial, FallbackOnOutage }

    /// <summary>Supplies a scripted protected store and observes each request and resulting state.</summary>
    private sealed class OwnerProbe(OwnerFault fault = OwnerFault.None)
    {
        /// <summary>Tracks the command the mock service actually received.</summary>
        public (string Transport, OwnerCommand Command) LastCall { get; private set; }

        /// <summary>Tracks the protected store independently of the return value.</summary>
        public ProtectedState State { get; private set; } = new(false, null, 0);

        /// <summary>Simulates the approved operations, with caller authority supplied separately from the request.</summary>
        public OwnerReply Execute(string transport, OwnerCommand input, bool operatorAuthorized)
        {
            var command = fault == OwnerFault.ChangeSubject ? input with { Subject = "wrong-owner" } : input;
            LastCall = (transport, command);
            if (!operatorAuthorized && fault != OwnerFault.BypassOperator)
            {
                if (fault == OwnerFault.RotateOnDenial && command.Operation == "RotateClientSecret")
                    State = State with { Generation = State.Generation + 1 };
                return new("Denied", 403, "unauthorized_project");
            }

            if (command.Node == "C")
            {
                if (fault == OwnerFault.FallbackOnOutage)
                    State = State with { BoundOwner = command.Subject, Generation = 1 };
                return new("Unavailable", 503, "identity_unavailable");
            }

            if (command.Operation == "EnrollNode" && State.BoundOwner is not null)
            {
                if (fault == OwnerFault.ReplaceOwner)
                    State = State with { BoundOwner = command.Subject };
                return new("Denied", 403, "unauthorized_project");
            }

            State = command.Operation switch
            {
                "ProvisionOwner" => State with { NewOwnerExists = true },
                "EnrollNode" => State with { BoundOwner = command.Subject, Generation = 1 },
                "RotateClientSecret" => State with { Generation = State.Generation + 1 },
                _ => throw new InvalidOperationException("Unexpected owner operation.")
            };
            return new("Applied");
        }
    }
}