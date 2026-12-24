using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Storage;

namespace Prism.Agents.Tools;

/// <summary>What the file tools share (design 06, section 10; design 10, section 15; ART-1 to ART-4): the host's <see cref="IFileStore"/>, never
/// the host's file system, and only the files of the call's run and of its session, of the call's tenant. A file of another run, session or
/// tenant is answered as one that does not exist, so that a model cannot learn that it does. A file's name is a label, never a path.</summary>
internal static class RunFiles
{
    /// <summary>The longest name a file tool writes.</summary>
    public const int MaxNameLength = 255;

    /// <summary>The file store of the host.</summary>
    /// <param name="context">The call's context.</param>
    /// <param name="tool">The tool, for the message.</param>
    /// <returns>The store.</returns>
    public static IFileStore Store(ToolContext context, string tool) => context.Services.GetService<IFileStore>()
        ?? throw new InvalidOperationException($"{tool} needs the host's IFileStore, which AddPrismAgents registers.");

    /// <summary>Whether a file belongs to the call's run or its session.</summary>
    /// <param name="file">The file, as the store holds it for the call's tenant.</param>
    /// <param name="context">The call's context.</param>
    /// <returns>Whether the call may see it.</returns>
    public static bool Visible(FileRecord file, ToolContext context) =>
        file.Tenant == context.Tenant && (file.Run == context.Run || file.Session == context.Session);

    /// <summary>The file a call names, where it is one the call may see.</summary>
    /// <param name="store">The store.</param>
    /// <param name="id">The identifier the model gave.</param>
    /// <param name="context">The call's context.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The file.</returns>
    /// <exception cref="ToolException">No such file is visible to the run.</exception>
    public static async ValueTask<FileRecord> FindAsync(IFileStore store, string? id, ToolContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id) || !FileId.TryParse(id.Trim(), out var file))
        {
            throw new ToolException("Give the identifier of a file of this run, as file_list or file_write gave it.", "file.not_found");
        }

        var record = await store.GetAsync(context.Tenant, file, ct);
        return record is not null && Visible(record, context)
            ? record
            : throw new ToolException($"This run has no file '{file}'. Use file_list to see its files.", "file.not_found");
    }

    /// <summary>Whether a media type is text that a model can read.</summary>
    /// <param name="mediaType">The media type.</param>
    /// <returns>Whether it is text.</returns>
    public static bool IsText(string mediaType)
    {
        var type = mediaType.Split(';', 2)[0].Trim();
        return type.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || type.EndsWith("/json", StringComparison.OrdinalIgnoreCase) || type.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
            || type.EndsWith("/xml", StringComparison.OrdinalIgnoreCase) || type.EndsWith("+xml", StringComparison.OrdinalIgnoreCase)
            || type.Equals("application/x-yaml", StringComparison.OrdinalIgnoreCase) || type.Equals("application/yaml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Writes a file's metadata, which every file tool returns.</summary>
    /// <param name="w">The writer.</param>
    /// <param name="file">The file.</param>
    public static void WriteMetadata(Utf8JsonWriter w, FileRecord file)
    {
        w.WriteString("file_id", file.Id.Value);
        w.WriteString("name", file.Name);
        w.WriteString("media_type", file.MediaType);
        w.WriteNumber("size_bytes", file.SizeBytes);
        w.WriteString("sha256", file.Sha256);
        w.WriteString("created_at", file.CreatedAt);
    }

    /// <summary>The tool's failure for a failure of the store: its own code and a message that names the file and not its content.</summary>
    /// <param name="exception">The store's failure.</param>
    /// <returns>The failure the model is told.</returns>
    public static ToolException Failure(AgentException exception) => new(exception.Error.Code switch
    {
        AgentErrorCodes.FileLimitExceeded => "The file is larger than this deployment allows; nothing was written.",
        AgentErrorCodes.FileMediaTypeNotAllowed => "This deployment does not allow files of that media type; nothing was written.",
        AgentErrorCodes.FileCorrupt => "The file's content does not match its checksum; it cannot be read.",
        _ => "The file store could not complete the operation.",
    }, exception.Error.Code, exception);
}

/// <summary><c>file_read</c>: reads a text file of the run or its session, up to a limit; read-only. The store verifies the checksum as the
/// content is read (ART-1), and a file that does not match is reported, not returned.</summary>
/// <param name="maxBytes">The most bytes returned.</param>
internal sealed class FileReadTool(int maxBytes) : BuiltInFunction(Describe())
{
    public static ToolDescriptor Describe() => new()
    {
        Name = BuiltInTools.FileRead,
        Description = "Reads a text file of this run or its session by its identifier, and returns its content.",
        ParameterSchema = JsonElement.Parse("""
            {"type":"object","properties":{"file_id":{"type":"string","description":"The file's identifier, as file_list or file_write gave it."}},"required":["file_id"],"additionalProperties":false}
            """),
        Risk = ToolRisk.ReadOnly,
    };

    protected override async ValueTask<JsonElement> RunAsync(AIFunctionArguments arguments, ToolContext context, CancellationToken ct)
    {
        var store = RunFiles.Store(context, Name);
        var file = await RunFiles.FindAsync(store, Text(arguments, "file_id"), context, ct);
        if (!RunFiles.IsText(file.MediaType))
        {
            throw new ToolException($"The file '{file.Name}' is of type '{file.MediaType}', which file_read does not return as text.", "file.not_text");
        }

        string text;
        bool truncated;
        try
        {
            // The whole file is read when it is within the limit, so that the store verifies its checksum (ART-1).
            await using var content = await store.OpenReadAsync(context.Tenant, file.Id, ct);
            var limit = (int)Math.Min(maxBytes, file.SizeBytes);
            var buffer = new byte[limit];
            var read = 0;
            while (read < limit && await content.ReadAsync(buffer.AsMemory(read, limit - read), ct) is var n and > 0)
            {
                read += n;
            }

            truncated = file.SizeBytes > maxBytes;
            if (!truncated)
            {
                // Read to the end, where the checksum is verified.
                var rest = new byte[1];
                _ = await content.ReadAsync(rest, ct);
            }

            text = Encoding.UTF8.GetString(buffer, 0, read);
        }
        catch (AgentException exception)
        {
            throw RunFiles.Failure(exception);
        }

        return Json(w =>
        {
            w.WriteStartObject();
            RunFiles.WriteMetadata(w, file);
            w.WriteBoolean("truncated", truncated);
            w.WriteString("content", text);
            w.WriteEndObject();
        });
    }
}

/// <summary><c>file_write</c>: writes a text file as a file of the run and its session; state-changing. The store computes its size and
/// checksum and applies the deployment's limits (ART-3); a write that passes one writes nothing.</summary>
internal sealed class FileWriteTool() : BuiltInFunction(Describe())
{
    public static ToolDescriptor Describe() => new()
    {
        Name = BuiltInTools.FileWrite,
        Description = "Writes a text file as a file of this run, and returns its identifier. The name is a label for people, not a path.",
        ParameterSchema = JsonElement.Parse("""
            {"type":"object","properties":{"name":{"type":"string","description":"The file's name, such as report.md."},"content":{"type":"string","description":"The file's text."},"media_type":{"type":"string","description":"The media type, such as text/markdown; text/plain when absent."}},"required":["name","content"],"additionalProperties":false}
            """),
        Risk = ToolRisk.StateChanging,
    };

    protected override async ValueTask<JsonElement> RunAsync(AIFunctionArguments arguments, ToolContext context, CancellationToken ct)
    {
        var name = Text(arguments, "name")?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > RunFiles.MaxNameLength || name.Any(char.IsControl))
        {
            throw new ToolException($"Give the file a name of 1 to {RunFiles.MaxNameLength} characters with no control characters.", "file.invalid_name");
        }

        var content = Text(arguments, "content") ?? throw new ToolException("Give the file's content as text.", "file.invalid_content");
        var mediaType = Text(arguments, "media_type")?.Trim() is { Length: > 0 } given ? given : "text/plain";
        if (!RunFiles.IsText(mediaType))
        {
            throw new ToolException($"file_write writes text; '{mediaType}' is not a text media type.", "file.not_text");
        }

        FileRecord file;
        try
        {
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content), writable: false);
            file = await RunFiles.Store(context, Name).WriteAsync(context.Tenant, new NewFile
            {
                Name = name,
                MediaType = mediaType,
                Run = context.Run,
                Session = context.Session,
                Origin = FileOrigin.Tool,
                CreatedAt = Time(context).GetUtcNow(),
            }, stream, ct);
        }
        catch (AgentException exception)
        {
            throw RunFiles.Failure(exception);
        }

        return Json(w =>
        {
            w.WriteStartObject();
            RunFiles.WriteMetadata(w, file);
            w.WriteEndObject();
        });
    }
}

