// SPDX-License-Identifier: GPL-3.0-or-later
// See Ashley-QwQ/disc-probe: timing preflight, CAV check, and phase ladder.
namespace DiscImageStudio.AutoCalibration;

public static class TimingCalibrator
{
    public static TimedGeometry Measure(ITimedDisc drive, TimedDiscLayout layout, CalibrationQuality quality,
        Action<TimingProgress>? progress, CancellationToken cancellationToken)
    {
        if (layout.Sectors < layout.MinimumSectors || layout.Sectors % layout.Block != 0)
            throw new TimingCalibrationException("InvalidLength");
        return new Measurement(drive, layout, progress, cancellationToken).Run(quality);
    }

    private sealed class Measurement(ITimedDisc drive, TimedDiscLayout layout, Action<TimingProgress>? report,
        CancellationToken cancel)
    {
        private enum CacheStrategy { Fua, Flush, FarSeek }

        private const double CoherenceLimit = 0.985;
        private const double SafePredictionDeg = 25;
        private readonly Random _random = new(4660);
        private readonly uint _reference = layout.Align(layout.Sectors / 2);
        private double _period;
        private double _qualifiedPeriod;
        private CacheStrategy _cacheStrategy;
        private double _cacheHitThreshold;

        internal TimedGeometry Run(CalibrationQuality quality)
        {
            RotationCheck rotation = QualifyRotation();
            (int targetRungs, int pairs) = layout.Plan(quality);
            uint low = At(0.022), high = At(0.958);
            double reference = layout.ReadEndMillimetres(_reference);
            uint[] holdoutSectors = [At(0.17), At(0.64), At(0.89)];
            var rejected = new HashSet<uint>(holdoutSectors) { _reference };
            List<GeometrySample> points = [];
            ConstantFit? model = null;
            uint? bridgeTo = null;
            double ri = layout.NominalInnerRadius, pitch = layout.NominalPitch;
            double nominalRadius = Math.Sqrt(ri * ri + pitch * reference / Math.PI);
            double nominalTurn = 2 * Math.PI * nominalRadius / layout.MillimetresPerSector;
            double[] nearTurns = layout.Family == TimedDiscFamily.Dvd
                ? [1.5, -1.5, 3, -3, 6, -6, 12, -12, 24, -24]
                : [0.5, -0.5, 1.5, -1.5, 3, -3, 6, -6, 12, -12, 24, -24];

            report?.Invoke(new("Measure", 0, rotation));
            foreach (double turns in nearTurns)
            {
                uint sector = layout.Align((uint)Math.Round(_reference + turns * nominalTurn));
                if (sector >= low && sector <= high && !rejected.Contains(sector))
                    Add(sector);
            }
            var grid = new SortedSet<uint>(Enumerable.Range(0, Math.Max(72, targetRungs * 3))
                .Select(index => layout.Align(low + (uint)((high - low) * (double)index
                    / (Math.Max(72, targetRungs * 3) - 1)))));
            for (uint distance = (uint)Math.Max(layout.Block * 2, nominalTurn * 20);
                distance < layout.Sectors / 2; distance = (uint)(distance * 1.55))
            {
                grid.Add(layout.Align(_reference - distance));
                grid.Add(layout.Align(_reference + distance));
            }

            // Additional rungs are allowed when a drive needs shorter jumps
            // to unwrap both edges. The cap also bounds work on unstable discs.
            int limit = targetRungs + 16;
            for (int remaining = limit * 2; remaining > 0 && points.Count < limit
                && (points.Count < targetRungs || !CoversSpan()); remaining--)
            {
                cancel.ThrowIfCancellationRequested();
                if (model is null || rejected.Count - points.Count > targetRungs + 12) break;
                uint? next = bridgeTo is uint target ? FindBridge(target) : null;
                next ??= PickNext(grid, rejected, points, model, low, high);
                if (next is null) break;
                bridgeTo = null;
                Add(next.Value);
            }
            if (model is null || points.Count < 12 || !CoversSpan())
                throw new TimingCalibrationException("IncompleteSpan");

            report?.Invoke(new("RepeatCheck", 0, rotation));
            var heldOut = new GeometrySample[holdoutSectors.Length];
            for (int index = 0; index < heldOut.Length; index++)
            {
                uint sector = holdoutSectors[index];
                PhaseTiming.PhaseSample sample = MeasurePhase(sector, Math.Max(24, pairs / 2));
                if (sample.Jitter > 5) throw new TimingCalibrationException("UnstableRead");
                heldOut[index] = new(sector, layout.ReadEndMillimetres(sector), sample.Angle, sample.Sigma);
                report?.Invoke(new("RepeatCheck", 100.0 * (index + 1) / heldOut.Length, rotation));
            }

            report?.Invoke(new("Fit", null, rotation));
            GeometryCandidate selected = GeometryFit.Fit(points, layout, reference, model, 0);
            double holdout = HoldoutError(selected), rms = selected.Rms(points);
            foreach (int degree in new[] { 2, 3 })
            {
                cancel.ThrowIfCancellationRequested();
                GeometryCandidate candidate = GeometryFit.Fit(points, layout, reference, model, degree);
                double candidateRms = candidate.Rms(points);
                double candidateHoldout = HoldoutError(candidate);
                // Choose the simplest model whose independent reads improve.
                if (candidateHoldout + 0.06 < holdout && candidateRms <= rms + 0.10)
                {
                    selected = candidate;
                    holdout = candidateHoldout;
                    rms = candidateRms;
                }
            }

            double noise = points.Average(point => point.Sigma);
            double tolerance = Math.Clamp(4 * noise + 0.4, 1.2, 3.0);
            if (rms > tolerance || holdout > tolerance + 0.5)
                throw new TimingCalibrationException("SuspectFit", $"RMS {rms:F2}°, independent {holdout:F2}°.");
            DvdTrackBounds(selected);
            double measuredMin = selected.Geometry.RadiusAtArcLength(points.Min(point => point.Arc));
            double measuredMax = selected.Geometry.RadiusAtArcLength(points.Max(point => point.Arc));
            return new(layout.Sectors, selected.Geometry.InnerRadiusMm, selected.Geometry.OuterRadiusMm,
                selected.Linear, selected.Quadratic, selected.Cubic, rms, holdout, measuredMin, measuredMax,
                points.Count, rotation);

            void Add(uint sector)
            {
                rejected.Add(sector);
                PhaseTiming.PhaseSample sample;
                try { sample = MeasurePhase(sector, pairs); }
                catch (TimingCalibrationException error) when (error.Reason == "UnstableRead") { return; }
                if (sample.Jitter > 6) return;
                double arc = layout.ReadEndMillimetres(sector);
                double predicted = model?.Predict(arc) ??
                    ConstantFit.Phase(arc, ri, pitch) - ConstantFit.Phase(reference, ri, pitch);
                double angle = predicted + PhaseTiming.Wrap(sample.Angle - predicted);
                double innovation = Math.Abs(angle - predicted);
                if (points.Count >= 5 && model is not null)
                {
                    double uncertainty = model.PredictionUncertainty(arc);
                    double limit = Math.Clamp(3 * Math.Sqrt(uncertainty * uncertainty + sample.Sigma * sample.Sigma),
                        SafePredictionDeg, 90);
                    if (innovation > limit)
                    {
                        bridgeTo = sector;
                        return;
                    }
                }
                points.Add(new(sector, arc, angle, sample.Sigma));
                model = GeometryFit.Constant(points, layout, reference, model, regularize: points.Count < 8);
                report?.Invoke(new("Measure", Math.Min(98, 100.0 * points.Count / targetRungs), rotation));
            }

            uint? FindBridge(uint target)
            {
                uint nearest = points.MinBy(point => Distance(point.Sector, target)).Sector;
                for (uint step = Distance(nearest, target) / 2; step >= layout.Block; step /= 2)
                {
                    uint candidate = layout.Align(nearest < target ? nearest + step : nearest - step);
                    if (!rejected.Contains(candidate) && candidate >= low && candidate <= high
                        && model!.PredictionUncertainty(layout.ReadEndMillimetres(candidate)) < SafePredictionDeg)
                    {
                        rejected.Remove(target);
                        return candidate;
                    }
                }
                return null;
            }

            bool CoversSpan() => points.Count > 0
                && points.Min(point => point.Sector) <= At(0.06)
                && points.Max(point => point.Sector) >= At(0.92);

            double HoldoutError(GeometryCandidate candidate) =>
                Math.Sqrt(heldOut.Average(point =>
                    Math.Pow(PhaseTiming.Wrap(candidate.Predict(point.Arc) - point.Angle), 2)));
        }

        private RotationCheck QualifyRotation()
        {
            int[] speeds = layout.CandidateSpeeds;
            List<string> reasons = [];
            for (int index = 0; index < speeds.Length; index++)
            {
                int speed = speeds[index];
                cancel.ThrowIfCancellationRequested();
                report?.Invoke(new("Timing", 100.0 * index / speeds.Length));
                try
                {
                    drive.SetReadSpeed(speed);
                }
                catch (NotSupportedException)
                {
                    reasons.Add($"{speed}: SET CD SPEED refused");
                    continue;
                }
                try
                {
                    _cacheStrategy = DetectCacheStrategy();
                    var checks = new[] { _reference, At(0.1), At(0.88) }.Select(CheckZone).ToArray();
                    double period = checks[0].Period;
                    double spread = 100 * (checks.Max(item => item.Period) - checks.Min(item => item.Period)) / period;
                    double jitter = checks.Max(item => item.Jitter);
                    if (spread > 0.6 || jitter > 5)
                    {
                        reasons.Add($"{speed}: spread {spread:F2}%, jitter {jitter:F2}°");
                        continue;
                    }
                    CheckSpindlePeriod(period);
                    _period = _qualifiedPeriod = period;
                    string cacheName = _cacheStrategy switch
                    {
                        CacheStrategy.Fua => "FUA",
                        CacheStrategy.Flush => "Flush",
                        _ => "Far seek",
                    };
                    var result = new RotationCheck(speed, cacheName,
                        60 / period, jitter, spread);
                    report?.Invoke(new("Timing", 100, result));
                    return result;
                }
                catch (TimingCalibrationException error) when (error.Reason == "UnstableRead")
                {
                    reasons.Add($"{speed}: {(error.Message.Length > 0 ? error.Message : "unstable timing")}");
                }
            }
            throw new TimingCalibrationException("NoStableRotation", string.Join(" · ", reasons));
        }

        private CacheStrategy DetectCacheStrategy()
        {
            _cacheHitThreshold = 0;
            Read(_reference, false);
            double cache = MedianDuration(() => Read(_reference, false));
            if (Detect(CacheStrategy.Fua) is double fua && IsSlower(fua))
                return CacheStrategy.Fua;
            if (Detect(CacheStrategy.Flush) is double flushed && IsSlower(flushed))
            {
                _cacheHitThreshold = Math.Sqrt(cache * flushed);
                return CacheStrategy.Flush;
            }
            double seek = MedianDuration(() =>
            {
                ReadFar(_reference);
                return Read(_reference, false);
            });
            if (IsSlower(seek))
                _cacheHitThreshold = Math.Sqrt(cache * seek);
            return CacheStrategy.FarSeek;

            bool IsSlower(double media) => media > Math.Max(cache * 1.65, cache + 0.003);

            double? Detect(CacheStrategy strategy)
            {
                try
                {
                    return MedianDuration(() =>
                    {
                        if (strategy == CacheStrategy.Flush) drive.FlushReadCache(_reference);
                        return Read(_reference, strategy == CacheStrategy.Fua);
                    });
                }
                catch (NotSupportedException)
                {
                    return null;
                }
            }
        }

        private static double MedianDuration(Func<TimedSectorRead> read)
            => PhaseTiming.Median(Enumerable.Range(0, 9).Select(_ => read().DurationSeconds).ToArray());

        private void CheckSpindlePeriod(double period)
        {
            if (_cacheStrategy != CacheStrategy.Fua)
            {
                // When cached reads leak through, a coarse Windows timer can
                // masquerade as a stable spindle at 64 Hz or a multiple.
                if (new[] { 1, 2, 3 }.Any(n => Math.Abs(0.015625 / n - period) < 0.00015))
                    throw new TimingCalibrationException("UnstableRead", "period near a Windows timer harmonic");
                return;
            }

            double turns = MedianDuration(() => Read(_reference, true)) / period;
            if (turns < 0.75 || Math.Abs(turns - Math.Round(turns)) > 0.15)
                throw new TimingCalibrationException("UnstableRead", $"FUA: {turns:F2} turns per consecutive read");
        }

        private void ReadFar(uint sector)
        {
            uint distant = sector < layout.Sectors / 2 ? At(0.85) : At(0.12);
            Read(distant, false);
        }
        private (double Period, double Jitter) CheckZone(uint sector)
        {
            var (low, high) = layout.PeriodRange;
            // A deliberately irregular delay avoids locking the host schedule to
            // a spindle harmonic during the cold period search.
            double[] samples = new double[36];
            for (int index = 0; index < samples.Length; index++)
                samples[index] = Sample(sector, high).CompletedSeconds;
            var fit = PhaseTiming.Estimate(samples, low, high);
            if (fit.Period == 0 || fit.Coherence < CoherenceLimit)
                throw new TimingCalibrationException("UnstableRead");
            var stats = PhaseTiming.Summarize(samples.Select(fit.Phase).ToArray());
            return (fit.Period, stats.Jitter);
        }

        private PhaseTiming.PhaseSample MeasurePhase(uint sector, int pairs)
        {
            var (low, high) = layout.PeriodRange;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                double[] references = new double[pairs], targets = new double[pairs];
                for (int pair = 0; pair < pairs; pair++)
                {
                    references[pair] = Sample(_reference, _period).CompletedSeconds;
                    targets[pair] = Sample(sector, _period).CompletedSeconds;
                }
                var fit = PhaseTiming.Estimate(references, low, high, _period);
                if (fit.Period > 0 && Math.Abs(fit.Period / _qualifiedPeriod - 1) > 0.006
                    && fit.Coherence >= CoherenceLimit)
                    throw new TimingCalibrationException("RotationChanged");
                if (fit.Period <= 0 || fit.Coherence < CoherenceLimit) continue;
                _period = fit.Period;
                return PhaseTiming.Summarize(targets.Select(fit.Phase).ToArray());
            }
            throw new TimingCalibrationException("UnstableRead");
        }

