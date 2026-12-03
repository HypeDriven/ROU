using System.Numerics;

namespace LargePrimeCli;

internal static class NumberTheoryRandom
{
    public static BigInteger Below(IRandomSource random, BigInteger maxExclusive)
    {
        if (maxExclusive <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive));

        if (maxExclusive == BigInteger.One)
            return BigInteger.Zero;

        BigInteger maxInclusive = maxExclusive - BigInteger.One;
        int bits = (int)maxInclusive.GetBitLength();
        int byteLength = (bits + 7) / 8;
        int excessBits = byteLength * 8 - bits;
        byte topMask = (byte)(0xFF >> excessBits);

        byte[]? rented = byteLength > 128 ? new byte[byteLength] : null;
        Span<byte> bytes = rented is not null ? rented : stackalloc byte[byteLength];

        while (true)
        {
            random.FillBytes(bytes);
            bytes[0] &= topMask;

            BigInteger value = new(bytes, isUnsigned: true, isBigEndian: true);
            if (value < maxExclusive)
                return value;
        }
    }

    public static BigInteger InRange(IRandomSource random, BigInteger minInclusive, BigInteger maxInclusive)
    {
        if (minInclusive > maxInclusive)
            throw new ArgumentOutOfRangeException(nameof(minInclusive));

        BigInteger span = maxInclusive - minInclusive + BigInteger.One;
        return minInclusive + Below(random, span);
    }
}
