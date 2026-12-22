using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Security;

namespace PrismRag.Infrastructure.Security;

/// <summary>
/// Keeps secrets out of logs (design document 07, section 4). It masks the value of every log property whose name
/// looks like a secret's (a password, a token, an API key), and every value the secret store has revealed in this
/// process, wherever it appears: in a property, in the message, in an exception's message.
/// </summary>
/// <param name="timeProvider">Where the time comes from, for forgetting values that were not revealed again.</param>
public sealed partial class SecretRedactor(TimeProvider timeProvider)
{
    /// <summary>What a masked value is replaced with.</summary>
    public const string Mask = "***";

    /// <summary>A value shorter than this is not registered: masking it would mangle ordinary text, and it is no secret worth the name.</summary>
    public const int MinimumLength = 6;

    /// <summary>How long a revealed value is remembered after its last reveal.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _revealed = new(StringComparer.Ordinal);

    /// <summary>True when a property of this name holds a secret.</summary>
    public static bool IsSecretName(string name) => !string.IsNullOrEmpty(name) && SecretName().IsMatch(name);

    /// <summary>The number of values remembered.</summary>
    public int Count => _revealed.Count;

    /// <summary>
    /// Remembers a value the secret store revealed, so that it is masked wherever it is logged. A value is
    /// remembered for the whole process, not for the scope that revealed it: a secret has no business in any log.
    /// </summary>
    public void Register(string value)
    {
        if (value is null || value.Length < MinimumLength)
        {
            return;
        }

        _revealed[value] = timeProvider.GetUtcNow();
        if (_revealed.Count > 1000)
        {
            Forget();
        }
    }

    /// <summary>The text with every remembered value masked.</summary>
    public string Redact(string text)
    {
        if (string.IsNullOrEmpty(text) || _revealed.IsEmpty)
        {
            return text;
        }

        var now = timeProvider.GetUtcNow();
        foreach (var (value, at) in _revealed)
        {
            if (now - at > Retention)
            {
                _revealed.TryRemove(value, out _);
                continue;
            }

            if (text.Contains(value, StringComparison.Ordinal))
            {
                text = text.Replace(value, Mask, StringComparison.Ordinal);
            }
        }

        return text;
    }

    /// <summary>True when the text holds a remembered value.</summary>
    public bool Holds(string? text) => !string.IsNullOrEmpty(text) && !string.Equals(Redact(text), text, StringComparison.Ordinal);

    private void Forget()
    {
        var cutoff = timeProvider.GetUtcNow() - Retention;
        foreach (var (value, at) in _revealed)
        {
            if (at < cutoff)
            {
                _revealed.TryRemove(value, out _);
            }
        }
    }

    [GeneratedRegex(@"(pass(word|wd|phrase)?|secret|token|api[-_]?key|credential|private[-_]?key|connection[-_]?string|authorization|cookie)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretName();
}

/// <summary>A logger factory that hands out loggers which redact before any provider sees an entry.</summary>
/// <param name="inner">The factory that holds the providers.</param>
/// <param name="redactor">The redactor of secrets.</param>
/// <param name="patterns">The deployment's redaction hook for logs (NFR-PRIV-005), when it is on for them.</param>
public sealed class RedactingLoggerFactory(ILoggerFactory inner, SecretRedactor redactor, IRedactor? patterns = null) : ILoggerFactory
{
    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new RedactingLogger(inner.CreateLogger(categoryName), redactor, patterns);

    /// <inheritdoc />
    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

    /// <inheritdoc />
    public void Dispose() => inner.Dispose();
}

/// <summary>
/// A logger that masks secrets in an entry's properties, message and exception, then the patterns of the redaction hook
/// in its message and text properties when it is on for logs, and passes it on.
/// </summary>
internal sealed class RedactingLogger(ILogger inner, SecretRedactor redactor, IRedactor? patterns = null) : ILogger
{
    private static readonly RedactionContext _logging = new(RedactionPurpose.Logging);

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => inner.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        if (!inner.IsEnabled(logLevel))
        {
            return;
        }

        var message = formatter(state, exception);
        var properties = new List<KeyValuePair<string, object?>>();
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            foreach (var (name, value) in pairs)
            {
                if (name == "{OriginalFormat}")
                {
                    properties.Add(new(name, value));
                    continue;
                }

                if (SecretRedactor.IsSecretName(name) && value is not null)
                {
                    // The value appears in the message too, where the template put it.
                    if (value.ToString() is { Length: > 0 } text)
                    {
                        message = message.Replace(text, SecretRedactor.Mask, StringComparison.Ordinal);
                    }

                    properties.Add(new(name, SecretRedactor.Mask));
                    continue;
                }

                properties.Add(new(name, value is string text2 ? Patterns(redactor.Redact(text2)) : value));
            }
        }

        message = Patterns(redactor.Redact(message));
        var safeException = exception is not null && redactor.Holds(exception.ToString())
            ? new RedactedException(exception.GetType().FullName ?? "Exception", redactor.Redact(exception.ToString()))
            : exception;
        inner.Log(logLevel, eventId, new RedactedState(properties, message), safeException, static (state, _) => state.Message);
    }

