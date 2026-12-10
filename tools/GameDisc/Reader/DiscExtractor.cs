using System;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace DiscImageStudio.Dvd.PostProcessing;

internal static class DiscExtractor
{
    internal static void ValidateMember(string name)
    {
        foreach (string part in name.TrimEnd('/').Split('/'))
        {
            string stem = part.Split('.')[0].ToUpperInvariant();
            if (part.Length == 0 || part == "." || part == ".." || part.EndsWith(".") || part.EndsWith(" ") || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
                throw new InvalidDataException("Invalid game file name: " + name);
        }
    }

    internal static void Extract(DiscReader reader, string target, Action<int> progress, CancellationToken cancel)
    {
        target = Path.GetFullPath(target);
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException("目标已存在，请选择一个新的恢复目录。");
        string parent = Path.GetDirectoryName(target);
        Directory.CreateDirectory(parent);
        string stage = Path.Combine(parent, ".game-install-" + Guid.NewGuid().ToString("N"));
        string tmp = stage + ".zip";
        Directory.CreateDirectory(stage);
        try
        {
            using (var package = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.DeleteOnClose))
            {
                reader.Recover(package, progress, cancel);
                using (var zip = new ZipArchive(package, ZipArchiveMode.Read, true))
                {
                    int i = 0;
                    foreach (var entry in zip.Entries)
                    {
                        cancel.ThrowIfCancellationRequested();
                        string name = entry.FullName;
                        ValidateMember(name);
                        string dest = Path.GetFullPath(Path.Combine(stage, name));
                        if (!dest.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Invalid archive path.");
                        if (name.EndsWith("/"))
                            Directory.CreateDirectory(dest);
                        else
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(dest));
                            using (var source = entry.Open())
                            using (var file = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                                source.CopyTo(file);
                        }

                        progress(85 + ++i * 14 / zip.Entries.Count);
                    }
                }
            }

            cancel.ThrowIfCancellationRequested();
            Directory.Move(stage, target);
            progress(100);
        }
        finally
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, true);
        }
    }
}
