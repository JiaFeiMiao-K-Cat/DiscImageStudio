using System.Buffers.Binary;
using System.Numerics;

namespace DiscImageStudio.Cd;

/// <summary>Inverts the 43480 texture prefix through the CD-DA CIRC data and C2 placements.</summary>
internal sealed class CdRgbkPcmEncoder
{
    internal const int FrameBytes = 24;
    internal const int FramesPerSector = 98;
    // Physical F2 slots 0..27 include the four C2 symbols. The drive adds C1.
    internal const int SegmentsPerFrame = 28;
    internal const ulong DarkFrame = (1UL << (2 * SegmentsPerFrame)) - 1;
    internal const int LookaheadFrames = 92;
    internal const int RankedLookaheadFrames = 109;
    private const byte Dark = 3;
    private const int ColorCount = 4;

    internal const string PaletteId = "43480-rgbk-20deg-v4";

    // R, G, B, K little-endian PCM from the 20° 43480 artwork burn.
    private static readonly byte[] TrackDiffractionPalette = Convert.FromHexString(
        "b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b6b632b6b2b6" +
        "a9a9a949a9a9a9a9a9a9a9a9a9a9a9a9a9a9a9a9baa9a9a9" +
        "262626262621262626262626262626262626262626262626" +
        "ed3ded3d3d3d3d3deded3d3d3d3d3d3d3d3deded3d3d3d3d");

    // Annex C orders the six L/R sample pairs by channel and group before C2.
    private static ReadOnlySpan<byte> SourceLanes =>
        [0, 1, 8, 9, 16, 17, 2, 3, 10, 11, 18, 19, 4, 5, 12, 13, 20, 21, 6, 7, 14, 15, 22, 23];

    private readonly byte[] _symbols = new byte[SegmentsPerFrame * ColorCount];
    private readonly uint[] _solveFree = new uint[FrameBytes * ColorCount];
    private readonly byte[] _palette;
    private readonly RankedAllocation? _allocation;

    internal CdRgbkPcmEncoder(ReadOnlySpan<byte> palette, bool protectDarkInteriors)
    {
        if (!palette.IsEmpty && palette.Length != ColorCount * FrameBytes)
            throw new ArgumentException("Expected four CD-DA texture frames.", nameof(palette));
        _palette = palette.IsEmpty ? TrackDiffractionPalette : palette.ToArray();
        byte[,] checks = CreateCheckMatrix();
        BuildTables(checks);
        _allocation = protectDarkInteriors ? new RankedAllocation(checks, _symbols) : null;
    }

    internal void Fill(ReadOnlySpan<byte> labels, int firstFrame, Span<byte> destination)
    {
        int frame = firstFrame;
        int lookahead = _allocation is null ? LookaheadFrames : RankedLookaheadFrames;
        while (!destination.IsEmpty)
        {
            int color = labels[frame];
            int requested = destination.Length / FrameBytes;
            int known = requested + lookahead;
            int run = labels.Slice(frame, known).IndexOfAnyExcept((byte)color);
            if (run < 0)
                run = known;

            int identical = Math.Min(requested, run - lookahead);
            if (identical > 0)
            {
                int bytes = identical * FrameBytes;
                RepeatPalette(_palette.AsSpan(color * FrameBytes, FrameBytes), destination[..bytes]);
                destination = destination[bytes..];
                frame += identical;
                continue;
            }

            int varying = Math.Min(requested, Math.Max(1, run));
            for (int offset = 0; offset < varying; offset++)
            {
                Span<byte> frameOutput = destination.Slice(offset * FrameBytes, FrameBytes);
                if (_allocation is null)
                    FillFrame(labels, frame + offset, frameOutput);
                else
                    FillRankedFrame(labels, frame + offset, frameOutput, _allocation);
            }
            destination = destination[(varying * FrameBytes)..];
            frame += varying;
        }
    }

    private void FillFrame(ReadOnlySpan<byte> labels, int time, Span<byte> output)
    {
        uint correction = 0;
        // C2 receives the first twelve source lanes from two frames earlier.
        // C1 then delays slot p by 4p, with one extra frame for even p.
        // Choosing the four free data lanes in slots 24–27 forces the C2
        // symbols at slots 12–15, leaving the contiguous F2 prefix exact.
        for (int slot = 0; slot < FrameBytes; slot++)
        {
            int delay = Delay(slot);
            int key = slot * ColorCount + labels[time + delay];
            correction ^= _solveFree[key];
            if (slot < 12)
                output[SourceLanes[slot] ^ 1] = _symbols[slot * ColorCount + labels[time + delay + 2]];
            else if (slot >= 16)
                output[SourceLanes[slot - 4] ^ 1] = _symbols[key];
        }
        output[SourceLanes[20] ^ 1] = (byte)correction;
        output[SourceLanes[21] ^ 1] = (byte)(correction >> 8);
        output[SourceLanes[22] ^ 1] = (byte)(correction >> 16);
        output[SourceLanes[23] ^ 1] = (byte)(correction >> 24);
    }

