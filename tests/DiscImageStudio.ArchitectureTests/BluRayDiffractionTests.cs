using System.IO;
using DiscImageStudio.BluRay;
using DiscImageStudio.BluRay.Encoding;

internal static class BluRayDiffractionTests
{
    internal static void Run()
    {
        TestChannelAgainstGreedyEncoder();
        TestSystematicFramesRoundTrip();
        TestBisConstraintAndHandoff();
        TestBlockSampling();
        TestUniformFrames();
        TestMixedFrameBits();
        TestStreamingSlices();
        TestStreamingInterruptions();
        TestPhaseBalance();
        TestRedPhaseDecorrelation();
        TestCalibratedAreaMix();
        Console.WriteLine("blu-ray-diffraction: passed (greedy DC and NRZI, 16K edges, uniform frames, inverse EDC and LDC, actual BIS, continuous DC state, ordered output, cancellation, phase balance, color mix)");
    }

    private static void TestChannelAgainstGreedyEncoder()
    {
        // Cover two sync cycles, including PoA lookahead after the final frame.
        var random = new Random(53851);
        var frame = new byte[BluRayEccEncoder.EccBytesPerFrame];
        var next = new byte[frame.Length];
        Span<byte> levels = stackalloc byte[BluRayRecordingFrameEncoder.ChannelBitsPerFrame];
        Span<byte> controls = stackalloc byte[BluRayRecordingFrameEncoder.DcControlBitsPerFrame];
        for (int i = BluRayEccEncoder.RecordingFrames - 62; i < BluRayEccEncoder.RecordingFrames; i++)
        {
            if (i % 3 == 0) Array.Fill(frame, (byte)((i % 4) * 0x55));
            else random.NextBytes(frame);
            random.NextBytes(next);
            ReadOnlySpan<byte> following = i + 1 == BluRayEccEncoder.RecordingFrames ? default : next;
            var entry = new BluRayDiffractionChannelState(i % 4 == 0 ? 0 : random.Next(-96, 97),
                (byte)(i & 1), (i & 2) != 0, (byte)((i >> 2) & 1));
            var reference = BluRayGreedyDcControlEncoder.Encode(frame, i % 31, following,
                entry.Terminated, entry.Level, entry.DigitalSum);
            var expected = new BluRayDiffractionChannelState((int)reference.FinalDigitalSum,
                reference.Frame.FinalChannelLevel, reference.Frame.UsedTermination, reference.Frame.ModulationBits[^1]);
            var detailed = BluRayDiffractionChannel.AdvanceFrame(frame, i, following, entry, levels, controls);
            var fast = BluRayDiffractionChannel.AdvanceFrame(frame, i, following, entry);
            Require(controls.SequenceEqual(reference.DcControlBits) && levels.SequenceEqual(reference.Frame.ChannelLevels),
                $"DC decisions and all NRZI levels match the whole-frame greedy encoder at frame {i}");
            Require(detailed == expected && fast == expected, $"both replay paths preserve the channel state at frame {i}");
        }
    }

    private static void TestSystematicFramesRoundTrip()
    {
        BluRayDiffractionPattern[] palette = Enum.GetValues<BluRayDiffractionPattern>();
        BluRayDiffractionPattern[] frames = Enumerable.Range(0, BluRayDiffractionEncoder.DesignedFrames)
            .Select(i => palette[i % palette.Length]).ToArray();
        byte[] payload = new byte[BluRayEccEncoder.PayloadBytes];
        foreach (uint psn in new[] { 0x100000u, 0x120000u, 0xCA73E0u })
        {
            var cluster = BluRayDiffractionEncoder.Prepare(frames, psn, CancellationToken.None);
            var state = BluRayDiffractionEncoder.Complete(cluster, default, payload, CancellationToken.None);
            VerifyForwardEncoding(cluster, default, state, payload);
        }
    }

