using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DvdImageSolver;
using DvdImageSolver.Encoding;

namespace DiscImageStudio.Dvd;

public enum DvdRgbkMediaKind
{
    DvdR,
    DvdRw,
}

/// <summary>Maps an sRGB design to four diffraction textures along a calibrated single-layer DVD spiral.</summary>
public static class DvdRgbkStreamingGenerator
{
    public const string PresetId = "verbatim-dvd-rw-43284-43285";
    public const string MediaId = "MCC 01RW4X";
    public const double ReferenceTangentialFactor = 0.40;
    public const double ReferenceIncidenceDegrees = 23.578178478201835;
    public const int DataFramesPerBlock = 384;
    public const double DataFrameLengthMm = 1_488 * 0.0001333;

    private const uint PsnOffset = 0x30000;
    private const int SyncBits = 32;
    private const int BitsPerWord = 16;
    private const int WordsPerFrame = 91;
    private const int FramesPerDataRow = 2;
    private const int HeaderBytes = 12;
    private const int EdcBytes = 4;
    private const int PayloadBytes = DvdEccBlockEncoder.PayloadBytesPerSector;
    private const int BlockBytes = DvdEccBlockEncoder.PayloadBytesPerBlock;
    private const int BlockSectors = DvdEccBlockEncoder.SectorCount;
    private const double BitLengthMm = 0.0001333;
    private const double BlockLengthMm = DvdEccBlockEncoder.ChannelBitsPerBlock * BitLengthMm;
    private const int ChunkBlocks = 8;

    private static readonly DvdDiscPresetDefinition[] SupportedPresets = DiscPresetJsonStore.LoadBuiltIn().DvdPresets
        .Where(preset => preset.Id is PresetId or "verbatim-dvd-r-azo-43533" or "verbatim-dvd-r-azo-43523"
            or "ritek-dvd-r-e-series")
        .ToArray();
    private static readonly FrameCell[] DataFrames = CreateFrameCells();
    private static readonly byte[][] RowTextures =
    [
        RepeatRow("C78271B9D8"),
        RepeatRow("FDB7B0975C9A9866FDB7B0975C9A9866"),
        RepeatRow("6F94BFCE6798BBC666"),
        RepeatRow("9EEE"),
    ];

    public static bool IsSupportedGeometry(ProjectGeometry geometry) => GetMediaKind(geometry).HasValue;

    public static bool IsSupported(DvdStreamingOptions options) => GetMediaKind(options).HasValue;

    public static DvdRgbkMediaKind? GetMediaKind(ProjectGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return MatchMediaKind(geometry.Sectors, geometry.UsableSectors ?? geometry.Sectors,
            geometry.InnerRadiusMm, geometry.OuterRadiusMm, geometry.PitchLinear, geometry.PitchQuadratic,
            geometry.PitchCubic, DvdStreamingOptions.StandardChannelBitLengthNm);
    }

    public static DvdRgbkMediaKind? GetMediaKind(DvdStreamingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.ReadCompatibility ? null
            : MatchMediaKind(options.TotalSectors, options.OutputSectors, options.InnerRadiusMm, options.OuterRadiusMm,
                options.PitchLinear, options.PitchQuadratic, options.PitchCubic, options.ChannelBitLengthNm);
    }

    private static DvdRgbkMediaKind? MatchMediaKind(long sectors, long usable, double inner, double outer,
        double pitchLinear, double pitchQuadratic, double pitchCubic, double channelBitLengthNm)
    {
        foreach (DvdDiscPresetDefinition preset in SupportedPresets)
        {
            if (sectors == preset.TotalSectors && usable == (preset.UsableSectors ?? preset.TotalSectors)
                && inner == preset.InnerRadiusMm && outer == preset.OuterRadiusMm
                && pitchLinear == preset.PitchLinear && pitchQuadratic == preset.PitchQuadratic
                && pitchCubic == preset.PitchCubic && channelBitLengthNm == preset.ChannelBitLengthNm)
            {
                return preset.Id == PresetId ? DvdRgbkMediaKind.DvdRw : DvdRgbkMediaKind.DvdR;
            }
        }
        return null;
    }

