#nullable disable
using System;
namespace TsSharp.Checking;
// PROTOTYPE ONLY: switches ideas off by name, to measure each alone (removed before the commit).
internal static class Proto
{
    private static readonly string off = "," + Environment.GetEnvironmentVariable("TSP_OFF") + ",";
    internal static readonly bool SortKeys = !off.Contains(",sort,");
    internal static readonly bool MapperHint = !off.Contains(",hint,");
    internal static readonly bool CacheList = !off.Contains(",list,");
}
