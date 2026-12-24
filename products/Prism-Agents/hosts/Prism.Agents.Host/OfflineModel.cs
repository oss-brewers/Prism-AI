using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Gateway;
using Prism.Gateway.Providers;
using Prism.Gateway.Testing;

namespace Prism.Agents.Host;

/// <summary>FOR DEVELOPMENT AND SMOKE TESTS ONLY. <c>Prism:Agents:Host:OfflineModel:Enabled</c> = <c>true</c> replaces every model provider of Prism
/// Gateway by a scripted provider of its testing package, under the connection <c>anthropic</c>, whose model answers from rules instead of a
/// vendor: it calls <c>refund_order</c> when the user asks for a refund, <c>order_status</c> when they ask about an order, and repeats the last tool
/// result once a tool has answered. Nothing leaves the machine and no key is needed, so that a deployment's smoke test can start a run, approve a
/// tool call and see the run end. It is off by default, and the host refuses to start with it in any environment but <c>Development</c>
/// (<see cref="RequireDevelopment"/>); every answer says that it comes from the offline model.</summary>
public static partial class OfflineModel
{
    /// <summary>The setting that switches it on.</summary>
    public const string EnabledKey = "Prism:Agents:Host:OfflineModel:Enabled";

    /// <summary>The connection the scripted provider takes the place of.</summary>
    public const string Connection = "anthropic";

    /// <summary>The model it answers as: the example agent's.</summary>
    public const string Model = "claude-sonnet-5-5";

    /// <summary>The words every answer of the offline model begins with.</summary>
    public const string Marker = "[offline model, development only]";

    /// <summary>Whether the configuration switches it on.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <returns>True when it is on.</returns>
    public static bool IsEnabled(IConfiguration configuration) => configuration.GetValue(EnabledKey, false);

    /// <summary>Refuses the offline model outside the development environment.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="environmentName">The host's environment.</param>
    /// <exception cref="InvalidOperationException">It is on and the environment is not <c>Development</c>.</exception>
    public static void RequireDevelopment(IConfiguration configuration, string environmentName)
    {
        if (IsEnabled(configuration) && !string.Equals(environmentName, "Development", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{EnabledKey} is true and the environment is {environmentName}: the offline model is for development and smoke tests only. Remove the setting, or start in the Development environment.");
        }
    }

    /// <summary>When the configuration switches it on, replaces the gateway's model providers by the scripted one; otherwise changes nothing.</summary>
    /// <param name="gateway">The gateway's builder.</param>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The builder.</returns>
    public static PrismGatewayBuilder UseOfflineModelWhenEnabled(this PrismGatewayBuilder gateway, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        if (!IsEnabled(configuration))
        {
            return gateway;
        }

        var scripted = new ScriptedModelProvider(Connection);
        scripted.SetChatClient(Model, new RuleChatClient());
        gateway.Services.RemoveAll<IModelProvider>();
        return gateway.AddModelProvider(scripted);
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Number();

    /// <summary>Answers from rules, with no state of its own, so that any number of runs, in any order and in any process, get the same answers.</summary>
    private sealed class RuleChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var sent = messages.ToList();
            var message = Answer(sent, options);
            return Task.FromResult(new ChatResponse(message)
            {
                ModelId = Model,
                FinishReason = message.Contents.OfType<FunctionCallContent>().Any() ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop,
                Usage = new UsageDetails { InputTokenCount = 10 * sent.Count, OutputTokenCount = 10, TotalTokenCount = (10 * sent.Count) + 10 },
                ResponseId = $"offline-{Guid.NewGuid():N}",
            });
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (var update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }

        private static ChatMessage Answer(List<ChatMessage> sent, ChatOptions? options)
        {
            // A tool has answered: say what it returned.
            if (sent.LastOrDefault() is { } last && last.Contents.OfType<FunctionResultContent>().LastOrDefault() is { } result)
            {
                return new ChatMessage(ChatRole.Assistant, $"{Marker} {Inner(Text(result.Result))}");
            }

            var question = sent.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            var order = Number().Match(question) is { Success: true } match ? match.Value : "42";
            var tools = options?.Tools?.Select(t => t.Name).ToHashSet(StringComparer.Ordinal) ?? [];
            if (tools.Contains(ExampleTools.RefundOrder) && question.Contains("refund", StringComparison.OrdinalIgnoreCase))
            {
                return Call(ExampleTools.RefundOrder, new Dictionary<string, object?> { ["order"] = order, ["amount"] = 25.00m });
            }

            if (tools.Contains(ExampleTools.OrderStatus) && question.Contains("order", StringComparison.OrdinalIgnoreCase))
            {
                return Call(ExampleTools.OrderStatus, new Dictionary<string, object?> { ["order"] = order });
            }

            return new ChatMessage(ChatRole.Assistant, string.Create(CultureInfo.InvariantCulture, $"{Marker} I received {question.Length} characters and have no tool for them."));
        }

        private static ChatMessage Call(string tool, Dictionary<string, object?> arguments) =>
            new(ChatRole.Assistant, [new FunctionCallContent($"call_{tool}_{Guid.NewGuid():N}", tool, arguments)]);

        private static string Text(object? value) => value switch
        {
            null => string.Empty,
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString() ?? string.Empty,
            _ => value.ToString() ?? string.Empty,
        };

        // The runtime gives a model a tool's result inside a block that marks it as data; the answer shows what is inside.
        private static string Inner(string text)
        {
            var open = text.IndexOf('>', StringComparison.Ordinal);
            var close = text.LastIndexOf("</", StringComparison.Ordinal);
            return text.StartsWith('<') && open > 0 && close > open ? text[(open + 1)..close].Trim() : text.Trim();
        }
    }
}