    private static void TestBisConstraintAndHandoff()
    {
        Span<byte> defaultRow = stackalloc byte[152];
        Span<byte> addressRow = stackalloc byte[152];
        BluRayDiffractionTemplates.CopyFrame(BluRayDiffractionPattern.Dark, 0, [0, 0, 0], defaultRow);
        BluRayDiffractionTemplates.CopyFrame(BluRayDiffractionPattern.Dark, 0, [0xFF, 0x83, 0x17], addressRow);
        Require(!defaultRow.SequenceEqual(addressRow), "real BIS constraints influence the solved LDC bits");

        var patterns = new BluRayDiffractionPattern[BluRayDiffractionEncoder.DesignedFrames];
        Array.Fill(patterns, BluRayDiffractionPattern.Dark);
        var payload = new byte[BluRayEccEncoder.PayloadBytes];
        BluRayDiffractionChannelState previous = default;
        for (uint psn = 0x100000; psn < 0x100060; psn += 32)
        {
            var cluster = BluRayDiffractionEncoder.Prepare(patterns, psn, CancellationToken.None);
            var state = BluRayDiffractionEncoder.Complete(cluster, previous, payload, CancellationToken.None);
            VerifyForwardEncoding(cluster, previous, state, payload);
            previous = state;
        }

        var enteredA = BluRayDiffractionEncoder.Prepare(patterns, 0x100060, CancellationToken.None);
        var enteredB = BluRayDiffractionEncoder.Prepare(patterns, 0x100060, CancellationToken.None);
        var alternate = new BluRayDiffractionChannelState(-8, 1);
        BluRayDiffractionEncoder.Complete(enteredA, default, payload, CancellationToken.None);
        var changed = BluRayDiffractionEncoder.Complete(enteredB, alternate, payload, CancellationToken.None);
        VerifyForwardEncoding(enteredB, alternate, changed, payload);
        Require(!enteredA.Frame(0).SequenceEqual(enteredB.Frame(0)), "cluster entry state affects bridge design");
    }

    private static void VerifyForwardEncoding(BluRayDiffractionEncoder.PreparedCluster cluster,
        BluRayDiffractionChannelState initial, BluRayDiffractionChannelState actual, byte[] payload)
    {
        byte[] forward = BluRayEccEncoder.Encode(payload, cluster.Psn);
        Require(forward.AsSpan().SequenceEqual(cluster.Ecc), $"forward EDC, ECC and BIS reproduce the solved bytes at PSN {cluster.Psn:X6}");
        var expected = BluRayDiffractionChannel.AdvanceEccCluster(forward, initial);
        Require(actual == expected, $"optimized handoff agrees with actual forward encoding at PSN {cluster.Psn:X6}");
    }

    private static void TestBlockSampling()
    {
        const int size = 16384;
        const int blockBits = BluRayDiffractionTrellis.ChannelBitsPerBlock;
        const int stride = BluRayRecordingFrameEncoder.DcControlBitsPerFrame;
        const double bitsPerSector = BluRayDiscParameters.ChannelBitsPerRecordingUnit / 32.0;
        static uint Stripes(int x, int y) => ((x + y / 2) & 3) == 0 ? 0xffffffffu : 0xff000000u;
        foreach (BluRayDiscParameters disc in new[]
        {
            new BluRayDiscParameters(StartAngleDegrees: 75),
            BluRayDiscPreset.Find("bd-re-verbatim-43614").CreateParameters().WithPhysicalLayout(0x120000, 11_826_176),
            new BluRayDiscParameters(TotalSectors: 64), // custom geometry uses scalar sampling
        })
        {
            double radius = disc.OutputOuterRadiusMm;
            var geometry = new BluRayTrackGeometry(disc);
            var samples = new List<(int X, int Y)>();
            var artwork = BluRayDiffractionArtwork.FromPixelSource(disc, size, size, (x, y) =>
            {
                samples.Add((x, y));
                return Stripes(x, y);
            }, radius);
            var blocks = new BluRayDiffractionPattern[BluRayDiffractionEncoder.DesignedBlocks];
            var frames = new BluRayDiffractionPattern[BluRayDiffractionEncoder.DesignedFrames];
            artwork.FillClusterBlockPatterns(32, blocks);
            Require(samples.Count == blocks.Length, "one raster lookup per block");
            artwork.FillClusterPatterns(32, frames);
            int missed = 0;
            for (int i = 0; i < blocks.Length; i++)
            {
                double bit = BluRayDiscParameters.ChannelBitsPerRecordingUnit + BluRayRecordingUnitEncoder.RunInChannelBits
                    + (i + 0.5) * blockBits + (i % stride == 0 ? BluRayDiffractionTrellis.SyncBits / 2.0 : 0);
                BluRayTrackPoint point = geometry.AtSector(bit / bitsPerSector);
                int x = (int)(size / 2 + point.Xmm * (size / (2 * radius)));
                int y = (int)(size / 2 - point.Ymm * (size / (2 * radius)));
                Require(samples[i] == (x, y), "bounded raster lookup agrees with the exact spiral at each block");
                bool white = Stripes(x, y) == 0xffffffffu;
                Require(white == (blocks[i] != BluRayDiffractionPattern.Dark), "block target follows a one-pixel slanted line");
                if (white && frames[i / stride] == BluRayDiffractionPattern.Dark) missed++;
            }
            Require(missed > 100, "the chart exercises fine lines missed by frame centres");
        }
    }

