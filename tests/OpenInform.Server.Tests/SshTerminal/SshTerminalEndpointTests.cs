using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System.Text;
using System.Text.Json;

namespace OpenInform.Server.Tests.SshTerminal;

public sealed class SshTerminalEndpointTests
{
    [Fact]
    public async Task Grant_RequiresStepUpAndBoundedReason()
    {
        await using var host = await SshTerminalTestHost.StartAsync();
        using var anonymous = ((TestServer)host.Host.Services.GetRequiredService<IServer>()).CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(
            "/api/devices/00:11:22:33:44:55/ssh/grants", new { reason = "recovery" })).StatusCode);
        using var client = host.Client(stepUp: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(
            "/api/devices/00:11:22:33:44:55/ssh/grants", new { reason = "recovery" })).StatusCode);
        using var admin = host.Client();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(
            "/api/devices/00:11:22:33:44:55/ssh/grants", new { reason = new string('x', 257) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(
            "/api/devices/00:11:22:33:44:55/ssh/grants", new { reason = "line\nbreak" })).StatusCode);
    }

    [Fact]
    public async Task Grant_ReturnsOnlyTicketAndExpiryWithoutConnectionSecrets()
    {
        await using var host = await SshTerminalTestHost.StartAsync();
        using var client = host.Client();
        var response = await client.PostAsJsonAsync("/api/devices/00:11:22:33:44:55/ssh/grants", new { reason = "recovery" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, document.RootElement.EnumerateObject().Count());
        Assert.Equal(43, document.RootElement.GetProperty("ticket").GetString()!.Length);
        Assert.True(document.RootElement.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);
        Assert.DoesNotContain("fake-private-key", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, host.Broker.OpenCount);
    }

    [Fact]
    public async Task Terminal_RejectsCrossOriginWithoutCallingBrokerOrConsumingGrant()
    {
        await using var host = await SshTerminalTestHost.StartAsync();
        var ticket = await GrantAsync(host);
        using (var socket = host.WebSocket(origin: "https://attacker.example.test"))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => socket.ConnectAsync(TerminalUri(ticket), CancellationToken.None));
        }
        Assert.Equal(0, host.Broker.OpenCount);
        using var valid = host.WebSocket();
        await valid.ConnectAsync(TerminalUri(ticket), CancellationToken.None);
        Assert.Equal(WebSocketState.Open, valid.State);
    }

    [Fact]
    public async Task Terminal_BindsTicketToUserAndConsumesItEvenWhenConnectionFails()
    {
        await using var host = await SshTerminalTestHost.StartAsync();
        var ticket = await GrantAsync(host);
        using (var wrongUser = host.WebSocket(user: 2))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => wrongUser.ConnectAsync(TerminalUri(ticket), CancellationToken.None));
        }
        ticket = await GrantAsync(host);
        host.Broker.FailOpen = true;
        using (var socket = host.WebSocket())
        {
            await socket.ConnectAsync(TerminalUri(ticket), CancellationToken.None);
            var message = await ReceiveTextAsync(socket);
            Assert.Equal("connection-failed", JsonDocument.Parse(message).RootElement.GetProperty("error").GetString());
        }
        using (var replay = host.WebSocket())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => replay.ConnectAsync(TerminalUri(ticket), CancellationToken.None));
        }
        var audit = await host.AuditAsync("connection-failed");
        Assert.NotNull(audit);
        Assert.Equal("connection-failed", audit.Outcome);
        Assert.Equal("user-1", audit.Username);
        Assert.Equal("Terminal test device", audit.DeviceIdentity);
        Assert.Equal("001122334455", audit.DeviceMAC);
        Assert.Equal(OpenInform.Server.Ssh.SshHostKeyFingerprint.FromPublicKey(new byte[32]).Value, audit.HostKeySha256Fingerprint);
        Assert.Equal("recovery", audit.Reason);
        Assert.DoesNotContain("fake-private-key", audit.FailureReason ?? "");
    }

    [Fact]
    public async Task Terminal_RejectsOversizedInputAndDoesNotAuditTerminalContents()
    {
        await using var host = await SshTerminalTestHost.StartAsync();
        using var socket = host.WebSocket();
        await socket.ConnectAsync(TerminalUri(await GrantAsync(host)), CancellationToken.None);
        var secretInput = "terminal-input-that-must-not-be-persisted"u8.ToArray();
        await socket.SendAsync(secretInput, WebSocketMessageType.Binary, true, CancellationToken.None);
        var echoed = new byte[secretInput.Length];
        await socket.ReceiveAsync(echoed, CancellationToken.None);
        Assert.Equal(secretInput, echoed);
        await socket.SendAsync(new byte[16 * 1024 + 1], WebSocketMessageType.Binary, true, CancellationToken.None);
        Assert.Equal("protocol-error", JsonDocument.Parse(await ReceiveTextAsync(socket)).RootElement.GetProperty("error").GetString());
        var audit = await host.AuditAsync("protocol-error");
        Assert.NotNull(audit);
        Assert.Equal("protocol-error", audit.Outcome);
        Assert.DoesNotContain(Encoding.UTF8.GetString(secretInput), JsonSerializer.Serialize(audit));
    }

    [Fact]
    public async Task Terminal_EnforcesIdleAndAbsoluteTimeouts()
    {
        await using var host = await SshTerminalTestHost.StartAsync(options =>
        {
            options.IdleTimeout = TimeSpan.FromMilliseconds(60);
            options.AbsoluteTimeout = TimeSpan.FromSeconds(5);
        });
        using (var socket = host.WebSocket())
        {
            await socket.ConnectAsync(TerminalUri(await GrantAsync(host)), CancellationToken.None);
            Assert.Equal("idle-timeout", JsonDocument.Parse(await ReceiveTextAsync(socket)).RootElement.GetProperty("error").GetString());
        }
        Assert.Equal("idle-timeout", (await host.AuditAsync("idle-timeout")).Outcome);

        await using var absoluteHost = await SshTerminalTestHost.StartAsync(options =>
        {
            options.IdleTimeout = TimeSpan.FromSeconds(5);
            options.AbsoluteTimeout = TimeSpan.FromMilliseconds(60);
        });
        using var second = absoluteHost.WebSocket();
        await second.ConnectAsync(TerminalUri(await GrantAsync(absoluteHost)), CancellationToken.None);
        Assert.Equal("session-timeout", JsonDocument.Parse(await ReceiveTextAsync(second)).RootElement.GetProperty("error").GetString());
        Assert.Equal("session-timeout", (await absoluteHost.AuditAsync("session-timeout")).Outcome);
    }

    [Fact]
    public async Task Terminal_EnforcesConcurrentSessionLimit()
    {
        await using var host = await SshTerminalTestHost.StartAsync(options =>
        {
            options.MaximumSessions = 1;
            options.MaximumSessionsPerUserAndDevice = 1;
        });
        using var first = host.WebSocket();
        await first.ConnectAsync(TerminalUri(await GrantAsync(host)), CancellationToken.None);
        using var second = host.WebSocket();
        await second.ConnectAsync(TerminalUri(await GrantAsync(host)), CancellationToken.None);
        Assert.Equal("session-limit", JsonDocument.Parse(await ReceiveTextAsync(second)).RootElement.GetProperty("error").GetString());
        Assert.Equal(1, host.Broker.OpenCount);
    }

    [Fact]
    public async Task Grants_ExpireAndDisabledModeDoesNotExposeTheFeature()
    {
        await using var disabled = await SshTerminalTestHost.StartAsync(options => options.Enabled = false);
        using (var client = disabled.Client())
        {
            var response = await client.PostAsJsonAsync(
                "/api/devices/00:11:22:33:44:55/ssh/grants", new { reason = "recovery" });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        await using var host = await SshTerminalTestHost.StartAsync(options =>
            options.GrantLifetime = TimeSpan.FromMilliseconds(20));
        var ticket = await GrantAsync(host);
        await Task.Delay(80);
        using var socket = host.WebSocket();
        await Assert.ThrowsAsync<InvalidOperationException>(() => socket.ConnectAsync(TerminalUri(ticket), CancellationToken.None));
        Assert.Equal(0, host.Broker.OpenCount);
    }

    [Fact]
    public async Task Terminal_ForwardsResizeAndCloseWithoutRecordingControlContent()
    {
        await using var host = await SshTerminalTestHost.StartAsync();
        using var socket = host.WebSocket();
        await socket.ConnectAsync(TerminalUri(await GrantAsync(host)), CancellationToken.None);
        await socket.SendAsync("""{"type":"resize","columns":120,"rows":40,"widthPixels":960,"heightPixels":640}"""u8.ToArray(),
            WebSocketMessageType.Text, true, CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (host.Broker.LastShell?.Dimensions is null)
            await Task.Delay(10, timeout.Token);
        Assert.Equal(120u, host.Broker.LastShell.Dimensions.Columns);
        Assert.Equal(40u, host.Broker.LastShell.Dimensions.Rows);
        await socket.SendAsync("""{"type":"close"}"""u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
        var buffer = new byte[128];
        var result = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        Assert.Equal("closed", (await host.AuditAsync("closed")).Outcome);
    }

    private static async Task<string> GrantAsync(SshTerminalTestHost host)
    {
        using var client = host.Client();
        var response = await client.PostAsJsonAsync("/api/devices/00:11:22:33:44:55/ssh/grants", new { reason = "recovery" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticket").GetString()!;
    }

    private static Uri TerminalUri(string ticket) => new($"wss://localhost/api/ssh/terminal?ticket={ticket}");

    private static async Task<string> ReceiveTextAsync(SshTerminalTestHost.TerminalTestWebSocket socket)
    {
        var buffer = new byte[1024];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.Equal(WebSocketMessageType.Text, result.MessageType);
        return Encoding.UTF8.GetString(buffer, 0, result.Count);
    }
}
