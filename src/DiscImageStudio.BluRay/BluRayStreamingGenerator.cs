using System.Diagnostics;
using System.Numerics;
using DiscImageStudio.BluRay.Encoding;

namespace DiscImageStudio.BluRay;

public readonly record struct BluRaySectorContext(uint Sector, uint PhysicalSectorNumber, BluRayDiscParameters Disc);

/// <summary>Fills all 2048 user-byte positions in the scrambled domain. An image mapping
/// may use any strategy; the stream writer does not choose an image mapping.</summary>
public interface IBluRayPayloadMapping
{
    void FillScrambledPayload(BluRaySectorContext context, Span<byte> destination);
}

// Only built-in mappings expose batching capabilities. Wrappers must preserve
// the source's opt-in and sampling semantics instead of hiding its fast paths.
internal interface IBluRayBatchPayloadMapping : IBluRayPayloadMapping
{
    bool CanGenerateInParallel(BluRayDiscParameters disc);
    bool TryFillScrambledCluster(BluRayDiscParameters disc, uint firstSector,
        Span<byte> destination, CancellationToken cancellationToken);
}

/// <summary>Explicit numeric probe, not an optical luminance calibration.</summary>
public sealed class BluRayConstantByteMapping(byte value) : IBluRayPayloadMapping
{
    public byte Value { get; } = value;
    public void FillScrambledPayload(BluRaySectorContext context, Span<byte> destination) => destination.Fill(Value);
}

public sealed record BluRayStreamingOptions(BluRayDiscParameters Disc, uint StartSector = 0, uint SectorCount = 32)
{
    public long ContentLength => (long)SectorCount * BluRayDiscParameters.BytesPerSector;
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Disc);
        Disc.Validate();
        if (StartSector % 32 != 0 || SectorCount == 0 || SectorCount % 32 != 0
            || StartSector >= Disc.OutputSectors || SectorCount > Disc.OutputSectors - StartSector)
            throw new ArgumentOutOfRangeException(nameof(SectorCount), "BD range must be inside the disc, start on a 32-sector boundary, and contain a positive multiple of 32 sectors.");
    }
}

public sealed record BluRayStreamingProgress(long CompletedBytes, long TotalBytes, TimeSpan Elapsed)
{
    public double Fraction => TotalBytes == 0 ? 0 : (double)CompletedBytes / TotalBytes;
}

public sealed record BluRayStreamingSummary(uint StartSector, uint SectorCount, long BytesWritten, TimeSpan Elapsed);

public static class BluRayStreamingGenerator
{
    public const string PendingMappingMessage = "请提供蓝光数据映射；图片可使用 BluRayRunLengthMapping 的 3T / 6T 数量偏向策略。";

    public static BluRayStreamingSummary GenerateToStream(Stream output, BluRayStreamingOptions options,
        IBluRayPayloadMapping? mapping, IProgress<BluRayStreamingProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Validate(output, options, mapping, cancellationToken);
        bool parallel = mapping is IBluRayBatchPayloadMapping batch && batch.CanGenerateInParallel(options.Disc);
        return GenerateClusters(output, options, parallel, (cluster, firstSector, token) =>
            FillCluster(cluster, options.Disc, firstSector, mapping!, token), progress, cancellationToken);
    }

    // Both payload solvers hand complete user-data clusters to the same ordered producer.
    internal static BluRayStreamingSummary GenerateClusters(Stream output, BluRayStreamingOptions options,
        bool parallel, Action<byte[], uint, CancellationToken> fillCluster,
        IProgress<BluRayStreamingProgress>? progress, CancellationToken cancellationToken)
        => GenerateClusters<object?>(output, options, parallel, (bytes, sector, token) =>
        {
            fillCluster(bytes, sector, token);
            return null;
        }, null, false, progress, cancellationToken);

    internal static BluRayStreamingSummary GenerateClusters<T>(Stream output, BluRayStreamingOptions options,
        bool parallel, Func<byte[], uint, CancellationToken, T> prepareCluster,
        Action<T, byte[], CancellationToken>? completeCluster, bool replayPrefix,
        IProgress<BluRayStreamingProgress>? progress, CancellationToken cancellationToken)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        long completed = 0;
        progress?.Report(new(0, options.ContentLength, stopwatch.Elapsed));
        int workers = parallel ? Math.Min(16, Math.Max(1, Environment.ProcessorCount - 1)) : 1;
        uint firstSector = replayPrefix ? 0 : options.StartSector;
        uint endSector = options.StartSector + options.SectorCount;
        int batchCapacity = (int)Math.Min((endSector - firstSector) / 32, (uint)(workers == 1 ? 1 : workers * 2));
        byte[][] clusters = new byte[batchCapacity][];
        for (int i = 0; i < clusters.Length; i++)
            clusters[i] = new byte[BluRayDiscParameters.PayloadBytesPerCluster];

        void Consume(T item, int index, uint sector)
        {
            cancellationToken.ThrowIfCancellationRequested();
            completeCluster?.Invoke(item, clusters[index], cancellationToken);
            if (sector < options.StartSector) return;
            output.Write(clusters[index]);
            completed += clusters[index].Length;
            progress?.Report(new(completed, options.ContentLength, stopwatch.Elapsed));
        }

