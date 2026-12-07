using System.Text.Json;
using OpenInform.Core.Adoption;

namespace OpenInform.Core.Tests;

/// <summary>
/// InformNotification parsing against the exact payload shapes captured on
/// the 2026-09-21 live upgrade: event objects for upgrade progress, a quoted
/// base64 string for trace, a quoted empty string for cmd-provision.
/// </summary>
public class InformNotificationTests
{
    private static InformNotification? Parse(string informJson)
    {
        using var doc = JsonDocument.Parse(informJson);
        return InformNotification.Parse(doc.RootElement);
    }

    [Fact]
    public void NoNotifFields_ReturnsNull()
    {
        Assert.Null(Parse("""{"cfgversion":"924b1180760c0a1c"}"""));
        Assert.Null(Parse("""{"inform_as_notif":false,"notif_reason":"event"}"""));
    }

    [Fact]
    public void FwDownloading_EventObject()
    {
        var notif = Parse("""
            {"inform_as_notif":true,"notif_reason":"event",
             "notif_payload":{"up_type":"UpgradeReady","up_stage":"FWDownloading"}}
            """);
        Assert.NotNull(notif);
        Assert.Equal("event", notif.Reason);
        Assert.Equal("UpgradeReady", notif.UpType);
        Assert.Equal("FWDownloading", notif.UpStage);
        Assert.Null(notif.FailureReason);
    }

    [Fact]
    public void FwCheckOk_EventObject()
    {
        var notif = Parse("""
            {"inform_as_notif":true,"notif_reason":"event",
             "notif_payload":{"up_type":"UpgradeReady","up_stage":"FWCheckOK"}}
            """);
        Assert.NotNull(notif);
        Assert.Equal("FWCheckOK", notif.UpStage);
    }

    [Fact]
    public void UpgradeError_CarriesReasonAndCurlCodes()
    {
        var notif = Parse("""
            {"inform_as_notif":true,"notif_reason":"event",
             "notif_payload":{"up_type":"UpgradeError","reason":"FirmwareDownloadFailed","curl_rc":28674,"http_rc":28674}}
            """);
        Assert.NotNull(notif);
        Assert.Equal("UpgradeError", notif.UpType);
        Assert.Equal("FirmwareDownloadFailed", notif.FailureReason);
        Assert.Equal(28674, notif.CurlRc);
        Assert.Equal(28674, notif.HttpRc);
    }

    [Fact]
    public void Trace_PayloadIsBase64Json()
    {
        // The literal payload captured when the device booted after flashing.
        var notif = Parse("""
            {"inform_as_notif":true,"notif_reason":"trace",
             "notif_payload":"eyJuYW1lc3BhY2UiOiAidW5pZmk6bmV0d29yazpmaXJtd2FyZTpldmVudCIsICJ0eXBlIjogImJvb3RlZCIsICJyZWJvb3RfcmVhc29uIjogImZ3dXBncmFkZSJ9"}
            """);
        Assert.NotNull(notif);
        Assert.Equal("trace", notif.Reason);
        Assert.NotNull(notif.TraceJson);
        using var trace = JsonDocument.Parse(notif.TraceJson);
        Assert.Equal("booted", trace.RootElement.GetProperty("type").GetString());
        Assert.Equal("fwupgrade", trace.RootElement.GetProperty("reboot_reason").GetString());
    }

    [Fact]
    public void CmdProvision_QuotedEmptyStringPayload()
    {
        var notif = Parse("""
            {"inform_as_notif":true,"notif_reason":"cmd-provision","notif_payload":"\"\""}
            """);
        Assert.NotNull(notif);
        Assert.Equal("cmd-provision", notif.Reason);
        Assert.Null(notif.UpType);
        Assert.Null(notif.TraceJson);
    }
}
