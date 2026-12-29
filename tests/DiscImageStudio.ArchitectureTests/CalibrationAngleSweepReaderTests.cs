using System.Numerics;
using DiscImageStudio.Core.Calibration;

internal static class CalibrationAngleSweepReaderTests
{
    private const double Bearing = 29;
    private enum Scene { Pilots, WideBandsOnly, MissingMiddle, ConflictingMiddle }

    internal static void Run()
    {
        Check(new(CalibrationDiscKind.Dvd, 24.0378339, 57.6530471, 2297888, 133.3), 23.99146063, 57.96489366);
        Check(new(CalibrationDiscKind.Cd, 24.5, 38, 94500, 1200), 24.55, 37.92);
        Check(new(CalibrationDiscKind.Cd, 24.5, 38, 94500, 1200, UsableSectors: 93600), 24.55, 37.92);
        Check(new(CalibrationDiscKind.Dvd, 24, 38, 714544, 133.3), 24.05, 37.92);
        Check(new(CalibrationDiscKind.BluRay, 24, 38, 3804288, 74.5), 24.05, 37.92);
        Console.WriteLine("calibration-angle-sweep-reader: same-side angular estimate and missing/conflicting evidence passed");
    }

    private static (double Start, double End) Range(CalibrationTarget target, int i) =>
        target.Parameters.Kind == CalibrationDiscKind.Cd
        ? (target.WideAddressBands[i].StartProgress * target.CdBandSectors / target.Parameters.Sectors,
            target.WideAddressBands[i].EndProgress * target.CdBandSectors / target.Parameters.Sectors)
        : (target.WideBandSectorRanges[i].Start / (double)target.Parameters.Sectors,
            target.WideBandSectorRanges[i].EndExclusive / (double)target.Parameters.Sectors);

    private static void Check(CalibrationParameters parameters, double inner, double outer)
    {
        bool compact = outer <= 40;
        var target = CalibrationTarget.Create(parameters, artwork: CalibrationArtwork.AngleSweepBands);
        var clicks = new List<CalibrationRingObservation>();
        for (int i = 0; i < 3; i++)
        {
            var range = Range(target, i);
            clicks.Add(new(i, Edge(range.Start)));
            clicks.Add(new(i + 3, Edge(range.End)));
        }
        double Edge(double q) => .12 + 1.002 * Math.Sqrt(inner * inner + q * (outer * outer - inner * inner));
        foreach (Scene scene in Enum.GetValues<Scene>())
        {
            var result = CalibrationAngleSweepReader.Read(target, clicks, compact ? 40 : 63,
                RenderSector(target, scene, inner, outer), Bearing);
            if (scene == Scene.Pilots)
            {
                if (result.Corrected is not {} p || Math.Abs(p.InnerRadiusMm - inner) > .04
                    || Math.Abs(p.OuterRadiusMm - outer) > .04 || result.StationCount != 3
                    || result.DegreesPerTurnOffset.Count != 3 || (!compact && (result.DegreesPerTurnOffset[2] >= -1
                    || result.DegreesPerTurnOffset[0] <= -1)))
                    throw new InvalidOperationException($"Angular reader failed 45 degree {parameters.Kind} regression: {result}");
            }
            else if (result.Succeeded)
                throw new InvalidOperationException($"Angular reader accepted {scene}: {result}");
        }
    }

    private static Func<double, double, Vector3> RenderSector(CalibrationTarget target, Scene scene,
        double inner, double outer)
    {
        const double fineStep = .0075, sensorStep = .075;
        double sigma = outer <= 40 ? .13 : .22;
        const int samples = 535, subsamples = 5600, kernelRadius = 88;
        double radialGrowth = (outer * outer - inner * inner) / (2 * target.Parameters.TrackLengthMm);
        var random = new Random(4451);
        var sensor = new double[360, samples];
        var kernel = Enumerable.Range(-kernelRadius, 2 * kernelRadius + 1)
            .Select(i => Math.Exp(-.5 * Math.Pow(i * fineStep / sigma, 2))).ToArray();
        double kernelSum = kernel.Sum();
        for (int azimuth = 0; azimuth < 360; azimuth++)
        {
            bool clear = Math.Abs(azimuth - Bearing) <= 22.5;
            var high = new double[subsamples];
            if (clear)
            {
                // Choose the nearest actual turn intersecting this bearing, map it to its
                // address, and evaluate the square wave. No photo-reader templates here.
                double angle = azimuth * Math.PI / 180 - 1.2;
                for (int i = 0; i < high.Length; i++)
                {
                    double r = (20 + i * fineStep - .12) / 1.002;
                    double turn = angle + Math.Tau * Math.Round(((r - inner) / radialGrowth - angle) / Math.Tau);
                    double physical = inner + radialGrowth * turn;
                    double q = (physical * physical - inner * inner) / (outer * outer - inner * inner);
                    if (target.Parameters.Kind == CalibrationDiscKind.Dvd)
                        q = Math.Floor(q * target.Parameters.Sectors) / target.Parameters.Sectors;
                    for (int j = 0; j < 3; j++)
                    {
                        var range = Range(target, j);
                        if (q < range.Start || q >= range.End) continue;
                        double ink = 1;
                        var station = target.AngleSweepStations[j];
                        if (q >= station.StartProgress && q < station.EndProgress && scene != Scene.WideBandsOnly
                            && !(scene == Scene.MissingMiddle && j == 1))
                        {
                            double phase = station.PhaseAt(q);
                            if (scene == Scene.ConflictingMiddle && j == 1)
                                phase += .25 * target.Parameters.TrackLengthMm * (q - station.StartProgress) / (42 * 42);
                            ink = Math.Sin(phase) >= 0 ? 1 : 0;
                        }
                        high[i] = ink;
                        break;
                    }
                }
            }
            for (int pixel = 0; pixel < samples; pixel++)
            {
                double value = 0;
                if (clear)
                    for (int j = -kernelRadius; j <= kernelRadius; j++)
                        value += kernel[j + kernelRadius] * high[Math.Clamp(pixel * 10 + j, 0, high.Length - 1)];
                sensor[azimuth, pixel] = (126 + 14 * value / kernelSum + random.NextDouble() * 2 - 1) / 255;
            }
        }
        return (double x, double y) =>
        {
            double degrees = (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
            double radial = (double.Hypot(x, y) - 20) / sensorStep;
            int row = (int)degrees, col = (int)Math.Floor(radial);
            if ((uint)col >= samples - 1) return new Vector3(.5f);
            double u = degrees - row, v = radial - col;
            double SampleRow(int a) => sensor[a, col] * (1 - v) + sensor[a, col + 1] * v;
            return new Vector3((float)((1 - u) * SampleRow(row) + u * SampleRow((row + 1) % 360)));
        };
    }
}
