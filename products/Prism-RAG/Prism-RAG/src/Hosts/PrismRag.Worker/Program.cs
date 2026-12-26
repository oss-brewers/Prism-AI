// Runs the background roles. It serves no public HTTP: the web server is here for the health endpoints only.
using Microsoft.AspNetCore.Builder;
using PrismRag.Agents;
using PrismRag.Channels;
using PrismRag.Compilation;
using PrismRag.Connectors;
using PrismRag.Conversations;
using PrismRag.Identity;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Models;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Ingestion;
using PrismRag.Knowledge;
using PrismRag.Memory;
using PrismRag.Templates;
using PrismRag.Models;
using PrismRag.Platform;
using PrismRag.Retrieval;
using PrismRag.ServiceDefaults;

// A container's health check runs the host with --healthcheck, which asks the running host whether it is ready.
if (HealthCheckCommand.IsRequested(args))
{
    return await HealthCheckCommand.RunAsync(Console.Error, CancellationToken.None);
}

var builder = WebApplication.CreateSlimBuilder(args);
builder.Configuration.AddDeploymentSettings();

// Prism-RAG's span and log processors come before the exporters the service defaults add (WP-9.8).
builder.Services.AddPrismRagTelemetry(builder.Configuration);
builder.AddServiceDefaults();

// The services of each role are registered here as the role's work package arrives, each behind the role gate. The
// modules come with their job handlers, which the worker runs for the queues it serves; it maps none of their routes.
builder.Services.AddPrismRagHost(builder.Configuration, builder.Environment, HostKind.Worker);
builder.Services.AddIdentityModule(builder.Configuration, builder.Environment);
builder.Services.AddPlatformModule();
builder.Services.AddModelsModule(builder.Configuration);
builder.Services.AddPrismRagModelPath(builder.Configuration);
builder.Services.AddKnowledgeModule(builder.Configuration);
builder.Services.AddIngestionModule(builder.Configuration);
builder.Services.AddRetrievalModule(builder.Configuration);
builder.Services.AddConversationsModule();
builder.Services.AddAgentsModule(builder.Configuration);
builder.Services.AddCompilationModule(builder.Configuration);
builder.Services.AddMemoryModule(builder.Configuration);
builder.Services.AddTemplatesModule(builder.Configuration);
builder.Services.AddConnectorsModule(builder.Configuration);
builder.Services.AddChannelsModule(builder.Configuration);

var app = builder.Build();
app.MapDefaultEndpoints();

await app.RunAsync();
return 0;
