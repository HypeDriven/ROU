using System.Numerics;

namespace LargePrimeCli;

public sealed class TrialDivider
{
    private const int CancellationCheckInterval = 1024;

    private readonly int[] _smallPrimes;
    private readonly BigInteger[] _largePrimes;
    private readonly string? _memoryMappedLargePrimeCachePath;
    private readonly BigInteger _largePrimeLimit;

    public TrialDivider(
        int[] smallPrimes,
        BigInteger[] largePrimes,
        string? memoryMappedLargePrimeCachePath,
        BigInteger largePrimeLimit)
    {
        _smallPrimes = smallPrimes;
        _largePrimes = largePrimes;
        _memoryMappedLargePrimeCachePath = memoryMappedLargePrimeCachePath;
        _largePrimeLimit = largePrimeLimit;
    }

    public BigInteger Divide(BigInteger n, Action<BigInteger, string> addFactor, CancellationToken cancellationToken)
    {
        if (n <= BigInteger.One)
            return n;

        n = DivideBySmallPrimes(n, addFactor, cancellationToken);
        if (n <= BigInteger.One)
            return n;

        return DivideByLargePrimes(n, addFactor, cancellationToken);
    }

    private BigInteger DivideBySmallPrimes(BigInteger n, Action<BigInteger, string> addFactor, CancellationToken cancellationToken)
    {
        if (n <= ulong.MaxValue)
            return DivideUInt64BySmallPrimes((ulong)n, addFactor, cancellationToken);

        BigInteger limit = NumberTheoryMath.IntegerSqrt(n);

        for (int i = 0; i < _smallPrimes.Length; i++)
        {
            if ((i & (CancellationCheckInterval - 1)) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            int p = _smallPrimes[i];
            if (p > limit)
                break;

            BigInteger bp = p;
            (BigInteger quotient, BigInteger remainder) = BigInteger.DivRem(n, bp);
            if (!remainder.IsZero)
                continue;

            do
            {
                addFactor(bp, "Prime factor from small-prime input");
                n = quotient;
                if (n <= ulong.MaxValue)
                    return DivideUInt64BySmallPrimes((ulong)n, addFactor, cancellationToken, startIndex: i);

                (quotient, remainder) = BigInteger.DivRem(n, bp);
            }
            while (remainder.IsZero);

            if (n == BigInteger.One)
                break;

            limit = NumberTheoryMath.IntegerSqrt(n);
        }

        return n;
    }

    private BigInteger DivideUInt64BySmallPrimes(
        ulong n,
        Action<BigInteger, string> addFactor,
        CancellationToken cancellationToken,
        int startIndex = 0)
    {
        if (n <= 1)
            return n;

        ulong limit = (ulong)NumberTheoryMath.IntegerSqrt(n);

        for (int i = startIndex; i < _smallPrimes.Length; i++)
        {
            if ((i & (CancellationCheckInterval - 1)) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            ulong p = (ulong)_smallPrimes[i];
            if (p > limit)
                break;

            if (n % p != 0)
                continue;

            BigInteger bp = p;
            do
            {
                addFactor(bp, "Prime factor from small-prime input");
                n /= p;
            }
            while (n % p == 0);

            if (n == 1)
                break;

            limit = (ulong)NumberTheoryMath.IntegerSqrt(n);
        }

        return n;
    }

    private BigInteger DivideByLargePrimes(BigInteger n, Action<BigInteger, string> addFactor, CancellationToken cancellationToken)
    {
        BigInteger limit = NumberTheoryMath.IntegerSqrt(n);
        if (limit <= int.MaxValue && _largePrimes.Length == 0)
            return n;

        BigInteger effectiveLimit = BigInteger.Min(limit, _largePrimeLimit);
        int count = 0;

        foreach (BigInteger p in EnumerateLargePrimeInputs(effectiveLimit))
        {
            if ((count++ & (CancellationCheckInterval - 1)) == 0)
                cancellationToken.ThrowIfCancellationRequested();

            if (p > limit)
                break;

            (BigInteger quotient, BigInteger remainder) = BigInteger.DivRem(n, p);
            if (!remainder.IsZero)
                continue;

            do
            {
                addFactor(p, "Prime factor from large-prime input");
                n = quotient;
                if (n == BigInteger.One)
                    return n;

                (quotient, remainder) = BigInteger.DivRem(n, p);
            }
            while (remainder.IsZero);

            limit = NumberTheoryMath.IntegerSqrt(n);
            if (limit <= int.MaxValue)
                break;
        }

        return n;
    }

    private IEnumerable<BigInteger> EnumerateLargePrimeInputs(BigInteger maxPrime)
    {
        foreach (BigInteger prime in _largePrimes)
            yield return prime;

        if (!string.IsNullOrWhiteSpace(_memoryMappedLargePrimeCachePath) && maxPrime > int.MaxValue)
        {
            foreach (BigInteger prime in PrimeUtilities.EnumerateLargePrimesMemoryMapped(
                _memoryMappedLargePrimeCachePath,
                maxPrime))
            {
                yield return prime;
            }
        }
    }
}
