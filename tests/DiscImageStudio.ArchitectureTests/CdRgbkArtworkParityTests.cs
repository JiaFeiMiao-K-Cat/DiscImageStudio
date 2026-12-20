using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;

internal static class CdRgbkArtworkParityTests
{
    private const string CompositeSha256 = "10fb8164ec8da9cde6b19611248f65ad9aef0c4dc77be4ee5ac17aa0d870435c";
    private const string OptimizedPcmSha256 = "e2dec5980d056f496b64596bedbfb6e124869de803e94a94181730ec3bc1a5c8";
    private const string ArchivedPcmSha256 = "737039555345b9ef01025efaa92d87a123b286e7bf8f4aa5dcc2f5bfd21b04e9";
    private const string PaletteId = "43480-rgbk-20deg-v4";
    private const int SampleBytes = 4;
    private const int WindowSectors = 3;
    private const int WindowBytes = WindowSectors * CdDiscParameters.BytesPerSector;
    private const int ReadOffsetSamples = -133;

    internal static void Run(string compositePath, string artifactDirectory, string? archivedDirectory = null)
    {
        using ArchivedRgbkComposite optimizedSource = ArchivedRgbkComposite.Create(compositePath, CompositeSha256, outputSide: 4096);

        CdDiscPresetDefinition preset = DiscPresetJsonStore.LoadBuiltIn().CdPresets.Single(preset =>
            preset.Id == "verbatim-cd-rw-43480");
        CdDiscParameters options = new(preset.InnerRadiusMm, preset.OuterRadiusMm, preset.Sectors,
            LinearVelocityMmPerSecond: preset.LinearVelocityMmPerSecond, PitchLinear: preset.PitchLinear,
            PitchQuadratic: preset.PitchQuadratic, PitchCubic: preset.PitchCubic, UsableSectors: preset.UsableSectors);

        string recording = Path.Combine(artifactDirectory, "recording");
        using JsonDocument generated = ReadReport(recording, "generated.json");
        JsonElement reference = generated.RootElement;
        using JsonDocument palette = ReadReport(artifactDirectory, "palette.json");
        JsonElement design = palette.RootElement;
        string? strategy = design.GetProperty("circ_strategy").GetString();
        double incidence = design.GetProperty("angle_from_normal_deg").GetDouble();
        int delay = design.GetProperty("geometry_delay_frames").GetInt32();
        if (reference.GetProperty("sectors").GetInt64() != options.OutputSectors
            || reference.GetProperty("pcm_bytes").GetInt64() != options.TotalBytes
            || reference.GetProperty("pcm_sha256").GetString() != OptimizedPcmSha256
            || strategy != "protect-ranked-interior" || reference.GetProperty("strategy").GetString() != strategy
            || incidence != 20 || CdRgbkStreamingGenerator.ReferenceIncidenceDegrees != incidence
            || delay != 111 || CdRgbkStreamingGenerator.LegacyPlacementDelayFrames != delay)
        {
            throw new InvalidDataException("Expected the recording reference for the 20-degree 43480 artwork.");
        }

        long[] centers = reference.GetProperty("sample_centers_lba").EnumerateArray()
            .Select(center => center.GetInt64()).ToArray();
        if (centers.Length != 9 || centers[0] != 300 || centers[^1] != 358000)
            throw new InvalidDataException("Expected nine sampled windows across the optimized 43480 burn.");
        PcmSample[] samples = ReadSamples(recording, "cdda-verified.json", options.TotalBytes, centers, centers.Length);
        using var output = new ArtworkPcmHashStream(samples);
        // The recorded disc predates sampling individual F2 slots.
        CdGenerationSummary summary = CdRgbkStreamingGenerator.GenerateFrameReference(optimizedSource.PngPath, output, options);
        VerifyStream(output, summary, options, samples.Length, OptimizedPcmSha256);
        VerifyWaveAndPreview(optimizedSource.PngPath, options);

        if (archivedDirectory is not null)
            VerifyArchivedPalette(compositePath, archivedDirectory, options);

        Console.WriteLine($"cd-rgbk-artwork: passed ({samples.Length} historical readback windows, {summary.Sectors:N0} segmented WAV/stream sectors)");
    }

