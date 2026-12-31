using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenInform.Core.Adoption;
using OpenInform.Data;
using OpenInform.NetBox;
using OpenInform.Server.Configuration;
using OpenInform.Server.Endpoints;
using OpenInform.Server.Services;
using OpenInform.Server.Services.Identity;
using OpenInform.Server.Services.SshCredentials;
using OpenInform.Server.Services.SshHardening;
using OpenInform.Server.Services.SshTerminal;
using OpenInform.Unifi;
using OpenInform.Unifi.Mongo;
using OpenInform.Unifi.Protect;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddOpenInformData(builder.Configuration);
builder.Services.AddOpenInformNetBox(builder.Configuration);
builder.Services.AddSshCredentialManagement(builder.Configuration);
builder.Services.AddControllerIdentity();
builder.Services.AddSshHardening();
builder.Services.AddSshTerminal(builder.Configuration);
builder.Services.Configure<AdminOptions>(builder.Configuration.GetSection(AdminOptions.SectionName));
builder.Services.Configure<OpenInformOptions>(builder.Configuration.GetSection(OpenInformOptions.SectionName));
builder.Services.Configure<UplinkOptions>(builder.Configuration.GetSection(UplinkOptions.SectionName));
builder.Services.Configure<FirmwareOptions>(builder.Configuration.GetSection(FirmwareOptions.SectionName));
builder.Services.Configure<UnifiNeighborOptions>(builder.Configuration.GetSection(UnifiNeighborOptions.SectionName));
builder.Services.AddOptions<ProtectCompanionOptions>()
    .Bind(builder.Configuration.GetSection(ProtectCompanionOptions.SectionName))
    .Validate(options => options.Validate().Count == 0,
        "Protect companion configuration is disabled or invalid.")
    .ValidateOnStart();

builder.Services.AddSingleton<AdoptionStateMachine>();
builder.Services.AddSingleton<AdoptionIntentStore>();
builder.Services.AddSingleton<FirmwareCatalog>();
builder.Services.AddScoped<InformService>();
builder.Services.AddScoped<OpenInform.Server.Services.ControllerIdentityService>();
builder.Services.AddScoped<ProvisionService>();
builder.Services.AddScoped<UplinkService>();
builder.Services.AddScoped<UplinkBoxService>();
builder.Services.AddScoped<UplinkRequestAuthenticator>();
builder.Services.AddHostedService<UplinkTimeoutMonitor>();
builder.Services.AddScoped<FirmwareUpgradeService>();
builder.Services.AddScoped<RuntimeSettings>();
builder.Services.AddSingleton(sp =>
{
    var o = sp.GetRequiredService<IOptions<UnifiNeighborOptions>>().Value;
    return new MongoWireClient(o.MongoHost, o.MongoPort, o.Database);
});
builder.Services.AddSingleton<IUnifiNeighborDb, MongoUnifiNeighborDb>();
builder.Services.AddSingleton<IUnifiControllerApi>(sp =>
{
    var o = sp.GetRequiredService<IOptions<UnifiNeighborOptions>>().Value;
    return UnifiControllerApi.Create(o.ApiBaseUrl, o.AdminUser, o.AdminPassword);
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProtectCompanionSnapshotStore>();
builder.Services.AddHttpClient("ProtectCompanion", (sp, client) =>
{
    var o = sp.GetRequiredService<IOptions<ProtectCompanionOptions>>().Value;
    if (o.RequestTimeoutSeconds is >= 1 and <= 300)
        client.Timeout = TimeSpan.FromSeconds(o.RequestTimeoutSeconds);
    if (!string.IsNullOrWhiteSpace(o.ConsoleBaseUrl) && o.Validate().Count == 0)
        client.BaseAddress = o.CreateConsoleBaseUri();
}).ConfigurePrimaryHttpMessageHandler(sp =>
    ProtectCertificatePinning.CreateHttpMessageHandler(
        sp.GetRequiredService<IOptions<ProtectCompanionOptions>>().Value.PinnedCertificateSha256));
builder.Services.AddSingleton<IProtectInventorySource>(sp =>
    new ProtectIntegrationInventorySource(
        sp.GetRequiredService<IHttpClientFactory>().CreateClient("ProtectCompanion"),
        sp.GetRequiredService<IOptions<ProtectCompanionOptions>>().Value,
        sp.GetRequiredService<TimeProvider>()));
builder.Services.AddHostedService<ProtectCompanionPoller>();
builder.Services.AddHostedService<DiscoveryResponder>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
    await db.Database.MigrateAsync();
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseSecurityHeaders();
// Devices POST /inform and fetch firmware over plain HTTP and do not follow 307 to HTTPS.
app.UseWhen(
    context => !IsDeviceFacingHttpPath(context.Request.Path),
    branch => branch.UseHttpsRedirection());
app.UseWebSockets();
app.UseControllerIdentity();

// The minimal admin GUI: static files from wwwroot, index.html at /.
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
        ctx.Context.Response.Headers.CacheControl = "no-cache"
});

app.MapGet("/healthz/db", async (OpenInformDbContext db, CancellationToken ct) =>
{
    var canConnect = await db.Database.CanConnectAsync(ct);
    return Results.Json(new
    {
        provider = db.Database.ProviderName,
        canConnect
    }, statusCode: canConnect ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
});

app.MapDeviceEndpoints();
app.MapFirmwareEndpoints();
app.MapAdminEndpoints();
app.MapPortProfileEndpoints();
app.MapDeviceUplinkEndpoints();
app.MapUplinkEventEndpoints();
app.MapUplinkBoxEndpoints();
app.MapUnifiNeighborEndpoints();
app.MapProtectCompanionEndpoints();
app.MapIdentityEndpoints();
app.MapSshCredentialEndpoints();
app.MapSshHardeningEndpoints();
app.MapSshTerminalEndpoints();

app.Run();

static bool IsDeviceFacingHttpPath(PathString path) =>
    path.StartsWithSegments("/inform", StringComparison.OrdinalIgnoreCase)
    || path.StartsWithSegments("/status", StringComparison.OrdinalIgnoreCase)
    || path.StartsWithSegments("/ident", StringComparison.OrdinalIgnoreCase)
    || path.StartsWithSegments("/dl", StringComparison.OrdinalIgnoreCase);

public partial class Program;
