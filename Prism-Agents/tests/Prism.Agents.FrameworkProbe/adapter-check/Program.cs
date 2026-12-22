using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;

// Extra check, outside the two pinned libraries.
// Question: when history is replayed and its FunctionCallContent items carry InformationalOnly = true
// (FunctionInvokingChatClient sets that on every call it handled), does the OpenAI adapter still send the call?
// No request leaves the process: CaptureHandler answers in memory and records the request body.

foreach (Type t in new[] { typeof(IChatClient), typeof(OpenAIClientExtensions), typeof(OpenAIClient) })
{
    Assembly asm = t.Assembly;
    Console.WriteLine($"{asm.GetName().Name}: {asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}");
}

foreach (string api in new[] { "chat-completions", "responses" })
{
    foreach (bool informationalOnly in new[] { false, true })
    {
        var handler = new CaptureHandler();
        var options = new OpenAIClientOptions
        {
            Transport = new HttpClientPipelineTransport(new HttpClient(handler)),
            Endpoint = new Uri("http://in-memory.invalid/v1"),
        };
        var openai = new OpenAIClient(new ApiKeyCredential("not-a-real-key"), options);
        IChatClient chat = api == "chat-completions"
            ? openai.GetChatClient("model-x").AsIChatClient()
            : openai.GetResponsesClient().AsIChatClient("model-x");

        var history = new List<ChatMessage>
        {
            new(ChatRole.User, "What does tool A say for 7?"),
            new(ChatRole.Assistant, [new FunctionCallContent("call_h1", "toolA", new Dictionary<string, object?> { ["x"] = 7 }) { InformationalOnly = informationalOnly }]),
            new(ChatRole.Tool, [new FunctionResultContent("call_h1", "A(7)")]),
        };

        Console.WriteLine();
        Console.WriteLine($"--- adapter={api} | FunctionCallContent.InformationalOnly={informationalOnly}");
        try
        {
            ChatResponse response = await chat.GetResponseAsync(history);
            Console.WriteLine($"    adapter returned: {response.Text}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"    adapter threw after sending: {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}");
        }

        Console.WriteLine($"    requests captured: {handler.Requests.Count}");
        foreach ((string url, string body) in handler.Requests)
        {
            Console.WriteLine($"    POST {url}");
            Console.WriteLine($"    body: {body}");
            using JsonDocument doc = JsonDocument.Parse(body);
            bool hasCall = body.Contains("call_h1", StringComparison.Ordinal) && (body.Contains("\"tool_calls\"", StringComparison.Ordinal) || body.Contains("\"function_call\"", StringComparison.Ordinal));
            bool hasResult = body.Contains("\"tool\"", StringComparison.Ordinal) || body.Contains("function_call_output", StringComparison.Ordinal);
            Console.WriteLine($"    OBSERVED: request carries the function call: {hasCall}; request carries the function result: {hasResult}");
        }
    }
}

internal sealed class CaptureHandler : HttpMessageHandler
{
    public List<(string Url, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        string path = request.RequestUri!.AbsolutePath;
        Requests.Add((request.RequestUri.ToString(), body));

        string reply = path.EndsWith("/chat/completions", StringComparison.Ordinal)
            ? """{"id":"chatcmpl-1","object":"chat.completion","created":1700000000,"model":"model-x","choices":[{"index":0,"message":{"role":"assistant","content":"ok from fake chat completions"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}"""
            : """{"id":"resp_1","object":"response","created_at":1700000000,"status":"completed","model":"model-x","output":[{"type":"message","id":"msg_1","status":"completed","role":"assistant","content":[{"type":"output_text","text":"ok from fake responses","annotations":[]}]}],"usage":{"input_tokens":1,"output_tokens":1,"total_tokens":2}}""";

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
    }
}
