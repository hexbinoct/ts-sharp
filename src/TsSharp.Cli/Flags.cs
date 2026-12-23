// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.Cli;

/// <summary>What the server commands need of Go's <c>flag</c> package.</summary>
internal static class Flags
{
    /// <param name="args">Up to the first that is no flag.</param>
    /// <param name="isBoolean">Whether a flag is one that needs no value; null if there is no such flag.</param>
    /// <param name="set">Takes a flag with its value and returns false if that is none. (Go says what is wrong with some.)</param>
    /// <returns>What to say about bad flags ("" for a request for help), or null.</returns>
    public static string? Parse(ReadOnlySpan<string> args, Func<string, bool?> isBoolean, Func<string, string, bool> set)
    {
        while (args is [['-', _, ..] arg, .. var rest] && arg != "--")
        {
            args = rest;
            string name = arg.StartsWith("--", StringComparison.Ordinal) ? arg[2..] : arg[1..];
            if (name[0] is '-' or '=') return "bad flag syntax: " + arg;
            string? value = null;
            if (name.IndexOf('=') is > 0 and var equals) (name, value) = (name[..equals], name[(equals + 1)..]);
            switch (isBoolean(name))
            {
                case null:
                    return name is "help" or "h" ? "" : "flag provided but not defined: -" + name;
                case true:
                    bool? boolean = value switch
                    {
                        null or "1" or "t" or "T" or "TRUE" or "true" or "True" => true,
                        "0" or "f" or "F" or "FALSE" or "false" or "False" => false,
                        _ => null,
                    };
                    if (boolean is null) return $"invalid boolean value \"{value}\" for -{name}: parse error";
                    set(name, boolean.Value ? "true" : "false");
                    break;
                case false:
                    if (value is null)
                    {
                        if (args.IsEmpty) return "flag needs an argument: -" + name;
                        value = args[0];
                        args = args[1..];
                    }
                    if (!set(name, value)) return $"invalid value \"{value}\" for flag -{name}: parse error";
                    break;
            }
        }
        return null;
    }
}
