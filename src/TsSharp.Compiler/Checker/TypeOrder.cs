// C#-only: searching lists of types (Go: slices.BinarySearchFunc with CompareTypes).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    // Go: slices.BinarySearchFunc(types, t, CompareTypes)
    internal static (int index, bool found) searchType(ReadOnlySpan<Type> types, Type t)
    {
        int low = 0, high = types.Length;
        while (low < high)
        {
            var middle = (int)((uint)(low + high) >> 1);
            var c = CompareTypes(types[middle], t);
            if (c == 0)
            {
                return (middle, true); // no other type compares equal
            }
            if (c < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return (low, false);
    }
}
