using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DiscImageStudio.Burning;
using DiscImageStudio.Dvd;
using DiscImageStudio.ImageIO;
using DiscImageStudio.ViewModels;
using DiscImageStudio.Views;

internal static class DvdDataReplacementViewTests
{
    internal static void Run() => WpfTestHost.Run(() =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "dvd-replacement-view-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string drawing = Path.Combine(directory, "drawing.png");
            byte[] pixels = Enumerable.Range(0, 64 * 64).Select(i => (byte)(i % 64 * 4)).ToArray();
            RasterCodec.SavePng(drawing, 64, 64, pixels, grayscale: true);
            string original = Path.Combine(directory, "original.iso");
            DvdImageGenerator.Generate(new DvdImageRequest(drawing, original, new DvdStreamingOptions(512, 24, 58)));

            ShellViewModel shell = new(Dispatcher.CurrentDispatcher, new WindowsImapiBurner());
            shell.SelectWorkspace(Workspace.DataReplacement);
            DvdDataReplacementViewModel model = shell.DataReplacement;
            model.SourceIso = original;
            model.OutputIso = Path.Combine(directory, "processed.iso");
            model.Payload = drawing;
            model.FragmentSize = "63";
            model.CrossSector = true;
            Wait(model.PackCommand.ExecuteAsync(null));
            Wait(model.ReadbackCommand.ExecuteAsync(null));

            DvdDataReplacementView view = new(model);
            view.Measure(new Size(1050, 1080));
            view.Arrange(new Rect(0, 0, 1050, 1080));
            view.UpdateLayout();
            var before = (Image)((ScrollViewer)view.FindName("BeforeScroll")).Content;
            var after = (Image)((ScrollViewer)view.FindName("AfterScroll")).Content;
            if (model.BeforeImage is null || model.AfterImage is null || model.DifferenceImage is null
                || before.Source != model.BeforeImage || after.Source != model.AfterImage)
                throw new InvalidOperationException("The page did not display both read-back images.");
            UiLayoutSnapshot.Save(view, "dvd-data-replacement");

            model.ShowDifference = true;
            view.UpdateLayout();
            if (after.Source != model.DifferenceImage || before.Source != model.BeforeImage)
                throw new InvalidOperationException("The difference toggle did not preserve the original preview.");
            Console.WriteLine("dvd-data-replacement-view: passed (cross-sector pack, before/after, difference toggle)");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    });

    private static void Wait(Task task)
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        DispatcherFrame frame = new();
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }
}
