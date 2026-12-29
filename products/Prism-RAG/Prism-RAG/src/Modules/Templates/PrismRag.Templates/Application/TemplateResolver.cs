using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PrismRag.SharedKernel;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Domain;
using PrismRag.Templates.Infrastructure;

namespace PrismRag.Templates.Application;

/// <summary>
/// Resolves template references (L04, section 4): a tenant's template by name, version or identity, or a built-in one.
/// A version does not change, so resolved versions are kept in process by their id.
/// </summary>
internal sealed class TemplateResolver(TemplatesDbContext context, ResolvedTemplateCache cache) : ITemplateResolver
{
    public static Error NotFound { get; } = Error.NotFound(TemplateErrorCodes.NotFound, "No template of that kind and name, or no such version, that you can read.");

    public static Error RetiredForNewPin { get; } = Error.Conflict(TemplateErrorCodes.Retired, "That version is retired: what already pins it keeps it, but it cannot be pinned anew.");

    /// <inheritdoc />
    public async Task<Result<ResolvedTemplate>> ResolveAsync(TemplateKind kind, string reference, bool forNewPin, CancellationToken cancellationToken)
    {
        if (!TemplateReference.TryParse(reference, out var parsed))
        {
            return Error.Validation(TemplateErrorCodes.NotFound, $"'{reference}' is not a template reference: name, name@3, name@sha256:<hash> or builtin/name@1.");
        }

        if (parsed.IsBuiltIn)
        {
            var builtIn = cache.BuiltIn.FirstOrDefault(template => template.Kind == kind && template.Name == TemplateReference.BuiltInPrefix + parsed.Name
                && (parsed.Version is { } number ? template.Version == number : template.Identity == parsed.Identity));
            return builtIn is null ? NotFound : builtIn;
        }

        var wire = kind.ToWire();
        var template = await context.Templates.AsNoTracking().SingleOrDefaultAsync(row => row.Kind == wire && row.Name == parsed.Name, cancellationToken).ConfigureAwait(false);
        if (template is null)
        {
            return NotFound;
        }

        var versions = context.Versions.AsNoTracking().Where(row => row.TemplateId == template.Id);
        var version = parsed.Identity is { } identity
            ? await versions.OrderByDescending(row => row.Number).FirstOrDefaultAsync(row => row.Identity == identity, cancellationToken).ConfigureAwait(false)
            : (parsed.Version ?? template.CurrentVersion) is { } wanted
                ? await versions.SingleOrDefaultAsync(row => row.Number == wanted, cancellationToken).ConfigureAwait(false)
                : null;
        if (version is null)
        {
            return NotFound;
        }

        if (forNewPin && version.IsRetired)
        {
            return RetiredForNewPin;
        }

        return cache.GetOrAdd(version.Id, () => Resolved(kind, template.Name, version));
    }

    /// <inheritdoc />
    public async Task<Result<ResolvedTemplate>> GetAsync(TemplateVersionId id, CancellationToken cancellationToken)
    {
        if (cache.TryGet(id.Value, out var known))
        {
            return known;
        }

        var version = await context.Versions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id.Value, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return NotFound;
        }

        var template = await context.Templates.AsNoTracking().SingleAsync(row => row.Id == version.TemplateId, cancellationToken).ConfigureAwait(false);
        if (!TemplateKinds.TryParse(template.Kind, out var kind))
        {
            throw new InvalidOperationException($"The template {template.Id} has the unknown kind '{template.Kind}'.");
        }

        return cache.GetOrAdd(version.Id, () => Resolved(kind, template.Name, version));
    }

    internal static ResolvedTemplate Resolved(TemplateKind kind, string name, TemplateVersion version) =>
        new(new TemplateVersionId(version.Id), kind, name, version.Number, version.Identity, JsonSerializer.Deserialize<JsonElement>(version.Document));
}
