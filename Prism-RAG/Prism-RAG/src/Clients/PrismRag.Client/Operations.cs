using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Client;

/// <summary>How <see cref="DatasetOperations.UploadAsync(string, Stream, string, UploadOptions?, CancellationToken)"/> sends a file.</summary>
public sealed class UploadOptions
{
    /// <summary>Whether the new document is parsed at once.</summary>
    public bool AutoParse { get; init; }

    /// <summary>The size of each part in bytes; 8 MiB, or the deployment's largest part when that is smaller, when not given.</summary>
    public long? PartSize { get; init; }

    /// <summary>How many times one part is sent before the upload stops with an <see cref="UploadInterruptedException"/>; 3 by default.</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>
    /// The session of an earlier upload of the same file to carry on with, such as one a process that stopped began:
    /// the parts the deployment holds already are read from the file but not sent again.
    /// </summary>
    public Guid? UploadId { get; init; }
}

/// <summary>How <see cref="DocumentOperations.WaitForIngestionAsync"/> waits.</summary>
public sealed class IngestionWaitOptions
{
    /// <summary>The time between two looks at the document; one second by default.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long to wait before giving up with a <see cref="TimeoutException"/>; until cancelled when not given.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>The clock the wait is measured with; the system's when not given.</summary>
    public TimeProvider? TimeProvider { get; init; }
}

/// <summary>The ingestion of a document ended without success: it failed, or was cancelled.</summary>
public sealed class IngestionFailedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public IngestionFailedException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What happened.</param>
    public IngestionFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="innerException">The cause.</param>
    public IngestionFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a document and the run that ended it.</summary>
    /// <param name="document">The document as it was last read.</param>
    /// <param name="run">The document's last ingestion run that failed, when there is one.</param>
    public IngestionFailedException(DocumentDto document, IngestionRunDto? run)
        : base(MessageOf(document, run))
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
        Run = run;
    }

    /// <summary>The document as it was last read, with its status (<c>failed</c> or <c>cancelled</c>).</summary>
    public DocumentDto? Document { get; }

    /// <summary>The run that failed, with its stage and error, when the deployment still lists it.</summary>
    public IngestionRunDto? Run { get; }

    /// <summary>Why the run failed, as the run says it.</summary>
    public string? Error => Run?.Error;

    private static string MessageOf(DocumentDto document, IngestionRunDto? run)
    {
        ArgumentNullException.ThrowIfNull(document);
        var reason = run?.Error is { Length: > 0 } error ? $": {error}" : ".";
        var stage = run?.Stage is { Length: > 0 } at ? $" at {at}" : string.Empty;
        return $"The ingestion of {document.Name} ({document.Id}) ended {document.Status}{stage}{reason}";
    }
}

/// <summary>
/// An upload stopped at a part that could not be sent. The session stays until it expires: upload the same file again
/// with <see cref="UploadOptions.UploadId"/> set to <see cref="UploadId"/>, and only the parts the deployment lacks are sent.
/// </summary>
public sealed class UploadInterruptedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public UploadInterruptedException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What happened.</param>
    public UploadInterruptedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="innerException">The cause.</param>
    public UploadInterruptedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for the session and the part that could not be sent.</summary>
    /// <param name="uploadId">The upload session, to resume.</param>
    /// <param name="partNumber">The part that could not be sent.</param>
    /// <param name="innerException">The last failure.</param>
    public UploadInterruptedException(Guid uploadId, int partNumber, Exception innerException)
        : base($"The upload {uploadId} stopped at part {partNumber}; upload the file again with this upload id to resume it.", innerException)
    {
        UploadId = uploadId;
        PartNumber = partNumber;
    }

    /// <summary>The upload session, to pass as <see cref="UploadOptions.UploadId"/>.</summary>
    public Guid UploadId { get; }

    /// <summary>The part that could not be sent.</summary>
    public int PartNumber { get; }
}

/// <summary>Datasets beyond the generated API: a file sent in parts that resumes after a failed part.</summary>
public sealed class DatasetOperations
{
    /// <summary>The part size when none is given.</summary>
    public const long DefaultPartSize = 8L * 1024 * 1024;

    private readonly PrismRagClient _client;

    internal DatasetOperations(PrismRagClient client) => _client = client;

