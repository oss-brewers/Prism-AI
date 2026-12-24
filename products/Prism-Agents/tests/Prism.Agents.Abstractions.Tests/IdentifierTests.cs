using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-0.3: the identifiers of design 01, section 9 and design 02, section 2.</summary>
[Trait("Category", "Unit")]
public sealed class IdentifierTests
{
    private static readonly FakeTimeProvider Clock = new(new DateTimeOffset(2027, 1, 15, 10, 0, 0, TimeSpan.Zero));

    public sealed record Holder(TenantId Tenant, RunId Run, SessionId Session, UserId User, FileId File);

    [Fact]
    public void Every_identifier_round_trips_through_its_text()
    {
        var run = RunId.New(Clock);
        RunId.Parse(run.ToString()).Should().Be(run);
        new SessionId("host-session_1").Value.Should().Be("host-session_1");
        FileId.Parse(FileId.New(Clock).Value).Value.Should().HaveLength(36);
        UserId.Parse("alice@example.com").ToString().Should().Be("alice@example.com");
        TenantId.Parse("tenant.a-1_b").Should().Be(new TenantId("tenant.a-1_b"));
    }

    [Fact]
    public void Every_identifier_round_trips_through_json_as_a_string_and_as_a_property_name()
    {
        var holder = new Holder(new TenantId("acme"), RunId.New(Clock), SessionId.New(Clock), new UserId("u-1"), FileId.New(Clock));
        var json = JsonSerializer.Serialize(holder);
        json.Should().Contain("\"Tenant\":\"acme\"").And.Contain($"\"Run\":\"{holder.Run}\"");
        JsonSerializer.Deserialize<Holder>(json).Should().Be(holder);

        var byTenant = new Dictionary<TenantId, int> { [new TenantId("a")] = 1, [new TenantId("b")] = 2 };
        var keyed = JsonSerializer.Serialize(byTenant);
        keyed.Should().Be("{\"a\":1,\"b\":2}");
        JsonSerializer.Deserialize<Dictionary<TenantId, int>>(keyed).Should().BeEquivalentTo(byTenant);
    }

    [Theory]
    [InlineData("{\"Tenant\":\"a b\",\"Run\":\"r\",\"Session\":\"s\",\"User\":\"u\",\"File\":\"0190a5e4-7c1d-7b3e-8f00-1a2b3c4d5e6f\"}", "'U+0020' is not allowed")]
    [InlineData("{\"Tenant\":\"a\",\"Run\":7,\"Session\":\"s\",\"User\":\"u\",\"File\":\"0190a5e4-7c1d-7b3e-8f00-1a2b3c4d5e6f\"}", "written as a JSON string")]
    [InlineData("{\"Tenant\":\"a\",\"Run\":\"r\",\"Session\":\"s\",\"User\":\"u\",\"File\":\"not-a-uuid\"}", "file id is a UUID")]
    public void An_invalid_identifier_in_json_is_rejected_with_the_reason(string json, string reason)
    {
        var act = () => JsonSerializer.Deserialize<Holder>(json);
        act.Should().Throw<JsonException>().Where(e => e.Message.Contains(reason, StringComparison.Ordinal) || (e.InnerException != null && e.InnerException.Message.Contains(reason, StringComparison.Ordinal)));
    }

    [Fact]
    public void An_invalid_key_of_a_dictionary_is_rejected()
    {
        var act = () => JsonSerializer.Deserialize<Dictionary<TenantId, int>>("{\"a/b\":1}");
        act.Should().Throw<JsonException>().WithMessage("*'/' is not allowed*");
    }

    [Theory]
    [InlineData("", "A run id is not empty.")]
    [InlineData("has space", "'U+0020' is not allowed")]
    [InlineData("slash/", "'/' is not allowed")]
    [InlineData("dot.", "'.' is not allowed")]
    public void An_invalid_run_id_is_rejected_with_the_reason(string value, string reason)
    {
        var act = () => RunId.Parse(value);
        act.Should().Throw<FormatException>().WithMessage($"*{reason}*");
        RunId.TryParse(value, out var id).Should().BeFalse();
        id.Should().Be(default(RunId));
    }