    private static void VerifyArchivedPalette(string compositePath, string directory, CdDiscParameters options)
    {
        using JsonDocument supply = ReadReport(directory, "supply.json");
        JsonElement production = supply.RootElement.GetProperty("production");
        if (production.GetProperty("sectors").GetInt64() != options.OutputSectors
            || production.GetProperty("pcmBytes").GetInt64() != options.TotalBytes
            || production.GetProperty("pcmSha256").GetString() != ArchivedPcmSha256)
        {
            throw new InvalidDataException("Expected the reference report for the corrected 43480 artwork.");
        }

        long[] centers = [300, 1234, 12999, 50711, 90230, 131007, 178805, 223456, 277035, 310541, 349998];
        PcmSample[] samples = ReadSamples(directory, "readback.json", options.TotalBytes, centers, totalWindows: 12);
        using var output = new ArtworkPcmHashStream(samples);
        byte[] archivedPalette = File.ReadAllBytes(Path.Combine(directory, "palette.pcm"));
        CdGenerationSummary summary = CdRgbkStreamingGenerator.GenerateWithPalette(compositePath, output, options, archivedPalette);
        VerifyStream(output, summary, options, samples.Length, ArchivedPcmSha256);
    }

    private static void VerifyStream(ArtworkPcmHashStream output, CdGenerationSummary summary, CdDiscParameters options,
        int sampleCount, string expectedHash)
    {
        string hash = output.Finish();
        if (summary.Sectors != options.OutputSectors || summary.BytesWritten != options.TotalBytes || !summary.Interleaved
            || output.Length != options.TotalBytes || output.MatchedSamples != sampleCount || hash != expectedHash)
        {
            throw new InvalidDataException($"CD RGBK stream expected {expectedHash}, got {hash} "
                + $"with {output.MatchedSamples}/{sampleCount} matched readback windows.");
        }
    }

