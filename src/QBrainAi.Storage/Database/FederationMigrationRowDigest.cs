using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace QBrainAi.Support.Mcp.Storage.Database;

/// <summary>Approved canonical value types for relational seed and recovery projections.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
internal enum FederationMigrationValueKind
{
    /// <summary>Exact Unicode text.</summary>
    Text,
    /// <summary>Exact binary bytes.</summary>
    Bytes,
    /// <summary>One boolean value.</summary>
    Boolean,
    /// <summary>Signed 32-bit integer.</summary>
    Int32,
    /// <summary>Signed 64-bit integer.</summary>
    Int64,
    /// <summary>IEEE-754 double.</summary>
    Double,
    /// <summary>Exact decimal value and scale.</summary>
    Decimal,
    /// <summary>UTC timestamp at its original precision.</summary>
    UtcInstant,
}

/// <summary>Canonical typed digests for provider-independent migration inventory.</summary>
/// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip and ac-FailedVerifyCannotCutover;
/// TR-MCP-FEDERATION-014; TEST-MCP-235. Preserve NULL, value type, exact UTF-8, decimal scale,
/// UTC precision and binary values before comparing providers.</remarks>
internal static class FederationMigrationRowDigest
{
    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Computes the canonical digest of one ordered logical row.</summary>
    /// <param name="schemaIdentity">Versioned identity of the exact ordered logical projection.</param>
    /// <param name="values">Columns in the approved projection order with provider conversions already applied.</param>
    /// <returns>Uppercase SHA-256 of the length-framed typed values.</returns>
    /// <exception cref="InvalidOperationException">A value has no lossless canonical mapping.</exception>
    internal static string HashRow(string schemaIdentity, IEnumerable<object?> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaIdentity);
        ArgumentNullException.ThrowIfNull(values);
        if (schemaIdentity.Contains('|', StringComparison.Ordinal))
            throw new ArgumentException("The canonical row schema identity cannot contain a delimiter.", nameof(schemaIdentity));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(s_utf8.GetBytes(schemaIdentity));
        foreach (var value in values)
        {
            hash.AppendData("|"u8);
            hash.AppendData(s_utf8.GetBytes(EncodeValue(value)));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Decodes the native provider value under the reviewed canonical column type.</summary>
    /// <param name="value">Native value from the data reader.</param>
    /// <param name="column">Physical column and logical type selected by the approved projection.</param>
    /// <param name="provider">Provider that read the physical value.</param>
    /// <returns>Logical value without loss of content, scale or precision.</returns>
    /// <exception cref="InvalidOperationException">The physical value cannot be represented losslessly.</exception>
    /// <remarks>2026-12-08: FR-MCP-187 ac-ThreeSourceProviderRoundTrip; TR-MCP-FEDERATION-014; TEST-MCP-235.</remarks>
    internal static object? ReadProviderValue(
        object value, FederationMigrationColumn column, McpDatabaseProviderKind provider)
    {
        if (value is DBNull)
            return null;

        return (column.ValueKind, value) switch
        {
            (FederationMigrationValueKind.Text, string text) => text,
            (FederationMigrationValueKind.Bytes, byte[] bytes) => bytes,
            (FederationMigrationValueKind.Boolean, bool boolean) => boolean,
            (FederationMigrationValueKind.Boolean, long boolean) when
                provider is McpDatabaseProviderKind.Sqlite or McpDatabaseProviderKind.Dolt && boolean is 0 or 1 => boolean == 1,
            (FederationMigrationValueKind.Int32, int number) => number,
            (FederationMigrationValueKind.Int32, long number) when number is >= int.MinValue and <= int.MaxValue => (int)number,
            (FederationMigrationValueKind.Int64, long number) => number,
            (FederationMigrationValueKind.Double, double wide) => wide,
            (FederationMigrationValueKind.Decimal, decimal amount) => amount,
            (FederationMigrationValueKind.Decimal, string text) when provider == McpDatabaseProviderKind.Sqlite &&
                decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) &&
                string.Equals(amount.ToString("G", CultureInfo.InvariantCulture), text, StringComparison.Ordinal) => amount,
            (FederationMigrationValueKind.UtcInstant, DateTimeOffset instant) => instant.ToUniversalTime(),
            (FederationMigrationValueKind.UtcInstant, DateTime date) when date.Kind != DateTimeKind.Local =>
                new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc)),
            (FederationMigrationValueKind.UtcInstant, string text) when provider == McpDatabaseProviderKind.Dolt &&
                DateTimeOffset.TryParseExact(text, ["O", "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"], CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant) => instant,
            (FederationMigrationValueKind.UtcInstant, string text) when provider == McpDatabaseProviderKind.Sqlite &&
                DateTimeOffset.TryParseExact(text, s_sqliteUtcFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var instant) => instant,
            _ => throw new InvalidOperationException($"Migration column '{column.Name}' cannot be read as {column.ValueKind}."),
        };
    }

    private static readonly string[] s_sqliteUtcFormats =
    [
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz",
        "O",
    ];

    /// <summary>Computes one order-independent digest retaining the multiplicity of every logical row.</summary>
    /// <param name="rowHashes">The observed typed row hashes for one project and table.</param>
    /// <returns>Uppercase SHA-256 of all row digests in canonical order.</returns>
    internal static string HashTable(IEnumerable<string> rowHashes)
    {
        ArgumentNullException.ThrowIfNull(rowHashes);

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData("qbrain-migration-table-v1"u8);
        foreach (var hash in rowHashes.Order(StringComparer.Ordinal))
        {
            if (hash.Length != 64)
                throw new ArgumentException("Each row digest must be a SHA-256 hex value.", nameof(rowHashes));

            digest.AppendData(Convert.FromHexString(hash));
        }

        return Convert.ToHexString(digest.GetHashAndReset());
    }

    private static string EncodeValue(object? value) =>
        value switch
        {
            null or DBNull => "null",
            string text => FormattableString.Invariant($"text:{s_utf8.GetByteCount(text)}:{text}"),
            byte[] bytes => "bytes:" + Convert.ToBase64String(bytes),
            bool boolean => boolean ? "bool:1" : "bool:0",
            sbyte or short or int or long or byte or ushort or uint =>
                FormattableString.Invariant($"int:{Convert.ToInt64(value, CultureInfo.InvariantCulture)}"),
            ulong unsigned => FormattableString.Invariant($"uint:{unsigned}"),
            decimal amount => "decimal:" + amount.ToString("G", CultureInfo.InvariantCulture),
            DateTimeOffset instant => FormattableString.Invariant($"utc-ticks:{instant.UtcTicks}"),
            DateTime date when date.Kind != DateTimeKind.Local => FormattableString.Invariant($"utc-ticks:{date.Ticks}"),
            DateOnly day => FormattableString.Invariant($"date:{day.DayNumber}"),
            TimeOnly time => FormattableString.Invariant($"time-ticks:{time.Ticks}"),
            TimeSpan duration => FormattableString.Invariant($"duration-ticks:{duration.Ticks}"),
            Guid guid => "guid:" + guid.ToString("D"),
            float single => FormattableString.Invariant($"float-bits:{BitConverter.SingleToInt32Bits(single):X8}"),
            double wide => FormattableString.Invariant($"double-bits:{BitConverter.DoubleToInt64Bits(wide):X16}"),
            _ => throw new InvalidOperationException($"Unsupported migration column type '{value.GetType().Name}'."),
        };
}
