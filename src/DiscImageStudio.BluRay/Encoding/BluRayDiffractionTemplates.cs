using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace DiscImageStudio.BluRay.Encoding;

/// <summary>Reusable per-pattern templates with cached solutions for the actual BIS and entry state.</summary>
internal static class BluRayDiffractionTemplates
{
    internal const int VariantCount = 8;
    internal const int PhaseGroupBlocks = 4;
    private const int YellowTemplate = 3 * VariantCount;
    private const int TemplateCount = YellowTemplate + VariantCount + 1;
    private const int BisBytes = 3;
    private const int PossibilitiesPerBisByte = 256;
    private static readonly int[] BisBlocks = [7, 14, 21];
    private static readonly int[] BisOffsets = [9, 6, 3];
    private static readonly (int First, int Count)[] RedSequences = [(1, 6), (9, 5), (16, 5), (23, 4)];
    private static readonly long[] SolvedBis = new long[TemplateCount * BisBytes * PossibilitiesPerBisByte];
    private static readonly ConcurrentDictionary<BridgeKey, BluRayDiffractionTrellis.Result> Bridge = new();
    private static readonly ulong[][] BlockWords = new ulong[TemplateCount][];
    private static readonly ulong[][] OptimizedRed = new ulong[VariantCount][];
    private const int LdcBytes = BluRayEccEncoder.EccBytesPerFrame - BisBytes;
    private static readonly LdcBlock[] Blocks = BuildLdcBlocks();
    private static readonly byte[][] Templates = BuildTemplates();

    /// <summary>Builds one frame of LDC data around the three known interleaved BIS bytes.</summary>
    internal static void CopyFrame(BluRayDiffractionPattern pattern, int variant, ReadOnlySpan<byte> bis, Span<byte> ldc,
        int? initialDigitalSum = null, byte initialLevel = 0, byte previousModulationBit = 0)
        => CopyFrame([pattern], variant, bis, ldc, initialDigitalSum, initialLevel, previousModulationBit);

    internal static void CopyFrame(ReadOnlySpan<BluRayDiffractionPattern> patterns, int variant, ReadOnlySpan<byte> bis,
        Span<byte> ldc, int? initialDigitalSum = null, byte initialLevel = 0, byte previousModulationBit = 0)
    {
        if (patterns.Length is not (1 or BluRayRecordingFrameEncoder.DcControlBitsPerFrame))
            throw new ArgumentException("Supply one pattern per frame or per DC block.", nameof(patterns));
        if (bis.Length != BisBytes)
            throw new ArgumentException("Supply the three interleaved BIS bytes for this frame.", nameof(bis));

        ReadOnlySpan<byte> colors = MemoryMarshal.AsBytes(patterns);
        bool mixed = colors.ContainsAnyExcept((byte)patterns[0]);
        int jointRed = 0;
        if (!mixed)
        {
            int index = TemplateIndex(patterns[0], variant);
            if (patterns[0] == BluRayDiffractionPattern.Red) jointRed = -1;
            Templates[index].CopyTo(ldc);
            double period = BluRayDiffractionArtwork.PeriodChannelBits(patterns[0]);
            for (int i = 0; i < BisBytes; i++)
                Blocks[BisBlocks[i]].WriteWord(ldc, GetBisWord(index, period, i, bis[i]));
        }
        else
        {
            // A jointly solved red sequence is valid only as a whole. Use
            // independent words wherever an edge cuts through a sequence.
            if (colors.Contains((byte)BluRayDiffractionPattern.Red))
                foreach (var (first, count) in RedSequences)
                    if (!colors.Slice(first, count).ContainsAnyExcept((byte)BluRayDiffractionPattern.Red))
                        jointRed |= ((1 << count) - 1) << first;

            int slot = 0;
            for (int block = 0; block < patterns.Length; block++)
            {
                int index = TemplateIndex(patterns[block], variant);
                ulong word = (jointRed & (1 << block)) != 0 ? OptimizedRed[variant][block] : BlockWords[index][block];
                if (slot < BisBytes && block == BisBlocks[slot])
                {
                    word = GetBisWord(index, BluRayDiffractionArtwork.PeriodChannelBits(patterns[block]), slot, bis[slot]);
                    slot++;
                }
                Blocks[block].WriteWord(ldc, word);
            }
        }

        if (initialDigitalSum.HasValue)
        {
            // A global NRZI polarity inversion leaves the power spectrum and
            // the drive's absolute-DSV comparisons unchanged. Start at +1 in
            // the trellis and transform the incoming running sum accordingly.
            int normalizedSum = initialLevel == 0 ? -initialDigitalSum.Value : initialDigitalSum.Value;
            var state = new BluRayDiffractionTrellis.State(normalizedSum, 1, previousModulationBit);
            for (int block = 0; block < BluRayRecordingFrameEncoder.DcControlBitsPerFrame; block++)
            {
                BluRayDiffractionPattern pattern = mixed ? patterns[block] : patterns[0];
                if (block > 0 && state == BluRayDiffractionTrellis.CanonicalStart(block)
                    && ((jointRed & (1 << block)) == 0 || IsRedSequenceBoundary(block))) break;
                int slot = Array.IndexOf(BisBlocks, block);
                var key = new BridgeKey(TemplateIndex(pattern, variant), BluRayDiffractionArtwork.PeriodChannelBits(pattern),
                    block, state, slot, slot < 0 ? (byte)0 : bis[slot]);
                BluRayDiffractionTrellis.Result solved = Bridge.GetOrAdd(key, static key =>
                    BluRayDiffractionTrellis.Solve(key.Period, PhaseFor(key.Template, key.Block), key.Block,
                        key.BisSlot < 0 ? -1 : BisOffsets[key.BisSlot], key.BisValue, key.Start));
                Blocks[block].WriteWord(ldc, solved.Word);
                state = solved.End;
            }
        }
    }

