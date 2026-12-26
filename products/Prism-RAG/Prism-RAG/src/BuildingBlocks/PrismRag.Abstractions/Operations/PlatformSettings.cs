using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Operations;

/// <summary>Where a setting may be set: for the whole platform, for one workspace, or both, a workspace's value winning.</summary>
[Flags]
public enum SettingScope
{
    /// <summary>For the whole platform.</summary>
    Platform = 1,

    /// <summary>For one workspace.</summary>
    Workspace = 2,

    /// <summary>For the platform, and overridden by a workspace.</summary>
    Both = Platform | Workspace,
}

/// <summary>
/// A typed runtime setting (FR-ADM-003): its name, its default, where it may be set, and the rule its values obey.
/// A module declares its settings as static fields and registers them with the platform.
/// </summary>
/// <typeparam name="T">The value's type, serialised as JSON.</typeparam>
/// <param name="Name">The stable name, such as <c>ratelimit.management_per_minute</c>.</param>
/// <param name="Default">The value while nobody has set one.</param>
/// <param name="Scope">Where it may be set.</param>
/// <param name="Description">What it governs, for the administrator.</param>
/// <param name="Validate">The rule a value obeys: null when it is valid, otherwise why not.</param>
public sealed record SettingKey<T>(string Name, T Default, SettingScope Scope, string Description, Func<T, string?>? Validate = null) : ISettingKey
{
    /// <inheritdoc />
    public Type ValueType => typeof(T);

    /// <inheritdoc />
    public object? DefaultValue => Default;

    /// <inheritdoc />
    public IReadOnlyList<string>? Choices { get; init; }

    /// <inheritdoc />
    public string? Check(object? value) => value is T typed ? Validate?.Invoke(typed) : $"The value of {Name} must be a {typeof(T).Name}.";
}

/// <summary>A setting without its type, as the administration endpoints list it.</summary>
public interface ISettingKey
{
    /// <summary>The stable name.</summary>
    string Name { get; }

    /// <summary>Where it may be set.</summary>
    SettingScope Scope { get; }

    /// <summary>What it governs.</summary>
    string Description { get; }

    /// <summary>The value's type.</summary>
    Type ValueType { get; }

    /// <summary>The value while nobody has set one.</summary>
    object? DefaultValue { get; }

    /// <summary>The values a setting of text may take, when it is one of a few; null otherwise.</summary>
    IReadOnlyList<string>? Choices { get; }

    /// <summary>Null when the value is valid for the setting, otherwise why not.</summary>
    string? Check(object? value);
}

/// <summary>
/// Runtime settings (design document 07, section 6: limits are runtime settings). A read is cached; a change is
/// seen by every host at once.
/// </summary>
public interface ISettings
{
    /// <summary>The value for the workspace if one is set there, else the platform's, else the default.</summary>
    Task<T> GetAsync<T>(SettingKey<T> key, WorkspaceId? workspace, CancellationToken cancellationToken);

    /// <summary>Sets the value for the platform (no workspace) or for a workspace, after checking it.</summary>
    Task<Result> SetAsync<T>(SettingKey<T> key, T value, WorkspaceId? workspace, CancellationToken cancellationToken);
}

/// <summary>A setting as the administration endpoints show it: an entry of the runtime settings catalogue (FR-ADM-003).</summary>
/// <param name="Name">The setting's name.</param>
/// <param name="Description">What it governs.</param>
/// <param name="Scope">Where it may be set: <c>platform</c>, <c>workspace</c> or <c>both</c>.</param>
/// <param name="Default">The default value, as JSON text.</param>
/// <param name="Value">The platform's value, as JSON text, when one is set.</param>
/// <param name="Group">What it belongs to: the part of its name before the first dot, such as <c>ratelimit</c>.</param>
/// <param name="Type">The kind of value: <c>integer</c>, <c>boolean</c>, <c>string</c> or <c>json</c>.</param>
/// <param name="Choices">The values a text setting may take, when it is one of a few.</param>
public sealed record SettingResponse(string Name, string Description, string Scope, string Default, string? Value, string Group, string Type, IReadOnlyList<string>? Choices);

/// <summary>A new value for a setting.</summary>
/// <param name="Value">The value, as JSON (a number, a string, a boolean…).</param>
public sealed record SetSettingRequest(System.Text.Json.JsonElement Value);

/// <summary>The stable codes of the settings errors.</summary>
public static class SettingErrorCodes
{
    /// <summary>No setting has this name.</summary>
    public const string Unknown = "setting.unknown";

    /// <summary>The value does not obey the setting's rule, or is of another type.</summary>
    public const string Invalid = "setting.invalid";

    /// <summary>The setting cannot be set at this scope.</summary>
    public const string WrongScope = "setting.wrong_scope";
}
