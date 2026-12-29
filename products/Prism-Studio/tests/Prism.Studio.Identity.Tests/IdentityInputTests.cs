using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Tests;

using ValidationError = Prism.Studio.Kernel.ValidationError;

/// <summary>Inputs at the edges: missing values, malformed values, and the settings of a development host.</summary>
[Trait("Category", "Unit")]
public sealed class IdentityInputTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Email__missing__is_a_field_error() =>
        EmailAddress.Normalise(null).Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("email");

    [Fact]
    public void Policy__a_missing_password__is_refused__and_without_an_email_none_is_compared()
    {
        PasswordPolicy.Check(null, 12, "password").Should().ContainSingle();
        PasswordPolicy.Check("a long enough passphrase", 12, "password").Should().BeEmpty();
    }

    [Fact]
    public void Profile__an_empty_or_too_long_name__is_refused__and_no_name_keeps_it()
    {
        var user = NewUser();

        user.ChangeProfile("  ", null, null, null).Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("displayName");
        user.ChangeProfile(new string('n', User.MaximumDisplayNameLength + 1), null, null, null).IsFailure.Should().BeTrue();
        user.ChangeProfile(null, null, null, "dark").IsSuccess.Should().BeTrue();

        user.DisplayName.Should().Be("Priya");
        user.Preferences.Theme.Should().Be("dark");
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(null, "Local")]
    [InlineData(null, "Not a zone")]
    public void Preferences__an_empty_locale_or_a_zone_that_is_not_an_iana_name__is_refused(string? locale, string? timeZone) =>
        UserPreferences.Default.With(locale, timeZone, null).IsFailure.Should().BeTrue();

    [Fact]
    public void Preferences__utc__is_a_time_zone() =>
        UserPreferences.Default.With(null, "UTC", null).Value.TimeZone.Should().Be("UTC");

    [Fact]
    public void Create__without_a_name_at_all__is_a_field_error() =>
        User.Create(UserId.New(), "priya@example.com", null!, "hash", isPlatformAdmin: false, _now).Error.Should().BeOfType<ValidationError>();

    [Fact]
    public void Lockout__ends_at_its_time__and_the_user_may_try_again()
    {
        var user = NewUser();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            user.RecordFailedSignIn(_now, 3, TimeSpan.FromMinutes(15));
        }

        user.CanSignIn(_now.AddSeconds(59)).Should().BeFalse("the first delay is a minute (L08, section 1.1)");
        user.CanSignIn(_now.AddMinutes(1)).Should().BeTrue();
    }

    [Fact]
    public void Login__keeps_the_provider_and_its_subject()
    {
        var user = UserId.New();
        var id = new IdFactory(TimeProvider.System).NewGuid();

        var login = new UserLogin(id, user, "oidc", "subject-1");

        login.Should().BeEquivalentTo(new { Id = id, UserId = user, Provider = "oidc", ProviderSubject = "subject-1" });
    }

    [Theory]
    [InlineData(null, "rag@example.com")]
    [InlineData("smtp.example.com", null)]
    public void Smtp__without_a_host_or_a_sender__sends_nothing(string? host, string? from)
    {
        var options = new IdentityModuleOptions();
        options.Smtp.Host = host;
        options.Smtp.From = from;

        new SmtpEmailSender(options).IsConfigured.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("mailer")]
    public async Task Smtp__sends_the_message_through_the_server(string? userName)
    {
        await using var server = new FakeSmtpServer();
        var options = new IdentityModuleOptions();
        options.Smtp.Host = IPAddress.Loopback.ToString();
        options.Smtp.Port = server.Port;
        options.Smtp.EnableSsl = false;
        options.Smtp.From = "rag@example.com";
        options.Smtp.UserName = userName;
        options.Smtp.Password = userName is null ? null : "secret";
        var sender = new SmtpEmailSender(options);

        await sender.SendAsync(new EmailMessage("priya@example.com", "Hello", "The body."), TestContext.Current.CancellationToken);

        sender.IsConfigured.Should().BeTrue();
        var message = (await server.NextMessageAsync()).Replace("\r\n", "\n", StringComparison.Ordinal);
        message.Should().Contain("To: priya@example.com").And.Contain("Subject: Hello").And.Contain("The body.");
    }

    [Theory]
    [InlineData("Development", CookieSecurePolicy.SameAsRequest)]
    [InlineData("Production", CookieSecurePolicy.Always)]
    public void Module__secures_its_cookies_outside_development(string environment, CookieSecurePolicy expected)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIdentityModule(new ConfigurationBuilder().Build(), new TestEnvironment(environment));
        using var provider = services.BuildServiceProvider();

        var cookie = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(SessionCookie.Scheme);
        var antiforgery = provider.GetRequiredService<IOptions<AntiforgeryOptions>>().Value;

        cookie.Cookie.SecurePolicy.Should().Be(expected);
        antiforgery.Cookie.SecurePolicy.Should().Be(expected);
    }

    [Fact]
    public async Task Bootstrap_code__on_a_host_without_a_database__is_never_made()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIdentityModule(new ConfigurationBuilder().Build(), new TestEnvironment());
        await using var provider = services.BuildServiceProvider();
        var code = provider.GetRequiredService<BootstrapCode>();

        await code.StartAsync(TestContext.Current.CancellationToken);

        code.TryConsume(string.Empty).Should().BeFalse();
    }

    private static User NewUser() => User.Create(UserId.New(), "priya@example.com", "Priya", "hash", isPlatformAdmin: false, _now).Value;
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class IdentityInputHandlerTests(PostgresFixture server)
{
    private const string Password = "a long enough passphrase";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Register__a_malformed_address_or_no_name__is_a_field_error()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Studio:Identity:Registration", "Open"));

        var address = await identity.SendAsync(new RegisterUserCommand("not an address", Password, "Priya"));
        var name = await identity.SendAsync(new RegisterUserCommand("priya@example.com", Password, " "));

        address.Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("email");
        name.Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("displayName");
        (await identity.CountAsync("SELECT count(*) FROM users")).Should().Be(0);
    }

    [Fact]
    public async Task Bootstrap__a_malformed_address_no_name_or_no_code__is_refused_and_the_code_still_works()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Studio:Identity:BootstrapCode", "fixed-bootstrap-code"));
        await identity.Services.GetRequiredService<BootstrapCode>().StartAsync(Cancellation);

        var address = await identity.SendAsync(new BootstrapCommand("fixed-bootstrap-code", "not an address", Password, "Admin"));
        var name = await identity.SendAsync(new BootstrapCommand("fixed-bootstrap-code", "admin@example.com", Password, ""));
        var noCode = await identity.SendAsync(new BootstrapCommand(null!, "admin@example.com", Password, "Admin"));
        var right = await identity.SendAsync(new BootstrapCommand("fixed-bootstrap-code", "admin@example.com", Password, "Admin"));

        address.Error.Should().BeOfType<ValidationError>();
        name.Error.Should().BeOfType<ValidationError>();
        noCode.Error.Code.Should().Be(IdentityErrorCodes.BootstrapCodeInvalid);
        right.IsSuccess.Should().BeTrue("a mistake in the form does not use the code up");
    }

    [Fact]
    public async Task SignIn__a_malformed_address_or_no_password__fails_as_any_other_and_costs_a_verification()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Studio:Identity:Registration", "Open"));
        await identity.SendAsync(new RegisterUserCommand("priya@example.com", Password, "Priya"));
        var before = identity.Hasher.Verifications;

        var malformed = await identity.SendAsync(new SignInCommand("not an address", Password));
        var noPassword = await identity.SendAsync(new SignInCommand("priya@example.com", null!));
        var unknownNoPassword = await identity.SendAsync(new SignInCommand("nobody@example.com", null!));

        malformed.Error.Code.Should().Be(IdentityErrorCodes.InvalidCredentials);
        noPassword.Error.Code.Should().Be(IdentityErrorCodes.InvalidCredentials);
        unknownNoPassword.Error.Code.Should().Be(IdentityErrorCodes.InvalidCredentials);
        (identity.Hasher.Verifications - before).Should().Be(3);
    }

    [Fact]
    public async Task ChangePassword__without_the_current_one__is_refused()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Studio:Identity:Registration", "Open"));
        var user = (await identity.SendAsync(new RegisterUserCommand("priya@example.com", Password, "Priya"))).Value.Created!.Value;

        var changed = await identity.SendAsync(new ChangePasswordCommand(user, null!, "another long passphrase"));
        var unknown = await identity.SendAsync(new ChangePasswordCommand(UserId.New(), Password, "another long passphrase"));

        changed.Error.Code.Should().Be(IdentityErrorCodes.PasswordMismatch);
        unknown.Error.Code.Should().Be(IdentityErrorCodes.UserNotFound);
    }

    [Fact]
    public async Task Sessions__through_the_overloads_without_a_token__store_renew_read_and_end()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Studio:Identity:Registration", "Open"));
        var user = (await identity.SendAsync(new RegisterUserCommand("priya@example.com", Password, "Priya"))).Value.Created!.Value;
        var store = identity.Services.GetRequiredService<SessionStore>();
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(IdentityClaimTypes.UserId, user.ToString())], SessionCookie.Scheme)), SessionCookie.Scheme);

