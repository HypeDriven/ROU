using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Numerics;

namespace LargePrimeCli;

public static class PrimeUtilities
{
    public static int[] GenerateSmallPrimes(int max)
    {
        if (max < 2)
            return [];

        if (max == 2)
            return [2];

        int oddCount = ((max - 1) >> 1) + 1;
        int byteCount = (oddCount + 7) >> 3;
        byte[] compositeBits = new byte[byteCount];

        int limit = NumberTheoryMath.IntegerSqrt(max);
        for (int p = 3; p <= limit; p += 2)
        {
            int pk = p >> 1;
            if ((compositeBits[pk >> 3] & (1 << (pk & 7))) != 0)
                continue;

            long step = (long)p << 1;
            for (long m = (long)p * p; m <= max; m += step)
            {
                int mk = (int)(m >> 1);
                compositeBits[mk >> 3] |= (byte)(1 << (mk & 7));
            }
        }

        int estimatedCount = max < 100
            ? (max / 2) + 1
            : (int)(max / Math.Max(1.0, Math.Log(max) - 1.1)) + 16;

        var primes = new List<int>(estimatedCount) { 2 };
        for (int k = 1; k < oddCount; k++)
        {
            if ((compositeBits[k >> 3] & (1 << (k & 7))) == 0)
                primes.Add((k << 1) + 1);
        }

        return primes.ToArray();
    }

    public static IEnumerable<int> EnumeratePrimesSegmented(int minExclusive, int max, int segmentSize = 1_000_000)
    {
        foreach (long prime in EnumeratePrimesSegmentedLong(minExclusive, max, segmentSize))
            yield return (int)prime;
    }

    public static IEnumerable<long> EnumeratePrimesSegmentedLong(
        long minExclusive,
        long max,
        int segmentSize = 1_000_000,
        CancellationToken cancellationToken = default)
    {
        if (max < 2 || minExclusive >= max)
            yield break;

        if (segmentSize < 1024)
            throw new ArgumentOutOfRangeException(nameof(segmentSize), "Segment size must be at least 1024.");

        if (minExclusive < 2 && max >= 2)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return 2;
        }

        long startOdd = Math.Max(3L, minExclusive + 1L);
        if ((startOdd & 1L) == 0)
            startOdd++;

        if (startOdd > max)
            yield break;

        int root = NumberTheoryMath.IntegerSqrt(max);
        int[] basePrimes = GenerateSmallPrimes(root);

        int segmentOddCount = Math.Max(512, segmentSize >> 1);
        long segmentSpan = (long)segmentOddCount << 1;
        byte[] compositeBits = new byte[(segmentOddCount + 7) >> 3];

        for (long low = startOdd; low <= max; low += segmentSpan)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long high = Math.Min(max, low + segmentSpan - 2L);
            if ((high & 1L) == 0)
                high--;

            if (high < low)
                break;

            int oddLen = checked((int)(((high - low) >> 1) + 1L));
            int byteLen = (oddLen + 7) >> 3;
            Array.Clear(compositeBits, 0, byteLen);

            MarkSegmentComposites(basePrimes, low, high, compositeBits);

