using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Runtime;

/// <summary>The large parts of a run's input, kept in the file store (design 04, section 9.2; design 07, section 1; AGT-11): at admission a
/// <see cref="DataContent"/> above <see cref="InlineLimitBytes"/> is written to the file store as a file of origin <see cref="FileOrigin.Input"/>,
/// owned by the run and its session, and the stored message keeps a reference in its place, a <see cref="HostedFileContent"/> marked with
/// <see cref="MarkerKey"/>, so that history never carries a document body; when a model is called the reference is replaced by the bytes again,
/// beneath every decorator of Prism-Agents but the gateway's (<c>BudgetChatClient</c>). A reference whose file is gone, removed with its run by
/// retention while its session lives on, reaches the model as a short text that says so, never as a failure of the run.</summary>
internal static class InputPartFiles
{
    /// <summary>The largest part kept in the message itself: 64 KiB.</summary>
    public const int InlineLimitBytes = 64 * 1024;

    /// <summary>The key, in a reference's <see cref="AIContent.AdditionalProperties"/>, that marks it as a part of a run's input kept by Prism-Agents,
    /// and not a file a provider hosts.</summary>
    public const string MarkerKey = "prism.input_part";

    /// <summary>Writes every part of an input above the inline limit to the file store, and returns the input with references in their place, with
    /// the files written. An input with no such part is returned as it is.</summary>
    /// <param name="files">The file store.</param>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="session">The run's session.</param>
    /// <param name="input">The input, after the before-run hooks and the input guardrails.</param>
    /// <param name="now">When the files are written.</param>
    /// <param name="ct">Cancels the writes.</param>
    /// <returns>The input to store, and the files written.</returns>
    /// <exception cref="AgentException"><c>file.limit_exceeded</c> or <c>file.media_type_not_allowed</c>: the store refused a part.</exception>
    public static async ValueTask<(IReadOnlyList<ChatMessage> Input, IReadOnlyList<FileId> Files)> StoreAsync(IFileStore files, TenantId tenant, RunId run,
        SessionId session, IReadOnlyList<ChatMessage> input, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(input);
        if (!input.Any(m => m.Contents.Any(IsLarge)))
        {
            return (input, []);
        }

        var written = new List<FileId>();
        var stored = new List<ChatMessage>(input.Count);
        try
        {
            var index = 0;
            foreach (var message in input)
            {
                if (!message.Contents.Any(IsLarge))
                {
                    index += message.Contents.Count;
                    stored.Add(message);
                    continue;
                }

                var contents = new List<AIContent>(message.Contents.Count);
                foreach (var part in message.Contents)
                {
                    index++;
                    if (!IsLarge(part))
                    {
                        contents.Add(part);
                        continue;
                    }

                    var data = (DataContent)part;
                    var name = string.IsNullOrWhiteSpace(data.Name) ? string.Create(CultureInfo.InvariantCulture, $"input-part-{index}") : data.Name;
                    await using var content = new MemoryStream(data.Data.ToArray(), writable: false);
                    var file = await files.WriteAsync(tenant, new NewFile
                    {
                        Name = name,
                        MediaType = data.MediaType,
                        Run = run,
                        Session = session,
                        Origin = FileOrigin.Input,
                        CreatedAt = now,
                    }, content, ct);
                    written.Add(file.Id);
                    contents.Add(new HostedFileContent(file.Id.Value)
                    {
                        MediaType = data.MediaType,
                        Name = name,
                        SizeInBytes = file.SizeBytes,
                        AdditionalProperties = new AdditionalPropertiesDictionary { [MarkerKey] = "file" },
                    });
                }

                stored.Add(Copy(message, contents));
            }
        }
        catch
        {
            await DeleteAsync(files, tenant, written, CancellationToken.None);
            throw;
        }

        return (stored, written);
    }

    /// <summary>Removes files written for an input that no run kept: a start refused or answered by another run after they were written.</summary>
    /// <param name="files">The file store.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="written">The files.</param>
    /// <param name="ct">Cancels the removal.</param>
    /// <returns>A task.</returns>
    public static async ValueTask DeleteAsync(IFileStore files, TenantId tenant, IReadOnlyList<FileId> written, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(written);
        foreach (var file in written)
        {
            try
            {
                await files.DeleteAsync(tenant, file, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A file left behind is owned by a run that does not exist, and goes with the tenant's files; the refusal is what matters.
            }
        }
    }

    /// <summary>Whether a request holds a reference to a part of a run's input.</summary>
    /// <param name="messages">The request's messages.</param>
    /// <returns>True when one must be loaded before the model is called.</returns>
    public static bool HasReferences(IEnumerable<ChatMessage> messages) => messages.Any(m => m.Contents.Any(IsReference));

    /// <summary>The request with each reference to a part of a run's input replaced by the part's bytes, as the caller gave it; a request with
    /// none is returned as it is. The messages are copies: nothing the history holds changes.</summary>
    /// <param name="files">The file store; with none, a request that holds references cannot be loaded.</param>
    /// <param name="tenant">The run's tenant, whose files alone are read.</param>
    /// <param name="messages">The request's messages.</param>
    /// <param name="logger">Where a file that is gone is reported.</param>
    /// <param name="ct">Cancels the reads.</param>
    /// <returns>The messages the model is given.</returns>
    public static async ValueTask<IList<ChatMessage>> LoadAsync(IFileStore? files, TenantId tenant, IList<ChatMessage> messages, ILogger? logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (!HasReferences(messages))
        {
            return messages;
        }

        if (files is null)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
                "The history holds a part of a run's input kept in the file store, and no IFileStore is registered."));
        }

        var loaded = new List<ChatMessage>(messages.Count);
        foreach (var message in messages)
        {
            if (!message.Contents.Any(IsReference))
            {
                loaded.Add(message);
                continue;
            }

            var contents = new List<AIContent>(message.Contents.Count);
            foreach (var part in message.Contents)
            {
                contents.Add(part is HostedFileContent reference && IsReference(part) ? await LoadPartAsync(files, tenant, reference, logger, ct) : part);
            }

            loaded.Add(Copy(message, contents));
        }

        return loaded;
    }

    private static async ValueTask<AIContent> LoadPartAsync(IFileStore files, TenantId tenant, HostedFileContent reference, ILogger? logger, CancellationToken ct)
    {
        var name = reference.Name ?? reference.FileId;
        try
        {
            await using var stream = await files.OpenReadAsync(tenant, new FileId(reference.FileId), ct);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            return new DataContent(buffer.ToArray(), reference.MediaType ?? "application/octet-stream") { Name = reference.Name };
        }
        catch (FileNotFoundException)
        {
            logger?.LogWarning("The file {File} of a run's input, which the history refers to, is gone; the model is told so.", reference.FileId);
            return new TextContent($"[The file '{name}' of an earlier input is no longer available.]");
        }
    }

    private static bool IsLarge(AIContent part) => part is DataContent data && data.Data.Length > InlineLimitBytes;

    private static bool IsReference(AIContent part) =>
        part is HostedFileContent && part.AdditionalProperties?.ContainsKey(MarkerKey) == true;

    private static ChatMessage Copy(ChatMessage message, List<AIContent> contents) => new(message.Role, contents)
    {
        AuthorName = message.AuthorName,
        MessageId = message.MessageId,
        CreatedAt = message.CreatedAt,
        AdditionalProperties = message.AdditionalProperties,
        RawRepresentation = message.RawRepresentation,
    };
}
