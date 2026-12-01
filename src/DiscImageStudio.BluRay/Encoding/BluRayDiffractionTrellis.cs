using System.Buffers;
using System.Numerics;

namespace DiscImageStudio.BluRay.Encoding;

/// <summary>Searches legal 17PP words for one DC block with optional fixed BIS bits.</summary>
internal static class BluRayDiffractionTrellis
{
    internal const int ChannelBitsPerBlock = 69;
    internal const int SyncBits = 30;
    internal const int SyncBlockInputBits = 26;
    internal const int InputBits = 46;
    private const int RegularCap = 13;
    private const int ContextStates = 6;
    private const int FlagsPerRds = 4 * ContextStates;
    private const int EndMargin = 3;
    private const int SequenceStates = 2 * (2 * RegularCap + 1);

    private enum Context : byte
    {
        None,
        Pair11,
        Pair1101,
        Pair110111,
        Require010,
        RequireNonzeroPair,
    }

    // 17PP table entries track the two context-bytes of the parser: the preceding
    // modulation bit and the lookahead flags for longer zero words and RMTR.
    private static readonly Word[] Words =
    [
        new(0b01, 2, 0b010),
        new(0b10, 2, 0b001),
        new(0b11, 2, 0b101, previous: 0),
        new(0b11, 2, 0b000, previous: 1),
        new(0b0001, 4, 0b000100),
        new(0b0010, 4, 0b010000),
        new(0b0011, 4, 0b010100),
        new(0b000000, 6, 0b010100000, after: Context.RequireNonzeroPair),
        new(0b000001, 6, 0b010100100),
        new(0b000010, 6, 0b000100000, after: Context.RequireNonzeroPair),
        new(0b000011, 6, 0b000100100),
        new(0b00000000, 8, 0b010100100100),
        new(0b00001000, 8, 0b000100100100),
        new(0b110111, 6, 0b001000000, after: Context.Require010),
    ];

    // Both alternatives end in a zero channel bit and reach the next input
    // block on a word boundary. For the longer pairs, the second alternative
    // decodes as a six-bit word followed by the 01 pair.
    private static readonly (Word Zero, Word One)[] ClosingPairs =
    [
        (new(0b0010, 4, 0b010000), new(0b0011, 4, 0b010100)),
        (new(0b00000000, 8, 0b010100100100), new(0b00000001, 8, 0b010100000010)),
        (new(0b00001000, 8, 0b000100100100), new(0b00001001, 8, 0b000100000010)),
    ];

    internal readonly record struct State(int DigitalSum, int Level, byte Previous);
    internal readonly record struct Result(ulong Word, State End);

    internal static State CanonicalStart(int block) => (block & 1) == 0 ? new(-6, 1, 0) : new(5, -1, 0);

    internal static Result Solve(double period, double phase, int block, int bisOffset = -1,
        byte bis = 0, State? startingState = null)
    {
        int sync = block == 0 ? SyncBits : 0;
        int wordBits = block == 0 ? SyncBlockInputBits : InputBits;
        State start = startingState ?? CanonicalStart(block);
        State canonicalEnd = CanonicalStart(block + 1);
        Span<float> weights = stackalloc float[ChannelBitsPerBlock - sync];
        FillWeights(period, phase, block, sync, weights);

        int shift = bisOffset < 0 ? 0 : wordBits - bisOffset - 8;
        ulong fixedMask = bisOffset < 0 ? 0 : 0xffUL << shift;
        ulong fixedValue = (ulong)bis << shift;
        int minRds = (block & 1) == 0 ? -8 : -RegularCap;
        int maxRds = (block & 1) == 0 ? RegularCap : 7;
        if (Search(wordBits, weights, fixedMask, fixedValue, start, canonicalEnd, minRds, maxRds,
            allowInitialContext: block != 0 || startingState.HasValue, requireMirror: true) is Result preferred)
            return preferred;

        // A fixed byte or an unusual incoming state can prevent the normal
        // corridor. Widen the search while keeping every fixed bit and parser
        // rule. Choose the reachable endpoint closest to the canonical state.
        minRds = Math.Min(-23, start.DigitalSum - 2);
        maxRds = Math.Max(23, start.DigitalSum + 2);
        if (Search(wordBits, weights, fixedMask, fixedValue, start, canonicalEnd, minRds, maxRds,
            allowInitialContext: block != 0 || startingState.HasValue, requireMirror: false) is Result recovery)
            return recovery;
        throw new InvalidOperationException("No 17PP diffraction block respects the fixed data bits.");
    }

