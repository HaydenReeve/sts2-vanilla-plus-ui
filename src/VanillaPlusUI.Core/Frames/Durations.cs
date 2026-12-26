using System;
using System.Numerics;

namespace VanillaPlusUI.Core.Frames;

/// <summary>
///     Counts durations by size, so that a percentile doesn't need a list of them. Each doubling is
///     cut into 64 sizes, which puts a percentile within 1% of the true one. The mean and the worst
///     are exact.
/// </summary>
internal sealed class Durations
{
    private const int DOUBLINGS = 26;
    private const int SIZES = 1 << SIZE_BITS;
    private const int SIZE_BITS = 6;

    private readonly int[] counts = new int[DOUBLINGS * SIZES];

    private int count;
    private long total;

    /// <summary>The mean in ticks.</summary>
    public double Mean => count == 0 ? 0d : (double)total / count;

    /// <summary>The longest in ticks.</summary>
    public long Worst { get; private set; }

    /// <summary>
    ///     Counts one duration of <paramref name="ticks"/>.
    /// </summary>
    public void Add(long ticks)
    {
        counts[SizeOf(ticks)]++;
        count++;
        total += ticks;
        Worst = Math.Max(Worst, ticks);
    }

    /// <summary>
    ///     Counts everything that <paramref name="other"/> has.
    /// </summary>
    public void Add(Durations other)
    {
        for (int i = 0; i < counts.Length; i++)
            counts[i] += other.counts[i];

        count += other.count;
        total += other.total;
        Worst = Math.Max(Worst, other.Worst);
    }

    /// <summary>
    ///     Returns the ticks that <paramref name="share"/> of the durations don't pass.
    /// </summary>
    public long Percentile(double share)
    {
        long left = (long)Math.Ceiling(share * count);

        for (int size = 0; size < counts.Length; size++)
        {
            left -= counts[size];
            if (left <= 0)
                return Math.Min(MiddleOf(size), Worst);
        }

        return Worst;
    }

    private static int SizeOf(long ticks)
    {
        if (ticks < SIZES)
            return (int)Math.Max(0, ticks);

        int doubling = BitOperations.Log2((ulong)ticks) - SIZE_BITS;
        return (int)Math.Min((doubling << SIZE_BITS) + (ticks >> doubling), (DOUBLINGS * SIZES) - 1);
    }

    private static long MiddleOf(int size)
    {
        if (size < SIZES)
            return size;

        int doubling = (size >> SIZE_BITS) - 1;
        long least = (long)((size & (SIZES - 1)) + SIZES) << doubling;
        return least + (((1L << doubling) - 1) / 2);
    }
}
