using System.Buffers;
using System.Diagnostics;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.Cd;

/// <summary>Writes calibrated RGBK diffraction artwork as little-endian CD-DA PCM.</summary>
public static class CdRgbkStreamingGenerator
{
    public const string PresetId = "verbatim-cd-rw-43480";
    public const string CdR43438PresetId = "verbatim-azo-43438";
    public const double ReferenceIncidenceDegrees = 20.0;
    // The interleaved calibration track puts a logical frame at 111 - d in PCM
    // for a CIRC path of delay d. The RGBK encoder already accounts for d, so
    // the common F2 origin must be shifted once, independently of disc geometry.
    public const int PlacementDelayFrames = CddaInterleaveTable.FramesPerCycle - 1;
    public const int LegacyPlacementDelayFrames = PlacementDelayFrames;

    private const double SectorsPerSecond = 75.0;
    private const int SectorsPerChunk = 128;
    private const byte Dark = 3;

    private static readonly CdRgbkProfile[] Profiles = CreateProfiles();
    private static readonly ushort[] TurnThresholds = CreateTurnThresholds();
    // 588 channel bits per EFM frame. After sync (24T) and the subcode
    // (3 merge + 14T), each F2 word occupies another 3 merge + 14T.
    private static readonly double[] SegmentCenters = Enumerable.Range(0, CdRgbkPcmEncoder.SegmentsPerFrame)
        .Select(slot => (24 + 17 + (slot + .5) * 17) / 588).ToArray();

    public static bool IsSupportedGeometry(ProjectGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return IsSupportedGeometry(new CdDiscParameters(geometry.InnerRadiusMm, geometry.OuterRadiusMm, geometry.Sectors,
            PitchLinear: geometry.PitchLinear, PitchQuadratic: geometry.PitchQuadratic,
            PitchCubic: geometry.PitchCubic, UsableSectors: geometry.UsableSectors));
    }

