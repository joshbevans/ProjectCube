namespace CubeProject.Device.Transport;

public interface IFrameTransport : IDisposable
{
    bool IsConnected { get; }

    /// <summary>
    /// Connect to the device.
    /// For serial: endpoint is a COM port name, e.g. "COM3".
    /// For Wi-Fi:  endpoint is "host:port", e.g. "192.168.1.50:7777".
    /// </summary>
    Task ConnectAsync(string endpoint, CancellationToken ct = default);

    void Disconnect();

    /// <summary>
    /// Send one full frame (4096 LEDs) to the device.
    /// Returns false if the device NAK'd or timed out.
    /// </summary>
    Task<bool> SendFrameAsync(ReadOnlyMemory<byte> rgbData, CancellationToken ct = default);
}
