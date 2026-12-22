namespace PrismRag.Platform.Contracts;

/// <summary>
/// A workspace's own OTLP endpoint (FR-ADM-009), as the API shows it: where its generative-AI spans are forwarded, and the
/// names of the headers sent with them, whose values are never shown.
/// </summary>
/// <param name="Endpoint">The address as it was given: an OTLP base address or the full address of its traces.</param>
/// <param name="TracesEndpoint">The address the spans are posted to (OTLP over HTTP with protobuf).</param>
/// <param name="Headers">The headers, by name, each value replaced with <see cref="TraceExportHeaders.Mask"/>.</param>
/// <param name="UpdatedAt">When it was last set.</param>
public sealed record TraceExportResponse(string Endpoint, string TracesEndpoint, IReadOnlyDictionary<string, string> Headers, DateTimeOffset UpdatedAt);

/// <summary>Sets a workspace's own OTLP endpoint.</summary>
/// <param name="Endpoint">An <c>https</c> address: an OTLP base address, to which <c>/v1/traces</c> is added, or the full address of its traces.</param>
/// <param name="Headers">
/// The headers sent with every export, such as the receiving service's key; stored as secrets. Null keeps the headers set
/// before; a value of <see cref="TraceExportHeaders.Mask"/> keeps that header's value.
/// </param>
public sealed record SetTraceExportRequest(string Endpoint, IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>What the test of a workspace's endpoint found.</summary>
/// <param name="Reachable">True when the endpoint accepted an empty export with the headers.</param>
/// <param name="Status">The HTTP status it answered with, when it answered.</param>
/// <param name="Error">Why the test failed, when it failed.</param>
public sealed record TraceExportTestResponse(bool Reachable, int? Status, string? Error);

/// <summary>The headers of a trace export.</summary>
public static class TraceExportHeaders
{
    /// <summary>What a header's value is shown as; given back in a request, it keeps the stored value.</summary>
    public const string Mask = "********";

    /// <summary>The most headers an export sends.</summary>
    public const int MaximumCount = 20;
}

/// <summary>The stable codes of the trace export's errors.</summary>
public static class TraceExportErrorCodes
{
    /// <summary>The workspace has no endpoint.</summary>
    public const string NotFound = "trace_export.not_found";

    /// <summary>The endpoint or a header is not valid.</summary>
    public const string Invalid = "trace_export.invalid";

    /// <summary>The path names another workspace than the one the request acts in.</summary>
    public const string WorkspaceMismatch = "trace_export.workspace_mismatch";
}
