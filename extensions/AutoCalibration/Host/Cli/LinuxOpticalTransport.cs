using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiscImageStudio.AutoCalibration.Cli;

internal sealed class LinuxOpticalTransport : IOpticalTransport
{
    private const int ReadWrite = 2;
    private const int NonBlocking = 0x800;
    private const int CloseOnExec = 0x80000;
    private readonly SafeFileHandle _handle;

    internal LinuxOpticalTransport(string device)
    {
        // Linux requires a read/write descriptor for media locking and speed selection.
        int fd = Open(device, ReadWrite | NonBlocking | CloseOnExec);
        if (fd < 0) throw NativeError($"Cannot open {device} with read/write device access for speed selection");
        _handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
    }

    public string Name => "Linux SG_IO";

    public unsafe int ReadCommand(ReadOnlySpan<byte> command, Span<byte> data, Span<byte> sense)
    {
        if (command.IsEmpty || command[0] is not (0x12 or 0x1e or 0x25 or 0x46 or 0xa8 or 0xbb))
            throw new ArgumentException("Unsupported optical calibration command.", nameof(command));

        fixed (byte* cdb = command, buffer = data, senseBuffer = sense)
        {
            var request = new SgHeader
            {
                InterfaceId = 'S',
                Direction = data.IsEmpty ? -1 : -3,
                CommandLength = (byte)command.Length,
                SenseLength = (byte)sense.Length,
                TransferLength = (uint)data.Length,
                Command = (IntPtr)cdb,
                Transfer = (IntPtr)buffer,
                Sense = (IntPtr)senseBuffer,
                Timeout = 10_000,
            };
            if (Ioctl(_handle, 0x2285, ref request) < 0)
                throw NativeError($"SG_IO failed for command 0x{command[0]:X2}");
            if (request.Status != 0) return -request.Status;
            if (request.HostStatus != 0 || request.DriverStatus != 0)
                throw new IOException($"SG_IO host status {request.HostStatus}, driver status {request.DriverStatus}.");
            if (request.Residual < 0 || request.Residual > data.Length)
                throw new IOException("SG_IO returned an invalid transfer length.");
            return data.Length - request.Residual;
        }
    }

    public void Dispose() => _handle.Dispose();

    private static IOException NativeError(string operation)
    {
        int error = Marshal.GetLastPInvokeError();
        return new IOException($"{operation}: {new Win32Exception(error).Message} (errno {error}).");
    }

    // Linux uapi scsi/sg.h, sg_io_hdr_t. Pointer members carry native alignment.
    [StructLayout(LayoutKind.Sequential)]
    private struct SgHeader
    {
        public int InterfaceId, Direction;
        public byte CommandLength, SenseLength;
        public ushort IovecCount;
        public uint TransferLength;
        public IntPtr Transfer, Command, Sense;
        public uint Timeout, Flags;
        public int PackId;
        public IntPtr User;
        public byte Status, MaskedStatus, MessageStatus, SenseWritten;
        public ushort HostStatus, DriverStatus;
        public int Residual;
        public uint Duration, Info;
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int Ioctl(SafeFileHandle descriptor, nuint command, ref SgHeader argument);
}
