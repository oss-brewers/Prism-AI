using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Apps;
using Prism.Studio.Design;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Publishing;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Evaluation;

/// <summary>
/// Evaluation (T11.5; design 09, section 1.4; STU-TST-5, STU-TST-7): sets of cases for a design in the form of <c>PrismAI.Agents.Evaluation</c>, imported
/// and exported as its files; runs of a set against a version or a draft, each case a test run, graded by rules and a model grader; the results case by
/// case, two runs compared, and "save as a case" from any run. A member reads sets and their runs; a builder, who may run tests, changes them and
/// starts runs; the content of runs, their answers, is shown to those who may read it.
/// </summary>
public sealed partial class EvaluationService(EvaluationStore store, IWorkspaceContext context, IDesignDrafts designs, IDesignVersions versions, IJobQueue jobs,
    IStudioAuditor audit, TimeProvider time, IDraftTests? tests = null, IRunCaseSources? runs = null, IEvaluationGateUsers? gates = null)
{
    /// <summary>The audit action of a new set.</summary>
    public const string SetCreatedAction = "studio.evaluation.set_created";

    /// <summary>The audit action of a changed set.</summary>
    public const string SetChangedAction = "studio.evaluation.set_changed";

    /// <summary>The audit action of a deleted set.</summary>
    public const string SetDeletedAction = "studio.evaluation.set_deleted";

    /// <summary>The audit action of cases added, imported, saved from a run, edited, switched on or off, or deleted.</summary>
    public const string CasesChangedAction = "studio.evaluation.cases_changed";

    /// <summary>The audit action of a run started.</summary>
    public const string RunStartedAction = "studio.evaluation.run_started";

    /// <summary>The audit action of a run cancelled.</summary>
    public const string RunCancelledAction = "studio.evaluation.run_cancelled";

    /// <summary>The most cases a set holds.</summary>
    public const int MaxCases = 2000;

    /// <summary>The longest text of a file to import.</summary>
    public const int MaxImportLength = 10_000_000;

    /// <summary>The sets of the workspace, by slug.</summary>
    public async Task<Result<Page<EvaluationSetView>>> ListSetsAsync(string? cursor, int limit, CancellationToken ct)
    {
        if (Refused(Permission.Read) is { } refused)
        {
            return refused;
        }

        var offset = Offset(cursor);
        var (sets, more) = await store.ListSetsAsync(context.RequireWorkspace(), offset, Math.Clamp(limit, 1, 200), ct);
        return new Page<EvaluationSetView>([.. sets.Select(View)], more ? (offset + sets.Count).ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>A set.</summary>
    public async Task<Result<EvaluationSetView>> GetSetAsync(string set, CancellationToken ct)
    {
        var found = await FindAsync(set, Permission.Read, ct);
        return found.IsSuccess ? View(found.Value!) : found.Error!;
    }

    /// <summary>Makes a set for a design the caller may run tests of.</summary>
    public async Task<Result<EvaluationSetView>> CreateSetAsync(CreateEvaluationSetBody? body, CancellationToken ct)
    {
        if (body?.Name is not { } name || name.Trim().Length is 0 or > 200)
        {
            return Field("name", "name is the set's name, of 1 to 200 characters.");
        }

        var (solution, design) = (body.Solution, body.Design) switch
        {
            ({ Length: > 0 } s, { Length: > 0 } d) => (s, d),
            (null or "", { } d) when d.Split('/') is [{ Length: > 0 } s, { Length: > 0 } rest] => (s, rest),
            _ => (null, null),
        };
        if (solution is null || design is null)
        {
            return Field("design", "design is the design the set evaluates: solution with design, or design as solution/design.");
        }

        var slug = body.Slug?.Trim() ?? SlugOf(name);
        if (!SlugPattern().IsMatch(slug) || slug.Length > 60)
        {
            return Field("slug", "slug is lower-case letters, digits and single hyphens, beginning with a letter, of at most 60 characters.");
        }

        if (Rate(body.MinPassRate) is { } badRate)
        {
            return badRate;
        }

        var graders = Graders(body.Graders);
        if (!graders.IsSuccess)
        {
            return graders.Error!;
        }

        var found = await designs.FindAsync(solution, design, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var principal = context.RequirePrincipal();
        var now = time.GetUtcNow();
        var row = new EvaluationSetRow(Guid.CreateVersion7(now), principal.Workspace, slug, name.Trim())
        {
            SolutionId = found.Value!.SolutionId,
            SolutionSlug = found.Value.Solution,
            DesignId = found.Value.Id,
            DesignSlug = found.Value.Slug,
            Graders = graders.Value!,
            MinPassRate = body.MinPassRate ?? 1m,
            CreatedBy = principal.Subject,
            CreatedAt = now,
            UpdatedAt = now,
        };
        if (!await store.AddSetAsync(row, ct))
        {
            return new Error("studio.evaluation.set_exists", $"The workspace has an evaluation set '{slug}' already.", ErrorKind.Conflict);
        }

        await AuditAsync(SetCreatedAction, row.Id, new Dictionary<string, string> { ["slug"] = slug, ["design"] = row.DesignId.ToString("D") }, ct);
        return View(row);
    }

    /// <summary>Renames a set, or changes its threshold or graders.</summary>
    public async Task<Result<EvaluationSetView>> UpdateSetAsync(string set, UpdateEvaluationSetBody? body, CancellationToken ct)
    {
        if (body is null || (body.Name is null && body.MinPassRate is null && body.Graders is null))
        {
            return Field("name", "Send a name, minPassRate or graders.");
        }

        if (body.Name is { } name && name.Trim().Length is 0 or > 200)
        {
            return Field("name", "name is the set's name, of 1 to 200 characters.");
        }

        if (Rate(body.MinPassRate) is { } badRate)
        {
            return badRate;
        }

        var graders = Graders(body.Graders);
        if (!graders.IsSuccess)
        {
            return graders.Error!;
        }

        var found = await FindAsync(set, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var row = found.Value! with
        {
            Name = body.Name?.Trim() ?? found.Value!.Name,
            MinPassRate = body.MinPassRate ?? found.Value.MinPassRate,
            Graders = body.Graders is null ? found.Value.Graders : graders.Value!,
        };
        await store.UpdateSetAsync(row, time.GetUtcNow(), ct);
        await AuditAsync(SetChangedAction, row.Id, new Dictionary<string, string>
        {
            ["slug"] = row.Slug,
            ["minPassRate"] = row.MinPassRate.ToString(CultureInfo.InvariantCulture),
            ["graders"] = string.Join(',', row.Graders),
        }, ct);
        return View(row);
    }

    /// <summary>Deletes a set with its cases and runs; refused while an app's gate names it, since the gate would stay shut
    /// (<c>studio.evaluation.set_in_use</c>, naming the apps).</summary>
    public async Task<Result<bool>> DeleteSetAsync(string set, CancellationToken ct)
    {
        var found = await FindAsync(set, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        if (gates is not null && await gates.AppsGatedByAsync(context.RequireWorkspace(), found.Value!.Id, ct) is { Count: > 0 } apps)
        {
            return new Error("studio.evaluation.set_in_use", $"The set gates the live version of {string.Join(", ", apps)}: take it out of their gates first.", ErrorKind.Conflict)
            {
                Details = new Dictionary<string, string> { ["apps"] = string.Join(",", apps) },
            };
        }

        await store.DeleteSetAsync(context.RequireWorkspace(), found.Value!.Id, ct);
        await AuditAsync(SetDeletedAction, found.Value.Id, new Dictionary<string, string> { ["slug"] = found.Value.Slug }, ct);
        return true;
    }

    /// <summary>A set's cases in order.</summary>
    public async Task<Result<Page<EvaluationCaseView>>> ListCasesAsync(string set, string? cursor, int limit, CancellationToken ct)
    {
        var found = await FindAsync(set, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var offset = Offset(cursor);
        var size = Math.Clamp(limit, 1, 200);
        var cases = await store.ListCasesAsync(context.RequireWorkspace(), found.Value!.Id, offset, size + 1, ct);
        return new Page<EvaluationCaseView>([.. cases.Take(size).Select(View)], cases.Count > size ? (offset + size).ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>Adds a case, in the component's form, after the set's last.</summary>
    public async Task<Result<EvaluationCaseView>> AddCaseAsync(string set, JsonElement? body, CancellationToken ct)
    {
        if (body is not { ValueKind: JsonValueKind.Object } given)
        {
            return Field("id", "A case is a JSON object: {\"id\", \"input\", \"history\", \"tags\", \"expect\"}.");
        }

        EvaluationCaseForm form;
        try
        {
            form = EvaluationForms.ParseCase(given);
        }
        catch (InvalidDataException invalid)
        {
            return Invalid(invalid.Message);
        }

        var added = await AddAsync(set, [form], replace: false, null, "added", ct);
        return added.IsSuccess ? View(added.Value![0]) : added.Error!;
    }

    /// <summary>Puts a case in the place of one the set has, named by its identifier within the set: the same body as adding one, checked the same way,
    /// with <c>enabled</c> beside it to switch the case on or off. Without <c>id</c> the case keeps its identifier; without <c>enabled</c>, whether
    /// it runs. Its place in the set and the run it was saved from stay.</summary>
    public async Task<Result<EvaluationCaseView>> ReplaceCaseAsync(string set, string key, JsonElement? body, CancellationToken ct)
    {
        if (body is not { ValueKind: JsonValueKind.Object } given)
        {
            return Field("id", "A case is a JSON object: {\"id\", \"input\", \"history\", \"tags\", \"expect\", \"enabled\"}.");
        }

        bool? enabled = null;
        if (given.TryGetProperty("enabled", out var flag))
        {
            if (flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return Field("enabled", "enabled is true or false: whether a run of the set runs the case.");
            }

            enabled = flag.GetBoolean();
        }

        var found = await FindAsync(set, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var workspace = context.RequireWorkspace();
        if (await store.FindCaseAsync(workspace, found.Value!.Id, key, ct) is not { } existing)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The set has no such case.");
        }

        // The case in the component's form: the body without Studio's own key, and with the identifier the case has when the body names none.
        var caseJson = new System.Text.Json.Nodes.JsonObject();
        foreach (var property in given.EnumerateObject().Where(p => p.Name != "enabled"))
        {
            caseJson[property.Name] = System.Text.Json.Nodes.JsonNode.Parse(property.Value.GetRawText());
        }

        if (!caseJson.ContainsKey("id"))
        {
            caseJson["id"] = existing.Form.Key;
        }

        EvaluationCaseForm form;
        try
        {
            form = EvaluationForms.ParseCase(JsonSerializer.SerializeToElement(caseJson));
        }
        catch (InvalidDataException invalid)
        {
            return Invalid(invalid.Message);
        }

        var switchedOn = enabled ?? existing.Enabled;
        switch (await store.ReplaceCaseAsync(workspace, found.Value.Id, existing.Id, form, switchedOn, time.GetUtcNow(), ct))
        {
            case "taken":
                return new Error("studio.evaluation.case_exists", $"The set has a case '{form.Key}' already.", ErrorKind.Conflict)
                {
                    Details = new Dictionary<string, string> { ["case"] = form.Key },
                };
            case "missing":
                return StudioErrors.Create(StudioErrors.NotFound, "The set has no such case.");
            default:
                break;
        }

        await AuditAsync(CasesChangedAction, found.Value.Id, new Dictionary<string, string>
        {
            ["slug"] = found.Value.Slug,
            ["change"] = "edited",
            ["case"] = form.Key,
            ["enabled"] = switchedOn ? "true" : "false",
        }, ct);
        return View(existing with { Form = form, Enabled = switchedOn });
    }

    /// <summary>Deletes a case by its identifier within the set.</summary>
    public async Task<Result<bool>> DeleteCaseAsync(string set, string key, CancellationToken ct)
    {
        var found = await FindAsync(set, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        if (!await store.DeleteCaseAsync(context.RequireWorkspace(), found.Value!.Id, key, ct))
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The set has no such case.");
        }

        await AuditAsync(CasesChangedAction, found.Value.Id, new Dictionary<string, string> { ["slug"] = found.Value.Slug, ["change"] = "deleted", ["case"] = key }, ct);
        return true;
    }

    /// <summary>Imports the component's file: its cases are added after the set's, or take their place; a set's file also gives its graders.</summary>
    public async Task<Result<EvaluationImportView>> ImportAsync(string set, ImportEvaluationCasesBody? body, CancellationToken ct)
    {
        if (body?.Text is not { Length: > 0 and <= MaxImportLength } text)
        {
            return Field("text", "text is the text of a .json or .jsonl file of cases, of at most 10 MB.");
        }

        var found = await FindAsync(set, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        EvaluationSetForm form;
        try
        {
            form = EvaluationForms.Parse(found.Value!.Slug, text);
        }
        catch (InvalidDataException invalid)
        {
            return Invalid(invalid.Message);
        }

        var added = await AddAsync(set, form.Cases, body.Replace, null, body.Replace ? "replaced" : "imported", ct);
        if (!added.IsSuccess)
        {
            return added.Error!;
        }

        if (form.Agent is not null || form.Graders.Count > 0)
        {
            await store.UpdateSetAsync(found.Value with
            {
                Agent = form.Agent ?? found.Value.Agent,
                Graders = [.. found.Value.Graders.Concat(form.Graders).Distinct(StringComparer.OrdinalIgnoreCase)],
            }, time.GetUtcNow(), ct);
        }

        var now = await store.FindSetAsync(context.RequireWorkspace(), found.Value.Id.ToString("D"), ct);
        return new EvaluationImportView(added.Value!.Count, now?.Cases ?? added.Value.Count);
    }

    /// <summary>The set in the component's files: JSON Lines, one case on each line; or with <c>json</c>, one set object with its name and graders.</summary>
    public async Task<Result<(string Text, string FileName, string MediaType)>> ExportAsync(string set, string? format, CancellationToken ct)
    {
        if (format is not (null or "jsonl" or "json"))
        {
            return Field("format", "format is jsonl or json.");
        }

        var found = await FindAsync(set, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var cases = (await store.ListCasesAsync(context.RequireWorkspace(), found.Value!.Id, 0, null, ct)).Select(c => c.Form).ToList();
        return format == "json"
            ? (EvaluationForms.WriteJson(new EvaluationSetForm(found.Value.Name, cases) { Agent = found.Value.Agent, Graders = found.Value.Graders }), $"{found.Value.Slug}.json", "application/json")
            : (EvaluationForms.WriteJsonLines(cases), $"{found.Value.Slug}.jsonl", "application/x-ndjson");
    }

    /// <summary>"Save as a case": a case from any run of the set's design, with its input and, after the builder's correction, what is expected.</summary>
    public async Task<Result<EvaluationCaseView>> SaveRunAsCaseAsync(string set, SaveRunAsCaseBody? body, CancellationToken ct)
    {
        if (body?.Run is not { Length: > 0 and <= 128 } run)
        {
            return Field("run", "run is the run to make a case of.");
        }

        var found = await FindAsync(set, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var source = runs is null ? null : await runs.FindAsync(context.RequirePrincipal(), new RunId(run), ct);
        if (source is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such run.");
        }

        if (source.Design != found.Value!.DesignId)
        {
            return Field("run", "The run is of another design than the set's.");
        }

        var input = body.Input ?? source.Input;
        if (string.IsNullOrEmpty(input))
        {
            return Field("input", "Studio does not keep this run's input: give it as input.");
        }

        JsonElement expect;
        try
        {
            expect = body.Expect is { ValueKind: JsonValueKind.Object } corrected ? EvaluationForms.CheckExpect(corrected) : ExpectOf(source);
        }
        catch (InvalidDataException invalid)
        {
            return Invalid(invalid.Message);
        }

        var key = body.Key?.Trim() is { Length: > 0 } given ? given : $"run-{run}";
        if (key.Length > 200)
        {
            return Field("key", "key has at most 200 characters.");
        }

        var form = new EvaluationCaseForm(key, input) { History = source.History, Tags = body.Tags ?? [], Expect = expect };
        var added = await AddAsync(set, [form], replace: false, run, "saved from a run", ct);
        return added.IsSuccess ? View(added.Value![0]) : added.Error!;
    }

    /// <summary>A set's runs, newest first.</summary>
    public async Task<Result<Page<EvaluationRunView>>> ListRunsAsync(string set, string? cursor, int limit, CancellationToken ct)
    {
        var found = await FindAsync(set, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var offset = Offset(cursor);
        var (rows, more) = await store.ListRunsAsync(context.RequireWorkspace(), found.Value!.Id, offset, Math.Clamp(limit, 1, 200), ct);
        return new Page<EvaluationRunView>([.. rows.Select(r => View(found.Value, r, null))], more ? (offset + rows.Count).ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>Starts a run of the set against a version of its design, or its draft published as a test: the job <c>evaluation-run</c>.</summary>
    public async Task<Result<EvaluationRunView>> StartRunAsync(string set, StartEvaluationRunBody? body, CancellationToken ct)
    {
        if (body is null || (body.Version is null) == (body.DraftHash is null))
        {
            return Field("version", "Send the version to run, or the draftHash of the draft to run.");
        }

        if (body.Version is < 1)
        {
            return Field("version", "version is the number of a version of the set's design.");
        }

        var found = await FindAsync(set, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var row = found.Value!;
        var workspace = context.RequireWorkspace();
        var cases = (await store.ListCasesAsync(workspace, row.Id, 0, null, ct)).Where(c => c.Enabled).ToList();
        if (cases.Count == 0)
        {
            return Field("set", "The set has no case to run.");
        }

        Artefacts.ArtefactRef entry;
        Guid? designVersion = null;
        if (body.Version is { } number)
        {
            if (await versions.EntryAsync(workspace, row.DesignId, number, ct) is not { } version)
            {
                return StudioErrors.Create(StudioErrors.AppVersionUnknown, $"The design '{row.DesignSlug}' has no version {number}.") with
                {
                    Details = new Dictionary<string, string> { ["version"] = number.ToString(CultureInfo.InvariantCulture) },
                };
            }

            entry = version.Entry;
            designVersion = version.VersionId;
        }
        else
        {
            if (tests is null)
            {
                return StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host does not publish drafts as tests.");
            }

            var test = await tests.PublishTestAsync(row.SolutionSlug, row.DesignSlug, body.DraftHash!, ct);
            if (!test.IsSuccess)
            {
                return test.Error!;
            }

            entry = test.Value!.Entry;
        }

        var principal = context.RequirePrincipal();
        var now = time.GetUtcNow();
        var run = new EvaluationRunRow(Guid.CreateVersion7(now), workspace, row.Id, EvaluationRunStates.Queued)
        {
            Version = body.Version,
            DesignVersion = designVersion,
            DocumentHash = body.Version is null ? body.DraftHash : null,
            Entry = entry,
            MinPassRate = row.MinPassRate,
            Total = cases.Count,
            CaseIds = [.. cases.Select(c => c.Id)],
            StartedBy = principal.Subject,
            StartedAt = now,
        };
        await store.AddRunAsync(run, ct);
        await jobs.EnqueueAsync(new JobRequest(EvaluationWorker.Queue, EvaluationWorker.JobKind, JsonSerializer.SerializeToElement(new { run = run.Id }))
        {
            FairKey = workspace.Value,
            TraceParent = Activity.Current?.Id,
        }, ct);
        await AuditAsync(RunStartedAction, run.Id, new Dictionary<string, string>
        {
            ["set"] = row.Slug,
            ["target"] = body.Version is { } v ? $"version {v.ToString(CultureInfo.InvariantCulture)}" : $"draft {body.DraftHash}",
            ["cases"] = cases.Count.ToString(CultureInfo.InvariantCulture),
        }, ct);
        return View(row, run, null);
    }

    /// <summary>A run with its results case by case.</summary>
    public async Task<Result<EvaluationRunView>> GetRunAsync(string set, Guid run, CancellationToken ct)
    {
        var found = await FindRunAsync(set, run, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var (row, evaluation) = found.Value;
        var results = await store.ListResultsAsync(context.RequireWorkspace(), run, ct);
        return View(row, evaluation, results);
    }

    /// <summary>Cancels a run: one queued at once, one running at its next case and its cases in flight.</summary>
    public async Task<Result<EvaluationRunView>> CancelRunAsync(string set, Guid run, CancellationToken ct)
    {
        var found = await FindRunAsync(set, run, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var (row, evaluation) = found.Value;
        if (!evaluation.Ended)
        {
            await store.RequestCancelAsync(context.RequireWorkspace(), run, time.GetUtcNow(), ct);
            await AuditAsync(RunCancelledAction, run, new Dictionary<string, string> { ["set"] = row.Slug }, ct);
        }

        return View(row, (await store.FindRunAsync(context.RequireWorkspace(), run, ct))!, null);
    }

    /// <summary>Two runs of the set, case by case: a case that passed and now fails comes first.</summary>
    public async Task<Result<EvaluationComparisonView>> CompareAsync(string set, string? from, string? to, CancellationToken ct)
    {
        if (!Guid.TryParse(from, out var earlier) || !Guid.TryParse(to, out var later))
        {
            return Field(Guid.TryParse(from, out _) ? "to" : "from", "from and to are two runs of the set.");
        }

        var a = await FindRunAsync(set, earlier, Permission.Read, ct);
        if (!a.IsSuccess)
        {
            return a.Error!;
        }

        var b = await FindRunAsync(set, later, Permission.Read, ct);
        if (!b.IsSuccess)
        {
            return b.Error!;
        }

        var workspace = context.RequireWorkspace();
        var order = (await store.ListCasesAsync(workspace, a.Value.Set.Id, 0, null, ct)).Select(c => c.Form.Key).ToList();
        var compared = EvaluationComparison.Compare(await store.ListResultsAsync(workspace, earlier, ct), await store.ListResultsAsync(workspace, later, ct), order);
        return new EvaluationComparisonView(earlier, later, compared);
    }

    private async Task<Result<IReadOnlyList<EvaluationCaseRow>>> AddAsync(string set, IReadOnlyList<EvaluationCaseForm> cases, bool replace, string? sourceRun, string change,
        CancellationToken ct)
    {
        var found = await FindAsync(set, Permission.RunTests, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        if ((replace ? 0 : found.Value!.Cases) + cases.Count > MaxCases)
        {
            return Field("cases", $"A set holds at most {MaxCases} cases.");
        }

        var (added, taken) = await store.AddCasesAsync(context.RequireWorkspace(), found.Value!.Id, cases, replace, sourceRun, time.GetUtcNow(), ct);
        if (added is null)
        {
            return new Error("studio.evaluation.case_exists", $"The set has a case '{taken}' already.", ErrorKind.Conflict)
            {
                Details = new Dictionary<string, string> { ["case"] = taken ?? string.Empty },
            };
        }

        await AuditAsync(CasesChangedAction, found.Value.Id, new Dictionary<string, string>
        {
            ["slug"] = found.Value.Slug,
            ["change"] = change,
            ["count"] = added.Count.ToString(CultureInfo.InvariantCulture),
        }, ct);
        return Result.Success(added);
    }

    private async Task<Result<EvaluationSetRow>> FindAsync(string set, Permission permission, CancellationToken ct)
    {
        if (Refused(permission) is { } refused)
        {
            return refused;
        }

        if (await store.FindSetAsync(context.RequireWorkspace(), set, ct) is not { } found)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such evaluation set.");
        }

        // A change needs the permission to run tests of the set's design, which a builder holds on the designs they own or are granted.
        if (permission != Permission.Read)
        {
            var design = await designs.FindAsync(found.SolutionSlug, found.DesignSlug, Permission.RunTests, ct);
            if (!design.IsSuccess)
            {
                return design.Error!;
            }
        }

        return found;
    }

    private async Task<Result<(EvaluationSetRow Set, EvaluationRunRow Run)>> FindRunAsync(string set, Guid run, Permission permission, CancellationToken ct)
    {
        var found = await FindAsync(set, permission, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        return await store.FindRunAsync(context.RequireWorkspace(), run, ct) is { } row && row.Set == found.Value!.Id
            ? (found.Value, row)
            : StudioErrors.Create(StudioErrors.NotFound, "The set has no such run.");
    }

    private Error? Refused(Permission permission)
    {
        if (context.Principal is null)
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to use evaluation sets.");
        }

        return context.HoldsOnOwn(permission) ? null : StudioErrors.Create(StudioErrors.AuthForbidden, permission == Permission.Read
            ? "Only a member of the workspace reads its evaluation sets."
            : "Only a builder who may run tests changes evaluation sets and runs them.") with
        {
            Details = new Dictionary<string, string> { ["permission"] = permission == Permission.Read ? "evaluation.read" : "evaluation.run" },
        };
    }

    private async Task AuditAsync(string action, Guid target, Dictionary<string, string> details, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var (kind, actor) = AuditActors.Of(principal);
        await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, actor, action, "evaluation", target.ToString("D"), "success", time.GetUtcNow())
        {
            Details = details,
            TraceId = Activity.Current?.TraceId.ToString(),
        }, ct);
    }

    // A run's own end and tool calls, as the case's expectation until the builder corrects it.
    private static JsonElement ExpectOf(RunCaseSource source)
    {
        var expect = new Dictionary<string, object>();
        if (source.Status is { } status && EvaluationForms.Statuses.FirstOrDefault(s => string.Equals(s, status, StringComparison.OrdinalIgnoreCase)) is { } known
            && known is "Completed" or "Failed" or "Cancelled" or "WaitingForApproval" or "WaitingForInput")
        {
            expect["status"] = char.ToLowerInvariant(known[0]) + known[1..];
        }

        if (source.ToolsCalled.Count > 0)
        {
            expect["tools"] = new { called = source.ToolsCalled.Distinct(StringComparer.Ordinal).ToList() };
        }

        return JsonSerializer.SerializeToElement(expect);
    }

    private EvaluationSetView View(EvaluationSetRow row) => new()
    {
        Id = row.Id,
        Slug = row.Slug,
        Name = row.Name,
        Design = row.DesignSlug,
        DesignId = row.DesignId,
        Solution = row.SolutionSlug,
        Cases = row.Cases,
        Graders = row.Graders,
        MinPassRate = row.MinPassRate,
        Agent = row.Agent,
        CreatedAt = row.CreatedAt,
        LastRun = row.LastRun is { } last ? new EvaluationLastRunView { Id = last.Id, Version = last.Version, State = last.State, Passed = last.Passed, Total = last.Total, At = last.StartedAt } : null,
    };

    private static EvaluationCaseView View(EvaluationCaseRow row) => new()
    {
        Id = row.Id,
        Key = row.Form.Key,
        Input = row.Form.Input,
        History = row.Form.History,
        Tags = row.Form.Tags,
        Expect = row.Form.Expect,
        Enabled = row.Enabled,
        SourceRun = row.SourceRun,
    };

    private EvaluationRunView View(EvaluationSetRow set, EvaluationRunRow run, IReadOnlyList<CaseResult>? results)
    {
        var content = context.HoldsOnOwn(Permission.ReadRunContent);
        var done = results?.Count ?? run.Done;
        return new EvaluationRunView
        {
            Id = run.Id,
            Set = set.Slug,
            Version = run.Version,
            DraftHash = run.Version is null ? run.DocumentHash : null,
            State = run.State,
            Progress = run.Ended ? 1 : run.Total == 0 ? 0 : Math.Round((double)done / run.Total, 4),
            Passed = run.Ended ? run.Passed : results?.Count(r => r.Outcome == CaseOutcomes.Passed) ?? run.Passed,
            Failed = run.Ended ? run.Failed : results?.Count(r => r.Outcome is CaseOutcomes.Failed or CaseOutcomes.Error) ?? run.Failed,
            NotGraded = run.Ended ? run.NotGraded : results?.Count(r => r.Outcome == CaseOutcomes.NotGraded) ?? run.NotGraded,
            Total = run.Total,
            MinPassRate = run.MinPassRate,
            Cost = run.Cost?.ToString(CultureInfo.InvariantCulture),
            Result = run.State is EvaluationRunStates.Passed or EvaluationRunStates.Failed ? EvaluationResults.ResultOf(run) : null,
            Error = run.Error,
            StartedBy = run.StartedBy,
            StartedAt = run.StartedAt,
            FinishedAt = run.FinishedAt,
            Cases = results?.Select(r => new EvaluationResultView
            {
                Id = r.Key,
                Case = r.Case,
                Input = r.Input,
                Outcome = r.Outcome,
                Passed = r.Outcome == CaseOutcomes.Passed,
                Note = r.Note,
                Output = content ? r.Output : null,
                Checks = r.Checks,
                Run = r.Run,
                Cost = r.Cost?.ToString(CultureInfo.InvariantCulture),
                DurationMs = r.DurationMs,
                Score = r.Checks.Where(c => c.Score is not null).Select(c => (double)c.Score!.Value).DefaultIfEmpty(double.NaN).Average() is var mean && !double.IsNaN(mean) ? Math.Round(mean, 2) : null,
            }).ToList(),
        };
    }

    private static int Offset(string? cursor) => cursor is not null && int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var skip) ? skip : 0;

    private static Error? Rate(decimal? rate) => rate is < 0m or > 1m ? Field("minPassRate", "minPassRate is the share of cases a run must pass, from 0 to 1.") : null;

    private static Result<IReadOnlyList<string>> Graders(IReadOnlyList<string>? graders)
    {
        var named = (graders ?? []).Select(g => g?.Trim().ToLowerInvariant() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
        return named.FirstOrDefault(g => !EvaluationForms.Graders.Contains(g, StringComparer.Ordinal)) is { } unknown
            ? Field("graders", $"'{unknown}' is not a grader; the graders are {string.Join(", ", EvaluationForms.Graders)}.")
            : Result.Success<IReadOnlyList<string>>(named);
    }

    private static string SlugOf(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            text.Append(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? c : '-');
        }

        var slug = HyphenRun().Replace(text.ToString(), "-").Trim('-');
        slug = slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
        return slug.Length > 0 && char.IsAsciiLetterLower(slug[0]) ? slug : ("set-" + slug).TrimEnd('-');
    }

    private static Error Field(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    private static Error Invalid(string message) =>
        new("studio.evaluation.invalid", message, ErrorKind.Validation) { Fields = [new FieldError("cases", "invalid", message)] };

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    [GeneratedRegex("-+", RegexOptions.CultureInvariant)]
    private static partial Regex HyphenRun();
}
