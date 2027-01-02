using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiscImageStudio.Burning;

/// <summary>A single-recorder, read-only measurement session on its owning COM thread.</summary>
public sealed class OpticalTimingSession : IDisposable
{
    private readonly IMmcCommandTransport _commands;
    private readonly NativeTransport? _direct;
    private readonly object? _recorder;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly byte[] _read = [0xA8, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0];
    private bool _trayLocked;
    private bool _speedChanged;
    private bool _disposed;
    public Action<string, string>? CleanupWarning { get; set; }

    private OpticalTimingSession(OpticalBurnDevice drive)
    {
        _direct = NativeTransport.TryOpen(drive.VolumePaths);
        if (_direct is not null)
        {
            _commands = _direct;
            return;
        }

        _recorder = ImapiCom.CreateRecorder(drive.Id);
        try { _commands = new ImapiMmcCommandTransport(_recorder); }
        catch
        {
            ImapiCom.ReleaseComObject(_recorder);
            throw;
        }
    }

    public string Transport => _direct is null ? "IMAPI2" : "SPTI";

    public static Task<T> RunAsync<T>(OpticalBurnDevice drive, Func<OpticalTimingSession, T> action,
        CancellationToken token) => ImapiCom.RunOnStaThread(() =>
    {
        token.ThrowIfCancellationRequested();
        using var session = new OpticalTimingSession(drive);
        return action(session);
    });

    public void LockTray()
    {
        try
        {
            Send([0x1E, 0, 0, 0, 1, 0], 0);
            _trayLocked = true;
        }
        catch (NotSupportedException) { }
    }

