using System.IO;
using DiscImageStudio.BluRay;
using DiscImageStudio.Burning;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;

internal static class BluRaySidecarTests
{
    internal static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "bd-sidecar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            TestRoundtrip(directory);
            TestRejection(directory);
            TestModuleWritesSidecar(directory);
            TestColorPublication(directory);
            TestColorExportAndBurnProducers(directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        Console.WriteLine("blu-ray-sidecar: passed (legacy recovery, color export, replacement and failed publication)");
    }

    private static void TestRoundtrip(string directory)
    {
        BluRayDiscParameters disc = new(1024);
        BluRayIsoPlan plan = BluRayIsoGenerator.PrepareDrawing(disc);
        string iso = Path.Combine(directory, "picture.iso");
        BluRayIsoMetadata metadata = BluRayIsoMetadata.FromPlan(
            plan,
            Path.Combine(directory, "source.png"),
            iso,
            invertMapping: true,
            new ToneProfile(0.75, ToneProfile.TwoLevels, -4, SrgbLinearization: true),
            DateTimeOffset.UtcNow);
        metadata.Save(iso);

        BluRayIsoMetadata loaded = BluRayIsoMetadata.TryLoad(iso)
            ?? throw new InvalidOperationException("BD sidecar did not load.");
        Require(loaded.TotalSectors == 1024, "sectors");
        Require(loaded.DrawingStartSector == 0 && loaded.DrawingEndSectorExclusive == 1024, "drawing bounds");
        Require(loaded.InvertMapping, "polarity");
        Require(loaded.Tone.SrgbLinearization && Math.Abs(loaded.Tone.DitherStrength - 0.75) < 1e-12,
            "tone profile");
        Require(loaded.IsoBytes == disc.ContentLength && loaded.ContentLength == disc.ContentLength,
            "content length");
        Require(loaded.VolumeLabel == "BD_IMAGE" && loaded.DataDirectory is null, "volume metadata");
        Require(!loaded.IsDiffraction && !File.ReadAllText(BluRayIsoMetadata.PathFor(iso)).Contains(
            "\"isDiffraction\"", StringComparison.Ordinal), "ordinary sidecar mode defaults off");
    }

    private static void TestRejection(string directory)
    {
        string iso = Path.Combine(directory, "bad.iso");
        File.WriteAllText(BluRayIsoMetadata.PathFor(iso), "{ \"format\": \"other\", \"totalSectors\": 32 }");
        Require(BluRayIsoMetadata.TryLoad(iso) is null, "wrong format is ignored");

        BluRayIsoMetadata invalid = new(
            "source.png", iso, 0, 1000, 24, 58, false, ToneProfile.LegacyBinary,
            0, 1000, 24, 58, "BD_IMAGE", null, null, DateTimeOffset.UtcNow);
        try
        {
            invalid.Save(iso);
            throw new InvalidOperationException("BD sidecar accepted unaligned sectors.");
        }
        catch (InvalidDataException)
        {
        }

        File.WriteAllText(BluRayIsoMetadata.PathFor(iso), "not json");
        Require(BluRayIsoMetadata.TryLoad(iso) is null, "malformed JSON is ignored");
    }

    private static void TestModuleWritesSidecar(string directory)
    {
        string iso = Path.Combine(directory, "module.iso");
        BluRayDiscModule module = new((_, _) => new BluRayGray8Raster(8, 8, Enumerable.Repeat((byte)128, 64).ToArray()));
        DiscJobResult result = module.ExecuteAsync(new DiscJobRequest("bd-generate",
        [
            "--input", Path.Combine(directory, "source.png"),
            "--output", iso,
            "--total-sectors", "32",
            "--tone-dither", "1",
            "--tone-gamma", "true",
            "--invert", "true",
        ])).GetAwaiter().GetResult();
        Require(result.Succeeded, "module generation");
        Require(File.Exists(BluRayIsoMetadata.PathFor(iso)), "module writes the sidecar");
        BluRayIsoMetadata metadata = BluRayIsoMetadata.TryLoad(iso)
            ?? throw new InvalidOperationException("module sidecar did not load.");
        Require(metadata.InvertMapping && metadata.Tone.SrgbLinearization, "module polarity and gamma");
        Require(metadata.Tone.DitherStrength == 1, "module dither");
        Require(new FileInfo(iso).Length == 32L * 2048, "module ISO length");
    }