    /// <summary>Optimizes a span without BIS while retaining the normal endpoint at both boundaries.</summary>
    internal static bool TrySolveSequence(double period, int firstBlock, ReadOnlySpan<double> phases, Span<ulong> words)
    {
        Span<SequenceStep> history = stackalloc SequenceStep[(phases.Length + 1) * SequenceStates];
        history.Clear();
        Span<Transition> transfers = stackalloc Transition[SequenceStates];
        Span<float> weights = stackalloc float[ChannelBitsPerBlock];
        history[SequenceIndex(CanonicalStart(firstBlock))] = new(0, 0, 0, true);

        for (int offset = 0; offset < phases.Length; offset++)
        {
            int block = firstBlock + offset;
            FillWeights(period, phases[offset], block, 0, weights);
            var end = CanonicalStart(block + 1);
            int minRds = (block & 1) == 0 ? -8 : -RegularCap;
            int maxRds = (block & 1) == 0 ? RegularCap : 7;
            Span<SequenceStep> current = history.Slice(offset * SequenceStates, SequenceStates);
            Span<SequenceStep> next = history.Slice((offset + 1) * SequenceStates, SequenceStates);
            for (int index = 0; index < current.Length; index++)
            {
                SequenceStep previous = current[index];
                if (!previous.Valid) continue;
                var start = new State(index / 2 - RegularCap, (index & 1) == 0 ? -1 : 1, 0);
                transfers.Clear();
                Search(InputBits, weights, 0, 0, start, end, minRds, maxRds,
                    allowInitialContext: true, requireMirror: true, transfers);
                for (int dest = 0; dest < transfers.Length; dest++)
                {
                    Transition move = transfers[dest];
                    if (!move.Valid) continue;
                    ref SequenceStep candidate = ref next[dest];
                    float score = previous.Score + move.Score;
                    if (!candidate.Valid || score > candidate.Score)
                        candidate = new(move.Word, score, index, true);
                }
            }
        }

        int finish = SequenceIndex(CanonicalStart(firstBlock + phases.Length));
        if (!history[phases.Length * SequenceStates + finish].Valid)
            return false;
        for (int offset = phases.Length - 1; offset >= 0; offset--)
        {
            SequenceStep step = history[(offset + 1) * SequenceStates + finish];
            words[offset] = step.Word;
            finish = step.Previous;
        }
        return true;
    }

    private static void FillWeights(double period, double phase, int block, int sync, Span<float> weights)
    {
        for (int bit = 0; bit < weights.Length; bit++)
            weights[bit] = (float)Math.Cos(Math.Tau * ((block * ChannelBitsPerBlock + sync + bit) / period + phase));
    }

    private static int SequenceIndex(State state) => 2 * (state.DigitalSum + RegularCap) + (state.Level > 0 ? 1 : 0);

