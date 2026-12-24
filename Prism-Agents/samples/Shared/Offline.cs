// Lets a sample run with no key and no network: a scripted model of Prism Gateway's testing package stands in for the vendor's, under the
// same connection and model names, so the sample's own code is what it would be against the real model. Compiled into each sample that
// links it; not part of any package.
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Gateway;
using Prism.Gateway.Providers;
using Prism.Gateway.Testing;

/// <summary>A scripted model in place of Anthropic's when configuration holds no key (<c>Prism:Gateway:Secrets:anthropic</c>).</summary>
internal static class Offline
{
    /// <summary>The text in a scripted answer that is replaced by the result of the last tool call the model was sent, so that an offline
    /// answer shows what the tool returned.</summary>
    public const string ToolResult = "{tool-result}";

    /// <summary>The configuration key of the Anthropic connection's secret; a sample runs against the real model when it holds a key.</summary>
    public const string KeySetting = "Prism:Gateway:Secrets:anthropic";

    /// <summary>Whether the sample answers from a scripted model: no key is configured.</summary>
    public static bool IsOffline(IConfiguration configuration) => string.IsNullOrEmpty(configuration[KeySetting]);

    /// <summary>With no key, replaces the gateway's model providers by a scripted provider named <c>anthropic</c> whose model
    /// <paramref name="model"/> answers <paramref name="script"/> in order; with a key, changes nothing.</summary>
    public static PrismGatewayBuilder UseScriptedModelWhenNoKey(this PrismGatewayBuilder builder, IConfiguration configuration, string model,
        params ScriptedResponse[] script)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!IsOffline(configuration))
        {
            return builder;
        }

        return builder.UseScriptedModelWhenNoKey(configuration, model, out var client).Enqueue(client, script);
    }

    /// <summary>As the other overload, and gives the scripted model (null with a key), so that the sample can add to its script later, once it
    /// knows what the answers name, such as a file's identifier.</summary>
    public static PrismGatewayBuilder UseScriptedModelWhenNoKey(this PrismGatewayBuilder builder, IConfiguration configuration, string model, out ScriptedChatClient? script)
    {
        ArgumentNullException.ThrowIfNull(builder);
        script = null;
        if (!IsOffline(configuration))
        {
            return builder;
        }

        script = new ScriptedChatClient();
        var scripted = new ScriptedModelProvider("anthropic");
        scripted.SetChatClient(model, new ToolResultEcho(script));
        builder.Services.RemoveAll<IModelProvider>();
        builder.AddModelProvider(scripted);
        return builder;
    }

    private static PrismGatewayBuilder Enqueue(this PrismGatewayBuilder builder, ScriptedChatClient? client, ScriptedResponse[] script)
    {
        client?.Enqueue(script);
        return builder;
    }

    /// <summary>A scripted answer: text.</summary>
    public static ScriptedResponse Answer(string text) => ScriptedResponse.WithText(text);

    /// <summary>A scripted answer: one tool call.</summary>
    public static ScriptedResponse Call(string tool, object arguments, string? callId = null) =>
        ScriptedResponse.WithToolCall(tool, ScriptedJson.Arguments(arguments), callId ?? $"call_{tool}_{Guid.NewGuid():N}");

    /// <summary>Replaces <see cref="ToolResult"/> in an answer by the text of the last tool result the model was sent.</summary>
    private sealed class ToolResultEcho(IChatClient inner) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var sent = messages.ToList();
            var response = await base.GetResponseAsync(sent, options, cancellationToken);
            return Echo(sent, response);
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var sent = messages.ToList();
            var updates = new List<ChatResponseUpdate>();
            await foreach (var update in base.GetStreamingResponseAsync(sent, options, cancellationToken))
            {
                updates.Add(update);
            }

            foreach (var update in Echo(sent, updates.ToChatResponse()).ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        private static ChatResponse Echo(List<ChatMessage> sent, ChatResponse response)
        {
            if (!response.Text.Contains(ToolResult, StringComparison.Ordinal))
            {
                return response;
            }

            var result = sent.SelectMany(m => m.Contents).OfType<FunctionResultContent>().LastOrDefault()?.Result?.ToString() ?? string.Empty;
            var text = response.Text.Replace(ToolResult, Untrusted.Inner(result), StringComparison.Ordinal);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
            {
                ModelId = response.ModelId,
                FinishReason = response.FinishReason,
                Usage = response.Usage,
                ResponseId = response.ResponseId,
            };
        }
    }

    /// <summary>The runtime gives a model a tool's result inside a block that marks it as data; the echo shows only what is inside.</summary>
    private static class Untrusted
    {
        public static string Inner(string text)
        {
            var open = text.IndexOf('>', StringComparison.Ordinal);
            var close = text.LastIndexOf("</", StringComparison.Ordinal);
            return text.StartsWith('<') && open > 0 && close > open ? text[(open + 1)..close].Trim() : text.Trim();
        }
    }
}
