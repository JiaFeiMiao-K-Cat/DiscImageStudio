namespace DiscImageStudio.ViewModels;

// The setup editor may contain unfinished text or differ from the frozen calibration
// target. Preserve it verbatim, including entries for the other two disc families.
internal sealed record DiscInputSnapshot(
    DiscInputSnapshot.Geometry Cd, DiscInputSnapshot.Geometry Dvd, DiscInputSnapshot.Geometry Bd,
    bool CdInterleave, bool DvdReadCompatibility, string DvdReadCompatibilityMode, bool BdInvertMapping)
{
    internal sealed record Geometry(string Preset, string Sectors, string Usable, string Inner, string Outer,
        string Linear, string Quadratic, string Cubic);

    internal static DiscInputSnapshot Capture(DiscParametersState s) => new(
        new(s.SelectedCdPreset.Id, s.CdSectors, s.CdUsableSectors, s.CdInnerRadius, s.CdOuterRadius,
            s.CdPitchLinear, s.CdPitchQuadratic, s.CdPitchCubic),
        new(s.SelectedDvdPreset.Id, s.DvdTotalSectors, s.DvdUsableSectors, s.DvdInnerRadius, s.DvdOuterRadius,
            s.DvdPitchLinear, s.DvdPitchQuadratic, s.DvdPitchCubic),
        new(s.SelectedBluRayPreset.Id, s.BdTotalSectors, s.BdUsableSectors, s.BdInnerRadius, s.BdOuterRadius,
            s.BdPitchLinear, s.BdPitchQuadratic, s.BdPitchCubic),
        s.CdInterleave, s.DvdReadCompatibility, s.DvdReadCompatibilityMode, s.BdInvertMapping);

    internal void ApplyTo(DiscParametersState s)
    {
        (s.CdSectors, s.CdUsableSectors, s.CdInnerRadius, s.CdOuterRadius) = (Cd.Sectors, Cd.Usable, Cd.Inner, Cd.Outer);
        (s.CdPitchLinear, s.CdPitchQuadratic, s.CdPitchCubic) = (Cd.Linear, Cd.Quadratic, Cd.Cubic);
        (s.DvdTotalSectors, s.DvdUsableSectors, s.DvdInnerRadius, s.DvdOuterRadius) = (Dvd.Sectors, Dvd.Usable, Dvd.Inner, Dvd.Outer);
        (s.DvdPitchLinear, s.DvdPitchQuadratic, s.DvdPitchCubic) = (Dvd.Linear, Dvd.Quadratic, Dvd.Cubic);
        (s.BdTotalSectors, s.BdUsableSectors, s.BdInnerRadius, s.BdOuterRadius) = (Bd.Sectors, Bd.Usable, Bd.Inner, Bd.Outer);
        (s.BdPitchLinear, s.BdPitchQuadratic, s.BdPitchCubic) = (Bd.Linear, Bd.Quadratic, Bd.Cubic);
        s.CdInterleave = CdInterleave;
        s.DvdReadCompatibility = DvdReadCompatibility;
        s.DvdReadCompatibilityMode = DvdReadCompatibilityMode;
        s.BdInvertMapping = BdInvertMapping;
        if (s.CdPresets.FirstOrDefault(p => p.Id == Cd.Preset) is { } cd)
            s.ApplyCdDiscPreset(cd, writeGeometry: false);
        if (s.DvdPresets.FirstOrDefault(p => p.Id == Dvd.Preset) is { } dvd)
            s.ApplyDvdDiscPreset(dvd, writeGeometry: false);
        if (s.BluRayPresets.FirstOrDefault(p => p.Id == Bd.Preset) is { } bd)
            s.ApplyBluRayDiscPreset(bd, writeGeometry: false);
    }
}
