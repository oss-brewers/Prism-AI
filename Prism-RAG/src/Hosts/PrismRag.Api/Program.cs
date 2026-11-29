// The public HTTP host. In a published build it also serves the web client from wwwroot.
using PrismRag.Api;

// A container's health check runs the host with --healthcheck, which asks the running host whether it is ready.
if (args.Contains(HealthCheckCommand.Argument))
{
    var check = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
    check.Services.AddHttpClient();
    using var checker = check.Build();
    using var client = checker.Services.GetRequiredService<IHttpClientFactory>().CreateClient();
    return await HealthCheckCommand.RunAsync(client, HealthCheckCommand.Address(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")), Console.Error, CancellationToken.None);
}

var builder = WebApplication.CreateBuilder(args);
builder.AddPrismRagApi();

var app = builder.Build();
app.UsePrismRagApi();

await app.RunAsync();
return 0;
