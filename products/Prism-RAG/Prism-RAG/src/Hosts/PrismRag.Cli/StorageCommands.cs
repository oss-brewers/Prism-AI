using System.CommandLine;

namespace PrismRag.Cli;

/// <summary>
/// <c>admin storage migrate</c> (WP-9.6): copies every blob of the blob store the hosts use into another store, each read
/// back and verified by its hash, as an operation of the deployment that <c>--wait</c> follows to its end.
/// </summary>
internal static class StorageCommands
{
    public static Command Build(CliEnvironment environment)
    {
        var storage = new Command("storage", "Maintain the blob store: copy it into another store.");
        storage.Add(Migrate(environment));
        return storage;
    }

    private static Command Migrate(CliEnvironment environment)
    {
        var target = new Option<string>("--target") { Description = "The provider key of the other blob store, such as s3. Its plugin must be enabled and configured on the hosts.", Required = true };
        var workspace = new Option<string?>("--tenant", "--workspace") { Description = "Copy only the blobs of this tenant, by its identifier; every blob of the store when none is given." };
        var wait = SearchCommands.Wait();
        var command = new Command("migrate", "Copy every blob of the blob store into another store, each read back and verified by its hash. A migration started again skips what the target holds already.") { target, workspace, wait };
        command.SetAction(SearchCommands.Admin(environment, wait, "The migration", context => ("rag/v1/admin/storage/migrate", new { target = context.Parsed.GetValue(target), workspaceId = context.Parsed.GetValue(workspace) })));
        return command;
    }
}
