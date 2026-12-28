using System.CommandLine;
using System.Globalization;
using System.Text.Json;

namespace PrismRag.Cli;

/// <summary>
/// <c>admin search migrate</c>, <c>verify</c> and <c>rebuild</c> (design document 03, section 13.1), <c>admin search migrate
/// --schema</c> (C7.2), and <c>dataset reembed</c> (FR-DS-004): each starts an operation of the deployment, and with
/// <c>--wait</c> follows it to its end.
/// </summary>
internal static class SearchCommands
{
    /// <summary>How often a waiting command asks how its operation stands.</summary>
    public static TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public static Command Build(CliEnvironment environment)
    {
        var search = new Command("search", "Maintain the search store: copy it into another store, bring it to the schema of this version, compare the two, build it again.");
        search.Add(Migrate(environment));
        search.Add(Verify(environment));
        search.Add(Rebuild(environment));
        return search;
    }

    public static Command Reembed(CliEnvironment environment, Argument<string> dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var model = new Option<string>("--model") { Description = "The embedding model, as model@instance@provider.", Required = true };
        var wait = Wait();
        var command = new Command("reembed", "Embed every chunk of a dataset again with another model. Search keeps the old vectors until every document is done, then switches at once.") { dataset, model, wait };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = DatasetCommands.Api.Connect(context);
            var id = await api.DatasetIdAsync(context.Parsed.GetValue(dataset)!, cancellationToken);
            var started = await api.SendAsync(HttpMethod.Post, $"rag/v1/datasets/{id}/reembed", new { model = context.Parsed.GetValue(model) }, cancellationToken: cancellationToken);
            return await FollowAsync(context, api, started, context.Parsed.GetValue(wait), "The re-embedding", cancellationToken);
        }));
        return command;
    }

    internal static Option<bool> Wait() => new("--wait") { Description = "Follow the operation until it ends, and print its result." };

    private static Option<string> Target() => new("--target") { Description = "The provider key of the other store, such as qdrant. Its plugin must be enabled on the hosts.", Required = true };

    private static Command Migrate(CliEnvironment environment)
    {
        var target = new Option<string>("--target") { Description = "The provider key of the other store to copy into, such as qdrant. Its plugin must be enabled on the hosts." };
        var schema = new Option<bool>("--schema") { Description = "Bring every collection of the search store the hosts use to the schema of this version instead: fields are added where the store can add them, and a collection is rebuilt from its own records under its name where it cannot." };
        var wait = Wait();
        var command = new Command("migrate", "Copy every record of the search store, with its vectors, into another store; or, with --schema, bring the store to the schema of this version. A migration that stopped carries on where it was.") { target, schema, wait };
        command.SetAction(Admin(environment, wait, "The migration", context =>
        {
            var named = context.Parsed.GetValue(target);
            var toSchema = context.Parsed.GetValue(schema);
            if (toSchema == !string.IsNullOrWhiteSpace(named))
            {
                throw new CliException("Name either --target, to copy the search store into another, or --schema, to bring it to the schema of this version.");
            }

            return ("rag/v1/admin/search/migrate", toSchema ? new { schema = true } : (object)new { target = named });
        }));
        return command;
    }

    private static Command Verify(CliEnvironment environment)
    {
        var target = Target();
        var samples = new Option<int>("--samples") { Description = "How many records of each dataset to read back from the other store and compare.", DefaultValueFactory = _ => 3 };
        var wait = Wait();
        var command = new Command("verify", "Compare the search store with another: each dataset's count of records, and samples read back from the other.") { target, samples, wait };
        command.SetAction(Admin(environment, wait, "The verification", context => ("rag/v1/admin/search/verify", new { target = context.Parsed.GetValue(target), samples = context.Parsed.GetValue(samples) })));
        return command;
    }

    private static Command Rebuild(CliEnvironment environment)
    {
        var datasets = new Option<string[]>("--dataset") { Description = "A dataset to rebuild, by its id; every dataset of every workspace when none is named.", AllowMultipleArgumentsPerToken = true };
        var wait = Wait();
        var command = new Command("rebuild", "Build the search index again from the stored parsing and chunking results and the embedding cache, keeping the chunks changed by hand.") { datasets, wait };
        command.SetAction(Admin(environment, wait, "The rebuild", context => ("rag/v1/admin/search/rebuild", new { datasetIds = context.Parsed.GetValue(datasets) ?? [] })));
        return command;
    }

    internal static Func<ParseResult, CancellationToken, Task<int>> Admin(CliEnvironment environment, Option<bool> wait, string what, Func<CommandContext, (string Path, object Body)> request) =>
        CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            using var api = DatasetCommands.Api.Connect(context);
            var (path, body) = request(context);
            var started = await api.SendAsync(HttpMethod.Post, path, body, cancellationToken: cancellationToken);
            return await FollowAsync(context, api, started, context.Parsed.GetValue(wait), what, cancellationToken);
        });

    // The operation's id; with --wait, its progress as it changes and its result at its end.
    private static async Task<int> FollowAsync(CommandContext context, DatasetCommands.Api api, JsonElement started, bool wait, string what, CancellationToken cancellationToken)
    {
        var id = started.GetProperty("operationId").GetString()!;
        if (!wait)
        {
            context.Output.Result(started, $"{what} started as the operation {id}; follow it with --wait, or at /rag/v1/operations/{id}.");
            return CliExitCodes.Success;
        }

        string? said = null;
        while (true)
        {
            var operation = await api.SendAsync(HttpMethod.Get, $"rag/v1/operations/{id}", cancellationToken: cancellationToken);
            var status = operation.GetProperty("status").GetString();
            var message = operation.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
            if (message is not null && message != said)
            {
                context.Output.Message($"{operation.GetProperty("progress").GetInt32().ToString(CultureInfo.InvariantCulture)}% {message}");
                said = message;
            }

            if (status == "failed")
            {
                throw new CliException($"{what} failed: {operation.GetProperty("errorMessage").GetString()}");
            }

            if (status == "succeeded")
            {
                using var result = JsonDocument.Parse(operation.GetProperty("result").GetString() ?? "{}");
                var matches = !result.RootElement.TryGetProperty("matches", out var verdict) || verdict.ValueKind != JsonValueKind.False;
                context.Output.Result(result.RootElement.Clone(), matches ? $"{what} succeeded." : $"{what} found differences: see the datasets that do not match.");
                return matches ? CliExitCodes.Success : CliExitCodes.Failed;
            }

            await Task.Delay(PollInterval, cancellationToken);
        }
    }
}