            for (int idx = 0; idx < oddLen; idx++)
            {
                if ((compositeBits[idx >> 3] & (1 << (idx & 7))) == 0)
                    yield return low + ((long)idx << 1);
            }
        }
    }

    internal static void ProcessPrimeSegments(
        long minExclusive,
        long max,
        int segmentSize,
        Action<long, long, byte[], int> onSegment,
        Action<long> onSmallPrime2,
        CancellationToken cancellationToken = default)
    {
        if (max < 2 || minExclusive >= max)
            return;

        if (segmentSize < 1024)
            throw new ArgumentOutOfRangeException(nameof(segmentSize), "Segment size must be at least 1024.");

        if (minExclusive < 2 && max >= 2)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onSmallPrime2(2);
        }

        long startOdd = Math.Max(3L, minExclusive + 1L);
        if ((startOdd & 1L) == 0)
            startOdd++;

        if (startOdd > max)
            return;

        int root = NumberTheoryMath.IntegerSqrt(max);
        int[] basePrimes = GenerateSmallPrimes(root);

        int segmentOddCount = Math.Max(512, segmentSize >> 1);
        long segmentSpan = (long)segmentOddCount << 1;
        byte[] compositeBits = new byte[(segmentOddCount + 7) >> 3];

        for (long low = startOdd; low <= max; low += segmentSpan)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long high = Math.Min(max, low + segmentSpan - 2L);
            if ((high & 1L) == 0)
                high--;

            if (high < low)
                break;

            int oddLen = checked((int)(((high - low) >> 1) + 1L));
            int byteLen = (oddLen + 7) >> 3;
            Array.Clear(compositeBits, 0, byteLen);

            MarkSegmentComposites(basePrimes, low, high, compositeBits);
            onSegment(low, high, compositeBits, oddLen);
        }
    }

    private static void MarkSegmentComposites(int[] basePrimes, long low, long high, byte[] compositeBits)
    {
        // Skip basePrimes[0] == 2 because only odd values are represented in the bitset.
        for (int i = 1; i < basePrimes.Length; i++)
        {
            long p = basePrimes[i];
            long pSquared = p * p;
            if (pSquared > high)
                break;

            long start = Math.Max(pSquared, ((low + p - 1L) / p) * p);
            if ((start & 1L) == 0)
                start += p;

            long step = p << 1;
            for (long m = start; m <= high; m += step)
            {
                int idx = (int)((m - low) >> 1);
                compositeBits[idx >> 3] |= (byte)(1 << (idx & 7));
            }
        }
    }

    public static int[] LoadSmallPrimes(string path)
    {
        return LoadSmallPrimes(path, int.MaxValue);
    }

    public static int[] LoadSmallPrimes(string path, int maxPrime)
    {
        if (!File.Exists(path) || maxPrime < 2)
            return [];

        var primes = new List<int>();
        int previous = 0;
        bool strictlyAscending = true;

        foreach (string rawLine in File.ReadLines(path))
        {
            ReadOnlySpan<char> line = rawLine.AsSpan().Trim();
            if (line.IsEmpty || line[0] == '#')
                continue;

            int prime = int.Parse(line, NumberStyles.Integer, CultureInfo.InvariantCulture);
            if (prime > maxPrime)
            {
                if (strictlyAscending)
                    break;
                continue;
            }

            if (prime >= 2)
            {
                if (prime <= previous)
                    strictlyAscending = false;
                previous = prime;
                primes.Add(prime);
            }
        }

        if (strictlyAscending)
            return primes.ToArray();

        return primes.Distinct().OrderBy(p => p).ToArray();
    }

    public static BigInteger[] LoadLargePrimes(string path)
    {
        if (!File.Exists(path))
            return [];

        var primes = new List<BigInteger>();
        BigInteger previous = BigInteger.Zero;
        bool strictlyAscending = true;

        foreach (string rawLine in File.ReadLines(path))
        {
            ReadOnlySpan<char> line = rawLine.AsSpan().Trim();
            if (line.IsEmpty || line[0] == '#')
                continue;

            BigInteger prime = BigInteger.Parse(line, NumberStyles.Integer, CultureInfo.InvariantCulture);
            if (prime > int.MaxValue)
            {
                if (prime <= previous)
                    strictlyAscending = false;
                previous = prime;
                primes.Add(prime);
            }
        }

        if (strictlyAscending)
            return primes.ToArray();

        return primes.Distinct().OrderBy(p => p).ToArray();
    }

    public static BigInteger[] LoadLargePrimes(string path, BigInteger maxPrime)
    {
        return EnumerateLargePrimesMemoryMapped(path, maxPrime)
            .Distinct()
            .OrderBy(p => p)
            .ToArray();
    }

    public static IEnumerable<BigInteger> EnumerateLargePrimesMemoryMapped(string path, BigInteger maxPrime)
    {
        if (maxPrime <= int.MaxValue || !File.Exists(path))
            yield break;

        if (new FileInfo(path).Length == 0)
            yield break;

        using MemoryMappedFile mappedFile = MemoryMappedFile.CreateFromFile(
            path,
            FileMode.Open,
            mapName: null,
            capacity: 0,
            MemoryMappedFileAccess.Read);

        using MemoryMappedViewStream stream = mappedFile.CreateViewStream(
            offset: 0,
            size: 0,
            MemoryMappedFileAccess.Read);

        using var reader = new StreamReader(
            stream,
            System.Text.Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 1024 * 1024,
            leaveOpen: false);

        while (reader.ReadLine() is { } rawLine)
        {
            ReadOnlySpan<char> line = rawLine.AsSpan().Trim();
            if (line.IsEmpty || line[0] == '#')
                continue;

            BigInteger prime = BigInteger.Parse(line, NumberStyles.Integer, CultureInfo.InvariantCulture);
            if (prime > maxPrime)
                break;

            if (prime > int.MaxValue)
                yield return prime;
        }
    }

    public static int IntegerSquareRoot(long n) => NumberTheoryMath.IntegerSqrt(n);
}