    private void FillRankedFrame(ReadOnlySpan<byte> labels, int time, Span<byte> output,
        RankedAllocation allocation)
    {
        uint syndrome = 0;
        for (int slot = 0; slot < 28; slot++)
        {
            int arrival = time + Delay(slot);
            int key = slot * ColorCount + labels[arrival];
            syndrome ^= allocation.CheckContribution(key);
            if (slot < 12)
                output[SourceLanes[slot] ^ 1] = _symbols[slot * ColorCount + labels[arrival + 2]];
            else if (slot >= 16)
                output[SourceLanes[slot - 4] ^ 1] = _symbols[key];
        }
        if (syndrome != 0)
            allocation.Solve(labels, time, syndrome, output);
    }

    // Each packed frame has two bits per physical slot, starting at the low end.
    // Slot p retains the p-th symbol of its chosen texture, including the phase
    // of the darker pattern and the parity symbols in slots 12..15.
    internal void FillSegments(ReadOnlySpan<ulong> labels, int firstFrame, Span<byte> destination)
    {
        if (destination.Length % FrameBytes != 0)
            throw new ArgumentException("Expected whole CD-DA frames.", nameof(destination));
        RankedAllocation allocation = _allocation
            ?? throw new InvalidOperationException("Segmented CD artwork requires ranked C2 allocation.");
        int frame = firstFrame;
        while (!destination.IsEmpty)
        {
            ulong packed = labels[frame];
            int color = Segment(packed, 0);
            int count = 1;
            if (packed == (DarkFrame / Dark) * (ulong)color)
            {
                // Repeat PCM only when every contributing slot and its lookahead
                // still see a single texture. The trailing rows need C2 solving.
                int requested = destination.Length / FrameBytes;
                int known = requested + RankedLookaheadFrames;
                int run = labels.Slice(frame, known).IndexOfAnyExcept(packed);
                if (run < 0) run = known;
                if (run > RankedLookaheadFrames)
                {
                    int bytes = (run - RankedLookaheadFrames) * FrameBytes;
                    RepeatPalette(_palette.AsSpan(color * FrameBytes, FrameBytes), destination[..bytes]);
                    destination = destination[bytes..];
                    frame += run - RankedLookaheadFrames;
                    continue;
                }
                count = Math.Min(requested, run);
            }

            for (int offset = 0; offset < count; offset++)
            {
                FillSegmentFrame(labels, frame + offset, destination[..FrameBytes], allocation);
                destination = destination[FrameBytes..];
            }
            frame += count;
        }
    }

    private static int Segment(ulong packed, int slot) => (int)((packed >> (2 * slot)) & 3);

    private void FillSegmentFrame(ReadOnlySpan<ulong> labels, int time, Span<byte> output,
        RankedAllocation allocation)
    {
        uint syndrome = 0;
        for (int slot = 0; slot < SegmentsPerFrame; slot++)
        {
            int arrival = time + Delay(slot);
            int key = slot * ColorCount + Segment(labels[arrival], slot);
            syndrome ^= allocation.CheckContribution(key);
            // The first twelve PCM lanes emitted now enter the C2 row two frames
            // later. They still occupy the same physical slot in that later row.
            if (slot < 12)
                output[SourceLanes[slot] ^ 1] = _symbols[slot * ColorCount + Segment(labels[arrival + 2], slot)];
            else if (slot >= 16)
                output[SourceLanes[slot - 4] ^ 1] = _symbols[key];
        }
        if (syndrome != 0)
            allocation.SolveSegments(labels, time, syndrome, output);
    }

    private static int Delay(int slot) => 4 * slot + ((slot & 1) == 0 ? 1 : 0);

    private static void RepeatPalette(ReadOnlySpan<byte> pattern, Span<byte> destination)
    {
        pattern.CopyTo(destination);
        int written = pattern.Length;
        while (written < destination.Length)
        {
            int copy = Math.Min(written, destination.Length - written);
            destination[..copy].CopyTo(destination[written..]);
            written += copy;
        }
    }