        // Keep the next clusters in flight during ordered output (including the
        // optional colour DC handoff). Never recycle a payload before Write returns.
        if (workers > 1 && batchCapacity > 1)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var pending = new Task<T>[batchCapacity];
            Task<T> Start(int slot, uint sector) =>
                Task.Run(() => prepareCluster(clusters[slot], sector, stop.Token), stop.Token);
            for (int i = 0; i < pending.Length; i++)
                pending[i] = Start(i, firstSector + (uint)i * 32);
            try
            {
                int slot = 0;
                for (uint sector = firstSector; sector < endSector; sector += 32)
                {
                    T value = pending[slot].GetAwaiter().GetResult();
                    Consume(value, slot, sector);
                    uint next = sector + (uint)batchCapacity * 32;
                    if (next < endSector)
                        pending[slot] = Start(slot, next);
                    if (++slot == batchCapacity) slot = 0;
                }
            }
            catch (Exception error)
            {
                // The caller owns the pixel source. Drain any outstanding reads
                // before returning it, keeping the original encoder or I/O failure.
                stop.Cancel();
                Task all = Task.WhenAll(pending);
                all.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
                if (error is OperationCanceledException) cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(options.StartSector, options.SectorCount, completed, stopwatch.Elapsed);
        }

        // Single-cluster and non-thread-safe mappings run entirely on the caller.
        for (uint sector = firstSector; sector < endSector; sector += 32)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Consume(prepareCluster(clusters[0], sector, cancellationToken), 0, sector);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new(options.StartSector, options.SectorCount, completed, stopwatch.Elapsed);
    }

    private static void FillCluster(byte[] cluster, BluRayDiscParameters disc, uint firstSector,
        IBluRayPayloadMapping mapping, CancellationToken cancellationToken)
    {
        uint psn = disc.GetPhysicalSectorNumber(firstSector);
        // §13.4 resets to the SAME seed for every sector in a cluster.
        ReadOnlySpan<byte> mask = BluRayScrambler.GetMask(psn);
        bool filledCluster = mapping is IBluRayBatchPayloadMapping batch
            && batch.TryFillScrambledCluster(disc, firstSector, cluster, cancellationToken);
        for (int sector = 0; sector < 32; sector++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Span<byte> payload = cluster.AsSpan(sector * 2048, 2048);
            if (!filledCluster)
            {
                payload.Clear();
                mapping.FillScrambledPayload(new(firstSector + (uint)sector, psn + (uint)sector, disc), payload);
            }
            int index = 0;
            if (Vector.IsHardwareAccelerated)
            {
                for (; index <= payload.Length - Vector<byte>.Count; index += Vector<byte>.Count)
                {
                    Vector<byte> values = new(payload[index..]);
                    Vector<byte> scramble = new(mask[index..]);
                    (values ^ scramble).CopyTo(payload[index..]);
                }
            }
            for (; index < payload.Length; index++) payload[index] ^= mask[index];
        }
    }

    /// <summary>Publishes only a complete output; cancellation/failure preserves existing files.</summary>
    public static BluRayStreamingSummary GenerateFile(string outputPath, BluRayStreamingOptions options,
        IBluRayPayloadMapping? mapping, IProgress<BluRayStreamingProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (mapping is null) throw new InvalidOperationException(PendingMappingMessage);
        cancellationToken.ThrowIfCancellationRequested();
        BluRayStreamingSummary? summary = null;
        BluRayOutputPublisher.Write(outputPath, stream =>
            summary = GenerateToStream(stream, options, mapping, progress, cancellationToken), cancellationToken);
        return summary!;
    }

    private static void Validate(Stream output, BluRayStreamingOptions options, IBluRayPayloadMapping? mapping,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (mapping is null) throw new InvalidOperationException(PendingMappingMessage);
        if (!output.CanWrite) throw new ArgumentException("A writable output stream is required.", nameof(output));
        cancellationToken.ThrowIfCancellationRequested();
    }
}

internal static class BluRayOutputPublisher
{
    internal static void Write(string outputPath, Action<Stream> write, CancellationToken cancellationToken,
        Action<string>? stageSidecar = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string finalPath = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(finalPath)!;
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(finalPath)}.{Guid.NewGuid():N}.partial");
        try
        {
            using (FileStream stream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                cancellationToken.ThrowIfCancellationRequested();
                stream.Flush(flushToDisk: true);
            }
            stageSidecar?.Invoke(tempPath);
            cancellationToken.ThrowIfCancellationRequested();
            using var publication = new FileStream(finalPath + ".publish.lock", FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            if (stageSidecar is null)
                File.Move(tempPath, finalPath, overwrite: true);
            else
                PublishWithSidecar(tempPath, finalPath);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (stageSidecar is not null) File.Delete(BluRayIsoMetadata.PathFor(tempPath));
        }
    }

    private static void PublishWithSidecar(string stagedIso, string finalIso)
    {
        string stagedSidecar = BluRayIsoMetadata.PathFor(stagedIso);
        string finalSidecar = BluRayIsoMetadata.PathFor(finalIso);
        string backup = stagedSidecar + ".previous";
        bool hadSidecar = File.Exists(finalSidecar);
        if (hadSidecar)
            File.Replace(stagedSidecar, finalSidecar, backup);
        else
            File.Move(stagedSidecar, finalSidecar);

        try
        {
            File.Move(stagedIso, finalIso, overwrite: true);
        }
        catch (Exception publicationFailure)
        {
            try
            {
                if (hadSidecar) File.Move(backup, finalSidecar, overwrite: true);
                else File.Delete(finalSidecar);
            }
            catch (Exception restoreFailure)
            {
                throw new IOException($"Could not restore the Blu-ray sidecar. Previous copy: {backup}",
                    new AggregateException(publicationFailure, restoreFailure));
            }
            throw;
        }

        if (hadSidecar)
        {
            try { File.Delete(backup); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }
}
