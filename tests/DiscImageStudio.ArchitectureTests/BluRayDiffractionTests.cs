using System.IO;
using DiscImageStudio.BluRay;
using DiscImageStudio.BluRay.Encoding;

internal static class BluRayDiffractionTests
{
    internal static void Run()
    {
        TestSystematicFramesRoundTrip();
        TestBisConstraintAndHandoff();
        TestStreamingSlices();
        TestPhaseBalance();
        TestRedPhaseDecorrelation();
        TestCalibratedAreaMix();
        Console.WriteLine("blu-ray-diffraction: passed (inverse EDC and LDC, actual BIS, continuous DC state, deterministic slices, phase balance, color mix)");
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

    private static void TestStreamingSlices()
    {
        BluRayDiscParameters disc = BluRayDiscPreset.Find("bd-re-verbatim-43614").CreateParameters()
            .WithPhysicalLayout(0x120000, 11_826_176);
        BluRayDiffractionArtwork artwork = BluRayDiffractionArtwork.FromBgra32(disc, 2, 2,
            [0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255, 0, 0, 0, 255]);
        using MemoryStream twoClusters = new();
        using MemoryStream secondCluster = new();
        BluRayStreamingSummary summary = BluRayDiffractionStreamingGenerator.GenerateToStream(twoClusters, new(disc, 0, 64), artwork);
        BluRayDiffractionStreamingGenerator.GenerateToStream(secondCluster, new(disc, 32, 32), artwork);
        Require(summary.BytesWritten == 2 * BluRayEccEncoder.PayloadBytes && twoClusters.Length == summary.BytesWritten,
            "raw stream emits the requested length");
        Require(twoClusters.GetBuffer().AsSpan(BluRayEccEncoder.PayloadBytes, BluRayEccEncoder.PayloadBytes)
            .SequenceEqual(secondCluster.ToArray()), "a slice matches the exact bytes in the full ordered stream");
        var patterns = new BluRayDiffractionPattern[BluRayDiffractionEncoder.DesignedFrames];
        var expected = new byte[BluRayEccEncoder.PayloadBytes];
        artwork.FillClusterPatterns(0, patterns);
        var cluster = BluRayDiffractionEncoder.Prepare(patterns, 0x120000, CancellationToken.None);
        var state = BluRayDiffractionEncoder.Complete(cluster, default, expected, CancellationToken.None);
        artwork.FillClusterPatterns(32, patterns);
        cluster = BluRayDiffractionEncoder.Prepare(patterns, 0x120020, CancellationToken.None);
        BluRayDiffractionEncoder.Complete(cluster, state, expected, CancellationToken.None);
        Require(expected.AsSpan().SequenceEqual(secondCluster.ToArray()), "the drive-mapped PSN is used for a slice");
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
