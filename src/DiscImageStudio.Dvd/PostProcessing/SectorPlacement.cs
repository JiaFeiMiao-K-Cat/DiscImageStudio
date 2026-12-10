using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace DiscImageStudio.Dvd.PostProcessing;

internal static class SectorPlacement
{
    const int Sector = 2048, Block = 16, Grid = 48, Candidates = 24;
    internal static void Write(FileStream source, Stream package, GameIndex info, Stream setup, string output, bool matchTexture, Action<string> status, CancellationToken cancel)
    {
        info.UsesSectors = true;
        info.First = info.FilesEnd;
        info.Carrier = (info.First + info.TableSectors + 15u) & ~15u;
        if (info.Carrier >= info.Sectors || (long)info.FragmentCount * info.SectorsPerUnit > info.Sectors - info.Carrier)
            throw new IOException("The archive and its sector index do not fit.");

        uint[] locations = matchTexture
            ? MatchTextures(source, package, info, status, cancel)
            : AssignRandomSectors(info, status, cancel);
        var map = new SectorLocation[locations.Length];
        for (int i = 0; i < locations.Length; i++)
            map[i] = new SectorLocation(locations[i], i);
        Array.Sort(map, (a, b) => a.Lba.CompareTo(b.Lba));
        status($"Archive: {info.Length:N0} bytes. Data sectors: {map.Length:N0}.");
        WriteImage(source, package, info, setup, output, map, matchTexture, status, cancel);
    }

    private static uint[] AssignRandomSectors(GameIndex info, Action<string> status, CancellationToken cancel)
    {
        status("Selecting random drawing sectors...");
        int units = checked((int)((info.Sectors - info.Carrier) / info.SectorsPerUnit));
        var pool = new uint[units];
        for (int i = 0; i < pool.Length; i++)
            pool[i] = info.Carrier + (uint)(i * info.SectorsPerUnit);

        // A partial Fisher–Yates shuffle samples uniformly without replacement.
        var locations = new uint[info.FragmentCount];
        for (int i = 0; i < locations.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            int choice = Random.Shared.Next(i, pool.Length);
            locations[i] = pool[choice];
            pool[choice] = pool[i];
        }
        return locations;
    }

