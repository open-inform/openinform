using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace OpenInform.NetBox;

public static class NetBoxServiceCollectionExtensions
{
    /// <summary>
    /// Registers the NetBox sync (config section "NetBox"). Safe to call
    /// with the feature disabled: the hosted service then stays idle.
    /// </summary>
    public static IServiceCollection AddOpenInformNetBox(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<NetBoxOptions>(configuration.GetSection(NetBoxOptions.SectionName));
        services.AddSingleton<SyncTrigger>();
        services.AddSingleton<INetBoxApi>(sp =>
        {
            var options = configuration.GetSection(NetBoxOptions.SectionName).Get<NetBoxOptions>() ?? new NetBoxOptions();
            // A disabled sync never talks to NetBox, but DI still needs an instance.
            return NetBoxClient.Create(string.IsNullOrWhiteSpace(options.BaseUrl)
                ? new NetBoxOptions { BaseUrl = "http://127.0.0.1:1", Token = "disabled" }
                : options);
        });
        services.AddHostedService<NetBoxSyncService>();
        return services;
    }
}
