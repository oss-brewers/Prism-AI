using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Security;
using PrismRag.Testing.Plugins;

namespace PrismRag.Infrastructure.Tests.Security;

/// <summary>Captures what reaches a provider: the message, the properties and the exception's text.</summary>
public sealed class CapturedLogs : ILoggerProvider
{
    private readonly ConcurrentQueue<(string Message, IReadOnlyList<KeyValuePair<string, object?>> Properties, string? Exception)> _entries = new();

    public IReadOnlyList<(string Message, IReadOnlyList<KeyValuePair<string, object?>> Properties, string? Exception)> Entries => [.. _entries];

    public string All => string.Join("\n", _entries.Select(entry => $"{entry.Message} | {string.Join(",", entry.Properties.Select(pair => $"{pair.Key}={pair.Value}"))} | {entry.Exception}"));

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturedLogs logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            logs._entries.Enqueue((formatter(state, exception), state as IReadOnlyList<KeyValuePair<string, object?>> ?? [], exception?.ToString()));
    }
}

[Trait("Category", "Unit")]
public sealed partial class SecretRedactorTests : IDisposable
{
    private readonly FakeTimeProvider _time = new();
    private readonly SecretRedactor _redactor;
    private readonly CapturedLogs _logs = new();
    private readonly ILoggerFactory _factory;
    private readonly ILogger _logger;

    public SecretRedactorTests()
    {
        _redactor = new SecretRedactor(_time);
        _factory = new RedactingLoggerFactory(LoggerFactory.Create(logging => logging.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace)), _redactor);
        _logger = _factory.CreateLogger("test");
    }

    [Theory]
    [InlineData("ApiKey")]
    [InlineData("apiKey")]
    [InlineData("api_key")]
    [InlineData("Password")]
    [InlineData("passwd")]
    [InlineData("Token")]
    [InlineData("AccessToken")]
    [InlineData("ClientSecret")]
    [InlineData("ConnectionString")]
    [InlineData("Authorization")]
    public void Property__named_like_a_secret__is_masked_in_the_property_and_the_message(string name)
    {
        LogWithProperty(_logger, name, "hunter2-value");

        var entry = _logs.Entries.Single();
        entry.Message.Should().NotContain("hunter2-value").And.Contain(SecretRedactor.Mask);
        entry.Properties.Should().Contain(new KeyValuePair<string, object?>(name, SecretRedactor.Mask));
    }

    [Fact]
    public void Value__registered__is_masked_wherever_it_appears()
    {
        _redactor.Register("sk-registered-0123456789");

        LogDetail(_logger, "the key sk-registered-0123456789 was refused");
        LogFailure(_logger, "call", new InvalidOperationException("401 for sk-registered-0123456789"));

        _logs.All.Should().NotContain("sk-registered-0123456789");
        _logs.Entries[0].Message.Should().Be("Detail: the key *** was refused");
        _logs.Entries[0].Properties.Should().Contain(new KeyValuePair<string, object?>("Detail", "the key *** was refused"));
        _logs.Entries[1].Exception.Should().Contain("InvalidOperationException").And.Contain("401 for ***");
    }

    [Fact]
    public void Values__not_secret__are_left_as_they_are()
    {
        _redactor.Register("sk-registered-0123456789");

        LogWithProperty(_logger, "DocumentName", "quarterly report.pdf");
        LogFailure(_logger, "parse", new InvalidOperationException("the file is damaged"));

        _logs.Entries[0].Message.Should().Be("DocumentName: quarterly report.pdf");
        _logs.Entries[0].Properties.Should().Contain(new KeyValuePair<string, object?>("DocumentName", "quarterly report.pdf"));
        _logs.Entries[1].Exception.Should().Contain("the file is damaged");
    }

    [Fact]
    public void Register__a_short_value__is_ignored_so_ordinary_words_are_not_masked()
    {
        _redactor.Register("abc");

        LogDetail(_logger, "abc is three letters");

        _logs.Entries.Single().Message.Should().Contain("abc is three letters");
        _redactor.Count.Should().Be(0);
    }

    [Fact]
    public void Register__a_value_not_revealed_again_for_an_hour__is_forgotten()
    {
        _redactor.Register("sk-forgotten-0123456789");
        _time.Advance(SecretRedactor.Retention + TimeSpan.FromMinutes(1));

        _redactor.Redact("sk-forgotten-0123456789").Should().Be("sk-forgotten-0123456789");
        _redactor.Count.Should().Be(0);
    }

    [Fact]
    public void Logger__disabled_level__is_not_formatted_or_passed_on()
    {
        using var factory = new RedactingLoggerFactory(LoggerFactory.Create(logging => logging.AddProvider(_logs).SetMinimumLevel(LogLevel.Warning)), _redactor);
        var logger = factory.CreateLogger("quiet");

        LogDetail(logger, "below the minimum level");

        _logs.Entries.Should().BeEmpty();
        logger.IsEnabled(LogLevel.Information).Should().BeFalse();
        FluentActions.Invoking(() => logger.BeginScope("scope")?.Dispose()).Should().NotThrow("scopes are passed on to the providers");
    }

    [Fact]
    public async Task Host__the_selected_secret_store__reports_revealed_values_to_the_redactor()
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(_logs));
        services.AddPrismRagSecretRedaction();
        services.AddPrismRagSecretRedaction();
        await using var provider = services.BuildServiceProvider();
        var secrets = new RedactingSecretStore(new InMemorySecretStore(), provider.GetRequiredService<SecretRedactor>());
        var logger = provider.GetRequiredService<ILogger<SecretRedactorTests>>();

        var reference = await secrets.StoreAsync(SecretScope.Platform, "provider-key", "sk-from-the-store-0123456789", TestContext.Current.CancellationToken);
        var value = await secrets.RevealAsync(reference, TestContext.Current.CancellationToken);
        await secrets.RotateKeysAsync(TestContext.Current.CancellationToken);
        LogDetail(logger, "using " + value);
        await secrets.DeleteAsync(reference, TestContext.Current.CancellationToken);

        provider.GetRequiredService<ILoggerFactory>().Should().BeOfType<RedactingLoggerFactory>();
        secrets.Inner.Should().BeOfType<InMemorySecretStore>();
        _logs.All.Should().NotContain("sk-from-the-store-0123456789").And.Contain("using ***");
    }

    [Fact]
    public void Exception__redacted__keeps_the_type_name_and_the_masked_text()
    {
        var exception = new RedactedException("System.InvalidOperationException", "401 for ***");

        exception.Message.Should().Be("System.InvalidOperationException (redacted)");
        exception.ToString().Should().Be("401 for ***");
        new RedactedException().ToString().Should().Contain(nameof(RedactedException));
        new RedactedException("m", new InvalidOperationException()).InnerException.Should().NotBeNull();
        new RedactedException("m").Message.Should().Be("m");
    }

    public void Dispose()
    {
        _factory.Dispose();
        _logs.Dispose();
    }

    // The name of the property is the case, so the entry is built as a generated logger builds one: the properties,
    // the template, and a formatter that puts the value in the message.
    private static void LogWithProperty(ILogger logger, string name, string value)
    {
        List<KeyValuePair<string, object?>> state = [new(name, value), new("{OriginalFormat}", $"{name}: {{{name}}}")];
        logger.Log(LogLevel.Information, default, state, null, (_, _) => $"{name}: {value}");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Detail: {Detail}")]
    private static partial void LogDetail(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "The {Operation} failed")]
    private static partial void LogFailure(ILogger logger, string operation, Exception exception);
}
