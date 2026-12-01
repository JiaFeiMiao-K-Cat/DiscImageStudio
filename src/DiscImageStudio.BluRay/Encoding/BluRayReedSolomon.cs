using System.Runtime.Intrinsics;

namespace DiscImageStudio.BluRay.Encoding;

/// <summary>Shortened systematic RS over GF(256), polynomial 0x11d, roots alpha^0 onward.</summary>
public static class BluRayReedSolomon
{
    private static readonly byte[] Exponents = BuildExponents();
    private static readonly byte[] Logarithms = BuildLogarithms();
    private static readonly byte[] Generator4 = BuildGenerator(4);
    private static readonly byte[] Generator32 = BuildGenerator(32);
    private static readonly Vector256<byte>[] Generator32Products = BuildProducts32();

    internal static ReadOnlySpan<Vector256<byte>> LdcPositionProducts => LdcProducts.Table;

    /// <summary>Writes the 4 address-field or 32 LDC/BIS parity bytes in on-disc order.</summary>
    public static void ComputeParity(ReadOnlySpan<byte> information, Span<byte> parity)
    {
        if (parity.Length is not (4 or 32))
            throw new ArgumentException("BD address and LDC/BIS codes use 4 or 32 parity bytes.", nameof(parity));
        if (information.Length == 0 || information.Length + parity.Length > 255)
            throw new ArgumentException("The shortened code word must contain 1..255 symbols.", nameof(information));
        byte[] generator = parity.Length == 4 ? Generator4 : Generator32;
        Span<byte> work = stackalloc byte[255];
        work.Clear();
        information.CopyTo(work);
        if (parity.Length == 32 && Vector256.IsHardwareAccelerated)
        {
            for (int i = 0; i < information.Length; i++)
            {
                ref byte next = ref work[i + 1];
                Vector256<byte> update = Vector256.LoadUnsafe(ref next) ^ Generator32Products[work[i]];
                update.StoreUnsafe(ref next);
            }
        }
        else
        {
            for (int i = 0; i < information.Length; i++)
            {
                byte leading = work[i];
                if (leading == 0) continue;
                for (int coefficient = 1; coefficient < generator.Length; coefficient++)
                    work[i + coefficient] ^= Multiply(leading, generator[coefficient]);
            }
        }
        work.Slice(information.Length, parity.Length).CopyTo(parity);
    }

    private static byte Multiply(byte left, byte right)
        => left == 0 || right == 0 ? (byte)0 : Exponents[Logarithms[left] + Logarithms[right]];

    private static Vector256<byte>[] BuildProducts32()
    {
        var products = new Vector256<byte>[256];
        Span<byte> row = stackalloc byte[32];
        for (int value = 1; value < products.Length; value++)
        {
            for (int coefficient = 0; coefficient < row.Length; coefficient++)
                row[coefficient] = Multiply((byte)value, Generator32[coefficient + 1]);
            products[value] = Vector256.LoadUnsafe(ref row[0]);
        }
        return products;
    }

    private static class LdcProducts
    {
        internal static readonly Vector256<byte>[] Table = Build();

        private static Vector256<byte>[] Build()
        {
            const int informationLength = 216;
            var products = new Vector256<byte>[informationLength * 256];
            Span<byte> information = stackalloc byte[informationLength];
            Span<byte> impulse = stackalloc byte[32];
            Span<byte> scaled = stackalloc byte[32];
            information.Clear();
            // RS parity is linear over GF(256). An impulse gives the contribution of a byte at each position.
            for (int position = 0; position < informationLength; position++)
            {
                information[position] = 1;
                ComputeParity(information, impulse);
                information[position] = 0;
                for (int value = 1; value < 256; value++)
                {
                    for (int coefficient = 0; coefficient < scaled.Length; coefficient++)
                        scaled[coefficient] = Multiply((byte)value, impulse[coefficient]);
                    products[position * 256 + value] = Vector256.LoadUnsafe(ref scaled[0]);
                }
            }
            return products;
        }
    }

    private static byte[] BuildGenerator(int degree)
    {
        byte[] result = [1];
        for (int root = 0; root < degree; root++)
        {
            byte[] next = new byte[result.Length + 1];
            for (int i = 0; i < result.Length; i++)
            {
                next[i] ^= result[i];
                next[i + 1] ^= Multiply(result[i], Exponents[root]);
            }
            result = next;
        }
        return result;
    }

    private static byte[] BuildExponents()
    {
        byte[] result = new byte[510];
        int value = 1;
        for (int i = 0; i < 255; i++)
        {
            result[i] = (byte)value;
            value <<= 1;
            if ((value & 0x100) != 0) value ^= 0x11d;
        }
        for (int i = 255; i < result.Length; i++) result[i] = result[i - 255];
        return result;
    }

    private static byte[] BuildLogarithms()
    {
        byte[] result = new byte[256];
        for (int i = 0; i < 255; i++) result[Exponents[i]] = (byte)i;
        return result;
    }
}
