using System.Buffers.Binary;
using System.IO;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;
using DiscImageStudio.ImageIO;
using DvdImageSolver.Encoding;

internal static class DvdRgbkSegmentTests
{
    private const double BitMm = 0.0001333;
    private static readonly byte[][] Motifs =
    [
        Convert.FromHexString("C78271B9D8"), Convert.FromHexString("FDB7B0975C9A9866"),
        Convert.FromHexString("6F94BFCE6798BBC666"), Convert.FromHexString("9EEE")
    ];

    internal static void Run()
    {
        const int side = 1536, width = side + 8;
        uint[] colors = [0xff000000, 0xffffffff, 0xffff0000, 0xff00ff00, 0xff0000ff, 0x8040ffc0, 0x00ffffff];
        var pixels = new byte[width * side * 4];
        for (int y = 0; y < side; y++)
        for (int x = 0; x < width; x++)
            BinaryPrimitives.WriteUInt32LittleEndian(pixels.AsSpan((y * width + x) * 4),
                colors[(x + side * colors.Length - y) % colors.Length]);
        var source = new BgraRaster(width, side, pixels);
        var presets = DiscPresetJsonStore.LoadBuiltIn().DvdPresets;
        foreach (var p in presets)
        {
            var options = new DvdStreamingOptions(p.TotalSectors, p.InnerRadiusMm, p.OuterRadiusMm,
                p.ChannelBitLengthNm, StartAngleDegrees: -37.25, PitchLinear: p.PitchLinear,
                PitchQuadratic: p.PitchQuadratic, PitchCubic: p.PitchCubic, UsableSectors: p.UsableSectors);
            var project = new ProjectGeometry(p.InnerRadiusMm, p.OuterRadiusMm, p.TotalSectors,
                p.PitchLinear, p.PitchQuadratic, p.PitchCubic, p.UsableSectors);
            if (!DvdRgbkStreamingGenerator.IsSupported(options) || !DvdRgbkStreamingGenerator.IsSupportedGeometry(project))
                throw new InvalidDataException($"DVD RGBK rejected built-in preset {p.Id}.");
            var map = new DvdRgbkColorMap(source, options.SamplingImageOuterRadiusMm);
            var sampler = new DvdRgbkStreamingGenerator.TextureSampler(options, map);
            var geometry = DvdTrackGeometry.Create(p.InnerRadiusMm, p.OuterRadiusMm,
                p.TotalSectors * (38688 * BitMm), p.PitchLinear, p.PitchQuadratic, p.PitchCubic);
            int count = (int)(options.OutputSectors / 16);
            byte[] actual = new byte[32768];
            foreach (int block in new[] { 0, count / 2, count - 1 })
            {
                sampler.FillScrambledBlock(block, actual);
                CheckWords(block, actual, options, geometry, map);
            }

            var flat = new DvdRgbkColorMap(new BgraRaster(2, 2, Enumerable.Repeat((byte)207, 16).ToArray()),
                options.SamplingImageOuterRadiusMm);
            byte[] reference = new byte[32768];
            new DvdRgbkStreamingGenerator.TextureSampler(options, flat, frameReference: true)
                .FillScrambledBlock(count / 2, reference);
            new DvdRgbkStreamingGenerator.TextureSampler(options, flat).FillScrambledBlock(count / 2, actual);
            if (!actual.AsSpan().SequenceEqual(reference))
                throw new InvalidDataException("A flat DVD RGBK field changed motif or dither phase.");
        }
        CheckGeometryValidation();
        Console.WriteLine($"dvd-rgbk-segments: passed ({presets.Count} presets, exact word positions and flat fields)");
    }

    private static void CheckGeometryValidation()
    {
        var custom = new ProjectGeometry(24.013, 37.995, 714_544, PitchLinear: 0.00012, UsableSectors: 713_920);
        var options = new DvdStreamingOptions((uint)custom.Sectors, custom.InnerRadiusMm, custom.OuterRadiusMm,
            PitchLinear: custom.PitchLinear, UsableSectors: (uint?)custom.UsableSectors);
        if (!DvdRgbkStreamingGenerator.IsSupportedGeometry(custom) || !DvdRgbkStreamingGenerator.IsSupported(options))
            throw new InvalidDataException("A recalibrated mini DVD with a shorter writable region must support RGBK.");

        if (DvdRgbkStreamingGenerator.IsSupported(options with { ReadCompatibility = true })
            || DvdRgbkStreamingGenerator.IsSupported(options with { ChannelBitLengthNm = 134 })
            || DvdRgbkStreamingGenerator.IsSupported(options with { UsableSectors = 713_919 })
            || DvdRgbkStreamingGenerator.IsSupportedGeometry(custom with { UsableSectors = custom.Sectors + 16 })
            || DvdRgbkStreamingGenerator.IsSupportedGeometry(custom with { InnerRadiusMm = custom.OuterRadiusMm })
            || DvdRgbkStreamingGenerator.IsSupportedGeometry(custom with { OuterRadiusMm = double.NaN })
            || DvdRgbkStreamingGenerator.IsSupportedGeometry(custom with { Sectors = custom.Sectors + (1L << 32) }))
            throw new InvalidDataException("DVD RGBK accepted incompatible options or invalid project geometry.");
    }

    private static void CheckWords(int block, byte[] actual, DvdStreamingOptions options,
        DvdTrackGeometry geometry, DvdRgbkColorMap map)
    {
        // Reconstruct the channel address independently, walking payload bytes
        // and skipping the sector header, SYNCs, PI, EDC and PO gaps.
        double start = block * (DvdEccBlockEncoder.ChannelBitsPerBlock * BitMm);
        double rotation = options.StartAngleDegrees * (Math.PI / 180);
        int mixed = 0, previous = -1;
        double threshold = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            int n = i % 2048 + 12, col = n % 172, word = col % 91;
            int frame = i / 2048 * 26 + n / 172 * 2 + col / 91;
            int firstBit = frame * 1488 + 32;
            if (word == 0 || i % 2048 == 0)
            {
                int end = col < 91 ? 91 : n / 172 == 11 ? 77 : 81;
                double turns = geometry.AtArcLengthFast(start + (firstBit + (word + end) * 8) * BitMm).Angle / Math.Tau;
                int track = (int)turns;
                double lattice = track * 0.754877666246693 + (int)((turns - track) * 4096) * 0.569840290998053;
                threshold = (lattice - Math.Floor(lattice)) * 255;
                previous = -1;
            }
            var (radius, angle) = geometry.AtArcLengthFast(start + (firstBit + word * 16 + 8) * BitMm);
            var (sin, cos) = Math.SinCos(angle + rotation);
            uint mix = map.Sample(radius * cos, radius * sin);
            int texture = 0;
            double remaining = threshold;
            while (texture < 3 && remaining >= (byte)mix)
            {
                remaining -= (byte)mix;
                mix >>= 8;
                texture++;
            }
            byte[] motif = Motifs[texture];
            if (actual[i] != motif[col % motif.Length])
                throw new InvalidDataException($"DVD RGBK position or phase mismatch at block {block}, payload {i}.");
            if (previous >= 0 && previous != texture) mixed++;
            previous = texture;
        }
        if (mixed == 0) throw new InvalidDataException("DVD RGBK missed all intra-frame edges.");
    }
}
