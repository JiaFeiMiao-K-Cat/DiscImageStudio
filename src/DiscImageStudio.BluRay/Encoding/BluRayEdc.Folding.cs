using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace DiscImageStudio.BluRay.Encoding;

public static partial class BluRayEdc
{
    private static readonly Vector128<byte> ReverseBytes = Vector128.Create(
        (byte)15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0);
    private static readonly Vector128<ulong> FoldOne = FoldPowers(128);
    private static readonly Vector128<ulong> FoldFour = FoldPowers(512);

    // Interpret each 16-byte word as an MSB-first polynomial. Replacing x^n
    // by its remainder preserves the EDC, before the final 32-bit reduction.
    private static Vector128<ulong> FoldPowers(int exponent)
    {
        uint power = 1, lower = 0;
        for (int bit = 1; bit <= exponent + 64; bit++)
        {
            power = (power << 1) ^ ((power >> 31) != 0 ? Polynomial : 0u);
            if (bit == exponent) lower = power;
        }
        return Vector128.Create((ulong)lower, power);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> Fold(Vector128<ulong> word, Vector128<ulong> factors) =>
        Pclmulqdq.CarrylessMultiply(word, factors, 0x00) ^ Pclmulqdq.CarrylessMultiply(word, factors, 0x11);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> LoadWord(ref byte first, int at) =>
        Ssse3.Shuffle(Vector128.LoadUnsafe(ref first, (nuint)at), ReverseBytes).AsUInt64();

    private static uint ComputeFolded(ReadOnlySpan<byte> data)
    {
        ref byte first = ref MemoryMarshal.GetReference(data);
        var a = LoadWord(ref first, 0);
        var b = LoadWord(ref first, 16);
        var c = LoadWord(ref first, 32);
        var d = LoadWord(ref first, 48);
        int offset = 64;
        for (; offset <= data.Length - 64; offset += 64)
        {
            a = Fold(a, FoldFour) ^ LoadWord(ref first, offset);
            b = Fold(b, FoldFour) ^ LoadWord(ref first, offset + 16);
            c = Fold(c, FoldFour) ^ LoadWord(ref first, offset + 32);
            d = Fold(d, FoldFour) ^ LoadWord(ref first, offset + 48);
        }
        var last = Fold(Fold(Fold(a, FoldOne) ^ b, FoldOne) ^ c, FoldOne) ^ d;
        for (; offset <= data.Length - 16; offset += 16)
            last = Fold(last, FoldOne) ^ LoadWord(ref first, offset);
        Span<byte> finalWord = stackalloc byte[16];
        Ssse3.Shuffle(last.AsByte(), ReverseBytes).CopyTo(finalWord);
        uint remainder = ComputeByTable(finalWord, 0);
        return ComputeByTable(data[offset..], remainder);
    }
}
