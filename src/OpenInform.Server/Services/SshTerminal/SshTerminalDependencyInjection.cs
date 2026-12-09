using System.Diagnostics;
using Microsoft.Extensions.Options;
using OpenInform.SshBroker;

namespace OpenInform.Server.Services.SshTerminal;

public static class SshTerminalDependencyInjection
{
    public static IServiceCollection AddSshTerminal(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SshTerminalOptions>(configuration.GetSection(SshTerminalOptions.SectionName));
        services.Configure<SshBrokerOptions>(configuration.GetSection(SshBrokerOptions.SectionName));
        services.AddSingleton<SshBrokerClient>();
        services.AddSingleton<ISshTerminalBroker, UnixSocketSshTerminalBroker>();
        services.AddSingleton<SshTerminalGrantStore>();
        services.AddSingleton<SshTerminalSessionLimiter>();
        services.AddScoped<ISshSessionAuditor, SshSessionAuditor>();
        services.AddScoped<SshTerminalService>();
        if (configuration.GetValue<bool>($"{SshTerminalOptions.SectionName}:Enabled") &&
            configuration.GetValue($"{SshTerminalOptions.SectionName}:ManageBrokerProcess", true))
            services.AddHostedService<SshBrokerProcessHostedService>();
        return services;
    }
}

public sealed class SshBrokerProcessHostedService(
    IOptions<SshTerminalOptions> terminalOptions,
    IOptions<SshBrokerOptions> brokerOptions) : IHostedService, IAsyncDisposable
{
    private Process? _process;
    private Task? _output;
    private Task? _error;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        terminalOptions.Value.Validate();
        var path = brokerOptions.Value.SocketPath;
        var startInfo = new ProcessStartInfo
        {
            FileName = terminalOptions.Value.DotnetPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(terminalOptions.Value.BrokerHostPath);
        startInfo.ArgumentList.Add($"--{SshBrokerOptions.SectionName}:SocketPath={path}");
        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("The SSH broker process could not be started.");
        _output = _process.StandardOutput.ReadToEndAsync();
        _error = _process.StandardError.ReadToEndAsync();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!File.Exists(path))
        {
            if (_process.HasExited)
                throw new InvalidOperationException("The SSH broker process exited before opening its private socket.");
            await Task.Delay(50, timeout.Token);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_process is null)
            return;
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync(cancellationToken);
        }
        await Task.WhenAll(_output ?? Task.CompletedTask, _error ?? Task.CompletedTask);
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is not null)
            await StopAsync(CancellationToken.None);
        _process?.Dispose();
        GC.SuppressFinalize(this);
    }
}
