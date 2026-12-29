using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Security;

namespace PrismRag.Security.Tests;

/// <summary>
/// The redaction hook's reference implementation and its pattern sets (NFR-PRIV-005, threat T14, WP-9.10): each set masks
/// what it names and leaves ordinary text alone; card numbers and IBANs only when their checksums hold; the deployment's
/// own patterns; the host registers it when the configuration turns it on, and the logs pass through it. Values that look
/// like credentials are assembled while the tests run, so that no file holds one.
/// </summary>
public sealed partial class RedactionTests
{
    private static readonly RedactionContext _model = new(RedactionPurpose.ModelCall);

    public static TheoryData<string, string, string> Masked => new()
    {
        { "email", "Write to jane.doe+news@mail.example.co.uk today.", "jane.doe+news@mail.example.co.uk" },
        { "payment-card", "Card 4111 1111 1111 1111 was charged.", "4111 1111 1111 1111" },
        { "payment-card", "Card 5555-5555-5555-4444 was charged.", "5555-5555-5555-4444" },
        { "iban", "Pay GB82 WEST 1234 5698 7654 32 by Friday.", "GB82 WEST 1234 5698 7654 32" },
        { "iban", "Konto DE89370400440532013000 bitte.", "DE89370400440532013000" },
        { "ip-address", "The client was 203.0.113.42 at noon.", "203.0.113.42" },
        { "ip-address", "Over 2001:0db8:85a3:0000:0000:8a2e:0370:7334 it came.", "2001:0db8:85a3:0000:0000:8a2e:0370:7334" },
        { "us-ssn", "SSN 123-45-6789 on file.", "123-45-6789" },
        { "uk-nino", "NI number AB 12 34 56 C recorded.", "AB 12 34 56 C" },
        { "phone", "Call +44 20 7946 0958 now.", "+44 20 7946 0958" },
        { "credentials", $"Authorization: Bearer {Made("eyJhbGciOiJIUzI1NiJ9", ".", "eyJzdWIiOiIxMjM0NTY3ODkwIn0", ".", "c2lnbmF0dXJlLXZhbHVlLWhlcmU")}", Made("eyJhbGciOiJIUzI1NiJ9", ".", "eyJzdWIiOiIxMjM0NTY3ODkwIn0", ".", "c2lnbmF0dXJlLXZhbHVlLWhlcmU") },
        { "credentials", $"key {Made("s", "k-", "fixture", new string('q', 24))} leaked", Made("s", "k-", "fixture", new string('q', 24)) },
        { "credentials", $"id {Made("AK", "IA", new string('Q', 16))} leaked", Made("AK", "IA", new string('Q', 16)) },
        { "credentials", $"token {Made("gh", "p_", new string('a', 36))} leaked", Made("gh", "p_", new string('a', 36)) },
        { "credentials", $"key {Made("prismrag_", "abcd1234_", new string('Z', 43))} leaked", Made("prismrag_", "abcd1234_", new string('Z', 43)) },
        { "credentials", $"config password={Made("hunter", "2-fixture")}", Made("hunter", "2-fixture") },
        { "credentials", Made("-----BEGIN ", "PRIVATE KEY-----\nMIIB", "fixture\n-----END ", "PRIVATE KEY-----"), "MIIBfixture" },
    };

    public static TheoryData<string, string> Kept => new()
    {
        { "payment-card", "Order 4111 1111 1111 1112 shipped." },
        { "payment-card", "The year 2026 had 365 days." },
        { "iban", "Ref GB82 WEST 1234 5698 7654 33 is wrong." },
        { "email", "An @ sign alone, or user@ with no domain." },
        { "us-ssn", "Part 000-12-3456 is not a number in use." },
        { "credentials", "The password policy asks for twelve characters." },
        { "ip-address", "Version 1.2.3 of the tool." },
    };

