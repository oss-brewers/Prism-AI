using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.SharedKernel.Tests.Domain;

public class DomainTests
{
    private static readonly DatasetId _id = DatasetId.New();

    [Fact]
    public void Entities__with_the_same_type_and_id__are_equal_whatever_their_other_values()
    {
        var left = new Dataset(_id, "first");
        var right = new Dataset(_id, "second");

        left.Should().Be(right);
        (left == right).Should().BeTrue();
        (left != right).Should().BeFalse();
        left.GetHashCode().Should().Be(right.GetHashCode());
        left.Equals((object)right).Should().BeTrue();
        left.Equals(left).Should().BeTrue();
    }

    [Fact]
    public void Entities__with_another_id_or_another_type__are_not_equal()
    {
        var dataset = new Dataset(_id, "name");

        dataset.Should().NotBe(new Dataset(DatasetId.New(), "name"));
        dataset.Equals(new OtherDataset(_id)).Should().BeFalse();
        (dataset == new Dataset(DatasetId.New(), "name")).Should().BeFalse();
        dataset.Equals("text").Should().BeFalse();
        dataset.Equals((object?)null).Should().BeFalse();
    }

    [Fact]
    public void Entity_operators__handle_null_on_either_side()
    {
        Dataset? none = null;
        var dataset = new Dataset(_id, "name");

        (none == null).Should().BeTrue();
        (none == dataset).Should().BeFalse();
        (dataset == none).Should().BeFalse();
        (dataset != none).Should().BeTrue();
    }

    [Fact]
    public void Aggregate__records_events_in_order_and_hands_each_over_once()
    {
        var dataset = new Dataset(_id, "old");

        dataset.Rename("new");
        dataset.Rename("newer");

        dataset.DomainEvents.Should().HaveCount(2);
        var taken = dataset.TakeDomainEvents();
        taken.OfType<DatasetRenamed>().Select(renamed => renamed.Name).Should().Equal("new", "newer");
        dataset.DomainEvents.Should().BeEmpty();
        dataset.TakeDomainEvents().Should().BeEmpty();
    }

    [Fact]
    public void Aggregate__rejects_a_null_event()
    {
        FluentActions.Invoking(() => new Dataset(_id, "name").RecordNothing()).Should().Throw<ArgumentNullException>();
    }

    private sealed record DatasetRenamed(string Name, DateTimeOffset OccurredAt) : IDomainEvent;

    private sealed class Dataset(DatasetId id, string name) : AggregateRoot<DatasetId>(id)
    {
        public string Name { get; private set; } = name;

        public void Rename(string newName)
        {
            Name = newName;
            AddDomainEvent(new DatasetRenamed(newName, new DateTimeOffset(2026, 11, 24, 0, 0, 0, TimeSpan.Zero)));
        }

        public void RecordNothing() => AddDomainEvent(null!);
    }

    private sealed class OtherDataset(DatasetId id) : Entity<DatasetId>(id);
}
