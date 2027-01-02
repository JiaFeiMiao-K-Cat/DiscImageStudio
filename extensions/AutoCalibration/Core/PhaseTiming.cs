// SPDX-License-Identifier: GPL-3.0-or-later
// Rayleigh period search and read-phase statistics follow disc-probe (Ashley-QwQ).
namespace DiscImageStudio.AutoCalibration;

internal static class PhaseTiming
{
    private const double Tau = 2 * Math.PI;

    internal readonly record struct Revolution(double Period, double Anchor, double Coherence)
    {
        internal double Phase(double time) => Wrap(360 * (time - Anchor) / Period);
    }

    internal readonly record struct PhaseSample(double Angle, double Jitter, double Sigma);

    internal static Revolution Estimate(double[] times, double minPeriod, double maxPeriod, double? prior = null)
    {
        if (times.Length < 8 || !double.IsFinite(times[^1])) return default;
        double zero = times[0];
        double span = times[^1] - zero;
        if (span < minPeriod * 3) return default;

        double low = 1 / maxPeriod;
        double high = 1 / minPeriod;
        if (prior is { } period)
        {
            low = Math.Max(low, 0.95 / period);
            high = Math.Min(high, 1.05 / period);
        }
        if (low >= high) return default;
        double step = Math.Max((high - low) / 32_000, 1 / (8 * span));
        int count = Math.Max(3, (int)Math.Ceiling((high - low) / step) + 1);
        step = (high - low) / (count - 1);
        double[] power = new double[count];
        int best = 0;
        for (int index = 0; index < count; index++)
        {
            double frequency = low + step * index;
            (double c, double s) = Resultant(times, zero, frequency);
            power[index] = c * c + s * s;
            if (power[index] > power[best]) best = index;
        }
        if (prior is null)
        {
            // A harmonic can have almost the same power as the true revolution.
            // Compare only its integer subharmonics at their local peaks.
            int selected = best;
            double peak = low + step * best;
            for (int divisor = 2; divisor <= 8; divisor++)
            {
                int center = (int)Math.Round((peak / divisor - low) / step);
                if (center < 0) break;
                for (int candidate = Math.Max(0, center - 1); candidate <= Math.Min(count - 1, center + 1); candidate++)
                    if (power[candidate] >= 0.94 * power[best] && candidate < selected)
                        selected = candidate;
            }
            best = selected;
        }
        double centerHz = low + step * best;
        for (int iteration = 0; iteration < 3; iteration++)
        {
            double bestPower = -1;
            double refinedHz = centerHz;
            for (int sample = -8; sample <= 8; sample++)
            {
                double hz = Math.Clamp(centerHz + step * sample / 8, low, high);
                (double c, double s) = Resultant(times, zero, hz);
                double strength = c * c + s * s;
                if (strength > bestPower)
                {
                    bestPower = strength;
                    refinedHz = hz;
                }
            }
            centerHz = refinedHz;
            step /= 8;
        }

        (double cosine, double sine) = Resultant(times, zero, centerHz);
        double anchor = zero + Math.Atan2(sine, cosine) / (Tau * centerHz);
        return new(1 / centerHz, anchor, Math.Sqrt(cosine * cosine + sine * sine) / times.Length);
    }

    private static (double Cosine, double Sine) Resultant(double[] times, double zero, double hz)
    {
        double cosine = 0, sine = 0;
        foreach (double time in times)
        {
            var (s, c) = Math.SinCos(Tau * (time - zero) * hz);
            cosine += c;
            sine += s;
        }
        return (cosine, sine);
    }

    internal static PhaseSample Summarize(double[] phases)
    {
        double initial = CircularMean(phases);
        double[] deviations = phases.Select(value => Math.Abs(Wrap(value - initial))).ToArray();
        double limit = Math.Max(1, 4.5 * Median(deviations));
        double[] kept = phases.Where(value => Math.Abs(Wrap(value - initial)) <= limit).ToArray();
        if (kept.Length * 4 < phases.Length * 3)
            throw new TimingCalibrationException("UnstableRead");
        double angle = CircularMean(kept);
        double jitter = Math.Sqrt(kept.Average(value => Math.Pow(Wrap(value - angle), 2)));
        return new(angle, jitter, Math.Max(0.15, jitter / Math.Sqrt(kept.Length)));
    }

    private static double CircularMean(double[] phases)
    {
        double sumSin = 0, sumCos = 0;
        foreach (double phase in phases)
        {
            (double sine, double cosine) = Math.SinCos(phase * Math.PI / 180);
            sumSin += sine;
            sumCos += cosine;
        }
        return Math.Atan2(sumSin, sumCos) * 180 / Math.PI;
    }

    internal static double Median(double[] values)
    {
        Array.Sort(values);
        int middle = values.Length / 2;
        return (values.Length & 1) == 0 ? (values[middle - 1] + values[middle]) / 2 : values[middle];
    }

    internal static double Wrap(double angle) => angle - 360 * Math.Floor((angle + 180) / 360);
}
