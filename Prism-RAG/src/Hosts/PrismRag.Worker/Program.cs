// Runs the background roles. Service defaults, the plugin host and the role gate arrive with WP-0.10.

var builder = Host.CreateApplicationBuilder(args);

using var host = builder.Build();

await host.RunAsync();
