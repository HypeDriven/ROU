using System.Globalization;
using System.Numerics;

namespace LargePrimeCli;

internal static class NumberTheoryMath
{
    private static readonly ulong[] DeterministicBases64 = [2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37];

    public static int BitLength(BigInteger value)
    {
        return value.Sign <= 0 ? 0 : (int)value.GetBitLength();
    }

    public static BigInteger IntegerSqrt(BigInteger n)
    {
        if (n.Sign < 0)
            throw new ArgumentOutOfRangeException(nameof(n));

        if (n < 2)
            return n;

        BigInteger x = BigInteger.One << ((BitLength(n) + 1) / 2);

        while (true)
        {
            BigInteger y = (x + n / x) >> 1;
            if (y >= x)
                return x;
            x = y;
        }
    }

    public static int IntegerSqrt(long n)
    {
        if (n < 0)
            throw new ArgumentOutOfRangeException(nameof(n));

        if (n == 0)
            return 0;

        long root = (long)Math.Sqrt(n);
        if (root < 1)
            root = 1;

        while (root + 1 <= n / (root + 1))
            root++;
        while (root > n / root)
            root--;

        if (root > int.MaxValue - 1L)
            throw new ArgumentOutOfRangeException(nameof(n), $"sqrt({n:N0}) is {root:N0}, which is too large for the current in-memory base-prime sieve.");

        return (int)root;
    }

    public static BigInteger Mod(BigInteger value, BigInteger modulus)
    {
        BigInteger result = value % modulus;
        return result.Sign < 0 ? result + modulus : result;
    }

    public static ulong MulMod(ulong a, ulong b, ulong modulus)
    {
        return (ulong)(((UInt128)a * b) % modulus);
    }

    public static ulong PowMod(ulong baseValue, ulong exponent, ulong modulus)
    {
        if (modulus == 1)
            return 0;

        ulong result = 1;
        ulong factor = baseValue % modulus;

        while (exponent > 0)
        {
            if ((exponent & 1) != 0)
                result = MulMod(result, factor, modulus);

            factor = MulMod(factor, factor, modulus);
            exponent >>= 1;
        }

        return result;
    }

    public static ulong Gcd(ulong a, ulong b)
    {
        while (b != 0)
        {
            ulong t = a % b;
            a = b;
            b = t;
        }

        return a;
    }

    public static bool IsDeterministicPrime64(ulong n)
    {
        if (n < 2)
            return false;

        foreach (ulong p in DeterministicBases64)
        {
            if (n == p)
                return true;

            if (n % p == 0)
                return false;
        }

        ulong d = n - 1;
        int s = BitOperations.TrailingZeroCount(d);
        d >>= s;

        foreach (ulong a in DeterministicBases64)
        {
            if (a >= n)
                break;

            if (!MillerRabinRound64(n, d, s, a))
                return false;
        }

        return true;
    }

    public static bool MillerRabinBase2_64(ulong n)
    {
        if (n < 2) return false;
        if (n == 2 || n == 3) return true;
        if ((n & 1) == 0) return false;

        ulong d = n - 1;
        int s = BitOperations.TrailingZeroCount(d);
        d >>= s;

        return MillerRabinRound64(n, d, s, 2);
    }

    private static bool MillerRabinRound64(ulong n, ulong d, int s, ulong a)
    {
        ulong x = PowMod(a, d, n);
        if (x == 1 || x == n - 1)
            return true;

        for (int r = 1; r < s; r++)
        {
            x = MulMod(x, x, n);
            if (x == n - 1)
                return true;
        }

        return false;
    }

    public static bool TryParseUnsignedBigInteger(string text, out BigInteger value)
    {
        value = BigInteger.Zero;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> hex = trimmed[2..];
            if (hex.IsEmpty)
                return false;

            // Prepend '0' so high-bit hex digits (8-F) parse as non-negative.
            string unsignedHex = string.Concat("0", hex);
            return BigInteger.TryParse(
                unsignedHex,
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out value);
        }

        if (!BigInteger.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return false;

        return value.Sign >= 0;
    }

    public static string FormatUnsignedHex(BigInteger value)
    {
        if (value.Sign < 0)
            throw new ArgumentOutOfRangeException(nameof(value));

        if (value.IsZero)
            return "0x0";

        string hex = value.ToString("X", CultureInfo.InvariantCulture).TrimStart('0');
        return hex.Length == 0 ? "0x0" : "0x" + hex;
    }
}
