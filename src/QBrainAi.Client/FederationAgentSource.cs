namespace QBrainAi.Client;

/// <summary>First-party Federation invocation sources supplied by the shared plugin launcher.</summary>
/// <remarks>2026-12-17: TASK-FEDPH7-001/003, FR-MCP-183 ac-EveryPluginUsesSameContract,
/// TR-MCP-FEDERATION-010, TEST-MCP-231. These values carry no authorization.</remarks>
public enum FederationAgentSource
{
    /// <summary>OpenAI Codex.</summary>
    Codex = 1,

    /// <summary>Anthropic Claude Code.</summary>
    ClaudeCode,

    /// <summary>Anthropic Claude Cowork.</summary>
    ClaudeCowork,

    /// <summary>Cline, including the v2 plugin.</summary>
    Cline,

    /// <summary>GitHub Copilot.</summary>
    Copilot,

    /// <summary>Grok Code.</summary>
    GrokCode,

    /// <summary>Grok Bot.</summary>
    GrokBot,

    /// <summary>OpenCode.</summary>
    OpenCode,
}
