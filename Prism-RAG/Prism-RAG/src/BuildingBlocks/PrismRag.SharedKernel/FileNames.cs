namespace PrismRag.SharedKernel;

/// <summary>File names that come from outside: an upload, a response header, a request body.</summary>
public static class FileNames
{
    /// <summary>
    /// The name without the folders in front of it, with both <c>/</c> and <c>\</c> taken as separators on every system.
    /// <see cref="Path.GetFileName(string)"/> knows the separators of the system it runs on, so on Linux it keeps the
    /// folders of a name a Windows client sent. Empty when the name is missing or ends in a separator.
    /// </summary>
    /// <param name="name">The name as it was given, with or without folders.</param>
    public static string WithoutPath(string? name) => name is null ? string.Empty : name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
}
