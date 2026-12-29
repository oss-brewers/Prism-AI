using Prism.Studio.Host;

// The host of Prism AI Studio (L11). Its roles come from Prism:Studio:Host:Roles; L11, section 1, lists the settings.
//
//   dotnet Prism.Studio.Host.dll                 the host
//   dotnet Prism.Studio.Host.dll probe [url]     asks /health/ready and exits 0 when it answers 200: the image's health check
if (args is ["probe", ..])
{
    return await HealthProbe.RunAsync(args.Length > 1 ? args[1] : null);
}

var builder = WebApplication.CreateBuilder(args);
builder.AddPrismStudioHost();
var app = builder.Build();
app.MapPrismStudioHost();
await app.RunAsync();
return 0;
