using System.Numerics;
using LargePrimeCli;
using Xunit;

namespace LargePrimeCli.Tests;

public sealed class LargePrimeCliTests
{
    [Theory]
    [InlineData("0x8051", 32849)]
    [InlineData("0xFF", 255)]
    [InlineData("0x1F73", 8051)]
    [InlineData("8051", 8051)]
    public void TryParseUnsignedBigInteger_ParsesDecimalAndUnsignedHex(string input, long expected)
    {
        Assert.True(NumberTheoryMath.TryParseUnsignedBigInteger(input, out BigInteger actual));
        Assert.Equal(new BigInteger(expected), actual);
    }

    [Theory]
    [InlineData("0x")]
    [InlineData("-1")]
    [InlineData("")]
    [InlineData("not-a-number")]
    public void TryParseUnsignedBigInteger_RejectsInvalidInputs(string input)
    {
        Assert.False(NumberTheoryMath.TryParseUnsignedBigInteger(input, out _));
    }

    [Fact]
    public void FormatUnsignedHex_OmitsSignedLeadingZero()
    {
        Assert.Equal("0x8051", NumberTheoryMath.FormatUnsignedHex(0x8051));
        Assert.Equal("0xFF", NumberTheoryMath.FormatUnsignedHex(255));
        Assert.Equal("0x0", NumberTheoryMath.FormatUnsignedHex(0));
    }

    [Fact]
    public void FactorOptions_ParsesHighBitHexNumber()
    {
        FactorOptions? options = FactorOptions.Parse(["0x8051"]);
        Assert.NotNull(options);
        Assert.Equal(new BigInteger(0x8051), options!.Number);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(15, 3)]
    [InlineData(16, 4)]
    [InlineData(1_000_000_000_000L, 1_000_000)]
    public void IntegerSquareRoot_HandlesZeroAndBoundaryValues(long input, int expected)
    {
        Assert.Equal(expected, PrimeUtilities.IntegerSquareRoot(input));
    }

    [Fact]
    public void GenerateSmallPrimes_MatchesSegmentedSieve()
    {
        int[] direct = PrimeUtilities.GenerateSmallPrimes(20_000);
        int[] segmented = PrimeUtilities.EnumeratePrimesSegmented(0, 20_000, segmentSize: 2048).ToArray();
        Assert.Equal(direct, segmented);
    }

