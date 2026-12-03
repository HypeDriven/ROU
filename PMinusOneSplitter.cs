using System.Numerics;

namespace LargePrimeCli;

public sealed class PMinusOneSplitter
{
    private static readonly int[] Bases =
    [
        2, 3, 5, 7, 11, 13, 17, 19,
        23, 29, 31, 37, 41, 43, 47
    ];

    private const int RandomBaseRetries = 4;
    private const int Stage1GcdBatchSize = 128;
    private const int Stage2BatchSize = 128;
    private const int Stage2PrimeSegmentSize = 1_000_000;

    private readonly long[] _stage1Powers;
    private readonly int _stage1Bound;
    private readonly int _stage2Bound;
    private readonly IRandomSource _random;

    public PMinusOneSplitter(long[] stage1Powers, int stage1Bound, int stage2Bound, IRandomSource random)
    {
        _stage1Powers = stage1Powers;
        _stage1Bound = stage1Bound;
        _stage2Bound = stage2Bound;
        _random = random;
    }

    public BigInteger Split(BigInteger n, CancellationToken cancellationToken)
    {
        if (n <= 3)
            return BigInteger.One;

        if (n.IsEven)
            return 2;

        foreach (BigInteger seed in BaseSequence(n))
        {
            cancellationToken.ThrowIfCancellationRequested();

            BigInteger a = seed % n;
            if (a <= BigInteger.One)
                continue;

            BigInteger g = BigInteger.GreatestCommonDivisor(a, n);
            if (g > BigInteger.One && g < n)
                return g;

            BigInteger stage1Result = RunStage1(n, a, out BigInteger stage1Value, out bool collapsedCompletely, cancellationToken);
            if (stage1Result > BigInteger.One && stage1Result < n)
                return stage1Result;

            if (collapsedCompletely)
                continue;

            // If stage 1 did not collapse to 1 (mod n), run differential stage 2 once.
            // Retrying additional bases after a non-collapsing miss is redundant by Fermat's Little Theorem.
            g = Stage2(n, stage1Value, cancellationToken);
            if (g > BigInteger.One && g < n)
                return g;

            return BigInteger.One;
        }

        return BigInteger.One;
    }

    private BigInteger RunStage1(
        BigInteger n,
        BigInteger initialBase,
        out BigInteger finalValue,
        out bool collapsedCompletely,
        CancellationToken cancellationToken)
    {
        BigInteger a = initialBase;
        collapsedCompletely = false;

        int index = 0;
        while (index < _stage1Powers.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int batchStart = index;
            int batchEnd = Math.Min(_stage1Powers.Length, batchStart + Stage1GcdBatchSize);
            BigInteger batchStartValue = a;

            for (int i = batchStart; i < batchEnd; i++)
                a = BigInteger.ModPow(a, _stage1Powers[i], n);

            BigInteger g = BigInteger.GreatestCommonDivisor(a - BigInteger.One, n);
            if (g > BigInteger.One && g < n)
            {
                finalValue = a;
                return g;
            }

            if (g == n)
            {
                BigInteger backtrack = BacktrackStage1Batch(n, batchStartValue, batchStart, batchEnd, cancellationToken);
                if (backtrack > BigInteger.One && backtrack < n)
                {
                    finalValue = a;
                    return backtrack;
                }

                collapsedCompletely = true;
                finalValue = a;
                return BigInteger.One;
            }

            index = batchEnd;
        }

        finalValue = a;
        return BigInteger.One;
    }

    private BigInteger BacktrackStage1Batch(
        BigInteger n,
        BigInteger batchStartValue,
        int batchStart,
        int batchEnd,
        CancellationToken cancellationToken)
    {
        BigInteger current = batchStartValue;

        for (int i = batchStart; i < batchEnd; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            BigInteger previous = current;
            long power = _stage1Powers[i];
            current = BigInteger.ModPow(current, power, n);
            BigInteger g = BigInteger.GreatestCommonDivisor(current - BigInteger.One, n);

            if (g > BigInteger.One && g < n)
                return g;

            if (g == n)
            {
                // If the power is p^e with e > 1, step by p one exponent at a time to separate factors.
                long primeBase = ExtractPrimeBase(power);
                if (primeBase > 0 && primeBase < power)
                {
                    BigInteger stepped = previous;
                    long remaining = power;
                    while (remaining > 1)
                    {
                        stepped = BigInteger.ModPow(stepped, primeBase, n);
                        BigInteger stepGcd = BigInteger.GreatestCommonDivisor(stepped - BigInteger.One, n);
                        if (stepGcd > BigInteger.One && stepGcd < n)
                            return stepGcd;
                        if (stepGcd == n)
                            break;
                        remaining /= primeBase;
                    }
                }

                return BigInteger.One;
            }
        }

        return BigInteger.One;
    }