    [Theory]
    [MemberData(nameof(Masked))]
    public void A_set__masks_what_it_names(string set, string text, string value)
    {
        var redacted = Redactor(set).Redact(text, _model);

        redacted.Should().NotContain(value).And.Contain($"[REDACTED:{set}]");
    }

    [Theory]
    [MemberData(nameof(Kept))]
    public void A_set__leaves_ordinary_text_alone(string set, string text) =>
        Redactor(set).Redact(text, _model).Should().Be(text);

    [Fact]
    public void Without_named_sets__the_defaults_apply()
    {
        var redactor = new PatternRedactor(new RedactionOptions { Enabled = true });

        var redacted = redactor.Redact("jane@example.com paid with 4111111111111111 to GB82WEST12345698765432; client 203.0.113.42.", _model);

        redacted.Should().Be("[REDACTED:email] paid with [REDACTED:payment-card] to [REDACTED:iban]; client 203.0.113.42.", "the address of a client is not in the default sets");
        PatternRedactor.DefaultSets.Should().Equal("email", "payment-card", "iban", "credentials");
    }

    [Fact]
    public void A_pattern_of_the_deployments_own__masks_under_its_name()
    {
        var options = new RedactionOptions { Enabled = true };
        options.PatternSets.Add("email");
        options.Patterns["employee-id"] = @"\bEMP-\d{6}\b";

        new PatternRedactor(options).Redact("EMP-123456 wrote from a@b.example.", _model).Should().Be("[REDACTED:employee-id] wrote from [REDACTED:email].");
    }

    [Fact]
    public void A_set_or_pattern_that_is_wrong__is_refused_naming_its_key()
    {
        var options = new RedactionOptions { Enabled = true };
        options.PatternSets.Add("passports");
        options.Patterns["broken"] = "([unclosed";

        PatternRedactor.Problems(options).Should().HaveCount(2).And.Contain(problem => problem.Contains("PatternSets", StringComparison.Ordinal) && problem.Contains("passports", StringComparison.Ordinal))
            .And.Contain(problem => problem.Contains("Patterns:broken", StringComparison.Ordinal));
        FluentActions.Invoking(() => new PatternRedactor(options)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void An_expression_that_runs_too_long__masks_the_text_whole()
    {
        var options = new RedactionOptions { Enabled = true };
        options.PatternSets.Add("email");
        options.Patterns["catastrophic"] = "^(a|aa)+$";

        new PatternRedactor(options).Redact(new string('a', 5_000) + "!", _model).Should().Be("[REDACTED:catastrophic]");
    }

    [Fact]
    public void The_host__registers_the_redactor_when_it_is_on__and_its_logs_pass_through_it()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Redaction:Enabled"] = "true",
            ["Prism:Rag:Redaction:PatternSets:0"] = "email",
        }).Build();
        var captured = new CapturingProvider();
        var services = new ServiceCollection().AddLogging(logging => logging.AddProvider(captured));
        services.AddPrismRagRedaction(configuration).AddPrismRagSecretRedaction();
        using var provider = services.BuildServiceProvider();

        provider.GetServices<IRedactor>().Should().ContainSingle().Which.Should().BeOfType<PatternRedactor>();
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Fixture");
        LogMessage(logger, "jane@example.com");
        captured.Messages.Should().ContainSingle().Which.Should().Be("A message from [REDACTED:email].");

        var off = new ServiceCollection().AddPrismRagRedaction(new ConfigurationBuilder().Build());
        off.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IRedactor), "the hook is off by default");
    }

    private static PatternRedactor Redactor(string set)
    {
        var options = new RedactionOptions { Enabled = true };
        options.PatternSets.Add(set);
        return new PatternRedactor(options);
    }

    private static string Made(params string[] parts) => string.Concat(parts);

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "A message from {Sender}.")]
    private static partial void LogMessage(ILogger logger, string sender);

    private sealed class CapturingProvider : ILoggerProvider
    {
        public List<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Capturing(Messages);

        public void Dispose()
        {
        }

        private sealed class Capturing(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Add(formatter(state, exception));
        }
    }
}
