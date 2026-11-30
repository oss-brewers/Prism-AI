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

// The search store is PostgreSQL unless PrismRag:AppHost:Search=qdrant asks for Qdrant in a container of its own, as the
// end-to-end suite on Qdrant does (WP-5.13); its plugin is enabled and selected on both hosts. The PostgreSQL store stays
// enabled, as the source a migration copies from, with its connection string under its own settings.
var qdrant = string.Equals(builder.Configuration["PrismRag:AppHost:Search"], "qdrant", StringComparison.OrdinalIgnoreCase)
    ? builder.AddContainer("qdrant", "qdrant/qdrant", "v1.20.0")
        .WithEndpoint(targetPort: 6334, name: "grpc", scheme: "http")
        .WithHttpEndpoint(targetPort: 6333, name: "http")
        .WithHttpHealthCheck("/readyz", endpointName: "http")
    : null;

IResourceBuilder<T> Search<T>(IResourceBuilder<T> host)
    where T : IResourceWithEnvironment, IResourceWithWaitSupport => qdrant is null
    ? host.WithEnvironment(SearchConnection, database.Resource.ConnectionStringExpression)
    : host.WithEnvironment("PrismRag__Plugins__Catalogue__search.postgres__ConnectionString", database.Resource.ConnectionStringExpression)
        .WithEnvironment("PrismRag__Plugins__Load__Enabled__40", "search.qdrant")
        .WithEnvironment(SearchProvider, "qdrant")
        .WithEnvironment("PrismRag__Plugins__SearchIndex__Options__Endpoint", qdrant.GetEndpoint("grpc"))
        .WaitFor(qdrant);

var api = Search(builder.AddDotnetProject("api", "../PrismRag.Api/PrismRag.Api.csproj"))
    .WithReference(database)
    .WithEnvironment(QueueConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(SecretsConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(BlobRoot, blobs)
    .WaitForCompletion(migrator)
    .WithHttpHealthCheck("/health/ready");

// A test that signs the first administrator in names the one-time code the API host takes.
if (builder.Configuration["PrismRag:AppHost:BootstrapCode"] is { Length: > 0 } code)
{
    api.WithEnvironment("PrismRag__Identity__BootstrapCode", code);
}

Search(builder.AddDotnetProject("worker", "../PrismRag.Worker/PrismRag.Worker.csproj"))
    .WithReference(database)
    .WithEnvironment(QueueConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(SecretsConnection, database.Resource.ConnectionStringExpression)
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
