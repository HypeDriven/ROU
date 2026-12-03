using System.Collections.Concurrent;
using System.Numerics;

namespace LargePrimeCli;

public sealed class FactorizationPipeline
{
    private readonly TrialDivider _trialDivider;
    private readonly IPrimalityTest _primalityTest;
    private readonly PMinusOneSplitter _pMinusOneSplitter;
    private readonly EcmSplitter? _ecmSplitter;
    private readonly RhoSplitter _rhoSplitter;
    private readonly int _workers;
    private readonly int _millerRabinRounds;

    public FactorizationPipeline(
        TrialDivider trialDivider,
        IPrimalityTest primalityTest,
        PMinusOneSplitter pMinusOneSplitter,
        RhoSplitter rhoSplitter,
        int workers,
        int millerRabinRounds,
        EcmSplitter? ecmSplitter = null)
    {
        _trialDivider = trialDivider;
        _primalityTest = primalityTest;
        _pMinusOneSplitter = pMinusOneSplitter;
        _ecmSplitter = ecmSplitter;
        _rhoSplitter = rhoSplitter;
        _workers = Math.Max(1, workers);
        _millerRabinRounds = Math.Max(1, millerRabinRounds);
    }

    public List<BigInteger> Factor(BigInteger n, bool quiet, CancellationToken cancellationToken = default)
    {
        return Factor(
            n,
            onFactorFound: (factor, evidence) =>
            {
                Console.WriteLine(factor);
                Console.Out.Flush();
                if (!quiet)
                    Console.Error.WriteLine($"{evidence}: {factor}");
            },
            cancellationToken);
    }

    public List<BigInteger> Factor(
        BigInteger n,
        Action<BigInteger, string>? onFactorFound,
        CancellationToken cancellationToken = default)
    {
        var factors = new List<BigInteger>();
        if (n <= BigInteger.One)
            return factors;

        object factorLock = new();

        void AddFactor(BigInteger factor, string evidence)
        {
            lock (factorLock)
            {
                factors.Add(factor);
                onFactorFound?.Invoke(factor, evidence);
            }
        }

        // Run trial division once on the original input; no divisor of the cofactor
        // can be divisible by any prime already removed here.
        BigInteger cofactor = _trialDivider.Divide(n, AddFactor, cancellationToken);
        if (cofactor <= BigInteger.One)
        {
            factors.Sort();
            return factors;
        }

        if (_primalityTest.IsProbablePrime(cofactor, _millerRabinRounds))
        {
            AddFactor(cofactor, "Probable prime factor");
            factors.Sort();
            return factors;
        }

        var queue = new ConcurrentQueue<BigInteger>();
        using var workAvailable = new SemaphoreSlim(0);
        using var pipelineCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = pipelineCts.Token;
        long pending = 0;
        Exception? firstFailure = null;

        void ReleaseAllWorkers()
        {
            for (int i = 0; i < _workers; i++)
                workAvailable.Release();
        }

        void Enqueue(BigInteger value)
        {
            if (value <= BigInteger.One)
                return;

            Interlocked.Increment(ref pending);
            queue.Enqueue(value);
            workAvailable.Release();
        }

        void CompleteOne()
        {
            if (Interlocked.Decrement(ref pending) == 0)
                ReleaseAllWorkers();
        }

        void Worker()
        {
            while (true)
            {
                try
                {
                    workAvailable.Wait(token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (token.IsCancellationRequested || (Volatile.Read(ref pending) == 0 && queue.IsEmpty))
                    return;

                if (!queue.TryDequeue(out BigInteger value))
                    continue;

                try
                {
                    int splitParallelism = Volatile.Read(ref pending) == 1 ? _workers : 1;
                    ProcessComposite(value, AddFactor, Enqueue, splitParallelism, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (Interlocked.CompareExchange(ref firstFailure, ex, null) is null)
                    {
                        try { pipelineCts.Cancel(); }
                        catch (ObjectDisposedException) { }
                        ReleaseAllWorkers();
                    }

                    return;
                }
                finally
                {
                    CompleteOne();
                }
            }
        }

        Enqueue(cofactor);

        Task[] tasks = new Task[_workers];
        for (int i = 0; i < tasks.Length; i++)
            tasks[i] = Task.Run(Worker, CancellationToken.None);

        Task.WaitAll(tasks);

        if (firstFailure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstFailure).Throw();

        cancellationToken.ThrowIfCancellationRequested();

        lock (factorLock)
            factors.Sort();

        return factors;
    }

    private void ProcessComposite(
        BigInteger n,
        Action<BigInteger, string> addFactor,
        Action<BigInteger> enqueue,
        int splitParallelism,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (n <= BigInteger.One)
            return;

        if (_primalityTest.IsProbablePrime(n, _millerRabinRounds))
        {
            addFactor(n, "Probable prime factor");
            return;
        }

        bool useEcm = _ecmSplitter is not null && NumberTheoryMath.BitLength(n) > 64;
        string methodsAttempted = useEcm
            ? "trial division, probable-prime test, Pollard p-1 stage 1/2, ECM stage 1, Pollard rho"
            : "trial division, probable-prime test, Pollard p-1 stage 1/2, Pollard rho";

        BigInteger divisor = _pMinusOneSplitter.Split(n, cancellationToken);
        string lastMethodAttempted = "Pollard p-1 stage 1/2";

        if ((divisor <= BigInteger.One || divisor >= n) && useEcm)
        {
            divisor = _ecmSplitter!.Split(n, cancellationToken, splitParallelism);
            lastMethodAttempted = "ECM stage 1";
        }

        if (divisor <= BigInteger.One || divisor >= n)
        {
            divisor = _rhoSplitter.Split(n, cancellationToken, splitParallelism);
            lastMethodAttempted = "Pollard rho";
        }

        if (divisor <= BigInteger.One || divisor >= n)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new FactorizationFailedException(
                n,
                methodsAttempted,
                lastMethodAttempted,
                "Try increasing --pminus1-bound and/or --pminus1-stage2-bound; try --baillie-psw or more --miller-rabin-rounds for probable-prime screening; reduce --workers if the machine is oversubscribed, or increase --workers if CPU capacity is available.");
        }

        enqueue(divisor);
        enqueue(n / divisor);
    }
}
