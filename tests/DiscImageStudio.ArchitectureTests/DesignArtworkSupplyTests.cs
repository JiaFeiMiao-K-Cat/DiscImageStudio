using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiscImageStudio.Core;
using DiscImageStudio.ImageIO;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;

/// <summary>Stop at the artwork handed to the engines. No image job or optical device is needed.</summary>
internal static class DesignArtworkSupplyTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("artwork-supply-");
        string previous = TempFiles.LivePreviewDirectory;
        try
        {
            string cache = Path.Combine(directory.FullName, "cache");
            Require(TempFiles.TryConfigureCacheDirectory(cache) == cache, "private cache directory");
            CheckConcurrentReadersAsync().GetAwaiter().GetResult();
            Task checks = Task.CompletedTask;
            WpfTestHost.Run(() => checks = CheckSuppliesAsync(directory.FullName));
            checks.GetAwaiter().GetResult();
        }
        finally
        {
            TempFiles.TryConfigureCacheDirectory(previous);
            directory.Delete(recursive: true);
        }

        Console.WriteLine("design-artwork-supply: passed (shared native decodes, source replacement and deletion, " +
            "lazy CD/DVD/BD sources, progressive design preview, original BGRA bytes, " +
            "shared preview/export/burn, mode and size changes, cancellation, invalidation and retry)");
    }

    private static async Task CheckSuppliesAsync(string root)
    {
        await CheckNativeDecodesAsync(root);
        foreach (string family in new[] { ProjectDocument.CdFamily, ProjectDocument.DvdFamily, ProjectDocument.BluRayFamily })
        {
            string file = Path.Combine(root, family + ".png");
            WritePattern(file, colour: true);
            var document = new ProjectDocument(ProjectJsonStore.CurrentSchemaVersion, "Supply " + family, family,
                new(24, 58, 4096, UsableSectors: 4096), [new("id", "Pattern", file, true, 0.125, -0.375, 23.7, 0.83)],
                new(Path.Combine(root, "unused.iso"), false, "", "SUPPLY", false),
                null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, ToneProfile.Photo);
            var shell = TonePreviewTests.CreateOfflineShell();
            var design = shell.Design;
            var state = shell.State;
            try
            {
                typeof(ShellViewModel).GetProperty(nameof(ShellViewModel.CurrentProject))!.SetValue(shell, document);
                shell.IsProjectOpen = true;
                design.SetDiscFamily(document.Family);
                shell.LivePreview.SetDiscType(document.Family, clearResult: true);
                ProjectSession.ApplyToState(document, state);
                // Small, odd fixture sizes exercise both sides of a tile boundary without
                // allocating an 8K array for each assertion.
                state.GenerationCanvasSize = 257;
                shell.SelectWorkspace(Workspace.Design);
                shell.MarkWindowLoaded();

                // A conspicuously different proxy makes it impossible to mistake the tone
                // image for either the original file or the finished disc artwork.
                var proxy = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Gray8, null,
                    new byte[] { 255, 255, 255, 255 }, 2);
                proxy.Freeze();
                var published = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                design.CompositeRendered += path => { if (path is not null) published.TrySetResult(path); };
                design.LoadLayers(document.Layers, new Dictionary<string, (ImageSource?, ImageSource?)>
                {
                    [file] = (proxy, proxy)
                });
                if (document.IsDvd)
                {
                    shell.NavigateTo(Workspace.Preview);
                    Require(design.IsPreparingFirstPreview && shell.LivePreview.EmptyStateActionWorkspace is null,
                        "navigation before the first composite does not prompt for a second import");
                    shell.NavigateTo(Workspace.Design);
                }
                string path = await published.Task.WaitAsync(Timeout);
                await design.WaitForPendingWorkAsync().WaitAsync(Timeout);
                var tone = design.PreviewSource(path).LoadBgra32();
                Require(tone is { Width: 2048, Height: 2048 } && tone.Pixels[(1024 * 2048 + 1024) * 4] == 255,
                    family + " tone consumes the interaction image");
                Require(!design.HasCachedArtwork && !shell.LivePreview.HasResultImage,
                    family + " opening the design does not eagerly build a generation frame");

                var external = await design.EnsurePreviewCompositeAsync(file);
                Require(!external.InMemory && external.Path == file && !design.HasCachedArtwork,
                    family + " direct file input bypasses the design cache");
                Require(!shell.LivePreview.IsColorArtworkDesignPreview, family + " starts in monochrome mode");
                if (document.IsDvd)
                    await CheckFirstPreviewAsync(shell, cancel: true);
                await CheckFirstPreviewAsync(shell);
                var original = await CheckSupplyAsync(design, path);
                Require(original.Width == 257 && original.Height == 257, family + " uses the generation size");

                if (document.IsCd) state.CdUseRgbk = true;
                else if (document.IsDvd) state.DvdUseRgbk = true;
                else state.BdUseDiffraction = true;
                state.CdPreviewSize = state.DvdPreviewSize = state.BdPreviewSize = "4096";
                Require(shell.LivePreview.IsColorArtworkDesignPreview, family + " colour mode enabled");
                var colour = await CheckSupplyAsync(design, path);
                Require(ReferenceEquals(original, colour), family + " colour mode and projection size reuse the same source");

                state.GenerationCanvasSize = 513;
                Require(!design.HasCachedArtwork, family + " size change releases the old frame immediately");
                await CheckFirstPreviewAsync(shell);
                var resized = await CheckSupplyAsync(design, path);
                Require(resized is { Width: 513, Height: 513 } && !ReferenceEquals(original, resized),
                    family + " generation size change builds a new frame");
                WritePattern(file, colour: false);
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
                var changed = await CheckSupplyAsync(design, path);
                Require(!changed.Pixels.AsSpan().SequenceEqual(resized.Pixels),
                    family + " external replacement invalidates the cache without a project edit");

                design.Layers[0].TranslateXMm += 12;
                Require(!design.HasCachedArtwork, family + " layer edit invalidates immediately");
                var moved = (await design.EnsureExportCompositeAsync()).LoadBgra32();
                Require(!moved.Pixels.AsSpan().SequenceEqual(changed.Pixels),
                    family + " export sees the moved layer before the tone debounce expires");
                design.ClearLayers();
                Require(!design.HasCachedArtwork && !design.PreviewSource(path).InMemory,
                    family + " clearing layers retires both sources");
            }
            finally
            {
                shell.LivePreview.OnWindowClosed();
                design.OnWindowClosed();
                shell.Calibration.OnWindowClosed();
                await Task.WhenAll(design.WaitForPendingWorkAsync(), shell.LivePreview.WaitForPendingRefreshesAsync())
                    .WaitAsync(Timeout);
            }
        }
    }

    private static async Task CheckFirstPreviewAsync(ShellViewModel shell, bool cancel = false)
    {
        var preview = shell.LivePreview;
        var design = shell.Design;
        string mode = $"{design.Family} {(preview.IsColorArtworkDesignPreview ? "colour" : "mono")}";
        shell.State.CdPreviewSize = shell.State.DvdPreviewSize = shell.State.BdPreviewSize = "640";
        preview.SetPreviewMode(calibration: true, clearResult: true);

        // Block only the full-resolution worker. The temporary projection can
        // finish deterministically without depending on how fast this machine is.
        const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
        var cache = typeof(DesignViewModel).GetField("_artworkCache", fields)!.GetValue(design);
        var slot = (SemaphoreSlim)typeof(DesignArtworkCache).GetField("_renderSlot", fields)!.GetValue(cache)!;
        var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(object? sender, PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(preview.HasResultImage) && preview.HasResultImage)
                visible.TrySetResult();
        }

        Require(await slot.WaitAsync(Timeout), mode + " acquired the full-resolution render slot");
        preview.PropertyChanged += Observe;
        BitmapSource? draft;
        try
        {
            shell.NavigateTo(Workspace.Preview);
            var running = preview.WaitForPendingRefreshesAsync();
            Require(!running.IsCompleted, mode + " navigation starts projection without a timer: " + preview.StatusText);
            await Task.WhenAny(visible.Task, running).WaitAsync(Timeout);
            draft = preview.ResultImage;
            Require(preview.HasResultImage && draft is { PixelWidth: 512, PixelHeight: 512 } &&
                !preview.IsLivePreviewReady && !preview.DownloadPreviewCommand.CanExecute(null) &&
                !design.HasCachedArtwork, mode + " draft stays separate from the final result: " + preview.StatusText);
            if (cancel)
            {
                shell.NavigateTo(Workspace.Export);
                await running.WaitAsync(Timeout);
            }
        }
        finally
        {
            preview.PropertyChanged -= Observe;
            slot.Release();
        }

        await Task.WhenAll(preview.WaitForPendingRefreshesAsync(), design.WaitForPendingWorkAsync()).WaitAsync(Timeout);
        if (cancel)
        {
            Require(!preview.HasResultImage && preview.ResultImage is null && !preview.IsLivePreviewReady &&
                !preview.DownloadPreviewCommand.CanExecute(null) && !design.HasCachedArtwork,
                mode + " leaving during a draft prevents late publication and cache writes");
            return;
        }

        Require(preview.HasResultImage && preview.ResultImage is { PixelWidth: 640, PixelHeight: 640 } &&
            !ReferenceEquals(preview.ResultImage, draft) && preview.IsLivePreviewReady &&
            preview.DownloadPreviewCommand.CanExecute(null) && design.HasCachedArtwork,
            mode + " only the final projection may be downloaded: " + preview.StatusText);
        shell.NavigateTo(Workspace.Export);
    }

    private static async Task CheckNativeDecodesAsync(string directory)
    {
        // The long side exceeds the proxy limit, but the whole fixture costs less than 1 MiB.
        const int width = 8192, height = 31;
        string file = Path.Combine(directory, "wide.png");
        string other = Path.Combine(directory, "other.png");
        byte[] white = new byte[width * height];
        Array.Fill(white, (byte)255);
        RasterCodec.SavePng(other, width, height, white, grayscale: true);

        static DesignLayerRenderItem Import(string path, bool warm)
        {
            var proxy = (BitmapSource)DesignComposer.DecodeFrozenImage(path, warm)!;
            Require(proxy.IsFrozen && proxy.PixelWidth == DesignComposer.MaxDecodeWidth,
                "a wide bitmap is imported at interaction resolution");
            return new(proxy, 116, 116.0 * height / width, 0, 0, 17.25, 4);
        }

        static byte[] Render(DesignLayerRenderItem layer) => DesignComposer.RenderBgra([layer], 58, 257).Pixels;

        static void RequireMissing(DesignLayerRenderItem layer)
        {
            try { Render(layer); }
            catch (IOException) { return; }
            throw new InvalidOperationException("Full-resolution output silently used an unavailable original.");
        }

        foreach (bool warm in new[] { false, true })
        {
            RasterCodec.SavePng(file, width, height, new byte[width * height], grayscale: true);
            var canvas = Import(file, warm);
            var full = canvas with { OriginalPath = file };
            using Barrier readers = new(3);
            Task<ImageSource> Resolve(DesignLayerRenderItem layer) => StaWorker.RunAsync(() =>
            {
                Require(readers.SignalAndWait(Timeout), "all three readers reached the native decoder");
                return DesignComposer.ResolveForRender(layer, interacting: false);
            });

            var images = await Task.WhenAll(Resolve(canvas), Resolve(full), Resolve(full)).WaitAsync(Timeout);
            Require(images[0] is BitmapSource { IsFrozen: true, PixelWidth: width, PixelHeight: height } &&
                images.All(image => ReferenceEquals(image, images[0])),
                "settled canvas, preview and export share one frozen native decode");
            Require(ReferenceEquals(canvas.Image, DesignComposer.ResolveForRender(canvas, interacting: true)),
                "interaction keeps the reduced proxy even when a native decode exists");
            byte[] black = Render(canvas);
            Require(black.AsSpan().SequenceEqual(Render(full)), "canvas and generation resolve the same original");
            byte[] alternate = Render(full with { OriginalPath = other });
            Require(!alternate.AsSpan().SequenceEqual(black) && Render(full).AsSpan().SequenceEqual(black),
                "an explicit different path neither borrows nor replaces this layer's cached original");
            RequireMissing(full with { OriginalPath = Path.Combine(directory, "missing.png") });

            File.Copy(other, file, overwrite: true);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-10));
            Require(Render(full).AsSpan().SequenceEqual(alternate) && Render(canvas).AsSpan().SequenceEqual(alternate),
                "a changed on-disk original supersedes the retained native image");
            File.Delete(file);
            RequireMissing(full);
            Require(ReferenceEquals(canvas.Image, DesignComposer.ResolveForRender(canvas, interacting: false)),
                "only the design canvas may fall back to the proxy after deletion");
            GC.KeepAlive(images);
        }

        // An uncompressed BMP replacement can change every texel without changing file length.
        string sameStamp = Path.Combine(directory, "same-stamp.bmp");
        void WriteBmp(byte gray)
        {
            byte[] bytes = new byte[width * height * 3];
            Array.Fill(bytes, gray);
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, bytes, width * 3);
            var encoder = new BmpBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(sameStamp);
            encoder.Save(stream);
        }

        WriteBmp(0);
        // Include the whole original so the settled canvas can retain its full
        // pixel buffer; the concurrent cases above use a cropped viewport.
        var imported = Import(sameStamp, warm: false) with { Scale = 0.75, RotationDeg = 0 };
        var held = DesignComposer.ResolveForRender(imported, interacting: false);
        byte[] before = Render(imported);
        long length = new FileInfo(sameStamp).Length;
        DateTime modified = File.GetLastWriteTimeUtc(sameStamp);
        WriteBmp(255);
        File.SetLastWriteTimeUtc(sameStamp, modified);
        Require(length == new FileInfo(sameStamp).Length && modified == File.GetLastWriteTimeUtc(sameStamp),
            "replacement retains file length and modification time");
        var strict = imported with { OriginalPath = sameStamp };
        Require(!before.AsSpan().SequenceEqual(Render(strict)) &&
            !ReferenceEquals(held, DesignComposer.ResolveForRender(strict, interacting: false)),
            "full-resolution generation verifies the content of matching metadata before reusing a native decode");
    }

    private static async Task<BgraRaster> CheckSupplyAsync(DesignViewModel design, string path)
    {
        // Both export and direct burn obtain this same source, with a cancellable
        // wait for the latter. Start all three requests before awaiting any result.
        using CancellationTokenSource burn = new();
        RasterSource[] sources = await Task.WhenAll(design.EnsurePreviewCompositeAsync(path),
            design.EnsureExportCompositeAsync(), design.EnsureExportCompositeAsync(burn.Token)).WaitAsync(Timeout);
        var frame = sources[0].LoadBgra32();
        Require(sources.All(source => source.InMemory && ReferenceEquals(frame, source.LoadBgra32())),
            "all callers receive one immutable memory frame");
        var reference = DesignComposer.RenderBgra(design.BuildRenderItems(useOriginalBitmaps: true),
            design.CanvasOuterRadiusMm, design.State.GenerationCanvasSize);
        Require(frame.Pixels.AsSpan().SequenceEqual(reference.Pixels),
            "all BGRA bytes match direct original-resolution rendering");
        return frame;
    }

    private static void WritePattern(string path, bool colour)
    {
        const int size = 271;
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < size; ++y)
        for (int x = 0; x < size; ++x)
        {
            int offset = (y * size + x) * 4;
            byte value = (byte)(((x / 7 + y / 3) & 1) * 255);
            pixels[offset] = value;
            pixels[offset + 1] = colour ? (byte)y : value;
            pixels[offset + 2] = colour ? (byte)(255 - value) : value;
            pixels[offset + 3] = (byte)(x % 3 == 0 ? 96 : 255);
        }
        RasterCodec.SavePng(path, size, size, pixels, grayscale: false);
    }

    private static async Task CheckConcurrentReadersAsync()
    {
        int attempts = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim release = new();
        var cache = new DesignArtworkCache((_, _, size, token) =>
        {
            switch (Interlocked.Increment(ref attempts))
            {
                case 1:
                    first.SetResult();
                    Require(release.Wait(Timeout, token), "first render released");
                    break;
                case 2:
                    second.SetResult();
                    token.WaitHandle.WaitOne(Timeout);
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("Abandoned render was not stopped.");
                case 3:
                    throw new IOException("simulated decoder failure");
            }
            return new BgraRaster(size, size, new byte[size * size * 4]);
        });
        Task<RasterSource> Read(string name, CancellationToken token = default) =>
            cache.GetAsync(name, 1, [], 58, 16, token);

        using CancellationTokenSource preview = new();
        Task<RasterSource> waiting = Read("preview", preview.Token);
        await first.Task.WaitAsync(Timeout);
        var export = Read("export");
        preview.Cancel();
        try { await RequireCanceledAsync(waiting); }
        finally { release.Set(); }
        var result = await export.WaitAsync(Timeout);
        var burn = await Read("burn");
        Require(result.Path == "export" && burn.Path == "burn" && attempts == 1 &&
            ReferenceEquals(result.LoadBgra32(), burn.LoadBgra32()),
            "canceling preview does not cancel a concurrent export or duplicate work");

        cache.Invalidate();
        using CancellationTokenSource lastReader = new();
        var abandoned = Read("preview", lastReader.Token);
        await second.Task.WaitAsync(Timeout);
        lastReader.Cancel();
        await RequireCanceledAsync(abandoned);
        try
        {
            await Read("retry").WaitAsync(Timeout);
            throw new InvalidOperationException("A failed render returned an image.");
        }
        catch (IOException) { }
        Require(!cache.HasCachedFrame && attempts == 3, "failed and abandoned renders are not cached");
        await Read("retry").WaitAsync(Timeout);
        Require(cache.HasCachedFrame && attempts == 4, "a failed request can be retried");
        cache.Invalidate();
        await cache.WaitForPendingWorkAsync().WaitAsync(Timeout);
        Require(!cache.HasCachedFrame, "invalidation drops the completed frame");
    }

    private static async Task RequireCanceledAsync(Task task)
    {
        try { await task.WaitAsync(Timeout); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Canceled artwork request returned a frame.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Design artwork supply: " + message);
    }
}
