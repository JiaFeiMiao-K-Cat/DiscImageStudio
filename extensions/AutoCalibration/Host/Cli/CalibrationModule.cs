using System.Globalization;
using DiscImageStudio.Core;

namespace DiscImageStudio.AutoCalibration.Cli;

internal sealed partial class CalibrationModule : IOpticalDiscModule
{
    private const string Id = "optical-calibration";
    private const string ImageCommand = "calibration-image";
    private const string MeasureCommand = "auto-calibrate";
    private const string ImageUsage = "calibration-image --media cd|dvd --sectors N --output FILE.iso";
    private const string MeasureUsage =
        "auto-calibrate --device DEVICE --output PRESET.json [--name NAME] [--quality fast|standard|fine]\n"
        + "               [--completion-sectors N] [--measurement FILE.dvd-offset.json] (DVD only)";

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
                    new("completion-sectors", "Additional DVD completion offset", DiscOptionValueType.Integer),
                    new("measurement", "Optional DVD measurement record to save", DiscOptionValueType.OutputFile),
                ]),
            new(CheckCommand, "DVD offset check disc", "Create a crosshair check record and optionally a burnable ISO.",
                DiscModuleCapabilities.DataImageGeneration,
                [
                    new("measurement", "Saved DVD measurement", DiscOptionValueType.InputFile, true),
                    new("output", "Check record", DiscOptionValueType.OutputFile, true),
                    new("iso", "Optional check ISO", DiscOptionValueType.OutputFile),
                ]),
            new(RefitCommand, "DVD offset refit", "Refit a saved DVD measurement without opening a drive.",
                DiscModuleCapabilities.None,
                [
                    new("measurement", "Saved DVD measurement", DiscOptionValueType.InputFile, true),
                    new("output", "Corrected preset", DiscOptionValueType.OutputFile, true),
                    new("completion-sectors", "Additional DVD completion offset", DiscOptionValueType.Integer),
                    new("check", "Check record, with or without saved traces", DiscOptionValueType.InputFile),
                    new("trace", "Optional check-disc photo coordinates", DiscOptionValueType.InputFile),
                    new("name", "Preset name", DiscOptionValueType.String),
                ]),
        ]);

    public Task<DiscJobResult> ExecuteAsync(DiscJobRequest request, IProgress<DiscJobProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        (string Usage, string[] Allowed) command = request.Command switch
        {
            ImageCommand => (ImageUsage, ["media", "sectors", "output"]),
            MeasureCommand => (MeasureUsage, ["device", "output", "name", "quality", "completion-sectors", "measurement"]),
            CheckCommand => (CheckUsage, ["measurement", "output", "iso"]),
            RefitCommand => (RefitUsage, ["measurement", "output", "completion-sectors", "check", "trace", "name"]),
            _ => throw new ArgumentException($"Unknown calibration command '{request.Command}'."),
        };
        var (usage, allowed) = command;
        if (request.Arguments is ["--help"] or ["-h"])
            return Task.FromResult(new DiscJobResult(Id, request.Command, 0, usage));

        var options = ReadOptions(request.Arguments, usage, allowed);
        string output = NewOutput(Required("output"));
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult(request.Command switch
            {
                ImageCommand => MakeImage(),
                MeasureCommand => Measure(),
                CheckCommand => MakeCheck(options, Required("measurement"), output, progress, cancellationToken),
                _ => Refit(options, Required("measurement"), output, cancellationToken),
            });
        }
        catch (TimingCalibrationException error) when (string.IsNullOrWhiteSpace(error.Message))
        {
            throw new InvalidOperationException(CalibrationError(error.Reason), error);
        }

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
            bool hasOffset = options.TryGetValue("completion-sectors", out string? offsetOption);
            int offset = hasOffset ? ReadOffset(offsetOption!) : 0;
            string? recordOutput = OptionalOutput(options, "measurement", output);
            string device = Required("device");
            using var disc = new UnixTimingDisc(device);
            TimedDiscFamily family = disc.ReadFamily();
            if (family != TimedDiscFamily.Dvd && (hasOffset || recordOutput is not null))
                throw new ArgumentException("--completion-sectors and --measurement are available for DVD only.");
            var layout = new TimedDiscLayout(family, ReadImageSectors(disc, cancellationToken), offset);
            ValidateLayout(layout);
            if (disc.ReadCapacity() < layout.Sectors)
                throw new IOException("The recorded disc is smaller than the declared calibration ISO.");
            VerifyImage(disc, layout.Sectors, cancellationToken);
            TimingMeasurement measurement = TimingCalibrator.MeasureWithRecord(disc, layout, quality, Report, cancellationToken);
            TimedGeometry geometry = measurement.Geometry;
            string name = options.GetValueOrDefault("name", "Automatic calibration");
            OutputFile? recordFile = recordOutput is null ? null : new(recordOutput,
                temporary => new DvdOffsetRecord(1, Guid.NewGuid(), DateTimeOffset.Now, device, disc.Transport,
                    geometry.TotalSectors, measurement).Save(temporary));
            PublishFile(output, temporary => SavePreset(temporary, layout.Family, name, geometry,
                offset: hasOffset ? offset : null), cancellationToken, recordFile);
            string summary = FormattableString.Invariant(
                $"{disc.Transport}, {geometry.Rotation.SpeedKbps} kB/s, {geometry.Rotation.Rpm:F0} RPM, {geometry.Rotation.CacheMode}, {geometry.Points} samples. Fit RMS {geometry.FitRmsDeg:F2}°, independent RMS {geometry.RepeatErrorDeg:F2}°. Saved {output}.");
            if (hasOffset) summary += FormattableString.Invariant($" DVD completion offset: {offset:+0;-0;0} sectors.");
            if (recordOutput is not null) summary += $" Measurement: {recordOutput}.";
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

    private static void SavePreset(string path, TimedDiscFamily family, string name, TimedGeometry geometry,
        uint? usableSectors = null, int? offset = null)
    {
        string id = $"user-{family.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}";
        string description = FormattableString.Invariant(
            $"Automatic calibration. Fit RMS {geometry.FitRmsDeg:F2}°, independent RMS {geometry.RepeatErrorDeg:F2}°.");
        if (offset is int sectors)
            description += FormattableString.Invariant($" DVD completion offset: {sectors:+0;-0;0} sectors.");
        var document = new DiscPresetJsonDocument(DiscPresetJsonStore.CurrentSchemaVersion,
            family == TimedDiscFamily.Cd ? [new(id, name, description, geometry.TotalSectors,
                geometry.InnerRadiusMm, geometry.OuterRadiusMm, PitchLinear: geometry.PitchLinear,
                PitchQuadratic: geometry.PitchQuadratic, PitchCubic: geometry.PitchCubic,
                UsableSectors: geometry.TotalSectors)] : [],
            family == TimedDiscFamily.Dvd ? [new(id, name, description, geometry.TotalSectors,
                geometry.InnerRadiusMm, geometry.OuterRadiusMm, PitchLinear: geometry.PitchLinear,
                PitchQuadratic: geometry.PitchQuadratic, PitchCubic: geometry.PitchCubic,
                UsableSectors: usableSectors ?? geometry.TotalSectors)] : []);
        DiscPresetJsonStore.Save(path, document);
    }

    private static string NewOutput(string path)
    {
        string output = Path.GetFullPath(path);
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException($"Output already exists: {output}");
        return output;
    }

    private static string? OptionalOutput(Dictionary<string, string> options, string key, string primary)
    {
        if (!options.TryGetValue(key, out string? value)) return null;
        string output = NewOutput(value);
        StringComparison comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(output, primary, comparison)) throw new ArgumentException("Output paths must be different.");
        return output;
    }

    private sealed record OutputFile(string Path, Action<string> Write);

    private static void PublishFile(string output, Action<string> write, CancellationToken token, OutputFile? companion = null)
    {
        string temporary = StagePath(output);
        string? companionTemp = companion is null ? null : StagePath(companion.Path);
        bool companionPublished = false;
        try
        {
            write(temporary);
            if (companion is not null)
            {
                token.ThrowIfCancellationRequested();
                companion.Write(companionTemp!);
            }
            token.ThrowIfCancellationRequested();
            if (companion is not null)
            {
                File.Move(companionTemp!, companion.Path);
                companionPublished = true;
            }
            File.Move(temporary, output);
        }
        catch
        {
            if (companionPublished) File.Delete(companion!.Path);
            throw;
        }
        finally
        {
            File.Delete(temporary);
            if (companionTemp is not null) File.Delete(companionTemp);
        }

        static string StagePath(string path) =>
            Path.Combine(Path.GetDirectoryName(path)!, $".disc-calibration-{Guid.NewGuid():N}.tmp");
    }
}
