using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DiscImageStudio.Core;
using DiscImageStudio.Core.Calibration;
using DiscImageStudio.Dvd;

namespace DiscImageStudio.AutoCalibration.Cli;

internal sealed partial class CalibrationModule
{
    private const string CheckCommand = "calibration-check";
    private const string RefitCommand = "calibration-refit";
    private const string CheckUsage =
        "calibration-check --measurement FILE.dvd-offset.json --output CHECK.calibration.json [--iso CHECK.iso]";
    private const string RefitUsage =
        "calibration-refit --measurement FILE.dvd-offset.json --output PRESET.json [--name NAME]\n"
        + "                (--completion-sectors N | --check CHECK.calibration.json [--trace PIXELS.json])";

    private static DiscJobResult MakeCheck(Dictionary<string, string> options, string measurementPath, string output,
        IProgress<DiscJobProgress>? progress, CancellationToken cancellationToken)
    {
        string? iso = OptionalOutput(options, "iso", output);
        if (iso is not null && !string.Equals(Path.GetExtension(iso), ".iso", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The check image output must have the .iso extension.");
        DvdOffsetRecord record = DvdOffsetRecord.Load(measurementPath);
        ValidateLayout(new(TimedDiscFamily.Dvd, record.Measurement.Geometry.TotalSectors));
        CalibrationTarget target = DvdCompletionCheck.CreateTarget(record);
        OutputFile? image = iso is null ? null : new(iso, WriteIso);
        PublishFile(output, path => CalibrationSessionJson.Save(path, new CalibrationSession(target, [])),
            cancellationToken, image);
        string summary = $"Check record saved to {output}. Target ID: {target.Id}.";
        if (iso is not null) summary += $" Check ISO saved to {iso}.";
        return new(Id, CheckCommand, 0, summary, output);

        void WriteIso(string path)
        {
            CalibrationParameters p = target.Parameters;
            var dvd = new DvdStreamingOptions(checked((uint)p.Sectors), p.InnerRadiusMm, p.OuterRadiusMm,
                p.LinearDensity, 0, PitchLinear: p.PitchLinear, PitchQuadratic: p.PitchQuadratic,
                PitchCubic: p.PitchCubic, UsableSectors: record.UsableSectors);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            // The generator emits progress for every block. Report only at whole-percent intervals.
            int lastPercent = -1;
            DvdStreamingGenerator.GeneratePattern(target, stream, dvd, update =>
            {
                int percent = (int)(100.0 * update.Fraction);
                if (percent > lastPercent)
                {
                    lastPercent = percent;
                    progress?.Report(new(Id, "CheckImage", $"Check image: {percent}%", percent / 100.0));
                }
            }, cancellationToken);
        }
    }

    private static DiscJobResult Refit(Dictionary<string, string> options, string measurementPath, string output,
        CancellationToken cancellationToken)
    {
        bool explicitOffset = options.TryGetValue("completion-sectors", out string? offsetInput);
        bool useCheck = options.TryGetValue("check", out string? checkPath);
        string? tracePath = options.GetValueOrDefault("trace");
        if (explicitOffset == useCheck || (tracePath is not null && !useCheck))
            throw new ArgumentException("Specify exactly one of --completion-sectors or --check. --trace requires --check.");

        int offset = explicitOffset ? ReadOffset(offsetInput!) : 0;
        DvdOffsetRecord record = DvdOffsetRecord.Load(measurementPath);
        TimedGeometry geometry;
        string photoSummary = string.Empty;
        if (useCheck)
        {
            var session = CalibrationSessionJson.Load(checkPath!);
            DvdCompletionMatch? match = tracePath is null
                ? DvdCompletionCheck.Match(record.Measurement, record.UsableSectors, session, cancellationToken)
                : DvdCompletionCheck.Match(record.Measurement, record.UsableSectors, session.Target,
                    ReadCheckTrace(tracePath, session.Target, cancellationToken), cancellationToken);
            if (match is null)
                throw new InvalidOperationException("The check-disc trace did not distinguish the offsets reliably. Review the trace or use fine calibration.");
            offset = match.OffsetSectors;
            geometry = match.Geometry;
            photoSummary = FormattableString.Invariant($" Photo RMS {match.RmsDegrees:F2}°.");
        }
        else
        {
            geometry = TimingCalibrator.RefitDvd(record.Measurement, offset, cancellationToken);
        }

        string name = options.GetValueOrDefault("name", "DVD offset correction");
        PublishFile(output, path => SavePreset(path, TimedDiscFamily.Dvd, name, geometry, record.UsableSectors, offset),
            cancellationToken);
        string summary = FormattableString.Invariant(
            $"Refitted at {offset:+0;-0;0} sectors. Fit RMS {geometry.FitRmsDeg:F2}°, independent RMS {geometry.RepeatErrorDeg:F2}°.");
        return new(Id, RefitCommand, 0, $"{summary}{photoSummary} Saved {output}.", output);
    }

    private static int ReadOffset(string text)
    {
        if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int offset)
            || !DvdCompletionCheck.Offsets.Contains(offset))
            throw new ArgumentException("DVD --completion-sectors must be 0, ±16 or ±32.");
        return offset;
    }

    private sealed record PhotoCoordinates(string TargetId, double PhysicalOuterRadiusMm,
        CalibrationPoint[] OuterBoundary, CalibrationPoint[] HoleBoundary, CalibrationPoint[] ArmPixels);

    private static CalibrationPoint[] ReadCheckTrace(string path, CalibrationTarget target, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 256 * 1024) throw new ArgumentException("The photo coordinates file is too large.");
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        PhotoCoordinates? trace = JsonSerializer.Deserialize<PhotoCoordinates>(stream, options);
        if (trace is null || trace.PhysicalOuterRadiusMm is not (40 or 60)
            || !ValidPixels(trace.OuterBoundary, 5, 128) || !ValidPixels(trace.HoleBoundary, 5, 128)
            || !ValidPixels(trace.ArmPixels, 6, 4000))
            throw new ArgumentException("Provide the disc radius, both photo outlines and points on one crosshair arm.");
        if (trace.TargetId != target.Id)
            throw new ArgumentException("The photo coordinates do not belong to this check target.");

        CalibrationPhotoFitResult rectified = CalibrationPhotoRectifier.Fit(trace.OuterBoundary, trace.HoleBoundary,
            trace.PhysicalOuterRadiusMm, 7.5, token);
        if (!rectified.Succeeded || rectified.Transform is null)
            throw new ArgumentException($"The photo outlines could not be rectified: {rectified.Message}");
        return trace.ArmPixels.Select(rectified.Transform.SourceToDisc).ToArray();

        static bool ValidPixels(CalibrationPoint[]? points, int minimum, int maximum) =>
            points is not null && points.Length >= minimum && points.Length <= maximum
            && points.All(point => point is not null
                && point.X is >= 0 and < CalibrationPhotoLimits.MaxDimension
                && point.Y is >= 0 and < CalibrationPhotoLimits.MaxDimension);
    }

    private static string CalibrationError(string reason) => reason switch
    {
        "InvalidTimingRecord" => "The DVD measurement record is invalid or incomplete.",
        "InvalidCompletionOffset" => "DVD --completion-sectors must be 0, ±16 or ±32.",
        "InvalidGeometry" => "The resulting disc geometry is outside the supported range.",
        "OffsetWrongTarget" => "The check record was generated from a different DVD measurement.",
        "OffsetNeedTrace" => "Trace one crosshair arm at separated positions across the inner, middle and outer regions.",
        _ => $"Calibration failed: {reason}.",
    };
}
