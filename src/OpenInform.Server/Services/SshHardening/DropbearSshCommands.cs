using System.Net;

namespace OpenInform.Server.Services.SshHardening;

public static class DropbearSshCommands
{
    public const string VerifyRoot = "id -u";
    public const string FirewallChain = "OPENINFORM_SSH";
    public const string AuthorizedKeysPath = "/etc/dropbear/authorized_keys";
    private const string AuthorizedKeysDirectory = "/etc/dropbear";

    public static readonly IReadOnlyList<string> BackupCommands =
    [
        "cat /etc/passwd",
        "cat /etc/group",
        "iptables-save",
        "ip6tables-save",
        $"if [ -f {AuthorizedKeysPath} ]; then cat {AuthorizedKeysPath}; fi",
    ];

    public static string InstallPublicKey(string normalizedPublicKey)
    {
        var key = SshHardeningInput.NormalizePublicKey(normalizedPublicKey, "publicKey");
        return $"if [ ! -d {AuthorizedKeysDirectory} ]; then mkdir -p {AuthorizedKeysDirectory} && " +
            $"chmod 700 {AuthorizedKeysDirectory}; fi && touch {AuthorizedKeysPath} && " +
            $"chmod 600 {AuthorizedKeysPath} && " +
            $"{{ grep -F -x -q -- '{key}' {AuthorizedKeysPath} || " +
            $"printf '%s\\n' '{key}' >> {AuthorizedKeysPath}; }}";
    }

    public static string RemovePublicKey(string normalizedPublicKey)
    {
        var key = SshHardeningInput.NormalizePublicKey(normalizedPublicKey, "publicKey");
        return $"if [ -f {AuthorizedKeysPath} ]; then sed -i '\\|^{key}$|d' {AuthorizedKeysPath}; fi";
    }

    public static string CheckFirewallAbsent(string tool)
    {
        if (tool is not ("iptables" or "ip6tables"))
        {
            throw new ArgumentException("Only the fixed IPv4 and IPv6 firewall tools are allowed.", nameof(tool));
        }

        return $"! {tool} -n -L {FirewallChain} >/dev/null 2>&1";
    }

    public static IReadOnlyList<string> RestrictFirewall(string normalizedControllerCidr)
    {
        normalizedControllerCidr = SshHardeningInput.NormalizeControllerCidr(normalizedControllerCidr);
        var controllerAddress = IPAddress.Parse(normalizedControllerCidr[..normalizedControllerCidr.IndexOf('/')]);
        var commands = new List<string>();
        AddFamilyCommands(commands, "iptables", allowController: controllerAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork, normalizedControllerCidr);
        AddFamilyCommands(commands, "ip6tables", allowController: controllerAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6, normalizedControllerCidr);
        return commands;
    }

    public static IReadOnlyList<string> RollbackFirewall() =>
    [
        CleanupFirewallFamily("iptables"),
        CleanupFirewallFamily("ip6tables"),
    ];

    private static void AddFamilyCommands(
        List<string> commands,
        string tool,
        bool allowController,
        string normalizedControllerCidr)
    {
        commands.Add($"{tool} -N {FirewallChain}");
        commands.Add($"{tool} -A {FirewallChain} -p tcp --dport 22 -m conntrack --ctstate ESTABLISHED,RELATED -j ACCEPT");
        if (allowController)
        {
            commands.Add($"{tool} -A {FirewallChain} -p tcp --dport 22 -s {normalizedControllerCidr} -j ACCEPT");
        }

        commands.Add($"{tool} -A {FirewallChain} -p tcp --dport 22 -j DROP");
        commands.Add($"{tool} -I INPUT 1 -p tcp --dport 22 -j {FirewallChain}");
    }

    private static string CleanupFirewallFamily(string tool) =>
        $"{tool} -D INPUT -p tcp --dport 22 -j {FirewallChain} 2>/dev/null || true; " +
        $"{tool} -F {FirewallChain} 2>/dev/null || true; " +
        $"{tool} -X {FirewallChain} 2>/dev/null || true";
}
