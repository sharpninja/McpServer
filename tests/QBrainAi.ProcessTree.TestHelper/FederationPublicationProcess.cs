using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace QBrainAi.ProcessTree.TestHelper;

/// <summary>Hosts the Phase 0 disposable guarded publisher at the current test candidate.</summary>
/// <remarks>2026-12-05: FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Source: retained TASK-FEDPH0-003 native publication fixture.</remarks>
internal static class FederationPublicationProcess
{
    /// <summary>Starts the local publisher or runs one independent request or ledger read.</summary>
    /// <param name="args">The owned mode, fixture paths, or independent reader inputs.</param>
    /// <returns>The selected process exit code.</returns>
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is ["request", var fixtureOrigin, var fixtureCa, var fixturePin])
            return await PublicationObserver.RequestAsync(fixtureOrigin, fixtureCa, fixturePin);
        if (args is ["read", var dataRoot])
            return PublicationObserver.ReadDurable(dataRoot);
        if (args is not [var root, var dolt, var fault] ||
            fault is not ("None" or "ReplyLost" or "BeforeMove" or "AfterMove" or "AfterReceipt"))
            return 2;
        var authorization = await Console.In.ReadLineAsync();
        if (authorization?.Length != 32) return 2;
        SQLitePCL.Batteries_V2.Init();
        var publisher = new Publisher(root, dolt, authorization, fault);
        publisher.Initialize();
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=Task003 Publication CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-3), DateTimeOffset.UtcNow.AddHours(1));
        using var key = RSA.Create(2048);
        var leafRequest = new CertificateRequest("CN=Task003 Publication Gateway", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        leafRequest.CertificateExtensions.Add(san.Build());
        leafRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        leafRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
        using var issued = leafRequest.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(45), RandomNumberGenerator.GetBytes(16));
        using var leaf = issued.CopyWithPrivateKey(key);
        var localPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var pfx = leaf.Export(X509ContentType.Pkcs12, localPassword);
        using var serverLeaf = X509CertificateLoader.LoadPkcs12(pfx, localPassword, X509KeyStorageFlags.UserKeySet);
        CryptographicOperations.ZeroMemory(pfx);
        var caPath = Path.Combine(root, $"publication-ca-{Environment.ProcessId}.pem");
        await File.WriteAllTextAsync(caPath, ca.ExportCertificatePem());
        var pin = Convert.ToBase64String(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listener =>
        {
            listener.Protocols = HttpProtocols.Http1AndHttp2;
            listener.UseHttps(serverLeaf);
        }));
        await using var app = builder.Build();
        app.MapPost("/qbrainai/federation/publication/accept", (Delegate)publisher.AcceptAsync);
        await app.StartAsync();
        var origin = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        Console.WriteLine(JsonSerializer.Serialize(new { origin, caPath, pin, pid = Environment.ProcessId }));
        using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await Console.In.ReadLineAsync(lifetime.Token);
        await app.StopAsync();
        return 0;
    }
}

/// <summary>Canonical publication input. Node identity is bound to authenticated context.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-003 and FR-MCP-178/TR-MCP-FEDERATION-005/TEST-MCP-226.</remarks>
internal sealed record PublicationRequest(Guid RequestId, Guid ProjectId, string Branch, long HubEpoch,
    string CandidateHead, string ExpectedPublishedHead);

/// <summary>Fixed fixture identities and data, independent of a caller's request.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-003, FR-MCP-185 and TEST-MCP-233.</remarks>
internal sealed record Seed(Guid NodeId, Guid ProjectId, long HubEpoch);

/// <summary>Stable result returned only after the real native ref move and durable receipt.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-003, FR-MCP-181/TR-MCP-FEDERATION-008/TEST-MCP-229.</remarks>
internal sealed record PublicationReceipt(Guid RequestId, long HubEpoch, string PublishedHead, long PublishedGeneration, Guid ReceiptId);

