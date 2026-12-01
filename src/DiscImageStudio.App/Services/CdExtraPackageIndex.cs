using System.IO;
using System.Text.Json;

namespace DiscImageStudio.Services;

/// <summary>Where CD Extra burn packages live. Packages go into folders the user picks, so
/// nothing else knows about them; this list records every package prepared or opened from
/// 11.1.4 on, for the cleanup page in settings. It is a plain JSON array of full paths in
/// <c>%LOCALAPPDATA%\DiscImageStudio\CDExtra\packages.json</c>. Losing or damaging it only
/// hides packages from the cleanup page; it never affects burning.</summary>
internal static class CdExtraPackageIndex
{
    private static readonly object Gate = new();
    private const int MaximumEntries = 500;

    internal static string IndexPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DiscImageStudio", "CDExtra", "packages.json");

    /// <summary>True when <paramref name="directory"/> holds a package manifest.</summary>
    internal static bool IsPackage(string directory)
    {
        try { return File.Exists(Path.Combine(directory, CdExtraPackage.ManifestName)); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException) { return false; }
    }

    internal static IReadOnlyList<string> Load()
    {
        lock (Gate) return Read();
    }

    /// <summary>Adds a package folder; failures to write the list are ignored.</summary>
    internal static void Remember(string directory)
    {
        string full;
        try { full = Path.GetFullPath(directory); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        lock (Gate)
        {
            List<string> entries = Read().ToList();
            entries.RemoveAll(entry => string.Equals(entry, full, StringComparison.OrdinalIgnoreCase));
            entries.Add(full);
            if (entries.Count > MaximumEntries) entries.RemoveRange(0, entries.Count - MaximumEntries);
            Write(entries);
        }
    }

    /// <summary>Drops folders from the list (deleted packages, or ones no longer there).</summary>
    internal static void Forget(IEnumerable<string> directories)
    {
        HashSet<string> drop = new(directories, StringComparer.OrdinalIgnoreCase);
        if (drop.Count == 0) return;
        lock (Gate)
        {
            List<string> entries = Read().ToList();
            if (entries.RemoveAll(drop.Contains) > 0) Write(entries);
        }
    }

    /// <summary>Records the packages in <paramref name="folder"/> itself and in its direct
    /// subfolders (where "准备刻录包" puts them) and returns how many it found.</summary>
    internal static int AddFrom(string folder)
    {
        List<string> found = [];
        if (IsPackage(folder)) found.Add(folder);
        try
        {
            foreach (string child in Directory.EnumerateDirectories(folder))
            {
                if (IsPackage(child)) found.Add(child);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException) { }
        foreach (string package in found) Remember(package);
        return found.Count;
    }

    private static IReadOnlyList<string> Read()
    {
        try
        {
            FileInfo file = new(IndexPath);
            if (!file.Exists || file.Length > 1024 * 1024) return [];
            string[]? entries = JsonSerializer.Deserialize<string[]>(File.ReadAllText(file.FullName));
            return entries?.Where(entry => !string.IsNullOrWhiteSpace(entry) && Path.IsPathFullyQualified(entry))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or JsonException or NotSupportedException or ArgumentException)
        {
            return [];
        }
    }

    private static void Write(IReadOnlyList<string> entries)
    {
        string temporary = IndexPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IndexPath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries, CdExtraPackage.Json));
            File.Move(temporary, IndexPath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }
}