    private static Result? Search(int wordBits, ReadOnlySpan<float> weights, ulong fixedMask, ulong fixedValue,
        State start, State canonicalEnd, int minRds, int maxRds, bool allowInitialContext, bool requireMirror,
        Span<Transition> transfers = default)
    {
        if (start.DigitalSum < minRds || start.DigitalSum > maxRds)
            return null;
        int pairCount = wordBits / 2;
        int layerSize = (maxRds - minRds + 1) * FlagsPerRds;
        int used = pairCount * layerSize;
        Path[] buffer = ArrayPool<Path>.Shared.Rent(used);
        Span<Path> paths = buffer.AsSpan(0, used);
        paths.Clear();
        try
        {
            Span<uint> options = stackalloc uint[pairCount];
            Span<float> gains = stackalloc float[pairCount * Words.Length];
            for (int pair = 0; pair < pairCount - 2; pair++)
            {
                uint valid = 0;
                for (int i = 0; i < Words.Length; i++)
                {
                    Word word = Words[i];
                    if (pair + word.InputPairs > pairCount - 2 || !Fits(pair, word, wordBits, fixedMask, fixedValue))
                        continue;
                    valid |= 1u << i;
                    gains[pair * Words.Length + i] = word.Projection(weights[(3 * pair)..]);
                }
                options[pair] = valid;
            }

            paths[Index(start.DigitalSum - minRds, start.Level, start.Previous, Context.None)] = new Path(1, 0);
            for (int pair = 0; pair < pairCount - 2; pair++)
            {
                if (options[pair] == 0) continue;
                int layerStart = pair * layerSize;
                for (int i = 0; i < layerSize; i++)
                {
                    Path path = paths[layerStart + i];
                    if (path.Bits == 0) continue;
                    Decode(i, minRds, out int rds, out int level, out int previous, out Context context);
                    uint available = options[pair];
                    while (available != 0)
                    {
                        int id = BitOperations.TrailingZeroCount(available);
                        available &= available - 1;
                        Word word = Words[id];
                        if (!word.Accepts(context, previous, pair != 0 || allowInitialContext)
                            || !word.InRange(rds, level, minRds, maxRds))
                            continue;
                        int nextIndex = (pair + word.InputPairs) * layerSize
                            + Index(rds + level * word.DigitalSum - minRds, level * word.FinalLevel,
                                word.LastBit, word.NextContext(context));
                        float gain = path.Score + level * gains[pair * Words.Length + id];
                        ref Path next = ref paths[nextIndex];
                        if (next.Bits == 0 || gain > next.Score)
                            next = new Path((path.Bits << (word.InputPairs * 2)) | word.Data, gain);
                    }
                }
            }

            ulong best = 0;
            State end = default;
            int bestDeviation = int.MaxValue;
            float bestScore = float.NegativeInfinity;
            int endSign = Math.Sign(canonicalEnd.DigitalSum);
            foreach ((Word zero, Word one) in ClosingPairs)
            {
                int pair = pairCount - zero.InputPairs;
                int layerStart = pair * layerSize;
                if (!Fits(pair, zero, wordBits, fixedMask, fixedValue)) continue;
                float zeroGain = zero.Projection(weights[(3 * pair)..]);
                float oneGain = one.Projection(weights[(3 * pair)..]);
                for (int i = 0; i < layerSize; i++)
                {
                    Path path = paths[layerStart + i];
                    if (path.Bits == 0) continue;
                    Decode(i, minRds, out int rds, out int level, out int previous, out Context context);
                    if (!zero.Accepts(context, previous, true) || !one.Accepts(context, previous, true)) continue;
                    int endZero = rds + level * zero.DigitalSum;
                    int endOne = rds + level * one.DigitalSum;
                    if (requireMirror && (endSign * (endZero + endOne) < 2 * EndMargin
                        || endSign * endZero < 0 || endSign * endOne < 0
                        || endSign * (rds + level * zero.BeforeLastTriple) < 0
                        || endSign * (rds + level * one.BeforeLastTriple) < 0))
                        continue;

                    for (int dc = 0; dc < 2; dc++)
                    {
                        Word word = dc == 0 ? zero : one;
                        if (!word.InRange(rds, level, minRds, maxRds)) continue;
                        int nextRds = dc == 0 ? endZero : endOne;
                        int nextLevel = level * word.FinalLevel;
                        var next = new State(nextRds, nextLevel, word.LastBit);
                        float score = path.Score + level * (dc == 0 ? zeroGain : oneGain);
                        ulong bits = (path.Bits << (2 * word.InputPairs)) | word.Data;
                        if (!transfers.IsEmpty)
                        {
                            // Both closing alternatives have the same parser context and
                            // opposite polarity. The mirror signs alternate, so at the
                            // following endpoint the intended branch wins for either
                            // provisional value of that block's DC bit.
                            ref Transition transfer = ref transfers[SequenceIndex(next)];
                            if (!transfer.Valid || score > transfer.Score)
                                transfer = new(bits ^ (1UL << wordBits), score, true);
                            continue;
                        }
                        int deviation = Math.Abs(nextRds - canonicalEnd.DigitalSum)
                            + (nextLevel == canonicalEnd.Level ? 0 : 2);
                        if ((requireMirror && deviation != 0) || deviation > bestDeviation) continue;
                        if (deviation == bestDeviation && score <= bestScore) continue;
                        best = bits;
                        end = next;
                        bestDeviation = deviation;
                        bestScore = score;
                    }
                }
            }
            return best == 0 ? null : new Result(best ^ (1UL << wordBits), end);
        }
        finally
        {
            ArrayPool<Path>.Shared.Return(buffer);
        }
    }

