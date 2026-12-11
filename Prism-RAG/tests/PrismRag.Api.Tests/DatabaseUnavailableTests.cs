using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Npgsql;
using PrismRag.Client;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Api.Tests;

[CollectionDefinition(Name)]
public sealed class DatabaseUnavailableCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Database unavailable";
}

/// <summary>
/// A request while PostgreSQL does not answer ends quickly with a 503 problem (D-R1-03, NFR-AVAIL-008): found by the
/// chaos suite of WP-9.9, where <c>GET /api/v1/datasets</c> with the database paused ended with a 500 after 60 seconds. The
/// host reaches its database through a proxy that, once paused, holds every byte and answers no new connection, as a
/// paused server does.
/// </summary>
[Trait("Category", "Component")]
[Collection(DatabaseUnavailableCollection.Name)]
public sealed class DatabaseUnavailableTests(PostgresFixture server)
{
    private const string Email = "paused-owner@example.com";

    /// <summary>Well within the chaos test's bound of 60 seconds.</summary>
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(15);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_request__while_the_database_does_not_answer__ends_with_a_503_problem_within_the_bound__and_works_again_after()
    {
        string database;
        await using (var migrating = await ApiTestHost.StartAsync(server, cancellationToken: Cancellation))
        {
            database = migrating.Database;
        }

        await using var proxy = PausableProxy.Start(database);
        // On a port, as Kestrel serves a deployment: the answer reaches the client as soon as it is complete.
        await using var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions { Database = proxy.ConnectionString, OnPort = true }, Cancellation);
        using var client = await KeyClientAsync(host);
        (await DatasetsAsync(client)).Status.Should().Be(HttpStatusCode.OK);

        proxy.Pause();
        var clock = Stopwatch.StartNew();
        var during = await DatasetsAsync(client);
        var took = clock.Elapsed;
        proxy.Resume();
        TestContext.Current.TestOutputHelper?.WriteLine($"With the database paused: {during.Status} after {took.TotalSeconds:0.00} s");

        took.Should().BeLessThan(_bound, "a request does not hang on a database that does not answer ({0} after {1})", during.Status, took);
        during.Status.Should().Be(HttpStatusCode.ServiceUnavailable, during.Body);
        JsonDocument.Parse(during.Body).RootElement.GetProperty("code").GetString().Should().Be("database.unavailable");
        await Eventually.BecomesTrueAsync(async () => (await DatasetsAsync(client)).Status == HttpStatusCode.OK, "the host works again once the database answers", TimeSpan.FromSeconds(30), cancellationToken: Cancellation);
    }

    private static async Task<(HttpStatusCode Status, string Body)> DatasetsAsync(PrismRagClient client)
    {
        using var response = await client.Http.GetAsync(new Uri("api/v1/datasets?limit=5", UriKind.Relative), Cancellation);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation));
    }

    // An API key of the platform administrator's personal workspace, as the chaos suite calls with.
    private static async Task<PrismRagClient> KeyClientAsync(ApiTestHost host)
    {
        using var owner = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler(), MaxRetries = 0 });
        await owner.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: Cancellation);
        await owner.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        List<Generated.WorkspaceResponse> workspaces = [];
        await Eventually.BecomesTrueAsync(
            async () => (workspaces = (await owner.V1.Workspaces.GetAsync(cancellationToken: Cancellation))!).Count == 1,
            "the personal workspace follows from the registration event",
            cancellationToken: Cancellation);
        owner.Workspace = workspaces[0].Id;
        using var created = await owner.Http.PostAsJsonAsync(new Uri("api/v1/api-keys", UriKind.Relative), new { name = "paused", scopes = new[] { "datasets:read" } }, Cancellation);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
        var secret = (await created.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("secret").GetString();
        return PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler(), MaxRetries = 0, ApiKey = secret });
    }

    /// <summary>
    /// A TCP proxy on this machine to the database. Paused, it stops passing bytes either way and leaves new connections
    /// unanswered, as a paused server leaves them; resumed, it passes what it held.
    /// </summary>
    private sealed class PausableProxy : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly string _upstreamHost;
        private readonly int _upstreamPort;
        private readonly List<TcpClient> _clients = [];
        private volatile TaskCompletionSource _running = CompletedSource();
        private Task _accepting = Task.CompletedTask;

        private PausableProxy(string upstreamHost, int upstreamPort)
        {
            _upstreamHost = upstreamHost;
            _upstreamPort = upstreamPort;
        }

        public string ConnectionString { get; private set; } = string.Empty;

        public static PausableProxy Start(string database)
        {
            var target = new NpgsqlConnectionStringBuilder(database);
            var proxy = new PausableProxy(target.Host!, target.Port);
            proxy._listener.Start();
            target.Host = "127.0.0.1";
            target.Port = ((IPEndPoint)proxy._listener.LocalEndpoint).Port;
            proxy.ConnectionString = target.ConnectionString;
            proxy._accepting = proxy.AcceptAsync();
            return proxy;
        }

        public void Pause() => _running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Resume() => _running.TrySetResult();

        public async ValueTask DisposeAsync()
        {
            Resume();
            await _stop.CancelAsync();
            _listener.Dispose();
            lock (_clients)
            {
                foreach (var client in _clients)
                {
                    client.Dispose();
                }
            }

            await _accepting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _stop.Dispose();
        }

        private static TaskCompletionSource CompletedSource()
        {
            var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            source.SetResult();
            return source;
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient downstream;
                try
                {
                    downstream = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }

                _ = Task.Run(() => ServeAsync(downstream));
            }
        }

        private async Task ServeAsync(TcpClient downstream)
        {
            var upstream = new TcpClient();
            lock (_clients)
            {
                _clients.Add(downstream);
                _clients.Add(upstream);
            }

            try
            {
                // A connection made while paused is accepted and not answered until the proxy resumes.
                await _running.Task.WaitAsync(_stop.Token);
                await upstream.ConnectAsync(_upstreamHost, _upstreamPort, _stop.Token);
                await Task.WhenAll(PumpAsync(downstream.GetStream(), upstream.GetStream()), PumpAsync(upstream.GetStream(), downstream.GetStream()));
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or IOException or ObjectDisposedException)
            {
                // The connection ended, or the proxy stopped.
            }
            finally
            {
                downstream.Dispose();
                upstream.Dispose();
            }
        }

        private async Task PumpAsync(NetworkStream from, NetworkStream to)
        {
            var buffer = new byte[16 * 1024];
            while (true)
            {
                var read = await from.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                {
                    to.Socket.Shutdown(SocketShutdown.Send);
                    return;
                }

                await _running.Task.WaitAsync(_stop.Token);
                await to.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
            }
        }
    }
}
