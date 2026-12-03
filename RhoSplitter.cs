using System.Numerics;

namespace LargePrimeCli;

public sealed class RhoSplitter
{
    private const int BrentBatchSize = 128;
    private const int CancellationCheckMask = 4095;
    private const int DefaultMaxAttempts = 64;
    private const long DefaultMaxR = 1L << 24;

    private readonly IRandomSource _random;
    private readonly int _maxAttempts;
    private readonly long _maxR;

    public RhoSplitter(IRandomSource random, int maxAttempts = DefaultMaxAttempts, long maxR = DefaultMaxR)
    {
        _random = random;
        _maxAttempts = Math.Max(1, maxAttempts);
        _maxR = Math.Max(BrentBatchSize, maxR);
    }

    public BigInteger Split(BigInteger n, CancellationToken cancellationToken)
    {
        return Split(n, cancellationToken, workers: 1);
    }

    public BigInteger Split(BigInteger n, CancellationToken cancellationToken, int workers)
    {
        if (n <= 3)
            return BigInteger.One;

        if (n.IsEven)
            return 2;

        if (n <= ulong.MaxValue)
        {
            ulong u = (ulong)n;
            if (workers <= 1 || u <= 1_000_000_000_000UL)
                return SplitUInt64(u, cancellationToken, _maxAttempts);

            return SplitParallel(n, workers, cancellationToken, (token, attempts) => SplitUInt64(u, token, attempts));
        }

        if (workers <= 1)
            return SplitBigInteger(n, cancellationToken, _maxAttempts);

        return SplitParallel(n, workers, cancellationToken, (token, attempts) => SplitBigInteger(n, token, attempts));
    }

    private BigInteger SplitParallel(
        BigInteger n,
        int workers,
        CancellationToken cancellationToken,
        Func<CancellationToken, int, BigInteger> runWorker)
    {
        int workerCount = Math.Clamp(workers, 1, _maxAttempts);
        int baseAttempts = _maxAttempts / workerCount;
        int extraAttempts = _maxAttempts % workerCount;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = linkedCts.Token;
        var winner = new TaskCompletionSource<BigInteger>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task[] tasks = new Task[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            int workerAttempts = baseAttempts + (i < extraAttempts ? 1 : 0);
            tasks[i] = Task.Run(() =>
            {
                BigInteger divisor = runWorker(token, workerAttempts);
                if (divisor > BigInteger.One && divisor < n)
                {
                    if (winner.TrySetResult(divisor))
                    {
                        try { linkedCts.Cancel(); }
                        catch (ObjectDisposedException) { }
                    }
                }
            }, CancellationToken.None);
        }

        Task.WaitAll(tasks);

        if (winner.Task.IsCompletedSuccessfully)
            return winner.Task.Result;

        cancellationToken.ThrowIfCancellationRequested();
        return BigInteger.One;
    }

    private ulong SplitUInt64(ulong n, CancellationToken cancellationToken, int maxAttempts)
    {
        BigInteger range = n - 1UL;

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
                return 1;

            ulong y = (ulong)NumberTheoryRandom.Below(_random, range) + 1UL;
            ulong c = (ulong)NumberTheoryRandom.Below(_random, range) + 1UL;
            if (c == n - 2UL && n > 3UL)
                c = 1UL;

            ulong g = 1;
            long r = 1;
            ulong x = 0;
            ulong ys = 0;
            bool restart = false;

            while (g == 1)
            {
                if (cancellationToken.IsCancellationRequested)
                    return 1;

                x = y;
                for (long i = 0; i < r; i++)
                {
                    if ((i & CancellationCheckMask) == 0 && cancellationToken.IsCancellationRequested)
                        return 1;
                    y = StepUInt64(y, c, n);
                }

                long k = 0;
                while (k < r && g == 1)
                {
                    if (cancellationToken.IsCancellationRequested)
                        return 1;

                    ys = y;
                    ulong q = 1;
                    long limit = Math.Min(BrentBatchSize, r - k);
                    for (long i = 0; i < limit; i++)
                    {
                        y = StepUInt64(y, c, n);
                        ulong diff = x >= y ? x - y : y - x;
                        q = NumberTheoryMath.MulMod(q, diff, n);
                    }

                    g = NumberTheoryMath.Gcd(q, n);
                    k += BrentBatchSize;
                }

                if (r >= _maxR)
                {
                    restart = true;
                    break;
                }

                r <<= 1;
            }

            if (restart)
                continue;

            if (g == n)
            {
                do
                {
                    if (cancellationToken.IsCancellationRequested)
                        return 1;

                    ys = StepUInt64(ys, c, n);
                    ulong diff = x >= ys ? x - ys : ys - x;
                    g = NumberTheoryMath.Gcd(diff, n);
                }
                while (g == 1);
            }

            if (g > 1 && g < n)
                return g;
        }

        return 1;
    }

    private BigInteger SplitBigInteger(BigInteger n, CancellationToken cancellationToken, int maxAttempts)
    {
        BigInteger range = n - BigInteger.One;
        BigInteger avoidC = n - 2;

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
                return BigInteger.One;

            BigInteger y = NumberTheoryRandom.Below(_random, range) + BigInteger.One;
            BigInteger c = NumberTheoryRandom.Below(_random, range) + BigInteger.One;
            if (c == avoidC && n > 3)
                c = BigInteger.One;

            BigInteger g = BigInteger.One;
            long r = 1;
            BigInteger x = BigInteger.Zero;
            BigInteger ys = BigInteger.Zero;
            bool restart = false;

            while (g == BigInteger.One)
            {
                if (cancellationToken.IsCancellationRequested)
                    return BigInteger.One;

                x = y;
                for (long i = 0; i < r; i++)
                {
                    if ((i & CancellationCheckMask) == 0 && cancellationToken.IsCancellationRequested)
                        return BigInteger.One;
                    y = Step(y, c, n);
                }

                long k = 0;
                while (k < r && g == BigInteger.One)
                {
                    if (cancellationToken.IsCancellationRequested)
                        return BigInteger.One;

                    ys = y;
                    BigInteger q = BigInteger.One;
                    long limit = Math.Min(BrentBatchSize, r - k);
                    for (long i = 0; i < limit; i++)
                    {
                        y = Step(y, c, n);
                        BigInteger diff = x >= y ? x - y : y - x;
                        q = (q * diff) % n;
                    }

                    g = BigInteger.GreatestCommonDivisor(q, n);
                    k += BrentBatchSize;
                }

                if (r >= _maxR)
                {
                    restart = true;
                    break;
                }

                r <<= 1;
            }

            if (restart)
                continue;

            if (g == n)
            {
                do
                {
                    if (cancellationToken.IsCancellationRequested)
                        return BigInteger.One;

                    ys = Step(ys, c, n);
                    BigInteger diff = x >= ys ? x - ys : ys - x;
                    g = BigInteger.GreatestCommonDivisor(diff, n);
                }
                while (g == BigInteger.One);
            }

            if (g > BigInteger.One && g < n)
                return g;
        }

        return BigInteger.One;
    }

    private static ulong StepUInt64(ulong x, ulong c, ulong n)
    {
        return (ulong)(((UInt128)x * x + c) % n);
    }

    private static BigInteger Step(BigInteger x, BigInteger c, BigInteger n)
    {
        return ((x * x) + c) % n;
    }
}
