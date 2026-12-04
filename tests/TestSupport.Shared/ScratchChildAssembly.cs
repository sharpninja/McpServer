using System.Text.Json;

namespace QBrainAi.Tests.Shared;

/// <summary>Selects a built executable for the owned integration fixture without searching other build configurations.</summary>
/// <remarks>2026-11-26, FR-MCP-TESTRESOURCE-001 ac-fr-mcp-testresource-001-outputs; checked-in TR-MCP-NUKE-019 AC-6 (historical): use the complete standalone output at the exact SDK artifacts pivot, while retaining runnable traditional outputs.</remarks>
internal static class ScratchChildAssembly
{
    /// <summary>Finds a standalone executable at the current test build's pivot or in a supported traditional layout.</summary>
    /// <param name="repository">The owning test checkout.</param>
    /// <param name="testOutput">The current test assembly's output directory.</param>
    /// <param name="testProject">The current test assembly's project name.</param>
    /// <param name="childProject">The owning child executable project and assembly name.</param>
    /// <param name="hasRuntime">An optional probe for the executable's locally available managed runtime.</param>
    /// <returns>The executable assembly path, or null when the required standalone output is missing or incomplete.</returns>
    internal static string? Resolve(string repository, string testOutput, string testProject, string childProject,
        Func<string, bool>? hasRuntime = null)
    {
        hasRuntime ??= HasStandaloneRuntime;
        var output = new DirectoryInfo(testOutput);
        var projectDirectory = output.Parent;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var assemblyName = childProject + ".dll";
        if (projectDirectory?.Parent is { } artifactBin
            && string.Equals(projectDirectory.Name, testProject, comparison)
            && string.Equals(artifactBin.Name, "bin", comparison))
        {
            var sibling = Path.Combine(artifactBin.FullName, childProject, output.Name, assemblyName);
            return hasRuntime(sibling) ? sibling : null;
        }

        var conventional = Path.Combine(repository, "src", childProject, "bin",
            projectDirectory?.Name ?? "Debug", output.Name, assemblyName);
        if (hasRuntime(conventional))
        {
            return conventional;
        }

        var copied = Path.Combine(output.FullName, assemblyName);
        return hasRuntime(copied) ? copied : null;
    }

    /// <summary>Checks the executable, its required manifests and every managed runtime asset listed for the current target.</summary>
    /// <param name="assemblyPath">The executable assembly file to check.</param>
    /// <returns>Whether the framework-dependent output can be selected for a standalone launch.</returns>
    private static bool HasStandaloneRuntime(string assemblyPath)
    {
        var dependencies = Path.ChangeExtension(assemblyPath, ".deps.json");
        if (!File.Exists(assemblyPath) || !File.Exists(dependencies)
            || !File.Exists(Path.ChangeExtension(assemblyPath, ".runtimeconfig.json")))
        {
            return false;
        }

        using var stream = File.OpenRead(dependencies);
        using var manifest = JsonDocument.Parse(stream);
        var root = manifest.RootElement;
        if (!root.TryGetProperty("runtimeTarget", out var runtimeTarget)
            || !runtimeTarget.TryGetProperty("name", out var name)
            || name.GetString() is not { } targetName
            || !root.TryGetProperty("targets", out var targets)
            || !targets.TryGetProperty(targetName, out var target))
        {
            return false;
        }

        var directory = Path.GetDirectoryName(assemblyPath)!;
        foreach (var library in target.EnumerateObject())
        {
            if (!library.Value.TryGetProperty("runtime", out var assets))
            {
                continue;
            }

            foreach (var asset in assets.EnumerateObject())
            {
                if (asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    && !File.Exists(Path.Combine(directory, Path.GetFileName(asset.Name))))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
