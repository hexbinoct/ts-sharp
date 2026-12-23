// C#-only tests: Core/BatchHeap.cs has no Go counterpart.
using System;
using System.Runtime;
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.CoreTests;

public class BatchHeapTests
{
    [Theory]
    [InlineData(64L << 30, 2L << 30)]
    [InlineData(16L << 30, 2L << 30)]
    [InlineData(8L << 30, 1L << 30)]
    [InlineData(1L << 30, 128L << 20)]
    [InlineData(256L << 20, 0)]
    [InlineData(0, 0)]
    public void Allowance(long available, long expected) => Assert.Equal(expected, BatchHeap.AllowanceFor(available));

    [Fact]
    public void DoesNothingUnlessEnabled()
    {
        BatchHeap.Begin();
        Assert.NotEqual(GCLatencyMode.NoGCRegion, GCSettings.LatencyMode);
    }

    private static readonly string[] s_maps =
    [
        "1000-2000 r--p 00000000 fe:00 123                        /usr/lib/a.so",
        "2000-3000 rw-p 00000000 00:00 0 ",
        "3000-5000 ---p 00000000 00:00 0 ",
        "5000-6000 rw-p 00000000 00:00 0",
        "7000-8000 rw-p 00000000 00:00 0 ",
        "8000-9000 rw-p 00000000 00:00 0                          [stack]",
        "ffffffffff600000-ffffffffff601000 --xp 00000000 00:00 0  [vsyscall]",
    ];

    [Theory]
    [InlineData(0x2000, 0x2000, 0x6000)]
    [InlineData(0x4fff, 0x2000, 0x6000)]
    [InlineData(0x5fff, 0x2000, 0x6000)]
    [InlineData(0x7000, 0x7000, 0x8000)]
    public void FindsAdjacentAnonymousMappings(ulong address, ulong start, ulong end) =>
        Assert.Equal((start, end), BatchHeap.FindMapping(s_maps, address));

    [Theory]
    [InlineData(0x1000)] // a file
    [InlineData(0x6000)] // a hole
    [InlineData(0x8000)] // a named region
    [InlineData(0x9000)]
    public void IgnoresOtherAddresses(ulong address) => Assert.Null(BatchHeap.FindMapping(s_maps, address));
}