    [Fact]
    public void A_host_supplied_run_or_session_id_has_at_most_64_characters()
    {
        RunId.TryParse(new string('r', 64), out _).Should().BeTrue();
        var act = () => new SessionId(new string('s', 65));
        act.Should().Throw<FormatException>().WithMessage("A session id has at most 64 characters; this one has 65.");
        RunId.TryParse(null, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("", "A tenant id is not empty.")]
    [InlineData("a b", "'U+0020' is not allowed")]
    [InlineData("tenant:x", "':' is not allowed")]
    public void An_invalid_tenant_id_is_rejected_with_the_reason(string value, string reason)
    {
        var act = () => new TenantId(value);
        act.Should().Throw<FormatException>().WithMessage($"*{reason}*");
        TenantId.TryParse(value, out _).Should().BeFalse();
    }

    [Fact]
    public void A_tenant_id_has_at_most_128_characters_and_the_single_tenant_is_default()
    {
        TenantId.TryParse(new string('t', 128), out _).Should().BeTrue();
        var act = () => TenantId.Parse(new string('t', 129));
        act.Should().Throw<FormatException>().WithMessage("A tenant id has at most 128 characters; this one has 129.");
        TenantId.Default.Value.Should().Be("default");
        default(TenantId).Value.Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "not empty or blank")]
    [InlineData("   ", "not empty or blank")]
    [InlineData("a\u0001b", "no control characters")]
    public void An_invalid_user_id_is_rejected_with_the_reason(string value, string reason)
    {
        var act = () => UserId.Parse(value);
        act.Should().Throw<FormatException>().WithMessage($"*{reason}*");
        UserId.TryParse(value, out _).Should().BeFalse();
        UserId.TryParse(new string('u', 257), out _).Should().BeFalse();
        UserId.TryParse("CN=Some Service, O=Acme", out var service).Should().BeTrue();
        service.Value.Should().Be("CN=Some Service, O=Acme");
    }

    [Theory]
    [InlineData("0190A5E4-7C1D-7B3E-8F00-1A2B3C4D5E6F")]
    [InlineData("{0190a5e4-7c1d-7b3e-8f00-1a2b3c4d5e6f}")]
    [InlineData("0190a5e47c1d7b3e8f001a2b3c4d5e6f")]
    [InlineData("")]
    public void A_file_id_is_a_lower_case_uuid(string value)
    {
        FileId.TryParse(value, out _).Should().BeFalse();
        var act = () => FileId.Parse(value);
        act.Should().Throw<FormatException>().WithMessage("A file id *");
    }

    [Fact]
    public void Generated_identifiers_are_version_7_uuids_with_the_clock_s_time()
    {
        var id = RunId.New(Clock).Value;
        var guid = Guid.ParseExact(id, "D");
        guid.Version.Should().Be(7);
        guid.Variant.Should().BeInRange(8, 11);
        var milliseconds = Convert.ToInt64(id.Replace("-", "", StringComparison.Ordinal)[..12], 16);
        milliseconds.Should().Be(Clock.GetUtcNow().ToUnixTimeMilliseconds());
    }

    [Fact]
    public void Two_run_identifiers_created_in_order_sort_in_order()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero));
        var ids = new List<RunId>();
        // More than one millisecond's counter can hold on one tick of the clock, then the clock moves on.
        for (var i = 0; i < 6000; i++)
        {
            ids.Add(RunId.New(clock));
            if (i >= 5000)
            {
                clock.Advance(TimeSpan.FromMilliseconds(1));
            }
        }

        ids.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        ids.Select(r => r.Value).Should().BeInAscendingOrder(StringComparer.Ordinal);
        (ids[0] < ids[1]).Should().BeTrue();
        (ids[1] > ids[0]).Should().BeTrue();
        (ids[0] <= ids[1]).Should().BeTrue();
        (ids[0] >= ids[1]).Should().BeFalse();
    }

    [Fact]
    public void Identifiers_stay_in_order_when_the_clock_goes_back()
    {
        var clock = new SettableClock { Now = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero) };
        var first = FileId.New(clock);
        clock.Now = clock.Now.AddSeconds(-30);
        var second = FileId.New(clock);
        var third = SessionId.New(clock);
        (second > first).Should().BeTrue();
        third.Value.Should().HaveLength(36);
        (first <= second && second >= first).Should().BeTrue();
        (first < second).Should().BeTrue();
        third.CompareTo(new SessionId(third.Value)).Should().Be(0);
        (third < new SessionId("zzz")).Should().BeTrue();
        (third > new SessionId("000")).Should().BeTrue();
        var same = new SessionId(third.Value);
        (third <= same && third >= same).Should().BeTrue();
    }

    [Fact]
    public void Each_clock_has_its_own_sequence()
    {
        var future = new FakeTimeProvider(new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var present = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var late = RunId.New(future);
        var early = RunId.New(present);
        (early < late).Should().BeTrue("the identifiers of one clock do not borrow the time of another");
    }

    [Fact]
    public void Generating_on_no_clock_is_refused()
    {
        var act = () => RunId.New(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    private sealed class SettableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
