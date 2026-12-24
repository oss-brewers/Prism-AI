using PrismRag.ServiceDefaults;

namespace PrismRag.Infrastructure.Tests.Http;

[Trait("Category", "Unit")]
public sealed class TelemetryRedactionTests
{
    [Fact]
    public void A_bot_token_in_the_path__and_the_query_values__are_left_out_of_a_traced_address()
    {
        TelemetryRedaction.Url(new Uri("https://api.telegram.org/bot4242:AAE-x_y/sendMessage")).Should().Be("https://api.telegram.org/bot{redacted}/sendMessage");
        TelemetryRedaction.Url(new Uri("https://api.example/v1/items?key=value&page=2")).Should().Be("https://api.example/v1/items?key=*&page=*");
        TelemetryRedaction.Url(new Uri("https://api.example/v1/items")).Should().Be("https://api.example/v1/items");
        TelemetryRedaction.Url(new Uri("relative/path", UriKind.Relative)).Should().Be("relative/path");
    }
}
