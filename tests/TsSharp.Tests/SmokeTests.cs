using Xunit;

namespace TsSharp.Tests;

public class SmokeTests
{
    [Fact]
    public void AssemblyLoads() => Assert.NotNull(typeof(TsSharp.Core.Debug).Assembly);
}
