namespace DiscImageStudio.ViewModels;

internal enum GuideKind { Music, SessionGap, Files }

/// <summary>Thin editor guides at the actual layout boundaries in millimetres.</summary>
internal readonly record struct DesignGuideBand(GuideKind Kind, double InnerMm, double OuterMm)
{
    internal static IEnumerable<DesignGuideBand> From(DesignViewModel design)
    {
        if (design.CdExtraRings is { } rings)
        {
            yield return new(GuideKind.Music, rings.MusicInnerMm, rings.MusicOuterMm);
            yield return new(GuideKind.SessionGap, rings.MusicOuterMm, rings.PictureInnerMm);
        }
        if (design.DataRegions is { } regions)
            foreach (var region in regions)
                yield return new(GuideKind.Files, region.InnerRadiusMm, region.OuterRadiusMm);
    }
}

/// <summary>Immutable layout snapshot for the editing surface. The file planner
/// publishes a new list on each completed scan. No layer transform or tone is a key.</summary>
internal readonly record struct DesignAreaMask(
    double InnerMm, double OuterMm, IReadOnlyList<DesignViewModel.DataRegionMm>? Files)
{
    internal static DesignAreaMask From(DesignViewModel design)
    {
        var picture = design.CdExtraRings;
        return new(
            picture?.PictureInnerMm ?? design.ContentInnerRadiusMm,
            Math.Min(picture?.PictureOuterMm ?? design.ContentOuterRadiusMm, DesignViewModel.DiscRadiusMm),
            design.DataRegions);
    }

    // Subtract occupied bands before the even-odd fill. Intersecting file,
    // session and edge exclusions must never cancel or darken each other twice.
    internal IEnumerable<(double Inner, double Outer)> DrawableRings()
    {
        if (!double.IsFinite(InnerMm) || !double.IsFinite(OuterMm) || OuterMm <= 0) yield break;
        double cursor = Math.Max(0, InnerMm);
        if (cursor >= OuterMm) yield break;
        if (Files is { Count: > 0 })
        {
            foreach (var file in Files.OrderBy(f => f.InnerRadiusMm))
            {
                double from = file.InnerRadiusMm, to = file.OuterRadiusMm;
                if (!double.IsFinite(from) || !double.IsFinite(to) || to <= from || to <= cursor) continue;
                if (from >= OuterMm) break;
                if (from > cursor) yield return (cursor, from);
                cursor = to;
                if (cursor >= OuterMm) yield break;
            }
        }
        if (cursor < OuterMm) yield return (cursor, OuterMm);
    }
}
