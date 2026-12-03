using System.Collections.Concurrent;
using System.Numerics;

namespace LargePrimeCli;

public sealed record PocklingtonProofStep(
    BigInteger N,
    BigInteger PrimeFactorOfNMinusOne,
    BigInteger Witness);

public sealed record PocklingtonProof(BigInteger N, IReadOnlyList<PocklingtonProofStep> Steps);

public sealed class PocklingtonPrimalityProver
{
    private const int SmallTrialPrimeLimit = 10_000;
    private const int ProofPMinusOneBound = 2_000;
    private const int ProofPMinusOneStage2Bound = 10_000;

    private static readonly int[] SmallPrimes = PrimeUtilities.GenerateSmallPrimes(SmallTrialPrimeLimit);
    private static readonly long[] ProofPMinusOneSchedule = PMinusOneRootScheduleCache.Build(ProofPMinusOneBound);

    private readonly IPrimalityTest _probablePrimeTest;
    private readonly PMinusOneSplitter _pMinusOneSplitter;
    private readonly RhoSplitter _rhoSplitter;
    private readonly ConcurrentDictionary<BigInteger, PocklingtonProof> _proofCache = new();

    public PocklingtonPrimalityProver(IRandomSource random)
    {
        _probablePrimeTest = new BailliePswPrimalityTest();
        _pMinusOneSplitter = new PMinusOneSplitter(ProofPMinusOneSchedule, ProofPMinusOneBound, ProofPMinusOneStage2Bound, random);
        _rhoSplitter = new RhoSplitter(random);
    }

    public bool TryProve(BigInteger n, CancellationToken cancellationToken, out PocklingtonProof proof)
    {
        if (TryProveInternal(n, cancellationToken, out proof))
            return true;

        proof = new PocklingtonProof(n, []);
        return false;
    }

    private bool TryProveInternal(BigInteger n, CancellationToken cancellationToken, out PocklingtonProof proof)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_proofCache.TryGetValue(n, out proof!))
            return true;

        if (n < 2)
        {
            proof = new PocklingtonProof(n, []);
            return false;
        }

        if (n == 2 || n == 3)
        {
            proof = new PocklingtonProof(n, []);
            _proofCache[n] = proof;
            return true;
        }

        if (n.IsEven || !_probablePrimeTest.IsProbablePrime(n))
        {
            proof = new PocklingtonProof(n, []);
            return false;
        }

        BigInteger nMinusOne = n - BigInteger.One;
        BigInteger targetSqrt = NumberTheoryMath.IntegerSqrt(n);
        BigInteger provenProduct = BigInteger.One;
        var provenPrimes = new HashSet<BigInteger>();
        var seenSteps = new HashSet<PocklingtonProofStep>();
        var steps = new List<PocklingtonProofStep>();

        bool AcceptPrimeFactor(BigInteger q, int exponent)
        {
            if (!provenPrimes.Contains(q))
            {
                if (!TryProveInternal(q, cancellationToken, out PocklingtonProof qProof))
                    return false;

                if (!TryFindWitness(n, q, out BigInteger witness))
                    return false;

                foreach (PocklingtonProofStep subStep in qProof.Steps)
                {
                    if (seenSteps.Add(subStep))
                        steps.Add(subStep);
                }

                var step = new PocklingtonProofStep(n, q, witness);
                if (seenSteps.Add(step))
                    steps.Add(step);

                provenPrimes.Add(q);
            }

            for (int i = 0; i < exponent; i++)
                provenProduct *= q;

            return provenProduct > targetSqrt;
        }

        // Phase 1: Fast trial division with cached small primes and early exit.
        BigInteger remaining = nMinusOne;
        BigInteger trialLimit = NumberTheoryMath.IntegerSqrt(remaining);

        foreach (int p in SmallPrimes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (p > trialLimit)
                break;

            BigInteger bp = p;
            (BigInteger quotient, BigInteger remainder) = BigInteger.DivRem(remaining, bp);
            if (!remainder.IsZero)
                continue;

            int exponent = 0;
            do
            {
                exponent++;
                remaining = quotient;
                if (remaining == BigInteger.One)
                    break;

                (quotient, remainder) = BigInteger.DivRem(remaining, bp);
            }
            while (remainder.IsZero);

            if (AcceptPrimeFactor(bp, exponent))
            {
                proof = new PocklingtonProof(n, steps);
                _proofCache[n] = proof;
                return true;
            }

            if (remaining == BigInteger.One)
                break;

            trialLimit = NumberTheoryMath.IntegerSqrt(remaining);
        }

        // Phase 2: Incrementally factor remaining cofactor and stop as soon as provenProduct > sqrt(n).
        if (remaining > BigInteger.One)
        {
            var stack = new Stack<BigInteger>();
            stack.Push(remaining);

            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                BigInteger value = stack.Pop();
                if (value <= BigInteger.One)
                    continue;

                if (_probablePrimeTest.IsProbablePrime(value))
                {
                    if (AcceptPrimeFactor(value, 1))
                    {
                        proof = new PocklingtonProof(n, steps);
                        _proofCache[n] = proof;
                        return true;
                    }

                    continue;
                }

                BigInteger divisor = _pMinusOneSplitter.Split(value, cancellationToken);
                if (divisor <= BigInteger.One || divisor >= value || value % divisor != 0)
                    divisor = _rhoSplitter.Split(value, cancellationToken);

                if (divisor <= BigInteger.One || divisor >= value || value % divisor != 0)
                    continue;

                BigInteger other = value / divisor;
                // Push smaller first so larger factor is popped and tested first.
                if (divisor <= other)
                {
                    stack.Push(divisor);
                    stack.Push(other);
                }
                else
                {
                    stack.Push(other);
                    stack.Push(divisor);
                }
            }
        }

        proof = new PocklingtonProof(n, steps);
        return false;
    }

    private static bool TryFindWitness(BigInteger n, BigInteger q, out BigInteger witness)
    {
        BigInteger nMinusOne = n - BigInteger.One;
        BigInteger quotient = nMinusOne / q;

        for (int a = 2; a < 10_000; a++)
        {
            BigInteger candidate = a;
            if (BigInteger.ModPow(candidate, nMinusOne, n) != BigInteger.One)
                continue;

            BigInteger test = BigInteger.ModPow(candidate, quotient, n) - BigInteger.One;
            if (BigInteger.GreatestCommonDivisor(test, n) == BigInteger.One)
            {
                witness = candidate;
                return true;
            }
        }

        witness = BigInteger.Zero;
        return false;
    }
}