    /// <summary>Uploads a file to a dataset through a resumable upload session.</summary>
    /// <param name="datasetId">The dataset.</param>
    /// <param name="path">The file.</param>
    /// <param name="options">The part size, the retries and whether to parse at once.</param>
    /// <param name="cancellationToken">Stops the upload; the session stays until it expires, and can be resumed.</param>
    /// <returns>The new document.</returns>
    public async Task<DocumentDto> UploadFileAsync(string datasetId, string path, UploadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = File.OpenRead(path);
        await using (file.ConfigureAwait(false))
        {
            return await UploadAsync(datasetId, file, Path.GetFileName(path), options, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Uploads the content of a stream to a dataset in parts (design document 07, section 1.5). A part that fails is
    /// sent again, after the session is read to see whether it arrived, up to <see cref="UploadOptions.MaxAttempts"/>
    /// times; the parts that arrived are never sent twice. The whole content's SHA-256 is computed on the way and checked
    /// by the deployment when the parts are put together.
    /// </summary>
    /// <param name="datasetId">The dataset.</param>
    /// <param name="content">The file's content, read once from its current position.</param>
    /// <param name="fileName">The file's name, which decides whether its type is allowed.</param>
    /// <param name="options">The part size, the retries, the session to resume and whether to parse at once.</param>
    /// <param name="cancellationToken">Stops the upload; the session stays until it expires, and can be resumed.</param>
    /// <returns>The new document.</returns>
    public async Task<DocumentDto> UploadAsync(string datasetId, Stream content, string fileName, UploadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datasetId);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        options ??= new UploadOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxAttempts, 1);
        var uploads = _client.V1.Datasets[datasetId].Uploads;
        var session = options.UploadId is { } resumed
            ? await uploads[resumed].GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)
            : await uploads.PostAsync(new CreateUploadRequest { FileName = fileName, Size = content.CanSeek ? content.Length - content.Position : null }, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (session?.Id is not { } uploadId)
        {
            throw new InvalidOperationException("The deployment answered without an upload session.");
        }

        var largest = session.MaxPartBytes is > 0 and var max ? max : DefaultPartSize;
        var partSize = (int)Math.Min(Math.Min(options.PartSize ?? DefaultPartSize, largest), Array.MaxLength);
        ArgumentOutOfRangeException.ThrowIfLessThan(partSize, 1);
        var received = Received(session);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[partSize];
        for (var number = 1; ; number++)
        {
            var read = await content.ReadAtLeastAsync(buffer, partSize, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            if (read == 0 && number > 1)
            {
                break;
            }

            hash.AppendData(buffer, 0, read);
            if (received.GetValueOrDefault(number) != read)
            {
                received = await SendPartAsync(datasetId, uploadId, number, buffer, read, options.MaxAttempts, cancellationToken).ConfigureAwait(false);
            }

            if (read < partSize)
            {
                break;
            }
        }

        var document = await uploads[uploadId].Complete.PostAsync(
            new CompleteUploadRequest { Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset()), AutoParse = options.AutoParse },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return document ?? throw new InvalidOperationException("The deployment answered without the new document.");
    }

    private static Dictionary<int, long> Received(UploadSessionDto session) =>
        (session.Parts ?? []).Where(part => part.Number is not null).ToDictionary(part => part.Number!.Value, part => part.Size ?? -1);

    // Sends one part; after a failure that may have left it stored, the session says whether it arrived before it is sent again.
    private async Task<Dictionary<int, long>> SendPartAsync(string datasetId, Guid uploadId, int number, byte[] buffer, int length, int attempts, CancellationToken cancellationToken)
    {
        var upload = _client.V1.Datasets[datasetId].Uploads[uploadId];
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var part = new MemoryStream(buffer, 0, length, writable: false);
                var session = await upload.Parts[number].PutAsync(part, cancellationToken: cancellationToken).ConfigureAwait(false);
                return session is null ? [] : Received(session);
            }
            catch (Exception failure) when (attempt < attempts && Transient(failure) && !cancellationToken.IsCancellationRequested)
            {
                var session = await upload.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                var received = session is null ? [] : Received(session);
                if (received.GetValueOrDefault(number) == length)
                {
                    return received;
                }
            }
            catch (Exception failure) when (Transient(failure) && !cancellationToken.IsCancellationRequested)
            {
                throw new UploadInterruptedException(uploadId, number, failure);
            }
        }
    }

    private static bool Transient(Exception failure) => failure switch
    {
        HttpRequestException or IOException => true,
        TaskCanceledException => true,
        Problem problem => problem.ResponseStatusCode is >= 500 or 408 or 429,
        _ => false,
    };
}

/// <summary>Documents beyond the generated API: waiting for an ingestion to end.</summary>
public sealed class DocumentOperations
{
    private static readonly string[] _finished = ["succeeded", "failed", "cancelled"];

    private readonly PrismRagClient _client;

    internal DocumentOperations(PrismRagClient client) => _client = client;

