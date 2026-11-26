using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using QBrainAi.Support.Mcp.Storage;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;
using QBrainAi.Tests.Shared;
using Xunit;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Checks original McpDbContext metadata and migration inventory through the unmodified provider configurations.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-OriginalProviderMigrationsUnchanged, TR-MCP-FEDERATION-013, TEST-MCP-234.
/// These are metadata/source observations. The separate phase-exit provider upgrade cases remain required.</remarks>
public sealed partial class DoltProviderCompatibilityTests
{
    /// <summary>Checks exact source, Git objects and EF-discovered migration IDs for all three original providers.</summary>
    [Fact]
    public void PreservesOriginalProviderMigrationInventories()
        => Phase0OriginalMigrationContract.AssertIntegrity(
            new Phase0Task002OriginalProviderProbe(TestRepositoryRoot.Resolve(), NativeOutput), Phase0OriginalMigrationFixture.Load());

    /// <summary>Compares the original compiled provider model with the unchanged independently pinned metadata.</summary>
    [Theory]
    [InlineData("sqlite", "1AB40F02B1A18271443870253C61BC1116AE6F5334F6D46E1B265E38B205B51B")]
    [InlineData("postgresql", "F53ACFDA6D9C6382BD0F7C3CFC5EAE2358C3E817EC9BBACD22A9E3F6B02059C2")]
    [InlineData("sqlserver", "1DBD1AC14EAA96F113DBCFBAD8392042A5BFDB4C1AFD505229A5A16209D8B229")]
    public void PreservesOriginalProviderModel(string provider, string lfSha256)
    {
        using var stream = typeof(DoltProviderCompatibilityTests).Assembly.GetManifestResourceStream(
            $"Federation.Phase0.relational-mcp-{provider}-model-r2.json");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var contents = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Equal(lfSha256, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contents))));
        Phase0RelationalModelContract.AssertModel(new Phase0Task002OriginalProviderProbe(TestRepositoryRoot.Resolve(), NativeOutput),
            JsonNode.Parse(contents)!.AsObject());
    }
}

/// <summary>Reads the original provider metadata and migration source trees without opening a backend service.</summary>
/// <remarks>2026-11-26: FR-MCP-186 ac-OriginalProviderMigrationsUnchanged, TR-MCP-FEDERATION-013, TEST-MCP-234.</remarks>
internal sealed class Phase0Task002OriginalProviderProbe(string root, ITestOutputHelper output)
    : IPhase0OriginalMigrationProbe, IPhase0RelationalModelProbe
{
    /// <inheritdoc/>
    public Phase0OriginalMigrationChain Read(string provider)
    {
        using var context = OpenContext(provider);
        var migrations = context.GetService<IMigrationsAssembly>();
        var assemblyName = migrations.Assembly.GetName().Name!;
        var project = "src/" + assemblyName;
        var blobs = ReadGitBlobs(project);
        var files = Directory.EnumerateFiles(Path.Combine(root, project), "*", SearchOption.AllDirectories)
            .Select(path => (FullPath: path, RelativePath: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(path => !path.RelativePath.Split('/').Any(part => part is "bin" or "obj")
                && Path.GetExtension(path.RelativePath) is ".cs" or ".csproj")
            .Select(path => new Phase0MigrationSourcePin(path.RelativePath, blobs.GetValueOrDefault(path.RelativePath) ?? "",
                NormalizedSha256(path.FullPath))).ToArray();
        var ids = migrations.Migrations.Keys.ToArray();
        output.WriteLine($"{provider}: assembly={assemblyName}, files={files.Length}, migrationIds={ids.Length}");
        return new(provider, assemblyName, files, ids);
    }

    /// <inheritdoc/>
    public JsonObject? ReadModel(string provider, string contextType)
    {
        var key = provider switch
        {
            "Microsoft.EntityFrameworkCore.Sqlite" => "sqlite",
            "Npgsql.EntityFrameworkCore.PostgreSQL" => "postgresql",
            "Microsoft.EntityFrameworkCore.SqlServer" => "sqlserver",
            _ => null
        };
        if (key is null || contextType != typeof(McpDbContext).FullName)
            return null;
        using var context = OpenContext(key);
        var model = context.GetService<IDesignTimeModel>().Model;
        var observed = model.GetEntityTypes().Select(entity => Phase0Task002FullModelProbe.DescribeEntity(entity, includeCandidateConversions: false)).ToArray();
        output.WriteLine($"{provider}: entities={observed.Length}, properties={observed.Sum(entity => entity["properties"]!.AsArray().Count)}");
        return new JsonObject
        {
            ["modelKind"] = "Mcp",
            ["provider"] = context.Database.ProviderName,
            ["contextType"] = context.GetType().FullName,
            ["entities"] = new JsonArray(observed.Cast<JsonNode>().ToArray())
        };
    }

    /// <summary>Builds original options without opening any connection or modifying the model.</summary>
    private static McpDbContext OpenContext(string provider)
    {
        var options = new DbContextOptionsBuilder<McpDbContext>();
        _ = provider switch
        {
            "sqlite" => options.UseSqlite("Data Source=:memory:", sqlite => sqlite.MigrationsAssembly("QBrainAi.Storage.SqliteMigrations")),
            "postgresql" => options.UseNpgsql("Host=127.0.0.1;Database=metadata_fixture;Username=fixture",
                postgres => postgres.MigrationsAssembly("QBrainAi.Storage.PostgreSqlMigrations")),
            "sqlserver" => options.UseSqlServer("Server=127.0.0.1;Database=metadata_fixture;Integrated Security=True",
                sqlServer => sqlServer.MigrationsAssembly("QBrainAi.Storage.SqlServerMigrations")),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown original provider.")
        };
        return new McpDbContext(options.Options);
    }

    /// <summary>Reads the Git HEAD object identities from the actual migration project path.</summary>
    private Dictionary<string, string> ReadGitBlobs(string project)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "ls-tree", "-r", "-z", "HEAD", "--", project })
            startInfo.ArgumentList.Add(argument);
        using var git = Process.Start(startInfo) ?? throw new InvalidOperationException("Git migration inventory did not start.");
        var stderr = git.StandardError.ReadToEndAsync();
        var tree = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, stderr.GetAwaiter().GetResult());
        return tree.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry.Split('\t', 2))
            .ToDictionary(entry => entry[1], entry => entry[0].Split(' ', 3)[2], StringComparer.Ordinal);
    }

    /// <summary>Hashes actual UTF-8 worktree bytes with only the approved CRLF-to-LF normalization.</summary>
    private static string NormalizedSha256(string path)
    {
        var content = Encoding.UTF8.GetString(File.ReadAllBytes(path)).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }
}
