using DiscImageStudio.BluRay;
using DiscImageStudio.Core;
using DiscImageStudio.Localization;
using DiscImageStudio.Services;

namespace DiscImageStudio.ViewModels;

internal static class BluRayDiffractionProject
{
    internal static BluRayDiscParameters ReadParameters(DiscParametersState state)
    {
        BluRayDiscParameters disc = new(
            checked((uint)ParameterParser.ParsePositiveLong(state.BdTotalSectors, L.T("蓝光总扇区数"))), 1,
            ParameterParser.ParsePositiveDouble(state.BdInnerRadius, L.T("蓝光内半径")),
            ParameterParser.ParsePositiveDouble(state.BdOuterRadius, L.T("蓝光外半径")),
            PitchLinear: ParameterParser.ParseDouble(state.BdPitchLinear, L.T("相对一次项")),
            PitchQuadratic: ParameterParser.ParseDouble(state.BdPitchQuadratic, L.T("相对二次项")),
            PitchCubic: ParameterParser.ParseDouble(state.BdPitchCubic, L.T("相对三次项")),
            UsableSectors: checked((uint)state.GetUsableSectors(OpticalDiscFamily.BluRay)));
        disc.Validate();
        return disc;
    }

    internal static BluRayIsoPlan PrepareDrawing(DiscParametersState state, BluRayDiscParameters disc)
        => BluRayIsoGenerator.PrepareDrawing(disc, state.HasBluRayFiles ? state.BdDataDirectory.Trim() : null,
            state.ResolveVolumeLabel(OpticalDiscFamily.BluRay), filesAtOuterRing: state.HasBluRayFiles && state.BdFilesAtOuterRing);

    internal static double ReadImageOuterRadius(DiscParametersState state, BluRayDiscParameters disc)
        => (disc with
        {
            UsableSectors = checked((uint)state.GetUsableSectors(OpticalDiscFamily.BluRay, applyOuterRingBleed: false)),
        }).OutputOuterRadiusMm;
}
