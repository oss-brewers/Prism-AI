// The public HTTP host. In a published build it also serves the web client from wwwroot.
using PrismRag.Api;
using PrismRag.ServiceDefaults;

// A container's health check runs the host with --healthcheck, which asks the running host whether it is ready.
if (HealthCheckCommand.IsRequested(args))
{
    return await HealthCheckCommand.RunAsync(Console.Error, CancellationToken.None);
}

var builder = WebApplication.CreateBuilder(args);
builder.AddPrismRagApi();

var app = builder.Build();
app.UsePrismRagApi();

await app.RunAsync();
return 0;
