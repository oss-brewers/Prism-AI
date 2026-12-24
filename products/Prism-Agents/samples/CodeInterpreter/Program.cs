// Code execution in a sandbox (design 10, section 11): the agent has the code tool, execute_code, which runs a program in a sandbox of the
// tenant and the session. The application puts a CSV file in the session; the model's program reads it and writes a bar chart as SVG; the
// runtime copies what the program left back as files of the run, and the result tells the model their names and identifiers.
//
//   dotnet run                    an in-memory stand-in takes the sandbox provider's place (it runs no code; StandIn.cs)
//   dotnet run -- --container     Python in a container: Docker or Podman, and the container provider's pinned Python image
//
// With no key a scripted model answers (Offline.cs), and its program is the one for the sandbox in use.
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Prism.Gateway;

var container = args.Contains("--container");
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic().UseScriptedModelWhenNoKey(builder.Configuration, "claude-sonnet-5-5", out var script);
var agents = builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant())
    .AddAgent("analyst", agent => agent
        .UseModel("anthropic/claude-sonnet-5-5")
        .WithInstructions("You analyse the user's files by writing Python and running it with execute_code. Save charts as SVG files.")
        .AddCodeExecution());
if (container)
{
    agents.AddContainerSandbox(builder.Configuration, o => o.WarmPool = 0);
}
else
{
    builder.Services.AddSingleton<ISandboxProvider>(StandIn.Provider());
}

using var host = builder.Build();
await host.StartAsync();

// The file in: a CSV the user gave, stored as a file of the session the run will continue.
var tenant = new TenantId("default");
var session = SessionId.New(TimeProvider.System);
var files = host.Services.GetRequiredService<IFileStore>();
var sales = await files.WriteAsync(tenant, new NewFile { Name = "sales.csv", MediaType = "text/csv", Session = session, Origin = FileOrigin.Input, CreatedAt = DateTimeOffset.UtcNow },
    new MemoryStream(Encoding.UTF8.GetBytes("region,amount\nnorth,120\nsouth,80\nnorth,40\neast,95\n")), default);
script?.Enqueue(
    Offline.Call(RuntimeTools.ExecuteCodeName, new { language = "python", code = container ? Programs.Python : StandIn.Program, files = new[] { sales.Id.ToString() } }),
    Offline.Answer("North sold the most (160), then east (95) and south (80). The chart is in chart.svg."));

var runner = host.Services.GetRequiredService<IAgentRunner>();
var result = await runner.RunAsync(new RunRequest
{
    Agent = "analyst",
    Session = session,
    Input = [new(ChatRole.User, $"Total the sales by region in sales.csv (file {sales.Id}) and draw a bar chart.")],
}, default);
Console.WriteLine($"{result.Status} ({(container ? "container" : "stand-in")}): {result.Output}");

// The file out: what the program left, now a file of the run.
var produced = await files.ListAsync(tenant, new FileQuery { Run = result.Run, Limit = 20 }, default);
foreach (var file in produced.Items.Where(f => f.Origin == FileOrigin.Sandbox))
{
    await using var content = await files.OpenReadAsync(tenant, file.Id, default);
    var text = await new StreamReader(content).ReadToEndAsync();
    var bars = text.Split("<rect").Length - 1;
    Console.WriteLine($"  file out: {file.Name} ({file.MediaType}, {file.SizeBytes} bytes), a chart of {bars} bar(s)");
}

await host.StopAsync();

/// <summary>The program the scripted model sends to Python: totals by region, drawn as SVG bars with the standard library alone.</summary>
internal static class Programs
{
    public const string Python = """
        import csv
        totals = {}
        with open("sales.csv", newline="") as f:
            for row in csv.DictReader(f):
                totals[row["region"]] = totals.get(row["region"], 0) + float(row["amount"])
        top = max(totals.values())
        bars = "".join(
            f'<rect x="{10 + i * 60}" y="{190 - v / top * 170:.0f}" width="40" height="{v / top * 170:.0f}"/>'
            f'<text x="{10 + i * 60}" y="210">{k}</text>'
            for i, (k, v) in enumerate(sorted(totals.items(), key=lambda kv: -kv[1])))
        with open("chart.svg", "w") as f:
            f.write(f'<svg xmlns="http://www.w3.org/2000/svg" width="{20 + len(totals) * 60}" height="220">{bars}</svg>')
        print(totals)
        """;
}