    private static void VerifyWaveAndPreview(string compositePath, CdDiscParameters options)
    {
        string directory = Directory.CreateTempSubdirectory("cd-rgbk-parity-").FullName;
        string wavePath = Path.Combine(directory, "optimized.wav");
        string cuePath = Path.ChangeExtension(wavePath, ".cue");
        string metadataPath = CdTrackMetadata.PathFor(wavePath);
        string sourcePath = Path.Combine(directory, "tones.png");
        string previewPath = Path.Combine(directory, "preview.png");
        try
        {
            VerifyPreview(sourcePath, previewPath, options);
            using var direct = new ArtworkPcmHashStream([]);
            CdRgbkStreamingGenerator.Generate(compositePath, direct, options);
            string expectedHash = direct.Finish();
            if (direct.Length != options.TotalBytes || expectedHash == OptimizedPcmSha256)
                throw new InvalidDataException("Expected the complete slot-sampled track for the detailed composite.");
            CdGenerationSummary summary = CdRgbkTrackExporter.ExportWave(compositePath, wavePath, options);
            CdTrackMetadata? metadata = CdTrackMetadata.TryLoad(wavePath);
            if (metadata is not { IsRgbk: true, PaletteId: PaletteId }
                || metadata.CreateParameters() != options || summary.CueSheetPath != cuePath
                || !File.ReadAllText(cuePath).Contains("INDEX 01 00:00:00", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Expected the optimized RGBK palette, geometry and single-track cue in the WAV export.");
            }

            using FileStream wave = File.OpenRead(wavePath);
            (long offset, long length) = CdWaveFile.ReadAudioRange(wave);
            if (offset != CdWaveFile.HeaderBytes || length != options.TotalBytes || wave.Length != offset + length)
                throw new InvalidDataException("The exported WAV does not contain the calibrated full-length PCM track.");
            wave.Position = offset;
            string hash = Convert.ToHexStringLower(SHA256.HashData(wave));
            if (hash != expectedHash)
                throw new InvalidDataException($"CD RGBK WAV expected stream PCM {expectedHash}, got {hash}.");
        }
        finally
        {
            foreach (string path in new[] { wavePath, cuePath, metadataPath, sourcePath, previewPath })
                File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static void VerifyPreview(string sourcePath, string previewPath, CdDiscParameters options)
    {
        const int side = 64;
        var pixels = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                Span<byte> pixel = pixels.AsSpan((y * side + x) * 4, 4);
                pixel[..3].Fill(x < side / 2 ? (byte)0 : (byte)255);
                pixel[3] = 255;
            }
        }
        RasterCodec.SavePng(sourcePath, side, side, pixels, grayscale: false);
        CdRgbkStreamingGenerator.RenderPreview(sourcePath, previewPath, options, side);
        BgraRaster preview = RasterCodec.LoadBgra32(previewPath);
        ReadOnlySpan<byte> black = preview.Pixels.AsSpan((side / 2 * side + 8) * 4, 4);
        ReadOnlySpan<byte> white = preview.Pixels.AsSpan((side / 2 * side + 55) * 4, 4);
        // Model K adapted to the optimized white gives sRGB (121, 46, 209).
        if (preview.Width != side || preview.Height != side
            || Math.Abs(black[0] - 209) > 1 || Math.Abs(black[1] - 46) > 1 || Math.Abs(black[2] - 121) > 1
            || black[3] != 255 || !white.SequenceEqual(new byte[] { 255, 255, 255, 255 })
            || preview.Pixels[(side / 2 * side + side / 2) * 4 + 3] != 0)
        {
            throw new InvalidDataException("CD RGBK preview does not reproduce the optimized white and K responses on the calibrated annulus.");
        }
    }

    private static JsonDocument ReadReport(string directory, string fileName)
        => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, fileName)));

    private static PcmSample[] ReadSamples(string directory, string name, long totalBytes, long[] centers, int totalWindows)
    {
        using JsonDocument readback = ReadReport(directory, name);
        JsonElement report = readback.RootElement;
        if (report.GetProperty("byte_order").GetString() != "native"
            || report.GetProperty("read_radius_sectors").GetInt32() != 1
            || report.GetProperty("offset_stereo_samples").GetInt32() != ReadOffsetSamples
            || report.GetProperty("matched_windows").GetInt32() != centers.Length
            || report.GetProperty("total_windows").GetInt32() != totalWindows)
        {
            throw new InvalidDataException("Expected the aligned 43480 readback report.");
        }

        PcmSample[] samples = report.GetProperty("windows").EnumerateArray()
            .Where(row => row.GetProperty("matches_common_alignment").GetBoolean())
            .Select(row => new PcmSample(row.GetProperty("center_lba").GetInt64(),
                row.GetProperty("read_bytes").GetInt32(),
                Convert.FromHexString(row.GetProperty("actual_sha256").GetString()!)))
            .OrderBy(sample => sample.CenterLba).ToArray();
        if (!samples.Select(sample => sample.CenterLba).SequenceEqual(centers)
            || samples.Any(sample => sample.ReadBytes != WindowBytes || sample.Digest.Length != 32
                || sample.Offset < 0 || sample.End > totalBytes))
        {
            throw new InvalidDataException("Expected matched sample windows spanning the 43480 CD burn.");
        }
        return samples;
    }

    private sealed record PcmSample(long CenterLba, int ReadBytes, byte[] Digest)
    {
        // The drive returned three sectors around each center, with the common stereo-sample offset.
        internal long Offset => (CenterLba - 1) * CdDiscParameters.BytesPerSector + ReadOffsetSamples * SampleBytes;
        internal long End => Offset + ReadBytes;
    }

    private sealed class ArtworkPcmHashStream(PcmSample[] samples) : Stream
    {
        private readonly IncrementalHash _payloadHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly IncrementalHash _sampleHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _written;

        internal int MatchedSamples { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position { get => _written; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            long end = _written + buffer.Length;
            _payloadHash.AppendData(buffer);
            while (MatchedSamples < samples.Length && samples[MatchedSamples].Offset < end)
            {
                PcmSample sample = samples[MatchedSamples];
                int startOffset = (int)Math.Max(0, sample.Offset - _written);
                int endOffset = (int)Math.Min(buffer.Length, sample.End - _written);
                _sampleHash.AppendData(buffer[startOffset..endOffset]);
                if (sample.End > end) break;
                if (!_sampleHash.GetHashAndReset().AsSpan().SequenceEqual(sample.Digest))
                    throw new InvalidDataException($"Mismatched CD RGBK readback window centered at LBA {sample.CenterLba}.");
                MatchedSamples++;
            }
            _written = end;
        }

        internal string Finish() => Convert.ToHexStringLower(_payloadHash.GetHashAndReset());
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _payloadHash.Dispose();
                _sampleHash.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
