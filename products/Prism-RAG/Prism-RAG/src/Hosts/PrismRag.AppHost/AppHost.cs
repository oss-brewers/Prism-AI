// The application model: what the system consists of and how its parts find one another. Run it to start
// everything for local development, with the dashboard that shows the logs, traces and metrics of all of it.

var builder = DistributedApplication.CreateBuilder(args);

// PostgreSQL is the one mandatory dependency. The image carries pgvector, which the default search store needs.
var postgres = builder.AddPostgres("postgres").WithImage("pgvector/pgvector", "pg17");
var database = postgres.AddDatabase("prismrag");

// The schema is applied by a step of its own, which runs to completion before the hosts start (ADR-015). The
// hosts check the schema version and refuse to start against one they cannot run against.
// The migrator ensures the search collections of the PostgreSQL search store, which both hosts use.
const string SearchProvider = "Prism__Rag__Plugins__SearchIndex__Provider";
var migrator = builder.AddDotnetProject("migrator", "../PrismRag.Migrator/PrismRag.Migrator.csproj")
    .WithReference(database)
    .WithEnvironment(SearchProvider, "postgres")
    .WaitFor(database);

// The PostgreSQL queue, bus and leases keep their tables in the same database. A plugin reads only its own
// settings, so it is given the connection string there, through the options of the job queue port; the secret
// store likewise. In development the secret store's key ring is not encrypted; production refuses that.
const string QueueConnection = "Prism__Rag__Plugins__JobQueue__Options__ConnectionString";
const string SecretsConnection = "Prism__Rag__Plugins__SecretStore__Options__ConnectionString";
const string SearchConnection = "Prism__Rag__Plugins__SearchIndex__Options__ConnectionString";

// Both hosts keep blobs in one directory: in development, under the solution's git-ignored artifacts folder.
const string BlobRoot = "Prism__Rag__Plugins__BlobStore__Options__Root";
var blobs = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "..", "artifacts", "dev", "blobs"));

// The search store is PostgreSQL unless Prism:Rag:AppHost:Search=qdrant asks for Qdrant in a container of its own, as the
// end-to-end suite on Qdrant does (WP-5.13); its plugin is enabled and selected on both hosts. The PostgreSQL store stays
// enabled, as the source a migration copies from, with its connection string under its own settings. The plugins the
// model adds are enabled from index 100, past the hosts' own lists in their development settings.
var qdrant = string.Equals(builder.Configuration["Prism:Rag:AppHost:Search"], "qdrant", StringComparison.OrdinalIgnoreCase)
    ? builder.AddContainer("qdrant", "qdrant/qdrant", "v1.20.4")
        .WithEndpoint(targetPort: 6334, name: "grpc", scheme: "http")
        .WithHttpEndpoint(targetPort: 6333, name: "http")
        .WithHttpHealthCheck("/readyz", endpointName: "http")
    : null;

IResourceBuilder<T> Search<T>(IResourceBuilder<T> host)
    where T : IResourceWithEnvironment, IResourceWithWaitSupport => qdrant is null
    ? host.WithEnvironment(SearchConnection, database.Resource.ConnectionStringExpression)
    : host.WithEnvironment("Prism__Rag__Plugins__Catalogue__search.postgres__ConnectionString", database.Resource.ConnectionStringExpression)
        .WithEnvironment("Prism__Rag__Plugins__Load__Enabled__100", "search.qdrant")
        .WithEnvironment(SearchProvider, "qdrant")
        .WithEnvironment("Prism__Rag__Plugins__SearchIndex__Options__Endpoint", qdrant.GetEndpoint("grpc"))
        .WaitFor(qdrant);

// The scale-out providers of WP-9.6, each in a container of its own when the model is asked for it, as the provider
// matrix of the end-to-end suite does: Prism:Rag:AppHost:Storage=s3 (an S3-compatible server), Prism:Rag:AppHost:Queue=nats
// (NATS JetStream, with the jobs' rows still in PostgreSQL) and Prism:Rag:AppHost:Cache=valkey (the second level of the
// caches, and the leases). The S3 server's key is made for this run, so that none is written down.
var objectKey = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
var objectStore = string.Equals(builder.Configuration["Prism:Rag:AppHost:Storage"], "s3", StringComparison.OrdinalIgnoreCase)
    ? builder.AddContainer("objectstore", "rustfs/rustfs", "1.0.7")
        .WithEnvironment("RUSTFS_ACCESS_KEY", "prismrag")
        .WithEnvironment("RUSTFS_SECRET_KEY", objectKey)
        .WithHttpEndpoint(targetPort: 9000, name: "s3")
        .WithHttpHealthCheck("/health", endpointName: "s3")
    : null;
