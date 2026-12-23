using System.Text.Json;
using Microsoft.Extensions.Logging;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Tests.Secrets;

/// <summary>WP-3.7: a secret is held as Prism Gateway's <see cref="SecretValue"/>, the type Prism-Agents shares with it, which never prints its
/// value: <c>ToString</c>, JSON and logging yield the mask, and <c>Reveal</c>, the only way to read it, registers the value with the masker
/// (design 09, section 7; SEC-4).</summary>
[Trait("Category", "Unit")]
public sealed class SecretValueTests
{
    private const string Value = "sk-live-0123456789-secret";

    [Fact]
    public void ToString_and_JSON_yield_no_value()
    {
        var secret = new SecretValue(Value, "v7");
        secret.ToString().Should().Be("***");
        $"{secret}".Should().Be("***");
        var json = JsonSerializer.Serialize(new { Credential = secret });
        json.Should().NotContain(Value).And.Contain("v7", "the version is not secret");
    }

    [Fact]
    public void A_logged_secret_yields_the_mask()
    {
        var lines = new List<string>();
        using (var factory = LoggerFactory.Create(b => b.AddProvider(new CapturingProvider(lines))))
        {
            factory.CreateLogger("test").LogWarning("Calling the service with {Credential}.", new SecretValue(Value));
        }

        lines.Should().ContainSingle().Which.Should().Be("Calling the service with ***.");
    }

    [Fact]
    public void Reveal_returns_the_value_and_registers_it_with_the_masker()
    {
        var value = "reveal-" + Guid.NewGuid().ToString("N");
        SecretMasker.Mask($"error: {value}").Should().Contain(value, "a value is masked once it was revealed");
        new SecretValue(value).Reveal().Should().Be(value);
        SecretMasker.Mask($"error: {value}").Should().Be("error: ***");
    }

    [Fact]
    public void The_value_cannot_be_disposed_of_and_is_released_with_the_cache_entry_instead()
    {
        // Revised 2026-12-23 (WP-3.7): the plan's disposal that clears the value does not exist on Prism Gateway's SecretValue, which holds a
        // string, and a string cannot be cleared. What bounds a value's life is the secret cache's maximum age (SecretRotationTests).
        typeof(SecretValue).Should().NotImplement<IDisposable>();
        typeof(SecretValue).GetProperties().Select(p => p.Name).Should().Equal("Version");
    }

    private sealed class CapturingProvider(List<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Capturing(lines);

        public void Dispose()
        {
        }

        private sealed class Capturing(List<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Add(formatter(state, exception));
        }
    }
}
