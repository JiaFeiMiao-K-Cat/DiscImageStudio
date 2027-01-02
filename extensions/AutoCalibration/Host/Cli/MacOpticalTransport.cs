using System.Runtime.InteropServices;

namespace DiscImageStudio.AutoCalibration.Cli;

internal sealed class MacOpticalTransport : IOpticalTransport
{
    private const string Resource = "DiscImageStudio.AutoCalibration.MacOpticalBridge";
    private readonly IntPtr _library;
    private readonly IntPtr _session;
    private readonly Execute _execute;
    private readonly Close _close;

    internal MacOpticalTransport(string bsdName)
    {
        using Stream bridge = typeof(MacOpticalTransport).Assembly.GetManifestResourceStream(Resource)
            ?? throw new PlatformNotSupportedException("This CLI was built without the macOS optical bridge. Build on macOS.");
        DirectoryInfo temporary = Directory.CreateTempSubdirectory("disc-image-studio-optical-");
        string path = Path.Combine(temporary.FullName, "optical.dylib");
        try
        {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                bridge.CopyTo(file);
            _library = NativeLibrary.Load(path);
        }
        finally
        {
            File.Delete(path);
            temporary.Delete();
        }
        try
        {
            var open = Get<Open>("dis_optical_open");
            _close = Get<Close>("dis_optical_close");
            _execute = Get<Execute>("dis_optical_execute");
            int result = open(bsdName, out _session);
            if (result != 0)
                throw new IOException(result switch
                {
                    1 => $"Optical device /dev/{bsdName} not found. Check diskutil list.",
                    2 => $"Cannot obtain exclusive access to /dev/{bsdName}. Try diskutil unmountDisk /dev/{bsdName} first.",
                    _ => $"The driver for /dev/{bsdName} did not expose an IOKit SCSI task interface.",
                });
        }
        catch
        {
            NativeLibrary.Free(_library);
            throw;
        }
    }

    public string Name => "macOS IOKit";

    private T Get<T>(string symbol) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, symbol));

    public unsafe int ReadCommand(ReadOnlySpan<byte> command, Span<byte> data, Span<byte> sense)
    {
        fixed (byte* cdb = command, buffer = data, senseBuffer = sense)
        {
            int count = _execute(_session, cdb, (byte)command.Length, buffer, (uint)data.Length, senseBuffer);
            if (count < -255)
                throw new IOException($"IOKit could not execute command 0x{command[0]:X2} ({count}).");
            return count;
        }
    }

    public void Dispose()
    {
        _close(_session);
        NativeLibrary.Free(_library);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Close(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private unsafe delegate int Execute(IntPtr session, byte* cdb, byte cdbLength, byte* data, uint length, byte* sense);
}
