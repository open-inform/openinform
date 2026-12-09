using OpenInform.Server.Security;
using OpenInform.Server.Ssh;

namespace OpenInform.Server.Services.SshCredentials;

public static class SshCredentialServiceCollectionExtensions
{
    public static IServiceCollection AddSshCredentialManagement(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<ISecretProtector>(
            AesGcmSecretProtector.FromFile(configuration["Ssh:MasterKeyPath"]));
        services.AddSingleton<ISshBootstrapClient, SshBootstrapClient>();
        services.AddScoped<IDeviceSshConnections, DeviceSshConnections>();
        services.AddScoped<SshCredentialService>();
        return services;
    }
}
