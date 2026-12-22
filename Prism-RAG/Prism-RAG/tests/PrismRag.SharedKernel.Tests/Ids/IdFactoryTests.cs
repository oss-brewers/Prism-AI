using Microsoft.Extensions.Time.Testing;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.SharedKernel.Tests.Ids;

public class IdFactoryTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 24, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void NewGuid__at_increasing_times__sorts_ascending()
    {
        var time = new FakeTimeProvider(_start);
        var factory = new IdFactory(time);

        var ids = new List<Guid>();
        for (var i = 0; i < 50; i++)
        {
            ids.Add(factory.NewGuid());
            time.Advance(TimeSpan.FromMilliseconds(1));
        }

        ids.Should().BeInAscendingOrder();
        ids.Select(id => id.ToString("N")).Should().BeInAscendingOrder(StringComparer.Ordinal);
    }

    [Fact]
    public void NewGuid__has_version_7()
    {
        var id = new IdFactory(new FakeTimeProvider(_start)).NewGuid();

        id.Version.Should().Be(7);
        id.ToString("D")[14].Should().Be('7');
    }

    [Fact]
    public void NewGuid__carries_the_time_of_the_supplied_provider()
    {
        var id = new IdFactory(new FakeTimeProvider(_start)).NewGuid();

        var milliseconds = Convert.ToInt64(id.ToString("N")[..12], 16);

        DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).Should().Be(_start);
    }

    [Fact]
    public void System__creates_distinct_ids()
    {
        IdFactory.System.NewGuid().Should().NotBe(IdFactory.System.NewGuid());
    }
}
