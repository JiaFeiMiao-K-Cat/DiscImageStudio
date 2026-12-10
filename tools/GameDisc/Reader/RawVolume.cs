using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace DiscImageStudio.Dvd.PostProcessing;

internal sealed class RawVolume : IDisposable
{
    readonly SafeFileHandle handle;
    IntPtr allocation, aligned;
    const int TransferBytes = 128 * 1024;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFilePointerEx(SafeFileHandle file, long offset, IntPtr result, uint origin);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle file, IntPtr buffer, int count, out int read, IntPtr overlapped);
    internal RawVolume(string directory)
    {
        string? drive = Path.GetPathRoot(directory);
        if (drive != null && drive.Length == 2 && drive[1] == ':')
            drive += "\\";
        if (drive is null || drive.Length == 0)
            throw new IOException("请指定光驱盘符。");
        if (drive.Length != 3 || new DriveInfo(drive).DriveType != DriveType.CDRom)
            throw new IOException("请从光驱或已挂载 ISO 的根目录运行 Setup.exe。");
        handle = CreateFile(@"\\.\" + drive.Substring(0, 2), 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        allocation = Marshal.AllocHGlobal(TransferBytes + 4095);
        aligned = new IntPtr((allocation.ToInt64() + 4095) & ~4095L);
    }

    internal void Read(uint lba, byte[] data, int length, CancellationToken cancel = default(CancellationToken))
    {
        if (length < 0 || length > data.Length || length % 2048 != 0)
            throw new InvalidDataException("Invalid sector read.");
        if (!SetFilePointerEx(handle, (long)lba * 2048, IntPtr.Zero, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        for (int offset = 0; offset < length; offset += TransferBytes)
        {
            cancel.ThrowIfCancellationRequested();
            int size = Math.Min(TransferBytes, length - offset), read;
            if (!ReadFile(handle, aligned, size, out read, IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                throw new Win32Exception(error, String.Format("光驱读取 LBA {0}–{1} 失败。{2} (Win32 {3})", lba + offset / 2048, lba + (offset + size) / 2048 - 1, new Win32Exception(error).Message, error));
            }

            if (read != size)
                throw new EndOfStreamException("光盘读取不完整，起始 LBA " + (lba + offset / 2048));
            Marshal.Copy(aligned, data, offset, size);
        }
    }

    public void Dispose()
    {
        handle.Dispose();
        if (allocation != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(allocation);
            allocation = IntPtr.Zero;
        }
    }
}
