using System.Text.Json;
using Prism.Studio.Extensions;
using Prism.Studio.Extensions.Testing;
using Prism.Studio.Plugins.Tools.Email;
using Prism.Studio.Plugins.Tools.Scholar;
using Prism.Studio.Plugins.Tools.Sql;
using Prism.Studio.Plugins.Tools.Web;

namespace Prism.Studio.Plugins.Tools.Tests;

// TCK-TOOLSOURCE (T12.2) over the moved plugins' sources: a search, a page, a reference search, an email and a query, each with settings its
// schema accepts. The kit's tests call no service: a test of a source that calls out meets an address that answers nothing.

public sealed class WebSearchSource : ToolSourceFixture
{
    public override IToolSource Source { get; } = new WebSearchToolSource(Tools.Clients);

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"endpoint":"http://127.0.0.1:9/search","maxResults":3}""");
}

public sealed class WebPageSource : ToolSourceFixture
{
    public override IToolSource Source { get; } = new WebPageToolSource(Tools.Clients);

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("{}");
}

public sealed class ScholarSource : ToolSourceFixture
{
    public override IToolSource Source { get; } = new ScholarSearchToolSource(Tools.Clients);

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"service":"wikipedia","baseUrl":"http://127.0.0.1:9"}""");
}

public sealed class EmailSource : ToolSourceFixture
{
    public override IToolSource Source { get; } = new SendEmailToolSource(Substitute.For<ISmtpSender>());

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("{}");
}

public sealed class SqlSource : ToolSourceFixture
{
    public override IToolSource Source { get; } = new ExecuteSqlToolSource();

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"maxRows":10,"timeoutSeconds":5}""");
}

public sealed class WebSearchSourceConformance(WebSearchSource fixture) : ToolSourceConformanceTests<WebSearchSource>(fixture), IClassFixture<WebSearchSource>;

public sealed class WebPageSourceConformance(WebPageSource fixture) : ToolSourceConformanceTests<WebPageSource>(fixture), IClassFixture<WebPageSource>;

public sealed class ScholarSourceConformance(ScholarSource fixture) : ToolSourceConformanceTests<ScholarSource>(fixture), IClassFixture<ScholarSource>;

public sealed class EmailSourceConformance(EmailSource fixture) : ToolSourceConformanceTests<EmailSource>(fixture), IClassFixture<EmailSource>;

public sealed class SqlSourceConformance(SqlSource fixture) : ToolSourceConformanceTests<SqlSource>(fixture), IClassFixture<SqlSource>;
