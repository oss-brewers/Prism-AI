// The application model. PostgreSQL, the API, the worker and the web client's dev server are added with WP-0.10.

var builder = DistributedApplication.CreateBuilder(args);

await builder.Build().RunAsync();
