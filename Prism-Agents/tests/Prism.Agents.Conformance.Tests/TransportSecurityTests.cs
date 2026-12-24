using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Security;

namespace Prism.Agents.Conformance.Tests;

/// <summary>WP-2.6: transport security of the guarded clients (design 06, section 8; NFR-SEC-1), through the public surface a host has: the
/// client offers TLS 1.2 or later and nothing older; a certificate that does not validate is refused; and no setting of the outbound guard turns
/// validation off, so it holds in every environment.</summary>
[Trait("Category", "Security")]
public sealed class TransportSecurityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_client_offers_TLS_12_or_later_and_nothing_older()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var hello = Task.Run(async () =>
        {
            using var socket = await listener.AcceptSocketAsync(Ct);
            var buffer = new byte[16384];
            var read = 0;
            while (read < 5 || read < 5 + ((buffer[3] << 8) | buffer[4]))
            {
                var count = await socket.ReceiveAsync(buffer.AsMemory(read), Ct);
                if (count == 0)
                {
                    break;
                }

                read += count;
            }

            return buffer[..read];
        }, Ct);

        using var client = Client();
        var call = client.GetAsync(new Uri($"https://127.0.0.1:{port}/"), Ct);
        var versions = OfferedVersions(await hello);
        var failing = async () => await call;
        await failing.Should().ThrowAsync<HttpRequestException>("the server closed the connection after the ClientHello");
        versions.Should().NotBeEmpty();
        versions.Should().OnlyContain(v => v >= 0x0303, "TLS 1.2 is 0x0303 and TLS 1.3 0x0304; SSL 3, TLS 1.0 and 1.1 are not offered");
    }

    [Fact]
    public async Task A_certificate_that_does_not_validate_is_refused_with_every_setting_relaxed()
    {
        using var certificate = SelfSigned();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serving = Task.Run(async () =>
        {
            using var socket = await listener.AcceptSocketAsync(Ct);
            await using var tls = new SslStream(new NetworkStream(socket, ownsSocket: false));
            try
            {
                // With TLS 1.3 the server's side of the handshake may finish before the client refuses the certificate: what matters is that
                // no request follows.
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, Ct);
                return await tls.ReadAsync(new byte[1024], Ct);
            }
            catch (Exception exception) when (exception is AuthenticationException or IOException)
            {
                return 0;
            }
        }, Ct);

        using var client = Client(o => { o.RequireTls = false; o.AllowPrivateNetworks = true; o.MaxRedirects = 0; });
        var call = async () => await client.GetAsync(new Uri($"https://127.0.0.1:{port}/"), Ct);
        (await call.Should().ThrowAsync<HttpRequestException>()).Which.InnerException.Should().BeOfType<AuthenticationException>();
        (await serving).Should().Be(0, "no request was sent over a connection whose certificate did not validate");
        typeof(OutboundHttpOptions).GetProperties().Select(p => p.Name).Should().NotContain(n => n.Contains("Certificate", StringComparison.OrdinalIgnoreCase)
            || n.Contains("Validat", StringComparison.OrdinalIgnoreCase), "no setting turns validation off, in any environment");
    }

    private static HttpClient Client(Action<OutboundHttpOptions>? change = null)
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o =>
        {
            o.Http.Outbound.AllowedHosts.Add("127.0.0.1");
            o.Http.Outbound.ConnectTimeout = TimeSpan.FromSeconds(5);
            change?.Invoke(o.Http.Outbound);
        });
        return services.BuildServiceProvider().GetRequiredService<IGuardedHttpClientFactory>().CreateClient("transport");
    }

    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    // The protocol versions a TLS ClientHello offers: its supported_versions extension when present (TLS 1.3), else its client_version.
    private static List<int> OfferedVersions(byte[] record)
    {
        record[0].Should().Be(0x16, "a handshake record");
        var hello = record.AsSpan(5);
        hello[0].Should().Be(0x01, "a ClientHello");
        var at = 4;
        var clientVersion = (hello[at] << 8) | hello[at + 1];
        at += 2 + 32;
        at += 1 + hello[at];
        at += 2 + ((hello[at] << 8) | hello[at + 1]);
        at += 1 + hello[at];
        var end = at + 2 + ((hello[at] << 8) | hello[at + 1]);
        at += 2;
        while (at + 4 <= end && at + 4 <= hello.Length)
        {
            var type = (hello[at] << 8) | hello[at + 1];
            var length = (hello[at + 2] << 8) | hello[at + 3];
            if (type == 0x002b)
            {
                var list = hello.Slice(at + 5, hello[at + 4]);
                var offered = new List<int>();
                for (var i = 0; i + 1 < list.Length; i += 2)
                {
                    var version = (list[i] << 8) | list[i + 1];
                    if ((version & 0x0f0f) != 0x0a0a)
                    {
                        offered.Add(version);
                    }
                }

                return offered;
            }

            at += 4 + length;
        }

        return [clientVersion];
    }
}
