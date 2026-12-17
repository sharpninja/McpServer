using System;
using System.Text.Json;

namespace QBrainAi.Client;

/// <summary>
/// Base exception for all QBrain.AI client HTTP errors. Carries the
/// <see cref="StatusCode"/> from the server response. Derived classes provide
/// semantically typed exceptions for common HTTP status codes.
/// </summary>
/// <seealso cref="McpValidationException"/>
/// <seealso cref="McpUnauthorizedException"/>
/// <seealso cref="McpNotFoundException"/>
/// <seealso cref="McpConflictException"/>
/// <seealso cref="QBrainAiException"/>
public class McpClientException : Exception
{
    /// <summary>HTTP status code returned by the QBrain.AI (e.g. 400, 401, 404, 409, 500).</summary>
    public int StatusCode { get; }

    /// <summary>
    /// Machine-readable envelope <c>code</c> from the server body when present
    /// (for example <c>persistence_error</c> or <c>backend_unavailable</c>).
    /// </summary>
    public string? ErrorCode { get; }

    /// <summary>Envelope <c>retryable</c> from the server body when present.</summary>
    public bool? Retryable { get; }

    /// <summary>Structured diagnostic fields for recognized server errors that expose an operation receipt.</summary>
    /// <remarks>2026-12-16: Preserve FR-MCP-181 ac-IncompatibleSchemaDoesNotApply and FR-MCP-186
    /// ac-DirtyDraftBlocksBinaryUpgrade diagnostics through the typed client and REPL; TEST-MCP-229/234.</remarks>
    public JsonElement? ErrorDetails { get; internal set; }

    /// <summary>
    /// Initializes a new <see cref="McpClientException"/> with the server error
    /// <paramref name="message"/> and <paramref name="statusCode"/>.
    /// </summary>
    /// <param name="message">Error message extracted from the server response body.</param>
    /// <param name="statusCode">HTTP status code from the response.</param>
    public McpClientException(string message, int statusCode)
        : this(message, statusCode, errorCode: null, retryable: null)
    {
    }

    /// <summary>
    /// Initializes a new <see cref="McpClientException"/> with envelope metadata.
    /// </summary>
    /// <param name="message">Error message extracted from the server response body.</param>
    /// <param name="statusCode">HTTP status code from the response.</param>
    /// <param name="errorCode">Optional envelope code from the response body.</param>
    /// <param name="retryable">Optional envelope retryable flag from the response body.</param>
    public McpClientException(string message, int statusCode, string? errorCode, bool? retryable = null)
        : base(message)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        Retryable = retryable;
    }

    /// <summary>
    /// Initializes a new <see cref="McpClientException"/> wrapping an
    /// <paramref name="innerException"/> that caused the failure.
    /// </summary>
    /// <param name="message">Error message extracted from the server response body.</param>
    /// <param name="statusCode">HTTP status code from the response.</param>
    /// <param name="innerException">The underlying exception that triggered this error.</param>
    public McpClientException(string message, int statusCode, Exception innerException)
        : this(message, statusCode, innerException, errorCode: null, retryable: null)
    {
    }

    /// <summary>
    /// Initializes a new <see cref="McpClientException"/> wrapping an
    /// <paramref name="innerException"/> with envelope metadata.
    /// </summary>
    /// <param name="message">Error message extracted from the server response body.</param>
    /// <param name="statusCode">HTTP status code from the response.</param>
    /// <param name="innerException">The underlying exception that triggered this error.</param>
    /// <param name="errorCode">Optional envelope code from the response body.</param>
    /// <param name="retryable">Optional envelope retryable flag from the response body.</param>
    public McpClientException(string message, int statusCode, Exception innerException, string? errorCode, bool? retryable = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        Retryable = retryable;
    }
}

/// <summary>
/// Thrown when the QBrain.AI returns <c>400 Bad Request</c>, typically due to invalid
/// or missing request parameters (e.g. a TODO create request without a required field).
/// </summary>
public sealed class McpValidationException : McpClientException
{
    /// <inheritdoc />
    public McpValidationException(string message)
        : base(message, 400)
    {
    }

    /// <inheritdoc />
    public McpValidationException(string message, string? errorCode, bool? retryable = null)
        : base(message, 400, errorCode, retryable)
    {
    }
}

/// <summary>
/// Thrown when the QBrain.AI returns <c>401 Unauthorized</c>. Usually indicates that
/// the <c>X-Api-Key</c> header is missing, expired, or does not match the workspace token.
/// </summary>
public sealed class McpUnauthorizedException : McpClientException
{
    /// <inheritdoc />
    public McpUnauthorizedException(string message)
        : base(message, 401)
    {
    }

    /// <inheritdoc />
    public McpUnauthorizedException(string message, string? errorCode, bool? retryable = null)
        : base(message, 401, errorCode, retryable)
    {
    }
}

/// <summary>
/// Thrown when the QBrain.AI returns <c>404 Not Found</c> for a specific resource
/// (e.g. a TODO item, workspace, or tool that does not exist).
/// </summary>
public sealed class McpNotFoundException : McpClientException
{
    /// <inheritdoc />
    public McpNotFoundException(string message)
        : base(message, 404)
    {
    }

    /// <inheritdoc />
    public McpNotFoundException(string message, string? errorCode, bool? retryable = null)
        : base(message, 404, errorCode, retryable)
    {
    }
}

/// <summary>
/// Thrown when the QBrain.AI returns <c>409 Conflict</c>, typically when creating a
/// resource with an ID that already exists.
/// </summary>
public sealed class McpConflictException : McpClientException
{
    /// <inheritdoc />
    public McpConflictException(string message)
        : base(message, 409)
    {
    }

    /// <inheritdoc />
    public McpConflictException(string message, string? errorCode, bool? retryable = null)
        : base(message, 409, errorCode, retryable)
    {
    }
}

/// <summary>
/// Thrown when the QBrain.AI returns <c>500 Internal Server Error</c> or any other
/// unexpected HTTP status code not covered by the specific exception types above.
/// </summary>
public sealed class QBrainAiException : McpClientException
{
    /// <inheritdoc />
    public QBrainAiException(string message, int statusCode)
        : base(message, statusCode)
    {
    }

    /// <inheritdoc />
    public QBrainAiException(string message, int statusCode, string? errorCode, bool? retryable = null)
        : base(message, statusCode, errorCode, retryable)
    {
    }
}