    private static long ExtractPrimeBase(long primePower)
    {
        if ((primePower & 1L) == 0)
            return 2;

        long limit = NumberTheoryMath.IntegerSqrt(primePower);
        for (long d = 3; d <= limit; d += 2)
        {
            if (primePower % d == 0)
                return d;
        }

        return primePower;
    }

    private BigInteger Stage2(BigInteger n, BigInteger stage1Value, CancellationToken cancellationToken)
    {
        if (_stage2Bound <= _stage1Bound)
            return BigInteger.One;

        BigInteger baseSquared = (stage1Value * stage1Value) % n;
        var gapPowers = new Dictionary<int, BigInteger>(64) { [2] = baseSquared };
        int maxCachedGap = 2;

        BigInteger GetEvenGapPower(int gap)
        {
            if (gapPowers.TryGetValue(gap, out BigInteger cached))
                return cached;

            BigInteger current = gapPowers[maxCachedGap];
            for (int d = maxCachedGap + 2; d <= gap; d += 2)
            {
                current = (current * baseSquared) % n;
                gapPowers[d] = current;
            }

            maxCachedGap = gap;
            return current;
        }

        BigInteger product = BigInteger.One;
        var batchGaps = new List<int>(Stage2BatchSize);
        BigInteger batchStartCur = BigInteger.Zero;
        BigInteger cur = BigInteger.Zero;
        int prevQ = 0;

        foreach (int q in PrimeUtilities.EnumeratePrimesSegmented(_stage1Bound, _stage2Bound, Stage2PrimeSegmentSize))
        {
            cancellationToken.ThrowIfCancellationRequested();

            int gap;
            if (prevQ == 0)
            {
                cur = BigInteger.ModPow(stage1Value, q, n);
                gap = 0;
            }
            else
            {
                gap = q - prevQ;
                if ((gap & 1) == 0 && gap > 0)
                {
                    cur = (cur * GetEvenGapPower(gap)) % n;
                }
                else
                {
                    cur = BigInteger.ModPow(stage1Value, q, n);
                    gap = -q;
                }
            }

            if (batchGaps.Count == 0)
                batchStartCur = cur;

            batchGaps.Add(gap);
            prevQ = q;

            BigInteger term = cur.IsZero ? n - BigInteger.One : cur - BigInteger.One;
            product = (product * term) % n;

            if (batchGaps.Count == Stage2BatchSize)
            {
                BigInteger g = CheckStage2Batch(n, stage1Value, product, batchStartCur, batchGaps, GetEvenGapPower, cancellationToken);
                if (g > BigInteger.One && g < n)
                    return g;

                batchGaps.Clear();
                product = BigInteger.One;
            }
        }

        if (batchGaps.Count > 0)
        {
            BigInteger g = CheckStage2Batch(n, stage1Value, product, batchStartCur, batchGaps, GetEvenGapPower, cancellationToken);
            if (g > BigInteger.One && g < n)
                return g;
        }

        return BigInteger.One;
    }

    private static BigInteger CheckStage2Batch(
        BigInteger n,
        BigInteger stage1Value,
        BigInteger product,
        BigInteger batchStartCur,
        IReadOnlyList<int> batchGaps,
        Func<int, BigInteger> getEvenGapPower,
        CancellationToken cancellationToken)
    {
        BigInteger g = BigInteger.GreatestCommonDivisor(product, n);
        if (g > BigInteger.One && g < n)
            return g;

        if (g == n)
        {
            BigInteger cur = batchStartCur;
            for (int i = 0; i < batchGaps.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (i > 0)
                {
                    int gap = batchGaps[i];
                    cur = gap > 0
                        ? (cur * getEvenGapPower(gap)) % n
                        : BigInteger.ModPow(stage1Value, -gap, n);
                }

                BigInteger term = cur.IsZero ? n - BigInteger.One : cur - BigInteger.One;
                BigInteger fallback = BigInteger.GreatestCommonDivisor(term, n);
                if (fallback > BigInteger.One && fallback < n)
                    return fallback;
            }
        }

        return BigInteger.One;
    }

    private IEnumerable<BigInteger> BaseSequence(BigInteger n)
    {
        foreach (int b in Bases)
            yield return b;

        for (int i = 0; i < RandomBaseRetries; i++)
        {
            if (n <= 5)
                yield break;

            yield return NumberTheoryRandom.Below(_random, n - 3) + 2;
        }
    }
}
