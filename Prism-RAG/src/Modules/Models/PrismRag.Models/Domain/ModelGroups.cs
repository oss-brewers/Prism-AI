using System.Text.Json;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Domain;

/// <summary>
/// A model group of a workspace (FR-MOD-013): a name and an ordered list of chat models, tried in turn when the one
/// before is unavailable, limiting calls or too slow. A group is named <c>name@workspace@group</c> wherever a model is,
/// and is never a member of another.
/// </summary>
internal sealed class ModelGroup : IWorkspaceOwned
{
    /// <summary>The longest name a group may have.</summary>
    public const int MaximumNameLength = 100;

    /// <summary>The longest description.</summary>
    public const int MaximumDescriptionLength = 500;

    /// <summary>The most members a group may have.</summary>
    public const int MaximumMembers = 10;

    private ModelGroup()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    /// <summary>The members' references in order, as JSON text of an array of strings.</summary>
    public string MembersJson { get; private set; } = "[]";

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>The members, in the order they are tried.</summary>
    public IReadOnlyList<ModelRef> Members => [.. (JsonSerializer.Deserialize<List<string>>(MembersJson) ?? []).Select(ModelRef.Parse)];

    /// <summary>The reference that names the group.</summary>
    public ModelRef Reference => ModelRef.ForGroup(Name);

    /// <summary>A new group, with a checked name and members.</summary>
    public static Result<ModelGroup> Create(Guid id, WorkspaceId workspace, string name, string? description, IReadOnlyList<string>? members, DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var trimmed = CheckName(name, failures);
        CheckDescription(description, failures);
        var parsed = CheckMembers(members, failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, ModelsErrorCodes.Invalid);
        }

        return new ModelGroup
        {
            Id = id,
            WorkspaceId = workspace,
            Name = trimmed,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            MembersJson = Serialize(parsed),
            CreatedAt = StoredTime.Of(now),
            UpdatedAt = StoredTime.Of(now),
        };
    }

    /// <summary>Changes what is given: a name, a description, or the members in a new order.</summary>
    public Result Update(string? name, string? description, IReadOnlyList<string>? members, DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var newName = name is null ? Name : CheckName(name, failures);
        if (description is not null)
        {
            CheckDescription(description, failures);
        }

        var newMembers = members is null ? Members : CheckMembers(members, failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, ModelsErrorCodes.Invalid);
        }

        Name = newName;
        Description = description is null ? Description : string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        MembersJson = Serialize(newMembers);
        UpdatedAt = StoredTime.Of(now);
        return Result.Success();
    }

    /// <summary>Adds a member at the position given, or at the end.</summary>
    public Result AddMember(string model, int? position, DateTimeOffset now)
    {
        var members = Members.ToList();
        var failures = new List<KeyValuePair<string, string>>();
        if (CheckMember(model, "model", failures) is not { } reference)
        {
            return new ValidationError(failures, ModelsErrorCodes.Invalid);
        }

        if (members.Contains(reference))
        {
            return Error.Conflict(ModelsErrorCodes.Invalid, $"{reference} is a member of the group already.");
        }

        if (members.Count == MaximumMembers)
        {
            return new ValidationError([new("model", $"A group has at most {MaximumMembers} members.")], ModelsErrorCodes.Invalid);
        }

        if (position is < 0 || position > members.Count)
        {
            return new ValidationError([new("position", $"Give a position from 0 to {members.Count}, or none for the end.")], ModelsErrorCodes.Invalid);
        }

        members.Insert(position ?? members.Count, reference);
        MembersJson = Serialize(members);
        UpdatedAt = StoredTime.Of(now);
        return Result.Success();
    }

    /// <summary>Removes a member; the last one stays, as a group without members is no group.</summary>
    public Result RemoveMember(string model, DateTimeOffset now)
    {
        var members = Members.ToList();
        if (!ModelRef.TryParse(model, out var reference) || !members.Remove(reference))
        {
            return Error.NotFound(ModelsErrorCodes.ModelNotFound, $"{model} is not a member of the group.");
        }

        if (members.Count == 0)
        {
            return Error.Conflict(ModelsErrorCodes.Invalid, "A group keeps at least one member; delete the group instead.");
        }

        MembersJson = Serialize(members);
        UpdatedAt = StoredTime.Of(now);
        return Result.Success();
    }

    private static string Serialize(IEnumerable<ModelRef> members) => JsonSerializer.Serialize(members.Select(member => member.ToString()).ToList());

    private static string CheckName(string? name, List<KeyValuePair<string, string>> failures)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaximumNameLength || trimmed.Contains('@', StringComparison.Ordinal))
        {
            failures.Add(new("name", $"Enter a name of 1 to {MaximumNameLength} characters, without @."));
        }

        return trimmed;
    }

    private static void CheckDescription(string? description, List<KeyValuePair<string, string>> failures)
    {
        if (description is { Length: > MaximumDescriptionLength })
        {
            failures.Add(new("description", $"Keep the description to {MaximumDescriptionLength} characters."));
        }
    }

    private static List<ModelRef> CheckMembers(IReadOnlyList<string>? members, List<KeyValuePair<string, string>> failures)
    {
        var parsed = new List<ModelRef>();
        if (members is not { Count: > 0 and <= MaximumMembers })
        {
            failures.Add(new("members", $"Give one to {MaximumMembers} models, in the order they are tried."));
            return parsed;
        }

        for (var index = 0; index < members.Count; index++)
        {
            if (CheckMember(members[index], $"members[{index}]", failures) is { } reference)
            {
                if (parsed.Contains(reference))
                {
                    failures.Add(new($"members[{index}]", $"{reference} is named twice."));
                }
                else
                {
                    parsed.Add(reference);
                }
            }
        }

        return parsed;
    }

    private static ModelRef? CheckMember(string? model, string field, List<KeyValuePair<string, string>> failures)
    {
        if (!ModelRef.TryParse(model, out var reference))
        {
            failures.Add(new(field, "Write the model as model@instance@provider, such as gpt-4o@main@openai."));
            return null;
        }

        if (reference.Provider == ModelRef.GroupProvider)
        {
            failures.Add(new(field, "A group cannot be a member of a group."));
            return null;
        }

        return reference;
    }
}
