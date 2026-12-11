using System.IO;
using System.Windows.Threading;
using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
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
            Console.WriteLine($"cd-rgbk-project: passed ({presets.Count} built-in presets and custom project workflow)");
        }
        finally
        {
            directory.Delete(recursive: true);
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