    private static void TestUniformFrames()
    {
        var artwork = new BluRayDiffractionArtwork(new(), (_, _) => (219, 118, 147));
        var frames = new BluRayDiffractionPattern[BluRayDiffractionEncoder.DesignedFrames];
        var blocks = new BluRayDiffractionPattern[BluRayDiffractionEncoder.DesignedBlocks];
        artwork.FillClusterPatterns(0, frames);
        artwork.FillClusterBlockPatterns(0, blocks);
        for (int i = 0; i < blocks.Length; i++)
            Require(blocks[i] == frames[i / BluRayRecordingFrameEncoder.DcControlBitsPerFrame],
                "a uniform surface keeps the original frame dither");
        var original = BluRayDiffractionEncoder.Prepare(frames, 0x100000, default);
        var fine = BluRayDiffractionEncoder.PrepareBlocks(blocks, 0x100000, default);
        Require(original.Ldc.AsSpan().SequenceEqual(fine.Ldc), "flat frames retain their full optimized templates");
    }

    private static void TestMixedFrameBits()
    {
        const int variant = 3;
        byte[] bis = [0x86, 0xff, 0x15];
        var templates = new Dictionary<BluRayDiffractionPattern, byte[]>();
        foreach (var pattern in Enum.GetValues<BluRayDiffractionPattern>())
        {
            var row = new byte[152];
            BluRayDiffractionTemplates.CopyFrame(pattern, variant, bis, row);
            templates.Add(pattern, row);
        }

        // Independently walk the 155-byte frame, omitting BIS and assigning
        // 25 data bits to block zero and 45 to each remaining block.
        var blocks = new BluRayDiffractionPattern[BluRayRecordingFrameEncoder.DcControlBitsPerFrame];
        for (int i = 0; i < blocks.Length; i++)
            blocks[i] = i is >= 9 and <= 13 ? BluRayDiffractionPattern.Red
                : i % 2 == 0 ? BluRayDiffractionPattern.Blue : BluRayDiffractionPattern.Dark;
        byte[] mixed = new byte[152];
        BluRayDiffractionTemplates.CopyFrame(blocks, variant, bis, mixed);
        int ldc = 0;
        for (int ecc = 0; ecc < BluRayEccEncoder.EccBytesPerFrame; ecc++)
        {
            if (ecc % 39 == 38) continue;
            for (int bit = 0; bit < 8; bit++)
            {
                int offset = ecc * 8 + bit;
                int block = offset < 25 ? 0 : 1 + (offset - 25) / 45;
                int mask = 0x80 >> bit;
                Require(((mixed[ldc] ^ templates[blocks[block]][ldc]) & mask) == 0,
                    "mixed data matches its source template across DC and BIS boundaries");
            }
            ldc++;
        }
    }

