using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace DiscImageStudio.BluRay.Encoding;

internal readonly record struct BluRayDiffractionChannelState(
    int DigitalSum, byte Level = 0, bool Terminated = false, byte Previous = 0);

/// <summary>Greedy next-block DC model for streaming diffraction synthesis and replay.</summary>
/// <remarks>Uses the same provisional-zero DC and tie-low decisions as the
/// diagnostic BluRayGreedyDcControlEncoder. The nominal run-in and run-out
/// are those of BluRayRecordingUnitEncoder, without any extra Guard_3.</remarks>
internal static class BluRayDiffractionChannel
{
    private const int FramePairs = BluRayRecordingFrameEncoder.ModulatedDataBitsPerFrame / 2;
    private const int FrameBits = BluRayRecordingFrameEncoder.ChannelBitsPerFrame;
    private const int SyncBits = 30;
    private const int DcBlockBits = 69;
    private const int Lookahead = 14;
    private const int WindowMask = (1 << Lookahead) - 1;
    private const int ContextStride = 1 << (Lookahead + 1);

    private static readonly byte[] Guard = "01001001010100001000".Select(bit => (byte)(bit - '0')).ToArray();
    private static readonly byte[] Stop = BuildStop();
    private static readonly byte[][] Sync = BuildSync();
    private static readonly Pulse[] SyncPulses = Sync.Select(bits => Summary(bits)).ToArray();
    private static readonly Pulse GuardPulse = Summary(Guard);
    private static readonly Pulse StopPulse = Summary(Stop);
    private static readonly uint[] Words = BuildWords();

    internal static BluRayDiffractionChannelState BeginCluster(BluRayDiffractionChannelState state, Span<byte> levels = default)
    {
        int offset = 0;
        state = ApplyGuard(state, 132, levels, ref offset);
        state = ApplySync(state, 6, false, levels, ref offset);
        state = ApplyGuard(state, 2, levels, ref offset);
        state = ApplySync(state, 13, false, levels, ref offset);
        return ApplyGuard(state, 1, levels, ref offset);
    }

    internal static BluRayDiffractionChannelState EndCluster(BluRayDiffractionChannelState state, Span<byte> levels = default)
    {
        int offset = 0;
        state = ApplySync(state, 0, state.Terminated, levels, ref offset);
        state = Apply(state, StopPulse, Stop, levels, ref offset);
        return ApplyGuard(state, 51, levels, ref offset);
    }

    internal static BluRayDiffractionChannelState AfterFrameSync(int frameIndex, BluRayDiffractionChannelState state)
        => SyncPulses[SyncIndex(frameIndex, state.Terminated)].Apply(state);

    /// <param name="frame">155 ECC bytes including the actual three BIS bytes.</param>
    /// <param name="frameIndex">Frame index within the RUB.</param>
    /// <param name="next">At least the first five ECC bytes of the next frame, or empty at the RUB boundary.</param>
    /// <param name="state">Incoming running sum, NRZI level and previous frame termination.</param>
    /// <param name="levels">Optional 1,932-byte destination for final NRZI levels.</param>
    /// <param name="controls">Optional 28-byte destination for chosen control bits.</param>
    internal static BluRayDiffractionChannelState AdvanceFrame(ReadOnlySpan<byte> frame, int frameIndex,
        ReadOnlySpan<byte> next, BluRayDiffractionChannelState state, Span<byte> levels = default,
        Span<byte> controls = default)
    {
        if (frame.Length != BluRayEccEncoder.EccBytesPerFrame)
            throw new ArgumentException("A recording frame contains 155 ECC bytes.", nameof(frame));
        if (!next.IsEmpty && next.Length < 5)
            throw new ArgumentException("The next-frame lookahead needs at least five ECC bytes.", nameof(next));
        if (!levels.IsEmpty && levels.Length != FrameBits)
            throw new ArgumentException("A recording frame contains 1,932 channel bits.", nameof(levels));
        if (!controls.IsEmpty && controls.Length != BluRayRecordingFrameEncoder.DcControlBitsPerFrame)
            throw new ArgumentException("A recording frame contains 28 DC control bits.", nameof(controls));

        Span<ushort> keys = stackalloc ushort[FramePairs];
        BuildKeys(frame, keys);
        int syncIndex = SyncIndex(frameIndex, state.Terminated);
        BluRayDiffractionChannelState dataStart = SyncPulses[syncIndex].Apply(state);
        var prefix = new Cursor(0, dataStart.DigitalSum, dataStart.Level, dataStart.Previous);
        (int afterZero, int afterTerminated) = NextBlockSums(frameIndex, next);
        uint controlMask = 0;
        for (int control = 0; control < BluRayRecordingFrameEncoder.DcControlBitsPerFrame; control++)
        {
            int controlBit = 25 + 46 * control;
            while (2 * prefix.Pair + Lookahead <= controlBit)
                prefix.Advance(NextWord(in prefix, keys));
            int endpoint = Math.Min((control + 2) * DcBlockBits, FrameBits) - SyncBits;
            bool final = control == BluRayRecordingFrameEncoder.DcControlBitsPerFrame - 1;
            int zero = Score(prefix, keys, endpoint, final, afterZero, afterTerminated);
            ToggleControl(keys, controlBit);
            int one = Score(prefix, keys, endpoint, final, afterZero, afterTerminated);
            if (one < zero) controlMask |= 1u << control;
            else ToggleControl(keys, controlBit);
        }

        if (!controls.IsEmpty)
            for (int i = 0; i < BluRayRecordingFrameEncoder.DcControlBitsPerFrame; i++)
                controls[i] = (byte)(controlMask >> i & 1);
        if (!levels.IsEmpty)
        {
            int offset = 0;
            WriteLevels(Sync[syncIndex], state.Level, levels, ref offset);
            prefix = new Cursor(0, dataStart.DigitalSum, dataStart.Level, dataStart.Previous);
            while (prefix.Pair < FramePairs)
            {
                uint word = NextWord(in prefix, keys);
                int level = prefix.Level;
                for (int bit = WordChannelLength(word) - 1; bit >= 0; bit--)
                {
                    level ^= (int)(word >> (12 + bit)) & 1;
                    levels[offset++] = (byte)level;
                }
                prefix.Advance(word);
            }
        }
        else
            while (prefix.Pair < FramePairs)
                prefix.Advance(NextWord(in prefix, keys));

        return new(prefix.Sum, (byte)prefix.Level, prefix.Terminated, (byte)prefix.Previous);
    }

