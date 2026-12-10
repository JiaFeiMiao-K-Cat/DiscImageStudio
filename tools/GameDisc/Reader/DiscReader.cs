using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace DiscImageStudio.Dvd.PostProcessing;

internal sealed class DiscReader : IDisposable
{
    readonly FileStream? image;
    readonly RawVolume? volume;
    internal readonly GameIndex Info;
    internal DiscReader(string? iso, string? drive = null)
    {
        if (iso == null)
        {
            volume = new RawVolume(drive ?? AppDomain.CurrentDomain.BaseDirectory);
            try
            {
                byte[] sector = new byte[2048];
                volume.Read(DiscLayout.IndexLba, sector, 2048);
                Info = GameIndex.Parse(sector);
            }
            catch
            {
                volume.Dispose();
                throw;
            }
        }
        else
        {
            image = File.OpenRead(iso);
            try
            {
                Info = DiscLayout.FromImage(image);
                if (image.Length != Info.Sectors * 2048L)
                    throw new InvalidDataException("Image size does not match the index.");
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }
    }

    void Read(uint lba, byte[] buffer, int bytes, CancellationToken cancel)
    {
        if (image == null)
            volume!.Read(lba, buffer, bytes, cancel);
        else
        {
            image.Position = lba * 2048L;
            WhiteCodec.ReadFully(image, buffer, bytes);
        }
    }

    void RecoverSectors(Stream package, Action<int> progress, CancellationToken cancel)
    {
        var map = Info.ReadMap((lba, table, count) => Read(lba, table, count, cancel));
        var buffer = new byte[1024 * 1024];
        var fragments = new byte[Info.SectorDataBytes];
        int unitBytes = Info.UnitBytes;
        int sectorsPerUnit = Info.SectorsPerUnit;
        package.SetLength(Info.Length);
        for (int i = 0; i < map.Length;)
        {
            cancel.ThrowIfCancellationRequested();
            uint first = map[i].Lba;
            int size = 1;
            while (size < buffer.Length / unitBytes && i + size < map.Length && map[i + size].Lba == first + size * sectorsPerUnit)
                size++;
            Read(first, buffer, size * unitBytes, cancel);
            for (int j = 0; j < size; j++)
            {
                SectorLocation location = map[i + j];
                long offset = (long)location.Ordinal * Info.SectorDataBytes;
                package.Position = offset;
                int count = (int)Math.Min(Info.SectorDataBytes, Info.Length - offset);
                if (Info.UsesSubsectors)
                {
                    var layout = new SectorFragmentLayout(Info.FragmentBytes, location.LayoutSeed, Info.CrossSector);
                    for (int pos = 0; pos < count; pos += Info.FragmentBytes)
                        Buffer.BlockCopy(buffer, j * unitBytes + layout.Offset(pos / Info.FragmentBytes),
                            fragments, pos, Math.Min(Info.FragmentBytes, count - pos));
                    package.Write(fragments, 0, count);
                }
                else
                    package.Write(buffer, j * 2048, count);
            }

            i += size;
            progress((int)(i * 85L / map.Length));
        }
    }

    void RecoverWhiteSlots(Stream package, Action<int> progress, CancellationToken cancel)
    {
        byte[] buf = new byte[WhiteCodec.Block * 2048];
        int[] slots = new int[buf.Length];
        long done = 0;
        uint lba = Info.First;
        while (lba != WhiteCodec.End)
        {
            cancel.ThrowIfCancellationRequested();
            if (lba < Info.Carrier || lba >= Info.Sectors || (lba - Info.Carrier) % WhiteCodec.Block != 0)
                throw new InvalidDataException("Invalid block address.");
            int bytes = (int)Info.BlockSize(lba) * 2048;
            Read(lba, buf, bytes, cancel);
            int count = WhiteCodec.Scan(buf, bytes, lba, Info.Psn, slots, true);
            uint next;
            byte[] data = WhiteCodec.ReadBlock(buf, slots, count, Info.Mode, Info.Length - done, out next);
            if (next != WhiteCodec.End && next <= lba)
                throw new InvalidDataException("Invalid game block chain.");
            package.Write(data, 0, data.Length);
            done += data.Length;
            lba = next;
            progress((int)(done * 85 / Info.Length));
        }

        if (done != Info.Length)
            throw new InvalidDataException("Incomplete game package.");
    }

    internal void Recover(Stream package, Action<int> progress, CancellationToken cancel)
    {
        if (Info.UsesSectors)
            RecoverSectors(package, progress, cancel);
        else
            RecoverWhiteSlots(package, progress, cancel);
        package.Position = 0;
        using (var hash = SHA256.Create())
            if (!hash.ComputeHash(package).SequenceEqual(Info.Hash))
                throw new InvalidDataException("游戏数据校验失败，请检查光盘。");
        package.Position = 0;
    }

    public void Dispose()
    {
        if (volume != null)
            volume.Dispose();
        if (image != null)
            image.Dispose();
    }
}
