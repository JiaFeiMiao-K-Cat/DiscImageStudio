using System.Collections.Concurrent;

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
    private static readonly byte[][] Templates = BuildTemplates();

    /// <summary>Builds one frame of LDC data around the three known interleaved BIS bytes.</summary>
    internal static void CopyFrame(BluRayDiffractionPattern pattern, int variant, ReadOnlySpan<byte> bis, Span<byte> ldc,
        int? initialDigitalSum = null, byte initialLevel = 0, byte previousModulationBit = 0)
    {
        int index = TemplateIndex(pattern, variant);
        if (bis.Length != BisBytes)
            throw new ArgumentException("Supply the three interleaved BIS bytes for this frame.", nameof(bis));
        Templates[index].CopyTo(ldc);

        double period = BluRayDiffractionArtwork.PeriodChannelBits(pattern);
        for (int i = 0; i < BisBytes; i++)
        {
            ulong blockWord = GetBisWord(index, period, i, bis[i]);
            WriteBlock(ldc, BisBlocks[i], blockWord);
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
                if (block > 0 && state == BluRayDiffractionTrellis.CanonicalStart(block)
                    && (pattern != BluRayDiffractionPattern.Red || IsRedSequenceBoundary(block))) break;
                int slot = Array.IndexOf(BisBlocks, block);
                var key = new BridgeKey(index, period, block, state, slot, slot < 0 ? (byte)0 : bis[slot]);
                BluRayDiffractionTrellis.Result solved = Bridge.GetOrAdd(key, static key =>
                    BluRayDiffractionTrellis.Solve(key.Period, PhaseFor(key.Template, key.Block), key.Block,
                        key.BisSlot < 0 ? -1 : BisOffsets[key.BisSlot], key.BisValue, key.Start));
                WriteBlock(ldc, block, solved.Word);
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
            var ldc = new byte[BluRayEccEncoder.EccBytesPerFrame - BisBytes];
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
                WriteBlock(ldc, block, word);
            }
            if (pattern == BluRayDiffractionPattern.Red)
                OptimizeRedSequences(template, period, ldc);
            result[template] = ldc;
        }
        return result;
    }

    private static void OptimizeRedSequences(int template, double period, Span<byte> ldc)
    {
        // Anchor each span around the sync and each BIS block and its lookahead.
        // The variable bytes can still use their existing cache for the actual PSN.
        Span<double> phases = stackalloc double[BluRayRecordingFrameEncoder.DcControlBitsPerFrame];
        Span<ulong> words = stackalloc ulong[phases.Length];
        foreach (var (first, count) in RedSequences)
        {
            for (int i = 0; i < count; i++)
                phases[i] = PhaseFor(template, first + i);
            if (!BluRayDiffractionTrellis.TrySolveSequence(period, first, phases[..count], words[..count]))
                continue;
            for (int i = 0; i < count; i++)
                WriteBlock(ldc, first + i, words[i]);
        }
    }

    private static void WriteBlock(Span<byte> ldc, int block, ulong word)
    {
        const int initialDataBits = BluRayDiffractionTrellis.SyncBlockInputBits - 1;
        const int dataBitsPerBlock = BluRayDiffractionTrellis.InputBits - 1;
        int bitOffset = block == 0 ? 0 : initialDataBits + (block - 1) * dataBitsPerBlock;
        int remaining = block == 0 ? initialDataBits : dataBitsPerBlock;
        ulong data = word >> 1; // The writer supplies the low DC bit.
        while (remaining > 0)
        {
            int eccByte = bitOffset / 8;
            int start = bitOffset % 8;
            int take = Math.Min(remaining, 8 - start);
            if (eccByte % 39 != 38)
            {
                int shift = 8 - start - take;
                int mask = ((1 << take) - 1) << shift;
                int index = eccByte - eccByte / 39;
                int bits = (int)(data >> (remaining - take)) << shift;
                ldc[index] = (byte)((ldc[index] & ~mask) | (bits & mask));
            }
            bitOffset += take;
            remaining -= take;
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
