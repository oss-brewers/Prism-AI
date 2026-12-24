using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Security;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Cli;

/// <summary>One batch of a rekey: the seam between the command and <see cref="ContentRekeyService.RekeyBatchAsync"/>.</summary>
internal delegate ValueTask<ContentRekeyBatch> RekeyBatch(TenantId tenant, string? cursor, int batchSize, CancellationToken ct);

/// <summary><c>prism-agents content rekey</c> (NFR-SEC-4; design 02, section 9; WP-8.5): re-encrypts a tenant's content under its current key,
/// with the host's own key provider, which the tool takes from the host's composition (<c>--host</c>). It drives
/// <see cref="ContentRekeyService.RekeyBatchAsync"/> batch by batch and prints each batch's cursor, from which a stopped rekey resumes
/// (<c>--cursor</c>); running it again from the start is safe. The runtime goes on serving while it runs.</summary>
internal static class ContentRekeyCommand
{
    /// <summary>The rows a batch reads when <c>--batch-size</c> is not given.</summary>
    public const int DefaultBatchSize = 500;

    public static CliCommand Command { get; } = new("content rekey", "Re-encrypts a tenant's content under its current key, with the host's key provider, in resumable batches.",
    [
        .. ComposedServices.Options,
        new("tenant", "The tenant whose content is re-encrypted."),
        new("batch-size", $"The most rows a batch reads, from 1 to 1000; {DefaultBatchSize} when not given."),
        new("cursor", "The cursor a stopped rekey printed last, to resume from it; the start when not given."),
        new("max-batches", "Stops after this many batches, printing the cursor to resume from; every batch when not given."),
    ], RunAsync);

    private static async Task<CliResult> RunAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        var tenant = TenantOf(arguments);
        var size = (int)(arguments.Number("batch-size") ?? DefaultBatchSize);
        if (size > 1000)
        {
            throw new CliUsageException($"'--batch-size' takes a number from 1 to 1000, not {size}.");
        }

        var limit = arguments.Number("max-batches");
        await using var composed = ComposedServices.Create(host, arguments, "content is encrypted with the host's key provider, which only the host's composition registers");
        var services = composed.Services;
        if (services.GetService<IKeyProvider>() is null)
        {
            return Failed($"the composition of {composed.HostName} registers no key provider (UseKeyProvider): its content is not encrypted, and there is nothing to rekey.");
        }

        var rekey = services.GetService<RekeyBatch>();
        if (rekey is null && services.GetService<PostgreSqlStores>() is { } stores)
        {
            rekey = stores.Rekey.RekeyBatchAsync;
        }

        if (rekey is null)
        {
            return Failed($"the composition of {composed.HostName} does not use the PostgreSQL stores, and nothing else holds content to rekey. Give --connection, or a configuration with {PostgreSqlStoreOptions.SectionName}.");
        }

        var cursor = arguments.Value("cursor");
        var batches = new JsonArray();
        var text = new List<string>();
        long examined = 0, rewritten = 0;
        var count = 0;
        do
        {
            var batch = await rekey(tenant, cursor, size, ct);
            count++;
            examined += batch.Examined;
            rewritten += batch.Rewritten;
            cursor = batch.NextCursor;
            batches.Add(new JsonObject { ["examined"] = batch.Examined, ["rewritten"] = batch.Rewritten, ["nextCursor"] = cursor });
            text.Add(string.Create(CultureInfo.InvariantCulture, $"  batch {count}: {batch.Examined} examined, {batch.Rewritten} rewritten; next cursor {cursor ?? "(done)"}"));
        }
        while (cursor is not null && (limit is not { } most || count < most));

        text.Insert(0, cursor is null
            ? string.Create(CultureInfo.InvariantCulture, $"The content of the tenant '{tenant}' is under its current key: {rewritten} value(s) rewritten of {examined} examined, in {count} batch(es).")
            : string.Create(CultureInfo.InvariantCulture, $"Stopped after {count} batch(es): {rewritten} value(s) rewritten of {examined} examined. Resume with --cursor {cursor}"));
        return new CliResult(PrismAgentsCli.Success, new JsonObject
        {
            ["tenant"] = tenant.Value,
            ["host"] = composed.HostName,
            ["batches"] = batches,
            ["examined"] = examined,
            ["rewritten"] = rewritten,
            ["complete"] = cursor is null,
            ["nextCursor"] = cursor,
        }, text);
    }

    internal static TenantId TenantOf(CliArguments arguments)
    {
        var text = arguments.Required("tenant", "the tenant the command acts for");
        return TenantId.TryParse(text, out var tenant) ? tenant : throw new CliUsageException($"'--tenant' is not a tenant identifier: '{text}'.");
    }

    private static CliResult Failed(string why) =>
        new(PrismAgentsCli.Failure, new JsonObject { ["reason"] = why }, [$"prism-agents content rekey did nothing: {why}"]);
}
