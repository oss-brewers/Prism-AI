// The public HTTP host. In a published build it also serves the web client from wwwroot.
// Service defaults, the plugin host and the first API endpoints arrive with WP-0.10.

var builder = WebApplication.CreateBuilder(args);

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// Client-side routes are handled by the web client, so any path that is not a file returns its entry page.
app.MapFallbackToFile("index.html");

await app.RunAsync();
