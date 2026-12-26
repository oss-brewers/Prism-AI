using PrismRag.Abstractions.Access;
using System.Text;
using Microsoft.Extensions.Options;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.AI.Agents;
using PrismRag.Infrastructure.Http;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>
/// The skills an agent reads (FR-AGT-060): how a skill scores for the words of a query, and which file of a space's
/// folder is read: none that is not there, too large, or in a folder that is gone; and a sub-agent named by no agent id.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SkillReadingTests
{
    private static readonly DateTimeOffset _at = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static IndexedSkill Skill(string name, string description, string folder = "skills") =>
        new(Guid.CreateVersion7(), WorkspaceId.New(), Guid.CreateVersion7(), name, description, folder);

    [Theory]
    [InlineData("invoice", 3 + 0.5)]
    [InlineData("inv", 2)]
    [InlineData("totals", 1)]
    [InlineData("tot", 0.5)]
    [InlineData("finance", 0.5)]
    [InlineData("payroll", 0)]
    public void A_word__scores_most_in_the_name__less_in_the_description__and_least_in_the_folder(string word, double score) =>
        SkillSearch.Score(Skill("invoice-check", "Checks totals.", "finance/invoice"), [word], word).Should().Be(score);

    [Fact]
    public void A_query_that_is_the_skills_whole_name__scores_five_more()
    {
        var skill = Skill("invoice-check", "Checks totals.");

        var whole = SkillSearch.Score(skill, ["invoice", "check"], "invoice check");
        var part = SkillSearch.Score(skill, ["invoice", "check"], "check invoice");

        whole.Should().Be(part + 5);
        SkillSearch.Words("Invoice-Check, v2!").Should().Equal("invoice", "check", "v2");
    }

    [Fact]
    public async Task A_file_of_a_space__is_read_only_when_its_folder_has_it_within_the_size_limit()
    {
        var folder = Guid.CreateVersion7();
        var small = new FileTreeEntry(Guid.CreateVersion7(), "skills/check/notes.md", 5, "text/markdown", _at);
        var large = new FileTreeEntry(Guid.CreateVersion7(), "skills/check/big.bin", SkillIndexer.MaximumFileBytes + 1, "application/octet-stream", _at);
        var unopened = new FileTreeEntry(Guid.CreateVersion7(), "skills/check/gone.md", 5, "text/markdown", _at);
        var files = new Files(folder, [small, large, unopened], new Dictionary<Guid, string> { [small.FileId] = "Notes" });
        var indexer = new SkillIndexer(null!, files, TimeProvider.System);

        (await indexer.ReadAsync(folder, small.Path, Cancellation)).Should().Be("Notes");
        (await indexer.ReadAsync(folder, large.Path, Cancellation)).Should().BeNull("a file over the limit is not read");
        (await indexer.ReadAsync(folder, "skills/check/missing.md", Cancellation)).Should().BeNull();
        (await indexer.ReadAsync(Guid.CreateVersion7(), small.Path, Cancellation)).Should().BeNull("a folder that is gone has no files");
        (await indexer.ReadAsync(folder, unopened.Path, Cancellation)).Should().BeEmpty("a file that cannot be opened reads as nothing");
    }

    [Theory]
    [InlineData("not-an-agent")]
    [InlineData("")]
    public async Task A_sub_agent_named_by_no_agent_id__is_not_found(string agentId) =>
        (await new SubAgentDirectory(null!).FindAsync(agentId, Cancellation)).Should().BeNull();

    [Fact]
    public async Task An_MCP_server__is_registered_only_by_a_user__and_settings_stored_as_null_read_as_none()
    {
        var servers = new McpServers(null!, new NoUser(), null!, Options.Create(new McpOptions()), Options.Create(new OutboundHttpOptions()), TimeProvider.System);
        var stored = new McpServer(Guid.CreateVersion7(), WorkspaceId.New(), "local", McpTransports.Stdio, UserId.New(), _at) { Command = "tool", Arguments = "null", Headers = "null", Tools = "null" };

        var refused = await servers.CreateAsync(WorkspaceId.New(), new CreateMcpServerRequest("local", McpTransports.Stdio) { Command = "tool" }, Cancellation);
        var settings = await servers.SettingsAsync(stored, Cancellation);

        refused.IsFailure.Should().BeTrue();
        refused.Error.Kind.Should().Be(ErrorKind.Forbidden);
        settings.Url.Should().BeNull();
        settings.Command.Should().Be("tool");
        settings.Arguments.Should().BeEmpty();
        settings.Headers.Should().BeEmpty();
        settings.Tools.Should().BeEmpty();
    }

    [Fact]
    public async Task A_skill_space__is_made_by_a_user_in_a_workspace__with_a_name_a_description_and_a_folder_that_are_valid()
    {
        var files = new Files(Guid.CreateVersion7(), [], new Dictionary<Guid, string>());
        var system = new SkillSpaces(null!, new NoUser(), files, null!, TimeProvider.System);
        var member = new SkillSpaces(null!, new Member(), files, null!, TimeProvider.System);

        var refused = await system.CreateAsync(new CreateSkillSpaceRequest("Finance", Guid.CreateVersion7()), Cancellation);
        var invalid = await member.CreateAsync(new CreateSkillSpaceRequest("  ", Guid.CreateVersion7()) { Description = new string('d', 1001) }, Cancellation);
        var noFolder = await member.CreateAsync(new CreateSkillSpaceRequest("Finance", Guid.CreateVersion7()) { Description = "Skills of the finance team." }, Cancellation);

        refused.Error.Kind.Should().Be(ErrorKind.Forbidden);
        ((ValidationError)invalid.Error).Errors.Keys.Should().BeEquivalentTo(["name", "description"]);
        ((ValidationError)noFolder.Error).Errors.Keys.Should().Equal("folderId");
        noFolder.Error.Code.Should().Be(AgentsErrors.SkillSpaceInvalid);
    }

    // A member of a workspace.
    private sealed class Member : IWorkspaceContext
    {
        public WorkspaceId? Current { get; } = WorkspaceId.New();

        public UserId? User { get; } = UserId.New();

        public WorkspaceRole? Role => WorkspaceRole.Editor;

        public bool IsSystem => false;
    }

    // A caller of a workspace who is no user, such as the system.
    private sealed class NoUser : IWorkspaceContext
    {
        public WorkspaceId? Current => null;

        public UserId? User => null;

        public WorkspaceRole? Role => null;

        public bool IsSystem => true;
    }

    // The file manager: one folder, its files, and the texts of those that open.
    private sealed class Files(Guid folder, IReadOnlyList<FileTreeEntry> entries, IReadOnlyDictionary<Guid, string> texts) : IFileTree
    {
        public Task<Result<FolderDto>> FolderAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Result<FolderDto>>(Error.NotFound("knowledge.folder_not_found", "No such folder."));

        public Task<Result<IReadOnlyList<FileTreeEntry>>> FilesAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(id == folder ? Result.Success(entries) : Error.NotFound("knowledge.folder_not_found", "No such folder."));

        public Task<Result<Stream>> OpenAsync(Guid file, CancellationToken cancellationToken) =>
            Task.FromResult(texts.TryGetValue(file, out var text) ? Result.Success<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(text))) : Error.NotFound("knowledge.file_not_found", "No such file."));
    }
}
