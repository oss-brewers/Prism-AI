using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.AI;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.DocumentationTests.Snippets.Guides;

// The code of docs/guides/files.md.
internal static class Files
{
    public static async Task<RunResult> InlineAsync(IAgentRunner runner, byte[] photo, CancellationToken ct)
    {
        #region input-part
        // An image as part of the input: a part above 64 KiB is kept in the file store, and the history keeps a reference to it.
        var result = await runner.RunAsync(new RunRequest
        {
            Agent = "support",
            Input = [new(ChatRole.User, [new TextContent("Is this parcel damaged?"), new DataContent(photo, "image/jpeg")])],
        }, ct);
        #endregion
        return result;
    }

    public static async Task<RunResult> SessionFileAsync(IFileStore files, IAgentRunner runner, CancellationToken ct)
    {
        #region session-file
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
        #endregion
        return result;
    }

    public static async Task ListAsync(IFileStore files, TenantId tenant, RunResult result, CancellationToken ct)
    {
        #region files-out
        // What the run produced: files a tool returned or a sandbox program left.
        var page = await files.ListAsync(tenant, new FileQuery { Run = result.Run, Limit = 50 }, ct);
        foreach (var file in page.Items.Where(f => f.Origin is FileOrigin.Sandbox or FileOrigin.Tool))
        {
            await using var content = await files.OpenReadAsync(tenant, file.Id, ct);
            Console.WriteLine($"{file.Name} ({file.MediaType}, {file.SizeBytes} bytes)");
        }
        #endregion
    }

    public static async Task OpenAsync(IRunControl control, ClaimsPrincipal caller, RunId run, FileId file, CancellationToken ct)
    {
        #region open-for-caller
        // For a caller outside your own code: checks runs.read_content, and verifies the file's SHA-256 as it is read.
        var opened = await control.OpenFileAsync(caller, run, file, ct);
        if (opened is not null)
        {
            await using var content = opened.Content;
            await content.CopyToAsync(Stream.Null, ct);   // or send it to the caller
        }
        #endregion
    }
}