    public uint ReadCapacity()
    {
        byte[] data = Send([0x25, 0, 0, 0, 0, 0, 0, 0, 0, 0], 8);
        uint last = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (last == uint.MaxValue || BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)) != 2048)
            throw new IOException("Unexpected optical sector capacity or block size.");
        return last + 1;
    }

    public void SetReadSpeed(int kbps)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)kbps, ushort.MaxValue);
        byte[] command = [0xBB, 0, 0, 0, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(command.AsSpan(2), (ushort)kbps);
        Send(command, 0);
        _speedChanged = true;
    }

    public byte[] ReadData(uint sector) => ReadCore(sector, false);

    public void FlushReadCache(uint sector)
    {
        byte[] command = [0xA8, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(command.AsSpan(2), sector);
        Send(command, 0);
    }

    public (double CompletedSeconds, double DurationSeconds) ReadTimed(uint sector, bool forceUnitAccess)
    {
        double began = _clock.Elapsed.TotalSeconds;
        ReadCore(sector, forceUnitAccess);
        double completed = _clock.Elapsed.TotalSeconds;
        return (completed, completed - began);
    }

    private byte[] ReadCore(uint sector, bool forceUnitAccess)
    {
        _read[1] = forceUnitAccess ? (byte)8 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(_read.AsSpan(2), sector);
        return Send(_read, 2048);
    }

    private byte[] Send(byte[] cdb, int length)
    {
        MmcCommandResult result = _commands.Execute(cdb, length, 10);
        if (_direct is not null ? result.HResult != 0 : result.HResult < 0)
        {
            int format = result.Sense.Length > 0 ? result.Sense[0] & 0x7F : 0;
            int key = format switch
            {
                0x70 or 0x71 when result.Sense.Length >= 3 => result.Sense[2] & 0x0F,
                0x72 or 0x73 when result.Sense.Length >= 2 => result.Sense[1] & 0x0F,
                _ => -1,
            };
            string details = $"{Transport}: MMC 0x{cdb[0]:X2}, status 0x{result.HResult:X8}, sense {Convert.ToHexString(result.Sense)}.";
            if (key == 5) throw new NotSupportedException(details);
            throw new IOException(details);
        }
        if (result.Data.Length != length) throw new IOException($"MMC 0x{cdb[0]:X2}: short SCSI transfer.");
        return result.Data;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        void Attempt(string key, Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or NotSupportedException or COMException)
            {
                CleanupWarning?.Invoke(key, ex.Message);
            }
        }

        try
        {
            // MMC 0xffff releases the measurement speed limit.
            if (_speedChanged) Attempt("SpeedResetFailed", () => SetReadSpeed(ushort.MaxValue));
            if (_trayLocked) Attempt("UnlockFailed", () => Send([0x1E, 0, 0, 0, 0, 0], 0));
        }
        finally
        {
            _direct?.Dispose();
            if (_recorder is not null) ImapiCom.ReleaseComObject(_recorder);
        }
    }

    private sealed class NativeTransport(SafeFileHandle handle) : IMmcCommandTransport, IDisposable
    {
        // IOCTL access bits require both read and write access even for data-in commands.
        private const uint ScsiPassThroughDirect = 0x4D014;
        private readonly AlignedMmcWriteBuffer _buffer = new(4096, new(0, 4096));

        internal static NativeTransport? TryOpen(IReadOnlyList<string> volumes)
        {
            foreach (string volume in volumes)
            {
                if (volume.Length < 2 || !char.IsAsciiLetter(volume[0]) || volume[1] != ':') continue;
                SafeFileHandle handle = CreateFileW(@"\\.\" + volume[..2], 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    handle.Dispose();
                    continue;
                }
                var candidate = new NativeTransport(handle);
                try
                {
                    MmcCommandResult result = candidate.Execute([0x12, 0, 0, 0, 36, 0], 36, 3);
                    if (result.HResult == 0 && result.Data.Length >= 5 && (result.Data[0] & 31) == 5)
                        return candidate;
                }
                catch (IOException) { }
                candidate.Dispose();
            }
            return null;
        }

        public MmcCommandResult Execute(byte[] cdb, int allocationLength, uint timeoutSeconds)
        {
            if (cdb.Length is < 6 or > 16 || allocationLength is < 0 or > 4096)
                throw new ArgumentOutOfRangeException(nameof(cdb));
            var packet = new Packet
            {
                Command = new ScsiDirect
                {
                    Length = checked((ushort)Marshal.SizeOf<ScsiDirect>()),
                    CommandLength = (byte)cdb.Length,
                    SenseLength = 32,
                    Direction = allocationLength == 0 ? (byte)2 : (byte)1,
                    TransferLength = (uint)allocationLength,
                    Timeout = timeoutSeconds,
                    Buffer = allocationLength == 0 ? IntPtr.Zero : _buffer.Pointer,
                    SenseOffset = (uint)Marshal.OffsetOf<Packet>(nameof(Packet.Sense)),
                },
            };
            cdb.AsSpan().CopyTo(packet.Command.Bytes);
            int size = Marshal.SizeOf<Packet>();
            if (!DeviceIoControl(handle, ScsiPassThroughDirect, ref packet, size, ref packet, size, out _, IntPtr.Zero))
                throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
            ReadOnlySpan<byte> sense = packet.Sense;
            if (packet.Command.Status != 0) return new(packet.Command.Status, sense.ToArray(), []);
            int count = checked((int)packet.Command.TransferLength);
            if (count > allocationLength) throw new IOException("Invalid SPTI transfer length.");
            byte[] data = new byte[count];
            if (count > 0) Marshal.Copy(_buffer.Pointer, data, 0, count);
            return new(0, [], data);
        }

        public void Dispose()
        {
            _buffer.Dispose();
            handle.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Packet
    {
        internal ScsiDirect Command;
        internal SenseBytes Sense;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScsiDirect
    {
        internal ushort Length;
        internal byte Status, Path, Target, Lun, CommandLength, SenseLength, Direction;
        internal uint TransferLength, Timeout;
        internal IntPtr Buffer;
        internal uint SenseOffset;
        internal CommandBytes Bytes;
    }

    [InlineArray(16)]
    private struct CommandBytes { private byte _first; }

    [InlineArray(32)]
    private struct SenseBytes { private byte _first; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref Packet input, int inputSize,
        ref Packet output, int outputSize, out int returned, IntPtr overlapped);
}
