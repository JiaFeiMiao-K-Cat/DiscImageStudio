using DiscImageStudio.Core.Calibration;

internal static class CalibrationAngleSweepArtworkTests
{
    internal static void Run()
    {
        Check(new(CalibrationDiscKind.Cd, 24.5, 56.8, 359848, 1200));
        Check(new(CalibrationDiscKind.Dvd, 24.1, 58.1, 2297888, 133.3, PitchCubic: .002));
        Check(new(CalibrationDiscKind.BluRay, 24, 58, 12219392, 74.5,
            DrawingStartSector: 32 * 1200, DrawingEndSectorExclusive: 32 * 343001));
        Check(new(CalibrationDiscKind.Cd, 24.5, 38, 94500, 1200));
        Check(new(CalibrationDiscKind.Dvd, 24, 38, 714544, 133.3));
        Check(new(CalibrationDiscKind.BluRay, 24, 38, 3804288, 74.5,
            DrawingStartSector: 32 * 1200, DrawingEndSectorExclusive: 32 * 118000));
        CheckCdUsableBoundary();
    }

    private static void CheckCdUsableBoundary()
    {
        foreach (var p in new[] {
            new CalibrationParameters(CalibrationDiscKind.Cd, 24.5, 56.8, 359849, 1200),
            new CalibrationParameters(CalibrationDiscKind.Cd, 24.5, 38, 94500, 1200),
        })
        {
            // A previously created full-track target must not be silently clipped to
            // the shorter medium. A fresh target uses the new address span throughout.
            long writable = p.Sectors == 94500 ? 89998 : 340000;
            var limited = p with { UsableSectors = writable };
            var artwork = CalibrationWideBandPattern.CoarseArtwork(limited)
                ?? throw new InvalidOperationException("Usable CD area should support coarse calibration.");
            var target = CalibrationTarget.Create(limited, artwork: artwork);
            var restored = CalibrationSessionJson.Deserialize(CalibrationSessionJson.Serialize(new(target, []))).Target;
            var outer = restored.VisibleRings[^1];
            double q = .955 * writable / p.Sectors;
            double expected = Math.Sqrt((1 - q) * p.InnerRadiusMm * p.InnerRadiusMm + q * p.OuterRadiusMm * p.OuterRadiusMm);
            Require(restored.SchemaVersion == 18 && restored.CdBandSectors == writable
                && Math.Abs(outer.InnerRadiusMm + outer.WidthMm - expected) < 1e-9
                && restored.HasCompleteWideBands && restored.VisibleRings.SequenceEqual(target.VisibleRings),
                "CD outer edge follows 95.5% of the frozen usable span");
            var observations = restored.VisibleRings.SelectMany((ring, i) => new[] {
                new CalibrationRingObservation(i, ring.InnerRadiusMm),
                new CalibrationRingObservation(i + 3, ring.InnerRadiusMm + ring.WidthMm) }).ToArray();
            var fit = CalibrationRingFitter.Fit(restored, observations);
            Require(fit.Succeeded && fit.BestParameters is { } values
                && Math.Abs(values.InnerRadiusMm - p.InnerRadiusMm) < 1e-5
                && Math.Abs(values.OuterRadiusMm - p.OuterRadiusMm) < 1e-5,
                "the fit still recovers the complete CD track from a shorter drawing");

            foreach (var mode in new[] { CalibrationArtwork.WideAddressBands, CalibrationArtwork.AngleSweepBands })
            {
                var full = CalibrationTarget.Create(p, artwork: mode);
                var old = new CalibrationTarget(full.SchemaVersion, full.Id, limited,
                    full.Options, full.Cells, mode);
                var legacy = CalibrationSessionJson.Deserialize(CalibrationSessionJson.Serialize(new(old, []))).Target;
                Require(legacy.CdBandSectors == p.Sectors && legacy.VisibleRings.SequenceEqual(full.VisibleRings)
                    && !legacy.HasCompleteWideBands, "old CD sessions keep their original full-track addresses");
            }
            Require(CalibrationWideBandPattern.CoarseArtwork(p with { UsableSectors = 20 }) is null,
                "an isolated patch cannot carry a usable coarse target");
        }
    }

