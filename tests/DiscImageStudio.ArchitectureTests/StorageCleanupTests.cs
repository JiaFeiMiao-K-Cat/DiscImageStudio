using System.IO;
using System.Text.Json;
using DiscImageStudio.Services;
using DiscImageStudio.ViewModels;

/// <summary>
/// The settings cleanup page: the package list records prepared and opened packages and
/// forgets missing ones; deleting a package removes only the files the app wrote and keeps
/// the folder when the user put anything else in it; interrupted burns are only GUID folders;
/// the music cache keeps a conversion that is still running; the page measures, selects by
/// default only what is safe to lose and reports what was freed.
/// </summary>
internal static class StorageCleanupTests
{
    internal static void Run()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "dis-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        string index = CdExtraPackageIndex.IndexPath;
        string recovery = StorageCleanup.RecoveryRoot;
        string logs = StorageCleanup.LogRoot;
        string music = CdMusicSources.CacheDirectory;
        CdExtraPackageIndex.IndexPath = Path.Combine(scratch, "index", "packages.json");
        StorageCleanup.RecoveryRoot = Path.Combine(scratch, "recovery");
        StorageCleanup.LogRoot = Path.Combine(scratch, "logs");
        CdMusicSources.CacheDirectory = Path.Combine(scratch, "music");
        try
        {
            TestIndex(scratch);
            TestPackageDelete(scratch);
            TestRecoveryAndLogs(scratch);
            TestMusicCache();
            TestViewModel(scratch);
        }
        finally
        {
            CdExtraPackageIndex.IndexPath = index;
            StorageCleanup.RecoveryRoot = recovery;
            StorageCleanup.LogRoot = logs;
            CdMusicSources.CacheDirectory = music;
            try { Directory.Delete(scratch, recursive: true); }
            catch (IOException) { }
        }