    public static bool IsSupportedGeometry(CdDiscParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        try
        {
            ValidateOptions(parameters);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>Finds a measured profile by its physical geometry, independent of the selected write length.</summary>
    public static CdRgbkProfile? FindProfile(ProjectGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return FindProfile(geometry.Sectors,
            geometry.InnerRadiusMm, geometry.OuterRadiusMm, geometry.PitchLinear, geometry.PitchQuadratic,
            geometry.PitchCubic);
    }

    public static CdRgbkProfile? FindProfile(CdDiscParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var profile = FindProfile(parameters.Sectors, parameters.InnerRadiusMm,
            parameters.OuterRadiusMm, parameters.PitchLinear, parameters.PitchQuadratic, parameters.PitchCubic);
        return profile?.Preset.LinearVelocityMmPerSecond == parameters.LinearVelocityMmPerSecond ? profile : null;
    }

    /// <summary>All CD RGBK tracks share the interleaved calibration track's frame origin.</summary>
    public static int GetPlacementDelayFrames(CdDiscParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return PlacementDelayFrames;
    }

    /// <summary>Returns the image fit used by the color encoder before a burn shortens the write range.</summary>
    public static double GetArtworkFitRadiusMm(CdDiscParameters parameters)
    {
        ValidateOptions(parameters);
        return parameters.SourceImageOuterRadiusMm ?? new ReferenceSpiral(parameters).OutputRadiusMm;
    }

    private static CdRgbkProfile? FindProfile(long sectors, double inner, double outer,
        double pitchLinear, double pitchQuadratic, double pitchCubic)
    {
        foreach (var profile in Profiles)
        {
            var preset = profile.Preset;
            if (sectors == preset.Sectors && inner == preset.InnerRadiusMm && outer == preset.OuterRadiusMm
                && pitchLinear == preset.PitchLinear && pitchQuadratic == preset.PitchQuadratic
                && pitchCubic == preset.PitchCubic)
                return profile;
        }
        return null;
    }

    private static CdRgbkProfile[] CreateProfiles()
    {
        var presets = DiscPresetJsonStore.LoadBuiltIn().CdPresets;
        return
        [
            new(presets.Single(preset => preset.Id == PresetId), IsRewritable: true, PlacementDelayFrames),
            new(presets.Single(preset => preset.Id == CdR43438PresetId), IsRewritable: false, PlacementDelayFrames),
        ];
    }

    public static CdGenerationSummary Generate(RasterSource imagePath, Stream output, CdDiscParameters options,
        Action<CdProgress>? progress = null, CancellationToken cancellationToken = default)
        => GenerateCore(imagePath, output, options, default, true, progress, cancellationToken);

    // Recreate the historical 20° whole-frame recording for readback verification.
    internal static CdGenerationSummary GenerateFrameReference(RasterSource imagePath, Stream output, CdDiscParameters options,
        Action<CdProgress>? progress = null, CancellationToken cancellationToken = default)
        => GenerateCore(imagePath, output, options, default, false, progress, cancellationToken);

    internal static CdGenerationSummary GenerateWithPalette(RasterSource imagePath, Stream output, CdDiscParameters options,
        ReadOnlySpan<byte> palette, Action<CdProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (palette.IsEmpty)
            throw new ArgumentException("An explicit reference palette is required.", nameof(palette));
        return GenerateCore(imagePath, output, options, palette, false, progress, cancellationToken);
    }

    private static CdGenerationSummary GenerateCore(RasterSource imagePath, Stream output, CdDiscParameters options,
        ReadOnlySpan<byte> referencePalette, bool segmented, Action<CdProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath.Path, nameof(imagePath));
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
            throw new ArgumentException("CD output stream must be writable.", nameof(output));
        ValidateOptions(options);
        cancellationToken.ThrowIfCancellationRequested();

        RasterSource source = imagePath.WithFullPath();
        Stopwatch clock = Stopwatch.StartNew();
        progress?.Invoke(new CdProgress(0, options.TotalBytes, clock.Elapsed));
        bool useCalibratedPalette = referencePalette.IsEmpty;
        CdRgbkArtwork artwork = CdRgbkArtwork.Load(source, cancellationToken, useArchivedFit: !useCalibratedPalette);
        var spiral = new ReferenceSpiral(options);
        int outputSectors = checked((int)options.OutputSectors);
        int lookahead = useCalibratedPalette ? CdRgbkPcmEncoder.RankedLookaheadFrames : CdRgbkPcmEncoder.LookaheadFrames;
        int placementDelay = GetPlacementDelayFrames(options);
        int totalFrames = checked(outputSectors * CdRgbkPcmEncoder.FramesPerSector);
        double scale = artwork.Center / (options.SourceImageOuterRadiusMm ?? spiral.OutputRadiusMm);
        // Encoder tables are immutable. Each chunk carries its own physical F2
        // lookahead, including the extra neighbour used to rank dark boundaries.
        var encoder = new CdRgbkPcmEncoder(referencePalette, protectDarkInteriors: useCalibratedPalette);
        void Fill(long lba, byte[] buffer, int sectors)
        {
            const int framesPerSector = CdRgbkPcmEncoder.FramesPerSector;
            int firstFrame = (int)lba * framesPerSector;
            int count = sectors * framesPerSector + lookahead;
            int first = Math.Clamp(placementDelay - firstFrame, 0, count);
            int end = Math.Min(totalFrames - firstFrame, count);
            int firstDesignFrame = firstFrame + first - placementDelay;
            Span<byte> pcm = buffer.AsSpan(0, sectors * CdDiscParameters.BytesPerSector);
            if (segmented)
            {
                ulong[] rented = ArrayPool<ulong>.Shared.Rent(count);
                try
                {
                    Span<ulong> packed = rented.AsSpan(0, count);
                    packed[..first].Fill(CdRgbkPcmEncoder.DarkFrame);
                    packed[end..].Fill(CdRgbkPcmEncoder.DarkFrame);
                    if (first < end)
                        SampleSegments(artwork, spiral, options.StartAngleRadians, scale,
                            firstDesignFrame, packed[first..end], cancellationToken);
                    encoder.FillSegments(packed, 0, pcm);
                }
                finally { ArrayPool<ulong>.Shared.Return(rented); }
                return;
            }

            Span<byte> labels = stackalloc byte[count];
            labels[..first].Fill(Dark);
            labels[end..].Fill(Dark);
            if (first < end)
                SampleLabels(artwork, spiral, options.StartAngleRadians, scale,
                    firstDesignFrame, labels[first..end], cancellationToken);
            encoder.Fill(labels, 0, pcm);
        }

        long written = 0;
        void Write(long lba, byte[] buffer, int sectors)
        {
            ReadOnlySpan<byte> chunk = buffer.AsSpan(0, sectors * CdDiscParameters.BytesPerSector);
            output.Write(chunk);
            written += chunk.Length;
            long completed = lba + sectors;
            if (completed % 1024 == 0 || completed == outputSectors)
                progress?.Invoke(new CdProgress(written, options.TotalBytes, clock.Elapsed));
        }

        CdBlockPipeline.RunBlocks(outputSectors, CdDiscParameters.BytesPerSector, SectorsPerChunk,
            Fill, Write, cancellationToken);
        return new CdGenerationSummary(source.Path, "direct-burn-stream", outputSectors, written,
            Interleaved: true, clock.Elapsed);
    }

    /// <summary>Renders the calibrated texture area mixture in the design coordinates.</summary>
    public static void RenderPreview(RasterSource imagePath, string outputPath, CdDiscParameters options, int outputSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath.Path, nameof(imagePath));
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(outputSize, 2);
        ValidateOptions(options);
        cancellationToken.ThrowIfCancellationRequested();

        RasterSource source = imagePath.WithFullPath();
        string target = Path.GetFullPath(outputPath);
        if (source.Path.Equals(target, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The preview must not replace the source image.", nameof(outputPath));

        CdRgbkArtwork artwork = CdRgbkArtwork.Load(source, cancellationToken);
        var pixels = new byte[checked(outputSize * outputSize * 4)];
        double center = outputSize / 2.0;
        double outputRadius = new ReferenceSpiral(options).OutputRadiusMm;
        double mmPerPixel = outputRadius / center;
        double sourceScale = artwork.Center / (options.SourceImageOuterRadiusMm ?? outputRadius);
        double innerSquared = options.InnerRadiusMm * options.InnerRadiusMm;
        double outerSquared = outputRadius * outputRadius;
        (double sin, double cos) = Math.SinCos(options.StartAngleRadians);
        Parallel.For(0, outputSize, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            double py = (y + .5 - center) * mmPerPixel;
            for (int x = 0; x < outputSize; x++)
            {
                double px = (x + .5 - center) * mmPerPixel;
                double radiusSquared = px * px + py * py;
                if (radiusSquared >= innerSquared && radiusSquared <= outerSquared)
                {
                    CdRgbkArtwork.Areas areas = artwork.Sample((px * cos - py * sin) * sourceScale,
                        (px * sin + py * cos) * sourceScale);
                    areas.WritePreviewPixel(pixels.AsSpan((y * outputSize + x) * 4, 4));
                }
            }
        });
        cancellationToken.ThrowIfCancellationRequested();
        RasterCodec.SavePng(target, outputSize, outputSize, pixels, grayscale: false);
    }

    internal static void ValidateOptions(CdDiscParameters options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        long frames = options.OutputSectors * CdRgbkPcmEncoder.FramesPerSector;
        if (frames > Array.MaxLength - CdRgbkPcmEncoder.RankedLookaheadFrames)
            throw new ArgumentOutOfRangeException(nameof(options), "The CD RGBK frame map exceeds the supported size.");
    }

    private static void SampleSegments(CdRgbkArtwork artwork, ReferenceSpiral spiral, double startAngle, double scale,
        int firstFrame, Span<ulong> labels, CancellationToken cancellationToken)
    {
        double length = spiral.FrameLengthMm;
        double[] centers = SegmentCenters;
        int interval = spiral.Find((firstFrame + centers[0]) * length);
        for (int offset = 0; offset < labels.Length; offset++)
        {
            if ((offset & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            int frame = firstFrame + offset;
            // Keep the calibrated turn threshold even across the revolution seam.
            // A solid field then selects exactly the old texture in every slot.
            int midpoint = interval;
            double middleAngle = spiral.At((frame + .5) * length, ref midpoint).Angle;
            ushort threshold = TurnThresholds[(int)(middleAngle / Math.Tau) & ushort.MaxValue];
            ulong packed = 0;
            for (int slot = 0; slot < centers.Length; slot++)
            {
                (double radius, double angle) = spiral.At((frame + centers[slot]) * length, ref interval);
                double radiusPixels = radius * scale;
                (double sin, double cos) = Math.SinCos(angle + startAngle);
                CdRgbkArtwork.Areas areas = artwork.Sample(radiusPixels * cos, radiusPixels * sin);
                packed |= (ulong)areas.Classify(threshold) << (slot * 2);
            }
            labels[offset] = packed;
        }
    }

    private static void SampleLabels(CdRgbkArtwork artwork, ReferenceSpiral spiral, double startAngle, double scale,
        int firstFrame, Span<byte> labels, CancellationToken cancellationToken)
    {
        // Always sample the absolute design frame, even in the overlap between chunks.
        double frameLengthMm = spiral.FrameLengthMm;
        int interval = spiral.Find((firstFrame + .5) * frameLengthMm);
        for (int offset = 0; offset < labels.Length; offset++)
        {
            if ((offset & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            int frame = firstFrame + offset;
            (double radius, double angle) = spiral.At((frame + .5) * frameLengthMm, ref interval);
            double radiusPixels = radius * scale;
            (double sin, double cos) = Math.SinCos(angle + startAngle);
            int turn = (int)(angle / Math.Tau);
            CdRgbkArtwork.Areas areas = artwork.Sample(radiusPixels * cos, radiusPixels * sin);
            labels[offset] = areas.Classify(TurnThresholds[turn & ushort.MaxValue]);
        }
    }

    private static ushort[] CreateTurnThresholds()
    {
        var result = new ushort[1 << 16];
        for (int index = 0; index < result.Length; index++)
        {
            int bits = index;
            bits = ((bits & 0x5555) << 1) | ((bits >> 1) & 0x5555);
            bits = ((bits & 0x3333) << 2) | ((bits >> 2) & 0x3333);
            bits = ((bits & 0x0f0f) << 4) | ((bits >> 4) & 0x0f0f);
            result[index] = (ushort)((bits << 8) | (bits >> 8));
        }
        return result;
    }

    // Preserve the calibrated frame-map interpolation used to write the reference
    // palette image. The ordinary CD sampler uses adaptive cubic interpolation of
    // this same normalized-radius spiral. Pixel ties can differ at its precision.
    internal sealed class ReferenceSpiral
    {
        private const int Steps = 1 << 18;
        private readonly double[] _radii = new double[Steps + 1];
        private readonly double[] _arc = new double[Steps + 1];
        private readonly double[] _angles = new double[Steps + 1];

        internal double FrameLengthMm { get; }
        internal double OutputRadiusMm { get; }

        internal ReferenceSpiral(CdDiscParameters options)
        {
            double radiusRange = options.OuterRadiusMm - options.InnerRadiusMm;
            double halfStep = .5 * (radiusRange / Steps);
            double arcMmPerSector = options.LinearVelocityMmPerSecond / SectorsPerSecond;
            FrameLengthMm = arcMmPerSector / CdRgbkPcmEncoder.FramesPerSector;
            double trackLength = options.Sectors * arcMmPerSector;
            var shape = new double[Steps + 1];
            for (int index = 0; index <= Steps; index++)
            {
                double x = (double)index / Steps;
                _radii[index] = options.InnerRadiusMm + radiusRange * x;
                shape[index] = 1 + x * (options.PitchLinear + x * (options.PitchQuadratic + x * options.PitchCubic));
            }

            double thinLength = 0;
            for (int index = 1; index <= Steps; index++)
                thinLength += (_radii[index - 1] / shape[index - 1] + _radii[index] / shape[index]) * halfStep;
            double growth = thinLength / trackLength;
            for (int iteration = 0; iteration < 3; iteration++)
            {
                IntegrateArc(shape, growth, halfStep);
                growth *= _arc[^1] / trackLength;
            }
            IntegrateArc(shape, growth, halfStep);
            double scale = trackLength / _arc[^1];
            for (int index = 1; index <= Steps; index++)
            {
                _arc[index] *= scale;
                double left = 1 / (growth * shape[index - 1]);
                double right = 1 / (growth * shape[index]);
                _angles[index] = _angles[index - 1] + (left + right) * halfStep;
            }
            OutputRadiusMm = RadiusAt(options.OutputSectors * arcMmPerSector);
        }

        private void IntegrateArc(double[] shape, double growth, double halfStep)
        {
            double previous = DerivativeAt(0, shape[0], growth);
            for (int index = 1; index <= Steps; index++)
            {
                double next = DerivativeAt(index, shape[index], growth);
                _arc[index] = _arc[index - 1] + (previous + next) * halfStep;
                previous = next;
            }
        }

        private double DerivativeAt(int index, double shape, double growth)
        {
            double slope = _radii[index] / (growth * shape);
            return Math.Sqrt(1 + slope * slope);
        }

        internal int Find(double length)
        {
            int index = Array.BinarySearch(_arc, length);
            return Math.Min(Steps - 1, index < 0 ? ~index - 1 : index);
        }

        private double RadiusAt(double length)
        {
            int interval = Find(length);
            return At(length, ref interval).Radius;
        }

        internal (double Radius, double Angle) At(double length, ref int interval)
        {
            while (interval + 1 < Steps && length >= _arc[interval + 1])
                interval++;
            double width = _arc[interval + 1] - _arc[interval];
            double offset = length - _arc[interval];
            double radius = (_radii[interval + 1] - _radii[interval]) / width * offset + _radii[interval];
            double angle = (_angles[interval + 1] - _angles[interval]) / width * offset + _angles[interval];
            return (radius, angle);
        }
    }
}
