namespace PrismRag.Migrator.Tests;

[Trait("Category", "Unit")]
public sealed class MigratorArgumentsTests
{
    [Fact]
    public void Parse__nothing__applies_everything()
    {
        var parsed = MigratorArguments.Parse([]);

        parsed.Error.Should().BeNull();
        parsed.Options.Should().Be(new MigrationRunOptions());
        parsed.HostArguments.Should().BeEmpty();
    }

    [Fact]
    public void Parse__dry_run__is_a_dry_run_and_the_rest_goes_to_the_host()
    {
        var parsed = MigratorArguments.Parse(["--dry-run", "--ConnectionStrings:prismrag", "Host=db"]);

        parsed.Error.Should().BeNull();
        parsed.Options.DryRun.Should().BeTrue();
        parsed.HostArguments.Should().Equal("--ConnectionStrings:prismrag", "Host=db");
    }

    [Fact]
    public void Parse__target__names_the_module_and_the_migration()
    {
        var parsed = MigratorArguments.Parse(["--target", "infrastructure:0"]);

        parsed.Error.Should().BeNull();
        parsed.Options.TargetModule.Should().Be("infrastructure");
        parsed.Options.TargetMigration.Should().Be("0");
    }

    [Fact]
    public void Parse__wait__changes_nothing_and_waits_for_the_given_seconds()
    {
        var parsed = MigratorArguments.Parse(["--wait", "90", "--ConnectionStrings:prismrag", "Host=db"]);

        parsed.Error.Should().BeNull();
        parsed.Wait.Should().Be(TimeSpan.FromSeconds(90));
        parsed.HostArguments.Should().Equal("--ConnectionStrings:prismrag", "Host=db");
        MigratorArguments.Parse([]).Wait.Should().BeNull();
    }

    [Theory]
    [InlineData("--target")]
    [InlineData("--target", "infrastructure")]
    [InlineData("--target", ":0")]
    [InlineData("--target", "infrastructure:")]
    [InlineData("--dry-run", "--target", "infrastructure:0")]
    [InlineData("--wait")]
    [InlineData("--wait", "soon")]
    [InlineData("--wait", "0")]
    [InlineData("--wait", "60", "--dry-run")]
    [InlineData("--target", "infrastructure:0", "--wait", "60")]
    public void Parse__wrong_command_line__is_an_error_with_the_usage(params string[] args)
    {
        var parsed = MigratorArguments.Parse(args);

        parsed.Error.Should().NotBeNull().And.Contain("Usage: PrismRag.Migrator");
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("-?")]
    public void Parse__help__prints_the_usage_only(string flag) =>
        MigratorArguments.Parse([flag]).Error.Should().Be(MigratorArguments.Usage);
}
