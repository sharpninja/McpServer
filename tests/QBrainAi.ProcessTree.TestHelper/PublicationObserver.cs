using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace QBrainAi.ProcessTree.TestHelper;

/// <summary>Independent TLS client and durable state reader for the owned publication fixture.</summary>
/// <remarks>2026-11-26 TASK-FEDPH0-003, FR-MCP-178/181, TR-MCP-FEDERATION-005/008, TEST-MCP-226/229.
/// 2026-12-05: FR-MCP-186 ac-FourProvidersResolve; TR-MCP-FEDERATION-013; TEST-MCP-234.
/// Reuse the independent observations in the current provider lane.</remarks>
internal static class PublicationObserver
{
    /// <summary>Sends the exact request to the pinned HTTPS/2 loopback publisher and captures its response.</summary>
    public static async Task<int> RequestAsync(string origin, string caPath, string pin)
    {
        var bearer = await Console.In.ReadLineAsync();
        var body = await Console.In.ReadLineAsync();
        if (bearer?.Length != 32 || body is null ||
            !Uri.TryCreate(origin, UriKind.Absolute, out var endpoint) || endpoint.Host != "127.0.0.1" ||
            endpoint.Scheme != "https" || endpoint.UserInfo.Length != 0 || endpoint.Port < 1024 ||
            endpoint.AbsolutePath != "/" || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            return 2;
        var expectedPin = Convert.FromBase64String(pin);
        using var rootCa = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(caPath));
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, peer, _, errors) =>
            {
                if (peer is null || (errors & (SslPolicyErrors.RemoteCertificateNameMismatch |
                    SslPolicyErrors.RemoteCertificateNotAvailable)) != 0) return false;
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(rootCa);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.DisableCertificateDownloads = true;
                using var key = peer.GetRSAPublicKey();
                return key is not null && chain.Build(peer) && CryptographicOperations.FixedTimeEquals(
                    SHA256.HashData(key.ExportSubjectPublicKeyInfo()), expectedPin);
            }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "/qbrainai/federation/publication/accept"))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"), Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.Authorization = new("Bearer", bearer);
        try
        {
            using var response = await http.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();
            using var document = string.IsNullOrWhiteSpace(content) ? null : JsonDocument.Parse(content);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                status = (int)response.StatusCode, version = response.Version.ToString(), reply = document?.RootElement
            }));
            return 0;
        }
        catch (HttpRequestException error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { connectionLost = true, category = error.HttpRequestError.ToString() }));
            return 0;
        }
    }

    /// <summary>Reads the generation and ordered intent rows through a separate read-only connection.</summary>
    public static int ReadDurable(string root)
    {
        SQLitePCL.Batteries_V2.Init();
        var database = Path.Combine(root, "publication.db");
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT generation FROM control WHERE slot=1";
        var durableGeneration = q.ExecuteScalar();
        q.CommandText = "SELECT requestId,nodeId,projectId,branch,epoch,candidate,expected,state,receiptId,generation,publishedHead FROM intents ORDER BY requestId";
        using var rows = q.ExecuteReader();
        var intents = new List<Dictionary<string,object?>>();
        while (rows.Read())
        {
            var row = new Dictionary<string,object?>(StringComparer.Ordinal);
            for (var i = 0; i < rows.FieldCount; i++)
                row.Add(rows.GetName(i), rows.IsDBNull(i) ? null : rows.GetValue(i));
            intents.Add(row);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { generation = durableGeneration, intents }));
        return 0;
    }
}