    public static int Variant(uint cluster, int frame)
        => (int)(Hash(unchecked(cluster * 0x9e3779b9u + (uint)frame)) & (VariantCount - 1));

    internal static double GratingPhase(int variant, int group, bool decorrelateGroups = false)
    {
        // Distinct strides for the red groups make their phase cross terms
        // sum to zero across the template bank. Each group remains balanced.
        uint seed = Hash(1 + (uint)group * 31);
        uint stride = decorrelateGroups ? 1 + (uint)group : ((seed >> 3) & (VariantCount - 2)) | 1;
        uint bin = ((uint)variant * stride + (seed >> 6)) & (VariantCount - 1);
        return seed / 4294967296.0 + (double)bin / VariantCount;
    }

    private static double PhaseFor(int template, int block)
        => template == TemplateCount - 1 ? 0
            : GratingPhase(template % VariantCount, block / PhaseGroupBlocks, decorrelateGroups: template < VariantCount);

    private static bool IsRedSequenceBoundary(int block)
    {
        foreach (var (first, count) in RedSequences)
            if (block > first && block < first + count) return false;
        return true;
    }

    private static int TemplateIndex(BluRayDiffractionPattern pattern, int variant)
    {
        if ((uint)pattern > (uint)BluRayDiffractionPattern.Yellow)
            throw new ArgumentOutOfRangeException(nameof(pattern));
        return pattern switch
        {
            BluRayDiffractionPattern.Dark => TemplateCount - 1,
            BluRayDiffractionPattern.Yellow => YellowTemplate + variant,
            _ => (int)pattern * VariantCount + variant,
        };
    }

    private static ulong GetBisWord(int template, double period, int bisSlot, byte value)
    {
        int index = (template * BisBytes + bisSlot) * PossibilitiesPerBisByte + value;
        long cached = Volatile.Read(ref SolvedBis[index]);
        if (cached != 0) return (ulong)(cached - 1);

        int block = BisBlocks[bisSlot];
        var solved = BluRayDiffractionTrellis.Solve(period, PhaseFor(template, block), block, BisOffsets[bisSlot], value);
        Interlocked.CompareExchange(ref SolvedBis[index], (long)solved.Word + 1, 0);
        return solved.Word;
    }

