using System;
using System.Collections.Generic;
using System.Linq;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.Core;

public class BufferPoolTests
{
    private struct ThreeWords // a size that is no power of two
    {
#pragma warning disable CS0649 // never assigned
        internal long A, B, C;
#pragma warning restore CS0649
    }

    [Fact]
    public void ArraysAreLargeEnoughAndComeBack()
    {
        check<byte>();
        check<char>();
        check<ThreeWords>();

        static void check<T>()
        {
            int most = BufferPool<T>.MaxPooledLength;
            for (int length = 1; length <= most * 2; length = length < 20 ? length + 1 : length * 5 / 4)
            {
                foreach (int n in new[] { length, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)length), (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)length) + 1 })
                {
                    T[] array = BufferPool<T>.Rent(n);
                    Assert.True(array.Length >= n);
                    Assert.True(array.Length < Math.Max(32, 2 * n));
                    BufferPool<T>.Return(array); // checks the size in debug builds
                }
            }
        }
    }

    [Fact]
    public void AnArrayIsNeverRentedTwice()
    {
        var rented = new HashSet<ThreeWords[]>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < 100; i++)
        {
            Assert.True(rented.Add(BufferPool<ThreeWords>.Rent(BufferPool<ThreeWords>.MaxPooledLength / (1 + i % 8))));
        }
        foreach (var array in rented) BufferPool<ThreeWords>.Return(array);
        for (int i = 0; i < 100; i++)
        {
            rented.Remove(BufferPool<ThreeWords>.Rent(BufferPool<ThreeWords>.MaxPooledLength / (1 + i % 8)));
        }
        Assert.InRange(rented.Count, 0, 99); // some came back, and only as many as are kept
    }

    [Fact]
    public void TrimForgetsTheLargeOnes()
    {
        var array = BufferPool<ThreeWords>.Rent(BufferPool<ThreeWords>.MaxPooledLength);
        BufferPool<ThreeWords>.Return(array);
        BufferPool<ThreeWords>.Trim();
        Assert.NotSame(array, BufferPool<ThreeWords>.Rent(BufferPool<ThreeWords>.MaxPooledLength));
    }
}
