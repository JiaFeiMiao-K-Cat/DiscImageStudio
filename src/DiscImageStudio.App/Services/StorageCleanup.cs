using System.IO;
using System.Text.Json;
using DiscImageStudio.Burning;

namespace DiscImageStudio.Services;

/// <summary>What the cleanup page in settings can remove.</summary>
internal enum CleanupKind
{
    PreviewCache,
    MusicCache,
    Logs,
    RecoveryPoints,
}

internal readonly record struct CleanupUsage(int Items, long Bytes);

internal sealed record CleanupPackageInfo(string Directory, DateTime Modified, int Tracks, long Bytes);

/// <summary>Measures and removes the app's caches and leftovers for the settings cleanup page.
/// Every deletion is limited to files the app itself writes, in the places it writes them:
/// files that are in use, or folders that contain anything unexpected, are left alone and
/// counted as skipped.</summary>
internal static class StorageCleanup
{
    internal static string RecoveryRoot { get; set; } = CdExtraCheckpoint.DefaultRoot;

    internal static string LogRoot { get; set; } = CdExtraWindow.LogDirectory;

    internal static CleanupUsage Measure(CleanupKind kind)
    {
        switch (kind)
        {
            case CleanupKind.PreviewCache:
                (int previews, long previewBytes) = TempFiles.MeasureCache();
                return new(previews, previewBytes);
            case CleanupKind.MusicCache:
                (int music, long musicBytes) = CdMusicSources.MeasureCache();
                return new(music, musicBytes);
            case CleanupKind.Logs:
                FileInfo[] logs = LogFiles();
                return new(logs.Length, logs.Sum(Length));
            case CleanupKind.RecoveryPoints:
                DirectoryInfo[] points = RecoveryFolders();
                return new(points.Length, points.Sum(point => SafeFiles(point).Sum(Length)));
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>Removes one category and returns what was actually freed.</summary>
    internal static CleanupUsage Clean(CleanupKind kind)
    {
        switch (kind)
        {
            case CleanupKind.PreviewCache:
                long before = TempFiles.GetCacheSize();
                int removed = TempFiles.ClearCache();
                return new(removed, Math.Max(0, before - TempFiles.GetCacheSize()));
            case CleanupKind.MusicCache:
                (int music, long musicBytes) = CdMusicSources.ClearCache();
                return new(music, musicBytes);
            case CleanupKind.Logs:
                int logs = 0;
                long logBytes = 0;
                foreach (FileInfo log in LogFiles())
                {
                    long length = Length(log);
                    if (TryDelete(log)) { logs++; logBytes += length; }
                }
                return new(logs, logBytes);
            case CleanupKind.RecoveryPoints:
                int points = 0;
                long pointBytes = 0;
                foreach (DirectoryInfo point in RecoveryFolders())
                {
                    long length = SafeFiles(point).Sum(Length);
                    if (TryDeleteFlat(point, _ => true)) { points++; pointBytes += length; }
                }
                return new(points, pointBytes);
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>The recorded packages that still exist, newest first. Entries whose folder or
    /// manifest is gone are dropped from the list.</summary>
    internal static IReadOnlyList<CleanupPackageInfo> ListPackages()
    {
        List<CleanupPackageInfo> packages = [];
        List<string> missing = [];
        foreach (string directory in CdExtraPackageIndex.Load())
        {
            if (!CdExtraPackageIndex.IsPackage(directory))
            {
                missing.Add(directory);
                continue;
            }
            DirectoryInfo folder = new(directory);
            long bytes = 0;
            try { bytes = folder.EnumerateFiles("*", SearchOption.AllDirectories).Sum(Length); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            DateTime modified = DateTime.MinValue;
            try { modified = File.GetLastWriteTime(Path.Combine(directory, CdExtraPackage.ManifestName)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            packages.Add(new(folder.FullName, modified, ReadTracks(directory).Length, bytes));
        }
        CdExtraPackageIndex.Forget(missing);
        return packages.OrderByDescending(package => package.Modified).ToArray();
    }

    /// <summary>Deletes a package: its manifest, README, artwork, the tracks the manifest names
    /// and the per-burn <c>data-…</c> folders. The folder itself goes only when nothing else
    /// is left in it, so files the user put there survive. Returns the bytes freed, or null
    /// when the package could not be removed completely.</summary>
    internal static long? DeletePackage(string directory)
    {
        if (!CdExtraPackageIndex.IsPackage(directory)) return null;
        DirectoryInfo folder = new(directory);
        HashSet<string> owned = new(StringComparer.OrdinalIgnoreCase)
        {
            CdExtraPackage.ManifestName, "README.txt", "artwork.png",
        };
        foreach (string track in ReadTracks(directory)) owned.Add(track);

        long freed = 0;
        bool complete = true;
        try
        {
            foreach (DirectoryInfo session in folder.EnumerateDirectories("data-*"))
            {
                if (!Guid.TryParseExact(session.Name["data-".Length..], "N", out _)) continue;
                long length = SafeFiles(session, SearchOption.AllDirectories).Sum(Length);
                try { session.Delete(recursive: true); freed += length; }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { complete = false; }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { complete = false; }

        // The manifest goes last: a package that could not be fully removed stays a package
        // and remains listed.
        FileInfo? manifest = null;
        foreach (FileInfo file in SafeFiles(folder).Where(file => owned.Contains(file.Name)))
        {
            if (file.Name.Equals(CdExtraPackage.ManifestName, StringComparison.OrdinalIgnoreCase))
            {
                manifest = file;
                continue;
            }
            long length = Length(file);
            if (TryDelete(file)) freed += length;
            else complete = false;
        }
        if (!complete) return null;
        if (manifest is not null)
        {
            long length = Length(manifest);
            if (!TryDelete(manifest)) return null;
            freed += length;
        }
        try
        {
            if (!folder.EnumerateFileSystemInfos().Any()) folder.Delete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        CdExtraPackageIndex.Forget([folder.FullName]);
        return freed;
    }

    private static string[] ReadTracks(string directory)
    {
        try
        {
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, CdExtraPackage.ManifestName)));
            if (!manifest.RootElement.TryGetProperty("Tracks", out JsonElement tracks) || tracks.ValueKind != JsonValueKind.Array)
                return [];
            return tracks.EnumerateArray()
                .Select(track => track.TryGetProperty("File", out JsonElement file) ? file.GetString() : null)
                .OfType<string>()
                .Where(name => name == Path.GetFileName(name) && name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                                              or InvalidOperationException or ArgumentException)
        {
            return [];
        }
    }

    private static FileInfo[] LogFiles()
    {
        DirectoryInfo folder = new(LogRoot);
        return folder.Exists ? SafeFiles(folder).Where(file => file.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase)).ToArray() : [];
    }

    /// <summary>Interrupted picture writes: GUID-named folders the burner creates.</summary>
    private static DirectoryInfo[] RecoveryFolders()
    {
        DirectoryInfo root = new(RecoveryRoot);
        if (!root.Exists) return [];
        try
        {
            return root.EnumerateDirectories().Where(folder => Guid.TryParseExact(folder.Name, "N", out _)).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return []; }
    }

    private static bool TryDeleteFlat(DirectoryInfo folder, Func<FileInfo, bool> owned)
    {
        bool complete = true;
        foreach (FileInfo file in SafeFiles(folder))
        {
            if (!owned(file) || !TryDelete(file)) complete = false;
        }
        if (!complete) return false;
        try
        {
            folder.Delete();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    private static FileInfo[] SafeFiles(DirectoryInfo folder, SearchOption option = SearchOption.TopDirectoryOnly)
    {
        try { return folder.GetFiles("*", option); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return []; }
    }

    private static long Length(FileInfo file)
    {
        try { return file.Length; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }
}
