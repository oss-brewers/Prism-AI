using System.Text;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Testing.Sandbox;
using static Prism.Agents.Tests.Sandboxes.Sandboxes;

namespace Prism.Agents.Tests.Sandboxes;

/// <summary>WP-6.3: files between the file store and a sandbox (design 10, sections 6 and 15; SBX-7): a file of the store goes in under its label
/// with every separator removed; what a program left comes out as files of the run, from the sandbox, with a media type, once for each content;
/// a name that leaves the work folder is refused; the size of a file, the number of files and the bytes of one execution are limits, and a file
/// past one is named with it while the others are copied.</summary>
[Trait("Category", "Component")]
public sealed class SandboxFileTransferTests
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-24T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public async Task A_file_of_the_store_is_copied_in_under_its_label_with_every_separator_removed_and_is_readable()
    {
        var (stores, transfer) = Create();
        var stored = await WriteAsync(stores, "../../etc/passwd", "from the store");
        var twin = await WriteAsync(stores, "etcpasswd", "another");
        await using var sandbox = await AcquireAsync();
        var result = await transfer.CopyInAsync(Acme, sandbox, [stored.Id, twin.Id], SandboxLimits.Default, Ct);
        result.Names.Should().Equal("etcpasswd", "etcpasswd-2");
        result.Refused.Should().BeEmpty();
        (await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "read etcpasswd"), Ct)).StandardOutput.Should().Contain("from the store");
        SandboxFileTransfer.SafeName("..").Should().Be("file");
        SandboxFileTransfer.SafeName("a\\b:c\u0001.txt").Should().Be("abc.txt");
        SandboxFileTransfer.SafeName(new string('x', 300)).Should().HaveLength(255);
    }

    [Fact]
    public async Task Another_tenants_file_is_not_found_and_nothing_is_copied()
    {
        var (stores, transfer) = Create();
        var theirs = await stores.Files.WriteAsync(new Tenancy.TenantId("globex"), new NewFile { Name = "theirs.txt", MediaType = "text/plain", CreatedAt = _time.GetUtcNow() },
            new MemoryStream("secret"u8.ToArray()), Ct);
        await using var sandbox = await AcquireAsync();
        var result = await transfer.CopyInAsync(Acme, sandbox, [theirs.Id], SandboxLimits.Default, Ct);
        result.Files.Should().BeEmpty();
        result.Refused.Should().ContainSingle().Which.Reason.Should().Contain("no such file");
        (await sandbox.ListOutputAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task What_a_program_left_is_stored_as_files_of_the_run_and_an_unchanged_file_is_not_stored_again()
    {
        var (stores, transfer) = Create();
        await using var sandbox = await AcquireAsync();
        await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "write report.csv a,b\nwrite chart.png png"), Ct);
        var run = RunId.New(_time);
        var session = SessionId.New(_time);
        var first = await transfer.StoreOutputAsync(Acme, sandbox, run, session, SandboxLimits.Default, null, Ct);
        first.Names.Should().Equal("chart.png", "report.csv");
        first.Files.Select(f => (f.MediaType, f.Origin, f.Run, f.Session)).Should().Equal(
            ("image/png", FileOrigin.Sandbox, (RunId?)run, (SessionId?)session), ("text/csv", FileOrigin.Sandbox, run, session));
        var listed = await stores.Files.ListAsync(Acme, new FileQuery { Run = run }, Ct);
        listed.Items.Should().HaveCount(2, "results are in the file store, as files of the run");
        await using (var read = await stores.Files.OpenReadAsync(Acme, first.Files[1].Id, Ct))
        {
            (await new StreamReader(read).ReadToEndAsync(Ct)).Should().Be("a,b");
        }

        await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "write report.csv a,b,c"), Ct);
        var known = first.Files.Zip(first.Names).ToDictionary(p => p.Second, p => p.First.Sha256);
        var second = await transfer.StoreOutputAsync(Acme, sandbox, run, session, SandboxLimits.Default, known, Ct);
        second.Names.Should().Equal(["report.csv"], "the chart did not change, and the report did");
        SandboxFileTransfer.MediaTypeOf("notes.unknown").Should().Be("application/octet-stream");
    }

    [Fact]
    public async Task A_name_that_leaves_the_work_folder_is_refused_and_the_others_are_stored()
    {
        var (_, transfer) = Create();
        await using var sandbox = await AcquireAsync();
        await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "write ../escape.txt x\nwrite /etc/shadow x\nwrite ok.txt fine"), Ct);
        var result = await transfer.StoreOutputAsync(Acme, sandbox, RunId.New(_time), SessionId.New(_time), SandboxLimits.Default, null, Ct);
        result.Names.Should().Equal("ok.txt");
        result.Refused.Select(r => r.Name).Should().BeEquivalentTo("../escape.txt", "/etc/shadow");
        result.Refused.Should().OnlyContain(r => r.Limit == null && r.Reason.Contains("leaves the work folder"));
    }

    [Fact]
    public async Task The_size_of_a_file_the_number_of_files_and_the_bytes_of_an_execution_are_limits_on_both_sides()
    {
        var (stores, transfer) = Create();
        var limits = SandboxLimits.Default with { FileBytes = 10, ExecutionFiles = 2, ExecutionFileBytes = 12 };
        var big = await WriteAsync(stores, "big.txt", "more than ten bytes");
        var a = await WriteAsync(stores, "a.txt", "123456");
        var b = await WriteAsync(stores, "b.txt", "1234567");
        var c = await WriteAsync(stores, "c.txt", "1");
        var d = await WriteAsync(stores, "d.txt", "2");
        await using var sandbox = await AcquireAsync(limits);
        var copied = await transfer.CopyInAsync(Acme, sandbox, [big.Id, a.Id, b.Id, c.Id, d.Id], limits, Ct);
        copied.Names.Should().Equal("a.txt", "c.txt");
        copied.Refused.Select(r => (r.Name, r.Limit)).Should().Equal(
            ("big.txt", nameof(SandboxLimits.FileBytes)), ("b.txt", nameof(SandboxLimits.ExecutionFileBytes)), ("d.txt", nameof(SandboxLimits.ExecutionFiles)));

        await sandbox.ExecuteAsync(new SandboxRequest(FakeSandboxProvider.Language, "write e.txt 1"), Ct);
        var output = await transfer.StoreOutputAsync(Acme, sandbox, RunId.New(_time), SessionId.New(_time), limits, null, Ct);
        output.Names.Should().HaveCount(2, "the limit of files applies to what comes out too");
        output.Refused.Should().ContainSingle().Which.Limit.Should().Be(nameof(SandboxLimits.ExecutionFiles));
    }

    private (InMemoryStores Stores, SandboxFileTransfer Transfer) Create()
    {
        var stores = new InMemoryStores(_time);
        return (stores, new SandboxFileTransfer(stores.Files, _time));
    }

    private async Task<FileRecord> WriteAsync(InMemoryStores stores, string name, string text) =>
        await stores.Files.WriteAsync(Acme, new NewFile { Name = name, MediaType = "text/plain", CreatedAt = _time.GetUtcNow() }, new MemoryStream(Encoding.UTF8.GetBytes(text)), Ct);

    private static async Task<ISandbox> AcquireAsync(SandboxLimits? limits = null) =>
        await new FakeSandboxProvider().AcquireAsync(new SandboxSpec(Acme, SessionId.New(TimeProvider.System), FakeSandboxProvider.Language, SandboxIsolation.SharedKernel,
            limits ?? SandboxLimits.Default, SandboxNetwork.None, TimeSpan.FromMinutes(1)), Ct);
}
