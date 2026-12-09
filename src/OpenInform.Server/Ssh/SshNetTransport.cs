namespace OpenInform.Server.Ssh;

public sealed class SshNetTransport : ISshTransport
{
    private readonly SshTransportOptions _options;
    private readonly ISshClientFactory _clientFactory;
    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationTokenRegistration _lifetimeRegistration;
    private ISshClient? _client;
    private SshNetShellSession? _activeShell;
    private bool _disposed;
    private int _disposeStarted;

    public SshNetTransport(SshTransportOptions options)
        : this(options, new SshNetClientFactory())
    {
    }

    internal SshNetTransport(SshTransportOptions options, ISshClientFactory clientFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clientFactory);
        options.Validate();
        _options = options;
        _clientFactory = clientFactory;
        _lifetime.CancelAfter(options.MaximumLifetime);
        _lifetimeRegistration = _lifetime.Token.Register(Expire);
    }

    public async Task<SshCommandResult> ExecuteAsync(
        string command,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ThrowIfDisposed();
        using var timeout = CreateOperationTimeout(_options.CommandTimeout, cancellationToken);
        await _operationLock.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var client = await GetConnectedClientAsync(timeout.Token).ConfigureAwait(false);
            return await client.ExecuteAsync(command, _options.CommandTimeout, timeout.Token)
                .ConfigureAwait(false);
        }
        finally
        {
            _operationLock.Release();
        }
    }

    public async Task<ISshShellSession> OpenShellAsync(
        SshTerminalDimensions dimensions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        ThrowIfDisposed();
        using var timeout = CreateOperationTimeout(_options.ConnectionTimeout, cancellationToken);
        await _operationLock.WaitAsync(timeout.Token).ConfigureAwait(false);
        var lockTransferredToSession = false;
        try
        {
            ThrowIfDisposed();
            var client = await GetConnectedClientAsync(timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            var openTask = Task.Run(() => client.OpenShell(dimensions), CancellationToken.None);
            ISshShellStream stream;
            try
            {
                stream = await openTask.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch
            {
                client.Disconnect();
                _ = openTask.ContinueWith(
                    DisposeLateShell,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                throw;
            }

            var session = new SshNetShellSession(stream, this);
            _activeShell = session;
            lockTransferredToSession = true;
            if (timeout.Token.IsCancellationRequested)
            {
                await session.DisposeAsync().ConfigureAwait(false);
                timeout.Token.ThrowIfCancellationRequested();
            }

            return session;
        }
        catch
        {
            if (!lockTransferredToSession)
            {
                _operationLock.Release();
            }

            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        _disposed = true;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        _lifetimeRegistration.Dispose();
        if (_activeShell is { } shell)
        {
            await shell.DisposeAsync().ConfigureAwait(false);
        }

        await _operationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _client?.Dispose();
            _client = null;
        }
        finally
        {
            _operationLock.Release();
        }

        _operationLock.Dispose();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    private CancellationTokenSource CreateOperationTimeout(
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        timeout.CancelAfter(duration);
        return timeout;
    }

    private async Task<ISshClient> GetConnectedClientAsync(CancellationToken cancellationToken)
    {
        if (_client is { IsConnected: true } connectedClient)
        {
            return connectedClient;
        }

        _client?.Dispose();
        _client = null;
        var client = _clientFactory.Create(
            _options,
            (publicKey, algorithm) => string.Equals(
                algorithm,
                _options.HostKeyAlgorithm,
                StringComparison.Ordinal)
                && _options.HostKeyFingerprint.Matches(publicKey.Span));
        try
        {
            using var connectionTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectionTimeout.CancelAfter(_options.ConnectionTimeout);
            await client.ConnectAsync(connectionTimeout.Token)
                .WaitAsync(connectionTimeout.Token)
                .ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
            throw;
        }

        _client = client;
        return client;
    }

    private void Expire()
    {
        try
        {
            _client?.Disconnect();
        }
        finally
        {
            _activeShell?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private void ReleaseShell(SshNetShellSession session)
    {
        if (!ReferenceEquals(_activeShell, session))
        {
            return;
        }

        _activeShell = null;
        _operationLock.Release();
    }

    private static void DisposeLateShell(Task<ISshShellStream> openTask)
    {
        if (openTask.Status == TaskStatus.RanToCompletion)
        {
            openTask.Result.Dispose();
        }
        else
        {
            _ = openTask.Exception;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private sealed class SshNetShellSession(
        ISshShellStream shell,
        SshNetTransport owner) : ISshShellSession
    {
        private ISshShellStream? _shell = shell;

        public Stream Stream => GetShell().Stream;

        public void Resize(SshTerminalDimensions dimensions)
        {
            ArgumentNullException.ThrowIfNull(dimensions);
            GetShell().Resize(dimensions);
        }

        public ValueTask DisposeAsync()
        {
            var shell = Interlocked.Exchange(ref _shell, null);
            if (shell is null)
            {
                return ValueTask.CompletedTask;
            }

            try
            {
                shell.Dispose();
            }
            finally
            {
                owner.ReleaseShell(this);
            }

            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }

        private ISshShellStream GetShell() =>
            _shell ?? throw new ObjectDisposedException(nameof(SshNetShellSession));
    }
}
