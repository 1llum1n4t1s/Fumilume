using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Fumilume.Services;

internal sealed class SingleInstanceCoordinator : IDisposable
{
    private readonly FileStream? _lease;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _handlerGate = new();
    private readonly Queue<IReadOnlyList<string>> _pendingArguments = new();
    private Action<IReadOnlyList<string>>? _argumentsHandler;
    private bool _disposed;

    private static readonly TimeSpan ListenRetryDelay = TimeSpan.FromMilliseconds(200);

    private readonly Func<string, NamedPipeServerStream> _createServer;

    private SingleInstanceCoordinator(
        FileStream? lease, string pipeName, Func<string, NamedPipeServerStream> createServer)
    {
        _lease = lease;
        _pipeName = pipeName;
        _createServer = createServer;
        ResumeAccepting();
    }

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private CancellationTokenSource? _accepting;

    internal async Task StopAcceptingAsync()
    {
        if (_disposed)
        {
            return;
        }

        _accepting?.Cancel();
        await Listening.WaitAsync(StopTimeout).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    internal void StopAccepting()
    {
        if (_disposed)
        {
            return;
        }

        _accepting?.Cancel();
        Task.WaitAny([Listening], StopTimeout);
    }

    internal void ResumeAccepting()
    {
        if (!IsPrimary || _disposed || _accepting is { IsCancellationRequested: false })
        {
            return;
        }

        _accepting?.Dispose();
        _accepting = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        var accepting = _accepting.Token;
        var stopping = _stopping.Token;
        var previous = Listening;
        Listening = Task.Run(async () =>
        {
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await ListenAsync(accepting, stopping);
        });
    }

    public bool IsPrimary => _lease is not null;

    internal Task Listening { get; private set; } = Task.CompletedTask;

    internal Func<NamedPipeClientStream, int, CancellationToken, Task> Connect { get; set; }
        = static (pipe, timeout, token) => pipe.ConnectAsync(timeout, token);

    public static SingleInstanceCoordinator Create(
        string instanceName = "Fumilume",
        string? lockDirectory = null)
        => Create(instanceName, lockDirectory, CreateServer);

    internal static SingleInstanceCoordinator Create(
        string instanceName,
        string? lockDirectory,
        Func<string, NamedPipeServerStream> createServer)
    {
        var directory = Path.GetFullPath(lockDirectory ?? AppStoragePaths.Directory);
        Directory.CreateDirectory(directory);
        var lockPath = Path.Combine(directory, $"{instanceName}.instance.lock");

        FileStream? lease;
        try
        {
            lease = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                OperatingSystem.IsWindows() ? FileOptions.DeleteOnClose : FileOptions.None);
        }
        catch (IOException)
        {
            lease = null;
        }

        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lockPath)))[..24];
        return new SingleInstanceCoordinator(lease, $"Kagayoi.Fumilume.{identity}", createServer);
    }

    private static NamedPipeServerStream CreateServer(string pipeName)
        => new(
            pipeName,
            PipeDirection.In,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    public void SetArgumentsHandler(Action<IReadOnlyList<string>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        IReadOnlyList<string>[] pending;
        lock (_handlerGate)
        {
            _argumentsHandler = handler;
            pending = [.. _pendingArguments];
            _pendingArguments.Clear();
        }

        foreach (var arguments in pending)
        {
            handler(arguments);
        }
    }

    public async Task<bool> ForwardArgumentsAsync(
        IEnumerable<string> arguments,
        CancellationToken cancellationToken = default,
        int connectionTimeoutMilliseconds = 3000)
    {
        if (IsPrimary)
        {
            return false;
        }

        try
        {
            await using var pipe = new NamedPipeClientStream(
                ".",
                _pipeName,
                PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await Connect(pipe, connectionTimeoutMilliseconds, cancellationToken);

            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true);
            foreach (var argument in arguments)
            {
                var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(argument));
                await writer.WriteLineAsync(encoded.AsMemory(), cancellationToken);
            }

            await writer.FlushAsync(cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException
                                       or OperationCanceledException)
        {
            AppLogger.For<SingleInstanceCoordinator>().Warn("起動引数を既存の Fumilume へ転送できませんでした。", ex);
            return false;
        }
    }

    private async Task ListenAsync(CancellationToken accepting, CancellationToken stopping)
    {
        var failing = false;
        while (!accepting.IsCancellationRequested)
        {
            try
            {
                await using var pipe = _createServer(_pipeName);
                await pipe.WaitForConnectionAsync(accepting);

                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                var encoded = await reader.ReadToEndAsync(stopping);
                DispatchArguments(DecodeArguments(encoded));
                failing = false;
            }
            catch (OperationCanceledException) when (accepting.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                if (!failing)
                {
                    AppLogger.For<SingleInstanceCoordinator>().Warn("後続起動の引数を受信できませんでした。", ex);
                }

                failing = true;
                await Task.Delay(ListenRetryDelay, accepting).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private static IReadOnlyList<string> DecodeArguments(string payload)
        => payload.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line)))
            .ToArray();

    private void DispatchArguments(IReadOnlyList<string> arguments)
    {
        Action<IReadOnlyList<string>>? handler;
        lock (_handlerGate)
        {
            handler = _argumentsHandler;
            if (handler is null)
            {
                _pendingArguments.Enqueue(arguments);
                return;
            }
        }

        handler(arguments);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopping.Cancel();
        _lease?.Dispose();
        _stopping.Dispose();
    }
}