    public static DvdStreamingSummary Generate(string imagePath, Stream output, DvdStreamingOptions options,
        Action<DvdStreamingProgress>? progress = null, CancellationToken cancellationToken = default)
        => GenerateCore(imagePath, output, options, null, progress, cancellationToken);

    /// <summary>Writes the planned filesystem regions and the RGBK payload as one forward-only stream.</summary>
    public static DvdStreamingSummary GenerateHybrid(string imagePath, Stream output, DvdStreamingOptions options,
        DvdHybridStreamingPlan plan, Action<DvdStreamingProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return GenerateCore(imagePath, output, options, plan, progress, cancellationToken);
    }

    private static DvdStreamingSummary GenerateCore(string imagePath, Stream output, DvdStreamingOptions options,
        DvdHybridStreamingPlan? plan, Action<DvdStreamingProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentNullException.ThrowIfNull(output);
        ValidateOptions(options);
        ValidatePlan(plan, options);
        cancellationToken.ThrowIfCancellationRequested();

        string path = Path.GetFullPath(imagePath);
        Stopwatch clock = Stopwatch.StartNew();
        byte[] weights = DvdRgbkColorMap.Load(path, options.FastParallelism, cancellationToken);
        DvdTrackGeometry geometry = CreateTrackGeometry(options);
        double startAngle = options.StartAngleDegrees * (Math.PI / 180);
        double sourceScale = DvdRgbkColorMap.Center / options.SamplingImageOuterRadiusMm;
        int angularCells = Math.Max(4096, (int)Math.Ceiling(Math.Tau * options.OuterRadiusMm / DataFrameLengthMm));
        int blocks = checked((int)(options.OutputSectors / BlockSectors));
        int firstBlock = checked((int)((plan?.DrawingStartLba ?? 0) / BlockSectors));
        int endBlock = checked((int)((plan?.DrawingEndLbaExclusive ?? options.OutputSectors) / BlockSectors));
        byte[] buffer = new byte[ChunkBlocks * BlockBytes];
        long bytesWritten = 0;

        if (plan is not null)
        {
            if (plan.FilesAtOuterRing)
                HybridIsoImageWriter.WriteOuterRingPrefix(plan.IsoLayout, output, plan.DrawingStartLba, cancellationToken);
            else
                HybridIsoImageWriter.WriteSequentialPrefix(plan.IsoLayout, output, plan.DrawingStartLba, cancellationToken);
            bytesWritten = (long)firstBlock * BlockBytes;
            progress?.Invoke(new DvdStreamingProgress(bytesWritten, options.ContentLength, firstBlock, blocks, clock.Elapsed));
        }

        // Both geometry sampling and the scrambler advance from the disc's absolute block address.
        for (int first = firstBlock; first < endBlock; first += ChunkBlocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int take = Math.Min(ChunkBlocks, endBlock - first);
            for (int index = 0; index < take; index++)
            {
                int block = first + index;
                Span<byte> payload = buffer.AsSpan(index * BlockBytes, BlockBytes);
                FillScrambledBlock(geometry, block, startAngle, sourceScale, angularCells, weights, payload);
                UnscrambleBlock(payload, PsnOffset + (uint)(block * BlockSectors));
            }

            int chunkBytes = take * BlockBytes;
            output.Write(buffer, 0, chunkBytes);
            bytesWritten += chunkBytes;
            int completed = first + take;
            if (completed == endBlock || (completed - firstBlock) % 128 == 0)
            {
                progress?.Invoke(new DvdStreamingProgress(bytesWritten, options.ContentLength, completed,
                    blocks, clock.Elapsed));
            }
        }

        if (plan?.FilesAtOuterRing == true)
        {
            HybridIsoImageWriter.WriteOuterRingSuffix(plan.IsoLayout, output, plan.DrawingEndLbaExclusive, cancellationToken);
            bytesWritten = options.ContentLength;
            progress?.Invoke(new DvdStreamingProgress(bytesWritten, options.ContentLength, blocks, blocks, clock.Elapsed));
        }

        long drawingBytes = (long)(endBlock - firstBlock) * BlockBytes;
        return new DvdStreamingSummary(path, options.OutputSectors, bytesWritten, drawingBytes, clock.Elapsed);
    }

