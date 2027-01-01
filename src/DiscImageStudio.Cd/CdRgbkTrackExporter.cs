using System.IO;
using DiscImageStudio.ImageIO;

namespace DiscImageStudio.Cd;

public static class CdRgbkTrackExporter
{
    /// <summary>Writes CD RGBK PCM as a WAV, with the same optional CUE format as other CD-DA tracks.</summary>
    public static CdGenerationSummary ExportWave(RasterSource imagePath, string outputPath, CdDiscParameters parameters,
        bool writeCue = true, Action<CdProgress>? progress = null, CancellationToken cancellationToken = default,
        string? publishedPath = null)
    {
        CdRgbkStreamingGenerator.ValidateOptions(parameters);
        string? presetId = CdRgbkStreamingGenerator.FindProfile(parameters)?.Preset.Id;

        RasterSource source = imagePath.WithFullPath();
        string output = Path.GetFullPath(outputPath);
        string finalPath = Path.GetFullPath(publishedPath ?? output);
        if (!Path.GetExtension(output).Equals(".wav", StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(output).Equals(Path.GetFileName(finalPath), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("CD RGBK requires a .wav filename.", nameof(outputPath));
        if (source.Path.Equals(finalPath, StringComparison.OrdinalIgnoreCase) || source.Path.Equals(output, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The output must not overwrite the source image.", nameof(outputPath));

        CdWaveFile.ValidateLength(parameters.TotalBytes);
        cancellationToken.ThrowIfCancellationRequested();
        CdGenerationSummary summary;
        using (var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 1_048_576, FileOptions.SequentialScan))
        {
            CdWaveFile.WriteHeader(stream, parameters.TotalBytes);
            summary = CdRgbkStreamingGenerator.Generate(source, stream, parameters, progress, cancellationToken);
            if (stream.Length != parameters.TotalBytes + CdWaveFile.HeaderBytes)
                throw new IOException("The CD RGBK track did not cover the requested sectors.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        CdTrackMetadata.Save(output, new CdTrackMetadata(source.Path, finalPath, parameters.InnerRadiusMm,
            parameters.OuterRadiusMm, parameters.Sectors, parameters.LinearVelocityMmPerSecond,
            parameters.StartAngleRadians * 180.0 / Math.PI, parameters.ImageOuterRadiusMm, Interleaved: true,
            PitchLinear: parameters.PitchLinear, PitchQuadratic: parameters.PitchQuadratic,
            PitchCubic: parameters.PitchCubic, UsableSectors: parameters.UsableSectors,
            SourceImageOuterRadiusMm: parameters.SourceImageOuterRadiusMm)
        {
            Format = CdTrackMetadata.RgbkFormatName,
            PaletteId = CdRgbkPcmEncoder.PaletteId,
            GeometryPresetId = presetId == CdRgbkStreamingGenerator.PresetId ? null : presetId,
            PlacementDelayFrames = CdRgbkStreamingGenerator.GetPlacementDelayFrames(parameters),
        });
        string? cue = writeCue ? CdWaveFile.WriteCue(output) : null;
        return summary with { OutputTrack = output, CueSheetPath = cue };
    }
}
