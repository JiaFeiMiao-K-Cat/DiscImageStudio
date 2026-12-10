using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Text.Json;
using DiscImageStudio.Core;

namespace DiscImageStudio.Dvd.PostProcessing;

internal static class DiscPack
{
    static void AddFile(ZipArchive zip, string path, string name, CompressionLevel compression, CancellationToken cancel)
    {
        var entry = zip.CreateEntry(name, compression);
        DateTime modified = File.GetLastWriteTime(path);
        if (modified.Year >= 1980 && modified.Year <= 2107)
            entry.LastWriteTime = modified;
        using (var input = File.OpenRead(path))
        using (var output = entry.Open())
        {
            var buffer = new byte[128 * 1024];
            for (int count; (count = input.Read(buffer, 0, buffer.Length)) > 0;)
            {
                cancel.ThrowIfCancellationRequested();
                output.Write(buffer, 0, count);
            }
        }
    }

    static void AddDirectory(ZipArchive zip, string directory, string prefix, CancellationToken cancel, HashSet<string>? rootNames = null)
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(directory).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            cancel.ThrowIfCancellationRequested();
            var attr = File.GetAttributes(path);
            if ((attr & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Input directory contains a link: " + path);
            string name = prefix + Path.GetFileName(path);
            if (rootNames != null)
                rootNames.Add(name);
            if ((attr & FileAttributes.Directory) != 0)
            {
                zip.CreateEntry(name + "/");
                AddDirectory(zip, path, name + "/", cancel);
            }
            else
                AddFile(zip, path, name, CompressionLevel.Optimal, cancel);
        }
    }

