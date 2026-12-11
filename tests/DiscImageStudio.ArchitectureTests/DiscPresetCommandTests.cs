using System.IO;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Dvd;

internal static class DiscPresetCommandTests
{
    internal static void Run()
    {
        DiscPresetJsonDocument presets = DiscPresetJsonStore.LoadBuiltIn();
        CdDiscPresetDefinition cd = presets.CdPresets.First(preset => preset.PitchLinear != 0);
        DvdDiscPresetDefinition dvd = presets.DvdPresets.First(preset => preset.PitchLinear != 0);
        DiscModuleCatalog catalog = new([new CdDiscModule(), new DvdDiscModule()]);

        foreach (string command in new[] { "cd-generate", "cd-preview-warp", "cd-preview-track" })
            RequireChoices(command, presets.CdPresets.Select(preset => preset.Id));
        foreach (string command in new[] { "solve", "calibrate", "simulate" })
            RequireChoices(command, presets.DvdPresets.Select(preset => preset.Id));

        string directory = Path.Combine(Path.GetTempPath(), $"preset-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string source = Path.Combine(directory, "source.bmp");
            WritePattern(source);

            string[] cdGeometry = ["--r0", Text(cd.InnerRadiusMm), "--r1", Text(cd.OuterRadiusMm),
                "--sectors", Text(cd.Sectors), "--pitch-linear", Text(cd.PitchLinear),
                "--pitch-quadratic", Text(cd.PitchQuadratic), "--pitch-cubic", Text(cd.PitchCubic)];
            byte[] cdExplicit = Generate("cd-generate", "cd-explicit.raw", [.. cdGeometry, "--usable-sectors", "150"]);
            byte[] cdPreset = Generate("cd-generate", "cd-preset.raw", ["--preset", cd.Id, "--usable-sectors", "150"]);
            byte[] cdOverride = Generate("cd-generate", "cd-override.raw",
                [$"--preset={cd.Id.ToUpperInvariant()}", "--r0", "30", "--usable-sectors", "150"]);
            Require(cdPreset.AsSpan().SequenceEqual(cdExplicit), "CD preset equals its explicit geometry");
            Require(!cdOverride.AsSpan().SequenceEqual(cdPreset), "explicit CD radius overrides the preset");

            string[] dvdGeometry = ["--inner-radius-mm", Text(dvd.InnerRadiusMm), "--outer-radius-mm", Text(dvd.OuterRadiusMm),
                "--total-sectors", Text(dvd.TotalSectors), "--pitch-linear", Text(dvd.PitchLinear),
                "--pitch-quadratic", Text(dvd.PitchQuadratic), "--pitch-cubic", Text(dvd.PitchCubic)];
            byte[] dvdExplicit = Generate("solve", "dvd-explicit.iso", [.. dvdGeometry, "--fill-sectors", "160"]);
            byte[] dvdPreset = Generate("solve", "dvd-preset.iso", ["--preset", dvd.Id, "--fill-sectors", "160"]);
            byte[] dvdOverride = Generate("solve", "dvd-override.iso",
                [$"--preset={dvd.Id}", "--inner-radius-mm", "30", "--fill-sectors", "160"]);
            Require(dvdPreset.AsSpan().SequenceEqual(dvdExplicit), "DVD preset equals its explicit geometry");
            Require(!dvdOverride.AsSpan().SequenceEqual(dvdPreset), "explicit DVD radius overrides the preset");

            byte[] Generate(string command, string name, string[] arguments)
            {
                string output = Path.Combine(directory, name);
                string[] files = command == "solve"
                    ? ["--image", source, "--iso-output", output]
                    : ["--input", source, "--output", output];
                DiscJobResult result = Execute(command, [.. files, .. arguments]);
                Require(result.Succeeded, $"{command} {string.Join(' ', arguments)}");
                return File.ReadAllBytes(output);
            }

            RequireRejected("cd-generate", ["--input", source, "--output", Path.Combine(directory, "x.raw"), "--preset", "no-such-disc"], cd.Id);
            RequireRejected("solve", ["--image", source, "--iso-output", Path.Combine(directory, "x.iso"), "--preset", "no-such-disc"], dvd.Id);
            RequireRejected("solve", ["--preset", dvd.Id, "--preset", dvd.Id], "more than once");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        DiscJobResult Execute(string command, string[] arguments)
            => catalog.ExecuteAsync(new DiscJobRequest(command, arguments)).GetAwaiter().GetResult();

        void RequireChoices(string command, IEnumerable<string> ids)
        {
            DiscOptionDefinition? option = catalog.Resolve(command).Descriptor.Commands
                .Single(value => value.Name == command).Options.SingleOrDefault(value => value.Name == "preset");
            Require(option?.Choices is { } choices && choices.SequenceEqual(ids), $"{command} lists its presets");
        }

        void RequireRejected(string command, string[] arguments, string expected)
        {
            try { Execute(command, arguments); }
            catch (ArgumentException error)
            {
                Require(error.Message.Contains(expected, StringComparison.Ordinal), $"{command} explains the rejection");
                return;
            }
            throw new InvalidOperationException($"{command} should have rejected {string.Join(' ', arguments)}");
        }
    }

    private static string Text(IFormattable value) => value.ToString(null, System.Globalization.CultureInfo.InvariantCulture);

    // A hand-written 24-bit BMP keeps this test independent of WPF imaging.
    private static void WritePattern(string path)
    {
        const int size = 256;
        using BinaryWriter writer = new(File.Create(path));
        writer.Write((byte)'B');
        writer.Write((byte)'M');
        writer.Write(54 + size * size * 3);
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(size);
        writer.Write(size);
        writer.Write((short)1);
        writer.Write((short)24);
        for (int field = 0; field < 6; field++) writer.Write(0);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                byte level = ((x / 2) ^ (y / 2)) % 2 == 0 ? (byte)0 : (byte)255;
                writer.Write(level);
                writer.Write(level);
                writer.Write(level);
            }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Preset command test failed: {message}");
    }
}