    private static byte[,] CreateCheckMatrix()
    {
        byte[,] checks = new byte[4, 28];
        for (int row = 0; row < 4; row++)
            for (int slot = 0; slot < 28; slot++)
                checks[row, slot] = FieldPower(2, row * (27 - slot));
        return checks;
    }

    private void BuildTables(byte[,] checks)
    {
        byte[,] parityInverse = InvertColumns(checks, [12, 13, 14, 15]);
        byte[,] freeInverse = InvertColumns(checks, [24, 25, 26, 27]);
        Span<byte> word = stackalloc byte[28];
        Span<byte> parity = stackalloc byte[4];
        Span<byte> correction = stackalloc byte[4];
        for (int color = 0; color < ColorCount; color++)
        {
            word.Clear();
            for (int lane = 0; lane < FrameBytes; lane++)
            {
                int slot = lane < 12 ? lane : lane + 4;
                word[slot] = _palette[color * FrameBytes + (SourceLanes[lane] ^ 1)];
            }

            parity.Clear();
            for (int slot = 0; slot < word.Length; slot++)
                AddContribution(parity, checks, parityInverse, slot, word[slot]);

            // These are C2 symbols before the physical F2 parity complement.
            parity.CopyTo(word[12..16]);
            for (int slot = 0; slot < word.Length; slot++)
            {
                int key = slot * ColorCount + color;
                _symbols[key] = word[slot];
                if (slot < FrameBytes)
                {
                    correction.Clear();
                    AddContribution(correction, checks, freeInverse, slot, word[slot]);
                    _solveFree[key] = BinaryPrimitives.ReadUInt32LittleEndian(correction);
                }
            }
        }
    }

    private static void AddContribution(Span<byte> values, byte[,] checks, byte[,] inverse, int slot, byte symbol)
    {
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
                values[row] ^= Multiply(inverse[row, column], Multiply(checks[column, slot], symbol));
    }

    private static byte[,] InvertColumns(byte[,] source, ReadOnlySpan<int> columns)
    {
        byte[,] augmented = new byte[4, 8];
        for (int row = 0; row < 4; row++)
        {
            for (int column = 0; column < 4; column++)
                augmented[row, column] = source[row, columns[column]];
            augmented[row, row + 4] = 1;
        }
        for (int column = 0; column < 4; column++)
        {
            int pivot = column;
            while (pivot < 4 && augmented[pivot, column] == 0)
                pivot++;
            if (pivot == 4)
                throw new InvalidOperationException("Singular CIRC check matrix.");
            for (int index = 0; index < 8; index++)
                (augmented[pivot, index], augmented[column, index]) = (augmented[column, index], augmented[pivot, index]);
            byte scale = FieldPower(augmented[column, column], 254);
            for (int index = 0; index < 8; index++)
                augmented[column, index] = Multiply(augmented[column, index], scale);
            for (int row = 0; row < 4; row++)
            {
                if (row == column)
                    continue;
                byte factor = augmented[row, column];
                for (int index = 0; index < 8; index++)
                    augmented[row, index] ^= Multiply(factor, augmented[column, index]);
            }
        }

        byte[,] result = new byte[4, 4];
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
                result[row, column] = augmented[row, column + 4];
        return result;
    }

    private sealed class RankedAllocation
    {
        private const int FirstFlexibleSlot = 20;
        private const int FlexibleCount = 8;
        private const int CorrectionCount = 4;
        private const int MaskCount = 1 << FlexibleCount;
        private const int ValuesPerSymbol = 256;
        private const int TableSize = CorrectionCount * ValuesPerSymbol;

        private readonly uint[] _contributions;
        private readonly int[] _tableByMask = new int[MaskCount];
        private readonly uint[] _corrections = new uint[70 * TableSize];

