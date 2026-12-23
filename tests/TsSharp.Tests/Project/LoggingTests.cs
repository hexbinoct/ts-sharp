// Go's logtree_test.go only checks that LogTree implements the interface, as the compiler does here.
using System;
using System.IO;
using System.Text.RegularExpressions;
using TsSharp.Projects.Logging;
using Xunit;

namespace TsSharp.Tests.Projects;

public sealed class LoggingTests
{
    [Fact]
    public void LogTreeIndentsChildren()
    {
        var root = new LogTree("Snapshot 1");
        root.Log("first");
        var child = root.Fork("child");
        root.Log("second");
        child.Log("in child");
        var other = new LogTree("other");
        other.Fork("deep").Log("deeper");
        child.Embed(other);
        string text = Regex.Replace(root.String(), @"\[\d\d:\d\d:\d\d\.\d\d\d\]", "[time]");
        Assert.Equal("""
            ======== Snapshot 1 ========
            [time] first
            [time] child
            	[time] in child
            	[time] other
            		[time] deep
            			[time] deeper
            [time] second

            """.ReplaceLineEndings("\n"), text);
        Assert.Throws<InvalidOperationException>(() => child.String());
        Assert.Null(root.Verbose());
        root.SetVerbose(true);
        Assert.Same(root, root.Verbose());
        Assert.True(root.Fork("verbose").IsVerbose());
    }

    [Fact]
    public void LoggersWriteLines()
    {
        var test = LoggingUtil.NewTestLogger();
        test.Info("a");
        test.Error("b");
        string time = DateTimeOffset.FromUnixTimeSeconds(1349085672).LocalDateTime.ToString("HH:mm:ss");
        Assert.Equal($"[{time}.000] a\n[{time}.000] b\n", test.String());

        var writer = new StringWriter();
        var logger = LoggingUtil.NewLogger(writer);
        logger.Verbose()?.Log("not written");
        logger.SetVerbose(true);
        logger.Verbose()?.Log("written");
        Assert.Matches(@"^\[\d\d:\d\d:\d\d\.\d\d\d\] written\n$", writer.ToString());
        LoggingUtil.NewNopLogger().Log("nothing");
    }

    [Theory]
    [InlineData(0, "0s")]
    [InlineData(1, "100ns")]
    [InlineData(11, "1.1µs")]
    [InlineData(22_000, "2.2ms")]
    [InlineData(33_000_000, "3.3s")]
    [InlineData(10_000_000, "1s")]
    [InlineData(5 * 600_000_000L + 5_0010_000, "5m5.001s")]
    [InlineData(5 * 36_000_000_000L + 6 * 600_000_000L + 7_0010_000, "5h6m7.001s")]
    [InlineData(-15_000, "-1.5ms")]
    [InlineData(long.MinValue + 1, null)]
    public void DurationsAsInGo(long ticks, string? expected)
    {
        string actual = LoggingUtil.FormatDuration(new TimeSpan(ticks));
        if (expected != null)
        {
            Assert.Equal(expected, actual);
        }
    }
}