    private static uint[] MatchTextures(Stream source, Stream package, GameIndex info,
        Action<string> status, CancellationToken cancel)
    {
        int available = (int)((info.Sectors - info.Carrier) / info.SectorsPerUnit);
        int unitsPerBlock = Block / info.SectorsPerUnit;
        int perBlock = Math.Min(unitsPerBlock, Math.Max(4,
            (int)((info.FragmentCount * (long)unitsPerBlock + available - 1) / available) + 2));
        var cells = new List<uint>?[Grid * Grid];
        var descriptions = new ulong[info.Sectors];
        var spiral = new SpiralMap(info);
        var poolRandom = new Random(9137);
        var block = new byte[Block * Sector];
        var order = new int[unitsPerBlock];
        double sectorLength = 38688.0 * info.BitNm * 1e-6;
        int poolSize = 0;
        status("Scanning drawing textures...");
        source.Position = info.Carrier * 2048L;
        for (uint start = info.Carrier; start < info.Sectors; start += Block)
        {
            cancel.ThrowIfCancellationRequested();
            WhiteCodec.ReadFully(source, block, block.Length);
            int selected = 0;
            for (int i = 0; i < unitsPerBlock; i++)
                order[i] = i;
            for (int i = 0; i < perBlock; i++)
            {
                int j = poolRandom.Next(i, unitsPerBlock);
                int position = order[j];
                order[j] = order[i];
                order[i] = position;
                selected |= 1 << position;
            }

            for (int i = 0; i < unitsPerBlock; i++)
            {
                if ((selected & (1 << i)) == 0)
                    continue;
                int sector = i * info.SectorsPerUnit;
                uint lba = start + (uint)sector;
                int cell = spiral.Pixel((lba + info.SectorsPerUnit * 0.5) * sectorLength, Grid);
                (cells[cell] ??= []).Add(lba);
                byte[] mask = WhiteCodec.Mask(lba + info.Psn);
                DrawingTexture.Protect(block, sector * Sector, mask, info.Protection);
                descriptions[lba] = DrawingTexture.Describe(block, sector * Sector, mask);
                poolSize++;
            }
        }

        if (poolSize < info.FragmentCount)
            throw new IOException("Too few eligible drawing sectors.");
        // Keep texture-matched fragments spread across the drawing.
        var schedule = new int[info.FragmentCount];
        long slots = 0;
        int scheduled = 0;
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not { } cell)
                continue;
            slots += cell.Count;
            int limit = (int)(slots * schedule.Length / poolSize);
            while (scheduled < limit)
                schedule[scheduled++] = i;
        }

        var chooser = new Random(5731);
        for (int i = schedule.Length - 1; i > 0; i--)
        {
            int j = chooser.Next(i + 1), v = schedule[i];
            schedule[i] = schedule[j];
            schedule[j] = v;
        }

        status("Matching file fragments to drawing sectors...");
        var locations = new uint[schedule.Length];
        var payload = new byte[Sector];
        var byPhase = new ulong[16];
        var masks = new byte[16][];
        for (int phase = 0; phase < masks.Length; phase++)
            masks[phase] = WhiteCodec.Mask((uint)phase * 16);
        long totalScore = 0;
        package.Position = 0;
        for (int i = 0; i < schedule.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            int bytes = (int)Math.Min(info.SectorDataBytes, info.Length - package.Position);
            WhiteCodec.ReadFully(package, payload, bytes);
            if (info.UsesSubsectors)
            {
                for (int p = bytes; p < Sector; p++)
                    payload[p] = payload[p % bytes];
            }
            else
                Array.Clear(payload, bytes, Sector - bytes);
            List<uint> cell = cells[schedule[i]]!;
            int choice = 0, best = int.MaxValue, ready = 0;
            int samples = Math.Min(Candidates, cell.Count);
            for (int sample = 0; sample < samples; sample++)
            {
                int slot = chooser.Next(cell.Count);
                uint lba = cell[slot];
                int phase = (int)(((lba + info.Psn) >> 4) & 15);
                if ((ready & (1 << phase)) == 0)
                {
                    byPhase[phase] = DrawingTexture.Describe(payload, 0, masks[phase]);
                    ready |= 1 << phase;
                }

                int score = DrawingTexture.Distance(byPhase[phase], descriptions[lba]);
                if (score < best)
                {
                    best = score;
                    choice = slot;
                }
            }

            uint selected = cell[choice];
            cell[choice] = cell[cell.Count - 1];
            cell.RemoveAt(cell.Count - 1);
            locations[i] = selected;
            totalScore += best;
        }

        status($"Mean texture distance: {(double)totalScore / locations.Length:F2}.");
        return locations;
    }

    private static void WriteImage(Stream source, Stream package, GameIndex info, Stream setup,
        string output, SectorLocation[] map, bool matchTexture, Action<string> status, CancellationToken cancel)
    {
        status("Writing ISO in LBA order...");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var payload = new byte[Sector];
        var table = new byte[checked((int)info.TableSectors * Sector)];
        long protectionChanges = 0;
        using (var destination = new FileStream(output, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20))
        {
            var slab = new byte[512 * Sector];
            int index = 0;
            source.Position = 0;
            for (uint start = 0; start < info.Sectors; start += 512)
            {
                cancel.ThrowIfCancellationRequested();
                int sectors = (int)Math.Min(512u, info.Sectors - start);
                WhiteCodec.ReadFully(source, slab, sectors * Sector);
                for (int i = 0; i < sectors; i++)
                {
                    uint lba = start + (uint)i;
                    int offset = i * Sector;
                    if (index < map.Length && map[index].Lba == lba)
                    {
                        SectorLocation location = map[index++];
                        package.Position = (long)location.Ordinal * info.SectorDataBytes;
                        int bytes = (int)Math.Min(info.SectorDataBytes, info.Length - package.Position);
                        WhiteCodec.ReadFully(package, payload, bytes);
                        int tableOffset = location.Ordinal * info.TableEntryBytes;
                        WhiteCodec.Put32(table, tableOffset, lba);
                        if (info.UsesSubsectors)
                        {
                            byte[] mask = WhiteCodec.Mask(lba + info.Psn);
                            byte[] secondMask = info.CrossSector ? WhiteCodec.Mask(lba + 1 + info.Psn) : mask;
                            protectionChanges += DrawingTexture.Protect(slab, offset, mask, info.Protection);
                            if (info.CrossSector)
                                protectionChanges += DrawingTexture.Protect(slab, offset + Sector, secondMask, info.Protection);
                            uint seed = matchTexture
                                ? MatchFragments(payload, bytes, slab, offset, mask, secondMask, info, lba)
                                : (uint)Random.Shared.NextInt64(1L << 32);
                            WhiteCodec.Put32(table, tableOffset + 4, seed);
                            var layout = new SectorFragmentLayout(info.FragmentBytes, seed, info.CrossSector);
                            for (int pos = 0; pos < bytes; pos += info.FragmentBytes)
                                Buffer.BlockCopy(payload, pos, slab, offset + layout.Offset(pos / info.FragmentBytes),
                                    Math.Min(info.FragmentBytes, bytes - pos));
                            i += info.SectorsPerUnit - 1;
                        }
                        else
                        {
                            Array.Clear(payload, bytes, Sector - bytes);
                            Buffer.BlockCopy(payload, 0, slab, offset, Sector);
                        }
                    }
                    else if (info.Protection != 0 && (lba < 16 || lba >= info.First + info.TableSectors))
                    {
                        protectionChanges += DrawingTexture.Protect(slab, offset, WhiteCodec.Mask(lba + info.Psn), info.Protection);
                    }
                }

                destination.Write(slab, 0, sectors * Sector);
            }

            DiscLayout.Write(destination, info, setup);
            destination.Position = info.First * 2048L;
            destination.Write(table, 0, table.Length);
            destination.Flush(true);
        }

        if (info.Protection != 0)
            status(String.Format("Read protection changed {0:N0} drawing bytes.", protectionChanges));
    }

    private static uint MatchFragments(byte[] payload, int length, byte[] drawing, int sectorStart, byte[] mask,
        byte[] secondMask, GameIndex info, uint lba)
    {
        int bestScore = int.MaxValue;
        uint bestSeed = 0;
        uint seed = unchecked((lba + 1) * 0x9E3779B9u);
        for (int candidate = 0; candidate < 4; candidate++)
        {
            seed = unchecked(seed * 1664525u + 1013904223u);
            var layout = new SectorFragmentLayout(info.FragmentBytes, seed, info.CrossSector);
            int score = 0;
            for (int pos = 0; pos < length && score < bestScore; pos += info.FragmentBytes)
            {
                int start = layout.Offset(pos / info.FragmentBytes);
                int count = Math.Min(length - pos, info.FragmentBytes);
                for (int i = 0; i < count; i++)
                {
                    int position = start + i;
                    byte key = position < Sector ? mask[position] : secondMask[position - Sector];
                    score += Math.Abs(DrawingTexture.Levels[payload[pos + i] ^ key]
                        - DrawingTexture.Levels[drawing[sectorStart + start + i] ^ key]);
                }
            }
            if (score < bestScore)
            {
                bestScore = score;
                bestSeed = seed;
            }
        }
        return bestSeed;
    }
}