    static GameIndex Geometry(string path, long length)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path + ".json"));
        JsonElement json = document.RootElement;
        JsonElement map = json.GetProperty("imageMapping");
        JsonElement iso = json.GetProperty("iso");
        string? format = json.GetProperty("format").GetString();
        bool rgbk = format == "dvd-rgbk-payload-v1";
        uint sectors = checked((uint)(length / WhiteCodec.Sector));
        uint totalSectors = map.GetProperty("totalSectors").GetUInt32();
        uint usableSectors = map.TryGetProperty("usableSectors", out JsonElement usable)
            && usable.ValueKind != JsonValueKind.Null ? usable.GetUInt32() : totalSectors;
        if (length % 32768 != 0 || sectors < 256 || totalSectors > 0x300000
            || sectors != usableSectors || usableSectors > totalSectors
            || json.GetProperty("startLba").GetUInt32() != 0 || json.GetProperty("fillSectors").GetUInt32() != sectors
            || json.GetProperty("totalSectors").GetUInt32() != totalSectors)
            throw new InvalidDataException("Requires a full-area DVD drawing image and its matching sidecar.");
        if (rgbk
            ? iso.ValueKind != JsonValueKind.Null || json.GetProperty("sectorBytes").GetInt32() != WhiteCodec.Sector
            : iso.ValueKind != JsonValueKind.Object || iso.GetProperty("mode").GetString() != "raw-sector-image"
                || json.GetProperty("algorithm").GetString() != "dispersion"
                || json.GetProperty("readCompatibility").GetString() != "off")
            throw new InvalidDataException("Requires a raw RGBK or binary dispersion ISO with compatibility off.");
        var g = new GameIndex
        {
            Sectors = sectors,
            Rgbk = rgbk,
            Psn = rgbk ? 0x30000u : Convert.ToUInt32(json.GetProperty("psnOffset").GetString(), 16),
            Inner = map.GetProperty("innerRadiusMm").GetDouble(),
            Outer = map.GetProperty("outerRadiusMm").GetDouble(),
            BitNm = map.GetProperty("channelBitLengthNm").GetDouble(),
            Linear = GetPitch(map, "pitchLinear"),
            Quadratic = GetPitch(map, "pitchQuadratic"),
            Cubic = GetPitch(map, "pitchCubic"),
            Clockwise = !rgbk && map.GetProperty("clockwise").GetBoolean(),
        };
        if (!rgbk && map.GetProperty("startAngleDegrees").GetDouble() != 0)
            throw new InvalidDataException("Only the DiscImageStudio zero start angle is supported.");
        if (!(g.Inner > 0 && g.Outer > g.Inner && g.Outer <= 65 && g.BitNm > 0 && g.BitNm < 1000))
            throw new InvalidDataException("Invalid DVD geometry.");
        DvdTrackGeometry.ValidatePitchCoefficients(g.Linear, g.Quadratic, g.Cubic);
        if (sectors < totalSectors)
        {
            // Store the recorded prefix as its own spiral. Rebase the
            // normalized pitch polynomial to the prefix's radial range.
            double sectorLengthMm = 38688 * g.BitNm * 1e-6;
            DvdTrackGeometry geometry = DvdTrackGeometry.Create(g.Inner, g.Outer, totalSectors * sectorLengthMm,
                g.Linear, g.Quadratic, g.Cubic);
            double outer = geometry.RadiusAtArcLength(sectors * sectorLengthMm);
            double scale = (outer - g.Inner) / (g.Outer - g.Inner);
            g.Outer = outer;
            g.Linear *= scale;
            g.Quadratic *= scale * scale;
            g.Cubic *= scale * scale * scale;
        }
        return g;
    }

    static double GetPitch(JsonElement map, string name)
        => map.TryGetProperty(name, out JsonElement value) ? value.GetDouble() : 0;

    static void CheckDrawing(Stream source, GameIndex info)
    {
        var sector = new byte[2048];
        for (uint i = 0; i < 64; i++)
        {
            uint lba = (info.Sectors - 1) * i / 63;
            source.Position = lba * 2048L;
            WhiteCodec.ReadFully(source, sector, sector.Length);
            if (info.Rgbk)
            {
                var mask = WhiteCodec.Mask(lba + info.Psn);
                for (int frame = 0; frame < DrawingTexture.Frames; frame++)
                    if (DrawingTexture.RgbkFrame(sector, 0, mask, frame) < 0)
                        throw new InvalidDataException("RGBK texture does not match the sidecar at LBA " + lba + ".");
            }
            else
                WhiteCodec.Scan(sector, sector.Length, lba, info.Psn, null, false);
        }
    }

    internal static void Pack(string input, string payload, string output, string placement, byte protection,
        string? reader, IReadOnlyList<string> additional, int fragmentBytes, bool crossSector,
        Action<string> status, CancellationToken cancel)
    {
        input = Path.GetFullPath(input);
        payload = Path.GetFullPath(payload);
        output = Path.GetFullPath(output);
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("Output already exists: " + output);
        bool folder = Directory.Exists(payload);
        string folderPrefix = Path.EndsInDirectorySeparator(payload) ? payload : payload + Path.DirectorySeparatorChar;
        if (folder && output.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose an output outside the input folder.");
        using Stream setup = reader is null
            ? typeof(DiscPack).Assembly.GetManifestResourceStream("DiscImageStudio.Dvd.Setup.exe")
                ?? throw new InvalidOperationException("The built-in DVD reader is missing.")
            : File.OpenRead(reader);
        if (setup.Length < 2 || setup.ReadByte() != 'M' || setup.ReadByte() != 'Z')
            throw new InvalidDataException("The disc reader must be a standalone Windows executable.");
        setup.Position = 0;
        string temp = output + "." + Guid.NewGuid().ToString("N") + ".partial";
        string archive = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        if (folder && archive.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Input folder contains the temporary directory.");
        try
        {
            using (var src = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            using (var package = new FileStream(archive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.DeleteOnClose))
            {
                var g = Geometry(input, src.Length);
                bool sectorPlacement = placement != "white";
                    if (fragmentBytes is < 1 or > WhiteCodec.Sector || (!sectorPlacement && (fragmentBytes != WhiteCodec.Sector || crossSector)))
                        throw new ArgumentOutOfRangeException(nameof(fragmentBytes),
                            "Fragment size must be 1–2048 bytes. White-slot placement uses its own encoding.");
                    g.FragmentBytes = fragmentBytes;
                    g.CrossSector = crossSector;
                if (g.Rgbk && protection != 0)
                    throw new ArgumentException("Read protection is for binary drawing images.");
                if (!sectorPlacement && (g.Rgbk || protection != 0))
                    throw new ArgumentException("White-slot placement requires a binary drawing image with read protection off.");
                g.Protection = protection;
                if (sectorPlacement)
                    CheckDrawing(src, g);
                    g.Title = folder ? new DirectoryInfo(payload).Name : Path.GetFileNameWithoutExtension(payload);
                    if (g.Title.Length == 0)
                        g.Title = Path.GetFileName(payload);
                using (var zip = new ZipArchive(package, ZipArchiveMode.Create, true))
                {
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (folder)
                        AddDirectory(zip, payload, "", cancel, names);
                    else
                    {
                        string name = Path.GetFileName(payload);
                        names.Add(name);
                        AddFile(zip, payload, name, CompressionLevel.Optimal, cancel);
                    }

                    foreach (string path in additional)
                    {
                        cancel.ThrowIfCancellationRequested();
                        string name = Path.GetFileName(path);
                        if (!names.Add(name))
                            throw new IOException("Duplicate file in package: " + name);
                        AddFile(zip, path, name, CompressionLevel.NoCompression, cancel);
                    }
                }

                g.Length = package.Length;
                if (g.Length >= src.Length)
                    throw new IOException("The archive is too large for this image.");
                package.Position = 0;
                using (var sha = SHA256.Create())
                    g.Hash = sha.ComputeHash(package);
                package.Position = 0;
                if (setup.Length >= src.Length || setup.Length > uint.MaxValue)
                    throw new IOException("The disc reader is too large for this image.");
                g.FilesEnd = DiscLayout.ReaderStartLba + DiscLayout.Sectors(setup.Length);
                if (sectorPlacement)
                {
                    SectorPlacement.Write(src, package, g, setup, temp, placement != "random", status, cancel);
                }
                else
                {
                    WriteWhiteSlots(src, package, g, setup, temp, status, cancel);
                }
            }

            cancel.ThrowIfCancellationRequested();
            File.Move(temp, output);
            status(output);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    static void WriteWhiteSlots(FileStream src, Stream package, GameIndex g, Stream setup, string temp, Action<string> status, CancellationToken cancel)
    {
        g.Carrier = Math.Max((g.FilesEnd + 15) / 16 * 16, Math.Min(32768u, g.Sectors / 16 / 16 * 16));
        if (g.Carrier >= g.Sectors)
            throw new IOException("Disc is too small for this installer.");
        var counts = new List<int>();
        byte[] buf = new byte[WhiteCodec.Block * 2048];
        status("Scanning white positions in the source ISO...");
        src.Position = (long)g.Carrier * 2048;
        for (uint lba = g.Carrier; lba < g.Sectors; lba += WhiteCodec.Block)
        {
            cancel.ThrowIfCancellationRequested();
            int n = (int)g.BlockSize(lba) * 2048;
            WhiteCodec.ReadFully(src, buf, n);
            counts.Add(WhiteCodec.Scan(buf, n, lba, g.Psn, null, false));
        }

        int[] caps = [];
        long capacity = 0;
        foreach (int mode in new[]
        {
            256,
            128,
            64,
            32,
            16,
            0
        }

        )
        {
            caps = counts.Select(c => WhiteCodec.Capacity(c, mode)).ToArray();
            capacity = caps.Sum(i => (long)i);
            if (capacity >= g.Length)
            {
                g.Mode = mode;
                break;
            }
        }

        if (capacity < g.Length)
            throw new IOException("Game package needs " + g.Length + " bytes. Available: " + capacity);
        var lengths = new int[caps.Length];
        long cumulative = 0, assigned = 0;
        var next = new uint[caps.Length];
        uint following = WhiteCodec.End;
        for (int i = 0; i < caps.Length; i++)
        {
            cumulative += caps[i];
            long limit = g.Length * cumulative / capacity;
            lengths[i] = (int)(limit - assigned);
            assigned = limit;
        }

        for (int i = caps.Length - 1; i >= 0; i--)
            if (lengths[i] != 0)
            {
                next[i] = following;
                following = g.Carrier + (uint)i * WhiteCodec.Block;
            }

        g.First = following;
        status(String.Format("Package {0:N0} bytes. Mode {1}. Capacity {2:N0}. Blocks {3}.", g.Length, g.Mode == 0 ? "dense" : "sparse/" + g.Mode, capacity, lengths.Count(n => n > 0)));
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        using (var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20))
        {
            src.Position = 0;
            long left = (long)g.Carrier * 2048;
            while (left > 0)
            {
                int n = (int)Math.Min(left, buf.Length);
                WhiteCodec.ReadFully(src, buf, n);
                dst.Write(buf, 0, n);
                left -= n;
            }

            int[] slots = new int[buf.Length];
            byte[] payload = new byte[lengths.Max()];
            for (int i = 0; i < counts.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                uint lba = g.Carrier + (uint)i * WhiteCodec.Block;
                int n = (int)g.BlockSize(lba) * 2048;
                WhiteCodec.ReadFully(src, buf, n);
                if (lengths[i] > 0)
                {
                    int found = WhiteCodec.Scan(buf, n, lba, g.Psn, slots, false);
                    WhiteCodec.ReadFully(package, payload, lengths[i]);
                    WhiteCodec.WriteBlock(buf, slots, found, g.Mode, payload, lengths[i], next[i]);
                }

                dst.Write(buf, 0, n);
            }

            DiscLayout.Write(dst, g, setup);
            dst.Flush(true);
        }
    }

    internal const string Usage = "dvd-pack <source.iso> <file-or-folder> <new.iso> [--placement texture|random|white] [--fragment-bytes 1–2048] [--cross-sector true|false] [--protection off|periodic|bridge] [--reader reader.exe] [--add file]";

    internal static void RunCommand(IReadOnlyList<string> args, Action<string> status, CancellationToken cancellationToken)
    {
        string placement = "texture";
        string? reader = null;
        byte protection = 0;
            int fragmentBytes = WhiteCodec.Sector;
            bool crossSector = false;
        var additional = new List<string>();
        for (int i = 3; i < args.Count; i += 2)
        {
            string value = args[i + 1];
            switch (args[i])
            {
                case "--placement":
                    if (value is not ("random" or "texture" or "white"))
                        throw new ArgumentException("Unknown placement: " + value);
                    placement = value;
                    break;
                case "--protection":
                    protection = ParseProtection(value);
                    break;
                case "--add":
                    additional.Add(value);
                    break;
                case "--reader":
                    reader = value;
                    break;
                    case "--fragment-bytes":
                        fragmentBytes = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "--cross-sector":
                        crossSector = bool.Parse(value);
                        break;
                default:
                    throw new ArgumentException("Unknown option: " + args[i]);
            }
        }
            Pack(args[0], args[1], args[2], placement, protection, reader, additional, fragmentBytes, crossSector, status, cancellationToken);
    }

    internal static byte ParseProtection(string name)
    {
        if (name == "off")
            return 0;
        if (name == "periodic")
            return 1;
        if (name == "bridge")
            return 2;
        throw new ArgumentException("Unknown read protection.");
    }
}
