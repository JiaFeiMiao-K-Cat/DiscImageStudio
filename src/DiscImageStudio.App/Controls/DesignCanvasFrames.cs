using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiscImageStudio.Services;

namespace DiscImageStudio.Controls;

/// <summary>One STA per active design canvas. The UI thread snapshots immutable inputs and
/// paints the most recently completed frame. Intermediate mouse positions never queue up.</summary>
internal sealed class DesignCanvasFrames : IDisposable
{
    private sealed record Request(DesignViewport View, List<DesignLayerRenderItem> Layers,
        bool Interacting, TaskCompletionSource? FirstFrame, CancellationToken Token);

    private readonly BlockingCollection<Request> _pending = new(1);
    private readonly CancellationTokenSource _stop = new();
    private readonly DispatcherTimer _settle;
    private readonly FrameworkElement _canvas;
    private CancellationTokenSource? _fullResolution;
    private Request? _latest;
    private Request? _displayed;
    private BitmapSource? _frame;

    // Only the temporary canvas pass has priority over tone projection. Never
    // wait for native decoding or the settled, full-resolution canvas.
    internal Task FirstFrame => _latest?.FirstFrame?.Task ?? Task.CompletedTask;

    internal DesignCanvasFrames(FrameworkElement canvas)
    {
        _canvas = canvas;
        _settle = new DispatcherTimer(DispatcherPriority.Background, canvas.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            _canvas.InvalidateVisual();
        };
        _ = StaWorker.RunAsync(RenderFrames);
    }

    internal void Draw(DrawingContext context, List<DesignLayerRenderItem> layers, Point center, double scale)
    {
        var dpi = VisualTreeHelper.GetDpi(_canvas);
        var view = new DesignViewport(
            (int)Math.Ceiling(_canvas.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(_canvas.ActualHeight * dpi.DpiScaleY),
            center.X * dpi.DpiScaleX, center.Y * dpi.DpiScaleY,
            scale * dpi.DpiScaleX, scale * dpi.DpiScaleY);

        bool moved = _latest is null || _latest.View != view || !_latest.Layers.SequenceEqual(layers);
        if (moved && _latest is not null)
        {
            _settle.Stop();
            if (SameImages(_latest, layers))
                _settle.Start();
        }

        if (moved || _latest!.Interacting != _settle.IsEnabled)
        {
            // Interrupt an expensive idle pass on the first new movement. Let a
            // transient frame finish so a fast stream of input cannot starve display.
            CancelFullResolution();
            if (!_settle.IsEnabled)
                _fullResolution = new CancellationTokenSource();
            // A new stack has nothing to paint while a large original is decoding.
            // Publish a proxy on this request before starting the full pass. A timer
            // alone could invalidate the first frame before the dispatcher sees it.
            bool previewFirst = !_settle.IsEnabled &&
                (_displayed is null || !SameImages(_displayed, layers)) &&
                layers.Any(layer => layer.Image is BitmapSource bitmap &&
                    DesignComposer.OriginalSize(bitmap) != (bitmap.PixelWidth, bitmap.PixelHeight));
            _latest = new Request(view, layers, _settle.IsEnabled,
                previewFirst ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null,
                _fullResolution?.Token ?? _stop.Token);
            _pending.TryTake(out _);
            _pending.Add(_latest);
        }

        // Never show an old stack after hiding, removing or replacing an image.
        if (_frame is null || _displayed is null || !SameImages(_displayed, layers))
            return;

        // Pan/zoom the last frame with the cursor immediately. Once settled the device
        // pixels are 1:1, without resampling an intermediate zoom level into the result.
        DesignViewport old = _displayed.View;
        double sx = scale / old.PixelsPerMmX, sy = scale / old.PixelsPerMmY;
        context.DrawImage(_frame, new Rect(center.X - old.CenterX * sx, center.Y - old.CenterY * sy,
            old.Width * sx, old.Height * sy));
    }

    private static bool SameImages(Request a, List<DesignLayerRenderItem> layers) =>
        a.Layers.Count == layers.Count && a.Layers.Zip(layers).All(pair =>
            pair.First.Image == pair.Second.Image && pair.First.UseNearestNeighbor == pair.Second.UseNearestNeighbor);

    private int RenderFrames()
    {
        try
        {
            foreach (var request in _pending.GetConsumingEnumerable(_stop.Token))
            {
                try
                {
                    if (request.FirstFrame is { } ready)
                    {
                        try { RenderFrame(request, interacting: true); }
                        finally { ready.TrySetResult(); }
                    }
                    RenderFrame(request, request.Interacting);
                }
                catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
                catch (Exception exception)
                {
                    System.Diagnostics.Trace.TraceError("Design canvas: {0}", exception);
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally
        {
            _pending.Dispose();
            _stop.Dispose();
        }
        return 0;
    }

    private void RenderFrame(Request request, bool interacting)
    {
        request.Token.ThrowIfCancellationRequested();
        DesignViewport view = request.View;
        if (interacting)
        {
            // Bound temporary work on high-DPI monitors. Use the real viewport
            // for the final pass, including after a lost mouse-up.
            double budget = 1_000_000.0 * Math.Min(1, 3.0 / request.Layers.Count);
            double factor = Math.Min(1, Math.Sqrt(budget / (view.Width * (double)view.Height)));
            view = new DesignViewport((int)Math.Ceiling(view.Width * factor), (int)Math.Ceiling(view.Height * factor),
                view.CenterX * factor, view.CenterY * factor, view.PixelsPerMmX * factor, view.PixelsPerMmY * factor);
        }

        var frame = DesignRasterizer.Render(request.Layers, view,
            cancellationToken: request.Token, interacting: interacting);
        _canvas.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (_latest is null || (!ReferenceEquals(_latest, request) &&
                !(_latest.Interacting && interacting && SameImages(_latest, request.Layers))))
                return;

            _frame = frame;
            _displayed = request with { View = view };
            _canvas.InvalidateVisual();
        });
    }

    private void CancelFullResolution()
    {
        // A superseded request can leave the queue without ever being rendered.
        _latest?.FirstFrame?.TrySetResult();
        _fullResolution?.Cancel();
        _fullResolution?.Dispose();
        _fullResolution = null;
    }

    public void Dispose()
    {
        _settle.Stop();
        CancelFullResolution();
        _latest = null;
        _displayed = null;
        _frame = null;
        _stop.Cancel();
    }
}