/// <summary>Disposable fenced publisher using real native Dolt refs and separate durable control rows.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-003, FR-MCP-178/181/185, TR-MCP-FEDERATION-005/008/012, TEST-MCP-226/229/233.
/// Fault boundaries are only configured at startup for this owned fixture.
/// 2026-12-05: FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Keep the pinned native CLI independent of host-specific system tool paths.</remarks>
internal sealed class Publisher(string root, string dolt, string authorization, string fault)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private readonly Seed seed = JsonSerializer.Deserialize<Seed>(File.ReadAllText(Path.Combine(root, "seed.json")), Json)!;
    private readonly string database = Path.Combine(root, "publication.db");
    private readonly string publicRepo = Path.Combine(root, "public");
    private int faultUsed;

    /// <summary>Initializes the control ledger and publication generation for the owned repository.</summary>
    public void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS control (slot INTEGER PRIMARY KEY CHECK(slot=1), generation INTEGER NOT NULL);
            INSERT OR IGNORE INTO control VALUES(1, 7);
            CREATE TABLE IF NOT EXISTS intents (
                requestId TEXT PRIMARY KEY, nodeId TEXT NOT NULL, projectId TEXT NOT NULL, branch TEXT NOT NULL,
                epoch INTEGER NOT NULL, candidate TEXT NOT NULL, expected TEXT NOT NULL, state TEXT NOT NULL,
                receiptId TEXT, generation INTEGER, publishedHead TEXT);
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>Checks the authorized request, fences the ref move, and persists one durable receipt.</summary>
    /// <param name="context">The request on the owned TLS publisher.</param>
    /// <returns>The fixture receipt or contract error.</returns>
    public async Task<IResult> AcceptAsync(HttpContext context)
    {
        if (!ValidateReference(context))
            return Error(401, "invalid_token");

        PublicationRequest? input;
        try { input = await context.Request.ReadFromJsonAsync<PublicationRequest>(Json, context.RequestAborted); }
        catch (JsonException) { return Error(400, "invalid_publication"); }
        if (input is null || input.RequestId == Guid.Empty || !IsHash(input.CandidateHead) || !IsHash(input.ExpectedPublishedHead))
            return Error(400, "invalid_publication");
        if (input.ProjectId != seed.ProjectId || input.Branch != "main")
            return Error(403, "unauthorized_project");
        if (input.HubEpoch != seed.HubEpoch)
            return Error(409, "hub_epoch_conflict");

        FileStream fence;
        try { fence = File.Open(Path.Combine(root, "publication.fence"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return Error(409, "publication_in_progress"); }
        using (fence)
        {
            using var connection = Open();
            var prior = ReadIntent(connection, input.RequestId);
            if (prior is not null && prior.Input != input)
                return Error(409, "request_id_conflict");
            if (prior?.Receipt is not null)
                return Results.Ok(prior.Receipt);

            var current = await HeadAsync();
            if (current != input.ExpectedPublishedHead && (prior is null || current != input.CandidateHead))
                return Error(409, "published_head_conflict");

            if (current == input.ExpectedPublishedHead)
            {
                await RunAsync("fetch", "candidate-upload", "main");
                var candidate = await SingleAsync("SELECT DOLT_HASHOF('candidate-upload/main') AS candidate");
                if (candidate != input.CandidateHead)
                    return Error(409, "candidate_conflict");
                var parents = await RowsAsync(
                    $"SELECT parent_hash FROM dolt_commit_ancestors AS OF '{candidate}' WHERE commit_hash='{candidate}' ORDER BY parent_hash");
                if (parents is not [var parent] || parent != current)
                    return Error(409, "candidate_conflict");
                if ((await RowsAsync($"SELECT * FROM DOLT_SCHEMA_DIFF('{current}','{candidate}')")).Length != 0)
                    return Error(409, "candidate_schema_invalid");
                var statement = $"SELECT COUNT(*) AS row_count FROM fixture AS OF '{candidate}' " +
                    "WHERE (id=1 AND val='published') OR (id=2 AND val='branch') OR (id=3 AND val='main')";
                if (await SingleAsync($"SELECT COUNT(*) AS row_count FROM fixture AS OF '{candidate}'") != "3" || await SingleAsync(statement) != "3")
                    return Error(409, "candidate_domain_invalid");
                if (prior is null) InsertIntent(connection, input);
                if (!ValidateReference(context))
                    return Error(401, "invalid_token");
                Fault("BeforeMove", context);
                await RunAsync("merge", "--ff-only", input.CandidateHead);
                if (await HeadAsync() != input.CandidateHead)
                    return Error(500, "publication_ref_uncertain");
                Fault("AfterMove", context);
            }

            var receipt = Complete(connection, input);
            Fault("AfterReceipt", context);
            Fault("ReplyLost", context);
            return Results.Ok(receipt);
        }
    }

    /// <summary>Validates the one in-memory fixture authorization against the request.</summary>
    private bool ValidateReference(HttpContext context)
    {
        var headers = context.Request.Headers;
        var values = headers.Authorization;
        return !headers.ContainsKey("Proxy-Authorization") && values.Count == 1 &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(values[0] ?? ""),
                Encoding.ASCII.GetBytes("Bearer " + authorization));
    }

    /// <summary>Checks canonical native Dolt hash syntax before SQL interpolation.</summary>
    private static bool IsHash(string? value) => value is not null && Regex.IsMatch(value, "^[0-9a-v]{32}$");
    /// <summary>Returns the fixture's HTTP and application status together.</summary>
    private static IResult Error(int code, string applicationCode) => Results.Json(new { code = applicationCode }, statusCode: code);

    /// <summary>Activates the selected one-shot boundary using a real interruption.</summary>
    private void Fault(string boundary, HttpContext context)
    {
        if (fault != boundary || Interlocked.Exchange(ref faultUsed, 1) != 0) return;
        Console.WriteLine(JsonSerializer.Serialize(new { boundary, pid = Environment.ProcessId }));
        Console.Out.Flush();
        if (boundary == "ReplyLost") context.Abort();
        else Environment.Exit(85);
    }

    /// <summary>Opens a fresh connection to the owned durable ledger.</summary>
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA synchronous=FULL;";
        command.ExecuteNonQuery();
        return connection;
    }

    /// <summary>Pairs the original input with the receipt if the operation completed.</summary>
    private sealed record Prior(PublicationRequest Input, PublicationReceipt? Receipt);

    /// <summary>Reads the prior input and completion state by stable request ID.</summary>
    private Prior? ReadIntent(SqliteConnection c, Guid request)
    {
        using var select = c.CreateCommand();
        select.CommandText = "SELECT nodeId,projectId,branch,epoch,candidate,expected,state,receiptId,generation,publishedHead FROM intents WHERE requestId=$id";
        select.Parameters.AddWithValue("$id", request.ToString());
        using var row = select.ExecuteReader();
        if (!row.Read()) return null;
        if (Guid.Parse(row.GetString(0)) != seed.NodeId)
            throw new InvalidOperationException("Stored publication node binding differs.");
        var input = new PublicationRequest(request, Guid.Parse(row.GetString(1)), row.GetString(2),
            row.GetInt64(3), row.GetString(4), row.GetString(5));
        var receipt = row.GetString(6) == "Completed"
            ? new PublicationReceipt(request, input.HubEpoch, row.GetString(9), row.GetInt64(8), Guid.Parse(row.GetString(7)))
            : null;
        return new Prior(input, receipt);
    }

    /// <summary>Persists the request as prepared before attempting the protected ref move.</summary>
    private void InsertIntent(SqliteConnection c, PublicationRequest input)
    {
        using var insert = c.CreateCommand();
        insert.CommandText = """
            INSERT INTO intents(requestId,nodeId,projectId,branch,epoch,candidate,expected,state)
            VALUES($request,$node,$project,$branch,$epoch,$candidate,$expected,'Prepared')
            """;
        insert.Parameters.AddWithValue("$request", input.RequestId.ToString());
        insert.Parameters.AddWithValue("$node", seed.NodeId.ToString());
        insert.Parameters.AddWithValue("$project", input.ProjectId.ToString());
        insert.Parameters.AddWithValue("$branch", input.Branch);
        insert.Parameters.AddWithValue("$epoch", input.HubEpoch);
        insert.Parameters.AddWithValue("$candidate", input.CandidateHead);
        insert.Parameters.AddWithValue("$expected", input.ExpectedPublishedHead);
        if (insert.ExecuteNonQuery() != 1) throw new InvalidOperationException("Intent persistence failed.");
    }

    /// <summary>Commits the durable receipt and its single generation increment together.</summary>
    private static PublicationReceipt Complete(SqliteConnection c, PublicationRequest input)
    {
        using var transaction = c.BeginTransaction();
        using var generation = c.CreateCommand();
        generation.Transaction = transaction;
        generation.CommandText = "UPDATE control SET generation=generation+1 WHERE slot=1 RETURNING generation";
        var next = (long)(generation.ExecuteScalar() ?? throw new InvalidOperationException("No publication generation."));
        var receipt = new PublicationReceipt(input.RequestId, input.HubEpoch, input.CandidateHead, next, Guid.NewGuid());
        using var finish = c.CreateCommand();
        finish.Transaction = transaction;
        finish.CommandText = """
            UPDATE intents SET state='Completed',receiptId=$receipt,generation=$generation,publishedHead=$head
            WHERE requestId=$id AND state='Prepared'
            """;
        finish.Parameters.AddWithValue("$receipt", receipt.ReceiptId.ToString());
        finish.Parameters.AddWithValue("$generation", next);
        finish.Parameters.AddWithValue("$head", receipt.PublishedHead);
        finish.Parameters.AddWithValue("$id", receipt.RequestId.ToString());
        if (finish.ExecuteNonQuery() != 1) throw new InvalidOperationException("Publication receipt persistence failed.");
        transaction.Commit();
        return receipt;
    }

    /// <summary>Reads the protected public ref from the native repository.</summary>
    private Task<string> HeadAsync() => SingleAsync("SELECT DOLT_HASHOF('HEAD') AS head");

    /// <summary>Reads a native SQL scalar and rejects unexpected cardinality.</summary>
    private async Task<string> SingleAsync(string query) =>
        (await RowsAsync(query)).Single();

    /// <summary>Returns the native SQL output rows without the CSV header.</summary>
    private async Task<string[]> RowsAsync(string query) =>
        (await RunAsync("sql", "-r", "csv", "-q", query)).Split(['\r','\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1).ToArray();

    /// <summary>Invokes only the checksum-pinned executable in the owned publication repository.</summary>
    private async Task<string> RunAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo(dolt)
        {
            WorkingDirectory = publicRepo, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("DOLT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(name);
        start.Environment["DOLT_ROOT_PATH"] = Path.Combine(root, "config");
        start.Environment["DOLT_DISABLE_VERSION_CHECKS"] = "true";
        start.Environment["DOLT_DISABLE_EVENT_FLUSH"] = "true";
        start.Environment["DOLT_DISABLE_CHUNK_JOURNAL"] = "true";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Native Dolt process did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); throw; }
        var diagnostic = await error;
        if (process.ExitCode != 0)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { operation = arguments[0], exitCode = process.ExitCode, diagnostic }));
            throw new InvalidOperationException("Native Dolt publication step failed.");
        }
        return await output;
    }
}
