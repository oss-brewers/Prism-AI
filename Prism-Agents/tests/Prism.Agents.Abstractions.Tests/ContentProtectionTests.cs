using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Files;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-3.9: the envelope of a content column, its encryption with AES-256-GCM under a tenant's data key bound to its row, and the
/// redaction of content for persistence (design 02, section 9; design 09, section 9; SEC-8, NFR-SEC-4).</summary>
[Trait("Category", "Unit")]
public sealed class ContentProtectionTests
{
    private static readonly TenantId Acme = new("acme");
    private static readonly ContentBinding Row = new(Acme, "run_tool_calls", "arguments", "run-1/0/call-1");
    private static readonly JsonElement Arguments = JsonElement.Parse("""{"card":"4111 1111 1111 1111","amount":12,"note":["SECRET one","plain"]}""");

    [Fact]
    public async Task A_value_in_clear_is_wrapped_in_format_1_with_no_flag_and_reads_back_as_written()
    {
        var envelope = ContentProtector.Seal(null, Row, Arguments);

        (envelope[0], envelope[1]).Should().Be((ContentEnvelope.FormatVersion, (byte)0));
        ContentEnvelope.IsEncrypted(envelope).Should().BeFalse();
        ContentEnvelope.KeyId(envelope).Should().BeNull();
        (await ContentProtector.None.OpenJsonAsync(Row, envelope, default)).GetRawText().Should().Be(Arguments.GetRawText());
        Encoding.UTF8.GetString(ContentEnvelope.Unwrap(envelope).Span).Should().Be(Arguments.GetRawText());
    }

    [Fact]
    public async Task An_encrypted_value_names_its_key_holds_no_clear_text_and_decrypts_only_bound_to_its_row()
    {
        var keys = new Keys();
        var protector = new ContentProtector(null, keys);
        var key = await protector.GetSealingKeyAsync(Acme, default);
        var envelope = ContentProtector.Seal(key, Row, Arguments);

        ContentEnvelope.IsEncrypted(envelope).Should().BeTrue();
        ContentEnvelope.KeyId(envelope).Should().Be("k1");
        Encoding.UTF8.GetString(envelope).Should().NotContain("4111").And.NotContain("amount");
        (await protector.OpenJsonAsync(Row, envelope, default)).GetRawText().Should().Be(Arguments.GetRawText());
        foreach (var other in new[] { Row with { Tenant = new TenantId("other") }, Row with { Table = "run_steps" }, Row with { Column = "result" }, Row with { Key = "run-1/0/call-2" } })
        {
            var read = () => protector.OpenAsync(other, envelope, default).AsTask();
            (await read.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ContentCorrupt, "a row copied elsewhere does not decrypt");
        }
    }

    [Fact]
    public async Task A_changed_byte_of_the_ciphertext_or_its_tag_is_detected()
    {
        var keys = new Keys();
        var protector = new ContentProtector(null, keys);
        var envelope = ContentProtector.Seal(await protector.GetSealingKeyAsync(Acme, default), Row, Arguments);
        foreach (var at in new[] { envelope.Length - 1, envelope.Length - 20, 3 + 2 + 1 })
        {
            var changed = (byte[])envelope.Clone();
            changed[at] ^= 0x01;
            var read = () => protector.OpenAsync(Row, changed, default).AsTask();
            (await read.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ContentCorrupt);
        }
    }

