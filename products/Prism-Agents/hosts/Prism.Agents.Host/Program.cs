using Microsoft.AspNetCore.Authentication.JwtBearer;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Prism.Agents;
using Prism.Agents.Host;
using Prism.Agents.OpenTelemetry;
using Prism.Agents.Server;

// The reference host of Prism-Agents (WP-8.12; design 11, section 11.1), which deploy/ runs as a container. It composes the packages as a
// deployment does (PrismAgentsHostComposition, which the prism-agents tool in the image composes too), and adds what only an ASP.NET Core
// application has: bearer authentication, the server package's routes, the operator console and the health routes. PostgreSQL is the store of
// every shipped host of the Prism AI suite.
//
//   dotnet Prism.Agents.Host.dll                               the host, on ASPNETCORE_HTTP_PORTS (8080 in the image)
//   dotnet Prism.Agents.Host.dll probe [url]                   asks /health/ready and exits 0 when it answers 200: the image's health check,
//                                                              which needs no shell or curl in the chiseled base image
if (args is ["probe", ..])
{
    return await HealthProbe.RunAsync(args.Length > 1 ? args[1] : null);
}

var builder = WebApplication.CreateBuilder(args);
var settings = HostSettings.From(builder.Configuration);
OfflineModel.RequireDevelopment(builder.Configuration, builder.Environment.EnvironmentName);

var agents = builder.Services.AddPrismAgents(builder.Configuration);
new PrismAgentsHostComposition().Compose(agents, builder.Configuration);
builder.Services.AddPrismAgentsServer();

// Bearer tokens from the identity provider or the signing key that configuration names: Authentication:Schemes:Bearer:Authority, :ValidAudiences,
// :ValidIssuer and :SigningKeys (deploy/auth-oidc.yaml and auth-local.yaml). The token's claims keep their own names (prism_tenant, sub, role).
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o => o.MapInboundClaims = false);
builder.Services.AddAuthorization();

// Telemetry under the suite's names; nothing is exported unless OTEL_EXPORTER_OTLP_ENDPOINT names a collector (the runtime registers no exporter
// of its own: NoDefaultExporterTests).
var telemetry = builder.Services.AddOpenTelemetry().AddPrismAgentsTelemetry()
    .WithTracing(t => t.AddSource("Prism.Gateway"))
    .WithMetrics(m => m.AddMeter("Prism.Gateway"));
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    telemetry.UseOtlpExporter();
}

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// The operator console under /console: static files that call the routes below with the operator's bearer token (or the host's sign-in).
if (settings.Console)
{
    var files = settings.ConsoleFiles is { Length: > 0 } configured
        ? Path.GetFullPath(configured, app.Environment.ContentRootPath)
        : Path.Combine(app.Environment.ContentRootPath, "wwwroot", "console");
    app.MapPrismAgentsOperatorConsole(files, settings.ApiPrefix, settings.ConsolePath);
}

// The runtime's routes (design 11, section 9), each checking its permission through ClaimsPermissionAuthorizer, behind a valid token; and
// /health/live and /health/ready at the root, open to every caller.
app.MapPrismAgents(settings.ApiPrefix).RequireAuthorization();

app.Lifetime.ApplicationStarted.Register(() => app.Logger.LogInformation(
    "Prism-Agents is listening: the routes under {ApiPrefix}, the console under {ConsolePath} ({Console})", settings.ApiPrefix, settings.ConsolePath,
    settings.Console ? "on" : "off"));
if (OfflineModel.IsEnabled(app.Configuration))
{
    app.Logger.LogWarning("{Setting} is true: every model call is answered by the offline model, for development and smoke tests only.", OfflineModel.EnabledKey);
}

await app.RunAsync();
return 0;
