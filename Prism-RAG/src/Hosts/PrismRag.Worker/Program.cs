// Runs the background roles. It serves no public HTTP: the web server is here for the health endpoints only.
using Microsoft.AspNetCore.Builder;
using PrismRag.Infrastructure.Hosting;
using PrismRag.ServiceDefaults;

var builder = WebApplication.CreateSlimBuilder(args);
builder.AddServiceDefaults();

// The services of each role are registered here as the role's work package arrives, each behind the role gate.
builder.Services.AddPrismRagHost(builder.Configuration, builder.Environment, HostKind.Worker);

var app = builder.Build();
app.MapDefaultEndpoints();

await app.RunAsync();
