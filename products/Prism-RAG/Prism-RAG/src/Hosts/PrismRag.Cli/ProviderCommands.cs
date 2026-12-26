using System.CommandLine;
using System.Globalization;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Cli;

/// <summary>
/// <c>provider catalog</c>, <c>provider instance</c>, <c>provider models</c> and <c>provider default</c>: the model
/// providers of the current workspace (FR-MOD-003…010). Owners and admins manage them; every member reads the
/// catalogue and the defaults.
/// </summary>
internal static class ProviderCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var provider = new Command("provider", "Connect model providers to the current workspace, choose their models and the workspace's default models.");
        provider.Add(Catalog(environment));
        provider.Add(Instances(environment));
        provider.Add(Models(environment));
        provider.Add(Defaults(environment));
        return provider;
    }

    /// <summary>The workspace's instance named by its id or its name; a name two instances share must be given as an id.</summary>
    internal static async Task<ProviderInstanceResponse> FindInstanceAsync(ConnectedClient connected, CommandContext context, string wanted, CancellationToken cancellationToken)
    {
        var instances = await connected.Client.V1.ProviderInstances.GetAsync(cancellationToken: cancellationToken) ?? [];
        if (Guid.TryParse(wanted, out var id) && instances.FirstOrDefault(instance => instance.Id == id) is { } byId)
        {
            return byId;
        }

        var named = instances.Where(instance => string.Equals(instance.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        return named.Count switch
        {
            1 => named[0],
            0 => throw new CliException($"The workspace has no provider instance '{wanted}'. See its instances with: prism-rag provider instance list{context.ProfileArgument}"),
            _ => throw new CliException($"Several instances are named '{wanted}'. Give the id of the one you mean, as prism-rag provider instance list shows it.", CliExitCodes.Usage),
        };
    }

    private static Guid IdOf(ProviderInstanceResponse instance) => instance.Id ?? throw new CliException("The deployment answered an instance without an id.");

    private static Command Catalog(CliEnvironment environment)
    {
        var command = new Command("catalog", "List the model providers this deployment can connect to, with what they can do.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var providers = await connected.Client.V1.ModelProviders.GetAsync(cancellationToken: cancellationToken) ?? [];
            context.Output.Rows(
                [.. providers.Select(provider => new { id = provider.Id, name = provider.DisplayName, capabilities = provider.Capabilities ?? [], regions = provider.Regions ?? [] })],
                ("Id", row => row.id),
                ("Name", row => row.name),
                ("Capabilities", row => string.Join(", ", row.capabilities)),
                ("Regions", row => string.Join(", ", row.regions)));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Instances(CliEnvironment environment)
    {
        var instance = new Command("instance", "List, add, check and remove the workspace's provider instances: a provider with its address, key and settings.");
        instance.Add(ListInstances(environment));
        instance.Add(AddInstance(environment));
        instance.Add(CheckInstance(environment));
        instance.Add(RemoveInstance(environment));
        return instance;
    }

    private static Command ListInstances(CliEnvironment environment)
    {
        var command = new Command("list", "List the workspace's provider instances.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var instances = await connected.Client.V1.ProviderInstances.GetAsync(cancellationToken: cancellationToken) ?? [];
            context.Output.Rows(
                [.. instances.Select(item => new { id = item.Id, provider = item.ProviderId, name = item.Name, baseUrl = item.BaseUrl, region = item.Region, credential = item.CredentialHint })],
                ("Id", row => row.id?.ToString()),
                ("Provider", row => row.provider),
                ("Name", row => row.name),
                ("Base URL", row => row.baseUrl),
                ("Region", row => row.region),
                ("Key", row => row.credential));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command AddInstance(CliEnvironment environment)
    {
        var provider = new Argument<string>("provider") { Description = "The provider's id, as provider catalog shows it, such as openai." };
        var name = new Option<string>("--name") { Description = "The instance's name, such as main; a model reference names it.", Required = true };
        // System.CommandLine has no converter of its own for a Uri; without this parser the option fails at run time.
        var baseUrl = new Option<Uri?>("--base-url")
        {
            Description = "The provider's address, where it is not the provider's own.",
            CustomParser = result =>
            {
                var text = result.Tokens.Count == 1 ? result.Tokens[0].Value : string.Empty;
                if (Uri.TryCreate(text, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp))
                {
                    return address;
                }

                result.AddError($"'{text}' is not the address of a provider, such as https://api.example.com/v1.");
                return null;
            },
        };
        var region = new Option<string?>("--region") { Description = "The provider's region, where it has regions." };
        var settings = new Option<string[]>("--setting")
        {
            Description = "A setting of the provider, as name=value, such as organisation=acme. Repeat for more.",
            AllowMultipleArgumentsPerToken = true,
        };
        var keyFromStandardInput = new Option<bool>("--api-key-stdin") { Description = "Read the provider's API key from standard input." };
        var command = new Command("add", "Add a provider instance to the workspace. Its key is kept in the deployment's secret store and never shown again.")
        {
            provider, name, baseUrl, region, settings, keyFromStandardInput,
        };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var setting in context.Parsed.GetValue(settings) ?? [])
            {
                var split = setting.IndexOf('=', StringComparison.Ordinal);
                if (split <= 0)
                {
                    throw new CliException($"Write a setting as name=value, not '{setting}'.", CliExitCodes.Usage);
                }

                values[setting[..split]] = setting[(split + 1)..];
            }

            var apiKey = context.Parsed.GetValue(keyFromStandardInput) ? context.ReadSecret(true, "API key", "API key", "--api-key-stdin") : null;
            using var connected = context.Connect(profile);
            var created = await connected.Client.V1.ProviderInstances.PostAsync(
                new CreateProviderInstanceRequest
                {
                    ProviderId = context.Parsed.GetValue(provider),
                    Name = context.Parsed.GetValue(name),
                    BaseUrl = context.Parsed.GetValue(baseUrl)?.ToString(),
                    Region = context.Parsed.GetValue(region),
                    Settings = values.Count > 0 ? new CreateProviderInstanceRequest_settings { AdditionalData = values } : null,
                    ApiKey = apiKey,
                },
                cancellationToken: cancellationToken);
            context.Output.Result(
                new { id = created?.Id, provider = created?.ProviderId, name = created?.Name, credential = created?.CredentialHint },
                $"Added the instance {created?.Name} of {created?.ProviderId} ({created?.Id}). Check it with: prism-rag provider instance check {created?.Name}{context.ProfileArgument}");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command CheckInstance(CliEnvironment environment)
    {
        var target = new Argument<string>("instance") { Description = "The instance's id or name." };
        var command = new Command("check", "Check that the deployment reaches the provider with the instance's address and key.") { target };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var instance = await FindInstanceAsync(connected, context, context.Parsed.GetValue(target)!, cancellationToken);
            var check = await connected.Client.V1.ProviderInstances[IdOf(instance)].Check.PostAsync(cancellationToken: cancellationToken);
            var succeeded = check?.Succeeded == true;
            context.Output.Result(
                new { instance = instance.Name, succeeded, message = check?.Message, latencyMilliseconds = check?.LatencyMilliseconds },
                succeeded
                    ? $"{instance.Name} answered in {check?.LatencyMilliseconds?.ToString("0", CultureInfo.InvariantCulture)} ms."
                    : $"{instance.Name} could not be reached: {check?.Message}");
            return succeeded ? CliExitCodes.Success : CliExitCodes.Failed;
        }));
        return command;
    }

    private static Command RemoveInstance(CliEnvironment environment)
    {
        var target = new Argument<string>("instance") { Description = "The instance's id or name." };
        var yes = new Option<bool>("--yes", "-y") { Description = "Remove without asking; needed when no one is at the terminal." };
        var command = new Command("remove", "Remove a provider instance: its models stop working, and a default model of it is reset.") { target, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var instance = await FindInstanceAsync(connected, context, context.Parsed.GetValue(target)!, cancellationToken);
            if (!Confirmed(context, context.Parsed.GetValue(yes), $"Remove the instance {instance.Name}? Its models stop working at once.", "remove the instance"))
            {
                return CliExitCodes.Success;
            }

            await connected.Client.V1.ProviderInstances[IdOf(instance)].DeleteAsync(cancellationToken: cancellationToken);
            context.Output.Result(new { id = instance.Id, removed = true }, $"Removed the instance {instance.Name}.");
            return CliExitCodes.Success;
        }));
        return command;
    }

    /// <summary>Whether to go on with something that cannot be undone: yes was given, or a person said so.</summary>
    internal static bool Confirmed(CommandContext context, bool yes, string question, string what)
    {
        if (yes)
        {
            return true;
        }

        if (!context.Environment.Interactive)
        {
            throw new CliException($"Pass --yes to {what} without a prompt.", CliExitCodes.Usage);
        }

        if (context.Output.Confirm(question))
        {
            return true;
        }

        context.Output.Message("Nothing was changed.");
        return false;
    }

    private static Command Models(CliEnvironment environment)
    {
        var models = new Command("models", "List an instance's models, enable or disable them, and add or remove models by hand.");
        var instance = () => new Argument<string>("instance") { Description = "The instance's id or name." };
        var model = () => new Argument<string>("model") { Description = "The model's name, as provider models list shows it." };

        var listInstance = instance();
        var refresh = new Option<bool>("--refresh") { Description = "Ask the provider again rather than use the models it listed last." };
        var list = new Command("list", "List an instance's models: discovered, preset or added by hand, enabled or not.") { listInstance, refresh };
        list.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var found = await FindInstanceAsync(connected, context, context.Parsed.GetValue(listInstance)!, cancellationToken);
            var listed = await connected.Client.V1.ProviderInstances[IdOf(found)].Models.GetAsync(configuration => configuration.QueryParameters.Refresh = context.Parsed.GetValue(refresh), cancellationToken) ?? [];
            context.Output.Rows(
                [.. listed.Select(item => new { reference = item.Reference, name = item.Name, source = item.Source, enabled = item.Enabled == true, stale = item.Stale == true, capabilities = item.Capabilities ?? [], contextWindow = item.ContextWindow })],
                ("Name", row => row.name),
                ("Reference", row => row.reference),
                ("Source", row => row.stale ? $"{row.source} (stale)" : row.source),
                ("Enabled", row => row.enabled ? "yes" : "no"),
                ("Capabilities", row => string.Join(", ", row.capabilities)),
                ("Context", row => row.contextWindow?.ToString(CultureInfo.InvariantCulture)));
            return CliExitCodes.Success;
        }));
        models.Add(list);

        foreach (var (verb, enabled) in new[] { ("enable", true), ("disable", false) })
        {
            var toggleInstance = instance();
            var toggleModel = model();
            var toggle = new Command(verb, enabled ? "Let features choose a model." : "Stop features from choosing a model.") { toggleInstance, toggleModel };
            toggle.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
            {
                var profile = context.SignedInProfile();
                using var connected = context.Connect(profile);
                var found = await FindInstanceAsync(connected, context, context.Parsed.GetValue(toggleInstance)!, cancellationToken);
                var changed = await connected.Client.V1.ProviderInstances[IdOf(found)].Models[context.Parsed.GetValue(toggleModel)!]
                    .PatchAsync(new SetModelEnabledRequest { Enabled = enabled }, cancellationToken: cancellationToken);
                context.Output.Result(new { reference = changed?.Reference, enabled = changed?.Enabled == true }, $"{(enabled ? "Enabled" : "Disabled")} {changed?.Reference}.");
                return CliExitCodes.Success;
            }));
            models.Add(toggle);
        }

        var addInstance = instance();
        var addModel = model();
        var capabilities = new Option<string[]>("--capability")
        {
            Description = "What the model can do: chat, embedding, vision, tools, … Repeat for more.",
            Required = true,
            AllowMultipleArgumentsPerToken = true,
        };
        var contextWindow = new Option<int>("--context-window") { Description = "The tokens the model reads at most.", Required = true };
        var maxOutput = new Option<int?>("--max-output-tokens") { Description = "The tokens the model writes at most." };
        var dimensions = new Option<int?>("--dimensions") { Description = "The length of an embedding model's vectors." };
        var add = new Command("add", "Add a model the provider does not list, by hand.") { addInstance, addModel, capabilities, contextWindow, maxOutput, dimensions };
        add.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var found = await FindInstanceAsync(connected, context, context.Parsed.GetValue(addInstance)!, cancellationToken);
            var added = await connected.Client.V1.ProviderInstances[IdOf(found)].Models.PostAsync(
                new AddManualModelRequest
                {
                    Name = context.Parsed.GetValue(addModel),
                    Capabilities = [.. context.Parsed.GetValue(capabilities) ?? []],
                    ContextWindow = context.Parsed.GetValue(contextWindow),
                    MaxOutputTokens = context.Parsed.GetValue(maxOutput),
                    EmbeddingDimensions = context.Parsed.GetValue(dimensions),
                },
                cancellationToken: cancellationToken);
            context.Output.Result(new { reference = added?.Reference, capabilities = added?.Capabilities ?? [] }, $"Added {added?.Reference}.");
            return CliExitCodes.Success;
        }));
        models.Add(add);

        var removeInstance = instance();
        var removeModel = model();
        var yes = new Option<bool>("--yes", "-y") { Description = "Remove without asking; needed when no one is at the terminal." };
        var remove = new Command("remove", "Remove a model added by hand.") { removeInstance, removeModel, yes };
        remove.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            var name = context.Parsed.GetValue(removeModel)!;
            using var connected = context.Connect(profile);
            var found = await FindInstanceAsync(connected, context, context.Parsed.GetValue(removeInstance)!, cancellationToken);
            if (!Confirmed(context, context.Parsed.GetValue(yes), $"Remove the model {name} of {found.Name}?", "remove the model"))
            {
                return CliExitCodes.Success;
            }

            await connected.Client.V1.ProviderInstances[IdOf(found)].Models[name].DeleteAsync(cancellationToken: cancellationToken);
            context.Output.Result(new { model = name, removed = true }, $"Removed the model {name} of {found.Name}.");
            return CliExitCodes.Success;
        }));
        models.Add(remove);
        return models;
    }

    private static Command Defaults(CliEnvironment environment)
    {
        var defaults = new Command("default", "The workspace's default model of each capability: chat, embedding, rerank, vision, speech-to-text, text-to-speech, document-ocr.");
        var get = new Command("get", "List the default model of each capability.");
        get.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var listed = await connected.Client.V1.DefaultModels.GetAsync(cancellationToken: cancellationToken) ?? [];
            context.Output.Rows(
                [.. listed.Select(item => new { capability = item.Capability, model = item.Model })],
                ("Capability", row => row.capability),
                ("Model", row => row.model ?? "(none)"));
            return CliExitCodes.Success;
        }));
        defaults.Add(get);

        var setCapability = new Argument<string>("capability") { Description = "The capability, such as chat or embedding." };
        var setModel = new Argument<string>("model") { Description = "The model, as model@instance@provider, such as gpt-4o@main@openai." };
        var set = new Command("set", "Make a model the workspace's default for a capability.") { setCapability, setModel };
        set.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var chosen = await connected.Client.V1.DefaultModels[context.Parsed.GetValue(setCapability)!]
                .PutAsync(new SetDefaultModelRequest { Model = context.Parsed.GetValue(setModel) }, cancellationToken: cancellationToken);
            context.Output.Result(new { capability = chosen?.Capability, model = chosen?.Model }, $"The default {chosen?.Capability} model is now {chosen?.Model}.");
            return CliExitCodes.Success;
        }));
        defaults.Add(set);

        var resetCapability = new Argument<string>("capability") { Description = "The capability, such as chat or embedding." };
        var reset = new Command("reset", "Reset a capability's default: the deployment's own default applies, if it has one.") { resetCapability };
        reset.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            var capability = context.Parsed.GetValue(resetCapability)!;
            using var connected = context.Connect(profile);
            await connected.Client.V1.DefaultModels[capability].DeleteAsync(cancellationToken: cancellationToken);
            context.Output.Result(new { capability, reset = true }, $"Reset the default {capability} model.");
            return CliExitCodes.Success;
        }));
        defaults.Add(reset);
        return defaults;
    }
}