        private TimedSectorRead Sample(uint sector, double period)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (_cacheStrategy == CacheStrategy.FarSeek) ReadFar(sector);
                drive.Delay(_random.NextDouble() * period, cancel);
                if (_cacheStrategy == CacheStrategy.Flush) drive.FlushReadCache(sector);
                TimedSectorRead sample = Read(sector, _cacheStrategy == CacheStrategy.Fua);
                if (sample.DurationSeconds >= _cacheHitThreshold) return sample;
            }
            throw new TimingCalibrationException("UnstableRead", "timed read is still served from cache");
        }

        private TimedSectorRead Read(uint sector, bool fua)
        {
            cancel.ThrowIfCancellationRequested();
            return drive.Read(sector, fua);
        }

        private uint At(double fraction) => layout.Align((uint)(layout.Sectors * fraction));

        private uint? PickNext(SortedSet<uint> grid, HashSet<uint> rejected, List<GeometrySample> points,
            ConstantFit model, uint low, uint high)
        {
            uint spacing = layout.Family == TimedDiscFamily.Dvd ? 2000u : 600u;
            uint left = points.Min(point => point.Sector), right = points.Max(point => point.Sector);
            double mismatch = Math.Max(1, Math.Sqrt(points.Sum(point =>
                Math.Pow((model.Predict(point.Arc) - point.Angle) / point.Sigma, 2)) / Math.Max(1, points.Count - 3)));
            var safe = new List<(uint Sector, uint Distance)>();
            int total = 0;
            foreach (uint sector in grid)
            {
                if (sector < low || sector > high || rejected.Contains(sector)) continue;
                uint distance = points.Min(point => Distance(point.Sector, sector));
                if (distance < Math.Min(spacing, (right - left) / 4)) continue;
                total++;
                double uncertainty = model.PredictionUncertainty(layout.ReadEndMillimetres(sector)) * mismatch;
                if (uncertainty < SafePredictionDeg) safe.Add((sector, distance));
            }
            if (safe.Count == 0) return null;
            if (left > At(0.06) || right < At(0.92) || safe.Count != total || points.Count % 3 == 0)
                return safe.MaxBy(candidate => candidate.Distance).Sector;

            double sigma = PhaseTiming.Median(points.Select(point => point.Sigma).ToArray());
            double from = layout.ReadEndMillimetres(low), to = layout.ReadEndMillimetres(high);
            return safe.MaxBy(candidate => model.SpanVarianceReduction(layout.ReadEndMillimetres(candidate.Sector),
                from, to, sigma)).Sector;
        }

        private static uint Distance(uint a, uint b) => a >= b ? a - b : b - a;

        private void DvdTrackBounds(GeometryCandidate model)
        {
            double ri = model.Geometry.InnerRadiusMm;
            double pitch = 2 * Math.PI * model.Geometry.RadialGrowthPerRadianMm;
            bool plausible = layout.Family == TimedDiscFamily.Dvd
                ? ri is >= 23.6 and <= 24.6 && pitch is >= 0.00071 and <= 0.00077
                : ri is >= 22.5 and <= 27 && pitch is >= 0.0013 and <= 0.0018;
            if (!plausible) throw new TimingCalibrationException("InvalidGeometry");
        }
    }
}