    private static byte[][] BuildTemplates()
    {
        var result = new byte[TemplateCount][];
        for (int template = 0; template < result.Length; template++)
        {
            BluRayDiffractionPattern pattern = template switch
            {
                TemplateCount - 1 => BluRayDiffractionPattern.Dark,
                >= YellowTemplate => BluRayDiffractionPattern.Yellow,
                _ => (BluRayDiffractionPattern)(template / VariantCount),
            };
            double period = BluRayDiffractionArtwork.PeriodChannelBits(pattern);
            var ldc = new byte[LdcBytes];
            var words = new ulong[BluRayRecordingFrameEncoder.DcControlBitsPerFrame];
            for (int block = 0; block < BluRayRecordingFrameEncoder.DcControlBitsPerFrame; block++)
            {
                int slot = Array.IndexOf(BisBlocks, block);
                ulong word;
                if (slot >= 0)
                    word = GetBisWord(template, period, slot, 0);
                else if (pattern == BluRayDiffractionPattern.Dark && period == 6
                    && Array.IndexOf(BisBlocks, block - 1) < 0)
                {
                    // 10 repeatedly modulates to 001, targeting balanced 3T
                    // runs. At the end of the frame, 01 shifts the transitions
                    // before the next sync. CopyFrame still solves the actual
                    // cluster entry state and the blocks carrying BIS.
                    int bits = block == 0 ? BluRayDiffractionTrellis.SyncBlockInputBits : BluRayDiffractionTrellis.InputBits;
                    ulong repeats01 = ((1UL << bits) - 1) / 3;
                    word = block == BluRayRecordingFrameEncoder.DcControlBitsPerFrame - 1 ? repeats01 : 2 * repeats01;
                }
                else
                    word = BluRayDiffractionTrellis.Solve(period, PhaseFor(template, block), block).Word;
                words[block] = word;
                Blocks[block].WriteWord(ldc, word);
            }
            BlockWords[template] = words;
            if (pattern == BluRayDiffractionPattern.Red)
            {
                OptimizedRed[template] = (ulong[])words.Clone();
                OptimizeRedSequences(template, period, ldc, OptimizedRed[template]);
            }
            result[template] = ldc;
        }
        return result;
    }

    private static void OptimizeRedSequences(int template, double period, Span<byte> ldc, Span<ulong> optimized)
    {
        // Anchor each span around the sync and each BIS block and its lookahead.
        // The variable bytes can still use their existing cache for the actual PSN.
        Span<double> phases = stackalloc double[BluRayRecordingFrameEncoder.DcControlBitsPerFrame];
        foreach (var (first, count) in RedSequences)
        {
            for (int i = 0; i < count; i++)
                phases[i] = PhaseFor(template, first + i);
            Span<ulong> words = optimized.Slice(first, count);
            if (!BluRayDiffractionTrellis.TrySolveSequence(period, first, phases[..count], words))
                continue;
            for (int i = 0; i < count; i++)
                Blocks[first + i].WriteWord(ldc, words[i]);
        }
    }

    private static LdcBlock[] BuildLdcBlocks()
    {
        const int initialDataBits = BluRayDiffractionTrellis.SyncBlockInputBits - 1;
        const int dataBitsPerBlock = BluRayDiffractionTrellis.InputBits - 1;
        var result = new LdcBlock[BluRayRecordingFrameEncoder.DcControlBitsPerFrame];
        for (int block = 0; block < result.Length; block++)
        {
            int bitOffset = block == 0 ? 0 : initialDataBits + (block - 1) * dataBitsPerBlock;
            int bits = block == 0 ? initialDataBits : dataBitsPerBlock;
            int eccByte = bitOffset / 8;
            int ldcByte = eccByte - eccByte / 39;
            int start = Math.Min(ldcByte, LdcBytes - sizeof(ulong));
            int slot = Array.IndexOf(BisBlocks, block);
            int suffix = slot < 0 ? -1 : bits - BisOffsets[slot] - 8;
            if (slot >= 0) bits -= 8;

            // Shift the window left at the last block to keep every access in the LDC row.
            int shift = 64 - (ldcByte - start) * 8 - bitOffset % 8 - bits;
            result[block] = new(start, shift, ((1UL << bits) - 1) << shift, suffix);
        }
        return result;
    }

    private readonly record struct LdcBlock(int Start, int Shift, ulong Mask, int BisSuffixBits)
    {
        internal void WriteWord(Span<byte> ldc, ulong word)
        {
            ulong data = word >> 1; // The recording writer supplies the low DC bit.
            if (BisSuffixBits >= 0)
            {
                // Remove the fixed BIS byte before merging the surrounding LDC bits.
                ulong suffix = data & ((1UL << BisSuffixBits) - 1);
                data = ((data >> (BisSuffixBits + 8)) << BisSuffixBits) | suffix;
            }
            ulong patch = (data << Shift) & Mask;
            Span<byte> window = ldc[Start..];
            ulong existing = BinaryPrimitives.ReadUInt64BigEndian(window);
            BinaryPrimitives.WriteUInt64BigEndian(window, (existing & ~Mask) | patch);
        }
    }

    private static uint Hash(uint value)
    {
        unchecked
        {
            value = (value ^ (value >> 16)) * 0x7feb352d;
            value = (value ^ (value >> 15)) * 0x846ca68b;
            return value ^ (value >> 16);
        }
    }

    private readonly record struct BridgeKey(int Template, double Period, int Block, BluRayDiffractionTrellis.State Start,
        int BisSlot, byte BisValue);
}
