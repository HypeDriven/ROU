using System.Numerics;

namespace LargePrimeCli;

public interface IPrimalityTest
{
    bool IsProbablePrime(BigInteger n, int rounds = 32);
}

public sealed class MillerRabinPrimalityTest : IPrimalityTest
{
    private static readonly int[] SmallPrimes = [2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37];
    private readonly IRandomSource _random;

    public MillerRabinPrimalityTest(IRandomSource random)
    {
        _random = random;
    }

    public bool IsProbablePrime(BigInteger n, int rounds = 32)
    {
        if (n < 2) return false;
        if (n <= ulong.MaxValue)
            return NumberTheoryMath.IsDeterministicPrime64((ulong)n);

        foreach (int p in SmallPrimes)
        {
            if (n % p == 0)
                return false;
        }

        BigInteger d = n - 1;
        int s = 0;
        while (d.IsEven)
        {
            d >>= 1;
            s++;
        }

        BigInteger range = n - 3;
        for (int i = 0; i < rounds; i++)
        {
            BigInteger a = NumberTheoryRandom.Below(_random, range) + 2;
            if (!MillerRabinRound(n, d, s, a))
                return false;
        }

        return true;
    }

    internal static bool MillerRabinBase2(BigInteger n)
    {
        if (n < 2) return false;
        if (n <= ulong.MaxValue)
            return NumberTheoryMath.MillerRabinBase2_64((ulong)n);
        if (n.IsEven) return false;

        BigInteger d = n - 1;
        int s = 0;
        while (d.IsEven)
        {
            d >>= 1;
            s++;
        }

        return MillerRabinRound(n, d, s, 2);
    }

    private static bool MillerRabinRound(BigInteger n, BigInteger d, int s, BigInteger a)
    {
        a %= n;
        if (a < 2)
            return true;

        BigInteger x = BigInteger.ModPow(a, d, n);

        if (x == 1 || x == n - 1)
            return true;

        for (int r = 1; r < s; r++)
        {
            x = (x * x) % n;
            if (x == n - 1)
                return true;
        }

        return false;
    }
}

public sealed class BailliePswPrimalityTest : IPrimalityTest
{
    private static readonly int[] SmallPrimes = [2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37];

    public bool IsProbablePrime(BigInteger n, int rounds = 32)
    {
        if (n < 2) return false;

        foreach (int p in SmallPrimes)
        {
            if (n == p) return true;
            if (n % p == 0) return false;
        }

        if (!MillerRabinPrimalityTest.MillerRabinBase2(n))
            return false;

        if (IsPerfectSquare(n))
            return false;

        return IsStrongLucasSelfridgeProbablePrime(n);
    }

    private static bool IsStrongLucasSelfridgeProbablePrime(BigInteger n)
    {
        long d = 5;
        int sign = 1;

        while (true)
        {
            int jacobi = Jacobi(d, n);
            if (jacobi == -1)
                break;
            if (jacobi == 0)
                return Math.Abs(d) == n;

            sign = -sign;
            d = sign > 0 ? -d + 2 : -d - 2;
        }

        BigInteger p = BigInteger.One;
        BigInteger q = (1 - d) / 4;
        BigInteger discriminant = d;

        BigInteger m = n + 1;
        int s = 0;
        while (m.IsEven)
        {
            m >>= 1;
            s++;
        }

        (BigInteger u, BigInteger v, BigInteger qk) = LucasSequence(n, p, q, discriminant, m);
        if (u.IsZero || v.IsZero)
            return true;

        for (int r = 1; r < s; r++)
        {
            v = NumberTheoryMath.Mod(v * v - 2 * qk, n);
            qk = NumberTheoryMath.Mod(qk * qk, n);
            if (v.IsZero)
                return true;
        }

        return false;
    }

    private static (BigInteger U, BigInteger V, BigInteger Qk) LucasSequence(
        BigInteger modulus,
        BigInteger p,
        BigInteger q,
        BigInteger discriminant,
        BigInteger k)
    {
        BigInteger u = BigInteger.Zero;
        BigInteger v = 2;
        BigInteger qk = BigInteger.One;

        int bitLength = NumberTheoryMath.BitLength(k);
        if (bitLength == 0)
            return (u, v, qk);

        int byteCount = (bitLength + 7) / 8;
        byte[]? rented = byteCount > 128 ? new byte[byteCount] : null;
        Span<byte> bytes = rented is not null ? rented : stackalloc byte[byteCount];
        k.TryWriteBytes(bytes, out int written, isUnsigned: true, isBigEndian: true);

        int firstBitOffset = (written * 8) - bitLength;
        for (int bitIndex = firstBitOffset; bitIndex < written * 8; bitIndex++)
        {
            u = NumberTheoryMath.Mod(u * v, modulus);
            v = NumberTheoryMath.Mod(v * v - 2 * qk, modulus);
            qk = NumberTheoryMath.Mod(qk * qk, modulus);

            bool isSet = (bytes[bitIndex >> 3] & (1 << (7 - (bitIndex & 7)))) != 0;
            if (isSet)
            {
                BigInteger nextU = p * u + v;
                BigInteger nextV = discriminant * u + p * v;

                if (!nextU.IsEven)
                    nextU += modulus;
                if (!nextV.IsEven)
                    nextV += modulus;

                u = NumberTheoryMath.Mod(nextU >> 1, modulus);
                v = NumberTheoryMath.Mod(nextV >> 1, modulus);
                qk = NumberTheoryMath.Mod(qk * q, modulus);
            }
        }

        return (u, v, qk);
    }

    private static int Jacobi(BigInteger a, BigInteger n)
    {
        if (n <= 0 || n.IsEven)
            throw new ArgumentOutOfRangeException(nameof(n));

        a = NumberTheoryMath.Mod(a, n);
        int result = 1;

        while (!a.IsZero)
        {
            while (a.IsEven)
            {
                a >>= 1;
                int nMod8 = (int)(n & 7);
                if (nMod8 == 3 || nMod8 == 5)
                    result = -result;
            }

            (a, n) = (n, a);
            if (((int)(a & 3)) == 3 && ((int)(n & 3)) == 3)
                result = -result;
            a %= n;
        }

        return n == BigInteger.One ? result : 0;
    }

    private static bool IsPerfectSquare(BigInteger n)
    {
        if (n.Sign < 0)
            return false;

        BigInteger root = NumberTheoryMath.IntegerSqrt(n);
        return root * root == n;
    }
}
