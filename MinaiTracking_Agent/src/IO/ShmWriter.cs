using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;

namespace MinaiAgent.IO;

/// <summary>
/// Shared-memory file read by the Forge mod (MappedByteBuffer). Layout, big-endian:
///   [0]     uint8   write_lock  (1 = agent is writing, 0 = safe to read)
///   [1]     uint8   state_seq   (increments on every state write, wraps at 255)
///   [2]     uint8   commands    bitmask — see Cmd*
///   [3]     uint8   flags       bit0 = locked, bit1 = focused
///   [4-7]   float32 cam_left_speed
///   [8-11]  float32 cam_right_speed
///   [12-15] uint32  frame_size  (0 = no frame)
///   [16-19] uint32  frame_seq
///   [20-23] float32 lock_progress     (soldier-pose hold 0…1 while not focused)
///   [24-27] float32 defocus_progress  (hands-up hold 0…1 while focused)
///   [28-63] reserved
///   [64..]  JPEG bytes
/// </summary>
public sealed class ShmWriter : IDisposable
{
    public const byte CmdFwd = 0x01, CmdBack = 0x02, CmdCamL = 0x04, CmdCamR = 0x08, CmdRmb = 0x10;
    public const int Size = 64 + 2 * 1024 * 1024;
    const int Header = 64;

    readonly MemoryMappedFile _mmf;
    readonly MemoryMappedViewAccessor _view;
    readonly byte[] _scratch = new byte[28];
    byte _seq;
    uint _frameSeq;

    public static string FilePath =>
        Path.Combine(Environment.GetEnvironmentVariable("TEMP") ?? AppContext.BaseDirectory, "minai_shared.bin");

    public ShmWriter()
    {
        // the mod opens the same file read-write, so it must stay shareable
        var fs = new FileStream(FilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        fs.SetLength(Size);
        _mmf  = MemoryMappedFile.CreateFromFile(fs, null, Size, MemoryMappedFileAccess.ReadWrite,
                                                HandleInheritability.None, leaveOpen: false);
        _view = _mmf.CreateViewAccessor(0, Size);
    }

    public void WriteState(byte commands, bool locked, bool focused, float camLeft, float camRight,
                           float lockProgress, float defocusProgress)
    {
        _view.Write(0, (byte)1);
        _seq++;
        _view.Write(1, _seq);
        _view.Write(2, commands);
        _view.Write(3, (byte)((locked ? 1 : 0) | (focused ? 2 : 0)));
        WriteFloat(4, camLeft);
        WriteFloat(8, camRight);
        WriteFloat(20, lockProgress);
        WriteFloat(24, defocusProgress);
        _view.Write(0, (byte)0);
    }

    public void WriteFrame(byte[] jpeg)
    {
        int size = Math.Min(jpeg.Length, Size - Header);
        WriteUInt(12, (uint)size);
        _view.WriteArray(Header, jpeg, 0, size);
        WriteUInt(16, ++_frameSeq);
    }

    void WriteFloat(long pos, float v)
    {
        BinaryPrimitives.WriteSingleBigEndian(_scratch, v);
        _view.WriteArray(pos, _scratch, 0, 4);
    }

    void WriteUInt(long pos, uint v)
    {
        BinaryPrimitives.WriteUInt32BigEndian(_scratch, v);
        _view.WriteArray(pos, _scratch, 0, 4);
    }

    public void Dispose()
    {
        try { _view.Write(0, (byte)0); WriteUInt(12, 0); } catch { }
        _view.Dispose();
        _mmf.Dispose();
    }
}