    [Fact]
    public void EnumerateLargePrimesMemoryMapped_HandlesEmptyFile()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"empty-primes-{Guid.NewGuid():N}.txt");
        File.WriteAllText(tempFile, string.Empty);
        try
        {
            Assert.Empty(PrimeUtilities.EnumerateLargePrimesMemoryMapped(tempFile, (BigInteger)10_000_000_000L));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void DeterministicPrime64_RejectsSevenBaseStrongPseudoprime()
    {
        // 341550071728321 = 10670053 * 32010157 is a strong pseudoprime to bases 2..17.
        Assert.False(LargePrimeSearcher.IsDeterministicPrime64(341_550_071_728_321UL));
        Assert.True(LargePrimeSearcher.IsDeterministicPrime64(18_446_744_073_709_551_557UL));
        Assert.False(LargePrimeSearcher.IsDeterministicPrime64(18_446_744_073_709_551_615UL));
    }

    [Fact]
    public void BailliePsw_RejectsBase2PseudoprimesAndSquares()
    {
        var bpsw = new BailliePswPrimalityTest();
        foreach (BigInteger n in new BigInteger[] { 2047, 3277, 4033, 4681, 8321, (BigInteger)10007 * 10007 })
            Assert.False(bpsw.IsProbablePrime(n));

        Assert.True(bpsw.IsProbablePrime(1_000_000_007));
        Assert.True(bpsw.IsProbablePrime(BigInteger.Parse("170141183460469231731687303715884105727"))); // 2^127 - 1
    }

    [Fact]
    public async Task LargePrimeSearcher_GeneratesExactBitLengthPrimesWithoutMod4Bias()
    {
        int[] smallPrimes = PrimeUtilities.GenerateSmallPrimes(2_000);
        var searcher = new LargePrimeSearcher(smallPrimes, random: new DeterministicRandomSource(42));
        var bpsw = new BailliePswPrimalityTest();

        bool sawMod4Eq1 = false;
        bool sawMod4Eq3 = false;

        for (int i = 0; i < 20; i++)
        {
            BigInteger prime = await searcher.FindPrimeAsync(bits: 64, millerRabinRounds: 16);
            Assert.Equal(64, NumberTheoryMath.BitLength(prime));
            Assert.True(bpsw.IsProbablePrime(prime));
            if (prime % 4 == 1) sawMod4Eq1 = true;
            if (prime % 4 == 3) sawMod4Eq3 = true;
        }

        Assert.True(sawMod4Eq1 && sawMod4Eq3, "Generated Pocklington primes should cover both 1 and 3 (mod 4).");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FactorizationPipeline_ReturnsEmptyForValuesBelowTwoWithoutDeadlock(int n)
    {
        IRandomSource rng = new DeterministicRandomSource(1);
        var pipeline = new FactorizationPipeline(
            new TrialDivider([2, 3, 5, 7], [], null, 0),
            new MillerRabinPrimalityTest(rng),
            new PMinusOneSplitter(PMinusOneRootScheduleCache.Build(50), 50, 50, rng),
            new RhoSplitter(rng),
            workers: 4,
            millerRabinRounds: 8);

        Assert.Empty(pipeline.Factor(n, onFactorFound: null));
    }

    [Fact]
    public void FactorizationPipeline_FactorsSafePrimeSemiprimeAndLargerComposites()
    {
        IRandomSource rng = new DeterministicRandomSource(123);
        var pipeline = new FactorizationPipeline(
            new TrialDivider(PrimeUtilities.GenerateSmallPrimes(1000), [], null, 0),
            new BailliePswPrimalityTest(),
            new PMinusOneSplitter(PMinusOneRootScheduleCache.Build(1000), 1000, 5000, rng),
            new RhoSplitter(rng),
            workers: 4,
            millerRabinRounds: 16,
            new EcmSplitter(rng));

        BigInteger n = (BigInteger)1_000_000_007 * 1_000_000_403;
        List<BigInteger> factors = pipeline.Factor(n, onFactorFound: null);
        Assert.Equal([(BigInteger)1_000_000_007, (BigInteger)1_000_000_403], factors);
    }

    [Fact]
    public void PMinusOneSplitter_Stage2FindsOneLargePrimeFactor()
    {
        // p = 100003 => p - 1 = 2 * 3 * 16667 (16667 is prime, between B1=100 and B2=20000)
        // q = 1000000007 => q - 1 = 2 * 500000003 (not smooth)
        BigInteger p = 100_003;
        BigInteger q = 1_000_000_007;
        BigInteger n = p * q;

        var splitter = new PMinusOneSplitter(
            PMinusOneRootScheduleCache.Build(100),
            stage1Bound: 100,
            stage2Bound: 20_000,
            new DeterministicRandomSource(7));

        BigInteger factor = splitter.Split(n, CancellationToken.None);
        Assert.Equal(p, factor);
    }

    [Fact]
    public void FactorizationPipeline_PropagatesFactorizationFailedExceptionCleanly()
    {
        IRandomSource rng = new DeterministicRandomSource(1);
        // Tiny bounds on a large semiprime force failure cleanly instead of hanging.
        var pipeline = new FactorizationPipeline(
            new TrialDivider([2, 3, 5, 7], [], null, 0),
            new BailliePswPrimalityTest(),
            new PMinusOneSplitter(PMinusOneRootScheduleCache.Build(5), 5, 5, rng),
            new RhoSplitter(rng, maxAttempts: 1, maxR: 128),
            workers: 4,
            millerRabinRounds: 8);

        BigInteger hard = BigInteger.Parse("100000000000000000039") * BigInteger.Parse("100000000000000000129");
        Assert.Throws<FactorizationFailedException>(() => pipeline.Factor(hard, onFactorFound: null));
    }

    [Fact]
    public void PocklingtonProver_ProvesPrimesWithoutDuplicateSteps()
    {
        var prover = new PocklingtonPrimalityProver(new DeterministicRandomSource(42));
        Assert.True(prover.TryProve(1_000_000_007, CancellationToken.None, out PocklingtonProof proof));
        Assert.NotEmpty(proof.Steps);
        Assert.Equal(proof.Steps.Count, proof.Steps.Distinct().Count());
        Assert.False(prover.TryProve(8051, CancellationToken.None, out _));
    }

    [Fact]
    public void PrimeCacheOptions_RejectsIdenticalOutputPaths()
    {
        Assert.Null(PrimeCacheOptions.Parse(["--max", "100", "--small-out", "same.txt", "--large-out", "same.txt"]));
    }
}
