using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PrismRag.Infrastructure.Persistence;

#nullable disable

namespace PrismRag.Infrastructure.Migrations.Postgres.Migrations.Infrastructure
{
    /// <summary>
    /// C3.3 and C3.6: the Agents, Conversations and Channels modules moved to Prism AI Studio, and the run host was deleted.
    /// Their tables and the history of their migrations are dropped: the 12 of Agents (agents, versions, templates,
    /// sessions and their messages, schedules, webhooks and their calls, tool credentials, MCP servers, skill spaces and
    /// skills), the 6 of Conversations (assistants, conversations, messages, attachments, chat attachments, search apps),
    /// the 2 of Channels, and the 5 run tables. Nothing was released, so nothing is carried over. The schema
    /// <c>prism_workflow</c> that the Prism AI Workflow host plugin created is left alone: a database shared with Prism AI
    /// Workflow keeps its own tables there, and an operator drops it where it was Prism-RAG's alone.
    /// </summary>
    [DbContext(typeof(InfrastructureDbContext))]
    [Migration("20261227100000_DropExperienceTables")]
    public partial class DropExperienceTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TABLE IF EXISTS webhook_calls CASCADE;
                DROP TABLE IF EXISTS agent_webhooks CASCADE;
                DROP TABLE IF EXISTS agent_schedules CASCADE;
                DROP TABLE IF EXISTS session_messages CASCADE;
                DROP TABLE IF EXISTS agent_sessions CASCADE;
                DROP TABLE IF EXISTS agent_versions CASCADE;
                DROP TABLE IF EXISTS agent_templates CASCADE;
                DROP TABLE IF EXISTS agents CASCADE;
                DROP TABLE IF EXISTS tool_credentials CASCADE;
                DROP TABLE IF EXISTS mcp_servers CASCADE;
                DROP TABLE IF EXISTS skills CASCADE;
                DROP TABLE IF EXISTS skill_spaces CASCADE;
                DROP TABLE IF EXISTS chat_attachments CASCADE;
                DROP TABLE IF EXISTS attachments CASCADE;
                DROP TABLE IF EXISTS messages CASCADE;
                DROP TABLE IF EXISTS conversations CASCADE;
                DROP TABLE IF EXISTS search_apps CASCADE;
                DROP TABLE IF EXISTS assistants CASCADE;
                DROP TABLE IF EXISTS channel_conversations CASCADE;
                DROP TABLE IF EXISTS channels CASCADE;
                DROP TABLE IF EXISTS run_effects CASCADE;
                DROP TABLE IF EXISTS pending_requests CASCADE;
                DROP TABLE IF EXISTS run_events CASCADE;
                DROP TABLE IF EXISTS workflow_checkpoints CASCADE;
                DROP TABLE IF EXISTS runs CASCADE;
                """);
            foreach (var module in new[] { ModuleContexts.AgentsModule, ModuleContexts.ConversationsModule, ModuleContexts.ChannelsModule, ModuleContexts.AiRuntimeModule })
            {
                migrationBuilder.Sql($"DROP TABLE IF EXISTS \"{MigrationsHistory.TableFor(module)}\";");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The tables' data cannot be restored; going down leaves them absent.
        }
    }
}
