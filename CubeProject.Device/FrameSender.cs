using CubeProject.Device.Transport;

namespace CubeProject.Device;

/// <summary>
/// Streams the newest frame to the device from a background loop, so slow USB never blocks the UI.
/// Frames submitted while one is in flight replace each other; only the latest is sent.
/// </summary>
public sealed class FrameSender(Func<IFrameTransport> createTransport) : IDisposable
{
    private const int KeepAliveMs     = 1000; // resend static frames: restores re-powered LEDs, notices unplugging
    private const int RetryMs         = 200;
    private const int FailuresToWarn  = 2;

    private readonly object        _lock   = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly SemaphoreSlim _gate   = new(1, 1); // serialises connect/disconnect
    private readonly byte[]        _latest = new byte[FrameSerializer.BufferSize];

    private IFrameTransport?         _transport;
    private CancellationTokenSource? _cts;
    private Task                     _loop = Task.CompletedTask;
    private volatile int             _brightness = 10;

    /// <summary>Raised on a background thread: status text, and whether the port is open.</summary>
    public event Action<string, bool>? StatusChanged;

    /// <summary>Percentage applied to every channel before sending, 0–100.</summary>
    public int Brightness
    {
        get => _brightness;
        set { _brightness = Math.Clamp(value, 0, 100); Wake(); }
    }

    /// <summary>Copies the frame and returns immediately. Remembered even while disconnected.</summary>
    public void Submit(ReadOnlySpan<byte> rgb)
    {
        lock (_lock) rgb.CopyTo(_latest);
        Wake();
    }

    public async Task ConnectAsync(string endpoint)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopAsync().ConfigureAwait(false);
            var transport = createTransport();
            try { await transport.ConnectAsync(endpoint).ConfigureAwait(false); }
            catch (Exception e)
            {
                transport.Dispose();
                StatusChanged?.Invoke($"Couldn't open {endpoint}: {e.Message}", false);
                return;
            }
            _transport = transport;
            _cts       = new CancellationTokenSource();
            StatusChanged?.Invoke($"{endpoint} open, waiting for reply", true);
            var ct = _cts.Token;
            _loop = Task.Run(() => RunAsync(transport, endpoint, ct));
        }
        finally { _gate.Release(); }
    }

    /// <summary>Turns the LEDs off, then closes the port.</summary>
    public async Task DisconnectAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopAsync().ConfigureAwait(false);
            StatusChanged?.Invoke("Not connected", false);
        }
        finally { _gate.Release(); }
    }

    private async Task StopAsync()
    {
        if (_transport is not { } transport) return;
        _cts!.Cancel();
        await _loop.ConfigureAwait(false);
        if (transport.IsConnected)
            await transport.SendFrameAsync(new byte[FrameSerializer.BufferSize]).ConfigureAwait(false);
        transport.Dispose();
        _cts.Dispose();
        _transport = null;
    }

    private async Task RunAsync(IFrameTransport transport, string endpoint, CancellationToken ct)
    {
        var buffer   = new byte[FrameSerializer.BufferSize];
        int failures = 0;
        bool? healthy = null; // null until the first verdict, so each status is reported once

        try
        {
            while (true)
            {
                Fill(buffer);
                if (await transport.SendFrameAsync(buffer, ct).ConfigureAwait(false))
                {
                    failures = 0;
                    if (healthy != true) StatusChanged?.Invoke($"Connected to {endpoint}", true);
                    healthy = true;
                    await _signal.WaitAsync(KeepAliveMs, ct).ConfigureAwait(false);
                    continue;
                }

                if (!transport.IsConnected)
                {
                    StatusChanged?.Invoke($"Lost {endpoint}", false);
                    return;
                }
                if (++failures >= FailuresToWarn && healthy != false)
                {
                    healthy = false;
                    StatusChanged?.Invoke($"No reply on {endpoint}. Is cube_firmware flashed?", true);
                }
                await Task.Delay(RetryMs, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Fill(byte[] buffer)
    {
        int brightness = _brightness;
        lock (_lock)
            for (int i = 0; i < buffer.Length; i++)
                buffer[i] = (byte)((_latest[i] * brightness + 50) / 100);
    }

    private void Wake()
    {
        try { _signal.Release(); }
        catch (SemaphoreFullException) { } // a wake-up is already pending
    }

    /// <summary>Best effort: gives the LEDs a moment to go dark without hanging app exit.</summary>
    public void Dispose()
    {
        try { Task.Run(DisconnectAsync).Wait(2500); } catch (AggregateException) { }
    }
}