    private static void Check(CalibrationParameters p)
    {
        var old = CalibrationTarget.Create(p, artwork: CalibrationArtwork.WideAddressBands);
        var target = CalibrationTarget.Create(p, artwork: CalibrationArtwork.AngleSweepBands);
        var reloaded = CalibrationSessionJson.Deserialize(CalibrationSessionJson.Serialize(new(target, []))).Target;
        var sampler = new CalibrationAngleSweepSampler(reloaded);
        bool compact = p.OuterRadiusMm <= 40;
        Require(reloaded.HasAngleSweep && reloaded.HasWideAddressBands && !reloaded.HasCrossArms
            && reloaded.SchemaVersion == (compact ? 17 : 13) && target.VisibleRings.SequenceEqual(reloaded.VisibleRings)
            && target.WideBandSectorRanges.SequenceEqual(reloaded.WideBandSectorRanges)
            && old.VisibleRings.SequenceEqual(reloaded.VisibleRings) != compact,
            "preserve the original full-size boundaries and freeze the three wider 8 cm bands");
        if (compact)
        {
            Require(reloaded.WideAddressBands.SequenceEqual(new CalibrationAddressBand[] {
                new(25, 255), new(310, 580), new(650, 955) })
                && reloaded.VisibleRings.All(r => r.WidthMm >= 3.5)
                && reloaded.CanMeasureWideBandsAt(40) && !reloaded.CanMeasureWideBandsAt(60),
                "compact stations provide enough radial samples and require a matching photograph");
            var narrow = p with { OuterRadiusMm = 35 };
            Require(CalibrationWideBandPattern.CoarseArtwork(narrow) == CalibrationArtwork.WideAddressBands
                && CalibrationWideBandPattern.CoarseArtwork(p with { OuterRadiusMm = 26 }) is null,
                "narrower annuli keep a six-edge fallback only while all three bands are measurable");
            var fallback = CalibrationTarget.Create(narrow, artwork: CalibrationArtwork.WideAddressBands);
            var radial = CalibrationRingFitter.Fit(fallback, fallback.VisibleRings.SelectMany((ring, i) =>
                new[] { new CalibrationRingObservation(i, ring.InnerRadiusMm),
                    new CalibrationRingObservation(i + 3, ring.InnerRadiusMm + ring.WidthMm) }).ToArray());
            Require(radial.Succeeded && radial.BestParameters is { } fit
                && Math.Abs(fit.InnerRadiusMm - narrow.InnerRadiusMm) < 1e-5
                && Math.Abs(fit.OuterRadiusMm - narrow.OuterRadiusMm) < 1e-5,
                "the six-edge fallback recovers both compact endpoints");
        }
        var changes = sampler.Switches;
        Require(changes.Count(c => c.Luminance == null) == 3 && changes.Zip(changes.Skip(1))
            .All(pair => pair.First.Progress < pair.Second.Progress), "ordered half-wave schedule");
        for (int i = 0; i < 3; i++)
        {
            var station = reloaded.AngleSweepStations[i];
            var (start, end) = p.Kind == CalibrationDiscKind.Cd
                ? (target.WideAddressBands[i].StartProgress, target.WideAddressBands[i].EndProgress)
                : (target.WideBandSectorRanges[i].Start / (double)p.Sectors,
                    target.WideBandSectorRanges[i].EndExclusive / (double)p.Sectors);
            Require(station.StartProgress > start && station.EndProgress < end
                && sampler.Sample((start + station.StartProgress) / 2) == 0
                && sampler.Sample((end + station.EndProgress) / 2) == 0,
                "pure guard strips preserve both original edges");
            var window = changes.Where(c => c.Progress >= station.StartProgress && c.Progress < station.EndProgress).ToArray();
            Require(window.Length > 20 && window[0].Progress == station.StartProgress, "usable carrier");
            // The clock must change colour after the integrated angular travel is pi.
            // Also replay the planar preview at actual successive track positions.
            for (int j = 1; j < window.Length; j += Math.Max(1, window.Length / 30))
            {
                double lo = window[j-1].Progress, hi = window[j].Progress, middle = (lo + hi) / 2;
                double Simpson(double q) => p.TrackLengthMm / station.VirtualRadiusAt(q);
                double phase = (hi - lo) / 6 * (Simpson(lo) + 4 * Simpson(middle) + Simpson(hi));
                Require(Math.Abs(phase - Math.PI) < 1e-7, "half turn from an independent integral");
                double radius = Math.Sqrt((1 - middle) * p.InnerRadiusMm * p.InnerRadiusMm
                    + middle * p.OuterRadiusMm * p.OuterRadiusMm);
                double angle = 2 * p.TrackLengthMm * middle / (p.InnerRadiusMm + radius);
                Require(target.Sample(radius * Math.Cos(angle), radius * Math.Sin(angle)) == sampler.Sample(middle)
                    && sampler.Sample(Math.BitDecrement(hi)) != sampler.Sample(hi), "preview and physical clock agree");
            }
        }
    }

    private static void Require(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException("Angular carrier: " + message);
    }
}
