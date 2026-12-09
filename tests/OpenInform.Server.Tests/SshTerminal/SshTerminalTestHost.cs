using System.Net.WebSockets;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Endpoints;
using OpenInform.Server.Services.SshTerminal;
using OpenInform.Server.Ssh;
using OpenInform.SshBroker;

namespace OpenInform.Server.Tests.SshTerminal;

internal sealed class SshTerminalTestHost : IAsyncDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"openinform-terminal-{Guid.NewGuid():N}.db");

    private SshTerminalTestHost(IHost host, string databasePath)
    {
        Host = host;
        _databasePath = databasePath;
        Broker = (FakeTerminalBroker)host.Services.GetRequiredService<ISshTerminalBroker>();
    }

    public IHost Host { get; }
    public FakeTerminalBroker Broker { get; }

    public static async Task<SshTerminalTestHost> StartAsync(Action<SshTerminalOptions>? configure = null)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"openinform-terminal-{Guid.NewGuid():N}.db");
        var host = await new HostBuilder().ConfigureWebHost(web => web.UseTestServer()
            .ConfigureServices(services =>
            {
                services.AddRouting();
                services.AddLogging();
                services.AddAuthentication("TerminalTest").AddScheme<AuthenticationSchemeOptions, TerminalAuthenticationHandler>(
                    "TerminalTest", _ => { });
                services.AddAuthorization(options => options.AddPolicy(SshTerminalIdentity.StepUpPolicy, policy =>
                    policy.RequireAuthenticatedUser().RequireRole(ControllerUserRoles.SecurityAdmin).RequireClaim("step_up", "true")));
                services.AddDbContext<OpenInformSqliteDbContext>(options => options.UseSqlite($"Data Source={databasePath}"));
                services.AddScoped<OpenInformDbContext>(provider => provider.GetRequiredService<OpenInformSqliteDbContext>());
                services.AddSshTerminal(new ConfigurationBuilder().Build());
                services.RemoveAll<ISshTerminalBroker>();
                services.AddSingleton<ISshTerminalBroker, FakeTerminalBroker>();
                services.AddSingleton<global::OpenInform.Server.Ssh.IDeviceSshConnections, FakeDeviceConnections>();
                services.TryAddSingleton(TimeProvider.System);
                services.Configure<SshTerminalOptions>(options => options.Enabled = true);
                if (configure is not null)
                    services.Configure(configure);
            })
            .Configure(app =>
            {
                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();
                app.UseWebSockets();
                app.UseEndpoints(endpoints => endpoints.MapSshTerminalEndpoints());
            })).StartAsync();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            await db.Database.MigrateAsync();
            db.ControllerUsers.Add(new ControllerUser
            {
                Username = "user-1",
                PasswordHash = "test-only",
                Role = ControllerUserRoles.SecurityAdmin,
                CreatedAt = DateTime.UtcNow,
            });
            db.Devices.Add(new Device
            {
                MAC = "001122334455",
                Name = "Terminal test device",
                Site = new Site { Name = "Terminal test site" },
            });
            await db.SaveChangesAsync();
        }
        return new(host, databasePath);
    }

    public HttpClient Client(int user = 1, bool stepUp = true)
    {
        var client = ((TestServer)Host.Services.GetRequiredService<IServer>()).CreateClient();
        client.BaseAddress = new("https://localhost");
        client.DefaultRequestHeaders.Add("X-Test-User", user.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Step-Up", stepUp ? "true" : "false");
        return client;
    }

    public TerminalTestWebSocket WebSocket(int user = 1, string origin = "https://localhost")
    {
        var socket = ((TestServer)Host.Services.GetRequiredService<IServer>()).CreateWebSocketClient();
        socket.ConfigureRequest = request =>
        {
            request.Headers["X-Test-User"] = user.ToString();
            request.Headers["X-Test-Step-Up"] = "true";
            request.Headers["Origin"] = origin;
        };
        return new(socket);
    }

    public sealed class TerminalTestWebSocket(WebSocketClient client) : IDisposable
    {
        private WebSocket? _socket;
        public WebSocketState State => _socket?.State ?? WebSocketState.None;
        public async Task ConnectAsync(Uri uri, CancellationToken cancellationToken) =>
            _socket = await client.ConnectAsync(uri, cancellationToken);
        public ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            _socket!.ReceiveAsync(buffer, cancellationToken);
        public ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType type, bool endOfMessage, CancellationToken cancellationToken) =>
            _socket!.SendAsync(buffer, type, endOfMessage, cancellationToken);
        public void Dispose() => _socket?.Dispose();
    }

    public async Task<SshSessionAudit> AuditAsync(string expectedOutcome)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            await using var scope = Host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenInformDbContext>();
            var audit = await db.SshSessionAudits.AsNoTracking().SingleOrDefaultAsync(timeout.Token);
            if (audit?.Outcome == expectedOutcome)
                return audit;
            await Task.Delay(10, timeout.Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Host.StopAsync();
        Host.Dispose();
        if (File.Exists(_databasePath))
            File.Delete(_databasePath);
    }

    public sealed class FakeTerminalBroker : ISshTerminalBroker
    {
        public bool FailOpen { get; set; }
        public int OpenCount { get; private set; }
        public SshTransportOptions? LastOptions { get; private set; }
        public FakeShell? LastShell { get; private set; }

        public Task<ISshBrokerShellSession> OpenShellAsync(
            SshTransportOptions options, SshTerminalDimensions dimensions, CancellationToken cancellationToken)
        {
            OpenCount++;
            LastOptions = options;
            if (FailOpen)
                throw new IOException("fake sensitive connection detail");
            LastShell = new();
            return Task.FromResult<ISshBrokerShellSession>(LastShell);
        }
    }

    public sealed class FakeShell : ISshBrokerShellSession
    {
        private readonly TestShellStream _stream = new();
        public Stream Stream => _stream;
        public List<byte[]> Input { get; } = [];
        public SshTerminalDimensions? Dimensions { get; private set; }
        public ValueTask WriteInputAsync(ReadOnlyMemory<byte> input, CancellationToken cancellationToken = default)
        {
            Input.Add(input.ToArray());
            return _stream.WriteAsync(input, cancellationToken);
        }
        public void Resize(SshTerminalDimensions dimensions) => Dimensions = dimensions;
        public ValueTask CloseAsync(CancellationToken cancellationToken = default)
        {
            _stream.Complete();
            return ValueTask.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            _stream.Complete();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeDeviceConnections : global::OpenInform.Server.Ssh.IDeviceSshConnections
    {
        public Task<ISshTransport> ConnectAsync(int deviceId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DeviceSshCredential> GetRequiredCredentialAsync(int deviceId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<SshTransportOptions> GetConnectionOptionsAsync(int deviceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SshTransportOptions
            {
                Host = "fixed-device.example.test",
                Username = "openinform",
                PrivateKeyPem = "fake-private-key-must-not-be-persisted",
                HostKeyAlgorithm = "ssh-ed25519",
                HostKeyFingerprint = SshHostKeyFingerprint.FromPublicKey(new byte[32]),
            });
    }

    private sealed class TerminalAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-User", out var id))
                return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, id.ToString()),
                new Claim(ClaimTypes.Name, $"user-{id}"),
                new Claim(ClaimTypes.Role, ControllerUserRoles.SecurityAdmin),
                new Claim("step_up", Request.Headers["X-Test-Step-Up"].ToString()),
            };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "TerminalTest"));
            return Task.FromResult(AuthenticateResult.Success(new(principal, "TerminalTest")));
        }
    }
}

internal sealed class TestShellStream : Stream
{
    private readonly Channel<byte[]> _data = Channel.CreateBounded<byte[]>(64);
    private byte[]? _current;
    private int _offset;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public void Complete() => _data.Writer.TryComplete();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_current is null)
        {
            if (!await _data.Reader.WaitToReadAsync(cancellationToken) || !_data.Reader.TryRead(out _current))
                return 0;
        }
        var count = Math.Min(buffer.Length, _current.Length - _offset);
        _current.AsMemory(_offset, count).CopyTo(buffer);
        _offset += count;
        if (_offset == _current.Length)
        {
            _current = null;
            _offset = 0;
        }
        return count;
    }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        await _data.Writer.WriteAsync(buffer.ToArray(), cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
