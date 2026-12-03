using System.Numerics;

namespace LargePrimeCli;

public sealed class EcmSplitter
{
    private const int DefaultSmallB1 = 2_000;
    private const int DefaultMediumB1 = 10_000;
    private const int DefaultCurves = 16;

    private static readonly long[] SmallSchedule = PMinusOneRootScheduleCache.Build(DefaultSmallB1);
    private static readonly long[] MediumSchedule = PMinusOneRootScheduleCache.Build(DefaultMediumB1);

    private readonly IRandomSource _random;
    private readonly int _curves;

    public EcmSplitter(IRandomSource random, int curves = DefaultCurves)
    {
        _random = random;
        _curves = Math.Max(1, curves);
    }

    public BigInteger Split(BigInteger n, CancellationToken cancellationToken, int workers = 1)
    {
        if (n <= 3)
            return BigInteger.One;

        if (n.IsEven)
            return 2;

        if (n % 3 == 0)
            return 3;

        int bits = NumberTheoryMath.BitLength(n);
        long[] schedule = bits <= 96 ? SmallSchedule : MediumSchedule;
        int effectiveWorkers = Math.Clamp(workers, 1, _curves);

        if (effectiveWorkers == 1)
        {
            for (int curve = 0; curve < _curves; curve++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                BigInteger factor = RunCurve(n, schedule, cancellationToken);
                if (factor > BigInteger.One && factor < n)
                    return factor;
            }

            return BigInteger.One;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = linkedCts.Token;
        var winner = new TaskCompletionSource<BigInteger>(TaskCreationOptions.RunContinuationsAsynchronously);
        int nextCurve = 0;

        Task[] tasks = new Task[effectiveWorkers];
        for (int i = 0; i < effectiveWorkers; i++)
        {
            tasks[i] = Task.Run(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    int curve = Interlocked.Increment(ref nextCurve) - 1;
                    if (curve >= _curves)
                        return;

                    BigInteger factor = RunCurve(n, schedule, token);
                    if (factor > BigInteger.One && factor < n)
                    {
                        if (winner.TrySetResult(factor))
                        {
                            try { linkedCts.Cancel(); }
                            catch (ObjectDisposedException) { }
                        }
                        return;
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

    private BigInteger RunCurve(BigInteger n, long[] schedule, CancellationToken cancellationToken)
    {
        if (n <= 7)
            return BigInteger.One;

        // Suyama parameterization for Montgomery curve B*y^2 = x^3 + A*x^2 + x (mod n).
        BigInteger sigma = NumberTheoryRandom.InRange(_random, 6, n - BigInteger.One);
        BigInteger u = NumberTheoryMath.Mod((sigma * sigma) - 5, n);
        BigInteger v = NumberTheoryMath.Mod(sigma << 2, n);

        BigInteger u3 = BigInteger.ModPow(u, 3, n);
        BigInteger v3 = BigInteger.ModPow(v, 3, n);
        BigInteger diff = NumberTheoryMath.Mod(v - u, n);
        BigInteger diff3 = BigInteger.ModPow(diff, 3, n);

        BigInteger numerator = NumberTheoryMath.Mod(diff3 * ((3 * u) + v), n);
        BigInteger denominator = NumberTheoryMath.Mod((16 * u3) * v, n);

        if (!TryModInverse(denominator, n, out BigInteger invDenom, out BigInteger gcd))
            return gcd > BigInteger.One && gcd < n ? gcd : BigInteger.One;

        BigInteger a24 = (numerator * invDenom) % n;
        (BigInteger x, BigInteger z) = (u3, v3);

        for (int i = 0; i < schedule.Length; i++)
        {
            if ((i & 63) == 0 && cancellationToken.IsCancellationRequested)
                return BigInteger.One;

            (x, z) = ScalarMultiply((ulong)schedule[i], x, z, a24, n);

            if ((i & 63) == 63 || i == schedule.Length - 1)
            {
                BigInteger g = BigInteger.GreatestCommonDivisor(z, n);
                if (g > BigInteger.One && g < n)
                    return g;

                if (g == n)
                    return BigInteger.One;
            }
        }

        return BigInteger.One;
    }

    private static (BigInteger X, BigInteger Z) ScalarMultiply(
        ulong k,
        BigInteger px,
        BigInteger pz,
        BigInteger a24,
        BigInteger n)
    {
        if (k == 1)
            return (px, pz);

        (BigInteger r0x, BigInteger r0z) = (px, pz);
        (BigInteger r1x, BigInteger r1z) = PointDouble(px, pz, a24, n);

        int highestBit = 63 - BitOperations.LeadingZeroCount(k);
        for (int bit = highestBit - 1; bit >= 0; bit--)
        {
            if (((k >> bit) & 1UL) == 0)
            {
                (r1x, r1z) = PointAdd(r0x, r0z, r1x, r1z, px, pz, n);
                (r0x, r0z) = PointDouble(r0x, r0z, a24, n);
            }
            else
            {
                (r0x, r0z) = PointAdd(r0x, r0z, r1x, r1z, px, pz, n);
                (r1x, r1z) = PointDouble(r1x, r1z, a24, n);
            }
        }

        return (r0x, r0z);
    }

    private static (BigInteger X, BigInteger Z) PointDouble(
        BigInteger x,
        BigInteger z,
        BigInteger a24,
        BigInteger n)
    {
        BigInteger sum = x + z;
        if (sum >= n) sum -= n;
        BigInteger diff = x - z;
        if (diff.Sign < 0) diff += n;

        BigInteger t1 = (sum * sum) % n;
        BigInteger t2 = (diff * diff) % n;
        BigInteger d = t1 - t2;
        if (d.Sign < 0) d += n;

        BigInteger rx = (t1 * t2) % n;
        BigInteger rz = (d * (t2 + ((a24 * d) % n))) % n;
        return (rx, rz);
    }

    private static (BigInteger X, BigInteger Z) PointAdd(
        BigInteger xp,
        BigInteger zp,
        BigInteger xq,
        BigInteger zq,
        BigInteger xd,
        BigInteger zd,
        BigInteger n)
    {
        BigInteger pm = xp - zp;
        if (pm.Sign < 0) pm += n;
        BigInteger pp = xp + zp;
        if (pp >= n) pp -= n;

        BigInteger qm = xq - zq;
        if (qm.Sign < 0) qm += n;
        BigInteger qp = xq + zq;
        if (qp >= n) qp -= n;

        BigInteger u = (pm * qp) % n;
        BigInteger v = (pp * qm) % n;

        BigInteger add = u + v;
        if (add >= n) add -= n;
        BigInteger sub = u - v;
        if (sub.Sign < 0) sub += n;

        BigInteger rx = (zd * ((add * add) % n)) % n;
        BigInteger rz = (xd * ((sub * sub) % n)) % n;
        return (rx, rz);
    }

    private static bool TryModInverse(BigInteger a, BigInteger modulus, out BigInteger inverse, out BigInteger gcd)
    {
        BigInteger t = BigInteger.Zero;
        BigInteger newT = BigInteger.One;
        BigInteger r = modulus;
        BigInteger newR = NumberTheoryMath.Mod(a, modulus);

        while (!newR.IsZero)
        {
            (BigInteger q, BigInteger rem) = BigInteger.DivRem(r, newR);
            (t, newT) = (newT, t - (q * newT));
            (r, newR) = (newR, rem);
        }

        gcd = r;
        if (r != BigInteger.One)
        {
            inverse = BigInteger.Zero;
            return false;
        }

        inverse = t.Sign < 0 ? t + modulus : t;
        return true;
    }
}
