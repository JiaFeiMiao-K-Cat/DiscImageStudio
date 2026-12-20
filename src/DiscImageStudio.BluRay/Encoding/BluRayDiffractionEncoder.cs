using System.Buffers.Binary;
using System.Numerics;

namespace DiscImageStudio.BluRay.Encoding;

/// <summary>Inverts LDC interleaving, EDC and scrambling for an optically designed cluster.</summary>
public static class BluRayDiffractionEncoder
{
    /// <summary>Number of complete LDC frames available before the EDC correction bytes.</summary>
    public const int DesignedFrames = 431;
    internal const int DesignedBlocks = DesignedFrames * BluRayRecordingFrameEncoder.DcControlBitsPerFrame;

    private const int LdcBytesPerFrame = 152;
    private const int SectorBytes = BluRayEdc.UserDataBytes;
    private const int DataFrameBytes = BluRayEdc.DataFrameBytes;
    private const int ClusterSectors = BluRayEccEncoder.SectorsPerCluster;
    private const int ReferenceFrames = DesignedFrames - 1;
    private const int EccRowBytes = BluRayEccEncoder.EccBytesPerFrame;
    private static readonly int[] LdcOffsets = BuildLdcOffsets();
    private static readonly uint[] EntrySectors = BuildEntrySectors();
    private static readonly EdcFixer[] Fixers = BuildFixers();

    /// <summary>Writes ordinary 64 KiB host data for a cluster of target diffraction frames.</summary>
    public static void EncodeCluster(ReadOnlySpan<BluRayDiffractionPattern> frames, uint psn, Span<byte> payload)
    {
        if (payload.Length != BluRayEccEncoder.PayloadBytes)
            throw new ArgumentException("A BD cluster contains 65536 user-data bytes.", nameof(payload));
        PreparedCluster cluster = Prepare(frames, psn, CancellationToken.None);
        Complete(cluster, default, payload, CancellationToken.None);
    }

    internal static PreparedCluster Prepare(ReadOnlySpan<BluRayDiffractionPattern> frames, uint psn, CancellationToken cancellationToken)
    {
        if (frames.Length != DesignedFrames)
            throw new ArgumentException("Supply one target pattern per designed LDC frame.", nameof(frames));
        return Prepare(frames, 1, psn, cancellationToken);
    }

    internal static PreparedCluster PrepareBlocks(ReadOnlySpan<BluRayDiffractionPattern> blocks, uint psn,
        CancellationToken cancellationToken, byte[]? payload = null, PreparedCluster? reuse = null)
    {
        if (blocks.Length != DesignedBlocks)
            throw new ArgumentException("Supply one target pattern per designed DC block.", nameof(blocks));
        return Prepare(blocks, BluRayRecordingFrameEncoder.DcControlBitsPerFrame, psn, cancellationToken, payload, reuse);
    }

