# Files

Runs take files in and give files out: an image a user sends, a spreadsheet to analyse, a chart a program drew, a report a tool wrote.
Prism-Agents keeps them in a **file store**, with the tenant, the session and the run they belong to, their media type, size and SHA-256.
With the PostgreSQL stores the files are in the same database as everything else, so one backup holds them
([backup and restore](../operations/backup-and-restore.md)).

## Files in the input

An image or a document can be part of a run's input. A part larger than 64 KiB is kept in the file store, and the session's history keeps a
reference to it rather than the bytes:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Files.cs#input-part -->
```csharp
// An image as part of the input: a part above 64 KiB is kept in the file store, and the history keeps a reference to it.
var result = await runner.RunAsync(new RunRequest
{
    Agent = "support",
    Input = [new(ChatRole.User, [new TextContent("Is this parcel damaged?"), new DataContent(photo, "image/jpeg")])],
}, ct);
```

The model must be able to read the part's kind (`model.capability_missing` otherwise), and a part larger than
`Prism:Agents:Files:MaxModelPartBytes` (20 MiB) is refused before the run starts. A part given by address (`UriContent`), which the model's
provider would fetch itself, is refused unless the deployment sets `Prism:Agents:Files:AllowUriInput`.

## Files of a session

A file written to the store for a session can be read by every run that continues the session — by the built-in `file_read` tool, or by a
program in the [sandbox](code-execution.md):

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Files.cs#session-file -->
```csharp
// A file of the session that the next run continues: the agent's tools (file_read, execute_code) can read it.
var tenant = new TenantId("acme");
var session = SessionId.New(TimeProvider.System);
var sales = await files.WriteAsync(tenant, new NewFile
{
    Name = "sales.csv",
    MediaType = "text/csv",
    Session = session,
    Origin = FileOrigin.Input,
    CreatedAt = DateTimeOffset.UtcNow,
}, new MemoryStream(Encoding.UTF8.GetBytes("region,amount\nnorth,120\nsouth,80\n")), ct);

var result = await runner.RunAsync(new RunRequest
{
    Agent = "analyst",
    Tenant = tenant,
    Session = session,
    Input = [new(ChatRole.User, $"Total the sales by region in sales.csv (file {sales.Id}).")],
}, ct);
```

## Files out

A tool that returns a file, `file_write`, and a sandbox program that leaves files all produce files of the run, each with its origin:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Files.cs#files-out -->
```csharp
// What the run produced: files a tool returned or a sandbox program left.
var page = await files.ListAsync(tenant, new FileQuery { Run = result.Run, Limit = 50 }, ct);
foreach (var file in page.Items.Where(f => f.Origin is FileOrigin.Sandbox or FileOrigin.Tool))
{
    await using var content = await files.OpenReadAsync(tenant, file.Id, ct);
    Console.WriteLine($"{file.Name} ({file.MediaType}, {file.SizeBytes} bytes)");
}
```

`IFileStore` is your own code's access, with no permission check. For a caller outside your code, such as a user downloading a chart, use
`IRunControl.OpenFileAsync`, which checks the permission `runs.read_content` and verifies the file's SHA-256 as it is read (a file that does
not match fails with `file.corrupt`):

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Files.cs#open-for-caller -->
```csharp
// For a caller outside your own code: checks runs.read_content, and verifies the file's SHA-256 as it is read.
var opened = await control.OpenFileAsync(caller, run, file, ct);
if (opened is not null)
{
    await using var content = opened.Content;
    await content.CopyToAsync(Stream.Null, ct);   // or send it to the caller
}
```

Over HTTP, `GET /runs/{runId}/files` lists a run's files and `GET /runs/{runId}/files/{fileId}` streams one
([the HTTP interface](../operations/http-api.md)).

## Limits

| Setting | Default | When it is passed |
|---|---|---|
| `Prism:Agents:Files:MaxFileBytes` | 64 MiB | The write is cut off while it streams and removed: `file.limit_exceeded` |
| `Prism:Agents:Files:MaxRunBytes` | 256 MiB, for all the files of one run | The same |
| `Prism:Agents:Files:MaxTenantBytes` | No limit | The same |
| `Prism:Agents:Files:AllowedMediaTypes` | Every type | `file.media_type_not_allowed`. List exact types or `type/*` |

A tenant's settings can narrow these. How a run's content is redacted and encrypted is in
[secrets, redaction and encryption](../security/secrets-and-content-protection.md). A file of an unfinished write is removed after
`Prism:Agents:Retention:UnfinishedFiles` (24 hours), and a run's files are deleted with the run ([retention and deletion](../security/retention-and-deletion.md)).