var nats = string.Equals(builder.Configuration["Prism:Rag:AppHost:Queue"], "nats", StringComparison.OrdinalIgnoreCase)
    ? builder.AddContainer("nats", "nats", "2.12")
        .WithArgs("--jetstream", "--http_port", "8222")
        .WithEndpoint(targetPort: 4222, name: "client", scheme: "nats")
        .WithHttpEndpoint(targetPort: 8222, name: "monitor")
        .WithHttpHealthCheck("/healthz", endpointName: "monitor")
    : null;
var valkey = string.Equals(builder.Configuration["Prism:Rag:AppHost:Cache"], "valkey", StringComparison.OrdinalIgnoreCase)
    ? builder.AddContainer("valkey", "valkey/valkey", "8.1")
        .WithEndpoint(targetPort: 6379, name: "tcp", scheme: "tcp")
    : null;

IResourceBuilder<T> ScaleOut<T>(IResourceBuilder<T> host)
    where T : IResourceWithEnvironment, IResourceWithWaitSupport
{
    if (objectStore is not null)
    {
        host.WithEnvironment("Prism__Rag__Plugins__Load__Enabled__101", "storage.s3")
            .WithEnvironment("Prism__Rag__Plugins__BlobStore__Provider", "s3")
            .WithEnvironment("Prism__Rag__Plugins__BlobStore__Options__ServiceUrl", objectStore.GetEndpoint("s3"))
            .WithEnvironment("Prism__Rag__Plugins__BlobStore__Options__Bucket", "prismrag")
            .WithEnvironment("Prism__Rag__Plugins__BlobStore__Options__AccessKeyId", "prismrag")
            .WithEnvironment("Prism__Rag__Plugins__BlobStore__Options__SecretAccessKey", objectKey)
            .WithEnvironment("Prism__Rag__Plugins__BlobStore__Options__CreateBucket", "true")
            .WaitFor(objectStore);
    }

    if (nats is not null)
    {
        var client = nats.GetEndpoint("client");
        host.WithEnvironment("Prism__Rag__Plugins__Load__Enabled__102", "queue.nats")
            .WithEnvironment("Prism__Rag__Plugins__JobQueue__Provider", "nats")
            .WithEnvironment("Prism__Rag__Plugins__EventBus__Provider", "nats")
            .WithEnvironment("Prism__Rag__Plugins__Catalogue__queue.nats__Url", ReferenceExpression.Create($"nats://{client.Property(EndpointProperty.HostAndPort)}"))
            .WithEnvironment("Prism__Rag__Plugins__Catalogue__queue.postgres__ConnectionString", database.Resource.ConnectionStringExpression)
            .WaitFor(nats);
    }

    if (valkey is not null)
    {
        host.WithEnvironment("Prism__Rag__Plugins__Load__Enabled__103", "cache.redis")
            .WithEnvironment("Prism__Rag__Plugins__Cache__Provider", "redis")
            .WithEnvironment("Prism__Rag__Plugins__Catalogue__cache.redis__Configuration", valkey.GetEndpoint("tcp").Property(EndpointProperty.HostAndPort))
            .WaitFor(valkey);
    }

    return host;
}

var api = ScaleOut(Search(builder.AddDotnetProject("api", "../PrismRag.Api/PrismRag.Api.csproj")))
    .WithReference(database)
    .WithEnvironment(QueueConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(SecretsConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(BlobRoot, blobs)
    .WaitForCompletion(migrator)
    .WithHttpHealthCheck("/health/ready");

// A test that signs the first administrator in names the one-time code the API host takes.
if (builder.Configuration["Prism:Rag:AppHost:BootstrapCode"] is { Length: > 0 } code)
{
    api.WithEnvironment("Prism__Rag__Identity__BootstrapCode", code);
}

ScaleOut(Search(builder.AddDotnetProject("worker", "../PrismRag.Worker/PrismRag.Worker.csproj")))
    .WithReference(database)
    .WithEnvironment(QueueConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(SecretsConnection, database.Resource.ConnectionStringExpression)
    .WithEnvironment(BlobRoot, blobs)
    .WaitForCompletion(migrator)
    .WithHttpHealthCheck("/health/ready");

// The web client runs on its own development server, which passes the API paths on to the API host. A test
// of the back end alone switches it off with Prism:Rag:AppHost:Web=false.
if (!string.Equals(builder.Configuration["Prism:Rag:AppHost:Web"], "false", StringComparison.OrdinalIgnoreCase))
{
    builder.AddViteApp("web", "../../Web/prismrag-web")
        .WithReference(api)
        .WithEnvironment("PRISM_RAG_API_URL", api.GetEndpoint("http"))
        .WaitFor(api);
}

await builder.Build().RunAsync();

/// <summary>A type of this assembly for the test host to find the application model by.</summary>
internal static class AppHostAssembly;
