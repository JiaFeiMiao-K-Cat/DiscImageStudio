using DiscImageStudio.Burning;
using DiscImageStudio.Cd;
using DiscImageStudio.Core;
using DiscImageStudio.Localization;

namespace DiscImageStudio.ViewModels;

/// <summary>Shared project and disc checks for CD RGBK artwork.</summary>
internal static class CdRgbkProject
{
    internal static CdAtipInfo? CalibratedAtip(CdDiscParameters disc)
    {
        var profile = CdRgbkStreamingGenerator.FindProfile(disc);
        return profile?.Preset.Id switch
        {
            CdRgbkStreamingGenerator.CdR43438PresetId => new("97m34s23f", "79m59s73f", 359_848, IsRewritable: false),
            CdRgbkStreamingGenerator.PresetId => new("97m34s23f", "79m59s74f", 359_849, IsRewritable: true),
            _ => null,
        };
    }

    internal static CdAtipInfo? ResolveBurnAtip(CdAtipInfo? calibrated, OpticalMediaCapacity capacity)
    {
        if (calibrated is null)
            return capacity.CdAtip;

        // A different lead-out changes the write limit. Pin the complete observed ATIP
        // for the locked check, falling back to the calibrated identity if the probe was incomplete.
        CdAtipInfo expected = capacity.CdAtip ?? calibrated;
        if (expected.IsRewritable != calibrated.IsRewritable || expected.LeadInTime != calibrated.LeadInTime
            || expected.LeadOutSectors != capacity.TotalSectors)
            throw new ArgumentException(L.T("CdRgbk.MediaRequired"));
        return expected;
    }

    internal static string ViewingHint => L.Format("ColorArtwork.ViewingHint",
        Math.Round(CdRgbkStreamingGenerator.ReferenceIncidenceDegrees, 2));

    internal static string UnavailableReason(DiscParametersState state)
        => L.T(!state.IsCdAudioMode ? "CdRgbk.RequiresAudioTrack" : "CdRgbk.ProjectRequired");

    internal static bool IsAvailable(ProjectDocument? project, DiscParametersState state)
    {
        if (project?.IsCd != true || !state.IsCdAudioMode) return false;
        try
        {
            return CdRgbkStreamingGenerator.IsSupportedGeometry(ProjectSession.CaptureGeometry(project, state));
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    internal static CdDiscParameters ReadOptions(ProjectDocument? project, DiscParametersState state)
    {
        if (project?.IsCd != true || !state.IsCdAudioMode)
            throw new ArgumentException(UnavailableReason(state));

        ProjectGeometry geometry = ProjectSession.CaptureGeometry(project, state);
        if (!CdRgbkStreamingGenerator.IsSupportedGeometry(geometry))
            throw new ArgumentException(L.T("CdRgbk.ProjectRequired"));
        var profile = CdRgbkStreamingGenerator.FindProfile(geometry);

        return new CdDiscParameters(geometry.InnerRadiusMm, geometry.OuterRadiusMm, geometry.Sectors,
            LinearVelocityMmPerSecond: profile?.Preset.LinearVelocityMmPerSecond
                ?? CdDiscParameters.StandardLinearVelocityMmPerSecond,
            ImageOuterRadiusMm: geometry.OuterRadiusMm, PitchLinear: geometry.PitchLinear,
            PitchQuadratic: geometry.PitchQuadratic, PitchCubic: geometry.PitchCubic,
            UsableSectors: geometry.UsableSectors);
    }
}
