namespace DiscImageStudio.Burning;

public enum OpticalBurnMediaKind
{
    CdAudio,
    DvdData,
    BluRayData,
    CdData,
}

internal static class OpticalBurnMedia
{
    internal static bool UsesCdDao(OpticalBurnMediaKind mediaKind)
        => mediaKind is OpticalBurnMediaKind.CdAudio or OpticalBurnMediaKind.CdData;

    internal static int GetSectorBytes(OpticalBurnMediaKind mediaKind)
        => mediaKind switch
        {
            OpticalBurnMediaKind.CdAudio => 2352,
            OpticalBurnMediaKind.CdData or OpticalBurnMediaKind.DvdData or OpticalBurnMediaKind.BluRayData => 2048,
            _ => throw new ArgumentOutOfRangeException(nameof(mediaKind), mediaKind, "Unknown optical media kind."),
        };
}

public sealed record OpticalBurnDevice(
    string Id,
    string DisplayName,
    IReadOnlyList<string> VolumePaths);

public enum BluRayRewritablePreparation
{
    Format,
    Reformat,
    Overwrite,
}

/// <summary>
/// The medium's geometry extent and the current write limit are separate values.
/// WritableSectors is a payload limit, not a replacement for geometry or filesystem free space.
/// </summary>
public sealed record OpticalMediaCapacity(long TotalSectors, long WritableSectors)
{
    /// <summary>Writing this medium requires a separate erase confirmation.</summary>
    public bool RequiresErase { get; init; }

    /// <summary>The CD fingerprint from the same preflight query as the writable capacity, if available.</summary>
    public CdAtipInfo? CdAtip { get; init; }

    public BluRayRewritablePreparation? BluRayRewritablePreparation { get; init; }

    /// <summary>Physical BD radius in mm from preflight, checked again under the recorder lock.</summary>
    public int? BluRayPhysicalRadiusMm { get; init; }
}

public sealed record OpticalWriteSpeed(
    int SectorsPerSecond,
    bool RotationTypeIsPureCav)
{
    private const double DvdBytesPerSecondAtOneX = 1_385_000.0;
    private const double BluRayBytesPerSecondAtOneX = 4_500_000.0;
    private const double CdSectorsPerSecondAtOneX = 75.0;

    public double GetMultiplier(OpticalBurnMediaKind mediaKind)
        => mediaKind switch
        {
            OpticalBurnMediaKind.CdAudio or OpticalBurnMediaKind.CdData => SectorsPerSecond / CdSectorsPerSecondAtOneX,
            OpticalBurnMediaKind.DvdData => SectorsPerSecond * 2048.0 / DvdBytesPerSecondAtOneX,
            OpticalBurnMediaKind.BluRayData => SectorsPerSecond * 2048.0 / BluRayBytesPerSecondAtOneX,
            _ => throw new ArgumentOutOfRangeException(nameof(mediaKind), mediaKind, "Unknown optical media kind."),
        };

    public double GetMegabytesPerSecond(OpticalBurnMediaKind mediaKind)
    {
        int sectorBytes = OpticalBurnMedia.GetSectorBytes(mediaKind);
        return SectorsPerSecond * (double)sectorBytes / 1_000_000.0;
    }

    internal void Validate()
    {
        if (SectorsPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SectorsPerSecond),
                "Write speed must be greater than zero sectors per second.");
        }
    }
}

public sealed record OpticalBurnProgress(
    string Stage,
    string Message,
    long CompletedBytes,
    long TotalBytes,
    double? BytesPerSecond = null)
{
    public double Fraction => TotalBytes == 0 ? 0 : (double)CompletedBytes / TotalBytes;
}

