using QBrainAi.Support.Mcp.Models;
using QBrainAi.Support.Mcp.Options;
using QBrainAi.Support.Mcp.Services;
using Microsoft.Extensions.Logging;
using Xunit;

namespace QBrainAi.Support.Mcp.Tests.Services;

/// <summary>TEST-MCP-SESSIONLOGSAN-001: timeout fail-closed coverage for pathological configured redaction rules.</summary>
/// <remarks>
/// Requirement coverage named by a TEST record: TEST-MCP-SESSIONLOGSAN-002 (the injected replace invoker raises the
/// regex timeout deterministically, so the timeout cases no longer depend on the wall clock).
/// <list type="table">
/// <listheader><term>Date</term><description>Requirements; AC; change and reason</description></listheader>
/// <item><term>2026-11-06</term><description>TEST-MCP-SESSIONLOGSAN-002: cites the record whose description names this class, so the description no longer names the test (operator: "Must be fixed.").</description></item>
/// <item><term>2026-11-26</term><description>TR-MCP-SESSIONLOGSAN-002 AC1/AC2, TEST-MCP-SESSIONLOGSAN-002 ac-catalog-DeterministicTimeoutBinding and ac-catalog-StableDefaultInvoker: make the injected timeout the sole timeout source and assert exactly one affected field.</description></item>
/// </list>
/// </remarks>
public sealed class SessionLogSanitizerTimeoutTests
{
    /// <summary>Regex timeouts replace the complete affected string and log only rule ID plus field path.</summary>
    [Fact]
    public void SanitizeString_WhenConfiguredRuleTimesOut_ReturnsTimeoutTokenAndDoesNotLogInput()
    {
        var logger = new CapturingLogger<SessionLogSanitizer>();
        var sanitizer = CreateTimeoutSanitizer(logger);
        var input = new string('a', 20000) + "! password=hunter2";

        var output = sanitizer.SanitizeString(input);

        Assert.Equal("[REDACTED:catastrophic:timeout]", output);
        Assert.DoesNotContain("hunter2", output, StringComparison.Ordinal);
        var message = Assert.Single(logger.Messages);
        Assert.Contains("catastrophic", message, StringComparison.Ordinal);
        Assert.Contains("value", message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", message, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('a', 64), message, StringComparison.Ordinal);
    }

    /// <summary>A timeout in one field does not stop later fields from being sanitized.</summary>
    [Fact]
    public void SanitizeSessionLog_WhenOneFieldTimesOut_ContinuesSanitizingOtherFields()
    {
        var logger = new CapturingLogger<SessionLogSanitizer>();
        var sanitizer = CreateTimeoutSanitizer(logger);
        var session = new UnifiedSessionLogDto
        {
            SourceType = "Codex",
            SessionId = "Codex-20260714T000000Z-timeout",
            Title = new string('a', 20000) + "! password=hunter2",
            Turns =
            [
                new UnifiedRequestEntryDto
                {
                    RequestId = "req-20260714T000000Z-timeout",
                    Response = "password=hunter2",
                },
            ],
        };

        var sanitized = sanitizer.SanitizeSessionLog(session);
        var sanitizedTurn = Assert.Single(sanitized!.Turns ?? []);

        Assert.Equal("[REDACTED:catastrophic:timeout]", sanitized.Title);
        Assert.DoesNotContain("hunter2", sanitizedTurn.Response, StringComparison.Ordinal);
        Assert.Equal("[REDACTED:secret-assignment]", sanitizedTurn.Response);
        var message = Assert.Single(logger.Messages);
        Assert.Contains("catastrophic", message, StringComparison.Ordinal);
        Assert.Contains("title", message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", message, StringComparison.Ordinal);
    }

    /// <summary>Injects a timeout for the selected rule and field while evaluating the other rules deterministically.</summary>
    private static SessionLogSanitizer CreateTimeoutSanitizer(CapturingLogger<SessionLogSanitizer> logger)
    {
        var options = new SessionLogSanitizationOptions
        {
            RegexTimeoutMilliseconds = 100,
            Rules = [new SessionLogRedactionRuleOptions { Id = "catastrophic", Pattern = "fixture-timeout-trigger" }],
        };

        var configuredPattern = options.Rules.Single().Pattern;
        return new SessionLogSanitizer(
            Microsoft.Extensions.Options.Options.Create(options),
            logger,
            (regex, input, evaluator) =>
            {
                if (StringComparer.Ordinal.Equals(regex.ToString(), configuredPattern))
                {
                    return input.Length > 10000
                        ? throw new System.Text.RegularExpressions.RegexMatchTimeoutException()
                        : input;
                }

                return System.Text.RegularExpressions.Regex.Replace(
                    input, regex.ToString(), evaluator, regex.Options,
                    System.Text.RegularExpressions.Regex.InfiniteMatchTimeout);
            });
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull
        {
            return NullScope.Instance;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();

            public void Dispose()
            {
            }
        }
    }
}
