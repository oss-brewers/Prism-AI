using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>T10.1: the in-process binding's handler runs a request through an embedded pipeline as a server would (L06, sections 1 and 7.2): a pipeline
/// that fails before its response is a 500, one that fails after it started breaks the body the caller reads; the callbacks a pipeline registers run
/// when its response starts; a file sent, a body written without waiting and one completed early all arrive whole; and a body the caller lets go of
/// early aborts the pipeline's request.</summary>
[Trait("Category", "Unit")]
public sealed class PipelineHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Host(RequestDelegate pipeline, IServiceProvider? services = null) : IEmbeddedContextHost
    {
        public RequestDelegate Pipeline => pipeline;

        public IServiceProvider Services { get; } = services ?? new ServiceCollection().BuildServiceProvider();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private static HttpClient Client(RequestDelegate pipeline, IServiceProvider? services = null) =>
        new(new PipelineMessageHandler(new Host(pipeline, services))) { BaseAddress = new Uri("http://prism-rag.embedded/") };

    [Fact]
    public async Task A_pipeline_that_fails_before_its_response_is_a_server_error_with_no_body()
    {
        using var client = Client(context =>
        {
            context.Response.Headers["X-Half"] = "set";
            throw new InvalidOperationException("The pipeline broke.");
        });

        using var response = await client.GetAsync(new Uri("api/v1/things", UriKind.Relative), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Headers.Contains("X-Half").Should().BeFalse("the headers of a failed response are not sent");
        (await response.Content.ReadAsStringAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_pipeline_that_fails_after_its_response_started_breaks_the_body()
    {
        using var client = Client(async context =>
        {
            await context.Response.WriteAsync("data: one\n\n", context.RequestAborted);
            throw new InvalidOperationException("The stream broke.");
        });

        using var response = await client.GetAsync(new Uri("api/v1/stream", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var reading = async () => await response.Content.ReadAsStringAsync(Ct);
        (await reading.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("The stream broke.");
    }

    [Fact]
    public async Task The_callbacks_of_a_response_run_when_it_starts_last_registered_first()
    {
        var order = new List<string>();
        var completed = false;
        using var client = Client(async context =>
        {
            context.Response.OnStarting(_ =>
            {
                order.Add("first");
                context.Response.Headers["X-Started"] = "yes";
                return Task.CompletedTask;
            }, context);
            context.Response.OnStarting(_ =>
            {
                order.Add("second");
                return Task.CompletedTask;
            }, context);
            context.Response.OnCompleted(_ =>
            {
                completed = true;
                return Task.CompletedTask;
            }, context);
            context.Response.StatusCode = StatusCodes.Status201Created;
            await context.Response.StartAsync(context.RequestAborted);
            await context.Response.StartAsync(context.RequestAborted);
            await context.Response.WriteAsync("made", context.RequestAborted);
        });

        using var response = await client.PostAsync(new Uri("api/v1/things", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.GetValues("X-Started").Should().Equal("yes");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be("made");
        order.Should().Equal("second", "first");
        completed.Should().BeFalse("the handler keeps no connection to complete");
    }

    [Fact]
    public async Task A_file_sent_by_the_pipeline_arrives_from_its_offset()
    {
        var path = Path.Combine(Path.GetTempPath(), $"prism-studio-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, "0123456789" + new string('x', 100_000) + "end", Ct);
        try
        {
            using var client = Client(async context =>
            {
                var part = context.Request.Query["part"] == "tail";
                context.Response.ContentType = "text/plain";
                await context.Response.SendFileAsync(path, part ? 100_010 : 2, part ? null : 5, context.RequestAborted);
            });

            (await client.GetStringAsync(new Uri("files/1", UriKind.Relative), Ct)).Should().Be("23456");
            (await client.GetStringAsync(new Uri("files/1?part=tail", UriKind.Relative), Ct)).Should().Be("end");
            using var asked = await client.GetAsync(new Uri("files/1", UriKind.Relative), Ct);
            asked.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_body_written_without_waiting_and_one_completed_early_arrive_whole()
    {
        using var client = Client(async context =>
        {
            var body = context.Response.Body;
            (body.CanRead, body.CanSeek, body.CanWrite).Should().Be((false, false, true));
            ((Func<long>)(() => body.Length)).Should().Throw<NotSupportedException>();
            ((Func<long>)(() => body.Position)).Should().Throw<NotSupportedException>();
            ((Action)(() => body.Position = 1)).Should().Throw<NotSupportedException>();
            ((Action)(() => body.Seek(0, SeekOrigin.Begin))).Should().Throw<NotSupportedException>();
            ((Action)(() => body.SetLength(1))).Should().Throw<NotSupportedException>();
            ((Action)(() => body.ReadExactly(new byte[1], 0, 1))).Should().Throw<NotSupportedException>();
            context.Features.Get<IHttpResponseBodyFeature>()!.DisableBuffering();
            context.Features.Get<IHttpRequestBodyDetectionFeature>()!.CanHaveBody.Should().Be(context.Request.Method == "POST");

            var bytes = Encoding.UTF8.GetBytes("written, ");
            body.Write(bytes, 0, bytes.Length);
            body.Flush();
            var more = Encoding.UTF8.GetBytes("then more");
#pragma warning disable CA1835 // The array overload is the one under test: a pipeline may write either way.
            await body.WriteAsync(more, 0, more.Length, context.RequestAborted);
#pragma warning restore CA1835
            await context.Response.CompleteAsync();
        });

        (await client.GetStringAsync(new Uri("plain", UriKind.Relative), Ct)).Should().Be("written, then more");
        using var posted = await client.PostAsync(new Uri("plain", UriKind.Relative), new StringContent("x"), Ct);
        (await posted.Content.ReadAsStringAsync(Ct)).Should().Be("written, then more");
    }

    [Fact]
    public async Task A_body_read_as_a_stream_reads_and_letting_it_go_early_aborts_the_request()
    {
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = Client(async context =>
        {
            context.RequestAborted.Register(() => aborted.TrySetResult());
            await context.Response.WriteAsync("first part;", context.RequestAborted);
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });

        using var response = await client.GetAsync(new Uri("long", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        var stream = await response.Content.ReadAsStreamAsync(Ct);
        (stream.CanRead, stream.CanSeek, stream.CanWrite).Should().Be((true, false, false));
        ((Func<long>)(() => stream.Length)).Should().Throw<NotSupportedException>();
        ((Func<long>)(() => stream.Position)).Should().Throw<NotSupportedException>();
        ((Action)(() => stream.Position = 0)).Should().Throw<NotSupportedException>();
        ((Action)(() => stream.Seek(0, SeekOrigin.Begin))).Should().Throw<NotSupportedException>();
        ((Action)(() => stream.SetLength(0))).Should().Throw<NotSupportedException>();
        ((Action)(() => stream.Write([1], 0, 1))).Should().Throw<NotSupportedException>();

        var buffer = new byte[5];
        stream.ReadExactly(buffer, 0, 5);
        Encoding.UTF8.GetString(buffer).Should().Be("first");
        var rest = new byte[6];
        await stream.ReadExactlyAsync(rest, 0, 6, Ct);
        Encoding.UTF8.GetString(rest).Should().Be(" part;");

        await stream.DisposeAsync();
        await stream.DisposeAsync();
        await aborted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task A_request_without_an_address_or_a_host_without_services_is_refused()
    {
        using var handler = new PipelineMessageHandler(new Host(_ => Task.CompletedTask));
        using var invoker = new HttpMessageInvoker(handler);
        using var nowhere = new HttpRequestMessage(HttpMethod.Get, (Uri?)null);
        var send = async () => await invoker.SendAsync(nowhere, Ct);
        (await send.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("The request has no address.");

        using var broken = Client(_ => Task.CompletedTask, new NoServices());
        var call = async () => await broken.GetAsync(new Uri("x", UriKind.Relative), Ct);
        await call.Should().ThrowAsync<InvalidOperationException>("a host that cannot make a scope fails the request, not the caller's thread");
    }

    [Fact]
    public async Task The_headers_of_a_request_and_its_content_reach_the_pipeline_and_the_responses_come_back()
    {
        using var client = Client(async context =>
        {
            context.Response.Headers.ETag = "\"v1\"";
            context.Response.Headers.ContentLanguage = "en-GB";
            context.Response.Headers["X-Saw"] = $"{context.Request.Headers["If-Match"]}|{context.Request.ContentType}|{context.Request.Path.Value}|{context.Request.QueryString}";
            await context.Response.WriteAsync("ok", context.RequestAborted);
        });
        using var request = new HttpRequestMessage(HttpMethod.Put, "api/v1/a%20b?x=1") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("If-Match", "\"v0\"");

        using var response = await client.SendAsync(request, Ct);

        response.Headers.GetValues("X-Saw").Single().Should().Be("\"v0\"|application/json; charset=utf-8|/api/v1/a b|?x=1");
        response.Headers.ETag!.Tag.Should().Be("\"v1\"");
        response.Content.Headers.ContentLanguage.Should().Equal("en-GB");
    }
}
