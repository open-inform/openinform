using System.Globalization;
using System.Text;
using OpenInform.Data.Entities;

namespace OpenInform.Core.Config;

/// <summary>The rendered provision payload: the system_cfg blob, plus the
/// separate switchport section when the device is in fastapply mode.</summary>
public sealed record ProvisionResult(string SystemCfg, string? SwitchportCfg);

/// <summary>
/// Renders the system_cfg line list for a device from its site intent,
/// following the field tables of docs/protocol/11-system-cfg.md. Every
/// section, key and default below is taken from the live-controller fixtures
/// under tests/fixtures/; values that are scrubbed or not derivable
/// from the site model are inputs on <see cref="ProvisionContext"/> and are
/// marked captured-not-derived where their semantics are unknown.
///
/// Per-port VLAN membership is deliberately NOT emitted into system_cfg: on
/// the captured fastapply generations it travels in a separate "switchport"
/// provision section (see <see cref="BuildSwitchportCfg"/>).
/// </summary>
public static class SystemCfgBuilder
{
    /// <summary>
    /// Builds the provision payload for <paramref name="device"/>, or null
    /// when the device model has no captured profile.
    /// </summary>
    public static ProvisionResult? Build(Device device, ProvisionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(ctx);

        // The inform's model is a board code (USL8A); the marketing name in
        // model_display is what the catalog keys on. Model alone is the
        // fallback for devices whose inform carried no display name.
        var profile = DeviceModelProfile.ForModel(device.ModelDisplay) ?? DeviceModelProfile.ForModel(device.Model);
        if (profile is null)
            return null;
        if (string.Equals(profile.Model, "U7PRO", StringComparison.Ordinal)
            && ctx.ApMigrationProfile is null)
            return null;
        if (ctx.ApMigrationProfile is not null)
        {
            if (profile.Kind != DeviceModelKind.AccessPoint
                || !string.Equals(profile.Model, ctx.ApMigrationProfile.Model, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("AP migration profile does not match the device model.");
            return new ProvisionResult(ctx.ApMigrationProfile.Render(ctx), null);
        }
        if (profile.Kind == DeviceModelKind.MobileBroadband)
            return BuildMobileBroadband(ctx);

        var lines = new List<string>(512);
        EmitUnifi(lines, ctx, profile);
        EmitSystem(lines, ctx, profile);
        EmitUsers(lines, ctx);

        string? switchportCfg = null;
        if (profile.Kind == DeviceModelKind.AccessPoint)
            EmitAccessPoint(lines, profile, ctx);
        else
            switchportCfg = EmitSwitch(lines, device, profile, ctx);

        var sb = new StringBuilder(lines.Count * 32);
        foreach (var line in lines)
            sb.Append(line).Append('\n');
        return new ProvisionResult(sb.ToString(), switchportCfg);
    }

    // ------------------------------------------------------------------
    // Sections shared by all captured devices
    // ------------------------------------------------------------------

    private static void EmitUnifi(List<string> lines, ProvisionContext ctx, DeviceModelProfile profile)
    {
        lines.Add("# unifi");
        lines.Add($"unifi.version={ctx.ControllerVersion}");
        lines.Add($"unifi.anonymous_controller_id={ctx.AnonymousControllerId}");
        lines.Add($"unifi.anonymous_site_id={ctx.AnonymousSiteId}");
        // unifi.reporterid: value scrubbed in every capture; semantics unknown
        // (captured-not-derived).
        lines.Add($"unifi.reporterid={ctx.ReporterId}");
        lines.Add($"unifi.siteid={ctx.SiteIdHex}");
        lines.Add("unifi.idp=enabled");
        lines.Add($"unifi.mcip={ctx.MulticastIp}");
        lines.Add($"unifi.key={ctx.DeviceAuthKey}");
        lines.Add("unifi.feature.always_send_crash_logs=enabled");
        // Captured on the U7-Pro-XG only (capability bitmask).
        if (profile.Kind == DeviceModelKind.AccessPoint)
            lines.Add("unifi.cfgcap_info=0x7");
    }

    private static void EmitSystem(List<string> lines, ProvisionContext ctx, DeviceModelProfile profile)
    {
        lines.Add("# system");
        // Not captured on ESP32-family switches.
        if (!profile.Esp32Classic)
            lines.Add("system.analytics.status=disabled");
        lines.Add($"system.timezone={ctx.Timezone}");
        lines.Add($"locale.timezone={ctx.Timezone}");
    }

    private static void EmitUsers(List<string> lines, ProvisionContext ctx)
    {
        lines.Add("# users");
        lines.Add("users.status=enabled");
        var idx = 1;
        foreach (var user in ctx.Users)
        {
            lines.Add($"users.{idx}.name={user.Name}");
            lines.Add($"users.{idx}.password={user.PasswordCrypt}");
            lines.Add($"users.{idx}.status=enabled");
            idx++;
        }
        // The catch-all nobody account always follows the admin users
        // (captured with a single admin; multi-admin ordering not captured).
        lines.Add($"users.{idx}.name=nobody");
        lines.Add($"users.{idx}.password=x");
        lines.Add($"users.{idx}.shell=/bin/false");
        lines.Add($"users.{idx}.status=enabled");
    }

    private static void EmitNetconfEntry(List<string> lines, int idx, string devname, bool promisc, bool up)
    {
        lines.Add($"netconf.{idx}.status=enabled");
        lines.Add($"netconf.{idx}.devname={devname}");
        lines.Add($"netconf.{idx}.ip=0.0.0.0");
        lines.Add($"netconf.{idx}.autoip.status=disabled");
        if (promisc)
            lines.Add($"netconf.{idx}.promisc=enabled");
        lines.Add($"netconf.{idx}.up={(up ? "enabled" : "disabled")}");
    }

    private static void EmitDhcpcRouteResolv(List<string> lines, string dhcpIfname, string? hostname = null)
    {
        lines.Add("# dhcpc");
        lines.Add("dhcpc.status=enabled");
        lines.Add("dhcpc.1.status=enabled");
        lines.Add($"dhcpc.1.devname={dhcpIfname}");
        lines.Add("# route");
        lines.Add("route.status=enabled");
        lines.Add("# resolv");
        lines.Add("resolv.status=enabled");
        if (!string.IsNullOrWhiteSpace(hostname))
            lines.Add($"resolv.host.1.name={hostname}");
        lines.Add("resolv.nameserver.1.status=disabled");
        lines.Add("resolv.nameserver.2.status=disabled");
    }

    private static void EmitSyslogSshdNtp(List<string> lines, ProvisionContext ctx, DeviceModelProfile profile)
    {
        if (ctx.SyslogIp is not null)
        {
            lines.Add("# syslog");
            lines.Add("syslog.status=enabled");
            lines.Add("syslog.level=7");
            // The no-encryption branch is not present in any capture
            // (captured-not-derived); every capture has encrypt=enabled + key.
            if (ctx.SyslogEncryptionKey is not null)
            {
                lines.Add("syslog.remote.encrypt=enabled");
                lines.Add($"syslog.remote.key={ctx.SyslogEncryptionKey}");
            }
            else
            {
                lines.Add("syslog.remote.encrypt=disabled");
            }
            lines.Add($"syslog.remote.ip={ctx.SyslogIp}");
            lines.Add($"syslog.remote.port={ctx.SyslogPort.ToString(CultureInfo.InvariantCulture)}");
            lines.Add("syslog.remote.status=enabled");
            lines.Add($"netconsole.host={ctx.SyslogIp}");
            lines.Add($"netconsole.port={ctx.SyslogPort.ToString(CultureInfo.InvariantCulture)}");
            lines.Add("netconsole.status=enabled");
        }

        if (!profile.Esp32Classic)
        {
            if (profile.SshdComment)
                lines.Add("# sshd");
            lines.Add("sshd.status=enabled");
            lines.Add("sshd.auth.passwd=enabled");
            lines.Add("sshd.1.status=enabled");
            lines.Add($"sshd.1.ifname={profile.SshIfname}");
        }

        lines.Add("# ntpclient");
        lines.Add("ntpclient.status=enabled");
        for (var i = 0; i < ctx.NtpServers.Count; i++)
        {
            lines.Add($"ntpclient.{i + 1}.status=enabled");
            lines.Add($"ntpclient.{i + 1}.server={ctx.NtpServers[i]}");
        }
    }

    private static ProvisionResult? BuildMobileBroadband(ProvisionContext ctx)
    {
        var mobile = ctx.MobileBroadband;
        if (mobile is null)
            return null;
        if (!MobileNetworkModes.IsValid(mobile.Mode))
            throw new NotSupportedException($"Unsupported mobile network mode: {mobile.Mode}");
        if (mobile.Mode == MobileNetworkModes.Failover
            && (string.IsNullOrWhiteSpace(mobile.FailoverTunnelAddress)
                || string.IsNullOrWhiteSpace(mobile.FailoverTunnelNetmask)))
        {
            throw new InvalidOperationException("Failover mode requires tunnel addressing");
        }

        var lines = new List<string>(128);
        lines.Add("# bridge");
        lines.Add("bridge.status=enabled");
        lines.Add("bridge.1.devname=br0");
        lines.Add("bridge.1.fd=1");
        lines.Add("bridge.1.stp.status=disabled");
        lines.Add("bridge.1.port.1.devname=eth0");

        lines.Add("# dhcpc");
        lines.Add("dhcpc.status=enabled");
        lines.Add("dhcpc.1.status=enabled");
        lines.Add("dhcpc.1.devname=br0");

        lines.Add("# mbb");
        lines.Add("mbb.status=enabled");
        lines.Add("mbb.primary_slot=1");
        lines.Add("mbb.1.status=enabled");
        lines.Add($"mbb.1.apn={mobile.Apn}");
        lines.Add($"mbb.1.auth_type={mobile.AuthType}");
        if (mobile.Iccid is not null)
            lines.Add($"mbb.1.iccid={mobile.Iccid}");
        if (mobile.Password is not null)
            lines.Add($"mbb.1.password={mobile.Password}");
        lines.Add($"mbb.1.pdp_type={mobile.PdpType}");
        lines.Add($"mbb.1.roaming={(mobile.Roaming ? "1" : "0")}");
        if (mobile.Username is not null)
            lines.Add($"mbb.1.username={mobile.Username}");
        if (mobile.Mode == MobileNetworkModes.Failover)
        {
            lines.Add($"mbb.gre.tunnel.ip={mobile.FailoverTunnelAddress}");
            lines.Add($"mbb.gre.tunnel.netmask={mobile.FailoverTunnelNetmask}");
        }
        lines.Add($"mbb.mode={mobile.Mode}");

        lines.Add("# netconf");
        lines.Add("netconf.status=enabled");
        EmitMobileNetconf(lines, 1, "br0", promisc: false);
        EmitMobileNetconf(lines, 2, "eth0", promisc: true);

        lines.Add("# ntpclient");
        lines.Add("ntpclient.status=enabled");
        for (var i = 0; i < ctx.NtpServers.Count; i++)
        {
            lines.Add($"ntpclient.{i + 1}.status=enabled");
            lines.Add($"ntpclient.{i + 1}.server={ctx.NtpServers[i]}");
        }

        lines.Add("# resolv");
        lines.Add("resolv.status=enabled");
        lines.Add("resolv.nameserver.1.status=disabled");
        lines.Add("resolv.nameserver.2.status=disabled");
        lines.Add("# route");
        lines.Add("route.status=enabled");

        lines.Add("# sshd");
        lines.Add("sshd.status=enabled");
        lines.Add("sshd.auth.passwd=enabled");
        lines.Add("sshd.1.status=enabled");
        lines.Add("sshd.1.ifname=br0");

        if (ctx.SyslogIp is not null)
        {
            lines.Add("# syslog");
            lines.Add("syslog.status=enabled");
            lines.Add("syslog.level=7");
            lines.Add($"syslog.remote.ip={ctx.SyslogIp}");
            lines.Add($"syslog.remote.port={ctx.SyslogPort.ToString(CultureInfo.InvariantCulture)}");
            lines.Add("syslog.remote.status=enabled");
            lines.Add($"syslog.remote.encrypt={(ctx.SyslogEncryptionKey is null ? "disabled" : "enabled")}");
            if (ctx.SyslogEncryptionKey is not null)
                lines.Add($"syslog.remote.key={ctx.SyslogEncryptionKey}");
            lines.Add($"netconsole.host={ctx.SyslogIp}");
            lines.Add($"netconsole.port={ctx.SyslogPort.ToString(CultureInfo.InvariantCulture)}");
            lines.Add("netconsole.status=enabled");
        }

        lines.Add("# system");
        lines.Add($"system.timezone={ctx.Timezone}");
        lines.Add($"locale.timezone={ctx.Timezone}");
        EmitUnifi(lines, ctx, DeviceModelProfile.ForModel("U5GMAXO")!);
        EmitUsers(lines, ctx);
        lines.Add("# vlan");
        lines.Add("vlan.status=disabled");

        return new ProvisionResult(string.Join('\n', lines) + '\n', null);
    }

    private static void EmitMobileNetconf(List<string> lines, int index, string deviceName, bool promisc)
    {
        lines.Add($"netconf.{index}.status=enabled");
        lines.Add($"netconf.{index}.devname={deviceName}");
        lines.Add($"netconf.{index}.ip=0.0.0.0");
        lines.Add($"netconf.{index}.autoip.status=disabled");
        if (promisc)
            lines.Add($"netconf.{index}.promisc=enabled");
        lines.Add($"netconf.{index}.up=enabled");
    }

    // ------------------------------------------------------------------
    // Switch skeleton (USW-Aggregation / USW-Pro-Max-24 captures)
    // ------------------------------------------------------------------

    private static string? EmitSwitch(List<string> lines, Device device, DeviceModelProfile profile, ProvisionContext ctx)
    {
        lines.Add("# vlan");
        lines.Add("vlan.status=disabled");
        lines.Add("# bridge");
        lines.Add("bridge.status=disabled");
        lines.Add("# netconf");
        lines.Add("netconf.status=enabled");
        EmitNetconfEntry(lines, 1, profile.UplinkIfname, promisc: true, up: true);
        EmitDhcpcRouteResolv(
            lines,
            profile.UplinkIfname,
            profile.Hostname ? device.Name : null);

        lines.Add("# switch");
        lines.Add("switch.power_source.status=disabled");
        lines.Add("switch.managementvlan=1");
        lines.Add("switch.wevent.idp=enabled");
        lines.Add($"switch.wevent.mcip={ctx.MulticastIp}");
        lines.Add($"switch.wevent.key={ctx.WeventKey ?? ctx.DeviceAuthKey}");
        lines.Add("switch.jumboframes=disabled");
        lines.Add("switch.mtu=9216");
        lines.Add($"switch.stp.version={(profile.SwitchStp ? "rstp" : "disabled")}");
        lines.Add("switch.stp.priority=32768");
        lines.Add($"switch.stp.status={EnabledDisabled(profile.SwitchStp)}");
        if (!profile.Esp32Classic && profile.SwitchDot1x)
            lines.Add("switch.dot1x.status=disabled");

        if (profile.Esp32Classic)
        {
            // Legacy VLAN triple in place of the switch.vlan.N database
            // (captured USM25G8P baseline: no site VLANs).
            lines.Add("switch.vlan.tagged=");
            lines.Add("switch.vlan.untagged=1");
            lines.Add("switch.vlan.exclude=");
        }
        else
        {
            // switch.vlan.N: the VLAN database. VLAN 1 (the corporate LAN) is
            // implicit and always first; site VLAN networks follow, tagged.
            lines.Add("switch.vlan.1.id=1");
            lines.Add("switch.vlan.1.mode=untagged");
            lines.Add("switch.vlan.1.status=enabled");
            var vlanIdx = 2;
            foreach (var network in ctx.Networks.Where(n => n.VlanId != 1).OrderBy(n => n.VlanId))
            {
                lines.Add($"switch.vlan.{vlanIdx}.id={network.VlanId.ToString(CultureInfo.InvariantCulture)}");
                lines.Add($"switch.vlan.{vlanIdx}.mode=tagged");
                lines.Add($"switch.vlan.{vlanIdx}.status=enabled");
                vlanIdx++;
            }

            lines.Add("switch.dhcp_snoop.status=enabled");
        }

        if (profile.SwitchAclComment)
            lines.Add("# switch ACL");
        if (profile.SwitchQos)
        {
            lines.Add("# QoS Profile");
            lines.Add("switch.qos.status=true");
            lines.Add("# QoS Policy-Map");
        }
        lines.Add("switch.routing_enabled=false");

        foreach (var port in profile.Ports)
        {
            var legacy = profile.Kind == DeviceModelKind.SwitchLegacy;
            var intent = ResolvePortIntent(profile, ctx, port.Idx);
            if (legacy)
                ValidateMirrorIntent(profile, ctx, port.Idx, intent);
            if (!legacy && string.Equals(device.ProvisionMode, ProvisionModes.Fastapply, StringComparison.OrdinalIgnoreCase)
                && RequiresLegacyEmitter(intent))
                throw new InvalidOperationException(
                    $"Port {port.Idx} uses settings that require legacy switch output.");
            lines.Add($"switch.port.{port.Idx}.name={port.Name}");
            if (legacy)
                EmitPhysical();
            if (!profile.Esp32Classic)
            {
                lines.Add($"switch.port.{port.Idx}.lldpmed.opmode={EnabledDisabled(intent.LldpMedEnabled ?? true)}");
                lines.Add($"switch.port.{port.Idx}.lldpmed.topology_notify={EnabledDisabled(intent.LldpMedTopologyNotify ?? false)}");
            }
            lines.Add($"switch.port.{port.Idx}.stp.port_mode={EnabledDisabled(intent.StpPortMode ?? true)}");
            lines.Add($"switch.port.{port.Idx}.keepalive={EnabledDisabled(intent.Keepalive ?? false)}");
            var opMode = intent.Enabled == false ? "disabled" : intent.OpMode ?? "switch";
            lines.Add($"switch.port.{port.Idx}.opmode={opMode}");
            if (profile.FastapplyPortVlanInSystemCfg)
            {
                lines.Add($"switch.port.{port.Idx}.vlan.tagged={string.Join(",", intent.TaggedVlanIds ?? [])}");
                lines.Add($"switch.port.{port.Idx}.vlan.untagged={intent.NativeVlanId ?? 1}");
                lines.Add($"switch.port.{port.Idx}.vlan.exclude={string.Join(",", intent.ExcludedVlanIds ?? [])}");
                lines.Add($"switch.port.{port.Idx}.vlan.voice=1");
            }
            if (legacy && opMode == "mirror" && intent.MirrorPort is { } mirrorPort)
                lines.Add($"switch.port.{port.Idx}.mirror_port={mirrorPort}");
            if (legacy)
            {
                if (port.Poe || intent.PoeMode is not null)
                    lines.Add($"switch.port.{port.Idx}.poe={intent.PoeMode ?? "auto"}");
                var native = intent.NativeVlanId ?? 1;
                if (native != 1 && intent.OmitVlanMembership != true && opMode != "mirror")
                    lines.Add($"switch.port.{port.Idx}.pvid={native.ToString(CultureInfo.InvariantCulture)}");
            }
            if (legacy && intent.Isolation == true)
                lines.Add($"switch.port.{port.Idx}.isolation=enabled");
            if (!profile.Esp32Classic)
                lines.Add($"switch.port.{port.Idx}.port-security={EnabledDisabled(intent.PortSecurity ?? false)}");
            if (!legacy)
            {
                EmitPhysical();
                if (port.Poe || intent.PoeMode is not null)
                    lines.Add($"switch.port.{port.Idx}.poe={intent.PoeMode ?? "auto"}");
            }
            if (!legacy && intent.Isolation == true)
                lines.Add($"switch.port.{port.Idx}.isolation=enabled");
            if ((legacy || intent.OmitVlanMembership == false) && opMode != "mirror")
                EmitLegacyVlanMembership(lines, port.Idx, intent, ctx);

            void EmitPhysical()
            {
                if (intent.SpeedMbps is { } speed)
                {
                    lines.Add($"switch.port.{port.Idx}.autoneg={EnabledDisabled(intent.Autoneg ?? false)}");
                    lines.Add($"switch.port.{port.Idx}.duplex={EnabledDisabled(intent.Duplex ?? true)}");
                    lines.Add($"switch.port.{port.Idx}.speed={speed.ToString(CultureInfo.InvariantCulture)}");
                }
                else
                {
                    if (intent.Autoneg is { } autoneg)
                        lines.Add($"switch.port.{port.Idx}.autoneg={EnabledDisabled(autoneg)}");
                    if (intent.Duplex is { } duplex)
                        lines.Add($"switch.port.{port.Idx}.duplex={EnabledDisabled(duplex)}");
                }
            }
        }

        if (profile.Etherlight)
            EmitEtherlight(lines, profile, ctx.EtherlightNetworkColors);
        if (profile.Rps)
        {
            lines.Add("# rps");
            lines.Add("rps.status=enabled");
            lines.Add("rps.power_management_mode=dynamic");
            lines.Add("rps.port.1.name=Port 1");
            lines.Add("rps.port.1.mode=auto");
        }

        EmitSyslogSshdNtp(lines, ctx, profile);

        if (profile.Lcm)
        {
            lines.Add("# lcm");
            lines.Add("lcm.sync=true");
            lines.Add("lcm.status=true");
            lines.Add("lcm.brightness=80");
            lines.Add("lcm.idle_timeout=300");
            lines.Add("lcm.touch_event=true");
            lines.Add("lcm.night_mode_begins=22:00");
            lines.Add("lcm.night_mode_ends=08:00");
            if (profile.LcmOrientation is not null)
                lines.Add($"lcm.orientation={profile.LcmOrientation}");
        }

        lines.Add("# misc");

        return profile.Kind == DeviceModelKind.SwitchLegacy ? null : BuildSwitchportCfg(device, ctx);
    }

    private static void EmitLegacyVlanMembership(
        List<string> lines, int portIdx, PortIntent intent, ProvisionContext ctx)
    {
        if (intent.OmitVlanMembership == true)
            return;

        var native = intent.NativeVlanId ?? 1;
        var tagged = (intent.TaggedVlanIds ?? []).ToHashSet();
        var vlans = new[] { 1 }.Concat(ctx.Networks.Select(n => n.VlanId)).Distinct().Order().ToList();
        var excluded = intent.ExcludedVlanIds?.ToHashSet()
            ?? vlans.Where(id => id != native && !tagged.Contains(id)).ToHashSet();
        foreach (var vlan in vlans)
        {
            var mode = vlan == native ? "untagged"
                : tagged.Contains(vlan) ? "tagged"
                : excluded.Contains(vlan) ? "exclude"
                : null;
            if (mode is not null)
                lines.Add($"switch.vlan.{vlan}.port.{portIdx}.mode={mode}");
        }
    }

    private static void EmitEtherlight(
        List<string> lines, DeviceModelProfile profile, IReadOnlyList<DeviceEtherlightColor>? deviceColors)
    {
        if (EtherlightIntent.Validate(deviceColors) is { } error)
            throw new InvalidOperationException(error);
        lines.Add("# etherlight configuration");
        lines.Add("switch.etherlight.behavior=breath");
        lines.Add("switch.etherlight.brightness=100");
        lines.Add("switch.etherlight.mode=speed");
        lines.Add("switch.etherlight.mode.2.name=network");
        IEnumerable<(int Slot, int Id, string Code)> colors;
        if (deviceColors is not null)
        {
            colors = deviceColors.OrderBy(color => color.Slot)
                .Select(color => (color.Slot, color.Id, color.Code.ToLowerInvariant()));
        }
        else if (profile.EtherlightNetworkColors is not null)
        {
            colors = profile.EtherlightNetworkColors
                .Select((color, index) => (index + 1, color.Id, color.Code));
        }
        else
        {
            colors = [(1, 1, "0544ff"), (2, 0, "ffffff")];
        }
        foreach (var color in colors)
        {
            lines.Add($"switch.etherlight.mode.2.color.{color.Slot}.id={color.Id}");
            lines.Add($"switch.etherlight.mode.2.color.{color.Slot}.code={color.Code}");
        }
        lines.Add("switch.etherlight.mode.1.name=speed");
        lines.Add("switch.etherlight.mode.1.color.1.type=100GbE");
        lines.Add("switch.etherlight.mode.1.color.1.code=32ffd9");
        lines.Add("switch.etherlight.mode.1.color.2.type=10GbE");
        lines.Add("switch.etherlight.mode.1.color.2.code=ffffff");
        lines.Add("switch.etherlight.mode.1.color.3.type=2.5GbE");
        lines.Add("switch.etherlight.mode.1.color.3.code=0515ff");
        lines.Add("switch.etherlight.mode.1.color.4.type=GbE");
        lines.Add("switch.etherlight.mode.1.color.4.code=ffffff");
        lines.Add("switch.etherlight.mode.1.color.5.type=5GbE");
        lines.Add("switch.etherlight.mode.1.color.5.code=ff6305");
        lines.Add("switch.etherlight.mode.1.color.6.type=40GbE");
        lines.Add("switch.etherlight.mode.1.color.6.code=5305ff");
        lines.Add("switch.etherlight.mode.1.color.7.type=25GbE");
        lines.Add("switch.etherlight.mode.1.color.7.code=0572ff");
        lines.Add("switch.etherlight.mode.1.color.8.type=10M");
        lines.Add("switch.etherlight.mode.1.color.8.code=ffc105");
        lines.Add("switch.etherlight.mode.1.color.9.type=FE");
        lines.Add("switch.etherlight.mode.1.color.9.code=ffc105");
    }

    /// <summary>
    /// The separate "switchport" provision section. NOT captured on the wire:
    /// chapter 11 documents only the controller log line "rendering
    /// 'switchport'" and that it is delivered outside system_cfg. The line
    /// format below is modeled on the cfg style and is provisional until a
    /// fastapply exchange is captured (captured-not-derived).
    /// </summary>
    private static string? BuildSwitchportCfg(Device device, ProvisionContext ctx)
    {
        if (!string.Equals(device.ProvisionMode, ProvisionModes.Fastapply, StringComparison.OrdinalIgnoreCase)
            || ctx.PortOverrides.Count == 0)
            return null;

        var sb = new StringBuilder();
        sb.Append("# switchport\n");
        sb.Append("switchport.status=enabled\n");
        foreach (var port in ctx.PortOverrides.OrderBy(p => p.PortIdx))
        {
            if (RequiresLegacyEmitter(port))
                throw new InvalidOperationException(
                    $"Port {port.PortIdx} uses settings that require a legacy emitter or a named profile.");
            if (port.NativeVlanId is { } vlan)
                sb.Append(CultureInfo.InvariantCulture, $"switchport.port.{port.PortIdx}.native={vlan}\n");
            if (port.Profile is { } profileName)
                sb.Append(CultureInfo.InvariantCulture, $"switchport.port.{port.PortIdx}.profile={profileName}\n");
        }
        return sb.ToString();
    }

    private static string EnabledDisabled(bool value) => value ? "enabled" : "disabled";

    private static PortIntent ResolvePortIntent(
        DeviceModelProfile profile, ProvisionContext ctx, int portIdx)
    {
        var assignments = ctx.PortOverrides.Where(p => p.PortIdx == portIdx).Take(2).ToList();
        if (assignments.Count > 1)
            throw new InvalidOperationException($"Duplicate port override for port {portIdx}.");
        var perPort = assignments.SingleOrDefault();
        PortIntent? namedProfile = null;
        // Pre-profile fastapply rows carry native VLAN intent directly; legacy output requires the named profile.
        if (profile.Kind == DeviceModelKind.SwitchLegacy && perPort?.Profile is { } profileName
            && !ctx.PortProfiles.TryGetValue(profileName, out namedProfile))
            throw new InvalidOperationException($"Unknown port profile '{profileName}' for port {portIdx}.");
        if (perPort?.Profile is not null)
            ctx.PortProfiles.TryGetValue(perPort.Profile, out namedProfile);
        return PortIntent.Resolve(namedProfile, perPort);
    }

    private static void ValidateMirrorIntent(
        DeviceModelProfile profile, ProvisionContext ctx, int portIdx, PortIntent intent)
    {
        var opMode = intent.OpMode ?? "switch";
        if (opMode is not ("switch" or "mirror"))
            throw new InvalidOperationException($"Port {portIdx} has unsupported operation mode '{opMode}'.");
        if (opMode != "mirror")
        {
            if (intent.MirrorPort is not null)
                throw new InvalidOperationException($"Port {portIdx} has a mirror target but is not a mirror source.");
            return;
        }
        if (intent.Enabled == false)
            throw new InvalidOperationException($"Mirror source port {portIdx} cannot be disabled.");
        if ((intent.NativeVlanId ?? 1) != 1 || intent.TaggedVlanIds is { Count: > 0 }
            || intent.ExcludedVlanIds is { Count: > 0 })
            throw new InvalidOperationException($"Mirror source port {portIdx} cannot carry VLAN membership.");
        if (intent.MirrorPort is not { } target || target == portIdx
            || profile.Ports.All(port => port.Idx != target))
            throw new InvalidOperationException($"Mirror source port {portIdx} requires a distinct valid destination port.");
        var targetIntent = ResolvePortIntent(profile, ctx, target);
        if (targetIntent.OpMode == "mirror" || targetIntent.Enabled == false)
            throw new InvalidOperationException($"Mirror destination port {target} must be an enabled switch port.");
    }

    private static bool RequiresLegacyEmitter(PortIntent port) =>
        port.TaggedVlanIds is { Count: > 0 }
        || port.ExcludedVlanIds is { Count: > 0 }
        || port.OmitVlanMembership == true
        || port.PoeMode is not null
        || port.Enabled is not null
        || port.Autoneg is not null
        || port.SpeedMbps is not null
        || port.Duplex is not null
        || port.Isolation is not null
        || port.Keepalive is not null
        || port.StpPortMode is not null
        || port.LldpMedEnabled is not null
        || port.LldpMedTopologyNotify is not null
        || port.PortSecurity is not null
        || (port.OpMode is not null && port.OpMode != "switch")
        || port.MirrorPort is not null;

    // ------------------------------------------------------------------
    // Access point skeleton (U7-Pro-XG capture)
    // ------------------------------------------------------------------

    /// <summary>A VAP after index assignment (element/vwire first per radio,
    /// then user SSIDs - the assignment order the capture implies).</summary>
    private sealed record VapPlan(
        string DevName,
        string Ssid,
        string RadioPhy,
        string Band,
        string? Id,
        string Psk,
        string Usage,
        bool IsUser,
        bool IsVwire,
        bool ElementAdopt,
        bool BgaFilter,
        bool HideSsid);

    private static void EmitAccessPoint(List<string> lines, DeviceModelProfile profile, ProvisionContext ctx)
    {
        foreach (var wifi in ctx.WifiNetworks.Where(w => w.Enabled))
        {
            if (wifi.Security != WifiSecurity.Wpa2)
                throw new NotSupportedException(
                    $"SSID '{wifi.Ssid}': only WPA2-PSK is captured in the fixtures; " +
                    $"security mode {wifi.Security} has no captured line set.");
        }

        var vaps = PlanVaps(profile, ctx);

        // The ledbar block follows the users section with no comment header.
        lines.Add("ledbar.status=enabled");
        lines.Add("ledbar.persistent=true");
        lines.Add("ledbar.brightness=255");
        lines.Add("ledbar.active=3");

        lines.Add("# wlans (radio)");
        lines.Add("radio.status=enabled");
        lines.Add($"radio.countrycode={profile.CountryCode}");
        lines.Add("aaa.status=enabled");
        lines.Add("wireless.status=enabled");
        lines.Add("radio.outdoor=disabled");

        foreach (var radio in profile.Radios)
        {
            var r = radio.Idx;
            lines.Add($"radio.{r}.phyname={radio.PhyName}");
            lines.Add($"radio.{r}.ack.auto=disabled");
            lines.Add($"radio.{r}.acktimeout=64");
            lines.Add($"radio.{r}.ampdu.status=enabled");
            lines.Add($"radio.{r}.clksel=1");
            lines.Add($"radio.{r}.countrycode={profile.CountryCode}");
            lines.Add($"radio.{r}.cwm.enable=0");
            lines.Add($"radio.{r}.cwm.mode=0");
            lines.Add($"radio.{r}.forbiasauto=0");
            lines.Add($"radio.{r}.mode=master");
            lines.Add($"radio.{r}.rate.auto=enabled");
            lines.Add($"radio.{r}.rate.mcs=auto");
            lines.Add($"radio.{r}.rfscan=disabled");
            lines.Add($"radio.{r}.bcmc_l2_filter.status=enabled");
            lines.Add($"radio.{r}.bgscan.status=disabled");
            lines.Add($"radio.{r}.antenna.gain={radio.AntennaGain.ToString(CultureInfo.InvariantCulture)}");
            lines.Add($"radio.{r}.antenna=-1");
            lines.Add($"radio.{r}.txpower_mode=auto");
            lines.Add($"radio.{r}.txpower=auto");
            // 6 GHz radio carries freq=0 instead of channel=auto (captured).
            lines.Add(radio.EmitFreqZero ? $"radio.{r}.freq=0" : $"radio.{r}.channel=auto");
            lines.Add($"radio.{r}.ieee_mode={radio.IeeeMode}");
            if (radio.Blklst is not null)
                lines.Add($"radio.{r}.blklst={radio.Blklst}");
            if (radio.AcsDfs)
                lines.Add($"radio.{r}.acsdfs=disabled");
            lines.Add($"radio.{r}.green_ap=0");
            lines.Add($"radio.{r}.hard_noisefloor.status=disabled");

            // Virtual interfaces (user SSIDs and vwire uplinks; the element
            // VAP is the radio's own devname). Indices follow plan order
            // (vwire before user, captured radio.2: virtual.1=vwire2,
            // virtual.2=ath6), but non-vwire virtuals are emitted before the
            // devname/status lines and vwire virtuals after them (captured
            // radio.1/2/3 tails).
            var radioVirtuals = vaps
                .Where(v => v.RadioPhy == radio.PhyName && v.DevName != radio.DevName)
                .OrderByDescending(v => v.IsVwire)
                .ToList();
            foreach (var vap in radioVirtuals.Where(v => !v.IsVwire))
                EmitVirtual(radioVirtuals.IndexOf(vap) + 1, vap);

            lines.Add($"radio.{r}.devname={radio.DevName}");
            lines.Add($"radio.{r}.status=enabled");

            foreach (var vap in radioVirtuals.Where(v => v.IsVwire))
                EmitVirtual(radioVirtuals.IndexOf(vap) + 1, vap);

            void EmitVirtual(int virtualIdx, VapPlan vap)
            {
                lines.Add($"radio.{r}.virtual.{virtualIdx}.devname={vap.DevName}");
                lines.Add($"radio.{r}.virtual.{virtualIdx}.status=enabled");
                lines.Add($"radio.{r}.virtual.{virtualIdx}.mode=master");
            }
        }

        // Emission order is per radio: that radio's user SSIDs first, then
        // its mesh VAPs in plan order. Block indices keep plan order
        // (captured U7-Pro-XG: aaa.6, 1, 7, 2, 3, 4, 5). Bridge ports and
        // netconf entries follow the same order.
        var emitOrder = profile.Radios.SelectMany(radio => vaps
                .Select((_, i) => i)
                .Where(i => vaps[i].RadioPhy == radio.PhyName)
                .OrderByDescending(i => vaps[i].IsUser))
            .ToList();
        foreach (var n in emitOrder)
        {
            var vap = vaps[n];
            EmitAaa(lines, n + 1, vap, ctx);
            EmitWireless(lines, n + 1, vap);
            // iapp_key is emitted after the wireless block in the capture and
            // only on user SSIDs; the value is scrubbed (captured-not-derived).
            if (vap.IsUser && ctx.IappKeysBySsid.TryGetValue(vap.Ssid, out var iappKey))
                lines.Add($"aaa.{n + 1}.iapp_key={iappKey}");
        }

        var downlink = vaps.FirstOrDefault(v => v.IsVwire && v.Usage == "downlink");
        if (downlink is not null)
        {
            var meshPsk = ctx.MeshVaps.FirstOrDefault(m => m.DevName == downlink.DevName)?.MeshPsk ?? "";
            lines.Add("# mesh");
            lines.Add("mesh.status=enabled");
            lines.Add("mesh.version=3");
            lines.Add($"mesh.essid={downlink.Ssid}");
            lines.Add($"mesh.psk={meshPsk}");
        }

        lines.Add("# bandsteering");
        lines.Add("bandsteering.status=disabled");
        lines.Add("# stamgr");
        lines.Add("stamgr.status=disabled");
        lines.Add("# connectivity");
        lines.Add("connectivity.status=enabled");
        lines.Add("connectivity.uplink_eth=eth0");
        lines.Add("connectivity.uplink_bridge=br0");
        lines.Add("# vlan");
        lines.Add("vlan.status=disabled");

        lines.Add("# bridge");
        lines.Add("bridge.status=enabled");
        lines.Add("bridge.1.devname=br0");
        lines.Add("bridge.1.fd=1");
        lines.Add("bridge.1.stp.status=disabled");
        lines.Add("bridge.1.port.1.devname=eth0");
        // Port index is the VAP's plan index + 1 (eth0 is port.1), not a
        // sequential counter in emission order (captured: port.7=ath5 first).
        foreach (var n in emitOrder)
            lines.Add($"bridge.1.port.{n + 2}.devname={vaps[n].DevName}");

        lines.Add("# mark");
        lines.Add("mark.1.name=guest");
        lines.Add("mark.1.bits=2");
        lines.Add("mark.1.shift=30");
        lines.Add("mark.1.location=skb");
        lines.Add("mark.2.name=vapid");
        lines.Add("mark.2.bits=5");
        lines.Add("mark.2.shift=11");
        lines.Add("mark.2.location=ubnt");
        lines.Add("mark.3.name=associd");
        lines.Add("mark.3.bits=11");
        lines.Add("mark.3.shift=0");
        lines.Add("mark.3.location=ubnt");
        lines.Add("# qos");
        lines.Add("qos.status=disabled");
        // Captured comment has no space after '#'.
        lines.Add("#bonding");
        lines.Add("bonding.status=disabled");

        lines.Add("# netconf");
        lines.Add("netconf.status=enabled");
        EmitNetconfEntry(lines, 1, "br0", promisc: false, up: true);
        EmitNetconfEntry(lines, 2, "eth0", promisc: true, up: true);
        // Same indexing rule as bridge ports: plan index + 2 (br0/eth0 are 1/2).
        foreach (var n in emitOrder)
            EmitNetconfEntry(lines, n + 3, vaps[n].DevName, promisc: true, up: false);

        lines.Add("# mac acl");
        lines.Add("macacl.status=disabled");
        EmitDhcpcRouteResolv(lines, "br0");
        lines.Add("# ebtables");
        lines.Add("ebtables.status=disabled");
        lines.Add("# iptables");
        lines.Add("iptables.status=disabled");
        lines.Add("ip6tables.status=disabled");
        lines.Add("# redirector");
        lines.Add("redirector.status=disabled");
        lines.Add("# ipset");
        lines.Add("ipset.status=disabled");
        lines.Add("# dnsmasq");
        lines.Add("dnsmasq.status=disabled");

        EmitSyslogSshdNtp(lines, ctx, profile);

        lines.Add("# switch");
        lines.Add("switch.status=disabled");
        lines.Add("switch.vlan.status=disabled");
        lines.Add("switch.jumboframes=disabled");
        lines.Add("switch.dot1x.status=disabled");
        foreach (var port in profile.Ports)
        {
            lines.Add($"switch.port.{port.Idx}.name={port.Name}");
            lines.Add($"switch.port.{port.Idx}.opmode=switch");
        }

        lines.Add("# DPI Fingerprint");
        lines.Add("# misc");
    }

    private static List<VapPlan> PlanVaps(DeviceModelProfile profile, ProvisionContext ctx)
    {
        var vaps = new List<VapPlan>();

        // Pass 1: element (element_adopt) and vwire VAPs, per radio in radio
        // order. Pass 2: user SSIDs. This reproduces the capture's index
        // assignment (wireless.1..5 element/vwire, 6..7 user SSIDs).
        foreach (var radio in profile.Radios)
        {
            var element = ctx.MeshVaps.FirstOrDefault(m => m.ElementAdopt && m.RadioPhy == radio.PhyName);
            if (element is not null)
            {
                vaps.Add(new VapPlan(
                    element.DevName, element.Ssid, radio.PhyName, radio.Band,
                    element.Id ?? "1", element.Psk, element.Usage,
                    IsUser: false, IsVwire: false, ElementAdopt: true, element.BgaFilter, element.HideSsid));
            }

            var vwire = ctx.MeshVaps.FirstOrDefault(m => !m.ElementAdopt && m.RadioPhy == radio.PhyName);
            if (vwire is not null)
            {
                vaps.Add(new VapPlan(
                    vwire.DevName, vwire.Ssid, radio.PhyName, radio.Band,
                    vwire.Id, vwire.Psk, vwire.Usage,
                    IsUser: false, IsVwire: true, ElementAdopt: false, vwire.BgaFilter, vwire.HideSsid));
            }
        }

        // User VAP devname allocation: the capture's first user VAP is ath5 on
        // a 3-radio AP. The rule (2 * radioCount - 1) is captured-not-derived.
        var nextAthIndex = profile.Radios.Count * 2 - 1;
        foreach (var radio in profile.Radios)
        {
            foreach (var wifi in ctx.WifiNetworks.Where(w => w.Enabled && BroadcastsOn(w, radio.Band)))
            {
                // The id line is the SSID's own id (wlanconf id; the same on
                // every radio it broadcasts on, captured id=2 on both ath5/6).
                vaps.Add(new VapPlan(
                    $"ath{nextAthIndex++}", wifi.Ssid, radio.PhyName, radio.Band,
                    wifi.Id.ToString(CultureInfo.InvariantCulture), wifi.Passphrase ?? "", "user",
                    IsUser: true, IsVwire: false, ElementAdopt: false, BgaFilter: true, HideSsid: false));
            }
        }

        return vaps;
    }

    private static bool BroadcastsOn(WifiNetwork wifi, string band)
    {
        if (string.IsNullOrWhiteSpace(wifi.Bands))
            return true;
        return wifi.Bands.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(band, StringComparer.OrdinalIgnoreCase);
    }

    private static void EmitAaa(List<string> lines, int n, VapPlan vap, ProvisionContext ctx)
    {
        lines.Add($"aaa.{n}.pmf.status=disabled");
        lines.Add($"aaa.{n}.pmf.mode=0");
        lines.Add($"aaa.{n}.ft.status=disabled");
        lines.Add($"aaa.{n}.country_beacon=disabled");
        lines.Add($"aaa.{n}.11k.status=disabled");
        lines.Add($"aaa.{n}.br.devname=br0");
        lines.Add($"aaa.{n}.devname={vap.DevName}");
        lines.Add($"aaa.{n}.driver=madwifi");
        lines.Add($"aaa.{n}.ssid={vap.Ssid}");
        lines.Add($"aaa.{n}.status=enabled");
        lines.Add($"aaa.{n}.verbose=2");
        lines.Add($"aaa.{n}.wpa=2");
        lines.Add($"aaa.{n}.eapol_version=2");
        lines.Add($"aaa.{n}.wpa.group_rekey={(vap.IsUser ? "3600" : "0")}");
        lines.Add($"aaa.{n}.p2p=disabled");
        lines.Add($"aaa.{n}.p2p_cross_connect=disabled");
        lines.Add($"aaa.{n}.proxy_arp=disabled");
        lines.Add($"aaa.{n}.is_guest=false");
        lines.Add($"aaa.{n}.tdls_prohibit=disabled");
        lines.Add($"aaa.{n}.bss_transition=enabled");
        if (vap.Id is not null)
            lines.Add($"aaa.{n}.id={vap.Id}");

        // The wpa3/sae block is captured on 6 GHz VAPs only; those use
        // wpa.key.1.mgmt=SAE, all others WPA-PSK.
        if (vap.Band == "6g")
        {
            lines.Add($"aaa.{n}.wpa3.support=enabled");
            lines.Add($"aaa.{n}.wpa3.transition=disabled");
            lines.Add($"aaa.{n}.wpa3.ft.status=disabled");
            lines.Add($"aaa.{n}.sae.psk.1.psk={vap.Psk}");
            lines.Add($"aaa.{n}.sae.psk.1.mac=ff:ff:ff:ff:ff:ff");
            lines.Add($"aaa.{n}.wpa.key.1.mgmt=SAE");
        }
        else
        {
            lines.Add($"aaa.{n}.wpa.key.1.mgmt=WPA-PSK");
        }

        lines.Add($"aaa.{n}.wpa.psk={vap.Psk}");
        lines.Add($"aaa.{n}.wpa.1.pairwise=CCMP");
        lines.Add($"aaa.{n}.pmf.cipher=AES-128-CMAC");
        lines.Add($"aaa.{n}.radius.macacl.status=disabled");
        lines.Add($"aaa.{n}.hide_ssid={(vap.HideSsid ? "true" : "false")}");
    }

    private static void EmitWireless(List<string> lines, int n, VapPlan vap)
    {
        var on2G = vap.Band == "2g";
        lines.Add($"wireless.{n}.mode=master");
        lines.Add($"wireless.{n}.devname={vap.DevName}");
        if (vap.Id is not null)
            lines.Add($"wireless.{n}.id={vap.Id}");
        lines.Add($"wireless.{n}.status=enabled");
        lines.Add($"wireless.{n}.authmode=1");
        lines.Add($"wireless.{n}.l2_isolation=disabled");
        lines.Add($"wireless.{n}.is_guest=false");
        lines.Add($"wireless.{n}.security=none");
        lines.Add($"wireless.{n}.addmtikie=disabled");
        lines.Add($"wireless.{n}.ssid={vap.Ssid}");
        lines.Add($"wireless.{n}.hide_ssid={(vap.HideSsid ? "true" : "false")}");
        lines.Add($"wireless.{n}.mac_acl.status=enabled");
        lines.Add($"wireless.{n}.mac_acl.policy=deny");
        lines.Add($"wireless.{n}.wmm=enabled");
        lines.Add($"wireless.{n}.uapsd=disabled");
        lines.Add($"wireless.{n}.parent={vap.RadioPhy}");
        lines.Add($"wireless.{n}.puren=0");
        lines.Add($"wireless.{n}.pureg={(on2G ? "0" : "1")}");
        lines.Add($"wireless.{n}.usage={vap.Usage}");
        lines.Add($"wireless.{n}.wds={(vap.IsVwire ? "enabled" : "disabled")}");
        lines.Add($"wireless.{n}.mcast.enhance=0");
        lines.Add($"wireless.{n}.multicast.inspect=false");
        lines.Add($"wireless.{n}.autowds=disabled");
        lines.Add($"wireless.{n}.vport=disabled");
        lines.Add($"wireless.{n}.vwire={(vap.IsVwire ? "enabled" : "disabled")}");
        lines.Add($"wireless.{n}.schedule_enabled=disabled");
        lines.Add($"wireless.{n}.no2ghz_oui=disabled");
        lines.Add($"wireless.{n}.element_adopt={(vap.ElementAdopt ? "enabled" : "disabled")}");
        lines.Add($"wireless.{n}.mcastrate=auto");
        lines.Add($"wireless.{n}.bga_filter={(vap.BgaFilter ? "enabled" : "disabled")}");
        // vwire VAPs carry no dtim line at all (captured wireless.3/5).
        // 2.4 GHz VAPs carry dtim_period=1 plus the minrate block; 5/6 GHz
        // dtim_period=3.
        if (!vap.IsVwire && on2G)
        {
            lines.Add($"wireless.{n}.dtim_period=1");
            lines.Add($"wireless.{n}.minrate_data=1000");
            lines.Add($"wireless.{n}.beacon_rate=1000");
            lines.Add($"wireless.{n}.mgmt_rate=1000");
            lines.Add($"wireless.{n}.minrate_cck_rates.status=true");
        }
        else if (!vap.IsVwire)
        {
            lines.Add($"wireless.{n}.dtim_period=3");
        }
    }
}
