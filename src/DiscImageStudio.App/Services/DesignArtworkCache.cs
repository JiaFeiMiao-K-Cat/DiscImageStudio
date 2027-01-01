using System.IO;
using System.Windows.Media.Imaging;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Localization;

namespace DiscImageStudio.Services;

/// <summary>One full-resolution source per open design. Preview, export and burn
/// share both an in-progress render and its immutable result. Logical filenames
/// belong to the individual callers and do not affect the pixels.</summary>
internal sealed class DesignArtworkCache
{
    private readonly record struct BitmapStamp(string Path, long Length, DateTime Created, DateTime Modified);

    private sealed class Entry(long revision, DesignLayerRenderItem[] layers, BitmapStamp[] files,
        double radius, int size)
    {
        internal required CancellationTokenSource Stop { get; init; }
        internal required Task<BgraRaster> Frame { get; init; }
        internal int Readers;

        internal bool Matches(long currentRevision, IReadOnlyList<DesignLayerRenderItem> currentLayers,
            BitmapStamp[] currentFiles, double currentRadius, int currentSize) =>
            revision == currentRevision && radius == currentRadius && size == currentSize &&
            !Frame.IsCanceled && !Frame.IsFaulted &&
            files.AsSpan().SequenceEqual(currentFiles) && layers.SequenceEqual(currentLayers);
    }

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _renderSlot = new(1, 1);
    private readonly InFlightTaskTracker _work = new();
    private readonly Func<IReadOnlyList<DesignLayerRenderItem>, double, int, CancellationToken, BgraRaster> _render;
    private Entry? _current;

    internal DesignArtworkCache(
        Func<IReadOnlyList<DesignLayerRenderItem>, double, int, CancellationToken, BgraRaster>? render = null)
        => _render = render ?? DesignComposer.RenderBgra;

    internal bool HasCachedFrame
    {
        get { lock (_gate) return _current?.Frame.IsCompletedSuccessfully == true; }
    }

    internal async Task<RasterSource> GetAsync(string name, long revision,
        IReadOnlyList<DesignLayerRenderItem> layers, double radius, int size,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The contiguous consumer path ends here. A larger logical canvas
        // needs a region reader and must never allocate a square byte array.
        if (size <= 0 || (long)size * size > Array.MaxLength / 4)
            throw new ArgumentOutOfRangeException(nameof(size));

        BitmapStamp[] files = SnapshotFiles(layers);
        Entry entry;
        lock (_gate)
        {
            if (_current is null || !_current.Matches(revision, layers, files, radius, size))
            {
                RetireCurrent();
                var snapshot = layers.ToArray();
                var stop = new CancellationTokenSource();
                _current = new Entry(revision, snapshot, files, radius, size)
                {
                    Stop = stop,
                    Frame = _work.Track(RenderAsync(snapshot, files, radius, size, stop.Token)),
                };
            }
            entry = _current;
            entry.Readers++;
        }

        try
        {
            BgraRaster frame = await entry.Frame.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (!ReferenceEquals(entry, _current))
                    throw new OperationCanceledException();
                return new RasterSource(name, frame);
            }
        }
        finally
        {
            lock (_gate)
            {
                // Leaving the preview page must not interrupt an export that
                // has already joined the same render.
                if (--entry.Readers == 0 && ReferenceEquals(entry, _current) && !entry.Frame.IsCompletedSuccessfully)
                    RetireCurrent();
            }
        }
    }

    private static BitmapStamp[] SnapshotFiles(IReadOnlyList<DesignLayerRenderItem> layers) =>
        layers.Where(layer => layer.Image is BitmapSource && !string.IsNullOrWhiteSpace(layer.OriginalPath))
            .Select(layer => new FileInfo(layer.OriginalPath!))
            .Select(file => new BitmapStamp(file.FullName, file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc))
            .ToArray();

    private async Task<BgraRaster> RenderAsync(DesignLayerRenderItem[] layers, BitmapStamp[] files,
        double radius, int size, CancellationToken token)
    {
        // WIC may still be decoding an abandoned revision. Do not allocate
        // another 1 GiB target until that worker has actually unwound.
        await _renderSlot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await StaWorker.RunAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                BgraRaster frame = _render(layers, radius, size, token);
                token.ThrowIfCancellationRequested();
                if (!files.AsSpan().SequenceEqual(SnapshotFiles(layers)))
                    throw new IOException(L.T("设计合成失败"));
                return frame;
            }).ConfigureAwait(false);
        }
        finally
        {
            _renderSlot.Release();
        }
    }

    internal void Invalidate()
    {
        lock (_gate) RetireCurrent();
    }

    private void RetireCurrent()
    {
        if (_current is not { } entry)
            return;
        _current = null;
        _work.Track(StopAsync(entry));
    }

    private static async Task StopAsync(Entry entry)
    {
        using (entry.Stop)
        {
            if (!entry.Frame.IsCompleted)
                await entry.Stop.CancelAsync().ConfigureAwait(false);
            // Observe failures even when the last reader cancelled its await.
            await ((Task)entry.Frame).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    internal Task WaitForPendingWorkAsync() => _work.WaitForAllAsync();
}
