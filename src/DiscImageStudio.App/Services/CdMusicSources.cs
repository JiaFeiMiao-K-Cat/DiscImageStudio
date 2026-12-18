using System.IO;
using System.Security.Cryptography;
using System.Text;
using DiscImageStudio.Cd;
using DiscImageStudio.Localization;

namespace DiscImageStudio.Services;

/// <summary>The track is still being converted to CD audio; the plan is redone when it is ready.</summary>
internal sealed class CdMusicConvertingException(string path)
    : IOException(L.T("正在转换为 CD 音频…") + " " + path)
{
    /// <summary>Only the length is being read (design page and previews); no WAV is written.</summary>
    public bool MeasuringOnly { get; init; }

    public string SourcePath { get; } = path;
}

/// <summary>Windows could not decode the track (unsupported format or damaged file).</summary>
internal sealed class CdMusicDecodeException(string path, Exception inner)
    : IOException(inner.Message, inner)
{
    public string SourcePath { get; } = path;
}

/// <summary>
/// Supports all of the CD-Extra input formats on the design page.
/// A WAV that is already CD audio (44.1 kHz, 16-bit, stereo PCM) is used in place, exactly as
/// before. For layouts and previews every other file is only measured (<see cref="Measure"/>),
/// writing no WAV. When the disc is burned or exported it is converted with the CD-Extra
/// converter into a CD-audio WAV under <c>%LOCALAPPDATA%\DiscImageStudio\MusicCache</c>; the
/// project keeps the original path. A cached copy is named after the source's full path, size
/// and modification time, so editing the source makes a new conversion. Copies unused for 30
/// days are removed, and the oldest go first once the cache passes 2 GB.
/// </summary>
internal static class CdMusicSources
{
    /// <summary>Formats offered in the music picker.</summary>
    internal static readonly string[] Extensions = [".wav", ".mp3", ".flac", ".m4a", ".aac", ".wma"];

    internal static readonly TimeSpan UnusedLifetime = TimeSpan.FromDays(30);
    internal const long CacheBudgetBytes = 2L * 1024 * 1024 * 1024;
    private const long MaximumTrackBytes = 450_000L * 2352;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Task> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Exception> Failures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Touched = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Worker = new(1, 1);
    private static bool _trimmed;

    /// <summary>Raised on a worker thread after a conversion finished or failed.</summary>
    internal static event Action? Changed;

    internal static string CacheDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscImageStudio", "MusicCache");

    /// <summary>Test seam: the CD-Extra converter.</summary>
    internal static Func<string, string, long, CancellationToken, long> Converter { get; set; } = CdExtraPackage.ConvertAudio;

