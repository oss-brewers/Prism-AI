using System.CommandLine;
using System.Text;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using static PrismRag.Cli.DatasetCommands;

namespace PrismRag.Cli;

/// <summary>
/// <c>assistant list</c>, <c>get</c>, <c>create</c>, <c>delete</c> and <c>ask</c> (WP-9.4): the chat assistants of the
/// current workspace, and a question asked with its answer streamed as it arrives. An assistant is named by its id or
/// its name.
/// </summary>
internal static class AssistantCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var assistant = new Command("assistant", "Manage the chat assistants of the current workspace, and ask them questions.");
        assistant.Add(List(environment));
        assistant.Add(Get(environment));
        assistant.Add(Create(environment));
        assistant.Add(Delete(environment));
        assistant.Add(Ask(environment));
        return assistant;
    }

    private static Argument<string> AssistantArgument() => new("assistant") { Description = "The assistant's id or name." };

    internal static Task<string> AssistantIdAsync(Api api, string named, CancellationToken cancellationToken) =>
        api.IdOfAsync("api/v1/assistants?limit=200", named, "assistant", "prism-rag assistant list", cancellationToken);

    private static Command List(CliEnvironment environment)
    {
        var command = new Command("list", "List the assistants you can see in the current workspace.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var page = await api.SendAsync(HttpMethod.Get, "api/v1/assistants?limit=200", cancellationToken: cancellationToken);
            context.Output.Rows(
                [.. Items(page)],
                ("Id", row => Text(row, "id")),
                ("Name", row => Text(row, "name")),
                ("Chat model", row => Text(row, "chatModel")),
                ("Datasets", row => row.TryGetProperty("datasets", out var datasets) && datasets.ValueKind == JsonValueKind.Array ? datasets.GetArrayLength().ToString(System.Globalization.CultureInfo.InvariantCulture) : "0"));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Get(CliEnvironment environment)
    {
        var assistant = AssistantArgument();
        var command = new Command("get", "Show an assistant and its settings.") { assistant };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await AssistantIdAsync(api, context.Parsed.GetValue(assistant)!, cancellationToken);
            var found = await api.SendAsync(HttpMethod.Get, $"api/v1/assistants/{id}", cancellationToken: cancellationToken);
            context.Output.Result(
                found,
                string.Join(
                    Environment.NewLine,
                    $"{Text(found, "name")} ({Text(found, "id")})",
                    $"  chat model  {Text(found, "chatModel")}",
                    $"  datasets    {string.Join(", ", Items(found.GetProperty("datasets")).Select(dataset => dataset.ValueKind == JsonValueKind.String ? dataset.GetString() : Text(dataset, "id")))}"));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Create(CliEnvironment environment)
    {
        var name = new Option<string>("--name") { Description = "The assistant's name.", Required = true };
        var datasets = new Option<string[]>("--dataset", "-d") { Description = "A dataset the assistant answers from, by id or name. Repeat for more.", AllowMultipleArgumentsPerToken = true };
        var description = new Option<string?>("--description") { Description = "What the assistant is for." };
        var model = new Option<string?>("--chat-model") { Description = "model@instance@provider; the workspace's default chat model when not given." };
        var prompt = new Option<string?>("--system-prompt") { Description = "The instructions of the assistant; the built-in ones when not given." };
        var command = new Command("create", "Create an assistant that answers from datasets.") { name, datasets, description, model, prompt };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var ids = new List<string>();
            foreach (var named in context.Parsed.GetValue(datasets) ?? [])
            {
                ids.Add(await api.DatasetIdAsync(named, cancellationToken));
            }

            var body = new Dictionary<string, object?> { ["name"] = context.Parsed.GetValue(name), ["datasets"] = ids };
            Put(body, "description", context.Parsed.GetValue(description));
            Put(body, "chatModel", context.Parsed.GetValue(model));
            Put(body, "systemPrompt", context.Parsed.GetValue(prompt));
            var created = await api.SendAsync(HttpMethod.Post, "api/v1/assistants", body, cancellationToken: cancellationToken);
            context.Output.Result(created, $"Created the assistant {Text(created, "name")} ({Text(created, "id")}).");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Delete(CliEnvironment environment)
    {
        var assistant = AssistantArgument();
        var yes = new Option<bool>("--yes", "-y") { Description = "Delete without asking; needed when no one is at the terminal." };
        var command = new Command("delete", "Delete an assistant with its conversations.") { assistant, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = Api.Connect(context);
            var id = await AssistantIdAsync(api, context.Parsed.GetValue(assistant)!, cancellationToken);
            if (!Confirmed(context, context.Parsed.GetValue(yes), $"Delete the assistant {id} with its conversations?"))
            {
                return CliExitCodes.Success;
            }

            await api.SendAsync(HttpMethod.Delete, $"api/v1/assistants/{id}", cancellationToken: cancellationToken);
            context.Output.Result(new { id, deleted = true }, $"Deleted the assistant {id}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Ask(CliEnvironment environment)
    {
        var assistant = AssistantArgument();
        var words = new Argument<string[]>("question") { Description = "The question; standard input when not given.", Arity = ArgumentArity.ZeroOrMore };
        var conversation = new Option<string?>("--conversation") { Description = "The conversation to continue; a new one when not given." };
        var mode = new Option<string?>("--mode") { Description = "naive or agentic; the assistant's own when not given." };
        var command = new Command("ask", "Ask an assistant a question and print the answer as it arrives, then its sources.") { assistant, words, conversation, mode };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var question = await QuestionAsync(context, context.Parsed.GetValue(words), cancellationToken);
            using var api = Api.Connect(context);
            var id = await AssistantIdAsync(api, context.Parsed.GetValue(assistant)!, cancellationToken);
            var request = new CompletionRequest { Question = question, Conversation = context.Parsed.GetValue(conversation), Mode = context.Parsed.GetValue(mode) };
            var json = context.Output.Format == OutputFormat.Json;
            var answer = new StringBuilder();
            var events = new List<object>();
            string? conversationId = null, message = null, finish = null;
            JsonElement citations = default;
            await foreach (var item in api.Client.Assistants.CompleteAsync(id, request, cancellationToken))
            {
                events.Add(new { @event = item.Name, data = item.Data });
                switch (item.Kind)
                {
                    case AssistantEventKind.Started:
                        conversationId = item.Conversation;
                        message = item.Message;
                        break;
                    case AssistantEventKind.Progress when !json:
                        context.Output.Message(item.Text ?? item.Name);
                        break;
                    case AssistantEventKind.Content:
                        answer.Append(item.Text);
                        if (!json)
                        {
                            await context.Environment.Out.WriteAsync((item.Text ?? string.Empty).AsMemory(), cancellationToken);
                        }

                        break;
                    case AssistantEventKind.Citations:
                        citations = item.Data;
                        break;
                    case AssistantEventKind.Completed:
                        finish = item.FinishReason;
                        break;
                    case AssistantEventKind.Error:
                        if (!json)
                        {
                            await context.Environment.Out.WriteLineAsync(cancellationToken);
                        }

                        throw new CliException($"The answer stopped: {item.Detail} ({item.Code})");
                }
            }

            if (json)
            {
                context.Output.Result(new { conversation = conversationId, message, answer = answer.ToString(), finishReason = finish, events }, string.Empty);
                return CliExitCodes.Success;
            }

            await context.Environment.Out.WriteLineAsync(cancellationToken);
            var sources = citations.ValueKind == JsonValueKind.Object && citations.TryGetProperty("citations", out var list) && list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : 0;
            context.Output.Message($"Conversation {conversationId}; {sources} citation(s). Continue it with --conversation {conversationId}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    // The words given, or standard input when none are, or a prompt when a person is there.
    internal static async Task<string> QuestionAsync(CommandContext context, string[]? words, CancellationToken cancellationToken)
    {
        if (words is { Length: > 0 })
        {
            return string.Join(' ', words);
        }

        if (context.Environment.Interactive)
        {
            return context.Output.Ask("Question");
        }

        return (await context.Environment.In.ReadToEndAsync(cancellationToken)).Trim() is { Length: > 0 } read ? read : throw new CliException("Give a question, or pass one on standard input.", CliExitCodes.Usage);
    }
}