    /// <summary>Renders each part of the annulus as viewed in the design observation sector.</summary>
    public static void RenderPreview(string imagePath, string outputPath, DvdStreamingOptions options, int outputSize,
        CancellationToken cancellationToken = default)
        => RenderPreviewCore(imagePath, outputPath, options, null, outputSize, cancellationToken);

    public static void RenderHybridPreview(string imagePath, string outputPath, DvdStreamingOptions options,
        DvdHybridStreamingPlan plan, int outputSize, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        RenderPreviewCore(imagePath, outputPath, options, plan, outputSize, cancellationToken);
    }

    private static void RenderPreviewCore(string imagePath, string outputPath, DvdStreamingOptions options,
        DvdHybridStreamingPlan? plan, int outputSize, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(outputSize, 2);
        ValidateOptions(options);
        ValidatePlan(plan, options);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] weights = DvdRgbkColorMap.Load(imagePath, options.FastParallelism, cancellationToken);
        byte[] preview = new byte[checked(outputSize * outputSize * 4)];
        double center = (outputSize - 1) / 2.0;
        double mmPerPixel = options.OutputOuterRadiusMm / center;
        double sourceScale = DvdRgbkColorMap.Center / options.SamplingImageOuterRadiusMm;
        double innerRadius = options.InnerRadiusMm;
        double outerRadius = options.OutputOuterRadiusMm;
        if (plan is not null)
        {
            const double sectorLengthMm = DvdEccBlockEncoder.ChannelBitsPerSector * BitLengthMm;
            DvdTrackGeometry geometry = CreateTrackGeometry(options);
            innerRadius = geometry.RadiusAtArcLength(plan.DrawingStartLba * sectorLengthMm);
            outerRadius = geometry.RadiusAtArcLength(plan.DrawingEndLbaExclusive * sectorLengthMm);
        }
        double innerSquared = innerRadius * innerRadius;
        double outerSquared = outerRadius * outerRadius;
        (double sin, double cos) = Math.SinCos(options.StartAngleDegrees * (Math.PI / 180));
        for (int y = 0; y < outputSize; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double py = (y - center) * mmPerPixel;
            for (int x = 0; x < outputSize; x++)
            {
                double px = (x - center) * mmPerPixel;
                double radiusSquared = px * px + py * py;
                if (radiusSquared >= innerSquared && radiusSquared <= outerSquared)
                {
                    uint mix = DvdRgbkColorMap.Sample(weights, px * cos - py * sin, px * sin + py * cos, sourceScale);
                    DvdRgbkColorMap.WritePreviewPixel(mix, preview.AsSpan((y * outputSize + x) * 4, 4));
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        RasterCodec.SavePng(outputPath, outputSize, outputSize, preview, grayscale: false);
    }

    private static void ValidateOptions(DvdStreamingOptions options)
    {
        if (!IsSupported(options))
        {
            throw new ArgumentException(
                "DVD RGBK requires a supported calibrated DVD-R or DVD-RW preset with its full writable capacity and read compatibility disabled.",
                nameof(options));
        }

        options.Validate();
    }

    private static void ValidatePlan(DvdHybridStreamingPlan? plan, DvdStreamingOptions options)
    {
        if (plan is not null && plan.TotalSectors != options.OutputSectors)
            throw new ArgumentException("Hybrid layout and DVD RGBK options describe different disc sizes.", nameof(plan));
    }

    private static DvdTrackGeometry CreateTrackGeometry(DvdStreamingOptions options)
        => DvdTrackGeometry.Create(options.InnerRadiusMm, options.OuterRadiusMm,
            options.TotalSectors * (DvdEccBlockEncoder.ChannelBitsPerSector * BitLengthMm),
            options.PitchLinear, options.PitchQuadratic, options.PitchCubic);

    private static void FillScrambledBlock(DvdTrackGeometry geometry, int block, double startAngle, double sourceScale,
        int angularCells, byte[] weights, Span<byte> payload)
    {
        double blockStart = block * BlockLengthMm;
        foreach (FrameCell cell in DataFrames)
        {
            (double radius, double angle) = geometry.AtArcLengthFast(blockStart + cell.CenterMm);
            double turns = angle / Math.Tau;
            int track = (int)turns;
            int azimuthCell = (int)((turns - track) * angularCells);
            (double sin, double cos) = Math.SinCos(angle + startAngle);
            uint mix = DvdRgbkColorMap.Sample(weights, radius * cos, radius * sin, sourceScale);

            // The two-dimensional additive lattice used by RayInk's track/frame area mixer.
            double lattice = track * 0.754877666246693 + azimuthCell * 0.569840290998053;
            double target = (lattice - Math.Floor(lattice)) * 255;
            int red = (int)(mix & 255);
            int green = red + (int)((mix >> 8) & 255);
            int blue = green + (int)((mix >> 16) & 255);
            int texture = target < red ? 0 : target < green ? 1 : target < blue ? 2 : 3;
            RowTextures[texture].AsSpan(cell.StartColumn, cell.Length).CopyTo(payload[cell.PayloadOffset..]);
        }
    }

    private static void UnscrambleBlock(Span<byte> payload, uint psn)
    {
        // All 16 sectors in an aligned ECC block use the same XOR sequence.
        ReadOnlySpan<Vector<byte>> mask = MemoryMarshal.Cast<byte, Vector<byte>>(
            DvdDataFrameBuilder.PayloadScramblerMask(psn));
        Span<Vector<byte>> encoded = MemoryMarshal.Cast<byte, Vector<byte>>(payload);
        for (int sector = 0; sector < encoded.Length; sector += mask.Length)
        for (int word = 0; word < mask.Length; word++)
        {
            encoded[sector + word] ^= mask[word];
        }
    }

    private readonly record struct FrameCell(int PayloadOffset, int StartColumn, int Length, double CenterMm);

    private static FrameCell[] CreateFrameCells()
    {
        const int rows = DvdDataFrameBuilder.FrameRows;
        const int columns = DvdDataFrameBuilder.DataColumns;
        const int frameBits = SyncBits + WordsPerFrame * BitsPerWord;
        FrameCell[] cells = new FrameCell[DataFramesPerBlock];
        int index = 0;
        for (int sector = 0; sector < BlockSectors; sector++)
        for (int row = 0; row < rows; row++)
        for (int half = 0; half < FramesPerDataRow; half++)
        {
            int firstColumn = Math.Max(row == 0 ? HeaderBytes : 0, half * WordsPerFrame);
            int endColumn = Math.Min(row == rows - 1 ? columns - EdcBytes : columns, (half + 1) * WordsPerFrame);
            int payloadOffset = sector * PayloadBytes + row * columns + firstColumn - HeaderBytes;
            int firstBit = sector * DvdEccBlockEncoder.ChannelBitsPerSector + (row * FramesPerDataRow + half) * frameBits;
            double centerBit = firstBit + SyncBits + ((firstColumn + endColumn) * 0.5 - half * WordsPerFrame) * BitsPerWord;
            cells[index++] = new FrameCell(payloadOffset, firstColumn, endColumn - firstColumn, centerBit * BitLengthMm);
        }

        return cells;
    }

    private static byte[] RepeatRow(string hex)
    {
        byte[] motif = Convert.FromHexString(hex);
        byte[] row = new byte[DvdDataFrameBuilder.DataColumns];
        for (int column = 0; column < row.Length; column++)
        {
            row[column] = motif[column % motif.Length];
        }

        return row;
    }
}