    private static void TestStreamingSlices()
    {
        // Reuse the bounded workspaces with a short tail, mixing complete templates and fine details.
        const int count = 67;
        const int bytes = BluRayEccEncoder.PayloadBytes;
        BluRayDiscParameters disc = BluRayDiscPreset.Find("bd-re-verbatim-43614").CreateParameters()
            .WithPhysicalLayout(0x120000, 11_826_176);
        uint[] palette = [0xffff0000, 0xff00ff00, 0xff0000ff, 0xffffffff, 0xff000000];
        var artwork = BluRayDiffractionArtwork.FromPixelSource(disc, 16384, 16384,
            (x, y) => (x & 128) == 0 ? 0xffd16c8au : palette[(x + y * 2) % palette.Length], disc.OutputOuterRadiusMm);
        using MemoryStream stream = new(count * bytes);
        using MemoryStream secondCluster = new();
        BluRayStreamingSummary summary = BluRayDiffractionStreamingGenerator.GenerateToStream(stream, new(disc, 0, count * 32), artwork);
        BluRayDiffractionStreamingGenerator.GenerateToStream(secondCluster, new(disc, 32, 32), artwork);
        Require(summary.BytesWritten == count * bytes && stream.Length == summary.BytesWritten,
            "raw stream emits the requested length");
        Require(stream.GetBuffer().AsSpan(bytes, bytes).SequenceEqual(secondCluster.ToArray()),
            "a slice matches the exact bytes in the full ordered stream");
        var patterns = new BluRayDiffractionPattern[BluRayDiffractionEncoder.DesignedBlocks];
        var expected = new byte[bytes];
        BluRayDiffractionChannelState state = default;
        for (int i = 0; i < count; i++)
        {
            uint lba = (uint)i * BluRayDiscParameters.SectorsPerCluster;
            artwork.FillClusterBlockPatterns(lba, patterns);
            var cluster = BluRayDiffractionEncoder.PrepareBlocks(patterns, 0x120000 + lba, default);
            var end = BluRayDiffractionEncoder.Complete(cluster, state, expected, default);
            if (i < 2 || i == count - 1) VerifyForwardEncoding(cluster, state, end, expected);
            Require(stream.GetBuffer().AsSpan(i * bytes, bytes).SequenceEqual(expected),
                $"parallel stream matches sequential encoding with mapped PSN at cluster {i}");
            state = end;
        }
    }

    private static void TestStreamingInterruptions()
    {
        BluRayDiscParameters disc = new();
        BluRayStreamingOptions options = new(disc, 0, 67 * 32);
        using MemoryStream output = new();
        var broken = new BluRayDiffractionArtwork(disc, (_, _) => throw new IOException("Sample failed"),
            allowParallelSampling: true);
        try
        {
            BluRayDiffractionStreamingGenerator.GenerateToStream(output, options, broken);
            throw new InvalidOperationException("A parallel sample failure was discarded.");
        }
        catch (IOException ex) when (ex.Message == "Sample failed") { }
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions.All(e => e is IOException { Message: "Sample failed" })) { }
        Require(output.Length == 0, "a failed first cluster publishes nothing");