        Console.WriteLine("storage-cleanup: all checks passed");
    }

    private static string MakePackage(string parent, string name, params string[] extra)
    {
        string directory = Path.Combine(parent, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "package.cdextra.json"), JsonSerializer.Serialize(new
        {
            Version = 1,
            Tracks = new[] { new { File = "track-01.wav" }, new { File = "track-02.wav" } },
        }));
        File.WriteAllText(Path.Combine(directory, "README.txt"), "readme");
        File.WriteAllBytes(Path.Combine(directory, "artwork.png"), new byte[100]);
        File.WriteAllBytes(Path.Combine(directory, "track-01.wav"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(directory, "track-02.wav"), new byte[1000]);
        string session = Path.Combine(directory, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(session);
        File.WriteAllBytes(Path.Combine(session, "artwork-data.iso"), new byte[500]);
        foreach (string file in extra) File.WriteAllText(Path.Combine(directory, file), "mine");
        return directory;
    }

    private static void TestIndex(string scratch)
    {
        string parent = Path.Combine(scratch, "packages");
        string first = MakePackage(parent, "CDExtra-1");
        string second = MakePackage(parent, "CDExtra-2");
        Directory.CreateDirectory(Path.Combine(parent, "not-a-package"));
        Require(CdExtraPackageIndex.Load().Count == 0, "an absent list is empty");
        CdExtraPackageIndex.Remember(first);
        CdExtraPackageIndex.Remember(first);
        Require(CdExtraPackageIndex.Load().Count == 1, "a package is recorded once");
        Require(CdExtraPackageIndex.AddFrom(parent) == 2 && CdExtraPackageIndex.Load().Count == 2,
            "finding packages adds the subfolders that hold a manifest");
        Directory.Delete(second, recursive: true);
        Require(StorageCleanup.ListPackages().Count == 1 && CdExtraPackageIndex.Load().Count == 1,
            "a package that is gone is dropped from the list");
        File.WriteAllText(CdExtraPackageIndex.IndexPath, "{ broken");
        Require(CdExtraPackageIndex.Load().Count == 0, "a damaged list reads as empty");
        CdExtraPackageIndex.Remember(first);
        Require(CdExtraPackageIndex.Load().Count == 1, "a damaged list is rewritten");
        Directory.Delete(parent, recursive: true);
        CdExtraPackageIndex.Forget(CdExtraPackageIndex.Load());
    }

    private static void TestPackageDelete(string scratch)
    {
        string parent = Path.Combine(scratch, "delete");
        string clean = MakePackage(parent, "clean");
        CdExtraPackageIndex.Remember(clean);
        IReadOnlyList<CleanupPackageInfo> listed = StorageCleanup.ListPackages();
        Require(listed.Count == 1 && listed[0].Tracks == 2 && listed[0].Bytes > 2600, "a package lists its tracks and size");
        long? freed = StorageCleanup.DeletePackage(clean);
        Require(freed > 2600 && !Directory.Exists(clean), "a package with only its own files is removed with its folder");
        Require(CdExtraPackageIndex.Load().Count == 0, "a deleted package leaves the list");

        string mixed = MakePackage(parent, "mixed", "notes.txt");
        Require(StorageCleanup.DeletePackage(mixed) is not null && Directory.Exists(mixed)
                && File.Exists(Path.Combine(mixed, "notes.txt")) && Directory.GetFileSystemEntries(mixed).Length == 1,
            "files the user added survive and keep the folder");

        string locked = MakePackage(parent, "locked");
        CdExtraPackageIndex.Remember(locked);
        using (new FileStream(Path.Combine(locked, "track-02.wav"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            if (OperatingSystem.IsWindows())
            {
                Require(StorageCleanup.DeletePackage(locked) is null
                        && File.Exists(Path.Combine(locked, "package.cdextra.json")),
                    "a package with a file in use keeps its manifest and stays listed");
            }
        }
        Require(StorageCleanup.DeletePackage(Path.Combine(parent, "missing")) is null, "a folder without a manifest is refused");
        CdExtraPackageIndex.Forget(CdExtraPackageIndex.Load());
    }

    private static void TestRecoveryAndLogs(string scratch)
    {
        string point = Path.Combine(StorageCleanup.RecoveryRoot, Guid.NewGuid().ToString("N"));
        string other = Path.Combine(StorageCleanup.RecoveryRoot, "keep-me");
        Directory.CreateDirectory(point);
        Directory.CreateDirectory(other);
        File.WriteAllBytes(Path.Combine(point, "artwork-data.iso"), new byte[4000]);
        File.WriteAllText(Path.Combine(point, "picture.cdresume.json"), "{}");
        File.WriteAllText(Path.Combine(other, "x.txt"), "x");
        CleanupUsage usage = StorageCleanup.Measure(CleanupKind.RecoveryPoints);
        Require(usage.Items == 1 && usage.Bytes == 4002, "only GUID folders count as interrupted burns");
        CleanupUsage removed = StorageCleanup.Clean(CleanupKind.RecoveryPoints);
        Require(removed.Items == 1 && removed.Bytes == 4002 && !Directory.Exists(point) && Directory.Exists(other),
            "clearing interrupted burns leaves other folders alone");

        Directory.CreateDirectory(StorageCleanup.LogRoot);
        File.WriteAllText(Path.Combine(StorageCleanup.LogRoot, "a.log"), "12345");
        File.WriteAllText(Path.Combine(StorageCleanup.LogRoot, "keep.txt"), "x");
        Require(StorageCleanup.Measure(CleanupKind.Logs) == new CleanupUsage(1, 5), "logs are the .log files");
        Require(StorageCleanup.Clean(CleanupKind.Logs) == new CleanupUsage(1, 5)
                && File.Exists(Path.Combine(StorageCleanup.LogRoot, "keep.txt")), "clearing logs keeps other files");
    }

    private static void TestMusicCache()
    {
        Directory.CreateDirectory(CdMusicSources.CacheDirectory);
        File.WriteAllBytes(Path.Combine(CdMusicSources.CacheDirectory, "aaaa.wav"), new byte[300]);
        File.WriteAllBytes(Path.Combine(CdMusicSources.CacheDirectory, "bbbb.wav." + Guid.NewGuid().ToString("N") + ".part"), new byte[20]);
        File.WriteAllText(Path.Combine(CdMusicSources.CacheDirectory, "other.txt"), "x");
        Require(StorageCleanup.Measure(CleanupKind.MusicCache) == new CleanupUsage(2, 320), "music cache counts conversions and parts");
        Require(StorageCleanup.Clean(CleanupKind.MusicCache) == new CleanupUsage(2, 320)
                && File.Exists(Path.Combine(CdMusicSources.CacheDirectory, "other.txt")), "music cache clearing keeps other files");
    }

    private static void TestViewModel(string scratch)
    {
        File.WriteAllBytes(Path.Combine(CdMusicSources.CacheDirectory, "cccc.wav"), new byte[2048]);
        string point = Path.Combine(StorageCleanup.RecoveryRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(point);
        File.WriteAllBytes(Path.Combine(point, "artwork-data.iso"), new byte[1024]);
        string package = MakePackage(Path.Combine(scratch, "vm"), "CDExtra-vm");
        CdExtraPackageIndex.Remember(package);

        CleanupViewModel model = new();
        model.RefreshNow();
        CleanupItemViewModel musicRow = model.Items.Single(item => item.Kind == CleanupKind.MusicCache);
        CleanupItemViewModel recoveryRow = model.Items.Single(item => item.Kind == CleanupKind.RecoveryPoints);
        Require(musicRow.IsSelected && musicRow.Bytes == 2048, "caches with content start ticked");
        Require(!recoveryRow.IsSelected && recoveryRow.HasContent && recoveryRow.IsRisky, "interrupted burns are never ticked by default");
        Require(model.Packages.Count == 1 && !model.Packages[0].IsSelected, "packages are listed unticked");
        Require(model.Items.Single(item => item.Kind == CleanupKind.Logs) is { HasContent: false, IsSelected: false },
            "an empty category cannot be ticked");

        string? confirmed = null;
        model.Confirm = (_, message, _) => { confirmed = message; return Task.FromResult(false); };
        model.Packages[0].IsSelected = true;
        Require(model.CleanCommand.CanExecute(null), "cleaning is available with a selection");
        model.CleanCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Require(confirmed is not null && confirmed.Contains("CD Extra") && Directory.Exists(package)
                && File.Exists(Path.Combine(CdMusicSources.CacheDirectory, "cccc.wav")),
            "a cancelled confirmation deletes nothing");

        model.Confirm = (_, _, _) => Task.FromResult(true);
        Task cleaning = model.CleanCommand.ExecuteAsync(null);
        while (!cleaning.IsCompleted) Thread.Sleep(10);
        cleaning.GetAwaiter().GetResult();
        Require(!Directory.Exists(package) && !File.Exists(Path.Combine(CdMusicSources.CacheDirectory, "cccc.wav"))
                && Directory.Exists(point), "only the ticked items are deleted");
        Require(model.Message.Length > 0, "the page reports what was freed");

        model.IsBusy = true;
        recoveryRow.IsSelected = true;
        Require(!model.CleanCommand.CanExecute(null), "cleaning waits while a job runs");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("storage-cleanup: " + message);
    }
}
