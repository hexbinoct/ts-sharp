using System;

namespace TsSharp.Core;

/// <summary>Only for measuring, never for main: SPAN_OFF=lines,calls,names,digits,comments,hash switches these ideas off.</summary>
internal static class MeasureSwitch
{
    private static bool IsOff(string name) => ("," + Environment.GetEnvironmentVariable("SPAN_OFF") + ",").Contains("," + name + ",", StringComparison.Ordinal);

    internal static readonly bool NoLines = IsOff("lines"), NoCalls = IsOff("calls"), NoNames = IsOff("names"), NoDigits = IsOff("digits"),
        NoComments = IsOff("comments"), NoHash = IsOff("hash");
}
