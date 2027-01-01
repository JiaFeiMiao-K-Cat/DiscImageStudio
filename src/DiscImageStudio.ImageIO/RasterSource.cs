namespace DiscImageStudio.ImageIO;

/// <summary>Input to a drawing operation. A named in-memory source carries its own
/// pixels through worker handoffs, without a process-wide registry or a temporary file.
/// Treat loaded pixel buffers as read-only: multiple previews may share one frame.</summary>
public readonly record struct RasterSource
{
    private readonly Func<BgraRaster>? _read;

    public RasterSource(string path, Func<BgraRaster>? read = null)
    {
        Path = path;
        _read = read;
    }

    public RasterSource(string name, BgraRaster frame) : this(name, () => frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
    }

    /// <summary>Source filename or logical name used in diagnostics and sidecars.</summary>
    public string Path { get; }
    public bool InMemory => _read is not null;
    public bool Exists => InMemory || File.Exists(Path);

    public static implicit operator RasterSource(string path) => new(path);
    public override string ToString() => Path;
    public RasterSource WithFullPath() => InMemory ? this : new(System.IO.Path.GetFullPath(Path));

    public BgraRaster LoadBgra32(long maxFileBytes = long.MaxValue, long maxPixels = int.MaxValue / 4)
    {
        if (_read is null)
            return RasterCodec.LoadBgra32(Path, maxFileBytes, maxPixels);

        BgraRaster frame = _read();
        RasterCodec.CheckDimensions(frame.Width, frame.Height, maxPixels);
        if (frame.Pixels.Length != checked(frame.Width * frame.Height * 4))
            throw new ArgumentException("A BGRA32 input requires four bytes per pixel.", nameof(frame));
        return frame;
    }
}