    internal static bool IsMusicPath(string path)
        => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The CD-audio WAV to read for <paramref name="source"/>: the source itself when
    /// it already is one, otherwise its finished conversion. Throws
    /// <see cref="CdMusicConvertingException"/> while the conversion runs (and starts it when
    /// nobody has), <see cref="CdMusicDecodeException"/> when it failed, and the usual file
    /// errors when the source is missing.</summary>
    internal static string Resolve(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        string full = Path.GetFullPath(source);
        if (IsCdWave(full)) return full;
        FileInfo info = new(full);
        if (!info.Exists) throw new FileNotFoundException(L.T("文件不存在"), full);
        string cached = CachePath(info);
        lock (Gate)
        {
            if (File.Exists(cached))
            {
                if (Touched.Add(cached))
                {
                    try { File.SetLastWriteTimeUtc(cached, DateTime.UtcNow); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                }
                return cached;
            }
            if (Failures.TryGetValue(cached, out Exception? failure)) throw new CdMusicDecodeException(full, failure);
            StartLocked(full, cached);
        }
        throw new CdMusicConvertingException(full);
    }

    /// <summary>Test seam: estimates CD-audio length from metadata only.</summary>
    internal static Func<string, long, CancellationToken, long> Meter { get; set; } = CdExtraPackage.EstimateAudioBytes;

    private static readonly Dictionary<string, long> Lengths = new(StringComparer.OrdinalIgnoreCase);
    private static string? _lengthsLoadedFrom;

    private static string LengthsPath => Path.Combine(CacheDirectory, "lengths.txt");

    private static void LoadLengthsLocked()
    {
        if (string.Equals(_lengthsLoadedFrom, CacheDirectory, StringComparison.OrdinalIgnoreCase)) return;
        _lengthsLoadedFrom = CacheDirectory;
        Lengths.Clear();
        try
        {
            if (!File.Exists(LengthsPath)) return;
            foreach (string line in File.ReadAllLines(LengthsPath))
            {
                int split = line.IndexOf('=');
                if (split > 0 && long.TryParse(line.AsSpan(split + 1), out long bytes) && bytes is > 0 and <= MaximumTrackBytes && bytes % 4 == 0)
                    Lengths[line[..split]] = bytes;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private static void SaveLengthsLocked()
    {
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            // A few bytes per track; only the newest thousand are kept.
            File.WriteAllLines(LengthsPath, Lengths.TakeLast(1000).Select(pair => pair.Key + "=" + pair.Value));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The length of <paramref name="source"/> as CD audio, for layouts and previews,
    /// without converting it: a CD WAV is inspected in place. Other files use duration metadata
    /// on a worker (nothing is written but one line in
    /// <c>lengths.txt</c>). The returned info of a non-CD file has no samples to read; burning
    /// and export use <see cref="Resolve"/>. Throws like <see cref="Resolve"/>.</summary>
    internal static CdMusicTrackInfo Measure(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        string full = Path.GetFullPath(source);
        if (IsCdWave(full)) return CdMusicFile.Inspect(full);
        FileInfo info = new(full);
        if (!info.Exists) throw new FileNotFoundException(L.T("文件不存在"), full);
        string cached = CachePath(info);
        string key = Path.GetFileNameWithoutExtension(cached);
        lock (Gate)
        {
            LoadLengthsLocked();
            if (Failures.TryGetValue(cached, out Exception? failure)) throw new CdMusicDecodeException(full, failure);
            // Older lengths.txt records hold exact unpadded PCM counts. Keep duration
            // estimates in a separate namespace so a late probe cannot replace them.
            if (Lengths.TryGetValue(key, out long bytes))
                return new CdMusicTrackInfo(full, 0, bytes, info.Length, info.LastWriteTimeUtc);
            if (File.Exists(cached))
            {
                // A cached conversion also provides the exact recorded sector count.
                CdMusicTrackInfo converted = CdMusicFile.Inspect(cached);
                return new CdMusicTrackInfo(full, 0, converted.PcmBytes, info.Length, info.LastWriteTimeUtc);
            }
            if (Lengths.TryGetValue("~" + key, out bytes))
                return new CdMusicTrackInfo(full, 0, bytes, info.Length, info.LastWriteTimeUtc) { Estimated = true };
            string pending = cached + "#length";
            if (Failures.TryGetValue(pending, out var meterFailure)) throw new CdMusicDecodeException(full, meterFailure);
            if (!Pending.ContainsKey(pending))
            {
                Pending[pending] = Task.Run(async () =>
                {
                    await Worker.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        long measured = Meter(full, MaximumTrackBytes, CancellationToken.None);
                        lock (Gate)
                        {
                            LoadLengthsLocked();
                            if (!Lengths.ContainsKey(key)) Lengths["~" + key] = measured;
                            SaveLengthsLocked();
                        }
                    }
                    catch (Exception exception)
                    {
                        lock (Gate) Failures[pending] = exception;
                    }
                    finally
                    {
                        lock (Gate) Pending.Remove(pending);
                        Worker.Release();
                        try { Changed?.Invoke(); }
                        catch { }
                    }
                });
            }
        }
        throw new CdMusicConvertingException(full) { MeasuringOnly = true };
    }

    /// <summary>Reuse the conversion that was already necessary for output. Only the
    /// duration is stored, under the original source identity, never the album or path.</summary>
    internal static void RememberDecodedLength(FileInfo source, long bytes)
    {
        bool changed;
        lock (Gate)
        {
            LoadLengthsLocked();
            string cached = CachePath(source);
            string key = Path.GetFileNameWithoutExtension(cached);
            changed = !Lengths.TryGetValue(key, out long previous) || previous != bytes;
            if (!changed) return;
            Lengths.Remove("~" + key);
            Lengths[key] = bytes;
            Failures.Remove(cached);
            Failures.Remove(cached + "#length");
            SaveLengthsLocked();
        }
        try { Changed?.Invoke(); }
        catch { }
    }

    /// <summary>Starts reading the lengths a list still needs, without waiting.</summary>
    internal static void RequestLengths(IEnumerable<string> sources)
    {
        foreach (string source in sources)
        {
            try { Measure(source); }
            catch (Exception exception) when (exception is IOException or InvalidDataException
                or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
    }

    /// <summary>Converts what burning or export needs and returns the CD-audio WAVs once every
    /// conversion has finished. This is the only place the design-page music is converted.</summary>
    internal static async Task<IReadOnlyList<string>> ResolveAllAsync(IReadOnlyList<string> sources)
    {
        while (true)
        {
            try { return ResolveAll(sources); }
            catch (CdMusicConvertingException) { }
            await WhenIdleAsync().ConfigureAwait(false);
        }
    }

    internal static IReadOnlyList<string> ResolveAll(IEnumerable<string> sources)
        => sources.Select(Resolve).ToArray();

    /// <summary>Starts the conversions a list still needs, without waiting.</summary>
    internal static void Request(IEnumerable<string> sources)
    {
        foreach (string source in sources)
        {
            try { Resolve(source); }
            catch (Exception exception) when (exception is IOException or InvalidDataException
                or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
    }

    /// <summary>Completes when every conversion started so far has finished.</summary>
    internal static Task WhenIdleAsync()
    {
        lock (Gate) return Task.WhenAll(Pending.Values.ToArray());
    }

    internal static bool IsConverting(Exception? exception) => exception is CdMusicConvertingException;

    /// <summary>Forgets failures so that a retry (for example after installing a codec) converts again.</summary>
    internal static void ResetFailures()
    {
        lock (Gate) Failures.Clear();
    }

    private static bool IsCdWave(string path)
    {
        if (!Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            CdMusicFile.Inspect(path);
            return true;
        }
        catch (InvalidDataException) when (IsRiffWave(path))
        {
            // A WAV in another sample format (48 kHz, 24-bit, mono, float…) is converted;
            // a file that is not a WAV at all keeps the immediate error it always had.
            return false;
        }
    }

    private static bool IsRiffWave(string path)
    {
        try
        {
            using FileStream file = File.OpenRead(path);
            Span<byte> header = stackalloc byte[12];
            return file.ReadAtLeast(header, 12, throwOnEndOfStream: false) == 12
                && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WAVE"u8);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string CachePath(FileInfo source)
    {
        string key = $"{source.FullName.ToUpperInvariant()}|{source.Length}|{source.LastWriteTimeUtc.Ticks}";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32].ToLowerInvariant();
        return Path.Combine(CacheDirectory, hash + ".wav");
    }

    private static void StartLocked(string source, string cached)
    {
        if (Pending.ContainsKey(cached)) return;
        Pending[cached] = Task.Run(async () =>
        {
            await Worker.WaitAsync().ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(CacheDirectory);
                if (!_trimmed)
                {
                    _trimmed = true;
                    Trim(CacheDirectory, DateTime.UtcNow, keep: cached);
                }
                string temporary = cached + "." + Guid.NewGuid().ToString("N") + ".part";
                try
                {
                    Converter(source, temporary, MaximumTrackBytes, CancellationToken.None);
                    File.Move(temporary, cached, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception exception)
            {
                lock (Gate) Failures[cached] = exception;
            }
            finally
            {
                lock (Gate) Pending.Remove(cached);
                Worker.Release();
                try { Changed?.Invoke(); }
                catch { }
            }
        });
    }

    /// <summary>Converted files and leftovers directly in the cache folder, for the cleanup page.</summary>
    internal static (int Files, long Bytes) MeasureCache()
    {
        int files = 0;
        long bytes = 0;
        foreach (FileInfo file in EnumerateCacheFiles())
        {
            try { bytes += file.Length; files++; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return (files, bytes);
    }

    /// <summary>Deletes every finished conversion and leftover part file, except those of a
    /// conversion that is still running and files another reader holds open. A deleted
    /// conversion is made again the next time the music is needed.</summary>
    internal static (int Files, long Bytes) ClearCache()
    {
        int removed = 0;
        long bytes = 0;
        lock (Gate)
        {
            foreach (FileInfo file in EnumerateCacheFiles())
            {
                string target = file.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                    ? Path.Combine(file.DirectoryName!, file.Name[..file.Name.IndexOf('.')] + ".wav")
                    : file.FullName;
                if (Pending.ContainsKey(target)) continue;
                long length;
                try { length = file.Length; }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { continue; }
                if (!TryDelete(file)) continue;
                Touched.Remove(file.FullName);
                removed++;
                bytes += length;
            }
        }
        return (removed, bytes);
    }

    private static IEnumerable<FileInfo> EnumerateCacheFiles()
    {
        DirectoryInfo directory = new(CacheDirectory);
        if (!directory.Exists) return [];
        try
        {
            return directory.EnumerateFiles().Where(file =>
                file.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                || file.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Deletes conversions unused for <see cref="UnusedLifetime"/> and leftover
    /// partial files, then the least recently used ones while the cache exceeds the budget.</summary>
    internal static int Trim(string directory, DateTime nowUtc, string? keep = null, long budget = CacheBudgetBytes)
    {
        if (!Directory.Exists(directory)) return 0;
        int removed = 0;
        List<FileInfo> files = [];
        foreach (FileInfo file in new DirectoryInfo(directory).EnumerateFiles())
        {
            bool part = file.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase);
            bool wave = file.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase);
            if (!part && !wave) continue;
            if (string.Equals(file.FullName, keep, StringComparison.OrdinalIgnoreCase)) continue;
            if (part && nowUtc - file.LastWriteTimeUtc > TimeSpan.FromHours(1)
                || wave && nowUtc - file.LastWriteTimeUtc > UnusedLifetime)
            {
                if (TryDelete(file)) removed++;
            }
            else if (wave)
            {
                files.Add(file);
            }
        }

        long total = files.Sum(file => file.Length);
        foreach (FileInfo file in files.OrderBy(file => file.LastWriteTimeUtc))
        {
            if (total <= budget) break;
            lock (Gate) { if (Touched.Contains(file.FullName)) continue; }
            long length = file.Length;
            if (TryDelete(file))
            {
                total -= length;
                removed++;
            }
        }
        return removed;
    }

    private static bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
