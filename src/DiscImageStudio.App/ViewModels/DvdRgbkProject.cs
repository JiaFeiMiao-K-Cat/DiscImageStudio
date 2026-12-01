using DiscImageStudio.Core;
using DiscImageStudio.Dvd;
using DiscImageStudio.Localization;

namespace DiscImageStudio.ViewModels;

/// <summary>The same project and geometry restrictions apply to DVD RGBK export and burn.</summary>
internal static class DvdRgbkProject
{
    internal static string ViewingHint => L.Format("ColorArtwork.ViewingHint",
        Math.Round(DvdRgbkStreamingGenerator.ReferenceIncidenceDegrees, 1));

    internal static string WorkflowHint(ProjectDocument? project, DiscParametersState state)
        => IsAvailable(project, state) ? ViewingHint + " " + L.T("DvdRgbk.CompatibilityHint") : L.T("DvdRgbk.ProjectRequired");

    internal static bool IsAvailable(ProjectDocument? project, DiscParametersState state)
    {
        if (project?.IsDvd != true) return false;
        try
        {
            return DvdRgbkStreamingGenerator.IsSupportedGeometry(ProjectSession.CaptureGeometry(project, state));
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    internal static DvdStreamingOptions ReadOptions(ProjectDocument? project, DiscParametersState state)
    {
        if (project?.IsDvd != true)
            throw new ArgumentException(L.T("DvdRgbk.ProjectRequired"));

        ProjectGeometry geometry = ProjectSession.CaptureGeometry(project, state);
        if (!DvdRgbkStreamingGenerator.IsSupportedGeometry(geometry))
            throw new ArgumentException(L.T("DvdRgbk.ProjectRequired"));

        return new DvdStreamingOptions(checked((uint)geometry.Sectors), geometry.InnerRadiusMm,
            geometry.OuterRadiusMm, PitchLinear: geometry.PitchLinear, PitchQuadratic: geometry.PitchQuadratic,
            PitchCubic: geometry.PitchCubic, UsableSectors: checked((uint)(geometry.UsableSectors ?? geometry.Sectors)));
    }

    internal static DvdHybridStreamingPlan? PrepareHybrid(DvdStreamingOptions options, DiscParametersState state)
        => state.HasDvdFiles ? DvdStreamingGenerator.PrepareHybrid(state.DvdDataDirectory.Trim(), options,
            state.ResolveVolumeLabel(OpticalDiscFamily.Dvd), state.DvdFilesAtOuterRing) : null;
}
