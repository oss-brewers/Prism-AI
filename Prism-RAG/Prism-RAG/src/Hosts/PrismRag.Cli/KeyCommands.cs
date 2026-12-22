using System.CommandLine;
using System.Globalization;
using PrismRag.Client.Generated.Models;

namespace PrismRag.Cli;

/// <summary><c>key list</c>, <c>key create</c> and <c>key revoke</c>: your API keys in the current workspace.</summary>
internal static class KeyCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var key = new Command("key", "Manage your API keys in the current workspace. Creating and revoking keys needs a session, not a key.");
        key.Add(List(environment));
        key.Add(Create(environment));
        key.Add(Revoke(environment));
        return key;
    }

    private static string? When(DateTimeOffset? at) => at?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static Command List(CliEnvironment environment)
    {
        var command = new Command("list", "List your API keys in the current workspace.");
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var keys = await connected.Client.V1.ApiKeys.GetAsync(cancellationToken: cancellationToken) ?? [];
            context.Output.Rows(
                [.. keys.Select(key => new { id = key.Id, name = key.Name, prefix = key.Prefix, scopes = key.Scopes ?? [], createdAt = key.CreatedAt, lastUsedAt = key.LastUsedAt, expiresAt = key.ExpiresAt, revokedAt = key.RevokedAt })],
                ("Id", row => row.id?.ToString()),
                ("Name", row => row.name),
                ("Prefix", row => row.prefix),
                ("Scopes", row => string.Join(", ", row.scopes)),
                ("Created", row => When(row.createdAt)),
                ("Last used", row => When(row.lastUsedAt)),
                ("Status", row => row.revokedAt is null ? "active" : "revoked"));
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Create(CliEnvironment environment)
    {
        var name = new Option<string>("--name") { Description = "What the key is for, such as ci-pipeline.", Required = true };
        var scopes = new Option<string[]>("--scope")
        {
            Description = "A scope the key holds: datasets:read, datasets:write, chat:use, agents:run or admin. Repeat for more.",
            DefaultValueFactory = _ => ["datasets:read"],
            AllowMultipleArgumentsPerToken = true,
        };
        var expires = new Option<DateTimeOffset?>("--expires") { Description = "When the key stops working, such as 2027-01-31; never when not given." };
        var command = new Command("create", "Create an API key. Its secret is shown once: keep it somewhere safe.") { name, scopes, expires };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            using var connected = context.Connect(profile);
            var created = await connected.Client.V1.ApiKeys.PostAsync(
                new CreateApiKeyRequest { Name = context.Parsed.GetValue(name), Scopes = [.. context.Parsed.GetValue(scopes) ?? []], ExpiresAt = context.Parsed.GetValue(expires) },
                cancellationToken: cancellationToken);
            var key = created?.Key;
            context.Output.Result(
                new { id = key?.Id, name = key?.Name, prefix = key?.Prefix, scopes = key?.Scopes ?? [], expiresAt = key?.ExpiresAt, secret = created?.Secret },
                $"Created the key {key?.Name} ({key?.Prefix}). Its secret, shown only now:{Environment.NewLine}{created?.Secret}");
            return CliExitCodes.Success;
        }));
        return command;
    }

    private static Command Revoke(CliEnvironment environment)
    {
        var id = new Argument<Guid>("id") { Description = "The key's id, as key list shows it." };
        var yes = new Option<bool>("--yes", "-y") { Description = "Revoke without asking; needed when no one is at the terminal." };
        var command = new Command("revoke", "Revoke an API key: programs that use it stop working at once.") { id, yes };
        command.SetAction(CommandTree.Run(environment, async (context, cancellationToken) =>
        {
            var profile = context.SignedInProfile();
            var keyId = context.Parsed.GetValue(id);
            if (!context.Parsed.GetValue(yes))
            {
                if (!context.Environment.Interactive)
                {
                    throw new CliException("Pass --yes to revoke the key without a prompt.", CliExitCodes.Usage);
                }

                if (!context.Output.Confirm($"Revoke the key {keyId}? Programs that use it stop working at once."))
                {
                    context.Output.Message("Nothing was revoked.");
                    return CliExitCodes.Success;
                }
            }

            using var connected = context.Connect(profile);
            await connected.Client.V1.ApiKeys[keyId].DeleteAsync(cancellationToken: cancellationToken);
            context.Output.Result(new { id = keyId, revoked = true }, $"Revoked the key {keyId}.");
            return CliExitCodes.Success;
        }));
        return command;
    }
}
