using System.Reflection;

namespace OpenInform.Server.Services;

/// <summary>The running server's informational version (advertised by /status and the discovery responder).</summary>
public static class ServerInfo
{
    public static readonly string Version =
        typeof(ServerInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "dev";
}
