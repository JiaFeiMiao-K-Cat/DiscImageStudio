using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace DiscImageStudio.BluRay.Encoding;

internal readonly record struct BluRayDiffractionChannelState(
    int DigitalSum, byte Level = 0, bool Terminated = false, byte Previous = 0);

/// <summary>Greedy next-block DC model for streaming diffraction synthesis and replay.</summary>
/// <remarks>Uses the same provisional-zero DC and tie-low decisions as the
/// diagnostic BluRayGreedyDcControlEncoder. The nominal run-in and run-out
/// are those of BluRayRecordingUnitEncoder, without any extra Guard_3.</remarks>
internal static partial class BluRayDiffractionChannel
{
    private const int FramePairs = BluRayRecordingFrameEncoder.ModulatedDataBitsPerFrame / 2;
    private const int FrameBits = BluRayRecordingFrameEncoder.ChannelBitsPerFrame;
    private const int SyncBits = 30;
    private const int DcBlockBits = 69;
    private const int Lookahead = 14;
    private const int LookaheadPairs = Lookahead / 2;
    private const int WindowSize = 1 << Lookahead;
    private const int WindowMask = WindowSize - 1;
    private const int ContextStride = 2 * WindowSize;
    private const int SumBias = 32;

    private static readonly byte[] Guard = "01001001010100001000".Select(bit => (byte)(bit - '0')).ToArray();
    private static readonly byte[] Stop = BuildStop();
    private static readonly byte[][] Sync = BuildSync();
    private static readonly Pulse[] SyncPulses = Sync.Select(bits => Summary(bits)).ToArray();
    private static readonly Pulse GuardPulse = Summary(Guard);
    private static readonly Pulse StopPulse = Summary(Stop);
    private static readonly uint[] Words = BuildWords();
    private static readonly ushort[] Runs = BuildRuns();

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
        const int firstControlBit = 25;
        while (2 * prefix.Pair + Lookahead <= firstControlBit)
            prefix.Advance(NextRun(in prefix, keys));
        int control = 0;
        // When only the final state is needed, both candidates can share a
        // proven common suffix. Handle the two frame-end decisions separately.
        if (levels.IsEmpty && controls.IsEmpty)
            for (; control < BluRayRecordingFrameEncoder.DcControlBitsPerFrame - 2; control++)
                ChooseControl(ref prefix, keys, (firstControlBit + 46 * control) / 2);
        for (; control < BluRayRecordingFrameEncoder.DcControlBitsPerFrame; control++)
        {
            int controlBit = firstControlBit + 46 * control;
            int endpoint = Math.Min((control + 2) * DcBlockBits, FrameBits) - SyncBits;
            bool final = control == BluRayRecordingFrameEncoder.DcControlBitsPerFrame - 1;
            int zero = Score(prefix, keys, endpoint, final, afterZero, afterTerminated, out Cursor zeroContinuation);
            // The two branches sum the same number of ±1 levels, so their scores have the same parity.
            // Zero and one are the minima for their respective parity, and ties select DC=0.
            if (zero <= 1)
            {
                prefix = zeroContinuation;
                continue;
            }
            ToggleControl(keys, controlBit);
            int one = Score(prefix, keys, endpoint, final, afterZero, afterTerminated, out Cursor oneContinuation);
            if (one < zero)
            {
                controlMask |= 1u << control;
                prefix = oneContinuation;
            }
            else
            {
                ToggleControl(keys, controlBit);
                prefix = zeroContinuation;
            }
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
        {
            while (prefix.Pair <= FramePairs - LookaheadPairs)
                prefix.Advance(NextRun(in prefix, keys));
            while (prefix.Pair < FramePairs)
                prefix.Advance(NextWord(in prefix, keys));
        }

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
        if (Avx2.IsSupported && Sse41.IsSupported)
        {
            BuildKeysAvx2(frame, keys);
            return;
        }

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
                keys[pair] = (ushort)(pair <= FramePairs - LookaheadPairs
                    ? rolling : rolling >> (2 * (pair - (FramePairs - LookaheadPairs))));
            }
        }
    }

    private static void BuildKeysAvx2(ReadOnlySpan<byte> frame, Span<ushort> keys)
    {
        const int narrow = 8;
        const int wide = 16;
        const int followingBits = Lookahead - 2;
        int pair = FramePairs;
        ulong following = 0;
        for (int block = BluRayRecordingFrameEncoder.DcControlBitsPerFrame - 1; block >= 0; block--)
        {
            int dataBits = block == 0 ? 25 : 45;
            int startBit = block == 0 ? 0 : 25 + 45 * (block - 1);
            // The final block starts six bytes from the end of the frame.
            // Shift an in-bounds read to reproduce its six bytes plus zero padding.
            ulong data = pair == FramePairs
                ? BinaryPrimitives.ReadUInt64BigEndian(frame[^8..]) << 16
                : BinaryPrimitives.ReadUInt64BigEndian(frame[(startBit / 8)..]);
            data = ((data << (startBit & 7)) >> (64 - dataBits)) << 1;
            int pairs = (dataBits + 1) / 2;

            // The first six pairs from the next block finish lookahead keys
            // that begin near the end of the current block.
            ulong window = (data << followingBits) | following;
            int consumed = 0;
            if (pair == FramePairs)
            {
                // The final six keys are shorter than a full lookahead.
                for (int i = 1; i < LookaheadPairs; i++)
                    keys[pair - i] = (ushort)(data & ((1u << (2 * i)) - 1));
                consumed = LookaheadPairs - 1;
            }

            if (pairs - consumed >= wide)
            {
                WriteSixteenKeys(ref keys[pair - consumed - wide], window >> (2 * consumed));
                consumed += wide;
            }
            else
            {
                WriteEightKeys(ref keys[pair - consumed - narrow], (uint)(window >> (2 * consumed)));
                consumed += narrow;
            }

            // The final block has one full window left after its six short keys.
            // Elsewhere overlap the preceding store to fill the remaining keys.
            if (pairs - consumed == 1)
                keys[pair - pairs] = (ushort)((window >> (2 * (pairs - 1))) & WindowMask);
            else if (consumed != pairs)
                WriteEightKeys(ref keys[pair - pairs], (uint)(window >> (2 * (pairs - narrow))));

            following = data >> (dataBits + 1 - followingBits);
            pair -= pairs;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> ShiftKeys(uint window)
    {
        var shifts = Vector256.Create(14u, 12u, 10u, 8u, 6u, 4u, 2u, 0u);
        return (Avx2.ShiftRightLogicalVariable(Vector256.Create(window), shifts) & Vector256.Create((uint)WindowMask)).AsInt32();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteEightKeys(ref ushort destination, uint window)
    {
        var values = ShiftKeys(window);
        Sse41.PackUnsignedSaturate(values.GetLower(), values.GetUpper()).StoreUnsafe(ref destination);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteSixteenKeys(ref ushort destination, ulong window)
    {
        var earlier = ShiftKeys((uint)(window >> 16));
        var later = ShiftKeys((uint)window);
        var packed = Avx2.PackUnsignedSaturate(earlier, later);
        // The pack interleaves the four-lane halves of the two inputs.
        Avx2.Permute4x64(packed.AsInt64(), 0b11_01_10_00).AsUInt16().StoreUnsafe(ref destination);
    }

    private static int ScoreByWords(Cursor cursor, ReadOnlySpan<ushort> keys, int endpoint,
        bool final, int following, int followingTerminated, out Cursor continuation)
    {
        // For a non-final control, the next control can affect a key starting
        // exactly at fullWindowEnd. Save the result of all earlier operations,
        // which the following control would otherwise repeat after selecting a bit.
        int fullWindowEnd = Math.Min((endpoint - 3 * LookaheadPairs) / 3, FramePairs - LookaheadPairs);
        while (cursor.Pair < fullWindowEnd)
            cursor.Advance(NextRun(in cursor, keys));
        continuation = cursor;
        if (cursor.Pair == fullWindowEnd)
            cursor.Advance(NextRun(in cursor, keys));
        while (cursor.Pair * 3 < endpoint)
        {
            uint word = NextWord(in cursor, keys);
            int remaining = endpoint - cursor.Pair * 3;
            if (remaining < WordChannelLength(word))
                return Math.Abs(cursor.Sum + cursor.Signed(PartialWordSum(word, remaining)));
            cursor.Advance(word);
        }
        if (final)
        {
            // The final endpoint is the frame boundary. Next-frame lookahead
            // is used to choose the control but must not change the saved state.
            continuation = cursor;
            return Math.Abs(cursor.Sum + cursor.Signed(cursor.Terminated ? followingTerminated : following));
        }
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
            const int dataBits = DcBlockBits - SyncBits;
            const int dataPairs = dataBits / 3;
            var cursor = new Cursor(0, 0, 0, previous);
            // A grouped transition fits only while a full lookahead lies before the endpoint.
            while (cursor.Pair <= dataPairs - LookaheadPairs)
            {
                int key = (int)(window >> (41 - Lookahead - 2 * cursor.Pair)) & WindowMask;
                cursor.Advance(Runs[cursor.Previous * WindowSize + key]);
            }
            while (cursor.Pair < dataPairs)
            {
                int available = dataBits - cursor.Pair * 3;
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
        int pairCount = Math.Min(LookaheadPairs, FramePairs - cursor.Pair);
        return Words[cursor.Previous * ContextStride + (1 << (2 * pairCount)) + keys[cursor.Pair]];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint NextRun(in Cursor cursor, ReadOnlySpan<ushort> keys)
        => Runs[cursor.Previous * WindowSize + keys[cursor.Pair]];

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ToggleControl(Span<ushort> keys, int bit)
    {
        int firstPair = (bit - Lookahead + 2) / 2;
        if (Vector128.IsHardwareAccelerated)
        {
            // Every 17PP control lies on an odd input bit, affecting seven lookahead keys.
            // The final window ends at the control bit, so all seven masks are then 1.
            if (bit == 2 * FramePairs - 1)
            {
                ref ushort start = ref keys[firstPair - 1];
                var mask = Vector128.Create((ushort)0, 1, 1, 1, 1, 1, 1, 1);
                (Vector128.LoadUnsafe(ref start) ^ mask).StoreUnsafe(ref start);
            }
            else
            {
                ref ushort start = ref keys[firstPair];
                var mask = Vector128.Create((ushort)1, 4, 16, 64, 256, 1024, 4096, 0);
                (Vector128.LoadUnsafe(ref start) ^ mask).StoreUnsafe(ref start);
            }
            return;
        }

        for (int pair = firstPair; 2 * pair <= bit; pair++)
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
        for (int pairs = 1; pairs <= LookaheadPairs; pairs++)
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
                    | ((uint)(pulse.Delta + SumBias) << 6) | (modulation << 12);
            }
        }
        return result;
    }

    private static ushort[] BuildRuns()
    {
        // A partial lookahead may be followed by any pair. Only retain a word
        // if it consumes no bits beyond the prefix and is identical for every
        // completion. This preserves variable-length words and RMTR decisions.
        var stable = (uint[])Words.Clone();
        for (int pairs = LookaheadPairs - 1; pairs > 0; pairs--)
        {
            int limit = 1 << (2 * pairs);
            for (int previous = 0; previous < 2; previous++)
            for (int key = 0; key < limit; key++)
            {
                int child = previous * ContextStride + (limit + key) * 4;
                uint word = stable[child];
                stable[previous * ContextStride + limit + key] = (word & 7) <= pairs
                    && word == stable[child + 1] && word == stable[child + 2] && word == stable[child + 3]
                    ? word : 0;
            }
        }

        var result = new ushort[2 * WindowSize];
        for (int previous = 0; previous < 2; previous++)
        for (int key = 0; key < WindowSize; key++)
        {
            var cursor = new Cursor(0, 0, 0, previous);
            while (cursor.Pair < LookaheadPairs)
            {
                int suffix = 1 << (2 * (LookaheadPairs - cursor.Pair));
                uint word = stable[cursor.Previous * ContextStride + suffix + (key & (suffix - 1))];
                if (word == 0) break;
                cursor.Advance(word);
            }

            result[previous * WindowSize + key] = (ushort)(cursor.Pair | (cursor.Level << 3)
                | ((cursor.Terminated ? 1 : 0) << 4) | (cursor.Previous << 5)
                | ((cursor.Sum + SumBias) << 6));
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
            Sum += Signed((int)(word >> 6 & 63) - SumBias);
            Level ^= (int)(word >> 3 & 1);
            Previous = (int)(word >> 5 & 1);
            Terminated = (word & 16) != 0;
        }
    }
}