    private static void TestColorPublication(string directory)
    {
        string iso = Path.Combine(directory, "color.iso");
        var request = new BluRayImageRequest(Path.Combine(directory, "source.png"), iso, new(32),
            ToneProfile.LegacyBinary, InvertMapping: true);
        BluRayImageGenerator.GenerateDiffraction(request, (_, disc, _) =>
            BluRayDiffractionArtwork.FromBgra32(disc, 1, 1, new byte[] { 0, 0, 255, 255 }));
        string sidecar = BluRayIsoMetadata.PathFor(iso);
        byte[] colorImage = File.ReadAllBytes(iso);
        string colorMetadata = File.ReadAllText(sidecar);
        Require(BluRayIsoMetadata.TryLoad(iso) is { IsDiffraction: true, InvertMapping: true }
            && colorImage.Length == 65_536, "color ISO and mode marker");

        var plain = new BluRayImageGenerator((_, _) => new(1, 1, new byte[] { 255 }));
        if (OperatingSystem.IsWindows())
        {
            using var lockedIso = new FileStream(iso, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                plain.Generate(request);
                throw new InvalidOperationException("A locked ISO was replaced.");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            Require(File.ReadAllText(sidecar) == colorMetadata
                && File.ReadAllBytes(iso).AsSpan().SequenceEqual(colorImage), "failed replacement restores the previous pair");
        }

        plain.Generate(request);
        Require(BluRayIsoMetadata.TryLoad(iso) is { IsDiffraction: false }
            && !File.ReadAllBytes(iso).AsSpan().SequenceEqual(colorImage), "ordinary replacement updates the mode marker");
        Require(!Directory.EnumerateFiles(directory, "*.partial*").Any()
            && !Directory.EnumerateFiles(directory, "*.publish.lock").Any(), "publication leaves no staging files");
    }

    private static void TestColorExportAndBurnProducers(string directory)
    {
        string source = Path.Combine(directory, "color-source.png");
        RasterCodec.SavePng(source, 2, 2, new byte[]
        {
            0, 0, 255, 255, 0, 255, 0, 255,
            255, 0, 0, 255, 0, 0, 0, 255,
        }, grayscale: false);
        var presets = DiscPresetJsonStore.LoadBuiltIn().BluRayPresets!;
        foreach (var (id, rewritable) in new[]
        {
            ("bd-r-verbatim-64099", false),
            ("bd-re-verbatim-43614", true),
        })
        {
            var preset = presets.Single(item => item.Id == id);
            var disc = new BluRayDiscParameters(checked((uint)preset.TotalSectors), 1,
                preset.InnerRadiusMm, preset.OuterRadiusMm, PitchLinear: preset.PitchLinear,
                PitchQuadratic: preset.PitchQuadratic, PitchCubic: preset.PitchCubic, UsableSectors: 32);
            string iso = Path.Combine(directory, id + ".iso");
            var request = new BluRayImageRequest(source, iso, disc, ToneProfile.LegacyBinary);
            double canvasRadius = disc.OutputOuterRadiusMm;
            BluRayImageGenerator.GenerateDiffraction(request,
                (path, geometry, ct) => BluRayImageLoader.LoadDiffraction(path, geometry, canvasRadius, ct));
            Require(BluRayIsoMetadata.TryLoad(iso) is { IsDiffraction: true, UsableSectors: 32 },
                id + " color sidecar");
            BluRayIsoPlan plan = BluRayIsoGenerator.PrepareDrawing(disc);
            OpticalBurnRequest burn = BurnViewModel.CreateBluRayDiffractionBurnRequest(source, plan, canvasRadius,
                "offline", null, rewritable ? BluRayRewritablePreparation.Overwrite : null);
            using var nominal = new MemoryStream();
            burn.ProduceContent(nominal, CancellationToken.None);
            byte[] exported = File.ReadAllBytes(iso);
            Require(exported.AsSpan().SequenceEqual(nominal.ToArray()), id + " matching export and nominal burn");
            if (rewritable)
            {
                const uint mappedPsn = BluRayDiscParameters.FirstLayer0PhysicalSector + 96;
                using var mapped = new MemoryStream();
                burn.ProduceMappedBluRayContent!(mapped, mappedPsn, 32, CancellationToken.None);
                BluRayIsoPlan mappedPlan = plan.WithPhysicalLayout(mappedPsn, 32);
                var artwork = BluRayImageLoader.LoadDiffraction(source, mappedPlan.Disc, canvasRadius);
                using var expected = new MemoryStream();
                BluRayIsoGenerator.GenerateDiffractionToStream(expected, mappedPlan, artwork);
                Require(mapped.ToArray().AsSpan().SequenceEqual(expected.ToArray())
                    && !exported.AsSpan().SequenceEqual(mapped.ToArray()), id + " drive-provided PSN remaps color payload");
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Blu-ray sidecar: " + message + ".");
        }
    }
}
