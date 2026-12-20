using System.Runtime.CompilerServices;

namespace DiscImageStudio.BluRay.Encoding;

internal static partial class BluRayDiffractionChannel
{
    private static class ScoredRunTable
    {
        internal static readonly ulong[] Entries = Create();

        private static ulong[] Create()
        {
            var entries = new ulong[Runs.Length];
            for (int id = 0; id < Runs.Length; id++)
            {
                uint run = Runs[id];
                ulong entry = run;
                int pairs = (int)(run & 7), key = id & WindowMask;
                int position = 0, previous = id >> Lookahead, level = 0, sum = 0;
                // BuildRuns proved these entire words unchanged for every suffix.
                // Zero extension therefore gives their exact modulation prefixes.
                while (position < pairs)
                {
                    int wordKey = (key << (2 * position)) & WindowMask;
                    uint word = Words[previous * ContextStride + WindowSize + wordKey];
                    previous = (int)(word >> 5 & 1);
                    for (int bit = WordChannelLength(word) - 1; bit >= 0; bit--)
                    {
                        level ^= (int)(word >> (12 + bit)) & 1;
                        sum += 2 * level - 1;
                        if (bit % 3 == 0)
                        {
                            entry |= (ulong)(sum + SumBias) << (16 + 6 * position);
                            position++;
                        }
                    }
                }
                if (position != pairs || sum + SumBias != (run >> 6 & 63) || level != (run >> 3 & 1))
                    throw new InvalidOperationException("Inconsistent 17PP prefix table.");
                entries[id] = entry;
            }
            return entries;
        }
    }

    private static int Score(Cursor cursor, ReadOnlySpan<ushort> keys, int endpoint,
        bool final, int following, int followingTerminated, out Cursor continuation)
    {
        // Both scores that reach the frame end retain the existing termination
        // rules, partial final keys and next-frame lookahead.
        if (endpoint >= FrameBits - SyncBits)
            return ScoreByWords(cursor, keys, endpoint, final, following, followingTerminated, out continuation);
        continuation = cursor;
        return Math.Abs(ScoreSuffix(ref continuation, keys, endpoint / 3));
    }

    private static void ChooseControl(ref Cursor cursor, ReadOnlySpan<ushort> keys, int controlPair)
    {
        var zero = cursor;
        var one = cursor;
        while (zero.Pair <= controlPair)
            zero.Advance(NextRun(in zero, keys));
        while (one.Pair <= controlPair)
        {
            int flipped = 1 << (Lookahead - 2 - 2 * (controlPair - one.Pair));
            one.Advance(Runs[one.Previous * WindowSize + (keys[one.Pair] ^ flipped)]);
        }

        // The score includes the control's own pair and one provisional 46-bit block.
        int endPair = controlPair + 1 + BluRayDiffractionTrellis.InputBits / 2;
        int checkpoint = endPair - LookaheadPairs;
        // A codeword boundary can differ between the two parses, even when
        // the DC bit has left the lookahead. Align them only at a proven
        // common transition; otherwise score both continuations exactly.
        while (zero.Pair < checkpoint && one.Pair < checkpoint)
        {
            if (zero.Pair == one.Pair)
            {
                if (zero.Previous == one.Previous || NextRun(in zero, keys) == NextRun(in one, keys))
                {
                    int polarity = zero.Level ^ one.Level;
                    int sign = 1 - 2 * polarity;
                    int offset = one.Sum - sign * zero.Sum;
                    int scoreZero = ScoreSuffix(ref zero, keys, endPair);
                    if (Math.Abs(offset + sign * scoreZero) < Math.Abs(scoreZero))
                    {
                        zero.Sum = offset + sign * zero.Sum;
                        zero.Level ^= polarity;
                    }
                    cursor = zero;
                    return;
                }
                zero.Advance(NextRun(in zero, keys));
                one.Advance(NextRun(in one, keys));
            }
            else if (zero.Pair < one.Pair)
                zero.Advance(NextWord(in zero, keys));
            else
                one.Advance(NextWord(in one, keys));
        }
        int zeroSum = ScoreSuffix(ref zero, keys, endPair);
        if (Math.Abs(zeroSum) <= 1)
        {
            // The endpoints contain the same number of levels, so parity
            // forbids a strictly smaller absolute one score here.
            cursor = zero;
            return;
        }
        int oneSum = ScoreSuffix(ref one, keys, endPair);
        cursor = Math.Abs(oneSum) < Math.Abs(zeroSum) ? one : zero;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ScoreSuffix(ref Cursor checkpoint, ReadOnlySpan<ushort> keys, int endPair)
    {
        while (checkpoint.Pair < endPair - LookaheadPairs)
            checkpoint.Advance(NextRun(in checkpoint, keys));
        var tail = checkpoint;
        while (true)
        {
            int remaining = endPair - tail.Pair;
            ulong entry = ScoredRunTable.Entries[tail.Previous * WindowSize + keys[tail.Pair]];
            if (remaining <= (int)(entry & 7))
            {
                int delta = (int)(entry >> (16 + 6 * (remaining - 1)) & 63) - SumBias;
                return tail.Sum + tail.Signed(delta);
            }
            tail.Advance((ushort)entry);
        }
    }
}
