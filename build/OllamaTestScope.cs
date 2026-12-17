/// <summary>Applies the operator's Ollama test exclusion to the selected runner scope.</summary>
/// <remarks>2026-12-17: PLAN-FEDDOLT-001 exit verification, TR-MCP-NUKE-019/020.
/// The explicit mixed-suite names cover Ollama-specific cases whose declared names lack the provider name.</remarks>
internal static class OllamaTestScope
{
    /// <summary>Returns the invocation's filter, with the Ollama exclusions appended only when requested.</summary>
    internal static string Apply(string filter, bool excludeOllamaTests) => excludeOllamaTests
        ? filter + "&FullyQualifiedName!~Ollama"
            + "&FullyQualifiedName!~.BrainSlotChatClientFactoryTests.ExtractOpenAiCompatibleMessageText_"
            + "&FullyQualifiedName!~.IntegrationLaneExecutionContractTests.ScriptedLinuxWorker_"
            + "&FullyQualifiedName!~.IntegrationLaneExecutionBindingTests.ProductionLinuxWorker_"
            + "&FullyQualifiedName!~.IntegrationLaneDetachedWorkerTests.LinuxWorker_ClosesParentPipesAndKeepsLogging"
        : filter;
}
