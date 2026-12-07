using System.Globalization;
using DiscImageStudio.Core;

namespace DiscImageStudio.AutoCalibration.Cli;

internal sealed class CalibrationModule : IOpticalDiscModule
{
    private const string Id = "optical-calibration";
    private const string ImageCommand = "calibration-image";
    private const string MeasureCommand = "auto-calibrate";
    private const string ImageUsage = "calibration-image --media cd|dvd --sectors N --output FILE.iso";
    private const string MeasureUsage =
        "auto-calibrate --device DEVICE --output PRESET.json [--name NAME] [--quality fast|standard|fine]";

    public DiscModuleDescriptor Descriptor { get; } = new(Id, "Experimental optical calibration",
        OpticalDiscFamily.Dvd, "Generate a CD/DVD calibration ISO, or measure a written disc on Linux/macOS.",
        SupportsCancellation: true,
        [
            new(ImageCommand, "Calibration ISO", "Generate a CD/DVD calibration ISO for an external burner.",
                DiscModuleCapabilities.DataImageGeneration,
                [
                    new("media", "Disc family", DiscOptionValueType.Choice, true, Choices: ["cd", "dvd"]),
                    new("sectors", "Written sectors", DiscOptionValueType.Integer, true),
                    new("output", "ISO path", DiscOptionValueType.OutputFile, true),
                ]),
            new(MeasureCommand, "Automatic calibration", "Measure a written calibration disc and export a preset.",
                DiscModuleCapabilities.None,
                [
                    new("device", "Optical device", DiscOptionValueType.String, true),
                    new("output", "Preset JSON path", DiscOptionValueType.OutputFile, true),
                    new("name", "Preset name", DiscOptionValueType.String, DefaultValue: "Automatic calibration"),
                    new("quality", "Measurement quality", DiscOptionValueType.Choice,
                        DefaultValue: "standard", Choices: ["fast", "standard", "fine"]),
                ]),
        ]);

    public Task<DiscJobResult> ExecuteAsync(DiscJobRequest request, IProgress<DiscJobProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        bool image = request.Command == ImageCommand;
        string usage = image ? ImageUsage : MeasureUsage;
        if (request.Arguments is ["--help"] or ["-h"])
            return Task.FromResult(new DiscJobResult(Id, request.Command, 0, usage));

        var options = ReadOptions(request.Arguments, usage,
            image ? ["media", "sectors", "output"] : ["device", "output", "name", "quality"]);
        string output = Path.GetFullPath(Required("output"));
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException($"Output already exists: {output}");
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(image ? MakeImage() : Measure());

        string Required(string key) => options.TryGetValue(key, out string? value)
            ? value : throw new ArgumentException($"Missing --{key}.\nUsage: {usage}");

        DiscJobResult MakeImage()
        {
            TimedDiscFamily family = Required("media").ToLowerInvariant() switch
            {
                "cd" => TimedDiscFamily.Cd,
                "dvd" => TimedDiscFamily.Dvd,
                _ => throw new ArgumentException("--media must be cd or dvd."),
            };
            if (!uint.TryParse(Required("sectors"), NumberStyles.None, CultureInfo.InvariantCulture, out uint sectors))
                throw new ArgumentException("--sectors must be a positive integer.");
            ValidateLayout(new(family, sectors));
            PublishFile(output, temporary =>
            {
                using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write);
                CalibrationImage.Produce(stream, sectors, cancellationToken);
            }, cancellationToken);
            return new(Id, request.Command, 0, $"Calibration ISO saved to {output} ({sectors} sectors).", output);
        }

        DiscJobResult Measure()
        {
            CalibrationQuality quality = options.GetValueOrDefault("quality", "standard").ToLowerInvariant() switch
            {
                "fast" => CalibrationQuality.Fast,
                "standard" => CalibrationQuality.Standard,
                "fine" => CalibrationQuality.Fine,
                _ => throw new ArgumentException("--quality must be fast, standard, or fine."),
            };
            using var disc = new UnixTimingDisc(Required("device"));
            var layout = new TimedDiscLayout(disc.ReadFamily(), ReadImageSectors(disc, cancellationToken));
            ValidateLayout(layout);
            if (disc.ReadCapacity() < layout.Sectors)
                throw new IOException("The recorded disc is smaller than the declared calibration ISO.");
            VerifyImage(disc, layout.Sectors, cancellationToken);
            TimedGeometry geometry = TimingCalibrator.Measure(disc, layout, quality, Report, cancellationToken);
            string name = options.GetValueOrDefault("name", "Automatic calibration");
            PublishFile(output, temporary => SavePreset(temporary, layout.Family, name, geometry), cancellationToken);
            string summary = FormattableString.Invariant(
                $"{disc.Transport}, {geometry.Rotation.SpeedKbps} kB/s, {geometry.Rotation.Rpm:F0} RPM, {geometry.Rotation.CacheMode}, {geometry.Points} samples. Fit RMS {geometry.FitRmsDeg:F2}°, independent RMS {geometry.RepeatErrorDeg:F2}°. Saved {output}.");
            return new(Id, request.Command, 0, summary, output);
        }

