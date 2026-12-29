using Prism.Studio.Planes;

namespace Prism.Studio.Abstractions.Tests;

/// <summary>A settings edit reads, applies and writes with the version read, and on a conflict reads again, three times at most (L06, section 4.1).</summary>
public sealed class SettingsEditTests
{
    private sealed class Document(int version, string value)
    {
        public int Version { get; private set; } = version;

        public string Value { get; private set; } = value;

        public int Writes { get; private set; }

        public int Concurrent { get; set; }

        public ValueTask<Versioned<string>?> ReadAsync(CancellationToken ct) =>
            ValueTask.FromResult(Version == 0 ? null : new Versioned<string>(Value, Version));

        public ValueTask<Versioned<string>> WriteAsync(string value, int expected, CancellationToken ct)
        {
            Writes++;
            if (Concurrent > 0)
            {
                // Someone else writes between our read and our write.
                Concurrent--;
                Version++;
                Value += "+other";
            }

            if (expected != Version)
            {
                throw new PlaneConflictException(StudioErrors.Create(StudioErrors.PlaneVersionConflict, "stale"));
            }

            Version++;
            Value = value;
            return ValueTask.FromResult(new Versioned<string>(Value, Version));
        }
    }

    private static Task<Result<Versioned<string>>> Edit(Document document, Func<string, Result<string>> edit) =>
        SettingsEdit.EditAsync(document.ReadAsync, document.WriteAsync, edit, "initial", TestContext.Current.CancellationToken);

    [Fact]
    public async Task An_edit_is_written_with_the_version_it_read()
    {
        var document = new Document(3, "a");
        var result = await Edit(document, v => Result.Success(v + "b"));
        result.Value.Should().Be(new Versioned<string>("ab", 4));
    }

    [Fact]
    public async Task A_document_that_does_not_exist_starts_from_the_initial_value_at_version_zero()
    {
        var document = new Document(0, string.Empty);
        (await Edit(document, v => Result.Success(v + "!"))).Value.Should().Be(new Versioned<string>("initial!", 1));
    }

    [Fact]
    public async Task A_conflict_reads_again_and_reapplies_the_edit_to_the_newer_document()
    {
        var document = new Document(1, "a") { Concurrent = 2 };
        var result = await Edit(document, v => Result.Success(v + "|mine"));
        result.Value.Value.Should().Be("a+other+other|mine");
        document.Writes.Should().Be(3);
    }

    [Fact]
    public async Task Three_conflicts_are_the_callers()
    {
        var document = new Document(1, "a") { Concurrent = 3 };
        var result = await Edit(document, v => Result.Success(v + "|mine"));
        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(StudioErrors.PlaneVersionConflict);
        document.Writes.Should().Be(SettingsEdit.Attempts);
    }

    [Fact]
    public async Task An_edit_that_fails_writes_nothing()
    {
        var document = new Document(1, "a");
        var result = await Edit(document, _ => StudioErrors.Create(StudioErrors.PolicyExceedsDeployment, "too wide"));
        result.Error!.Code.Should().Be(StudioErrors.PolicyExceedsDeployment);
        document.Writes.Should().Be(0);
    }
}
