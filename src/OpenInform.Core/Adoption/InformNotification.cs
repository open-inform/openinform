using System.Text;
using System.Text.Json;

namespace OpenInform.Core.Adoption;

/// <summary>
/// A notification embedded in an inform body (inform_as_notif=true), the
/// channel devices use to report firmware-upgrade progress and other events
/// (docs/firmware-upgrades.md). Captured shapes on the 2026-09-21 live
/// upgrade: notif_reason "event" carries a JSON object payload
/// (up_type/up_stage/reason/curl_rc/http_rc), "trace" carries a base64 JSON
/// string, "cmd-provision" carries a quoted empty string.
/// </summary>
public sealed record InformNotification(string Reason)
{
    /// <summary>event payload: "UpgradeReady", "UpgradeError", ...</summary>
    public string? UpType { get; init; }

    /// <summary>event payload: "FWDownloading", "FWCheckOK", ...</summary>
    public string? UpStage { get; init; }

    /// <summary>event payload on up_type=UpgradeError: "FirmwareDownloadFailed", ...</summary>
    public string? FailureReason { get; init; }

    public int? CurlRc { get; init; }

    public int? HttpRc { get; init; }

    /// <summary>trace payload, decoded from base64 JSON; null on other reasons.</summary>
    public string? TraceJson { get; init; }

    /// <summary>
    /// Reads the notification out of a parsed inform body, or returns null
    /// when the inform carries none.
    /// </summary>
    public static InformNotification? Parse(JsonElement inform)
    {
        if (!inform.TryGetProperty("inform_as_notif", out var flag)
            || flag.ValueKind != JsonValueKind.True
            || !inform.TryGetProperty("notif_reason", out var reason)
            || reason.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var notification = new InformNotification(reason.GetString()!);

        if (!inform.TryGetProperty("notif_payload", out var payload))
            return notification;

        if (payload.ValueKind == JsonValueKind.Object)
        {
            notification = notification with
            {
                UpType = GetString(payload, "up_type"),
                UpStage = GetString(payload, "up_stage"),
                FailureReason = GetString(payload, "reason"),
                CurlRc = GetInt(payload, "curl_rc"),
                HttpRc = GetInt(payload, "http_rc"),
            };
        }
        else if (payload.ValueKind == JsonValueKind.String && notification.Reason == "trace")
        {
            // The payload string is itself JSON-quoted; the captured trace
            // payloads are base64 JSON inside that string.
            var text = payload.GetString();
            if (text is { Length: > 0 })
            {
                try
                {
                    notification = notification with
                    {
                        TraceJson = Encoding.UTF8.GetString(Convert.FromBase64String(text)),
                    };
                }
                catch (FormatException)
                {
                    // Not base64: keep the raw reason only.
                }
            }
        }

        return notification;
    }

    private static string? GetString(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
    }

    private static int? GetInt(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt32()
            : null;
    }
}
