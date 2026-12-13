using System.IO.Ports;

namespace CubeProject.Device.Transport;

/// <summary>
/// Sends frames to the Teensy over USB serial.
/// Protocol: [0xAB][0xCD] + 4096×RGB bytes → Teensy replies [0x01] ACK or [0xFF] NAK.
/// </summary>
public sealed class SerialFrameTransport : IFrameTransport
{
    private const int FrameBytes  = 4096 * 3;       // 12,288
    private const int BaudRate    = 115200;          // ignored by USB serial, but required by SerialPort
    private const int ReadTimeout = 2000;            // ms to wait for ACK

    private static readonly byte[] SyncHeader = [0xAB, 0xCD];

    private SerialPort? _port;

    public bool IsConnected => _port?.IsOpen == true;

    public Task ConnectAsync(string endpoint, CancellationToken ct = default)
    {
        Disconnect();
        _port = new SerialPort(endpoint, BaudRate)
        {
            ReadTimeout  = ReadTimeout,
            WriteTimeout = ReadTimeout,
        };
        _port.Open();
        return Task.CompletedTask;
    }

    public void Disconnect()
    {
        _port?.Close();
        _port?.Dispose();
        _port = null;
    }

    /// <param name="rgbData">Exactly 12,288 bytes: R,G,B for LED 0 through LED 4095.</param>
    public async Task<bool> SendFrameAsync(ReadOnlyMemory<byte> rgbData, CancellationToken ct = default)
    {
        if (_port is null || !_port.IsOpen) return false;
        if (rgbData.Length != FrameBytes)
            throw new ArgumentException($"Expected {FrameBytes} bytes, got {rgbData.Length}.", nameof(rgbData));

        try
        {
            var stream = _port.BaseStream;

            // Send sync header + pixel data in one write to minimise USB packet overhead
            var packet = new byte[2 + FrameBytes];
            SyncHeader.CopyTo(packet, 0);
            rgbData.CopyTo(packet.AsMemory(2));
            await stream.WriteAsync(packet, ct);
            await stream.FlushAsync(ct);

            // Wait for ACK byte from Teensy
            var ack = new byte[1];
            int read = await stream.ReadAsync(ack.AsMemory(0, 1), ct)
                                   .AsTask()
                                   .WaitAsync(TimeSpan.FromMilliseconds(ReadTimeout), ct);
            return read == 1 && ack[0] == 0x01;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    public void Dispose() => Disconnect();
}