    private string Patterns(string text) => patterns is null ? text : patterns.Redact(text, _logging);

    /// <summary>The entry as it is passed on: the masked properties, and the masked message as its text.</summary>
    private sealed class RedactedState(IReadOnlyList<KeyValuePair<string, object?>> properties, string message) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public string Message { get; } = message;

        public int Count => properties.Count;

        public KeyValuePair<string, object?> this[int index] => properties[index];

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => properties.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public override string ToString() => Message;
    }
}

/// <summary>An exception that stood for another whose text held a secret: its type's name and its masked text.</summary>
public sealed class RedactedException : Exception
{
    private readonly string _text = string.Empty;

    /// <summary>Creates the exception.</summary>
    public RedactedException()
    {
    }

    /// <summary>Creates the exception.</summary>
    public RedactedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public RedactedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Stands for an exception of the given type with the given masked text.</summary>
    public RedactedException(string originalType, string redactedText)
        : base($"{originalType} (redacted)")
    {
        _text = redactedText;
    }

    /// <inheritdoc />
    public override string ToString() => string.IsNullOrEmpty(_text) ? base.ToString() : _text;
}

/// <summary>The selected secret store, with every revealed value registered with the redactor.</summary>
/// <param name="inner">The store the configuration selected.</param>
/// <param name="redactor">The redactor.</param>
public sealed class RedactingSecretStore(ISecretStore inner, SecretRedactor redactor) : ISecretStore
{
    /// <summary>The store underneath.</summary>
    public ISecretStore Inner => inner;

    /// <inheritdoc />
    public Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken)
    {
        redactor.Register(value);
        return inner.StoreAsync(scope, name, value, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken)
    {
        var value = await inner.RevealAsync(reference, cancellationToken).ConfigureAwait(false);
        redactor.Register(value);
        return value;
    }

    /// <inheritdoc />
    public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken) => inner.DeleteAsync(reference, cancellationToken);

    /// <inheritdoc />
    public Task RotateKeysAsync(CancellationToken cancellationToken) => inner.RotateKeysAsync(cancellationToken);
}

/// <summary>Registers the redaction of logs.</summary>
public static class SecretRedactionServiceCollectionExtensions
{
    /// <summary>
    /// Puts the redacting logger factory in front of the host's providers, whichever registered them and when,
    /// and registers the redactor that the secret store reports revealed values to.
    /// </summary>
    public static IServiceCollection AddPrismRagSecretRedaction(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(SecretRedactor)))
        {
            return services;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<SecretRedactor>();
        services.AddLogging();
        services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(provider => new RedactingLoggerFactory(
            ActivatorUtilities.CreateInstance<LoggerFactory>(provider),
            provider.GetRequiredService<SecretRedactor>(),
            provider.GetService<RedactionOptions>() is { Enabled: true, RedactLogs: true } ? provider.GetServices<IRedactor>().LastOrDefault() : null)));
        return services;
    }
}