    /// <summary>
    /// Waits until a document's ingestion ends, reading the document at each interval. Answers the document when it
    /// succeeded; throws an <see cref="IngestionFailedException"/> with the failed run's stage and error when it failed or
    /// was cancelled, and a <see cref="TimeoutException"/> when the timeout passes first.
    /// </summary>
    /// <param name="datasetId">The document's dataset.</param>
    /// <param name="documentId">The document.</param>
    /// <param name="options">The interval, the timeout and the clock.</param>
    /// <param name="cancellationToken">Stops waiting; the ingestion goes on.</param>
    /// <returns>The document, ingested.</returns>
    public async Task<DocumentDto> WaitForIngestionAsync(string datasetId, string documentId, IngestionWaitOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datasetId);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        options ??= new IngestionWaitOptions();
        var clock = options.TimeProvider ?? TimeProvider.System;
        var until = options.Timeout is { } timeout ? clock.GetUtcNow() + timeout : (DateTimeOffset?)null;
        var dataset = _client.V1.Datasets[datasetId];
        while (true)
        {
            var document = await dataset.Documents[documentId].GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The deployment answered without the document {documentId}.");
            if (Array.IndexOf(_finished, document.Status) >= 0)
            {
                if (document.Status == "succeeded")
                {
                    return document;
                }

                var runs = await dataset.IngestionRuns.GetAsync(request => request.QueryParameters.Limit = 200, cancellationToken).ConfigureAwait(false);
                var run = (runs?.Items ?? [])
                    .Where(item => item.DocumentId == documentId && item.Status == document.Status)
                    .OrderByDescending(item => item.CreatedAt)
                    .FirstOrDefault();
                throw new IngestionFailedException(document, run);
            }

            if (until is { } deadline && clock.GetUtcNow() >= deadline)
            {
                throw new TimeoutException($"The ingestion of {document.Name} ({documentId}) had not ended after {options.Timeout}; it is {document.Status}.");
            }

            await Task.Delay(options.PollInterval, clock, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Chat assistants beyond the generated API: a question asked with its answer streamed as typed events.</summary>
public sealed class AssistantOperations
{
    private readonly PrismRagClient _client;

    internal AssistantOperations(PrismRagClient client) => _client = client;

    /// <summary>Asks an assistant a question in a new conversation and streams the answer.</summary>
    /// <param name="assistantId">The assistant.</param>
    /// <param name="question">The question.</param>
    /// <param name="cancellationToken">Stops reading; ask the deployment to cancel the completion to stop the answer.</param>
    /// <returns>The events of the answer, from <see cref="AssistantEventKind.Started"/> to <see cref="AssistantEventKind.Completed"/> or <see cref="AssistantEventKind.Error"/>.</returns>
    public IAsyncEnumerable<AssistantEvent> AskAsync(string assistantId, string question, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        return CompleteAsync(assistantId, new CompletionRequest { Question = question }, cancellationToken);
    }

    /// <summary>
    /// Asks an assistant with every setting of a completion request, such as the conversation to continue or the
    /// agentic mode, and streams the answer (product document 05, section 4.1).
    /// </summary>
    /// <param name="assistantId">The assistant.</param>
    /// <param name="request">The request; it is always streamed.</param>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <returns>The events of the answer.</returns>
    public async IAsyncEnumerable<AssistantEvent> CompleteAsync(string assistantId, CompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assistantId);
        ArgumentNullException.ThrowIfNull(request);
        request.Stream = true;
        await foreach (var item in _client.PostEventsAsync($"api/v1/assistants/{Uri.EscapeDataString(assistantId)}/completions", request, cancellationToken).ConfigureAwait(false))
        {
            yield return AssistantEvent.From(item);
        }
    }
}

/// <summary>Agents beyond the generated API: a run started with its events streamed as typed events.</summary>
public sealed class AgentOperations
{
    private readonly PrismRagClient _client;

    internal AgentOperations(PrismRagClient client) => _client = client;

    /// <summary>Runs an agent's published version with a query and streams the run.</summary>
    /// <param name="agentId">The agent.</param>
    /// <param name="query">The query, which the agent's Begin node receives.</param>
    /// <param name="cancellationToken">Stops reading; the run goes on, and can be cancelled through the API.</param>
    /// <returns>The events of the run, until it completes, fails, is cancelled or waits for a person.</returns>
    public IAsyncEnumerable<AgentRunEvent> RunAsync(string agentId, string query, CancellationToken cancellationToken = default) =>
        StartRunAsync(agentId, new StartRunRequest { Query = query }, cancellationToken);

    /// <summary>Runs an agent with every setting of a run request, such as the session or the Begin form's values, and streams the run (product document 05, section 4.2).</summary>
    /// <param name="agentId">The agent.</param>
    /// <param name="request">The request; it is always streamed.</param>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <returns>The events of the run.</returns>
    public async IAsyncEnumerable<AgentRunEvent> StartRunAsync(string agentId, StartRunRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(request);
        request.Stream = true;
        await foreach (var item in _client.PostEventsAsync($"api/v1/agents/{Uri.EscapeDataString(agentId)}/runs", request, cancellationToken).ConfigureAwait(false))
        {
            yield return AgentRunEvent.From(item);
        }
    }
}

/// <summary>What an event of a streamed answer is (product document 05, section 4.1).</summary>
public enum AssistantEventKind
{
    /// <summary>An event this version of the client does not know; read its <see cref="AssistantEvent.Name"/> and data.</summary>
    Other,

    /// <summary><c>message.started</c>: the conversation, the message, the mode and the effort.</summary>
    Started,

    /// <summary><c>retrieval.completed</c>: the query used and the counts.</summary>
    Retrieval,

    /// <summary><c>progress</c>: a step of the agentic mode, for a person.</summary>
    Progress,

    /// <summary><c>reasoning.delta</c>: more of the model's reasoning.</summary>
    Reasoning,

    /// <summary><c>content.delta</c>: more of the answer.</summary>
    Content,

    /// <summary><c>citations</c>: the sources of the answer's sentences.</summary>
    Citations,

    /// <summary><c>usage</c>: the tokens the answer used.</summary>
    Usage,

    /// <summary><c>message.completed</c>: the finish reason, the whole message and its references.</summary>
    Completed,

    /// <summary><c>error</c>: the answer failed; <see cref="AssistantEvent.Code"/> and <see cref="AssistantEvent.Detail"/> say why.</summary>
    Error,
}

/// <summary>One event of a streamed answer: its kind, its name and its data.</summary>
public sealed class AssistantEvent
{
    private AssistantEvent(AssistantEventKind kind, string name, string? id, JsonElement data)
    {
        Kind = kind;
        Name = name;
        Id = id;
        Data = data;
    }

    /// <summary>What the event is.</summary>
    public AssistantEventKind Kind { get; }

    /// <summary>The event's name in the stream, such as <c>content.delta</c>.</summary>
    public string Name { get; }

    /// <summary>The event's id in the stream.</summary>
    public string? Id { get; }

    /// <summary>The event's data, as the deployment sent it.</summary>
    public JsonElement Data { get; }

    /// <summary>The text of a <see cref="AssistantEventKind.Content"/>, <see cref="AssistantEventKind.Reasoning"/> or <see cref="AssistantEventKind.Progress"/> event.</summary>
    public string? Text => Property("text") ?? Property("note");

    /// <summary>The conversation the answer belongs to.</summary>
    public string? Conversation => Property("conversation");

    /// <summary>The answer's message.</summary>
    public string? Message => Property("message");

    /// <summary>Why the answer ended, on <see cref="AssistantEventKind.Completed"/>.</summary>
    public string? FinishReason => Property("finishReason");

    /// <summary>The stable code of an <see cref="AssistantEventKind.Error"/>.</summary>
    public string? Code => Property("code");

    /// <summary>The description of an <see cref="AssistantEventKind.Error"/>.</summary>
    public string? Detail => Property("detail");

    /// <summary>Reads an event of the stream.</summary>
    /// <param name="item">The server-sent event.</param>
    /// <returns>The typed event.</returns>
    public static AssistantEvent From(ServerEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var kind = item.Event switch
        {
            "message.started" => AssistantEventKind.Started,
            "retrieval.completed" => AssistantEventKind.Retrieval,
            "progress" => AssistantEventKind.Progress,
            "reasoning.delta" => AssistantEventKind.Reasoning,
            "content.delta" => AssistantEventKind.Content,
            "citations" => AssistantEventKind.Citations,
            "usage" => AssistantEventKind.Usage,
            "message.completed" => AssistantEventKind.Completed,
            "error" => AssistantEventKind.Error,
            _ => AssistantEventKind.Other,
        };
        return new AssistantEvent(kind, item.Event, item.Id, EventData.Parse(item.Data));
    }

    private string? Property(string name) => EventData.Text(Data, name);
}

/// <summary>What an event of a streamed agent run is (product document 05, section 4.2).</summary>
public enum AgentRunEventKind
{
    /// <summary>An event this version of the client does not know; read its <see cref="AgentRunEvent.Name"/> and data.</summary>
    Other,

    /// <summary><c>run.started</c>.</summary>
    RunStarted,

    /// <summary><c>node.started</c>.</summary>
    NodeStarted,

    /// <summary><c>node.completed</c>.</summary>
    NodeCompleted,

    /// <summary><c>node.failed</c>.</summary>
    NodeFailed,

    /// <summary><c>content.delta</c>: more of a node's text.</summary>
    Content,

    /// <summary><c>reasoning.delta</c>: more of a node's reasoning.</summary>
    Reasoning,

    /// <summary><c>tool.started</c>.</summary>
    ToolStarted,

    /// <summary><c>tool.completed</c>.</summary>
    ToolCompleted,

    /// <summary><c>input.requested</c>: the run waits for a person's answer.</summary>
    InputRequested,

    /// <summary><c>approval.requested</c>: the run waits for a person to approve a tool call.</summary>
    ApprovalRequested,

    /// <summary><c>attachment</c>: a file the run made.</summary>
    Attachment,

    /// <summary><c>run.suspended</c>: the run waits, and its stream ends.</summary>
    Suspended,

    /// <summary><c>run.completed</c>: the run's outputs and usage.</summary>
    Completed,

    /// <summary><c>run.failed</c>: the run's error.</summary>
    Failed,

    /// <summary><c>run.cancelled</c>.</summary>
    Cancelled,
}

/// <summary>One event of a streamed agent run: its kind, the run, the node and the event's own data.</summary>
public sealed class AgentRunEvent
{
    private AgentRunEvent(AgentRunEventKind kind, string name, string? id, JsonElement envelope)
    {
        Kind = kind;
        Name = name;
        Id = id;
        Envelope = envelope;
    }

    /// <summary>What the event is.</summary>
    public AgentRunEventKind Kind { get; }

    /// <summary>The event's name in the stream, such as <c>node.completed</c>.</summary>
    public string Name { get; }

    /// <summary>The event's id in the stream, its sequence number in the run.</summary>
    public string? Id { get; }

    /// <summary>The whole event as the deployment sent it: the run, the sequence, the time, the type, the node and the data.</summary>
    public JsonElement Envelope { get; }

    /// <summary>The event's own data, such as a node's outputs summary or a run's error.</summary>
    public JsonElement Data => Envelope.ValueKind == JsonValueKind.Object && Envelope.TryGetProperty("data", out var data) ? data : default;

    /// <summary>The run.</summary>
    public string? RunId => EventData.Text(Envelope, "run");

    /// <summary>The node the event is about, when it is about one.</summary>
    public string? NodeId => EventData.Text(Envelope, "nodeId");

    /// <summary>The text of a <see cref="AgentRunEventKind.Content"/> or <see cref="AgentRunEventKind.Reasoning"/> event.</summary>
    public string? Text => EventData.Text(Data, "text") ?? EventData.Text(Data, "delta");

    /// <summary>Whether the event ends the run's stream: completed, failed, cancelled or suspended.</summary>
    public bool IsFinal => Kind is AgentRunEventKind.Completed or AgentRunEventKind.Failed or AgentRunEventKind.Cancelled or AgentRunEventKind.Suspended;

    /// <summary>Reads an event of the stream.</summary>
    /// <param name="item">The server-sent event.</param>
    /// <returns>The typed event.</returns>
    public static AgentRunEvent From(ServerEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var kind = item.Event switch
        {
            "run.started" => AgentRunEventKind.RunStarted,
            "node.started" => AgentRunEventKind.NodeStarted,
            "node.completed" => AgentRunEventKind.NodeCompleted,
            "node.failed" => AgentRunEventKind.NodeFailed,
            "content.delta" => AgentRunEventKind.Content,
            "reasoning.delta" => AgentRunEventKind.Reasoning,
            "tool.started" => AgentRunEventKind.ToolStarted,
            "tool.completed" => AgentRunEventKind.ToolCompleted,
            "input.requested" => AgentRunEventKind.InputRequested,
            "approval.requested" => AgentRunEventKind.ApprovalRequested,
            "attachment" => AgentRunEventKind.Attachment,
            "run.suspended" => AgentRunEventKind.Suspended,
            "run.completed" => AgentRunEventKind.Completed,
            "run.failed" => AgentRunEventKind.Failed,
            "run.cancelled" => AgentRunEventKind.Cancelled,
            _ => AgentRunEventKind.Other,
        };
        return new AgentRunEvent(kind, item.Event, item.Id, EventData.Parse(item.Data));
    }
}

/// <summary>Reads the JSON data of an event.</summary>
internal static class EventData
{
    public static JsonElement Parse(string data)
    {
        if (string.IsNullOrWhiteSpace(data))
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(data);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