    private static bool Fits(int pair, Word word, int wordBits, ulong fixedMask, ulong fixedValue)
    {
        int width = 2 * word.InputPairs;
        int shift = wordBits - 2 * pair - width;
        ulong overlap = fixedMask & (((1UL << width) - 1) << shift);
        return ((((ulong)word.Data << shift) ^ fixedValue) & overlap) == 0;
    }

    private static int Index(int rdsIndex, int level, int previous, Context context)
        => ((rdsIndex * 2 + (level > 0 ? 1 : 0)) * 2 + previous) * ContextStates + (int)context;

    private static void Decode(int index, int minRds, out int rds, out int level, out int previous, out Context context)
    {
        int packed = index / ContextStates;
        context = (Context)(index - packed * ContextStates);
        previous = packed & 1;
        level = (packed & 2) == 0 ? -1 : 1;
        rds = (packed >> 2) + minRds;
    }

    private readonly record struct Path(ulong Bits, float Score);
    private readonly record struct Transition(ulong Word, float Score, bool Valid);
    private readonly record struct SequenceStep(ulong Word, float Score, int Previous, bool Valid);

    private readonly struct Word
    {
        private readonly int _channelLength;
        private readonly int _positiveLevels;
        private readonly int _min;
        private readonly int _max;
        private readonly int _previous;
        private readonly Context _after;
        private readonly bool _starts010;
        private readonly bool _starts00;

        internal Word(byte data, int inputLength, int channel, int previous = -1, Context after = Context.None)
        {
            Data = data;
            InputPairs = inputLength / 2;
            _channelLength = InputPairs * 3;
            _previous = previous;
            _after = after;
            _starts010 = (channel >> (_channelLength - 3)) == 0b010;
            _starts00 = (data >> (inputLength - 2)) == 0;
            LastBit = (byte)(channel & 1);
            int level = 1, rds = 0, min = 0, max = 0, mask = 0, before = 0;
            for (int bit = 0; bit < _channelLength; bit++)
            {
                if (bit == _channelLength - 3) before = rds;
                if ((channel >> (_channelLength - 1 - bit) & 1) != 0) level = -level;
                rds += level;
                min = Math.Min(rds, min);
                max = Math.Max(rds, max);
                if (level > 0) mask |= 1 << bit;
            }
            DigitalSum = rds;
            BeforeLastTriple = before;
            FinalLevel = level;
            _min = min;
            _max = max;
            _positiveLevels = mask;
        }

        internal byte Data { get; }
        internal int InputPairs { get; }
        internal byte LastBit { get; }
        internal int DigitalSum { get; }
        internal int BeforeLastTriple { get; }
        internal int FinalLevel { get; }

        internal bool Accepts(Context incoming, int previous, bool allowContextual)
            => (_previous < 0 || (allowContextual && previous == _previous)) && (incoming switch
            {
                Context.Require010 => _starts010,
                Context.RequireNonzeroPair => !_starts00,
                Context.Pair110111 => !_starts010,
                Context.Pair1101 => _after != Context.Require010,
                _ => true,
            });

        internal Context NextContext(Context incoming)
            => InputPairs != 1 ? _after
                : Data == 0b11 ? (incoming == Context.Pair1101 ? Context.Pair110111 : Context.Pair11)
                : Data == 0b01 && incoming is Context.Pair11 or Context.Pair110111 ? Context.Pair1101
                : Context.None;

        internal bool InRange(int rds, int level, int min, int max)
            => level > 0 ? rds + _min >= min && rds + _max <= max
                : rds - _max >= min && rds - _min <= max;

        internal float Projection(ReadOnlySpan<float> weights)
        {
            float result = 0;
            for (int i = 0; i < _channelLength; i++)
                result += (_positiveLevels & (1 << i)) != 0 ? weights[i] : -weights[i];
            return result;
        }
    }
}
