// Ported from TypeScript v7.1.2: tsc/internal/core/tristate.go, tristate_stringer_generated.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Runtime.CompilerServices;

namespace TsSharp.Core;

/// <summary>Go: <c>core.Tristate</c> (byte). Constant names are kept as in Go (<c>TSUnknown</c>, ...).</summary>
public enum Tristate : byte
{
    TSUnknown = 0,
    TSFalse = 1,
    TSTrue = 2,
}

/// <summary>Methods of Go's <c>core.Tristate</c>.</summary>
public static class TristateExtensions
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsTrue(this Tristate t) => t == Tristate.TSTrue;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsTrueOrUnknown(this Tristate t) => t == Tristate.TSTrue || t == Tristate.TSUnknown;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsFalse(this Tristate t) => t == Tristate.TSFalse;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsFalseOrUnknown(this Tristate t) => t == Tristate.TSFalse || t == Tristate.TSUnknown;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsUnknown(this Tristate t) => t == Tristate.TSUnknown;

    public static Tristate DefaultIfUnknown(this Tristate t, Tristate value) => t == Tristate.TSUnknown ? value : t;

    /// <summary>Go: <c>(*Tristate).UnmarshalJSON</c> — "true"/"false", anything else is unknown.</summary>
    public static Tristate UnmarshalJSON(string data) => data switch
    {
        "true" => Tristate.TSTrue,
        "false" => Tristate.TSFalse,
        _ => Tristate.TSUnknown,
    };

    /// <summary>Go: <c>Tristate.MarshalJSON</c>.</summary>
    public static string MarshalJSON(this Tristate t) => t switch
    {
        Tristate.TSTrue => "true",
        Tristate.TSFalse => "false",
        _ => "null",
    };

    /// <summary>Go: stringer output (<c>"TSUnknown"</c>, ..., <c>"Tristate(n)"</c>).</summary>
    public static string String(this Tristate i) => i switch
    {
        Tristate.TSUnknown => "TSUnknown",
        Tristate.TSFalse => "TSFalse",
        Tristate.TSTrue => "TSTrue",
        _ => "Tristate(" + ((long)i).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")",
    };
}

public static partial class CoreUtil
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Tristate BoolToTristate(bool b) => b ? Tristate.TSTrue : Tristate.TSFalse;
}
