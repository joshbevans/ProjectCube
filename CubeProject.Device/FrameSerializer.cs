using CubeProject.Core.Models;

namespace CubeProject.Device;

/// <summary>
/// Converts a CubeFrame to the flat 12,288-byte RGB buffer the Teensy expects.
/// LED ordering: index = x + y*16 + z*256  (matches CubeFrame.Index).
/// Strip assignment: strip N carries LEDs N*512 … N*512+511.
/// </summary>
public static class FrameSerializer
{
    public const int BufferSize = CubeFrame.VoxelCount * 3; // 12,288

    private static readonly byte[] _buf = new byte[BufferSize];

    /// <summary>
    /// Serialises the frame into the shared internal buffer.
    /// Not thread-safe — call only from the UI/send thread.
    /// </summary>
    public static ReadOnlyMemory<byte> Serialize(CubeFrame frame)
    {
        int idx = 0;
        for (int z = 0; z < CubeFrame.Size; z++)
        for (int y = 0; y < CubeFrame.Size; y++)
        for (int x = 0; x < CubeFrame.Size; x++)
        {
            var c = frame[x, y, z];
            _buf[idx++] = c.R;
            _buf[idx++] = c.G;
            _buf[idx++] = c.B;
        }
        return _buf.AsMemory(0, BufferSize);
    }
}
