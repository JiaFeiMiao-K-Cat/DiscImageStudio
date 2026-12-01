using DiscImageStudio.BluRay.Encoding;

namespace DiscImageStudio.BluRay;

/// <summary>Generates raw Blu-ray user sectors for diffraction artwork.</summary>
public static class BluRayDiffractionStreamingGenerator
{
    public static BluRayStreamingSummary GenerateToStream(Stream output, BluRayStreamingOptions options,
        BluRayDiffractionArtwork artwork, IProgress<BluRayStreamingProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => Generate(output, options, artwork, default, replayPrefix: true, progress, cancellationToken);

    internal static BluRayStreamingSummary GenerateAfterPrefix(Stream output, BluRayStreamingOptions options,
        BluRayDiffractionArtwork artwork, BluRayDiffractionChannelState prefixState, CancellationToken cancellationToken)
        => Generate(output, options, artwork, prefixState, replayPrefix: false, progress: null, cancellationToken);

    private static BluRayStreamingSummary Generate(Stream output, BluRayStreamingOptions options,
        BluRayDiffractionArtwork artwork, BluRayDiffractionChannelState channel, bool replayPrefix,
        IProgress<BluRayStreamingProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(artwork);
        options.Validate();
        if (!output.CanWrite) throw new ArgumentException("A writable output stream is required.", nameof(output));
        if (options.Disc != artwork.Disc)
            throw new ArgumentException("Artwork and stream must use the same physical disc geometry.", nameof(artwork));
        cancellationToken.ThrowIfCancellationRequested();

        return BluRayStreamingGenerator.GenerateClusters(output, options, artwork.CanSampleInParallel, (_, firstSector, token) =>
        {
            Span<BluRayDiffractionPattern> patterns = stackalloc BluRayDiffractionPattern[BluRayDiffractionEncoder.DesignedFrames];
            artwork.FillClusterPatterns(firstSector, patterns, token);
            return BluRayDiffractionEncoder.Prepare(patterns, options.Disc.FirstUserDataPhysicalSector + firstSector, token);
        }, (prepared, payload, token) => channel = BluRayDiffractionEncoder.Complete(prepared, channel, payload, token),
            replayPrefix, progress, cancellationToken);
    }
}
