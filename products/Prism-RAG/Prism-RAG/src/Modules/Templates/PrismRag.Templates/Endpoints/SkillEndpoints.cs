using System.IO.Compression;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Skills;

namespace PrismRag.Templates.Endpoints;

/// <summary>
/// The skill routes (L10, section 3; C4.6). Every member reads the tenant's skills and the built-in ones; editors and above
/// put versions. A version is put as <c>multipart/form-data</c>, each file's name being its path in the skill, or as one
/// <c>application/zip</c>. A built-in skill is read under <c>/skills/builtin/{name}</c>.
/// </summary>
internal sealed class SkillEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var skills = endpoints.MapApiGroup("skills", "Skills").Protected();
        skills.MapGet("/", ListAsync).WithName("ListSkills").WithSummary("Lists the tenant's skills and the built-in ones, by a full-text match of name and description.")
            .Produces<SkillListResponse>().RequirePermission(Permission.Read, TemplateEndpointModule.ReadScope);
        skills.MapPut("/{name}/versions", PutAsync).WithName("PutSkillVersion").WithSummary("Puts a version of a skill from its files; the same files give the same version.")
            .Accepts<IFormFileCollection>("multipart/form-data", "application/zip").Produces<SkillVersionResponse>().DisableAntiforgery()
            .RequirePermission(Permission.Edit, TemplateEndpointModule.WriteScope).Audited("skill.version_added");
        foreach (var (prefix, builtIn) in new[] { ("/{name}", false), ("/builtin/{name}", true) })
        {
            var suffix = builtIn ? "BuiltIn" : string.Empty;
            skills.MapGet(prefix + "/versions/{version}", (string name, string version, SkillLibrary library, HttpContext context) => VersionAsync(Named(name, builtIn), version, library, context))
                .WithName($"Get{suffix}SkillVersion").WithSummary("A skill version: its front matter, files and the tokens of its instructions.")
                .Produces<SkillVersionResponse>().RequirePermission(Permission.Read, TemplateEndpointModule.ReadScope);
            skills.MapGet(prefix + "/versions/{version}/files/{**path}", (string name, string version, string path, SkillLibrary library, HttpContext context) => FileAsync(Named(name, builtIn), version, path, library, context))
                .WithName($"Get{suffix}SkillFile").WithSummary("A file of a skill version.")
                .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream").RequirePermission(Permission.Read, TemplateEndpointModule.ReadScope);
            skills.MapGet(prefix + "/versions/{version}/prompt", (string name, string version, int? budget, SkillLibrary library, HttpContext context) => PromptAsync(Named(name, builtIn), version, budget, library, context))
                .WithName($"Get{suffix}SkillPrompt").WithSummary("The prompt a template would get from the skill within a token budget.")
                .Produces<SkillPrompt>().RequirePermission(Permission.Read, TemplateEndpointModule.ReadScope);
        }
    }

    private static string Named(string name, bool builtIn) => builtIn ? BuiltInSkills.Prefix + name : name;

    private static async Task<IResult> ListAsync(string? q, int? limit, SkillLibrary library, HttpContext context) =>
        Results.Ok(await library.ListAsync(q, limit ?? 50, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> PutAsync(string name, SkillLibrary library, HttpContext context)
    {
        var files = new List<SkillFileContent>();
        string? label = null;
        if (context.Request.ContentType is { } type && type.StartsWith("application/zip", StringComparison.OrdinalIgnoreCase))
        {
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, context.RequestAborted).ConfigureAwait(false);
            buffer.Position = 0;
            try
            {
                using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
                foreach (var entry in archive.Entries.Where(entry => entry.FullName.Length > 0 && !entry.FullName.EndsWith('/')))
                {
                    if (entry.Length > SkillPackage.MaximumBytes)
                    {
                        return Error.Unprocessable(SkillErrorCodes.Invalid, $"'{entry.FullName}' is larger than a skill may be.").ToProblem();
                    }

                    await using var stream = await entry.OpenAsync(context.RequestAborted).ConfigureAwait(false);
                    using var content = new MemoryStream();
                    await stream.CopyToAsync(content, context.RequestAborted).ConfigureAwait(false);
                    files.Add(new SkillFileContent(entry.FullName, content.ToArray()));
                }
            }
            catch (InvalidDataException exception)
            {
                return Error.Unprocessable(SkillErrorCodes.Invalid, $"The archive cannot be read: {exception.Message}").ToProblem();
            }

            label = context.Request.Query["label"].FirstOrDefault();
        }
        else if (context.Request.HasFormContentType)
        {
            var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
            label = form["label"].FirstOrDefault();
            foreach (var file in form.Files)
            {
                using var content = new MemoryStream();
                await file.CopyToAsync(content, context.RequestAborted).ConfigureAwait(false);
                files.Add(new SkillFileContent(file.FileName, content.ToArray()));
            }
        }
        else
        {
            return Error.Unprocessable(SkillErrorCodes.Invalid, "A version is put as multipart/form-data, each file named by its path, or as application/zip.").ToProblem();
        }

        return (await library.PutVersionAsync(name, files, label, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
    }

    private static async Task<IResult> VersionAsync(string name, string version, SkillLibrary library, HttpContext context) =>
        (await library.GetVersionAsync(name, version, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> FileAsync(string name, string version, string path, SkillLibrary library, HttpContext context)
    {
        var file = await library.OpenFileAsync(name, version, path, context.RequestAborted).ConfigureAwait(false);
        return file.IsSuccess ? Results.Bytes(file.Value.Content, file.Value.MediaType) : file.Error.ToProblem();
    }

    private static async Task<IResult> PromptAsync(string name, string version, int? budget, SkillLibrary library, HttpContext context) =>
        (await library.PromptAsync(name, version, budget ?? 4000, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
}