    private static PreparedCluster Prepare(ReadOnlySpan<BluRayDiffractionPattern> targets, int stride, uint psn,
        CancellationToken cancellationToken, byte[]? payload = null, PreparedCluster? reuse = null)
    {
        if ((psn & 31) != 0 || psn > 0x07ffffe0)
            throw new ArgumentOutOfRangeException(nameof(psn), "Supply an aligned cluster PSN.");

        byte[] bis = BluRayEccEncoder.EncodeBisCluster(psn);
        var cluster = reuse ?? new PreparedCluster();
        cluster.Psn = psn;
        cluster.Recovered = payload;
        if (stride == 1) Array.Fill(cluster.FirstFrame, targets[0]);
        else targets[..stride].CopyTo(cluster.FirstFrame);
        BluRayDiffractionChannelState referenceStart = BluRayDiffractionChannel.BeginCluster(default);
        BluRayDiffractionChannelState afterSync = BluRayDiffractionChannel.AfterFrameSync(0, referenceStart);
        for (int frame = 0; frame <= DesignedFrames; frame++)
        {
            if ((frame & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<BluRayDiffractionPattern> patterns = frame < DesignedFrames
                ? targets.Slice(frame * stride, stride) : [BluRayDiffractionPattern.Dark];
            Span<byte> row = cluster.Ldc.AsSpan(frame * LdcBytesPerFrame, LdcBytesPerFrame);
            int variant = BluRayDiffractionTemplates.Variant(psn / ClusterSectors, frame);
            ReadOnlySpan<byte> flags = bis.AsSpan(frame * 3, 3);
            if (frame == 0)
                BluRayDiffractionTemplates.CopyFrame(patterns, variant, flags, row, afterSync.DigitalSum, afterSync.Level, afterSync.Previous);
            else
                BluRayDiffractionTemplates.CopyFrame(patterns, variant, flags, row);
            CopyLdcToFrame(row, cluster.Frame(frame));
        }
        for (int frame = 0; frame < BluRayEccEncoder.RecordingFrames; frame++)
        for (int group = 0; group < 3; group++)
            cluster.Frame(frame)[group * 39 + 38] = bis[frame * 3 + group];

        cluster.Reference[0] = referenceStart;
        // Frame 430 looks ahead into the eventual EDC correction row. Replay it
        // on the ordered side after the cluster's actual entry has been selected.
        for (int frame = 0; frame < ReferenceFrames; frame++)
        {
            if ((frame & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
            cluster.Reference[frame + 1] = BluRayDiffractionChannel.AdvanceFrame(
                cluster.Frame(frame), frame, cluster.Frame(frame + 1), cluster.Reference[frame]);
        }
        // Recover all sectors on a worker. Every correction byte is in row 431,
        // beyond the lookahead of the parallel reference replay.
        if (payload is not null)
            RecoverPayload(psn, cluster.Ldc, payload, uint.MaxValue);
        return cluster;
    }

    internal static BluRayDiffractionChannelState Complete(PreparedCluster cluster, BluRayDiffractionChannelState previous,
        Span<byte> payload, CancellationToken cancellationToken)
    {
        BluRayDiffractionChannelState state = BluRayDiffractionChannel.BeginCluster(previous);
        uint sectors = cluster.Recovered is not null && payload == cluster.Recovered.AsSpan() ? 0 : uint.MaxValue;
        if (!TryRejoin(state, cluster.Reference[0], cluster.Reference[^1], out BluRayDiffractionChannelState rejoined))
        {
            Span<byte> first = cluster.Frame(0);
            Span<byte> bis = stackalloc byte[] { first[38], first[77], first[116] };
            Span<byte> ldc = cluster.Ldc.AsSpan(0, LdcBytesPerFrame);
            BluRayDiffractionChannelState afterSync = BluRayDiffractionChannel.AfterFrameSync(0, state);
            BluRayDiffractionTemplates.CopyFrame(cluster.FirstFrame, BluRayDiffractionTemplates.Variant(cluster.Psn / ClusterSectors, 0),
                bis, ldc, afterSync.DigitalSum, afterSync.Level, afterSync.Previous);
            // Only this first row can change with the true incoming state. Compare
            // against the reference ECC row, skipping the interleaved BIS bytes.
            for (int i = 0; i < ldc.Length; i++)
                if (ldc[i] != first[i + i / 38]) sectors |= EntrySectors[i];
            CopyLdcToFrame(ldc, first);

            for (int frame = 0; frame < ReferenceFrames; frame++)
            {
                if ((frame & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
                state = BluRayDiffractionChannel.AdvanceFrame(cluster.Frame(frame), frame, cluster.Frame(frame + 1), state);
                if (TryRejoin(state, cluster.Reference[frame + 1], cluster.Reference[^1], out rejoined)) break;
            }
        }

        RecoverPayload(cluster.Psn, cluster.Ldc, payload, sectors);
        cluster.Recovered = null;
        BluRayEccEncoder.CompleteLdcParity(cluster.Ldc);
        for (int frame = DesignedFrames; frame < BluRayEccEncoder.RecordingFrames; frame++)
            CopyLdcToFrame(cluster.Ldc.AsSpan(frame * LdcBytesPerFrame, LdcBytesPerFrame), cluster.Frame(frame));

        state = rejoined;
        for (int frame = ReferenceFrames; frame < BluRayEccEncoder.RecordingFrames; frame++)
        {
            if ((frame & 7) == 0) cancellationToken.ThrowIfCancellationRequested();
            state = BluRayDiffractionChannel.AdvanceFrame(cluster.Frame(frame), frame,
                frame + 1 < BluRayEccEncoder.RecordingFrames ? cluster.Frame(frame + 1) : default, state);
        }
        return BluRayDiffractionChannel.EndCluster(state);
    }

    private static bool TryRejoin(BluRayDiffractionChannelState actual, BluRayDiffractionChannelState reference,
        BluRayDiffractionChannelState tail, out BluRayDiffractionChannelState result)
    {
        if (actual == reference)
        {
            result = tail;
            return true;
        }
        // Inverting every NRZI level and the running sum leaves greedy absolute
        // DC scores and all 17PP transitions unchanged.
        if (actual.Level != reference.Level && actual.DigitalSum == -reference.DigitalSum
            && actual.Terminated == reference.Terminated && actual.Previous == reference.Previous)
        {
            result = tail with { Level = (byte)(tail.Level ^ 1), DigitalSum = -tail.DigitalSum };
            return true;
        }
        result = actual;
        return false;
    }

    private static void CopyLdcToFrame(ReadOnlySpan<byte> ldc, Span<byte> frame)
    {
        for (int group = 0; group < 4; group++)
            ldc.Slice(group * 38, 38).CopyTo(frame.Slice(group * 39, 38));
    }

    private static void RecoverPayload(uint psn, Span<byte> ldc, Span<byte> payload, uint sectors)
    {
        ReadOnlySpan<byte> mask = BluRayScrambler.GetMask(psn);
        while (sectors != 0)
        {
            int sector = BitOperations.TrailingZeroCount(sectors);
            sectors &= sectors - 1;
            Span<byte> user = payload.Slice(sector * SectorBytes, SectorBytes);
            RecoverSector(ldc, mask, sector, user);
            foreach (int position in FixerPositions(sector))
                ldc[LdcOffsets[sector * DataFrameBytes + position]] = (byte)(user[position] ^ mask[position]);
        }
    }

    internal static ReadOnlySpan<int> FixerPositions(int sector) => Fixers[sector].Positions;

    internal static void RecoverSector(ReadOnlySpan<byte> ldc, ReadOnlySpan<byte> mask, int sector, Span<byte> user)
    {
        ReadOnlySpan<int> offsets = LdcOffsets.AsSpan(sector * DataFrameBytes, DataFrameBytes);
        for (int b = 0; b < SectorBytes; b++) user[b] = (byte)(ldc[offsets[b]] ^ mask[b]);
        uint edc = ((uint)ldc[offsets[SectorBytes]] << 24)
            | ((uint)ldc[offsets[SectorBytes + 1]] << 16)
            | ((uint)ldc[offsets[SectorBytes + 2]] << 8)
            | ldc[offsets[SectorBytes + 3]];
        uint edcMask = BinaryPrimitives.ReadUInt32BigEndian(mask[SectorBytes..]);
        Fixers[sector].Apply(user, BluRayEdc.Compute(user) ^ edc ^ edcMask);
    }

    internal sealed class PreparedCluster
    {
        internal uint Psn { get; set; }
        internal byte[]? Recovered { get; set; }
        // Ordered completion may need to solve the entry again after the sampling worker has returned.
        internal BluRayDiffractionPattern[] FirstFrame { get; } = new BluRayDiffractionPattern[BluRayRecordingFrameEncoder.DcControlBitsPerFrame];
        internal byte[] Ldc { get; } = new byte[BluRayEccEncoder.LdcClusterBytes];
        internal byte[] Ecc { get; } = new byte[BluRayEccEncoder.EccClusterBytes];
        internal BluRayDiffractionChannelState[] Reference { get; } = new BluRayDiffractionChannelState[ReferenceFrames + 1];

        internal Span<byte> Frame(int frame) => Ecc.AsSpan(frame * EccRowBytes, EccRowBytes);
    }

    private static int[] BuildLdcOffsets()
    {
        int[] offsets = new int[ClusterSectors * DataFrameBytes];
        for (int i = 0; i < offsets.Length; i++)
        {
            int column = i / 216;
            int row = i % 216;
            offsets[i] = BluRayEccEncoder.LdcRecordingPosition(column, row);
        }
        return offsets;
    }

    private static uint[] BuildEntrySectors()
    {
        var sectors = new uint[LdcBytesPerFrame];
        for (int i = 0; i < LdcOffsets.Length; i++)
            if (LdcOffsets[i] < LdcBytesPerFrame)
                sectors[LdcOffsets[i]] = 1u << (i / DataFrameBytes);
        return sectors;
    }

    private static EdcFixer[] BuildFixers()
    {
        var fixers = new EdcFixer[ClusterSectors];
        var probe = new byte[SectorBytes];
        for (int sector = 0; sector < ClusterSectors; sector++)
        {
            int[] lateBytes = Enumerable.Range(0, SectorBytes)
                .Where(offset => LdcOffsets[sector * DataFrameBytes + offset] / LdcBytesPerFrame == DesignedFrames)
                .ToArray();
            EdcFixer? fixer = null;
            for (int at = 0; at <= lateBytes.Length - 4 && fixer is null; at++)
            {
                int[] positions = lateBytes[at..(at + 4)];
                var influence = new uint[32];
                for (int bit = 0; bit < influence.Length; bit++)
                {
                    int offset = positions[bit / 8];
                    probe[offset] = (byte)(1 << (bit % 8));
                    influence[bit] = BluRayEdc.Compute(probe);
                    probe[offset] = 0;
                }
                if (TryInvert(influence, out uint[] inverse)) fixer = new EdcFixer(positions, inverse);
            }
            fixers[sector] = fixer ?? throw new InvalidOperationException($"No EDC correction bytes for sector {sector}.");
        }
        return fixers;
    }

    private static bool TryInvert(uint[] influence, out uint[] inverse)
    {
        // Basis vectors for CRC deltas, each with the input bits that create it.
        var basis = new uint[32];
        var bits = new uint[32];
        inverse = new uint[32];
        for (int i = 0; i < influence.Length; i++)
        {
            uint remaining = influence[i];
            uint input = 1u << i;
            while (remaining != 0)
            {
                int pivot = BitOperations.Log2(remaining);
                if (basis[pivot] == 0)
                {
                    basis[pivot] = remaining;
                    bits[pivot] = input;
                    break;
                }
                remaining ^= basis[pivot];
                input ^= bits[pivot];
            }
            if (remaining == 0) return false;
        }
        for (int i = 0; i < inverse.Length; i++)
        {
            uint remaining = 1u << i;
            while (remaining != 0)
            {
                int pivot = BitOperations.Log2(remaining);
                remaining ^= basis[pivot];
                inverse[i] ^= bits[pivot];
            }
        }
        return true;
    }

    private sealed record EdcFixer(int[] Positions, uint[] Inverse)
    {
        public void Apply(Span<byte> user, uint delta)
        {
            uint correction = 0;
            while (delta != 0)
            {
                correction ^= Inverse[BitOperations.TrailingZeroCount(delta)];
                delta &= delta - 1;
            }
            for (int b = 0; b < Positions.Length; b++)
                user[Positions[b]] ^= (byte)(correction >> (8 * b));
        }
    }
}
