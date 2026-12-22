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
app.UseHttpsRedirection();
app.UseWebSockets();
app.UseControllerIdentity();

// The minimal admin GUI: static files from wwwroot, index.html at /.
app.UseDefaultFiles();
app.UseStaticFiles();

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
app.MapIdentityEndpoints();
app.MapSshCredentialEndpoints();
app.MapSshHardeningEndpoints();
app.MapSshTerminalEndpoints();

app.Run();

public partial class Program;
