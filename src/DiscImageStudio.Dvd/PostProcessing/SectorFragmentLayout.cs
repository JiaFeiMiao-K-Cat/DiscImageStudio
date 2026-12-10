namespace DiscImageStudio.Dvd.PostProcessing;

internal readonly struct SectorLocation(uint lba, int ordinal, uint layoutSeed = 0)
{
    internal uint Lba { get; } = lba;
    internal int Ordinal { get; } = ordinal;
    internal uint LayoutSeed { get; } = layoutSeed;
}

/// <summary>Index a reproducible sequence of non-overlapping byte ranges in one or two DVD sectors.</summary>
internal readonly struct SectorFragmentLayout
{
    private readonly int _fragmentBytes;
    private readonly int _slots;
    private readonly int _firstSlot;
    private readonly int _step;
    private readonly int _leadingBytes;

    internal static int SlotCount(int fragmentBytes, bool crossSector)
        => crossSector ? (2 * WhiteCodec.Sector - fragmentBytes + 1) / fragmentBytes
            : WhiteCodec.Sector / fragmentBytes;

    internal SectorFragmentLayout(int fragmentBytes, uint seed, bool crossSector)
    {
        _fragmentBytes = fragmentBytes;
        _slots = SlotCount(fragmentBytes, crossSector);
        if (crossSector && fragmentBytes > 1)
        {
            // The first complete fragment straddles the physical sector boundary.
            int minimum = _slots == 1 ? WhiteCodec.Sector - fragmentBytes + 1 : 0;
            int leading = minimum + (int)(seed % (uint)(fragmentBytes - minimum));
            if ((WhiteCodec.Sector - leading) % fragmentBytes == 0)
                leading = (leading + 1) % fragmentBytes;
            _leadingBytes = leading;
            _firstSlot = (WhiteCodec.Sector - leading) / fragmentBytes;
        }
        else
        {
            _leadingBytes = (int)(seed % (uint)(WhiteCodec.Sector % fragmentBytes + 1));
            _firstSlot = (int)((seed >> 11) % (uint)_slots);
        }
        int step = (int)((seed >> 21) % (uint)_slots) + 1;
        while (GreatestCommonDivisor(step, _slots) != 1)
            step = step % _slots + 1;
        _step = step;
    }

    internal int Offset(int fragmentOrdinal)
        => _leadingBytes + (_firstSlot + fragmentOrdinal * _step) % _slots * _fragmentBytes;

    private static int GreatestCommonDivisor(int a, int b)
    {
        while (b != 0)
        {
            int remainder = a % b;
            a = b;
            b = remainder;
        }
        return a;
    }
}
