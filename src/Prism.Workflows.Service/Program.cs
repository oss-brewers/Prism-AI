using Prism.Workflows.Api;
using Prism.Workflows.Dsl.Hosting;
using Prism.Workflows.Service.ControlPlane;
using Prism.Workflows.Service.Infrastructure.Auditing;
using Prism.Workflows.Core;
using Prism.Workflows.Service;
using Prism.Workflows.Service.Workflows.ExampleOrder;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();

builder.Services
    .AddPrism(builder.Configuration)
    // The worked example of the audit hook. It is the only workflow this host ships; a real
    // deployment registers its own definitions here the same way.
    .AddWorkflow<ExampleOrderWorkflow>()

    // Makes the DSL routes usable before any document exists — which is the state a host is in while
    // someone is writing their first one. Documents are added with AddDslWorkflow(path) or
    // AddDslWorkflowsFromDirectory(...) alongside the compiled registrations above.
    .UseDsl();

// Durable, workflow-agnostic storage for the audit records that workflow definitions declare.
// Displaces the framework's in-memory default.
builder.Services.AddSqliteAuditRecords(builder.Configuration);

WebApplication app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.UseStaticFiles();
app.UseRouting();

app.MapWorkflowApi();
app.MapDslApi();
app.MapControlPlane("/control");
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" }));

app.Run();

/// <summary>Exposed so integration tests can drive the real host through WebApplicationFactory.</summary>
public partial class Program;
