using System.Numerics;

namespace LargePrimeCli;

public sealed class LargePrimeSearcher
{
    private readonly int[] _smallKnownPrimes;
    private readonly IRandomSource _random;
    private readonly WheelCandidateGenerator _wheel = new();

    public LargePrimeSearcher(
        IEnumerable<int> smallKnownPrimes,
        IEnumerable<BigInteger>? largeKnownPrimes = null,
        IRandomSource? random = null)
    {
        _smallKnownPrimes = smallKnownPrimes
            .Where(p => p >= 2)
            .Distinct()
            .OrderBy(p => p)
            .ToArray();

        if (_smallKnownPrimes.Length == 0 || _smallKnownPrimes[0] != 2)
            throw new ArgumentException("smallKnownPrimes must include 2.");

        // Large primes (> int.MaxValue) are intentionally not used as trial divisors for
        // candidate generation because Miller-Rabin is vastly faster than dividing by huge lists.
        _ = largeKnownPrimes;
        _random = random ?? new CryptographicRandomSource();
    }

    public async Task<BigInteger> FindPrimeAsync(
        int bits,
        int millerRabinRounds = 64,
        CancellationToken cancellationToken = default)
    {
        if (bits < 16)
            throw new ArgumentOutOfRangeException(nameof(bits), "Bit length must be at least 16.");

        cancellationToken.ThrowIfCancellationRequested();

        if (bits <= 62)
            return FindSmallPrime(bits, cancellationToken);

        int qBits = (bits / 2) + 2;

        BigInteger q = await FindPrimeAsync(
            qBits,
            millerRabinRounds,
            cancellationToken).ConfigureAwait(false);

        return await FindPocklingtonPrimeAsync(
            bits,
            q,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<BigInteger> FindPocklingtonPrimeAsync(
        int bits,
        BigInteger q,
        CancellationToken cancellationToken)
    {
        BigInteger minN = BigInteger.One << (bits - 1);
        BigInteger maxN = (BigInteger.One << bits) - BigInteger.One;
        BigInteger twoQ = q << 1;

        BigInteger kMin = (minN - BigInteger.One + twoQ - BigInteger.One) / twoQ;
        if (kMin < BigInteger.One)
            kMin = BigInteger.One;

        BigInteger kMax = (maxN - BigInteger.One) / twoQ;
        BigInteger pocklingtonMaxK = ((q * q) - 2) / twoQ;
        if (kMax > pocklingtonMaxK)
            kMax = pocklingtonMaxK;

        if (kMin > kMax)
            throw new InvalidOperationException($"No valid multiplier range exists for {bits}-bit Pocklington prime with q={q}.");

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = linkedCts.Token;
        var winner = new TaskCompletionSource<BigInteger>(TaskCreationOptions.RunContinuationsAsynchronously);

        int workers = Environment.ProcessorCount;
        var tasks = new Task[workers];

        for (int i = 0; i < workers; i++)
        {
            tasks[i] = Task.Run(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    BigInteger k = NumberTheoryRandom.InRange(_random, kMin, kMax);
                    BigInteger n = (k * twoQ) + BigInteger.One;

                    if (NumberTheoryMath.BitLength(n) != bits)
                        continue;

                    if (!PassesSmallPrimeFilters(n))
                        continue;

                    // One fast base-2 Miller-Rabin round eliminates composites cheaply before
                    // ProvePrimePocklington deterministically certifies primality.
                    if (!MillerRabinPrimalityTest.MillerRabinBase2(n))
                        continue;

                    if (!ProvePrimePocklington(n, q))
                        continue;

                    if (winner.TrySetResult(n))
                    {
                        try
                        {
                            linkedCts.Cancel();
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    }

                    return;
                }
            }, CancellationToken.None);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);

        if (winner.Task.IsCompletedSuccessfully)
            return winner.Task.Result;

        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("Prime search ended without finding a prime.");
    }

    internal static bool ProvePrimePocklington(BigInteger n, BigInteger q)
    {
        if (n < 2 || q < 2)
            return false;

        if ((n - BigInteger.One) % q != 0)
            return false;

        if (q * q <= n)
            return false;

        BigInteger nMinusOne = n - BigInteger.One;
        BigInteger quotient = nMinusOne / q;

        for (int a = 2; a < 100; a++)
        {
            BigInteger witness = a;

            if (BigInteger.ModPow(witness, nMinusOne, n) != BigInteger.One)
                continue;

            BigInteger test = BigInteger.ModPow(witness, quotient, n) - BigInteger.One;
            if (BigInteger.GreatestCommonDivisor(test, n) == BigInteger.One)
                return true;
        }

        return false;
    }

    private bool PassesSmallPrimeFilters(BigInteger n)
    {
        foreach (int p in _smallKnownPrimes)
        {
            if (n == p)
                return true;

            if (n % p == 0)
                return false;
        }

        return true;
    }

    private BigInteger FindSmallPrime(int bits, CancellationToken cancellationToken)
    {
        ulong min = 1UL << (bits - 1);
        ulong max = (1UL << bits) - 1UL;
        BigInteger range = (BigInteger)(max - min) + BigInteger.One;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ulong start = min + (ulong)NumberTheoryRandom.Below(_random, range);
            foreach (ulong candidate in _wheel.GenerateUInt64(start, cancellationToken))
            {
                if (candidate > max)
                    break;

                if (NumberTheoryMath.IsDeterministicPrime64(candidate))
                    return candidate;
            }
        }
    }

    internal static bool IsDeterministicPrime64(ulong n) => NumberTheoryMath.IsDeterministicPrime64(n);
}