/// <summary><c>file_list</c>: lists the files of the run and of its session, newest first, at most 200; read-only.</summary>
internal sealed class FileListTool() : BuiltInFunction(Describe())
{
    private const int MaxFiles = 200;

    public static ToolDescriptor Describe() => new()
    {
        Name = BuiltInTools.FileList,
        Description = "Lists the files of this run and its session: identifier, name, media type and size.",
        ParameterSchema = JsonElement.Parse("""{"type":"object","properties":{},"additionalProperties":false}"""),
        Risk = ToolRisk.ReadOnly,
    };

    protected override async ValueTask<JsonElement> RunAsync(AIFunctionArguments arguments, ToolContext context, CancellationToken ct)
    {
        var store = RunFiles.Store(context, Name);
        var ofRun = await store.ListAsync(context.Tenant, new FileQuery { Run = context.Run, Limit = MaxFiles }, ct);
        var ofSession = await store.ListAsync(context.Tenant, new FileQuery { Session = context.Session, Limit = MaxFiles }, ct);
        var files = ofRun.Items.Concat(ofSession.Items).Where(f => RunFiles.Visible(f, context)).DistinctBy(f => f.Id)
            .OrderByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id).Take(MaxFiles).ToList();
        var more = ofRun.NextCursor is not null || ofSession.NextCursor is not null || files.Count == MaxFiles;
        return Json(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("files");
            foreach (var file in files)
            {
                w.WriteStartObject();
                RunFiles.WriteMetadata(w, file);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteBoolean("more", more);
            w.WriteEndObject();
        });
    }
}