    [Fact]
    public async Task A_key_the_provider_no_longer_holds_or_cannot_give_fails_the_read_with_a_clear_error()
    {
        var keys = new Keys();
        var writer = new ContentProtector(null, keys);
        var envelope = ContentProtector.Seal(await writer.GetSealingKeyAsync(Acme, default), Row, Arguments);

        keys.Forget("k1");
        var missing = () => new ContentProtector(null, keys).OpenAsync(Row, envelope, default).AsTask();
        var error = (await missing.Should().ThrowAsync<AgentException>()).Which.Error;
        (error.Code, error.Retryable).Should().Be((AgentErrorCodes.ContentKeyUnavailable, false));
        error.Message.Should().Contain("'k1'").And.Contain("acme");

        keys.Fail = true;
        var failing = () => new ContentProtector(null, keys).OpenAsync(Row, envelope, default).AsTask();
        (await failing.Should().ThrowAsync<AgentException>()).Which.Error.Retryable.Should().BeTrue("a provider that fails may answer the next time");
        var sealing = () => new ContentProtector(null, keys).GetSealingKeyAsync(Acme, default).AsTask();
        (await sealing.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ContentKeyUnavailable);

        var none = () => ContentProtector.None.OpenAsync(Row, envelope, default).AsTask();
        (await none.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ContentKeyUnavailable);
        var unwrap = () => ContentEnvelope.Unwrap(envelope);
        unwrap.Should().Throw<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.ContentKeyUnavailable);
    }

    [Fact]
    public async Task A_read_key_is_kept_for_a_while_and_asked_again_after()
    {
        var keys = new Keys();
        var time = new FakeTimeProvider();
        var protector = new ContentProtector(null, keys, time: time);
        var envelope = ContentProtector.Seal(await protector.GetSealingKeyAsync(Acme, default), Row, Arguments);
        await protector.OpenAsync(Row, envelope, default);
        await protector.OpenAsync(Row, envelope, default);
        keys.Reads.Should().Be(1);
        time.Advance(TimeSpan.FromMinutes(6));
        await protector.OpenAsync(Row, envelope, default);
        keys.Reads.Should().Be(2);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 2, 0, 1 })]
    [InlineData(new byte[] { 1, 1, 1 })]
    [InlineData(new byte[] { 1, 2, 0, 1, 2 })]
    [InlineData(new byte[] { 1, 2, 5, 1, 2 })]
    public async Task An_envelope_this_release_cannot_read_is_refused(byte[] envelope)
    {
        var read = () => new ContentProtector(null, new Keys()).OpenAsync(Row, envelope, default).AsTask();
        (await read.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ContentCorrupt);
    }

    [Fact]
    public void Redaction_rewrites_every_string_value_and_no_property_name()
    {
        var protector = new ContentProtector(new Masking(), null);
        var redacted = protector.Redact(Acme, Arguments);

        redacted.GetRawText().Should().Be("""{"card":"[card]","amount":12,"note":["[secret] one","plain"]}""");
        protector.TryRedact(Acme, Arguments, out _).Should().BeTrue();
        protector.Redact(Acme, (string?)"call SECRET").Should().Be("call [secret]");
        protector.Redact(Acme, (JsonElement?)null).Should().BeNull();
    }

    [Fact]
    public void Content_the_redactor_leaves_alone_keeps_its_text_and_every_string_is_asked_once()
    {
        var masking = new Masking();
        var protector = new ContentProtector(masking, null);
        var plain = JsonElement.Parse("""{ "b" : [ "x", "y" ],   "a": "z" }""");

        protector.TryRedact(Acme, plain, out var same).Should().BeFalse();
        same.GetRawText().Should().Be(plain.GetRawText(), "the text, with its spacing, is unchanged");
        masking.Calls.Should().Be(3);
        masking.Contexts.Should().OnlyContain(c => c == new RedactionContext(RedactionPurpose.Persistence, Acme));
        ContentProtector.None.Redact(Acme, Arguments).GetRawText().Should().Be(Arguments.GetRawText());
    }

    [Fact]
    public void A_redactor_that_throws_or_returns_nothing_fails_closed_without_quoting_the_content()
    {
        foreach (var redactor in new IRedactor[] { new Throwing(), new Nothing() })
        {
            var redact = () => new ContentProtector(redactor, null).Redact(Acme, Arguments);
            var error = redact.Should().Throw<AgentException>().Which.Error;
            error.Code.Should().Be(AgentErrorCodes.RedactionFailed);
            error.Message.Should().NotContain("4111").And.NotContain("SECRET");
        }
    }

    [Fact]
    public void The_lossy_resume_redacts_resume_content_at_once_only_with_a_redactor()
    {
        new ContentProtector(new Masking(), null, allowLossyResume: true).RedactsResumeContentAtOnce.Should().BeTrue();
        new ContentProtector(new Masking(), null).RedactsResumeContentAtOnce.Should().BeFalse();
        new ContentProtector(null, null, allowLossyResume: true).RedactsResumeContentAtOnce.Should().BeFalse();
        (ContentProtector.None.Redacts, ContentProtector.None.Encrypts).Should().Be((false, false));
        new ContentProtector(null, new Keys()).Encrypts.Should().BeTrue();
    }

    [Fact]
    public void A_data_key_has_32_bytes_and_a_short_printable_id_and_prints_as_its_id()
    {
        var key = new DataKey("tenant-acme/v3", new byte[32]);
        key.ToString().Should().Be("DataKey tenant-acme/v3");
        var shortKey = () => new DataKey("k", new byte[16]);
        var noId = () => new DataKey("", new byte[32]);
        var longId = () => new DataKey(new string('k', 256), new byte[32]);
        var control = () => new DataKey("k\n1", new byte[32]);
        shortKey.Should().Throw<ArgumentException>();
        noId.Should().Throw<ArgumentException>();
        longId.Should().Throw<ArgumentException>();
        control.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_binding_is_the_four_parts_joined_by_the_unit_separator()
    {
        Encoding.UTF8.GetString(Row.ToAssociatedData()).Should().Be("acme\u001Frun_tool_calls\u001Farguments\u001Frun-1/0/call-1");
    }

    [Theory]
    [InlineData("text/csv", true)]
    [InlineData("TEXT/CSV; charset=utf-8", true)]
    [InlineData("image/png", true)]
    [InlineData("application/pdf", false)]
    [InlineData("image", false)]
    public void A_media_type_is_allowed_exactly_or_by_its_range(string mediaType, bool allowed)
    {
        var options = new FilesOptions { AllowedMediaTypes = ["text/csv", "image/*"] };
        options.Allows(mediaType).Should().Be(allowed);
        new FilesOptions().Allows(mediaType).Should().BeTrue("an empty list allows every type");
    }

    [Fact]
    public void A_file_may_hold_the_least_of_its_limit_and_what_remains_of_its_run_and_its_tenant()
    {
        var limits = new FileLimits(new FilesOptions { MaxFileBytes = 100, MaxRunBytes = 250, MaxTenantBytes = 1000 });
        var ofRun = new NewFile { Name = "a.csv", MediaType = "text/csv", Run = new RunId("run-1"), CreatedAt = DateTimeOffset.UnixEpoch };
        var loose = ofRun with { Run = null };

        limits.AllowanceFor(ofRun, 0, 0).Should().Be(new FileAllowance(100, "Prism:Agents:Files:MaxFileBytes"));
        limits.AllowanceFor(ofRun, 200, 0).Should().Be(new FileAllowance(50, "Prism:Agents:Files:MaxRunBytes"));
        limits.AllowanceFor(loose, 200, 0).Bytes.Should().Be(100, "a file of no run has no run to count");
        limits.AllowanceFor(ofRun, 0, 980).Should().Be(new FileAllowance(20, "Prism:Agents:Files:MaxTenantBytes"));
        limits.AllowanceFor(ofRun, 300, 0).Bytes.Should().Be(0);
        limits.LimitsTenant.Should().BeTrue();
        FileLimits.Default.LimitsTenant.Should().BeFalse();
        var exceeded = limits.AllowanceFor(ofRun, 200, 0).Exceeded(ofRun);
        (exceeded.Error.Code, exceeded.Error.Message).Should().Be((AgentErrorCodes.FileLimitExceeded,
            "The file 'a.csv' passed 50 bytes, which Prism:Agents:Files:MaxRunBytes allows; the write was cut off and removed."));
        var refused = () => new FileLimits(new FilesOptions { AllowedMediaTypes = ["text/csv"] }).CheckMediaType(ofRun with { MediaType = "application/x-msdownload" });
        refused.Should().Throw<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.FileMediaTypeNotAllowed);
    }

    [Fact]
    public void A_file_that_fails_its_integrity_names_the_file_and_not_its_content()
    {
        var file = new FileId("0190a5e4-7c1d-7b3e-8f00-1a2b3c4d5e6f");
        var exception = new FileIntegrityException(file, "failed its checksum");
        (exception.File, exception.Error.Code, exception.Message).Should().Be((file, AgentErrorCodes.FileCorrupt, "The file '0190a5e4-7c1d-7b3e-8f00-1a2b3c4d5e6f' failed its checksum."));
    }

    // A key provider with one current key, k1, and keys that can be forgotten.
    private sealed class Keys : IKeyProvider
    {
        private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal) { ["k1"] = RandomNumberGenerator.GetBytes(32) };

        public bool Fail { get; set; }

        public int Reads { get; private set; }

        public void Forget(string id) => _keys.Remove(id);

        public ValueTask<DataKey> GetCurrentKeyAsync(TenantId tenant, string purpose, CancellationToken ct) =>
            Fail ? throw new InvalidOperationException("down") : ValueTask.FromResult(new DataKey("k1", _keys["k1"]));

        public ValueTask<DataKey?> GetKeyAsync(TenantId tenant, string purpose, string keyId, CancellationToken ct)
        {
            Reads++;
            return Fail ? throw new InvalidOperationException("down") : ValueTask.FromResult(_keys.TryGetValue(keyId, out var material) ? new DataKey(keyId, material) : null);
        }
    }

    private sealed class Masking : IRedactor
    {
        public int Calls { get; private set; }

        public List<RedactionContext> Contexts { get; } = [];

        public string Redact(string text, RedactionContext context)
        {
            Calls++;
            Contexts.Add(context);
            return text.Replace("SECRET", "[secret]", StringComparison.Ordinal).Replace("4111 1111 1111 1111", "[card]", StringComparison.Ordinal);
        }
    }

    private sealed class Throwing : IRedactor
    {
        public string Redact(string text, RedactionContext context) => throw new InvalidOperationException($"cannot redact {text}");
    }

    private sealed class Nothing : IRedactor
    {
        public string Redact(string text, RedactionContext context) => null!;
    }
}