#pragma warning disable xUnit1051 // The overloads without a token, which the cookie handler calls, are what is tested.
        var key = await store.StoreAsync(ticket);
        await store.RenewAsync(key, ticket);
        var read = await store.RetrieveAsync(key);
        await store.RemoveAsync(key);

        read.Should().NotBeNull();
        (await store.RetrieveAsync(key)).Should().BeNull();
        (await store.RetrieveAsync("never-issued")).Should().BeNull();
#pragma warning restore xUnit1051
    }

    [Fact]
    public async Task Logins__an_external_identity__is_kept_once_per_provider_and_subject()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Studio:Identity:Registration", "Open"));
        var user = (await identity.SendAsync(new RegisterUserCommand("priya@example.com", Password, "Priya"))).Value.Created!.Value;

        await identity.WithContextAsync(async context =>
        {
            context.Logins.Add(new UserLogin(new IdFactory(TimeProvider.System).NewGuid(), user, "oidc", "subject-1"));
            return await context.SaveChangesAsync(Cancellation);
        });
        var duplicate = async () => await identity.WithContextAsync(async context =>
        {
            context.Logins.Add(new UserLogin(new IdFactory(TimeProvider.System).NewGuid(), user, "oidc", "subject-1"));
            return await context.SaveChangesAsync(Cancellation);
        });

        await duplicate.Should().ThrowAsync<DbUpdateException>();
        (await identity.WithContextAsync(context => context.Logins.CountAsync(Cancellation))).Should().Be(1);
    }
}