        void Report(TimingProgress value)
        {
            string message = value.Percent is double percent
                ? FormattableString.Invariant($"{value.Stage}: {percent:F0}%") : value.Stage;
            progress?.Report(new(Id, value.Stage, message, value.Percent / 100));
        }
    }

    private static Dictionary<string, string> ReadOptions(IReadOnlyList<string> args, string usage,
        string[] allowed)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Count; i += 2)
        {
            string key = args[i].StartsWith("--", StringComparison.Ordinal) ? args[i][2..] : string.Empty;
            if (!allowed.Contains(key) || i + 1 >= args.Count || string.IsNullOrWhiteSpace(args[i + 1]) ||
                args[i + 1].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(key, args[i + 1].Trim()))
                throw new ArgumentException($"Invalid or repeated option '{args[i]}'.\nUsage: {usage}");
        }
        return options;
    }

    private static uint ReadImageSectors(UnixTimingDisc disc, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Span<byte> descriptor = stackalloc byte[CalibrationImage.SectorBytes];
        disc.ReadData(16, descriptor);
        uint sectors = CalibrationImage.ReadDeclaredSectors(descriptor);
        if (sectors == 0) throw new IOException("The disc does not contain a supported DISCPROBE_RANDOM calibration ISO.");
        return sectors;
    }

    private static void ValidateLayout(TimedDiscLayout layout)
    {
        uint maximum = layout.Family == TimedDiscFamily.Dvd ? 2_298_496u : 450_000u;
        if (layout.Sectors < layout.MinimumSectors || layout.Sectors > maximum || layout.Align(layout.Sectors) != layout.Sectors)
            throw new ArgumentException($"Invalid calibration sector count. Use {layout.MinimumSectors}–{maximum} sectors, aligned to {layout.Block} sectors.");
    }

    private static void VerifyImage(UnixTimingDisc disc, uint sectors, CancellationToken token)
    {
        Span<byte> actual = stackalloc byte[CalibrationImage.SectorBytes];
        Span<byte> expected = stackalloc byte[CalibrationImage.SectorBytes];
        uint[] spots = CalibrationImage.CheckAddresses(sectors);
        int matches = 0;
        foreach (uint sector in spots)
        {
            token.ThrowIfCancellationRequested();
            disc.ReadData(sector, actual);
            CalibrationImage.FillSector(sector, sectors, expected);
            if (actual.SequenceEqual(expected)) matches++;
        }
        // Different disc-probe generators are compatible if the complete span is readable.
        if (matches > 0 && matches != spots.Length)
            throw new IOException("Some data sectors do not match the recorded calibration ISO.");
    }

    private static void SavePreset(string path, TimedDiscFamily family, string name, TimedGeometry geometry)
    {
        string id = $"user-{family.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}";
        string description = FormattableString.Invariant(
            $"Automatic calibration. Fit RMS {geometry.FitRmsDeg:F2}°, independent RMS {geometry.RepeatErrorDeg:F2}°.");
        var document = new DiscPresetJsonDocument(DiscPresetJsonStore.CurrentSchemaVersion,
            family == TimedDiscFamily.Cd ? [new(id, name, description, geometry.TotalSectors,
                geometry.InnerRadiusMm, geometry.OuterRadiusMm, PitchLinear: geometry.PitchLinear,
                PitchQuadratic: geometry.PitchQuadratic, PitchCubic: geometry.PitchCubic,
                UsableSectors: geometry.TotalSectors)] : [],
            family == TimedDiscFamily.Dvd ? [new(id, name, description, geometry.TotalSectors,
                geometry.InnerRadiusMm, geometry.OuterRadiusMm, PitchLinear: geometry.PitchLinear,
                PitchQuadratic: geometry.PitchQuadratic, PitchCubic: geometry.PitchCubic,
                UsableSectors: geometry.TotalSectors)] : []);
        DiscPresetJsonStore.Save(path, document);
    }

    private static void PublishFile(string output, Action<string> write, CancellationToken token)
    {
        string directory = Path.GetDirectoryName(output)!;
        string temporary = Path.Combine(directory, $".disc-calibration-{Guid.NewGuid():N}.tmp");
        try
        {
            write(temporary);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, output);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
