using System.IO;
using DiscImageStudio.BluRay;
using DiscImageStudio.Burning;
using DiscImageStudio.Core;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;

internal static class MiniDiscWorkflowTests
{
    internal static void Run()
    {
        string folder = Directory.CreateTempSubdirectory("mini-discs-").FullName;
        try
        {
            DiscParametersState state = new(Path.Combine(folder, "presets.json"));
            state.LoadPresets();
            RecentTemplateStore recent = new(Path.Combine(folder, "recent.json"));
            foreach (var (preset, family, expected) in new[]
            {
                ("cd-80mm", ProjectDocument.CdFamily, new ProjectGeometry(24.5, 38, 94_500, UsableSectors: 94_498)),
                ("dvd-5-80mm", ProjectDocument.DvdFamily, new ProjectGeometry(24, 38, 714_544, UsableSectors: 713_936)),
                ("ritek-mini-dvd-r-4x", ProjectDocument.DvdFamily,
                    new ProjectGeometry(23.9084916034392, 37.98427994690561, 713_936,
                        -4.2730771172415196E-07, 1.123634100301808E-05, -1.2578598591863694E-05, 713_936)),
                ("bd-80mm", ProjectDocument.BluRayFamily, new ProjectGeometry(24, 38, 3_804_288, UsableSectors: 3_804_288)),
            })
            {
                ProjectDialogViewModel dialog = new(state, new ProjectDialogRequest(false, PresetId: preset), recent)
                {
                    Name = preset,
                    SaveDirectory = folder,
                };
                Require(dialog.FamilyBadge.EndsWith("8 cm") && dialog.OuterRadiusValue == expected.OuterRadiusMm, preset + " diameter");
                dialog.ConfirmCommand.Execute(null);
                var result = dialog.Result ?? throw new InvalidOperationException(dialog.ErrorMessage);
                ProjectGeometry geometry = new(result.InnerRadiusMm, result.OuterRadiusMm, result.Sectors,
                    result.PitchLinear, result.PitchQuadratic, result.PitchCubic, result.UsableSectors);
                Require(geometry == expected, preset + " geometry, track pitch and capacity");
                ProjectDocument project = new(ProjectJsonStore.CurrentSchemaVersion, preset, family, geometry, [],
                    new ProjectOutputs(Path.Combine(folder, preset + ".iso"), false, "", "DISC", false),
                    null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
                Require(project.Family == result.Family, preset + " family");
                ProjectJsonStore.Save(result.SavePath, project);
                ProjectDocument loaded = ProjectJsonStore.Load(result.SavePath);
                ProjectSession.ApplyToState(loaded, state);
                Require(ProjectSession.CaptureGeometry(loaded, state) == geometry, preset + " round trip");
                dialog.OuterRadiusText = "58";
                Require(dialog.FamilyBadge.EndsWith("12 cm"), preset + " manual change");
            }

            var bd = BluRayDiscPreset.Find("bd-80mm").CreateParameters();
            bd.Validate();
            Require(bd.TotalSectors == 3_804_288 && bd.InnerRadiusMm == 24 && bd.OuterRadiusMm == 38,
                "BD command line geometry matches the editor");
            var mini = new OpticalMediaCapacity(bd.TotalSectors, bd.OutputSectors) { BluRayPhysicalRadiusMm = 40 };
            var standard = new OpticalMediaCapacity(12_219_392, 12_219_392) { BluRayPhysicalRadiusMm = 60 };
            Require(StreamBurnCapacity.CheckDiscSize(OpticalBurnMediaKind.BluRayData, 37.98, mini) == 40
                && StreamBurnCapacity.CheckDiscSize(OpticalBurnMediaKind.BluRayData, 58, standard) == 60, "matching BD sizes");
            Reject(58, mini);
            Reject(38, standard);
        }
        finally { Directory.Delete(folder, recursive: true); }
        Console.WriteLine("mini-discs: CD/DVD/BD templates, project round trips and BD size guard passed");
    }

    private static void Reject(double radius, OpticalMediaCapacity capacity)
    {
        try { StreamBurnCapacity.CheckDiscSize(OpticalBurnMediaKind.BluRayData, radius, capacity); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Mismatched BD size accepted.");
    }

    private static void Require(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException("Mini discs: " + message);
    }
}
