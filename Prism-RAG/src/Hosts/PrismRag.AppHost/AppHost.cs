// The application model: what the system consists of and how its parts find one another. Run it to start
// everything for local development, with the dashboard that shows the logs, traces and metrics of all of it.

var builder = DistributedApplication.CreateBuilder(args);

// PostgreSQL is the one mandatory dependency. The image carries pgvector, which the default search store needs.
var postgres = builder.AddPostgres("postgres").WithImage("pgvector/pgvector", "pg17");
var database = postgres.AddDatabase("prismrag");

// The schema is applied by a step of its own, which runs to completion before the hosts start (ADR-015). The
// hosts check the schema version and refuse to start against one they cannot run against.
// The migrator ensures the search collections of the PostgreSQL search store, which both hosts use.
const string SearchProvider = "PrismRag__Plugins__SearchIndex__Provider";
var migrator = builder.AddDotnetProject("migrator", "../PrismRag.Migrator/PrismRag.Migrator.csproj")
    .WithReference(database)
    .WithEnvironment(SearchProvider, "postgres")
    .WaitFor(database);

// The PostgreSQL queue, bus and leases keep their tables in the same database. A plugin reads only its own
// settings, so it is given the connection string there, through the options of the job queue port; the secret
// store likewise. In development the secret store's key ring is not encrypted; production refuses that.
const string QueueConnection = "PrismRag__Plugins__JobQueue__Options__ConnectionString";
const string SecretsConnection = "PrismRag__Plugins__SecretStore__Options__ConnectionString";
const string SearchConnection = "PrismRag__Plugins__SearchIndex__Options__ConnectionString";

// Both hosts keep blobs in one directory: in development, under the solution's git-ignored artifacts folder.
const string BlobRoot = "PrismRag__Plugins__BlobStore__Options__Root";
var blobs = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "..", "artifacts", "dev", "blobs"));

var api = builder.AddDotnetProject("api", "../PrismRag.Api/PrismRag.Api.csproj")
    .WithReference(database)
    .WithEnvironment(QueueConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(SecretsConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(SearchConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(BlobRoot, blobs)
    .WaitForCompletion(migrator)
    .WithHttpHealthCheck("/health/ready");

builder.AddDotnetProject("worker", "../PrismRag.Worker/PrismRag.Worker.csproj")
    .WithReference(database)
    .WithEnvironment(QueueConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(SecretsConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(SearchConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(BlobRoot, blobs)
    .WaitForCompletion(migrator)
    .WithHttpHealthCheck("/health/ready");

// The web client runs on its own development server, which passes the API paths on to the API host. A test
// of the back end alone switches it off with PrismRag:AppHost:Web=false.
if (!string.Equals(builder.Configuration["PrismRag:AppHost:Web"], "false", StringComparison.OrdinalIgnoreCase))
{
    builder.AddViteApp("web", "../../Web/prismrag-web")
        .WithReference(api)
        .WithEnvironment("PRISMRAG_API_URL", api.GetEndpoint("http"))
        .WaitFor(api);
}

await builder.Build().RunAsync();

/// <summary>A type of this assembly for the test host to find the application model by.</summary>
internal static class AppHostAssembly;
