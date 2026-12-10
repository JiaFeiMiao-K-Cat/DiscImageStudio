using DiscImageStudio.Core;
using DiscImageStudio.Dvd.PostProcessing;

namespace DiscImageStudio.Dvd;

public enum DvdDataPlacement
{
    Texture,
    Random,
    WhiteSlots,
}

public sealed record DvdDataReplacementRequest(string SourceIso, string Payload, string OutputIso,
    DvdDataPlacement Placement = DvdDataPlacement.Texture, int FragmentBytes = 2048,
    string? ReaderPath = null, IReadOnlyList<string>? AdditionalFiles = null, byte ReadProtection = 0,
    bool CrossSector = false);

public sealed record DvdDataReadback(string AfterPath, string? BeforePath, string? DifferencePath);

public static class DvdDataReplacement
{
    public static DiscImageResult Pack(DvdDataReplacementRequest request, Action<string>? status = null,
        CancellationToken cancellationToken = default)
    {
        string placement = request.Placement switch
        {
            DvdDataPlacement.Texture => "texture",
            DvdDataPlacement.Random => "random",
            DvdDataPlacement.WhiteSlots => "white",
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };
        DiscPack.Pack(request.SourceIso, request.Payload, request.OutputIso, placement, request.ReadProtection,
            request.ReaderPath, request.AdditionalFiles ?? [], request.FragmentBytes, request.CrossSector,
            status ?? (_ => { }), cancellationToken);
        return new DiscImageResult(Path.GetFullPath(request.OutputIso));
    }

    public static DvdDataReadback Readback(string iso, string output, string? original,
        CancellationToken cancellationToken = default)
        => DiscPreview.Render(iso, output, original, cancellationToken);
}