        internal RankedAllocation(byte[,] checks, ReadOnlySpan<byte> symbols)
        {
            _contributions = new uint[symbols.Length];
            for (int slot = 0; slot < 28; slot++)
            {
                for (int color = 0; color < ColorCount; color++)
                {
                    int key = slot * ColorCount + color;
                    for (int row = 0; row < CorrectionCount; row++)
                        _contributions[key] |= (uint)Multiply(checks[row, slot], symbols[key]) << (8 * row);
                }
            }

            Span<int> slots = stackalloc int[CorrectionCount];
            int table = 0;
            for (int mask = 0; mask < MaskCount; mask++)
            {
                if (BitOperations.PopCount((uint)mask) != CorrectionCount)
                    continue;
                uint bits = (uint)mask;
                for (int index = 0; index < CorrectionCount; index++)
                {
                    slots[index] = FirstFlexibleSlot + BitOperations.TrailingZeroCount(bits);
                    bits &= bits - 1;
                }

                byte[,] inverse = InvertColumns(checks, slots);
                _tableByMask[mask] = table;
                for (int input = 0; input < CorrectionCount; input++)
                {
                    for (int value = 0; value < ValuesPerSymbol; value++)
                    {
                        uint packed = 0;
                        for (int row = 0; row < CorrectionCount; row++)
                            packed |= (uint)Multiply(inverse[row, input], (byte)value) << (8 * row);
                        _corrections[table++] = packed;
                    }
                }
            }
        }

        internal uint CheckContribution(int key) => _contributions[key];

        internal void Solve(ReadOnlySpan<byte> labels, int time, uint syndrome, Span<byte> output)
        {
            uint insideDark = 0, bright = 0;
            for (int index = 0; index < FlexibleCount; index++)
            {
                int arrival = time + Delay(FirstFlexibleSlot + index);
                if (labels[arrival] < Dark)
                    bright |= 1u << index;
                else if (labels[arrival - 1] >= Dark && labels[arrival + 1] >= Dark)
                    insideDark |= 1u << index;
            }
            Apply(bright, insideDark, syndrome, output);
        }

        internal void SolveSegments(ReadOnlySpan<ulong> labels, int time, uint syndrome, Span<byte> output)
        {
            uint insideDark = 0, bright = 0;
            for (int index = 0; index < FlexibleCount; index++)
            {
                int slot = FirstFlexibleSlot + index;
                int arrival = time + Delay(slot);
                ulong packed = labels[arrival];
                if (Segment(packed, slot) != Dark)
                    bright |= 1u << index;
                // Retain the calibrated frame-neighbour test, with an additional
                // check for an edge inside this frame. Slot 28 belongs to C1.
                else if (Segment(packed, slot - 1) == Dark
                    && (slot == SegmentsPerFrame - 1 || Segment(packed, slot + 1) == Dark)
                    && Segment(labels[arrival - 1], slot) == Dark
                    && Segment(labels[arrival + 1], slot) == Dark)
                    insideDark |= 1u << index;
            }
            Apply(bright, insideDark, syndrome, output);
        }

        private void Apply(uint bright, uint insideDark, uint syndrome, Span<byte> output)
        {
            // Move the four C2 corrections into bright frames first, then dark
            // boundaries, and finally dark interiors. Prefer later slots at a tie.
            uint boundary = (MaskCount - 1u) & ~(bright | insideDark);
            uint selected = 0;
            int remaining = CorrectionCount;
            Select(bright, ref selected, ref remaining);
            Select(boundary, ref selected, ref remaining);
            Select(insideDark, ref selected, ref remaining);

            int table = _tableByMask[selected];
            uint correction = _corrections[table + (byte)syndrome]
                ^ _corrections[table + ValuesPerSymbol + (byte)(syndrome >> 8)]
                ^ _corrections[table + 2 * ValuesPerSymbol + (byte)(syndrome >> 16)]
                ^ _corrections[table + 3 * ValuesPerSymbol + (byte)(syndrome >> 24)];
            for (int lane = 0; lane < CorrectionCount; lane++)
            {
                int slot = FirstFlexibleSlot + BitOperations.TrailingZeroCount(selected);
                output[SourceLanes[slot - 4] ^ 1] ^= (byte)(correction >> (8 * lane));
                selected &= selected - 1;
            }
        }

        private static void Select(uint available, ref uint selected, ref int remaining)
        {
            while (available != 0 && remaining > 0)
            {
                uint bit = 1u << BitOperations.Log2(available);
                selected |= bit;
                available ^= bit;
                remaining--;
            }
        }
    }

    private static byte FieldPower(byte value, int power)
    {
        byte result = 1;
        for (; power > 0; power >>= 1, value = Multiply(value, value))
        {
            if ((power & 1) != 0)
                result = Multiply(result, value);
        }
        return result;
    }

    private static byte Multiply(byte left, byte right)
    {
        int product = 0, value = left;
        for (int bits = right; bits != 0; bits >>= 1)
        {
            if ((bits & 1) != 0)
                product ^= value;
            value <<= 1;
            if ((value & 256) != 0)
                value ^= 0x11d;
        }
        return (byte)product;
    }
}
