using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace DiscImageStudio.AutoCalibration.Cli;

internal interface IOpticalTransport : IDisposable
{
    string Name { get; }
    int ReadCommand(ReadOnlySpan<byte> command, Span<byte> data, Span<byte> sense);
}

internal sealed class UnixTimingDisc : ITimedDisc, IDisposable
{
    private readonly IOpticalTransport _transport;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly byte[] _sector = new byte[CalibrationImage.SectorBytes];
    private bool _locked;
    private bool _speedChanged;
    private bool _disposed;

    internal UnixTimingDisc(string device)
    {
        if (OperatingSystem.IsLinux())
        {
            if (!Regex.IsMatch(device, @"\A/dev/(sr|sg)[0-9]+\z", RegexOptions.CultureInvariant))
                throw new ArgumentException("Use an optical device path such as /dev/sr0 or /dev/sg1.");
            _transport = new LinuxOpticalTransport(device);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Match name = Regex.Match(device, @"\A(?:/dev/)?r?(disk[0-9]+)\z", RegexOptions.CultureInvariant);
            if (!name.Success) throw new ArgumentException("Use the whole optical disk, such as /dev/disk4.");
            _transport = new MacOpticalTransport(name.Groups[1].Value);
        }
        else throw new PlatformNotSupportedException("Use the automatic calibration page on Windows.");

        try
        {
            Span<byte> inquiry = stackalloc byte[36];
            if (Send([0x12, 0, 0, 0, 36, 0], inquiry) < 5 || (inquiry[0] & 31) != 5)
                throw new IOException("The selected device is not an optical CD/DVD drive.");
            try
            {
                Send([0x1e, 0, 0, 0, 1, 0], []);
                _locked = true;
            }
            catch (NotSupportedException) { }
        }
        catch
        {
            _transport.Dispose();
            throw;
        }
    }

    internal string Transport => _transport.Name;

    internal TimedDiscFamily ReadFamily()
    {
        Span<byte> data = stackalloc byte[8];
        if (Send([0x46, 0, 0, 0, 0, 0, 0, 0, 8, 0], data) != data.Length)
            throw new IOException("Short GET CONFIGURATION response.");
        return BinaryPrimitives.ReadUInt16BigEndian(data[6..]) switch
        {
            0x08 or 0x09 or 0x0a => TimedDiscFamily.Cd,
            0x10 or 0x11 or 0x13 or 0x14 or 0x1a or 0x1b => TimedDiscFamily.Dvd,
            _ => throw new IOException("Insert a written CD or single-layer DVD calibration disc."),
        };
    }

    internal uint ReadCapacity()
    {
        Span<byte> data = stackalloc byte[8];
        if (Send([0x25, 0, 0, 0, 0, 0, 0, 0, 0, 0], data) != data.Length ||
            BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != CalibrationImage.SectorBytes)
            throw new IOException("The optical disc does not expose 2048-byte data sectors.");
        uint last = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (last == uint.MaxValue) throw new IOException("Unexpected optical sector capacity or block size.");
        return last + 1;
    }

    public void SetReadSpeed(int kilobytesPerSecond)
    {
        Span<byte> command = [0xbb, 0, 0, 0, 0xff, 0xff, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(command[2..], checked((ushort)kilobytesPerSecond));
        Send(command, []);
        _speedChanged = true;
    }

    public void FlushReadCache(uint sector) => Read12(sector, true, []);

    public void Delay(double seconds, CancellationToken cancellationToken)
    {
        if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds)))
            cancellationToken.ThrowIfCancellationRequested();
    }

    public TimedSectorRead Read(uint sector, bool forceUnitAccess)
    {
        double began = _clock.Elapsed.TotalSeconds;
        Read12(sector, forceUnitAccess, _sector);
        double finished = _clock.Elapsed.TotalSeconds;
        return new(finished, finished - began);
    }

    internal void ReadData(uint sector, Span<byte> destination) => Read12(sector, false, destination);

    private void Read12(uint sector, bool forceUnitAccess, Span<byte> destination)
    {
        Span<byte> command = [0xa8, forceUnitAccess ? (byte)8 : (byte)0, 0, 0, 0, 0, 0, 0, 0,
            destination.IsEmpty ? (byte)0 : (byte)1, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(command[2..], sector);
        if (Send(command, destination) != destination.Length)
            throw new IOException($"Short read at sector {sector}.");
    }

    private int Send(ReadOnlySpan<byte> command, Span<byte> destination)
    {
        Span<byte> sense = stackalloc byte[32];
        sense.Clear();
        int count = _transport.ReadCommand(command, destination, sense);
        if (count >= 0) return count;
        int key = (sense[0] & 0x7f) switch
        {
            0x70 or 0x71 => sense[2] & 15,
            0x72 or 0x73 => sense[1] & 15,
            _ => -1,
        };
        string message = $"{Transport} command 0x{command[0]:X2} failed, status {-count}, sense {Convert.ToHexString(sense)}.";
        if (key == 5) throw new NotSupportedException(message);
        throw new IOException(message);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        void Attempt(string key, Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or NotSupportedException)
            {
                Console.Error.WriteLine($"Warning: {key}: {ex.Message}");
            }
        }

        try
        {
            // MMC 0xffff releases the measurement speed limit.
            if (_speedChanged) Attempt("SpeedResetFailed", () => SetReadSpeed(ushort.MaxValue));
            if (_locked) Attempt("UnlockFailed", () => Send([0x1e, 0, 0, 0, 0, 0], []));
        }
        finally { _transport.Dispose(); }
    }
}