    internal static BluRayDiffractionChannelState AdvanceCluster(ReadOnlySpan<byte> payload, uint psn,
        BluRayDiffractionChannelState state, Span<byte> levels = default)
        => AdvanceEccCluster(BluRayEccEncoder.Encode(payload, psn), state, levels);

    internal static BluRayDiffractionChannelState AdvanceEccCluster(ReadOnlySpan<byte> ecc,
        BluRayDiffractionChannelState state, Span<byte> levels = default)
    {
        if (ecc.Length != BluRayEccEncoder.EccClusterBytes)
            throw new ArgumentException("An ECC cluster contains 496 recording frames.", nameof(ecc));
        if (!levels.IsEmpty && levels.Length != BluRayRecordingUnitEncoder.RecordingUnitChannelBits)
            throw new ArgumentException("The destination must fit one complete recording unit.", nameof(levels));
        const int frameBytes = BluRayEccEncoder.EccBytesPerFrame;
        int levelOffset = BluRayRecordingUnitEncoder.RunInChannelBits;
        state = BeginCluster(state, levels.IsEmpty ? default : levels[..levelOffset]);
        for (int frame = 0; frame < BluRayEccEncoder.RecordingFrames; frame++, levelOffset += FrameBits)
        {
            int offset = frame * frameBytes;
            ReadOnlySpan<byte> next = offset + frameBytes == ecc.Length ? default : ecc[(offset + frameBytes)..];
            state = AdvanceFrame(ecc.Slice(offset, frameBytes), frame, next, state,
                levels.IsEmpty ? default : levels.Slice(levelOffset, FrameBits));
        }
        return EndCluster(state, levels.IsEmpty ? default : levels[levelOffset..]);
    }

    // Extract contiguous big-endian source bits in each block, then insert one
    // provisional zero and populate rolling 17PP lookahead keys right to left.
    private static void BuildKeys(ReadOnlySpan<byte> frame, Span<ushort> keys)
    {
        Span<byte> padded = stackalloc byte[BluRayEccEncoder.EccBytesPerFrame + 8];
        frame.CopyTo(padded);
        padded[BluRayEccEncoder.EccBytesPerFrame..].Clear();
        uint rolling = 0;
        int pair = FramePairs;
        for (int block = BluRayRecordingFrameEncoder.DcControlBitsPerFrame - 1; block >= 0; block--)
        {
            int dataBits = block == 0 ? 25 : 45;
            int startBit = block == 0 ? 0 : 25 + 45 * (block - 1);
            ulong data = BinaryPrimitives.ReadUInt64BigEndian(padded[(startBit / 8)..]);
            data = ((data << (startBit & 7)) >> (64 - dataBits)) << 1;
            int firstPair = pair - (dataBits + 1) / 2;
            while (pair > firstPair)
            {
                --pair;
                rolling = ((uint)data & 3) << (Lookahead - 2) | rolling >> 2;
                data >>= 2;
                keys[pair] = (ushort)(pair <= FramePairs - 7
                    ? rolling : rolling >> (2 * (pair - (FramePairs - 7))));
            }
        }
    }

