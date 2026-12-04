using System.Data.Common;
using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QBrainAi.Support.Mcp.Tests.Federation.Phase0;

namespace QBrainAi.Support.Mcp.EnvironmentIntegrationTests.Federation.Phase0;

/// <summary>Holds the fields parsed from a canonical Task004 B4 generated identity.</summary>
/// <param name="Family">The registered semantic identity family.</param>
/// <param name="Tag">The two-character creator tag.</param>
/// <param name="Sequence">The positive allocator sequence.</param>
/// <remarks>2026-11-24: FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid, TR-MCP-FEDERATION-009,
/// TEST-MCP-230. Exposes parsed fixture fields to the shared grammar assertions.</remarks>
internal readonly record struct Phase0Task004GeneratedIdentity(string Family, string Tag, long Sequence);

/// <summary>Formats, parses, and orders canonical identities for the disposable Task004 B4 fixture.</summary>
/// <remarks>2026-11-24: FR-MCP-182 ac-TwoNodesCreateDistinctIds and ac-LegacyIdsRemainValid, TR-MCP-FEDERATION-009,
/// TEST-MCP-230. Applies the proposed grammar to the explicitly supplied fixture registry without enrolling nodes,
/// allocating identities, or interpreting legacy IDs.</remarks>
internal sealed class Phase0Task004NativeGrammar(IEnumerable<string> families)
{
    private readonly HashSet<string> _families = new(families, StringComparer.Ordinal);

    /// <summary>Formats a generated identity when the family, creator tag and sequence satisfy the grammar.</summary>
    /// <param name="family">The proposed semantic family.</param>
    /// <param name="tag">The proposed creator tag.</param>
    /// <param name="sequence">The proposed positive sequence.</param>
    /// <returns>Canonical generated text, or null when any input is invalid.</returns>
    internal string? Format(string family, string tag, long sequence)
        => _families.Contains(family) && IsTag(tag) && sequence > 0
            ? string.Concat(family, "-", tag, "-", sequence.ToString("D3", CultureInfo.InvariantCulture))
            : null;

    /// <summary>Parses a canonical generated identity in the fixture registry.</summary>
    /// <param name="text">The exact input text.</param>
    /// <returns>Its parsed fields, or null for malformed, unregistered or legacy text.</returns>
    internal Phase0Task004GeneratedIdentity? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        // Families may contain hyphens. Read the tag and decimal sequence from the right.
        var sequenceSeparator = text.LastIndexOf('-');
        if (sequenceSeparator < 4 || text[sequenceSeparator - 3] != '-')
        {
            return null;
        }

        var family = text[..(sequenceSeparator - 3)];
        var tag = text.Substring(sequenceSeparator - 2, 2);
        if (!long.TryParse(text.AsSpan(sequenceSeparator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
            || !string.Equals(text, Format(family, tag, sequence), StringComparison.Ordinal))
        {
            return null;
        }

        return new Phase0Task004GeneratedIdentity(family, tag, sequence);
    }

    /// <summary>Orders one family and creator's identities by numeric sequence.</summary>
    /// <param name="identities">The original generated strings in caller order.</param>
    /// <returns>A separate ordered array, or null when the inputs violate the scoped sort contract.</returns>
    internal IReadOnlyList<string>? Sort(IReadOnlyList<string> identities)
    {
        var entries = new (string Text, long Sequence)[identities.Count];
        Phase0Task004GeneratedIdentity? first = null;
        for (var index = 0; index < entries.Length; index++)
        {
            var text = identities[index];
            if (Parse(text) is not { } parsed)
            {
                return null;
            }

            first ??= parsed;
            if (!string.Equals(first.Value.Family, parsed.Family, StringComparison.Ordinal)
                || !string.Equals(first.Value.Tag, parsed.Tag, StringComparison.Ordinal))
            {
                return null;
            }

            entries[index] = (text, parsed.Sequence);
        }

        return entries.OrderBy(entry => entry.Sequence).Select(entry => entry.Text).ToArray();
    }

    /// <summary>Checks the exact creator tag alphabet and width.</summary>
    /// <param name="tag">The proposed creator tag.</param>
    /// <returns>Whether the input is two uppercase ASCII letters or digits.</returns>
    private static bool IsTag(string tag)
        => tag.Length == 2 && tag.All(character => char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character));
}

