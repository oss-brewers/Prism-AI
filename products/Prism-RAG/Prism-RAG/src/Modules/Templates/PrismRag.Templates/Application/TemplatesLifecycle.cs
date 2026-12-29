using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Operations;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Infrastructure;
using PrismRag.Templates.Skills;

namespace PrismRag.Templates.Application;

/// <summary>
/// The templates and skills of a tenant's export (NFR-PRIV-004; L09, section 9; C6.5): <c>templates/templates.zip</c>,
/// the archive <c>POST /templates:import</c> takes, with the current version of every template of the tenant and the
/// skills they name; and every version of every skill of the tenant, file by file, under
/// <c>templates/skills/{name}@{version}/</c>. Built-in templates and skills are not exported: every tenant has them.
/// </summary>
internal sealed class TemplatesExportContributor(TemplatesDbContext context, TemplateArchive archive, SkillLibrary skills) : ITenantExportContributor
{
    public string Section => "templates";

    public async Task<int> ExportAsync(TenantId tenant, ITenantExportWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var templates = await context.Templates.AsNoTracking().Where(template => template.TenantId == tenant && (template.CurrentVersion != null || template.LatestVersion != null))
            .OrderBy(template => template.Kind).ThenBy(template => template.Name).Select(template => new ExportTemplateItem(template.Kind, template.Name, null)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var items = 0;
        if (templates.Count > 0)
        {
            var exported = await archive.ExportAsync(new ExportTemplatesRequest(templates), cancellationToken).ConfigureAwait(false);
            if (exported.IsFailure)
            {
                throw new InvalidOperationException($"The templates of tenant {tenant} could not be exported: {exported.Error.Message}");
            }

            using var content = new MemoryStream(exported.Value, writable: false);
            await writer.WriteFileAsync("templates/templates.zip", content, cancellationToken).ConfigureAwait(false);
            items += templates.Count;
        }

        var versions = await (from version in context.SkillVersions.AsNoTracking()
                              join skill in context.Skills.AsNoTracking() on version.SkillId equals skill.Id
                              where skill.TenantId == tenant
                              orderby skill.Name, version.CreatedAt
                              select new { skill.Name, version.Version }).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var version in versions)
        {
            var pin = "sha256:" + version.Version;
            var described = await skills.GetVersionAsync(version.Name, pin, cancellationToken).ConfigureAwait(false);
            if (described.IsFailure)
            {
                continue;
            }

            foreach (var file in described.Value.Files)
            {
                var opened = await skills.OpenFileAsync(version.Name, pin, file.Path, cancellationToken).ConfigureAwait(false);
                if (opened.IsSuccess)
                {
                    using var content = new MemoryStream(opened.Value.Content, writable: false);
                    await writer.WriteFileAsync($"templates/skills/{version.Name}@{version.Version}/{file.Path}", content, cancellationToken).ConfigureAwait(false);
                }
            }

            items++;
        }

        return items;
    }
}
