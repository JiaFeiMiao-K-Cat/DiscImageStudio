using System.Diagnostics;
using System.Runtime.Intrinsics;
using DiscImageStudio.Core;
using DiscImageStudio.Core.Calibration;
using DiscImageStudio.ImageIO;
using DvdImageSolver.Encoding;

namespace DvdImageSolver.Solver;

/// <summary>
/// A controllable payload word's centre in drawing coordinates, plus its actual
/// 16-channel-bit slot and unwrapped spiral angle. Non-payload slots are retained
/// in GlobalCodewordIndex; SYNC occupies two such slots.
/// </summary>
public readonly record struct DvdCodewordSample(
    double Xmm, double Ymm, ulong GlobalCodewordIndex, double TrackAngleRadians);

public sealed record FastDvdStreamProgress(
    int CompletedBlocks,
    int TotalBlocks,
    uint BlockLba,
    long BytesWritten,
    long TotalBytes,
    TimeSpan Elapsed)
{
    public double Fraction => TotalBytes == 0 ? 0 : (double)BytesWritten / TotalBytes;
}

public sealed record FastDvdStreamSummary(
    int CompletedBlocks,
    uint SectorsWritten,
    long BytesWritten,
    long ControlledWords,
    TimeSpan Elapsed,
    long CompatibilityChanges = 0);

public sealed record FastDispersionWriteResult(
    int CompletedBlocks,
    uint FilledSectors,
    long ControlledWords,
    TimeSpan Elapsed,
    bool SparseIso,
    uint IsoSectors,
    long CompatibilityChanges = 0);

public sealed record FastDispersionProgress(
    int CompletedBlocks,
    int TotalBlocks,
    uint BlockLba,
    long ControlledWords,
    TimeSpan Elapsed);

public static class FastDispersionImageWriter
{
    private const int BinarySegmentSize = 32;
    private static readonly int[] PayloadChannelCenters = BuildPayloadChannelCenters();

    internal static FastDispersionWriteResult Write(
        RasterSource imagePath,
        string isoOutputPath,
        MultiBlockSolveOptions options,
        Action<FastDispersionProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(options);
        RasterImage image = RasterImage.Load(imagePath);
        PayloadImageSampler sampler = new(image, options.ImageMapping);
        int totalBlocks = checked((int)(options.FillSectors / DvdEccBlockEncoder.SectorCount));
        uint isoSectors = options.PreserveExistingIso
            ? options.ImageMapping.OutputSectors
            : checked(options.StartLba + options.FillSectors);
        long controlledWords = 0;
        long compatibilityChanges = 0;
        Stopwatch stopwatch = Stopwatch.StartNew();
        using RawIsoImageWriter iso = new(
            isoOutputPath,
            isoSectors,
            options.PreserveExistingIso);
        DvdOrderedPipeline.Run(totalBlocks, options.FastParallelism, CreateBlock,
            (index, slot, token) => GenerateBlock(index, sampler, options, slot.Payloads, token),
            WriteBlock, cancellationToken);

        void WriteBlock(int index, GeneratedBlock block)
        {
            iso.WriteBlock(block.Lba, block.Payloads);
            controlledWords += block.ControlledWords;
            compatibilityChanges += block.CompatibilityChanges;
            progress?.Invoke(new FastDispersionProgress(index + 1, totalBlocks, block.Lba, controlledWords, stopwatch.Elapsed));
        }

        cancellationToken.ThrowIfCancellationRequested();
        bool sparseIso = iso.SparseFile;
        iso.Dispose();
        stopwatch.Stop();
        return new FastDispersionWriteResult(
            totalBlocks,
            options.FillSectors,
            controlledWords,
            stopwatch.Elapsed,
            sparseIso,
            isoSectors,
            compatibilityChanges);
    }

    public static FastDvdStreamSummary WriteStream(
        RasterSource imagePath,
        Stream output,
        MultiBlockSolveOptions options,
        Action<FastDvdStreamProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidateStream(output, options);
        RasterImage image = RasterImage.Load(imagePath);
        PayloadImageSampler sampler = new(image, options.ImageMapping);
        return WriteSampledStream(sampler, output, options, progress, cancellationToken);
    }

