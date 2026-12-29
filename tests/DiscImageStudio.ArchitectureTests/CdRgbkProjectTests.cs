using System.IO;
using System.Windows.Threading;
using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DiscImageStudio.ViewModels;

internal static class CdRgbkProjectTests
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("cd-rgbk-project-");
        try
        {
            var presets = DiscPresetJsonStore.LoadBuiltIn().CdPresets;
            DiscParametersState state = new(Path.Combine(directory.FullName, "presets.json"));
            foreach (var preset in presets)
            {
                var geometry = new ProjectGeometry(preset.InnerRadiusMm, preset.OuterRadiusMm, preset.Sectors,
                    preset.PitchLinear, preset.PitchQuadratic, preset.PitchCubic,
                    CdDiscPreset.ResolveUsableSectors(preset.Sectors, preset.UsableSectors));
                var project = MakeProject(preset.Id, geometry, directory.FullName);
                ProjectSession.ApplyToState(project, state);
                Require(!state.CdUseRgbk, $"{preset.Id} opens with the saved default mode");
                CheckOptions(project, state, preset.LinearVelocityMmPerSecond);
            }

            var custom = MakeProject("custom", new ProjectGeometry(24.63, 57.91, 333_424,
                PitchLinear: 0.001, PitchQuadratic: -0.0004, PitchCubic: 0.0002, UsableSectors: 320_000),
                directory.FullName);
            WpfTestHost.Run(() => CheckCustomWorkflow(custom, directory.FullName));
            RgbkNativeSamplingTests.Run(directory.FullName);
            CheckInterleavedPlacement();
            CheckLineBetweenFrameCenters(directory.FullName);
            CheckChunkTails(directory.FullName, presets.Single(item => item.Id == CdRgbkStreamingGenerator.PresetId));
            Console.WriteLine($"cd-rgbk-project: passed ({presets.Count} built-in presets and custom project workflow)");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckInterleavedPlacement()
    {
        // Follow the 24 monochrome data lanes from a logical frame to PCM and
        // back through the forward CIRC delays. F2 slots 12..15 carry C2 parity.
        ReadOnlySpan<int> pcmLanes = [0, 1, 8, 9, 16, 17, 2, 3, 10, 11, 18, 19,
            4, 5, 12, 13, 20, 21, 6, 7, 14, 15, 22, 23];
        for (int lane = 0; lane < pcmLanes.Length; lane++)
        {
            int slot = lane < 12 ? lane : lane + 4;
            int forward = (slot < 12 ? 2 : 0) + 4 * slot + (slot % 2 == 0 ? 1 : 0);
            int pcm = lane + CddaInterleaveTable.FileOffsetFor(lane);
            Require(pcm % CdRgbkPcmEncoder.FrameBytes == pcmLanes[lane]
                && pcm / CdRgbkPcmEncoder.FrameBytes + forward == CdRgbkStreamingGenerator.PlacementDelayFrames,
                $"RGBK and interleaved calibration share the same origin on data lane {lane}");
        }
    }

    private static void CheckLineBetweenFrameCenters(string directory)
    {
        const int side = 1024, frame = 120, bytes = CdRgbkPcmEncoder.FrameBytes;
        string image = Path.Combine(directory, "between-frames.png");
        byte[] pixels = new byte[side * side];
        pixels.AsSpan(side * side / 2, side).Fill(255);
        RasterCodec.SavePng(image, side, side, pixels, grayscale: true);

        // Each frame spans 1.44 pixels. Cross the white row's midpoint exactly at the frame boundary.
        var disc = new CdDiscParameters(24.5, 56.8, 359_847, UsableSectors: 3, SourceImageOuterRadiusMm: 58);
        var (radius, angle) = disc.PolarFromByte(frame * bytes);
        disc = disc with { StartAngleRadians = Math.Asin(58 / (side * radius)) - angle };
        using var legacy = new MemoryStream();
        using var actual = new MemoryStream();
        CdRgbkStreamingGenerator.GenerateFrameReference(image, legacy, disc);
        CdRgbkStreamingGenerator.Generate(image, actual, disc);
        byte[] old = legacy.ToArray(), pcm = actual.ToArray();
        Require(old.LongLength == disc.TotalBytes && pcm.LongLength == disc.TotalBytes
            && old.AsSpan(bytes).SequenceEqual(old.AsSpan(0, old.Length - bytes)),
            "whole-frame sampling misses the stripe completely");

        // Fixed CIRC slots 0 and 11 arrive 3 and 46 frames after their respective PCM bytes.
        // On turn zero white selects R. The later slot has already crossed back into K.
        const int physicalFrame = frame + 111;
        int early = (physicalFrame - 3) * bytes + 1, late = (physicalFrame - 46) * bytes + 18;
        Require(pcm[early] == 0xb6 && pcm[early] != old[early] && pcm[late] == old[late]
            && pcm[early - bytes] == old[early - bytes] && pcm[early + bytes] == old[early + bytes],
            "the one-pixel line affects only the expected portion of the physical frame");
    }

    private static void CheckChunkTails(string directory, CdDiscPresetDefinition preset)
    {
        string image = Path.Combine(directory, "quadrants.png");
        RasterCodec.SavePng(image, 2, 2, [
            0, 0, 255, 255, 0, 255, 0, 255,
            255, 0, 0, 255, 255, 255, 255, 255
        ], grayscale: false);
        var artwork = CdRgbkArtwork.Load(image, CancellationToken.None);
        var encoder = new CdRgbkPcmEncoder(default, protectDarkInteriors: true);
        CheckMiniDisc(directory, image, artwork, encoder);
        foreach (int sectors in new[] { 127, 128, 129, 1137 })
        {
            var disc = new CdDiscParameters(preset.InnerRadiusMm, preset.OuterRadiusMm, preset.Sectors,
                preset.LinearVelocityMmPerSecond, StartAngleRadians: -.37, PitchLinear: preset.PitchLinear,
                PitchQuadratic: preset.PitchQuadratic, PitchCubic: preset.PitchCubic,
                UsableSectors: sectors, SourceImageOuterRadiusMm: 58);
            // Encode the whole track at once. Only its actual ends get dark padding.
            ulong[] labels = SampleSlots(artwork, disc, sectors * CdRgbkPcmEncoder.FramesPerSector);
            byte[] expected = new byte[disc.TotalBytes];
            EncodeReference(encoder, labels, expected);

            using var output = new MemoryStream();
            List<long> progress = [];
            CdRgbkStreamingGenerator.Generate(image, output, disc, p => progress.Add(p.CompletedBytes));
            Require(output.ToArray().AsSpan().SequenceEqual(expected), $"RGBK lookahead and dark tail at {sectors} sectors");
            long[] boundaries = sectors > 1024
                ? [0, 1024L * CdDiscParameters.BytesPerSector, disc.TotalBytes] : [0, disc.TotalBytes];
            Require(progress.SequenceEqual(boundaries), $"RGBK progress at {sectors} sectors");
        }
    }

    private static void CheckMiniDisc(string directory, string image, CdRgbkArtwork artwork, CdRgbkPcmEncoder encoder)
    {
        var mini = new CdDiscParameters(24.5, 38, 94_500, ImageOuterRadiusMm: 38,
            PitchLinear: .001, PitchQuadratic: -.0004, PitchCubic: .0002, SourceImageOuterRadiusMm: 38);
        Require(CdRgbkStreamingGenerator.FindProfile(mini) is null
            && CdRgbkStreamingGenerator.GetPlacementDelayFrames(mini) == 111,
            "an unprofiled 8 cm CD uses the same placement as a measured CD");

        // A one-sector output ends inside the leading K padding. The second
        // sector reaches the first image frames. Neither case may grow the track.
        foreach (int sectors in new[] { 1, 2, 129 })
        {
            var clipped = mini with { UsableSectors = sectors };
            byte[] expected = new byte[clipped.TotalBytes];
            EncodeReference(encoder, SampleSlots(artwork, clipped, sectors * CdRgbkPcmEncoder.FramesPerSector), expected);
            using var output = new MemoryStream();
            CdRgbkStreamingGenerator.Generate(image, output, clipped);
            Require(output.ToArray().AsSpan().SequenceEqual(expected), $"mini CD placement at {sectors} sectors");
        }

        var disc = mini with { UsableSectors = 129 };
        string wave = Path.Combine(directory, "mini.wav");
        CdRgbkTrackExporter.ExportWave(image, wave, disc, writeCue: false);
        using var stream = new MemoryStream();
        CdRgbkStreamingGenerator.Generate(image, stream, disc);
        Require(File.ReadAllBytes(wave).AsSpan(CdWaveFile.HeaderBytes).SequenceEqual(stream.ToArray()),
            "mini CD export and streaming use identical PCM");
        Require(CdTrackMetadata.TryLoad(wave) is { IsRgbk: true, GeometryPresetId: null, PlacementDelayFrames: 111 } metadata
            && metadata.CreateParameters() == disc, "mini CD sidecar records placement and clipping without a profile");
    }

    private static ulong[] SampleSlots(CdRgbkArtwork artwork, CdDiscParameters disc, int frames)
    {
        var spiral = new CdRgbkStreamingGenerator.ReferenceSpiral(disc);
        ulong[] labels = new ulong[frames + CdRgbkPcmEncoder.RankedLookaheadFrames];
        Array.Fill(labels, 0x00ff_ffff_ffff_ffffUL);
        const int delay = 111;
        int centerInterval = 0, slotInterval = 0;
        for (int frame = 0; frame < frames - delay; frame++)
        {
            var center = spiral.At((frame + .5) * spiral.FrameLengthMm, ref centerInterval);
            int turn = (int)(center.Angle / Math.Tau), threshold = 0;
            for (int bit = 0; bit < 16; bit++)
                threshold = (threshold << 1) | ((turn >> bit) & 1);

            ulong packed = 0;
            for (int slot = 0; slot < 28; slot++)
            {
                double fraction = (49.5 + 17 * slot) / 588;
                var (radius, angle) = spiral.At((frame + fraction) * spiral.FrameLengthMm, ref slotInterval);
                double scale = artwork.Center * radius / disc.SamplingImageOuterRadiusMm;
                var (sin, cos) = Math.SinCos(angle + disc.StartAngleRadians);
                byte color = artwork.Sample(scale * cos, scale * sin).Classify((ushort)threshold);
                packed |= (ulong)color << (2 * slot);
            }
            labels[frame + delay] = packed;
        }
        return labels;
    }

    private static void EncodeReference(CdRgbkPcmEncoder encoder, ulong[] labels, Span<byte> pcm)
    {
        // CIRC arrivals are at least three frames apart. Project one PCM row's 28 requests
        // onto the old scalar label sequence so the original C2 encoder can serve as the oracle.
        static byte Color(ulong word, int slot) => (byte)((word >> (2 * slot)) & 3);
        Span<byte> row = stackalloc byte[1 + CdRgbkPcmEncoder.RankedLookaheadFrames];
        for (int frame = 0; !pcm.IsEmpty; frame++)
        {
            row.Fill(3);
            for (int slot = 0; slot < 28; slot++)
            {
                int delay = slot * 4 + (slot % 2 == 0 ? 1 : 0);
                int arrival = frame + delay;
                ulong word = labels[arrival];
                row[delay] = Color(word, slot);
                if (slot < 12)
                    row[delay + 2] = Color(labels[arrival + 2], slot);
                if (slot < 20) continue;

                // One bright neighbour is enough to mark a dark slot as a boundary for C2 ranking.
                bool edge = Color(word, slot - 1) != 3 || (slot < 27 && Color(word, slot + 1) != 3);
                row[delay - 1] = edge ? (byte)0 : Color(labels[arrival - 1], slot);
                row[delay + 1] = Color(labels[arrival + 1], slot);
            }
            encoder.Fill(row, 0, pcm[..CdRgbkPcmEncoder.FrameBytes]);
            pcm = pcm[CdRgbkPcmEncoder.FrameBytes..];
        }
    }

    private static void CheckCustomWorkflow(ProjectDocument project, string directory)
    {
        var offline = new OfflineDevices();
        var shell = new ShellViewModel(Dispatcher.CurrentDispatcher, offline, offline);
        try
        {
            // Set the in-memory document as other workflow tests do, leaving recent-project history untouched.
            typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.CurrentProject))!.SetValue(shell, project);
            shell.IsProjectOpen = true;
            ProjectSession.ApplyToState(project, shell.State);
            shell.LivePreview.SetDiscType(OpticalDiscFamily.CompactDisc, clearResult: true);
            shell.IsDirty = false;

            CheckOptions(project, shell.State, CdDiscParameters.StandardLinearVelocityMmPerSecond);
            Require(CdRgbkStreamingGenerator.FindProfile(project.Geometry) is null,
                "custom geometry does not claim a measured profile");
            Require(shell.Export.ShowCdRgbkMode && shell.Export.CanEditCdRgbkMode
                && shell.Burn.ShowCdRgbkMode && shell.Burn.CanEditCdRgbkMode,
                "custom CD geometry enables both workspace switches");
            Require(!shell.Export.IsCdRgbk && !shell.Burn.IsCdRgbk && !shell.LivePreview.IsCdRgbkDesignPreview,
                "the custom project's default mode is shared");

            shell.Export.State.CdUseRgbk = true;
            Require(ReferenceEquals(shell.Export.State, shell.Burn.State)
                && shell.Export.IsCdRgbk && shell.Burn.IsCdRgbk && shell.LivePreview.IsCdRgbkDesignPreview
                && shell.Export.GenerateCommand.CanExecute(null) && shell.IsDirty,
                "editing the color switch changes export, burn, design preview and the dirty flag");

            shell.State.CdDataDirectory = directory;
            Require(!CdRgbkProject.IsAvailable(project, shell.State) && !shell.Export.GenerateCommand.CanExecute(null),
                "CD-DA color generation is unavailable when the project includes data files");
            shell.State.CdDataDirectory = string.Empty;
            Require(CdRgbkProject.IsAvailable(project, shell.State) && shell.Export.GenerateCommand.CanExecute(null),
                "removing the data folder restores color generation");

            string path = Path.Combine(directory, "custom.discproj");
            ProjectJsonStore.Save(path, project with
            {
                Geometry = ProjectSession.CaptureGeometry(project, shell.State),
                Outputs = ProjectSession.CaptureOutputs(project, shell.State),
            });
            shell.Burn.State.CdUseRgbk = false;
            Require(!shell.Export.IsCdRgbk && !shell.Burn.IsCdRgbk && !shell.LivePreview.IsCdRgbkDesignPreview,
                "changing the same switch in the burn workspace clears all three modes");
            ProjectDocument reopened = ProjectJsonStore.Load(path);
            ProjectSession.ApplyToState(reopened, shell.State);
            Require(reopened.Geometry == project.Geometry && reopened.Outputs.CdUseRgbk && reopened.Outputs.WriteCue
                && shell.Export.IsCdRgbk && shell.Burn.IsCdRgbk && shell.LivePreview.IsCdRgbkDesignPreview,
                "saving and reopening preserves the custom geometry and color/CUE flags");
        }
        finally
        {
            shell.LivePreview.OnWindowClosed();
        }
    }

    private static void CheckOptions(ProjectDocument project, DiscParametersState state, double velocity)
    {
        Require(CdRgbkProject.IsAvailable(project, state), $"{project.Name} allows CD color artwork");
        CdDiscParameters options = CdRgbkProject.ReadOptions(project, state);
        Require(CdRgbkStreamingGenerator.GetPlacementDelayFrames(options) == 111,
            $"{project.Name} uses the interleaved CD frame origin");
        ProjectGeometry geometry = project.Geometry;
        Require(options.Sectors == geometry.Sectors && options.OutputSectors == geometry.UsableSectors
            && options.InnerRadiusMm == geometry.InnerRadiusMm && options.OuterRadiusMm == geometry.OuterRadiusMm
            && options.PitchLinear == geometry.PitchLinear && options.PitchQuadratic == geometry.PitchQuadratic
            && options.PitchCubic == geometry.PitchCubic && options.LinearVelocityMmPerSecond == velocity,
            $"{project.Name} uses project geometry, capacity and velocity");
    }

    private static ProjectDocument MakeProject(string name, ProjectGeometry geometry, string directory)
        => new(ProjectJsonStore.CurrentSchemaVersion, name, ProjectDocument.CdFamily, geometry, [],
            new ProjectOutputs(Path.Combine(directory, name + ".wav"), true, string.Empty, "CD_RGBK", true),
            null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("CD RGBK project: " + message);
    }

    private sealed class OfflineDevices : IOpticalDiscBurner, IOpticalDriveProbe
    {
        public Task<IReadOnlyList<OpticalBurnDevice>> GetDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OpticalBurnDevice>>([]);

        public Task<OpticalDriveProbeResult> ProbeAsync(string? preferredDeviceId = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new OpticalDriveProbeResult([], null, null));

        public Task<long> GetMediaSectorCountAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<OpticalWriteSpeed>> GetSupportedWriteSpeedsAsync(string deviceId, OpticalBurnMediaKind mediaKind,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OpticalBurnResult> BurnAsync(OpticalBurnRequest request,
            IProgress<OpticalBurnProgress>? progress = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