    private static int Score(Cursor cursor, ReadOnlySpan<ushort> keys, int endpoint,
        bool final, int following, int followingTerminated)
    {
        while (cursor.Pair * 3 < endpoint)
        {
            uint word = NextWord(in cursor, keys);
            int remaining = endpoint - cursor.Pair * 3;
            if (remaining < WordChannelLength(word))
                return Math.Abs(cursor.Sum + cursor.Signed(PartialWordSum(word, remaining)));
            cursor.Advance(word);
        }
        if (final) cursor.Sum += cursor.Signed(cursor.Terminated ? followingTerminated : following);
        return Math.Abs(cursor.Sum);
    }

    private static (int Normal, int Terminated) NextBlockSums(int frameIndex, ReadOnlySpan<byte> next)
    {
        int nextFrame = next.IsEmpty ? 0 : frameIndex + 1;
        int a = SyncIndex(nextFrame, false);
        int b = SyncIndex(nextFrame, true);
        if (next.IsEmpty)
        {
            var stop = Summary(Stop.AsSpan(0, DcBlockBits - SyncBits));
            return (FollowSync(SyncPulses[a], stop.Delta), FollowSync(SyncPulses[b], stop.Delta));
        }

        // First-block DC is provisionally zero. Five input bytes cover every
        // variable-length codeword that can reach the 39-bit endpoint.
        ulong input = ((ulong)BinaryPrimitives.ReadUInt32BigEndian(next) << 8) | next[4];
        ulong window = ((input & ~0x7fffUL) << 1) | (input & 0x7fffUL);
        int DataSum(int previous)
        {
            var cursor = new Cursor(0, 0, 0, previous);
            while (cursor.Pair < 13)
            {
                int available = 39 - cursor.Pair * 3;
                int key = (int)(window >> (41 - Lookahead - 2 * cursor.Pair)) & WindowMask;
                uint word = Words[cursor.Previous * ContextStride + (1 << Lookahead) + key];
                if (available < WordChannelLength(word))
                    return cursor.Sum + cursor.Signed(PartialWordSum(word, available));
                cursor.Advance(word);
            }
            return cursor.Sum;
        }
        int dataA = DataSum(SyncPulses[a].Previous);
        int dataB = SyncPulses[a].Previous == SyncPulses[b].Previous ? dataA : DataSum(SyncPulses[b].Previous);
        return (FollowSync(SyncPulses[a], dataA), FollowSync(SyncPulses[b], dataB));
    }

