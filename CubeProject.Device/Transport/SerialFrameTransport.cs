using System.IO.Ports;

namespace CubeProject.Device.Transport;

/// <summary>
/// Sends frames to the Teensy over USB serial.
/// Protocol: [0xAB][0xCD] + 4096×RGB bytes → Teensy replies [0x01] ACK or [0xFF] NAK.
/// </summary>
public sealed class SerialFrameTransport : IFrameTransport
{
    private const int FrameBytes = 4096 * 3;        // 12,288
    private const int BaudRate   = 115200;          // ignored by USB serial, but required by SerialPort
    private const int TimeoutMs  = 1500;            // must exceed the firmware's 1 s partial-frame timeout

    private readonly byte[] _packet = new byte[2 + FrameBytes];
    private SerialPort? _port;

    public SerialFrameTransport()
    {
        _packet[0] = 0xAB;
        _packet[1] = 0xCD;
    }

    public static string[] GetPortNames() =>
        SerialPort.GetPortNames().Distinct().OrderBy(p => p.Length).ThenBy(p => p).ToArray();

    public bool IsConnected => _port?.IsOpen == true;

    public Task ConnectAsync(string endpoint, CancellationToken ct = default) => Task.Run(() =>
    {
        Disconnect();
        var port = new SerialPort(endpoint, BaudRate)
        {
            ReadTimeout  = TimeoutMs,
            WriteTimeout = TimeoutMs,
            DtrEnable    = true,
        };
        try { port.Open(); }
        catch { port.Dispose(); throw; }
        _port = port;
    }, ct);

    public void Disconnect()
    {
        var port = _port;
        _port = null;
        // Closing a port whose USB device has vanished can throw.
        try { port?.Dispose(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <param name="rgbData">Exactly 12,288 bytes: R,G,B for LED 0 through LED 4095.</param>
    /// <remarks>
    /// Blocking I/O on a worker thread is deliberate: SerialPort only honours its timeouts on the
    /// synchronous calls, and an abandoned ReadAsync would swallow the next frame's ACK.
    /// </remarks>
    public Task<bool> SendFrameAsync(ReadOnlyMemory<byte> rgbData, CancellationToken ct = default)
    {
        if (rgbData.Length != FrameBytes)
            throw new ArgumentException($"Expected {FrameBytes} bytes, got {rgbData.Length}.", nameof(rgbData));

        return Task.Run(() =>
        {
            var port = _port;
            if (port is null) return false;
            try
            {
                rgbData.Span.CopyTo(_packet.AsSpan(2));
                port.DiscardInBuffer(); // drop stale replies left by an earlier failed frame
                port.Write(_packet, 0, _packet.Length);
                return port.ReadByte() == 0x01;
            }
            catch (TimeoutException) { return false; }
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                Disconnect(); // unplugged: IsConnected must go false so callers stop sending
                return false;
            }
        }, ct);
    }

    public void Dispose() => Disconnect();
}