/// <summary>Just enough of an SMTP server on the loopback interface to receive what a client sends.</summary>
internal sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly BlockingCollection<string> _messages = [];
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _serving;

    public FakeSmtpServer()
    {
        _listener.Start();
        _serving = ServeAsync(_stopping.Token);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    // The message is taken as soon as it arrives; the minute only bounds a wait that a loaded machine stretched past ten seconds.
    public Task<string> NextMessageAsync() =>
        Task.Run(() => _messages.TryTake(out var message, TimeSpan.FromMinutes(1)) ? message : throw new TimeoutException("No message arrived."));

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _listener.Dispose();
        try
        {
            await _serving;
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
            // The listener was disposed while the loop waited to accept, before it saw the cancellation.
        }
        catch (IOException)
        {
            // A conversation that was still open when the server stopped, cut by the stop.
        }

        _messages.Dispose();
        _stopping.Dispose();
    }

    private async Task ServeAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            using var client = await _listener.AcceptTcpClientAsync(stopping);
            try
            {
                await ConverseAsync(client, stopping);
            }
            catch (IOException) when (!stopping.IsCancellationRequested)
            {
                // A client that dropped its connection mid-conversation, as one stopped with its host does: the server
                // waits for the next. Before, this ended the server, and its shutdown then failed the test.
            }
        }
    }

    private async Task ConverseAsync(TcpClient client, CancellationToken stopping)
    {
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 localhost ready");
        while (await reader.ReadLineAsync(stopping) is { } line)
        {
            var command = line.Length >= 4 ? line[..4].ToUpperInvariant() : line.ToUpperInvariant();
            if (command == "DATA")
            {
                await writer.WriteLineAsync("354 end with a dot");
                var message = new StringBuilder();
                while (await reader.ReadLineAsync(stopping) is { } body && body != ".")
                {
                    message.Append(body).Append("\r\n");
                }

                _messages.Add(message.ToString(), stopping);
                await writer.WriteLineAsync("250 queued");
            }
            else if (command == "EHLO")
            {
                await writer.WriteLineAsync("250-localhost");
                await writer.WriteLineAsync("250 AUTH LOGIN");
            }
            else if (command == "AUTH")
            {
                // LOGIN: the user name (which a client may send with the command), then the password, each in base 64 after a prompt.
                if (line.Split(' ').Length < 3)
                {
                    await writer.WriteLineAsync("334 VXNlcm5hbWU6");
                    await reader.ReadLineAsync(stopping);
                }

                await writer.WriteLineAsync("334 UGFzc3dvcmQ6");
                await reader.ReadLineAsync(stopping);
                await writer.WriteLineAsync("235 authenticated");
            }
            else if (command == "QUIT")
            {
                await writer.WriteLineAsync("221 bye");
                break;
            }
            else
            {
                await writer.WriteLineAsync("250 ok");
            }
        }
    }
}
