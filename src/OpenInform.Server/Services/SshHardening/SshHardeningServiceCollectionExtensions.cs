namespace OpenInform.Server.Services.SshHardening;

public static class SshHardeningServiceCollectionExtensions
{
    public static IServiceCollection AddSshHardening(this IServiceCollection services)
    {
        services.AddSingleton<ISshHardeningProfileResolver, DropbearSshProfileResolver>();
        services.AddScoped<SshHardeningOrchestrator>();
        services.AddScoped<ISshProvisioningPolicy, SshProvisioningPolicy>();
        services.AddSingleton<SshHardeningJobManager>();
        services.AddSingleton<ISshHardeningJobs>(sp => sp.GetRequiredService<SshHardeningJobManager>());
        services.AddHostedService(sp => sp.GetRequiredService<SshHardeningJobManager>());
        return services;
    }
}
