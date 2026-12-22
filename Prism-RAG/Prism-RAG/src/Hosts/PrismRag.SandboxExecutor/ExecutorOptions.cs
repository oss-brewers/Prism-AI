using System.ComponentModel.DataAnnotations;

namespace PrismRag.SandboxExecutor;

/// <summary>The executor's settings, read from <c>Sandbox</c> (in a container, <c>Sandbox__MaxConcurrent</c> and so on).</summary>
internal sealed class ExecutorOptions
{
    /// <summary>The section the settings are read from.</summary>
    public const string Section = "Sandbox";

    /// <summary>How many programs run at once; a request beyond them waits its turn.</summary>
    [Range(1, 64)]
    public int MaxConcurrent { get; set; } = 4;

    /// <summary>The longest a program runs when its request names no time, in seconds.</summary>
    [Range(1, 3600)]
    public int DefaultTimeoutSeconds { get; set; } = 30;

    /// <summary>The longest a program may run whatever its request asks, in seconds.</summary>
    [Range(1, 3600)]
    public int MaximumTimeoutSeconds { get; set; } = 300;

    /// <summary>The address space a program may use when its request names none, in MiB (Linux only).</summary>
    [Range(16, 65536)]
    public int MemoryLimitMb { get; set; } = 512;

    /// <summary>The bearer token every request must carry, read from <see cref="TokenFile"/> when that is set; none when empty.</summary>
    public string? Token { get; set; }

    /// <summary>A file that holds the token, such as a mounted secret.</summary>
    public string? TokenFile { get; set; }

    /// <summary>The folder each run's own folder is made in.</summary>
    [Required]
    public string WorkRoot { get; set; } = "/work";

    /// <summary>The Python interpreter.</summary>
    [Required]
    public string Python { get; set; } = "python3";

    /// <summary>The JavaScript runtime.</summary>
    [Required]
    public string Node { get; set; } = "node";

    /// <summary>The most bytes kept of each of a program's standard output and error.</summary>
    [Range(1024, 16 * 1024 * 1024)]
    public int MaxOutputBytes { get; set; } = 1024 * 1024;

    /// <summary>The most bytes of files a program may leave in its output folder to be returned.</summary>
    [Range(0, 256 * 1024 * 1024)]
    public int MaxFileBytes { get; set; } = 16 * 1024 * 1024;
}
