using System.Text.Json;

namespace OpenInform.Core.Adoption;

/// <summary>
/// Serializes an <see cref="InformDecision"/> to the response JSON the device
/// expects ({"_type":...}, docs/protocol/06-config-push.md), matching
/// OBJECT_MAPPER.writeValueAsBytes on the real controller. Transport-agnostic.
/// </summary>
public static class InformResponseSerializer
{
    public static byte[] Serialize(InformDecision decision)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            switch (decision)
            {
                case InformDecision.Noop noop:
                    writer.WriteString("_type", "noop");
                    writer.WriteNumber("interval", noop.Interval);
                    break;

                case InformDecision.SetParam setParam:
                    writer.WriteString("_type", "setparam");
                    writer.WriteString("cfgversion", setParam.CfgVersion);
                    if (setParam.CfgTimeout is { } cfgTimeout)
                        writer.WriteNumber("cfgtimeout", cfgTimeout);
                    if (setParam.SystemCfgJson is not null)
                    {
                        writer.WritePropertyName("system_cfg");
                        writer.WriteRawValue(setParam.SystemCfgJson);
                    }
                    if (setParam.SwitchportCfgJson is not null)
                    {
                        writer.WritePropertyName("switchport");
                        writer.WriteRawValue(setParam.SwitchportCfgJson);
                    }
                    writer.WriteString("mgmt_cfg", setParam.MgmtCfg);
                    break;

                case InformDecision.SetDefault:
                    writer.WriteString("_type", "setdefault");
                    break;

                case InformDecision.Upgrade upgrade:
                    writer.WriteString("_type", "upgrade");
                    writer.WriteString("version", upgrade.Version);
                    writer.WriteString("url", upgrade.Url);
                    if (upgrade.Md5Sum is not null)
                        writer.WriteString("md5sum", upgrade.Md5Sum);
                    if (upgrade.Sha256Sum is not null)
                        writer.WriteString("sha256sum", upgrade.Sha256Sum);
                    break;

                case InformDecision.Reject reject:
                    throw new ArgumentException(
                        $"Reject decisions have no body (HTTP {reject.HttpStatus})", nameof(decision));

                default:
                    throw new ArgumentException($"Unknown decision type {decision.GetType().Name}", nameof(decision));
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }
}