    private static int FollowSync(Pulse sync, int dataSum) => sync.Delta + (1 - 2 * sync.Flip) * dataSum;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint NextWord(in Cursor cursor, ReadOnlySpan<ushort> keys)
    {
        int pairCount = Math.Min(7, FramePairs - cursor.Pair);
        return Words[cursor.Previous * ContextStride + (1 << (2 * pairCount)) + keys[cursor.Pair]];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WordChannelLength(uint word) => 3 * (int)(word & 7);

    private static int PartialWordSum(uint word, int count)
    {
        int level = 0, sum = 0, last = WordChannelLength(word) - 1;
        for (int bit = last; bit > last - count; bit--)
        {
            level ^= (int)(word >> (12 + bit)) & 1;
            sum += 2 * level - 1;
        }
        return sum;
    }

    private static void ToggleControl(Span<ushort> keys, int bit)
    {
        for (int pair = (bit - Lookahead + 2) / 2; 2 * pair <= bit; pair++)
        {
            int last = Math.Min(2 * pair + Lookahead, 2 * FramePairs) - 1;
            keys[pair] ^= (ushort)(1 << (last - bit));
        }
    }

    private static int SyncIndex(int frameIndex, bool terminated) => 2 * (frameIndex % 31) + (terminated ? 1 : 0);

    private static BluRayDiffractionChannelState ApplySync(BluRayDiffractionChannelState state, int frameIndex, bool terminated,
        Span<byte> levels, ref int offset)
    {
        int index = SyncIndex(frameIndex, terminated);
        return Apply(state, SyncPulses[index], Sync[index], levels, ref offset);
    }

    private static BluRayDiffractionChannelState ApplyGuard(BluRayDiffractionChannelState state, int count,
        Span<byte> levels, ref int offset)
    {
        // The nominal guard's six transitions preserve the entering polarity.
        if (levels.IsEmpty)
            return new(state.DigitalSum + count * (1 - 2 * state.Level) * GuardPulse.Delta, state.Level, false, GuardPulse.Previous);
        for (int i = 0; i < count; i++) state = Apply(state, GuardPulse, Guard, levels, ref offset);
        return state;
    }

    private static BluRayDiffractionChannelState Apply(BluRayDiffractionChannelState state, Pulse pulse, ReadOnlySpan<byte> bits,
        Span<byte> levels, ref int offset)
    {
        if (!levels.IsEmpty) WriteLevels(bits, state.Level, levels, ref offset);
        return pulse.Apply(state);
    }

    private static void WriteLevels(ReadOnlySpan<byte> bits, byte level, Span<byte> levels, ref int offset)
    {
        foreach (byte bit in bits)
        {
            level ^= bit;
            levels[offset++] = level;
        }
    }

    private static byte[] BuildStop()
    {
        var stop = new byte[54];
        for (int i = 1; i < stop.Length; i += 9) stop[i] = 1;
        return stop;
    }

    private static byte[][] BuildSync()
    {
        var result = new byte[62][];
        for (int i = 0; i < result.Length; i++)
            result[i] = BluRayRecordingFrameEncoder.CreateFrameSync(i / 2, (i & 1) != 0);
        return result;
    }

    private static Pulse Summary(ReadOnlySpan<byte> bits)
    {
        int sum = 0;
        byte level = 0;
        foreach (byte bit in bits)
        {
            level ^= bit;
            sum += 2 * level - 1;
        }
        return new(sum, level, bits[^1]);
    }

    private static uint[] BuildWords()
    {
        // Use the full production 17PP parser, including RMTR and the context
        // of a leading 11, once when building the compact word table.
        var result = new uint[2 * ContextStride];
        for (int pairs = 1; pairs <= 7; pairs++)
        {
            int length = 2 * pairs;
            var bits = new byte[length];
            for (int previous = 0; previous < 2; previous++)
            for (int key = 0; key < 1 << length; key++)
            {
                for (int i = 0; i < length; i++) bits[i] = (byte)(key >> (length - 1 - i) & 1);
                BluRay17PpResult encoded = BluRay17PpEncoder.Encode(bits, (byte)previous);
                int used = LeadingWordPairs(bits, encoded.ModulationBits);
                ReadOnlySpan<byte> word = encoded.ModulationBits.AsSpan(0, 3 * used);
                Pulse pulse = Summary(word);
                uint modulation = 0;
                foreach (byte bit in word) modulation = (modulation << 1) | bit;
                uint term = used == pairs && encoded.UsedTermination ? 1u : 0u;
                result[previous * ContextStride + (1 << length) + key] =
                    (uint)used | ((uint)pulse.Flip << 3) | (term << 4) | ((uint)pulse.Previous << 5)
                    | ((uint)(pulse.Delta + 16) << 6) | (modulation << 12);
            }
        }
        return result;
    }

    private static int LeadingWordPairs(ReadOnlySpan<byte> bits, ReadOnlySpan<byte> modulation)
    {
        if (bits[0] != 0 || bits[1] != 0)
        {
            // RMTR replaces a leading 11 01 11 with 001 000 000. An
            // unsubstituted 11 begins with either 101 or 000.
            return bits[0] == 1 && bits[1] == 1 && modulation[0] == 0 && modulation[2] == 1 ? 3 : 1;
        }
        if (bits.Length == 2) return 1;
        if (bits[2] != 0 || bits[3] != 0 || bits.Length == 4) return 2;
        return bits.Length >= 8 && bits[5] == 0 && bits[6] == 0 && bits[7] == 0 ? 4 : 3;
    }

    private readonly record struct Pulse(int Delta, byte Flip, byte Previous)
    {
        internal BluRayDiffractionChannelState Apply(BluRayDiffractionChannelState state)
            => new(state.DigitalSum + (1 - 2 * state.Level) * Delta, (byte)(state.Level ^ Flip), false, Previous);
    }

    private struct Cursor(int pair, int sum, int level, int previous)
    {
        internal int Pair = pair;
        internal int Sum = sum;
        internal int Level = level;
        internal int Previous = previous;
        internal bool Terminated;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly int Signed(int delta) => (1 - 2 * Level) * delta;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Advance(uint word)
        {
            Pair += (int)(word & 7);
            Sum += Signed((int)(word >> 6 & 63) - 16);
            Level ^= (int)(word >> 3 & 1);
            Previous = (int)(word >> 5 & 1);
            Terminated = (word & 16) != 0;
        }
    }
}
