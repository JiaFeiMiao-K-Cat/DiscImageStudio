namespace DiscImageStudio.BluRay.Encoding;

/// <summary>BD-R and BD-RE additive data-frame scrambler (ISO/IEC 30190 and 30192, §13.4).</summary>
public static class BluRayScrambler
{
    private const int SeedBit = 0x8000;
    private static readonly (ushort[] Offsets, byte[] Bytes) MaskCycle = BuildMaskCycle();

    /// <summary>PSN bits 19..5 seed s14..s0; s15 is one. All 32 frames in a cluster share a mask.</summary>
    public static byte[] CreateMask(uint physicalSectorNumber, int length = BluRayEdc.DataFrameBytes)
    {
        if (length < 0 || length > BluRayEdc.DataFrameBytes)
            throw new ArgumentOutOfRangeException(nameof(length));
        byte[] mask = new byte[length];
        FillMask(physicalSectorNumber, mask);
        return mask;
    }

    public static void FillMask(uint physicalSectorNumber, Span<byte> destination)
    {
        if (destination.Length > BluRayEdc.DataFrameBytes)
            throw new ArgumentException("A scrambling sequence cannot exceed one 2052-byte data frame.", nameof(destination));
        GetMask(physicalSectorNumber)[..destination.Length].CopyTo(destination);
    }

    internal static ReadOnlySpan<byte> GetMask(uint physicalSectorNumber)
        => MaskCycle.Bytes.AsSpan(MaskCycle.Offsets[(physicalSectorNumber >> 5) & (SeedBit - 1)],
            BluRayEdc.DataFrameBytes);

    /// <summary>Scrambling and descrambling are the same XOR operation, starting at frame byte zero.</summary>
    public static void Transform(Span<byte> data, uint physicalSectorNumber)
    {
        if (data.Length > BluRayEdc.DataFrameBytes)
            throw new ArgumentException("Transform one data frame at a time.", nameof(data));
        ReadOnlySpan<byte> mask = GetMask(physicalSectorNumber);
        for (int i = 0; i < data.Length; i++) data[i] ^= mask[i];
    }

    private static (ushort[] Offsets, byte[] Bytes) BuildMaskCycle()
    {
        // Advancing one byte visits all nonzero LFSR states in one cycle.
        // Only states with the high bit set can be initial seeds. Repeat the
        // start at the end so even a mask crossing the cycle is contiguous.
        const int period = ushort.MaxValue;
        var offsets = new ushort[SeedBit];
        var bytes = new byte[period + BluRayEdc.DataFrameBytes - 1];
        ushort state = 1;
        for (int index = 0; index < period; index++)
        {
            if (index != 0 && state == 1)
                throw new InvalidOperationException("Unexpected Blu-ray scrambler period.");
            if ((state & SeedBit) != 0)
                offsets[state & (SeedBit - 1)] = (ushort)index;
            bytes[index] = (byte)state;
            state = AdvanceByte(state);
        }
        if (state != 1)
            throw new InvalidOperationException("Unexpected Blu-ray scrambler period.");
        bytes.AsSpan(0, BluRayEdc.DataFrameBytes - 1).CopyTo(bytes.AsSpan(period));
        return (offsets, bytes);
    }

    private static ushort AdvanceByte(ushort state)
    {
        for (int bit = 0; bit < 8; bit++)
        {
            int feedback = ((state >> 15) ^ (state >> 14) ^ (state >> 12) ^ (state >> 3)) & 1;
            state = (ushort)((state << 1) | feedback);
        }
        return state;
    }
}
