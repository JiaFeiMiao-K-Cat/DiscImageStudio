using DiscImageStudio.Core;

namespace DiscImageStudio.Cd;

/// <summary>The target disc geometry and placement convention for the CD RGBK recipe.</summary>
public sealed record CdRgbkProfile(CdDiscPresetDefinition Preset, bool IsRewritable, int PlacementDelayFrames);