/// <summary>
/// CD audio producers supply headerless 44.1 kHz, 16-bit stereo little-endian PCM,
/// as required by IMAPI_CD_SECTOR_AUDIO. ContentLength excludes any WAV header.
/// CD data, DVD and Blu-ray producers supply complete 2048-byte logical data sectors.
/// The recording backend adds physical encoding and error correction.
/// OverwriteRewritableMedia lets a DVD data burn repurpose a formatted erasable disc.
/// A DVD+RW never returns to IMAPI's blank state after its first format: erasing only
/// replaces the contents, and IDiscFormat2Data reports IMAPI_FORMAT2_DATA_MEDIA_STATE_
/// OVERWRITE_ONLY instead of BLANK. IMAPI refuses such a disc with
/// E_IMAPI_DF2DATA_MEDIA_NOT_BLANK unless ForceOverwrite is enabled, so the request
/// carries the user's explicit permission to erase and rewrite the whole disc.
/// </summary>
public sealed record OpticalBurnRequest(
    string DeviceId,
    OpticalBurnMediaKind MediaKind,
    long ContentLength,
    Action<Stream, CancellationToken> ProduceContent,
    OpticalWriteSpeed? WriteSpeed = null,
    OpticalBurnBufferOptions? BufferOptions = null,
    bool OverwriteRewritableMedia = false)
{
    public bool EjectOnSuccess { get; init; }

    /// <summary>Full medium capacity returned by preflight, independent of free
    /// space, artwork geometry and requested write length.</summary>
    public long? ExpectedMediaTotalSectors { get; init; }

    internal void VerifyMediaTotalSectors(long? totalSectors)
    {
        if (ExpectedMediaTotalSectors is long expected && totalSectors != expected)
            throw new InvalidOperationException("盘片总扇区数与预检不一致，请重新检查盘片。");
    }

    // Requires DVD-RW and checks the media ID when the recorder can report it.
    public string? RequiredDvdRwMediaId { get; init; }

    // The calibrated geometry is used by the producer. The recorder only needs the payload to fit.
    public bool RequireBlankDvdR { get; init; }

    // Checked under the tray lock for CD-R and CD-RW color tracks.
    public CdAtipInfo? RequiredCdAtip { get; init; }

    // Invoked on the burn worker under the media lock, before erasing a used CD-RW.
    public Func<bool>? ConfirmCdRwErase { get; init; }

    // Invoked on the burn worker immediately before modifying a nonblank rewritable DVD.
    public Func<string, bool>? ConfirmDvdDataLoss { get; init; }

    // Expected operation from preflight, checked again under the media lock.
    public BluRayRewritablePreparation? BluRayRewritablePreparation { get; init; }

    /// <summary>Physical BD radius in mm from preflight, checked again under the recorder lock.</summary>
    public int? BluRayPhysicalRadiusMm { get; init; }

    // Invoked on the burn worker under the media lock, before formatting or overwriting.
    public Func<BluRayRewritablePreparation, bool>? ConfirmBluRayRewritable { get; init; }

    // Arguments are the output stream, PSN of LBA 0, verified contiguous sector count, and cancellation token.
    public Action<Stream, uint, uint, CancellationToken>? ProduceMappedBluRayContent { get; init; }

    public OpticalBurnBufferOptions EffectiveBufferOptions => BufferOptions
        ?? (MediaKind == OpticalBurnMediaKind.BluRayData
            ? OpticalBurnBufferOptions.BluRayDefault : OpticalBurnBufferOptions.Default);

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(DeviceId);
        ArgumentNullException.ThrowIfNull(ProduceContent);
        int sectorBytes = OpticalBurnMedia.GetSectorBytes(MediaKind);
        if (ContentLength <= 0 || ContentLength % sectorBytes != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ContentLength),
                $"Stream length must be a positive multiple of {sectorBytes} bytes.");
        }

        if (ExpectedMediaTotalSectors is <= 0)
            throw new ArgumentOutOfRangeException(nameof(ExpectedMediaTotalSectors));

        if (RequiredDvdRwMediaId is not null
            && (MediaKind != OpticalBurnMediaKind.DvdData || string.IsNullOrWhiteSpace(RequiredDvdRwMediaId)))
        {
            throw new ArgumentException("A DVD-RW media ID requires a DVD data burn.", nameof(RequiredDvdRwMediaId));
        }

        if (RequireBlankDvdR
            && (MediaKind != OpticalBurnMediaKind.DvdData || OverwriteRewritableMedia || RequiredDvdRwMediaId is not null))
        {
            throw new ArgumentException("A blank DVD-R requires a write-once DVD data burn.", nameof(RequireBlankDvdR));
        }

        if (RequiredCdAtip is { } atip && (MediaKind != OpticalBurnMediaKind.CdAudio
            || atip.LeadOutSectors <= 2 || string.IsNullOrWhiteSpace(atip.LeadInTime)
            || string.IsNullOrWhiteSpace(atip.LeadOutTime) || ContentLength / sectorBytes > atip.LeadOutSectors - 2))
        {
            throw new ArgumentException("A CD ATIP guard requires a CD-DA stream within the usable capacity.", nameof(RequiredCdAtip));
        }

        if (BluRayPhysicalRadiusMm is { } radius && (MediaKind != OpticalBurnMediaKind.BluRayData || radius is not (40 or 60)))
            throw new ArgumentException("Expected an 80 mm or 120 mm Blu-ray disc.", nameof(BluRayPhysicalRadiusMm));

        if (BluRayRewritablePreparation is not null
            && (MediaKind != OpticalBurnMediaKind.BluRayData || ProduceMappedBluRayContent is null
                || ConfirmBluRayRewritable is null))
        {
            throw new ArgumentException("BD-RE requires a confirmed preparation and a mapped Blu-ray content producer.");
        }

        WriteSpeed?.Validate();
        EffectiveBufferOptions.Validate();
    }
}

public sealed record OpticalBurnResult(
    string DeviceId,
    OpticalBurnMediaKind MediaKind,
    long BytesWritten,
    TimeSpan Elapsed,
    OpticalWriteSpeed? ActualWriteSpeed = null);

public interface IOpticalDiscBurner
{
    Task<IReadOnlyList<OpticalBurnDevice>> GetDevicesAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Read the loaded medium's total sector count without preparing it for writing.</summary>
    Task<long> GetMediaSectorCountAsync(string deviceId, OpticalBurnMediaKind mediaKind,
        CancellationToken cancellationToken = default);

    /// <summary>Read geometry and writable payload capacity without preparing or formatting media.
    /// A total-only implementation cannot safely infer the writable payload limit.</summary>
    Task<OpticalMediaCapacity> GetMediaCapacityAsync(string deviceId, OpticalBurnMediaKind mediaKind,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This recorder does not expose writable media capacity.");

    Task<IReadOnlyList<OpticalWriteSpeed>> GetSupportedWriteSpeedsAsync(
        string deviceId,
        OpticalBurnMediaKind mediaKind,
        CancellationToken cancellationToken = default);

    Task<OpticalBurnResult> BurnAsync(
        OpticalBurnRequest request,
        IProgress<OpticalBurnProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
