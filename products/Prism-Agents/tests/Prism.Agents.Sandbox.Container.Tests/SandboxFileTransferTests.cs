namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-6.3: files in and out of a container sandbox (design 10, sections 4 and 6; SBX-7): a file copied in is readable by the program; a
/// path that leaves the work folder and a link are refused; the size of a file, the number of files and the bytes of the files of one execution
/// are limits on what is copied in before it and out after it, and each refusal names its limit. Storing the files in the file store is the
/// core's (<c>SandboxFileTransfer</c>, in the core's tests).</summary>
[Trait("Category", "Integration")]
public sealed class SandboxFileTransferTests(ContainerFixture fixture) : IClassFixture<ContainerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_file_copied_in_is_readable_and_a_file_written_is_copied_out()
    {
        var spec = ContainerFixture.Spec();
        try
        {
            await using var sandbox = await fixture.Provider.AcquireAsync(spec, Ct);
            var data = "a,b\n1,2\n"u8.ToArray();
            await sandbox.CopyInAsync("input/data.csv", new MemoryStream(data), data.Length, Ct);
            var execution = await sandbox.ExecuteAsync(new SandboxRequest("python", "import csv\nrows = list(csv.reader(open('input/data.csv')))\nopen('sum.txt', 'w').write(str(int(rows[1][0]) + int(rows[1][1])))"), Ct);
            execution.ExitCode.Should().Be(0, execution.StandardError);
            (await sandbox.ListOutputAsync(Ct)).Select(f => f.Name).Should().BeEquivalentTo("input/data.csv", "sum.txt");
            await using var sum = await sandbox.CopyOutAsync("sum.txt", Ct);
            (await new StreamReader(sum).ReadToEndAsync(Ct)).Should().Be("3");
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_path_that_leaves_the_work_folder_and_a_link_are_refused()
    {
        var spec = ContainerFixture.Spec();
        try
        {
            await using var sandbox = await fixture.Provider.AcquireAsync(spec, Ct);
            var content = "x"u8.ToArray();
            foreach (var name in new[] { "../run/main.py", "/etc/passwd", "a/../../b", "a\\b", "" })
            {
                var copy = async () => await sandbox.CopyInAsync(name, new MemoryStream(content), content.Length, Ct);
                await copy.Should().ThrowAsync<ArgumentException>(name);
            }

            await sandbox.ExecuteAsync(new SandboxRequest("python", "import os\nos.symlink('/etc/passwd', 'passwd')\nos.symlink('/sandbox/run', 'runner')"), Ct);
            (await sandbox.ListOutputAsync(Ct)).Should().BeEmpty("a link is never listed as a file");
            foreach (var link in new[] { "passwd", "runner/main.py" })
            {
                var copy = async () => await sandbox.CopyOutAsync(link, Ct);
                await copy.Should().ThrowAsync<PermanentPortException>(link);
            }
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task The_size_and_count_limits_apply_to_the_files_of_each_execution_and_name_themselves()
    {
        var limits = SandboxLimits.Default with { FileBytes = 64, ExecutionFiles = 2, ExecutionFileBytes = 100 };
        var spec = ContainerFixture.Spec(limits: limits);
        try
        {
            await using var sandbox = await fixture.Provider.AcquireAsync(spec, Ct);
            var big = new byte[65];
            var tooBig = async () => await sandbox.CopyInAsync("big.bin", new MemoryStream(big), big.Length, Ct);
            (await tooBig.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain(nameof(SandboxLimits.FileBytes));
            var sixty = new byte[60];
            await sandbox.CopyInAsync("one.bin", new MemoryStream(sixty), sixty.Length, Ct);
            var bytes = async () => await sandbox.CopyInAsync("two.bin", new MemoryStream(sixty), sixty.Length, Ct);
            (await bytes.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain(nameof(SandboxLimits.ExecutionFileBytes));
            await sandbox.CopyInAsync("two.bin", new MemoryStream(new byte[10]), 10, Ct);
            var count = async () => await sandbox.CopyInAsync("three.bin", new MemoryStream(new byte[1]), 1, Ct);
            (await count.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain(nameof(SandboxLimits.ExecutionFiles));

            (await sandbox.ExecuteAsync(new SandboxRequest("python", "for name in 'abc':\n    open(name + '.txt', 'w').write(name)"), Ct)).ExitCode.Should().Be(0);
            await sandbox.CopyInAsync("three.bin", new MemoryStream(new byte[1]), 1, Ct);
            (await sandbox.CopyOutAsync("a.txt", Ct)).Length.Should().Be(1, "an execution starts the count of the files copied in again");
            await sandbox.CopyOutAsync("b.txt", Ct);
            var third = async () => await sandbox.CopyOutAsync("c.txt", Ct);
            (await third.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain(nameof(SandboxLimits.ExecutionFiles), "the limit applies to what comes out too");
            await sandbox.ExecuteAsync(new SandboxRequest("python", "open('big.txt', 'w').write('x' * 100)"), Ct);
            var large = async () => await sandbox.CopyOutAsync("big.txt", Ct);
            (await large.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain(nameof(SandboxLimits.FileBytes));
            (await sandbox.CopyOutAsync("c.txt", Ct)).Length.Should().Be(1, "the next execution starts the count of the files copied out again");
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }
}