        var artwork = BluRayDiffractionArtwork.FromBgra32(disc, 1, 1, [0, 0, 255, 255]);
        using CancellationTokenSource stop = new();
        try
        {
            BluRayDiffractionStreamingGenerator.GenerateToStream(output, options, artwork, new StopAfterWrite(stop), stop.Token);
            throw new InvalidOperationException("Color generation ignored cancellation.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Require(output.Length == BluRayEccEncoder.PayloadBytes, "cancellation discards later prepared clusters");

        using CancellationTokenSource failed = new();
        using var sink = new FailingStream(failed);
        try
        {
            BluRayDiffractionStreamingGenerator.GenerateToStream(sink, options, artwork, cancellationToken: failed.Token);
            throw new InvalidOperationException("A write failure was discarded.");
        }
        catch (IOException ex) when (ex.Message == "Write failed") { }
    }

    private sealed class FailingStream(CancellationTokenSource stop) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            stop.Cancel();
            throw new IOException("Write failed");
        }
    }

    private sealed class StopAfterWrite(CancellationTokenSource stop) : IProgress<BluRayStreamingProgress>
    {
        public void Report(BluRayStreamingProgress value)
        {
            if (value.CompletedBytes > 0) stop.Cancel();
        }
    }

    private static void TestPhaseBalance()
    {
        for (int group = 0; group < BluRayRecordingFrameEncoder.DcControlBitsPerFrame / BluRayDiffractionTemplates.PhaseGroupBlocks; group++)
        {
            double sumSin = 0, sumCos = 0;
            for (int variant = 0; variant < BluRayDiffractionTemplates.VariantCount; variant++)
            {
                var (sin, cos) = Math.SinCos(Math.Tau * BluRayDiffractionTemplates.GratingPhase(variant, group));
                sumSin += sin;
                sumCos += cos;
            }
            Require(Math.Abs(sumSin) < 1e-12 && Math.Abs(sumCos) < 1e-12, $"phase group {group} covers a full cycle evenly");
        }
    }

    private static void TestRedPhaseDecorrelation()
    {
        const int groups = BluRayRecordingFrameEncoder.DcControlBitsPerFrame / BluRayDiffractionTemplates.PhaseGroupBlocks;
        for (int group = 0; group < groups; group++)
        for (int other = -1; other < group; other++)
        {
            double sumSin = 0, sumCos = 0;
            for (int variant = 0; variant < BluRayDiffractionTemplates.VariantCount; variant++)
            {
                double phase = BluRayDiffractionTemplates.GratingPhase(variant, group, decorrelateGroups: true);
                if (other >= 0)
                    phase -= BluRayDiffractionTemplates.GratingPhase(variant, other, decorrelateGroups: true);
                var (sin, cos) = Math.SinCos(Math.Tau * phase);
                sumSin += sin;
                sumCos += cos;
            }
            Require(Math.Abs(sumSin) < 1e-12 && Math.Abs(sumCos) < 1e-12,
                $"red template phase group {group} balances against group {other}");
        }
    }

    private static void TestCalibratedAreaMix()
    {
        var (red, green, blue, yellow) = BluRayDiffractionArtwork.MixLinearSrgb(1, 1, 1);
        Require(red < 0.03 && green < 0.03 && blue is > 0.39 and < 0.43 && yellow is > 0.55 and < 0.61,
            "white uses the calibrated blue and yellow complement");
        Require(Math.Abs(1 - red - green - blue - yellow) < 1e-8, "white uses the full area");
        var (grayRed, grayGreen, grayBlue, grayYellow) = BluRayDiffractionArtwork.MixLinearSrgb(0.5, 0.5, 0.5);
        Require(Math.Abs(0.5 * red - grayRed) < 1e-8 && Math.Abs(0.5 * green - grayGreen) < 1e-8
            && Math.Abs(0.5 * blue - grayBlue) < 1e-8 && Math.Abs(0.5 * yellow - grayYellow) < 1e-8,
            "neutral gray preserves the white mixture while scaling the area");
        Require(BluRayDiffractionArtwork.MixLinearSrgb(0, 0, 0) == (0.0, 0.0, 0.0, 0.0), "black uses only the dark pattern");
        Require(BluRayDiffractionArtwork.MixLinearSrgb(1, 0, 0).Yellow < 1e-12, "yellow aids only colors with a substitutable mixture");
        foreach ((double r, double g, double b) in new[] { (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (1.0, 0.0, 1.0) })
        {
            var (areaR, areaG, areaB, areaY) = BluRayDiffractionArtwork.MixLinearSrgb(r, g, b);
            Require(areaR >= 0 && areaG >= 0 && areaB >= 0 && areaY >= 0 && areaR + areaG + areaB + areaY <= 1 + 1e-12,
                $"out-of-gamut color {r},{g},{b} yields physical areas");
        }
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException($"Blu-ray diffraction: {detail}");
    }
}
