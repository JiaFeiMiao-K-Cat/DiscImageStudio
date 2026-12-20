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
        int tested = 0;
        foreach (var p in DiscPresetJsonStore.LoadBuiltIn().DvdPresets)
        {
            var options = new DvdStreamingOptions(p.TotalSectors, p.InnerRadiusMm, p.OuterRadiusMm,
                p.ChannelBitLengthNm, StartAngleDegrees: -37.25, PitchLinear: p.PitchLinear,
                PitchQuadratic: p.PitchQuadratic, PitchCubic: p.PitchCubic, UsableSectors: p.UsableSectors);
            if (!DvdRgbkStreamingGenerator.IsSupported(options)) continue;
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
            tested++;
        }
        if (tested < 4) throw new InvalidDataException("Missing calibrated DVD RGBK presets.");
        Console.WriteLine($"dvd-rgbk-segments: passed ({tested} presets, exact word positions and flat fields)");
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
