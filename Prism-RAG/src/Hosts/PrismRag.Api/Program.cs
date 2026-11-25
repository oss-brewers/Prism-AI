// The public HTTP host. In a published build it also serves the web client from wwwroot.
using PrismRag.Api;

var builder = WebApplication.CreateBuilder(args);
builder.AddPrismRagApi();

var app = builder.Build();
app.UsePrismRagApi();

await app.RunAsync();