/// <summary>Runs the selected B2 writers in a real hosted fixture with versioned and unversioned stores.</summary>
/// <remarks>2026-11-24: TASK-FEDPH0-004; FR-MCP-184 ac-BackgroundWritersDoNotDirtyVersionedBranch;
/// TR-MCP-FEDERATION-011; TEST-MCP-232. Each typed dispatch durably writes its own control table.
/// The Dolt root and lease are reread independently for each dispatch.</remarks>
internal sealed class Phase0Task004OperationalProbe(Phase0Task004NativeStateStore stores) :
    IPhase0OperationalWriterProbe, IDisposable
{
    private const string Project = "writerproject";
    private const string Control = "writercontrol";
    private static readonly IReadOnlyDictionary<string, string> StorageByWriter = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["heartbeat"] = "node_heartbeat",
        ["audit"] = "local_audit",
        ["automatic-session"] = "captured_session",
        ["triage-proposal"] = "triage_proposal",
        ["handoff-result"] = "handoff_result",
        ["consolidation-proposal"] = "consolidation_proposal",
        ["yaml-bootstrap-plan"] = "yaml_bootstrap_plan",
        ["legacy-import-plan"] = "legacy_import_plan"
    };
    private IHost? _host;
    private Task004ControlWriter? _writer;
    private string? _initialHead;

    /// <inheritdoc />
    public void Prepare()
    {
        stores.CreateDoltDatabase(Project);
        using (var project = stores.OpenDolt(Project))
        {
            Phase0Task004NativeStateStore.Execute(project,
                "CREATE TABLE authored_todo (id VARCHAR(32) PRIMARY KEY, title VARCHAR(255) NOT NULL)");
            Phase0Task004NativeStateStore.Execute(project,
                "INSERT INTO authored_todo (id, title) VALUES (@p0, @p1)", "TODO-LA-001", "protected Task004 content");
            Phase0Task004NativeStateStore.Execute(project, "CALL DOLT_COMMIT('-A', '-m', 'Task004 clean project fixture')");
            _initialHead = Scalar(project, "SELECT DOLT_HASHOF('main')");
            Assert.NotNull(_initialHead);
            var committed = Scalar(project, "SELECT DOLT_HASHOF_DB('HEAD')");
            Assert.NotNull(committed);
            Assert.Equal(committed, Scalar(project, "SELECT DOLT_HASHOF_DB('WORKING')"));
            Assert.Equal(committed, Scalar(project, "SELECT DOLT_HASHOF_DB('STAGED')"));
        }

        using (var control = stores.OpenLocal(Control, create: true))
        {
            foreach (var table in StorageByWriter.Values)
            {
                Phase0Task004NativeStateStore.Execute(control,
                    $"CREATE TABLE {table} (id VARCHAR(32) PRIMARY KEY, payload TEXT NOT NULL)");
            }

            Phase0Task004NativeStateStore.Execute(control,
                "CREATE TABLE edit_lease (project_id VARCHAR(32), branch VARCHAR(32), owner VARCHAR(32) NOT NULL, PRIMARY KEY(project_id, branch))");
        }

        var builder = new HostApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(new Task004ControlWriter(stores));
        builder.Services.AddHostedService(services => services.GetRequiredService<Task004ControlWriter>());
        _host = builder.Build();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _host.StartAsync(deadline.Token).GetAwaiter().GetResult();
        _writer = _host.Services.GetRequiredService<Task004ControlWriter>();
    }

    /// <inheritdoc />
    public string? ReadHead()
    {
        using var project = stores.OpenDolt(Project);
        var hash = Scalar(project, "SELECT DOLT_HASHOF('main')");
        return hash is not null && hash == _initialHead ? "C0" : hash;
    }

    /// <inheritdoc />
    public string? ReadWorkingSetFingerprint()
    {
        using var project = stores.OpenDolt(Project);
        var working = Scalar(project, "SELECT DOLT_HASHOF_DB('WORKING')");
        var staged = Scalar(project, "SELECT DOLT_HASHOF_DB('STAGED')");
        Assert.NotNull(working);
        Assert.NotNull(staged);
        return working + "/" + staged;
    }

    /// <inheritdoc />
    public void RunWriter(string id, string kind, string payload)
    {
        var writer = _writer ?? throw new InvalidOperationException("The Task004 writer host is not running.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        writer.WriteAsync(new Phase0OperationalRow(id, kind, payload), deadline.Token).GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public IReadOnlyList<Phase0OperationalRow> ReadOperationalRows()
    {
        using var control = stores.OpenLocal(Control);
        var result = new List<Phase0OperationalRow>();
        foreach (var (kind, table) in StorageByWriter)
        {
            using var command = Phase0Task004NativeStateStore.Command(control, $"SELECT id, payload FROM {table} ORDER BY id");
            using var read = command.ExecuteReader();
            while (read.Read())
            {
                result.Add(new Phase0OperationalRow(read.GetString(0), kind, read.GetString(1)));
            }
        }

        return result;
    }

    /// <inheritdoc />
    public string? ReadEditingLease()
    {
        using var control = stores.OpenLocal(Control);
        using var command = Phase0Task004NativeStateStore.Command(control,
            "SELECT owner FROM edit_lease WHERE project_id = @p0 AND branch = @p1", "Atlas", "main");
        return command.ExecuteScalar() as string;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_host is not { } host)
        {
            return;
        }

        _host = null;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            host.StopAsync(deadline.Token).GetAwaiter().GetResult();
        }
        finally
        {
            host.Dispose();
        }
    }

    /// <summary>Reads a single textual observation from the actual project connection.</summary>
    private static string? Scalar(DbConnection connection, string sql)
    {
        using var command = Phase0Task004NativeStateStore.Command(connection, sql);
        return command.ExecuteScalar() as string;
    }

    /// <summary>Persists fixture commands on its actual background-service dispatch loop.</summary>
    private sealed class Task004ControlWriter(Phase0Task004NativeStateStore stores) : BackgroundService
    {
        private readonly Channel<WriteRequest> _requests = Channel.CreateUnbounded<WriteRequest>(
            new UnboundedChannelOptions { SingleReader = true });

        /// <summary>Waits until the native write has committed or its actual exception is available.</summary>
        internal async Task WriteAsync(Phase0OperationalRow row, CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await _requests.Writer.WriteAsync(new WriteRequest(row, completion), cancellationToken);
            await completion.Task.WaitAsync(cancellationToken);
        }

        /// <inheritdoc />
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var request in _requests.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    using var control = stores.OpenLocal(Control);
                    var table = StorageByWriter[request.Row.Kind];
                    Phase0Task004NativeStateStore.Execute(control, $"INSERT INTO {table} (id, payload) VALUES (@p0, @p1)",
                        request.Row.Id, request.Row.Payload);
                    request.Completed.SetResult();
                }
                catch (Exception failure)
                {
                    request.Completed.SetException(failure);
                }
            }
        }

        /// <summary>Pairs one control write with the completion of its actual durable dispatch.</summary>
        private sealed record WriteRequest(Phase0OperationalRow Row, TaskCompletionSource Completed);
    }
}