    /// <summary>
    /// Encodes an opaque analytic pattern without first rasterizing it. The callback
    /// receives millimetres from the disc centre, with x right and y down, and must
    /// support concurrent calls when parallel generation is enabled.
    /// </summary>
    public static FastDvdStreamSummary WritePatternStream(
        Func<double, double, byte> sampleGray,
        Stream output,
        MultiBlockSolveOptions options,
        Action<FastDvdStreamProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sampleGray);
        ValidateStream(output, options);
        PayloadImageSampler sampler = new(sampleGray, options.ImageMapping);
        return WriteSampledStream(sampler, output, options, progress, cancellationToken);
    }

    /// <summary>Uses the frozen reference image with its original bilinear sampling
    /// and drawing-annulus clipping, including targets loaded from older sessions.</summary>
    public static FastDvdStreamSummary WriteCalibrationReferenceStream(
        CalibrationTarget target, Stream output, MultiBlockSolveOptions options,
        Action<FastDvdStreamProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        if (!target.UsesReferencePattern || target.Parameters.Kind != CalibrationDiscKind.Dvd
            || target.Parameters.Sectors != options.ImageMapping.TotalSectors)
            throw new ArgumentException("The reference target and output must describe the same DVD sector capacity.", nameof(target));
        ValidateStream(output, options);
        PayloadImageSampler sampler = new(target, options.ImageMapping, options.UseSampleReuse);
        return WriteSampledStream(sampler, output, options, progress, cancellationToken);
    }

    /// <summary>Samples on the physical payload word grid without replaying ECC or NRZI.</summary>
    public static FastDvdStreamSummary WriteCodewordPatternStream(
        Func<DvdCodewordSample, byte> sampleGray,
        Stream output,
        MultiBlockSolveOptions options,
        Action<FastDvdStreamProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sampleGray);
        ValidateStream(output, options);
        PayloadImageSampler sampler = new(sampleGray, options.ImageMapping);
        return WriteSampledStream(sampler, output, options, progress, cancellationToken);
    }

    /// <summary>
    /// Samples an opaque test pattern on the physical payload word grid. The callback
    /// returns the desired scrambled payload byte Q, before EFMPlus modulation;
    /// the output contains user payload P = Q XOR the sector's scrambler mask.
    /// Values are used directly, without grayscale quantization. Coordinates are
    /// millimetres from the disc centre, with x right and y down. The callback must
    /// support concurrent calls when parallel generation is enabled.
    /// This controls payload words only: ECC, headers, SYNC, EFMPlus state, and NRZI
    /// are not replayed here, and no optical brightness is predicted by this API.
    /// </summary>
    public static FastDvdStreamSummary WriteScrambledCodewordPatternStream(
        Func<DvdCodewordSample, byte> sampleScrambledByte,
        Stream output,
        MultiBlockSolveOptions options,
        Action<FastDvdStreamProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sampleScrambledByte);
        ValidateStream(output, options);
        if (options.ReadCompatibility)
            throw new ArgumentException(
                "Read compatibility cannot be used with an exact scrambled-byte pattern.", nameof(options));
        PayloadImageSampler sampler = new(
            sampleScrambledByte, options.ImageMapping, samplesScrambledBytes: true);
        return WriteSampledStream(sampler, output, options, progress, cancellationToken);
    }

    private static void ValidateStream(Stream output, MultiBlockSolveOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
        {
            throw new ArgumentException("DVD output stream must be writable.", nameof(output));
        }

        Validate(options);
        if (options.PreserveExistingIso)
        {
            throw new ArgumentException(
                "Direct DVD streaming cannot preserve or seek within an existing ISO.",
                nameof(options));
        }
    }

    private static FastDvdStreamSummary WriteSampledStream(
        PayloadImageSampler sampler,
        Stream output,
        MultiBlockSolveOptions options,
        Action<FastDvdStreamProgress>? progress,
        CancellationToken cancellationToken)
        => WriteBlockStream((index, slot, token) => GenerateBlock(index, sampler, options, slot.Payloads, token),
            output, options, progress, cancellationToken, sampler.CanReadAhead);

    /// <summary>Writes an opaque DVD texture selected once per logical sector, before scrambling.</summary>
    public static FastDvdStreamSummary WriteSectorPatternStream(
        Func<uint, byte> sectorLuminance, Stream output, MultiBlockSolveOptions options,
        Action<FastDvdStreamProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sectorLuminance);
        ValidateStream(output, options);
        GeneratedBlock Fill(int index, GeneratedBlock slot, CancellationToken token)
        {
            byte[] buffer = slot.Payloads;
            uint lba = checked(options.StartLba + (uint)index * DvdEccBlockEncoder.SectorCount);
            int compatibilityChanges = 0;
            Span<byte> ownership = options.ReadCompatibility
                ? stackalloc byte[DvdEccBlockEncoder.PayloadBytesPerSector] : Span<byte>.Empty;
            ownership.Fill(1);
            for (uint offset = 0; offset < DvdEccBlockEncoder.SectorCount; offset++)
            {
                token.ThrowIfCancellationRequested();
                uint sector = lba + offset;
                var payload = buffer.AsSpan((int)offset * DvdEccBlockEncoder.PayloadBytesPerSector,
                    DvdEccBlockEncoder.PayloadBytesPerSector);
                payload.Fill(DvdGrayscalePalette.GetScrambledByte(sectorLuminance(sector)));
                DvdDataFrameBuilder.TransformPayloadScrambling(payload, sector + options.PsnOffset);
                if (options.ReadCompatibility)
                    compatibilityChanges += ApplyReadCompatibility(payload,
                        DvdDataFrameBuilder.PayloadScramblerMask(sector + options.PsnOffset), ownership,
                        sector, options.ReadCompatibilityMode);
            }
            return new GeneratedBlock(lba, buffer, buffer.Length, compatibilityChanges);
        }
        return WriteBlockStream(Fill, output, options, progress, cancellationToken, allowReadAhead: false);
    }

    private static FastDvdStreamSummary WriteBlockStream(
        Func<int, GeneratedBlock, CancellationToken, GeneratedBlock> generateBlock,
        Stream output,
        MultiBlockSolveOptions options,
        Action<FastDvdStreamProgress>? progress,
        CancellationToken cancellationToken,
        bool allowReadAhead)
    {
        int totalBlocks = checked((int)(options.FillSectors / DvdEccBlockEncoder.SectorCount));
        long totalBytes = checked((long)options.FillSectors * DvdEccBlockEncoder.PayloadBytesPerSector);
        long bytesWritten = 0;
        long controlledWords = 0;
        long compatibilityChanges = 0;
        Stopwatch stopwatch = Stopwatch.StartNew();
        DvdOrderedPipeline.Run(totalBlocks, options.FastParallelism, CreateBlock, generateBlock,
            WriteBlock, cancellationToken, allowReadAhead);

        void WriteBlock(int index, GeneratedBlock block)
        {
            output.Write(block.Payloads);
            bytesWritten = checked(bytesWritten + block.Payloads.Length);
            controlledWords += block.ControlledWords;
            compatibilityChanges += block.CompatibilityChanges;
            progress?.Invoke(new FastDvdStreamProgress(index + 1, totalBlocks, block.Lba,
                bytesWritten, totalBytes, stopwatch.Elapsed));
        }

        output.Flush();
        stopwatch.Stop();
        return new FastDvdStreamSummary(
            totalBlocks,
            options.FillSectors,
            bytesWritten,
            controlledWords,
            stopwatch.Elapsed,
            compatibilityChanges);
    }

    private static GeneratedBlock CreateBlock()
        => new(0, new byte[DvdEccBlockEncoder.PayloadBytesPerBlock], 0);

    private static GeneratedBlock GenerateBlock(
        int blockIndex,
        PayloadImageSampler sampler,
        MultiBlockSolveOptions options,
        byte[] payloads,
        CancellationToken cancellationToken = default)
    {
        uint lba = checked(
            options.StartLba + ((uint)blockIndex * DvdEccBlockEncoder.SectorCount));
        if (options.ZeroInitialPayload)
        {
            // Alpha-excluded positions retain their initial payload, never a
            // prior block's data from this reusable slot.
            Array.Clear(payloads);
        }
        else
        {
            int blockSeed = unchecked(options.RandomSeed + (blockIndex * 1_000_003));
            new Random(blockSeed).NextBytes(payloads);
        }

        int controlledWords = 0;
        int compatibilityChanges = 0;
        Span<byte> ownership = options.ReadCompatibility
            ? stackalloc byte[DvdEccBlockEncoder.PayloadBytesPerSector] : Span<byte>.Empty;
        ulong blockFirstGlobalBit = (ulong)lba * DvdEccBlockEncoder.ChannelBitsPerSector;
        uint firstPsn = checked(lba + options.PsnOffset);
        bool useSimd = options.UseSimdSampling && sampler.SupportsSimdSampling;
        bool useSegments = options.UseSampleReuse && sampler.SupportsBinarySegments;
        bool useReuse = !useSegments && options.UseSampleReuse && sampler.SupportsSampleReuse;
        PixelSample cachedSample = default;
        double reusableUntil = double.NegativeInfinity;
        int reuseMisses = 0;
        int nextReusePayload = 0;
        int reuseCooldown = 256;
        Span<PayloadTarget> samples = stackalloc PayloadTarget[BinarySegmentSize];
        for (int sector = 0; sector < DvdEccBlockEncoder.SectorCount; sector++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ownership.Clear();
            int payloadOffset = sector * DvdEccBlockEncoder.PayloadBytesPerSector;
            Span<byte> sectorPayload = payloads.AsSpan(
                payloadOffset,
                DvdEccBlockEncoder.PayloadBytesPerSector);
            ReadOnlySpan<byte> scrambler = DvdDataFrameBuilder.PayloadScramblerMask(
                firstPsn + checked((uint)sector));
            long toneIndexBase = checked((((long)lba + sector) * DvdEccBlockEncoder.PayloadBytesPerSector));
            int byteIndex = 0;
            while (byteIndex < sectorPayload.Length)
            {
                if (useReuse && payloadOffset + byteIndex >= nextReusePayload)
                {
                    for (; byteIndex < sectorPayload.Length; byteIndex++)
                    {
                        int payloadIndex = payloadOffset + byteIndex;
                        ulong channel = blockFirstGlobalBit + checked((ulong)PayloadChannelCenters[payloadIndex]);
                        if (channel >= reusableUntil)
                        {
                            cachedSample = sampler.SampleWithRegion(channel, out reusableUntil);
                            ulong nextChannel = payloadIndex + 1 < PayloadChannelCenters.Length
                                ? blockFirstGlobalBit + checked((ulong)PayloadChannelCenters[payloadIndex + 1])
                                : ulong.MaxValue;
                            reuseMisses = nextChannel < reusableUntil ? 0 : reuseMisses + 1;
                        }
                        else reuseMisses = 0;
                        if (reuseMisses == 0) reuseCooldown = 256;
                        // Cache raw samples only: tone phase and scrambling retain
                        // each byte's original absolute index and sector mask.
                        PayloadTarget sample = sampler.MapSample(cachedSample, toneIndexBase + byteIndex);
                        if (sample.Alpha >= options.ImageMapping.AlphaThreshold)
                        {
                            sectorPayload[byteIndex] = (byte)(sample.ScrambledByte ^ scrambler[byteIndex]);
                            if (options.ReadCompatibility) ownership[byteIndex] = 1;
                            controlledWords++;
                        }
                        if (reuseMisses >= 8)
                        {
                            // A short detailed edge must not disable reuse for the
                            // remaining block. Retry after bounded SIMD work; sparse
                            // opportunities back off at most one logical sector.
                            nextReusePayload = payloadIndex + 1 + reuseCooldown;
                            reuseCooldown = Math.Min(2048, reuseCooldown * 2);
                            reuseMisses = 0;
                            reusableUntil = double.NegativeInfinity;
                            byteIndex++;
                            break;
                        }
                    }
                }
                int fallbackEnd = useReuse
                    ? Math.Min(sectorPayload.Length, Math.Max(byteIndex, nextReusePayload - payloadOffset))
                    : sectorPayload.Length;
                if (useSegments || useSimd)
                {
                    // Every lane keeps its actual centre across header/SYNC/ECC gaps.
                    int count = useSegments ? BinarySegmentSize : 4;
                    for (; byteIndex <= fallbackEnd - count; byteIndex += count)
                    {
                        var centres = PayloadChannelCenters.AsSpan(payloadOffset + byteIndex, count);
                        if (useSegments)
                            sampler.SampleBinarySegment(blockFirstGlobalBit, centres, samples, toneIndexBase + byteIndex);
                        else
                            sampler.SampleFour(blockFirstGlobalBit, centres, samples, toneIndexBase + byteIndex);
                        for (int lane = 0; lane < count; lane++)
                        {
                            PayloadTarget sample = samples[lane];
                            if (sample.Alpha < options.ImageMapping.AlphaThreshold) continue;
                            sectorPayload[byteIndex + lane] = (byte)(sample.ScrambledByte ^ scrambler[byteIndex + lane]);
                            if (options.ReadCompatibility) ownership[byteIndex + lane] = 1;
                            controlledWords++;
                        }
                    }
                }
                for (; byteIndex < fallbackEnd; byteIndex++)
                {
                    int payloadIndex = payloadOffset + byteIndex;
                    PayloadTarget sample = sampler.SampleGlobalChannelBit(
                        blockFirstGlobalBit + checked((ulong)PayloadChannelCenters[payloadIndex]),
                        toneIndexBase + byteIndex);
                    if (sample.Alpha < options.ImageMapping.AlphaThreshold) continue;
                    sectorPayload[byteIndex] = (byte)(sample.ScrambledByte ^ scrambler[byteIndex]);
                    if (options.ReadCompatibility) ownership[byteIndex] = 1;
                    controlledWords++;
                }
            }
            if (options.ReadCompatibility)
                compatibilityChanges += ApplyReadCompatibility(sectorPayload, scrambler, ownership,
                    lba + (uint)sector, options.ReadCompatibilityMode);
        }

        return new GeneratedBlock(lba, payloads, controlledWords, compatibilityChanges);
    }

    private static int ApplyReadCompatibility(Span<byte> payload, ReadOnlySpan<byte> mask,
        ReadOnlySpan<byte> ownership, uint lba, string mode)
        => mode switch
        {
            DvdReadCompatibilityModes.LegacyBridge => DvdReadCompatibilityGuard.ApplyLegacySector(payload, mask, ownership),
            DvdReadCompatibilityModes.Periodic9B16 => DvdReadCompatibilityGuard.ApplySector(payload, mask, ownership),
            _ => DvdReadCompatibilityGuard.ApplyWriteSafeSector(payload, mask, ownership, lba, mode),
        };

    private static int[] BuildPayloadChannelCenters()
    {
        int[] centers = new int[DvdEccBlockEncoder.PayloadBytesPerBlock];
        for (int payloadIndex = 0; payloadIndex < centers.Length; payloadIndex++)
        {
            centers[payloadIndex] = checked(
                DvdEccBlockEncoder.PayloadDirectChannelOffset(payloadIndex) + 8);
        }

        return centers;
    }

    internal static void Validate(MultiBlockSolveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.ReadCompatibility && !DvdReadCompatibilityModes.IsSupported(options.ReadCompatibilityMode))
            throw new ArgumentException("Unsupported DVD read compatibility recipe.", nameof(options));
        if (options.Algorithm != SolverAlgorithm.Dispersion)
        {
            throw new ArgumentException("Fast output requires --algorithm dispersion.");
        }

        if (options.FastParallelism is < 0 or > 64)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Fast parallelism must be 0 (automatic) or 1..64.");
        }

        if (options.FillSectors < DvdEccBlockEncoder.SectorCount
            || options.FillSectors % DvdEccBlockEncoder.SectorCount != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Fast output sector count must be a positive multiple of 16.");
        }

        if (options.ImageMapping.OutputSectors == 0
            || options.ImageMapping.OutputSectors > options.ImageMapping.TotalSectors
            || !double.IsFinite(options.ImageMapping.SamplingOuterRadiusMm)
            || options.ImageMapping.SamplingOuterRadiusMm <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Output capacity and image radius must lie inside the disc geometry.");

        if ((ulong)options.StartLba + options.FillSectors > options.ImageMapping.OutputSectors)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Filled range exceeds the disc size.");
        }

        uint firstPsn = checked(options.StartLba + options.PsnOffset);
        uint finalPsn = checked(firstPsn + options.FillSectors - 1);
        if ((firstPsn & 0xF) != 0)
        {
            throw new ArgumentException("The first PSN must be aligned to a 16-sector ECC Block.");
        }

        if (finalPsn > 0x00FF_FFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The output exceeds the 24-bit PSN range.");
        }
    }

    private readonly record struct GeneratedBlock(
        uint Lba,
        byte[] Payloads,
        int ControlledWords,
        int CompatibilityChanges = 0);

    private readonly record struct PayloadTarget(byte ScrambledByte, byte Alpha);

    private sealed class PayloadImageSampler
    {
        private readonly RasterImage? _image;
        private readonly Func<double, double, byte>? _sampleGray;
        private readonly Func<DvdCodewordSample, byte>? _sampleCodeword;
        private readonly Func<DvdCodewordSample, byte>? _sampleScrambledCodeword;
        private readonly ImageMappingOptions _options;
        private readonly ArchimedeanSpiral _spiral;
        private readonly double _bitLengthMm;
        private readonly double _startAngleRadians;
        private readonly double _direction;
        private readonly CalibrationReferenceImageSampler? _referenceImage;
        private readonly bool _supportsReuseGeometry;
        private readonly double _reusePositionMargin;
        private readonly double _reuseTangentMargin;
        private readonly double _reuseQuadraticBound;
        private readonly byte[]? _adjustedGray;
        private readonly double _ditherAmplitude;

        // Analytic callbacks share the exact vector geometry while retaining
        // scalar trigonometry, so even coordinate-sensitive callbacks agree.
        // Constant-pitch batching regresses throughput while Asinh stays scalar;
        // retain its original loop until a separately validated path is faster.
        internal bool SupportsSimdSampling => Vector256.IsHardwareAccelerated
            && !_spiral.IsConstantPitch;

        internal bool SupportsSampleReuse => _supportsReuseGeometry
            && (_referenceImage is not null || _image is not null);

        internal bool SupportsBinarySegments { get; }
        internal bool CanReadAhead => _image is not null || _referenceImage is not null;

        internal PayloadImageSampler(RasterImage image, ImageMappingOptions options)
            : this(options)
        {
            _image = image;
            // Retain long stable-region runs for coarse art. Only the discrete
            // palette uses nearest-neighbour sampling; all other rasters keep
            // their original bilinear luminance and alpha calculations.
            double scale = (Math.Min(image.Width, image.Height) - 1) / (2.0 * options.SamplingOuterRadiusMm);
            SupportsBinarySegments = _supportsReuseGeometry && image.HasBinaryGrayscalePalette
                && 16 * _bitLengthMm * scale >= 1.0 / BinarySegmentSize
                && _reusePositionMargin * scale < 0.125;
        }

        internal PayloadImageSampler(Func<double, double, byte> sampleGray, ImageMappingOptions options)
            : this(options)
        {
            _sampleGray = sampleGray;
        }

        internal PayloadImageSampler(CalibrationTarget target, ImageMappingOptions options, bool useSampleReuse)
            : this(options)
        {
            // Disabling reuse preserves the original procedural oracle as well
            // as its exact scalar-trig/coordinate and callback arithmetic.
            if (useSampleReuse) _referenceImage = new(target);
            else _sampleGray = target.Sample;
        }

        internal PayloadImageSampler(
            Func<DvdCodewordSample, byte> sampleCodeword,
            ImageMappingOptions options,
            bool samplesScrambledBytes = false)
            : this(options)
        {
            if (samplesScrambledBytes)
                _sampleScrambledCodeword = sampleCodeword;
            else
                _sampleCodeword = sampleCodeword;
        }

        private PayloadImageSampler(ImageMappingOptions options)
        {
            _options = options;
            if (options.Tone is { IsLegacyBinary: false } tone)
            {
                _adjustedGray = new byte[256];
                for (int i = 0; i < _adjustedGray.Length; i++)
                    _adjustedGray[i] = tone.AdjustedGray((byte)i);
                _ditherAmplitude = Math.Min(1, tone.DitherStrength) * 255.0;
            }
            _bitLengthMm = options.ChannelBitLengthNm * 1e-6;
            double trackLengthMm = options.TotalSectors
                * (double)DvdEccBlockEncoder.ChannelBitsPerSector
                * _bitLengthMm;
            _spiral = ArchimedeanSpiral.Create(
                options.InnerRadiusMm,
                options.OuterRadiusMm,
                trackLengthMm,
                options.PitchLinear,
                options.PitchQuadratic,
                options.PitchCubic);
            _startAngleRadians = options.StartAngleDegrees * Math.PI / 180.0;
            _direction = options.Clockwise ? -1.0 : 1.0;
            _supportsReuseGeometry = _spiral.TryGetSampleReuseBounds(_startAngleRadians,
                out _reusePositionMargin, out double tangentError, out double accelerationBound);
            _reuseTangentMargin = tangentError + 4 * _reusePositionMargin / _spiral.InnerRadiusMm
                + 128 * 2.2204460492503131e-16;
            _reuseQuadraticBound = accelerationBound / 2;
        }

        internal PixelSample SampleWithRegion(ulong globalChannelBit, out double reusableUntil)
        {
            var point = _spiral.AtArcLengthFast(globalChannelBit * _bitLengthMm);
            double angle = _startAngleRadians + _direction * point.Angle;
            double x = point.Radius * Math.Cos(angle), y = point.Radius * Math.Sin(angle);
            bool stable;
            PixelSample sample;
            SampleRectangle region;
            if (_referenceImage is not null)
                stable = _referenceImage.TryGetStableRegion(x, y, out sample, out region);
            else
                stable = _image!.TryGetStableRegion(x, y, _options.SamplingOuterRadiusMm,
                    preserveDiscreteGrayscale: true, out sample, out region);
            reusableUntil = globalChannelBit;
            if (!stable)
                return SampleRasterPoint(x, y);

            double tangentX = -_direction * y / point.Radius;
            double tangentY = _direction * x / point.Radius;
            // Each signed edge velocity includes the circular-tangent error and
            // anchor rounding. The second-derivative bound encloses the complete
            // intervening arc, even when it curves back toward a boundary.
            double travel = Math.Min(
                Math.Min(SafeTravel(x - region.MinX, -tangentX), SafeTravel(region.MaxX - x, tangentX)),
                Math.Min(SafeTravel(y - region.MinY, -tangentY), SafeTravel(region.MaxY - y, tangentY)));
            if (travel > 0 && double.IsFinite(travel))
                reusableUntil = Math.BitDecrement(globalChannelBit + travel / _bitLengthMm);
            return sample;
        }

        private double SafeTravel(double distance, double outwardTangent)
        {
            distance -= _reusePositionMargin;
            if (distance <= 0) return 0;
            double velocity = outwardTangent + _reuseTangentMargin;
            // Solve k*s² + v*s < distance, avoiding cancellation for either sign.
            double root = Math.Sqrt(velocity * velocity + 4 * _reuseQuadraticBound * distance);
            return velocity >= 0 ? 2 * distance / (root + velocity)
                : (root - velocity) / (2 * _reuseQuadraticBound);
        }

        internal PayloadTarget MapSample(PixelSample sample, long toneIndex)
            => new(ScrambledForLuminance(sample.Luminance, toneIndex), sample.Alpha);

        private PixelSample SampleRasterPoint(double x, double y) => _referenceImage is not null
            ? _referenceImage.SampleDisc(x, y)
            : _image!.SampleDisc(x, y, _options.SamplingOuterRadiusMm, preserveDiscreteGrayscale: true);

        internal PayloadTarget SampleGlobalChannelBit(ulong globalChannelBit, long toneIndex)
        {
            double arcLengthMm = (globalChannelBit + 0.0) * _bitLengthMm;
            // The shared geometry keeps the constant-pitch Newton shortcut and
            // uses its precomputed inverse curve for a varying radial pitch.
            (double radiusMm, double trackAngle) = _spiral.AtArcLengthFast(arcLengthMm);
            double polarAngle = _startAngleRadians + (_direction * trackAngle);
            return SamplePoint(radiusMm, polarAngle, trackAngle, globalChannelBit, toneIndex);
        }

        private PayloadTarget SamplePoint(double radiusMm, double polarAngle, double trackAngle,
            ulong globalChannelBit, long toneIndex)
        {
            double xMm = radiusMm * Math.Cos(polarAngle);
            double yMm = radiusMm * Math.Sin(polarAngle);
            if (_sampleScrambledCodeword is not null)
                return new PayloadTarget(_sampleScrambledCodeword(new DvdCodewordSample(
                    xMm, -yMm, globalChannelBit / 16, trackAngle)), 255);
            if (_sampleCodeword is not null)
                return new PayloadTarget(DvdGrayscalePalette.GetScrambledByte(
                    _sampleCodeword(new DvdCodewordSample(
                        xMm, -yMm, globalChannelBit / 16, trackAngle))), 255);
            // RasterImage.SampleDisc flips mathematical y-up into image y-down.
            // Apply that same flip for analytic patterns, including the start angle.
            PixelSample sample = _sampleGray is not null
                ? new PixelSample(_sampleGray(xMm, -yMm), 255)
                : SampleRasterPoint(xMm, yMm);
            return new PayloadTarget(ScrambledForLuminance(sample.Luminance, toneIndex), sample.Alpha);
        }

        private byte ScrambledForLuminance(byte luminance, long toneIndex)
        {
            if (_adjustedGray is not null)
            {
                // Keep ToneProfile.UseWhite's operation order and absolute phase.
                double threshold = _options.LuminanceThreshold + _ditherAmplitude * (ToneDither.Phase(toneIndex) - 0.5);
                return _adjustedGray[luminance] >= threshold
                    ? DvdGrayscalePalette.WhiteScrambledByte
                    : DvdGrayscalePalette.BlackScrambledByte;
            }

            return DvdGrayscalePalette.GetScrambledByte(luminance);
        }

        internal void SampleBinarySegment(ulong blockFirstBit, ReadOnlySpan<int> centres,
            Span<PayloadTarget> samples, long firstToneIndex)
        {
            // The physical span can include sync and parity gaps. Anchor at
            // its midpoint and bound the complete arc on either side using
            // the same position, tangent and curvature bounds as SafeTravel.
            double middle = (centres[0] + centres[^1]) * 0.5;
            var point = _spiral.AtArcLengthFast((blockFirstBit + middle) * _bitLengthMm);
            double angle = _startAngleRadians + _direction * point.Angle;
            double x = point.Radius * Math.Cos(angle), y = point.Radius * Math.Sin(angle);
            double tx = -_direction * y / point.Radius, ty = _direction * x / point.Radius;
            double halfLength = (centres[^1] - middle) * _bitLengthMm;
            double margin = _reusePositionMargin
                + halfLength * (_reuseTangentMargin + halfLength * _reuseQuadraticBound);
            for (int i = 0; i < centres.Length; i++)
            {
                double offset = (centres[i] - middle) * _bitLengthMm;
                samples[i] = _image!.TrySampleBinaryDisc(x + offset * tx, y + offset * ty,
                    _options.SamplingOuterRadiusMm, out PixelSample pixel, margin)
                    ? MapSample(pixel, firstToneIndex + i)
                    : SampleGlobalChannelBit(blockFirstBit + (ulong)centres[i], firstToneIndex + i);
            }
        }

        internal void SampleFour(ulong blockFirstGlobalBit, ReadOnlySpan<int> centres,
            Span<PayloadTarget> samples, long toneIndexBase)
        {
            Vector256<double> bits = Vector256.Create(
                (double)(blockFirstGlobalBit + (ulong)centres[0]),
                (double)(blockFirstGlobalBit + (ulong)centres[1]),
                (double)(blockFirstGlobalBit + (ulong)centres[2]),
                (double)(blockFirstGlobalBit + (ulong)centres[3]));
            (Vector256<double> radius, Vector256<double> trackAngle) =
                _spiral.AtArcLengthFast(bits * Vector256.Create(_bitLengthMm));
            Vector256<double> angle = Vector256.Create(_startAngleRadians)
                + Vector256.Create(_direction) * trackAngle;
            if (_image is null || !_image.HasBinaryGrayscalePalette)
            {
                // Keep the original trig for analytic and bilinear colour/alpha sampling:
                // tiny coordinate changes can cross luminance or alpha rounding
                // thresholds even far from a pixel boundary. Geometry is SIMD.
                for (int lane = 0; lane < 4; lane++)
                {
                    samples[lane] = SamplePoint(radius.GetElement(lane), angle.GetElement(lane),
                        trackAngle.GetElement(lane), blockFirstGlobalBit + (ulong)centres[lane],
                        toneIndexBase + lane);
                }
                return;
            }
            // Normal DVD angles fit comfortably in this range. Unusual user
            // rotations retain the scalar argument reduction and its semantics.
            if (!Vector256.LessThanOrEqualAll(Vector256.Abs(angle), Vector256.Create(1_000_000d)))
            {
                for (int lane = 0; lane < 4; lane++)
                    samples[lane] = SampleGlobalChannelBit(
                        blockFirstGlobalBit + (ulong)centres[lane], toneIndexBase + lane);
                return;
            }
            (Vector256<double> sin, Vector256<double> cos) = Vector256.SinCos(angle);
            Vector256<double> x = radius * cos;
            Vector256<double> y = radius * sin;
            for (int lane = 0; lane < 4; lane++)
            {
                if (_image.TrySampleBinaryDisc(x.GetElement(lane), y.GetElement(lane),
                    _options.SamplingOuterRadiusMm, out PixelSample sample))
                    samples[lane] = new PayloadTarget(
                        ScrambledForLuminance(sample.Luminance, toneIndexBase + lane), sample.Alpha);
                else
                    samples[lane] = SampleGlobalChannelBit(
                        blockFirstGlobalBit + (ulong)centres[lane], toneIndexBase + lane);
            }
        }
    }
}
