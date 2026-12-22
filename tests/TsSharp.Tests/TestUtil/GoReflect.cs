// Test-side stand-ins for the parts of Go's reflect package that the ported tests use:
//   - DeepEqual: reflect.DeepEqual over the C# shapes of Go values (null and "" are the same Go string; a null and an
//     empty array are different Go slices; OrderedMap compares by its entries, as Go tests compare observable contents).
//   - CompilerOptionFields: reflect.TypeFor[core.CompilerOptions]().Fields() with each field's json name (the name the
//     generated MarshalJSONTo writes, i.e. the Go json tag) and its Go kind.
//   - Go zero values and conversions of strings into the Go "distinct string" types (RootedPath, ...).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Json;
using Xunit;

namespace TsSharp.Tests.TestUtil;

/// <summary>The Go reflect.Kind of a C# field type, for the shapes CompilerOptions uses.</summary>
internal enum GoKind
{
    Uint8,   // core.Tristate
    Int32,   // option enums
    String,  // string and the tspath distinct string types
    Pointer, // *int (int?) and *collections.OrderedMap
    Slice,   // []T (T[])
    Bool,
    Struct,
    Map,
    Other,
}

/// <summary>A CompilerOptions field: Go's reflect.StructField plus its json name.</summary>
internal sealed record GoField(FieldInfo Info, string JsonName)
{
    public string Name => Info.Name;

    public Type Type => Info.FieldType;

    public GoKind Kind => GoReflect.KindOf(Info.FieldType);

    public object? Get(object target) => Info.GetValue(target);

    public void Set(object target, object? value) => Info.SetValue(target, value);

    /// <summary>Go: <c>value.FieldByIndex(index).IsZero()</c>; a Go pointer (int?) is zero only when nil.</summary>
    public bool IsZero(object target)
    {
        object? value = Get(target);
        return Nullable.GetUnderlyingType(Type) is not null ? value is null : GoReflect.IsZero(value);
    }

    public override string ToString() => Name;
}

internal static class GoReflect
{
    /// <summary>The instance fields of a type in declaration (Go field) order.</summary>
    public static FieldInfo[] Fields(Type type, bool includeNonPublic = false)
    {
        BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        if (includeNonPublic)
        {
            flags |= BindingFlags.NonPublic;
        }
        var result = new List<FieldInfo>();
        for (Type? t = type; t is not null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
        {
            FieldInfo[] fields = t.GetFields(flags);
            Array.Sort(fields, static (a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
            result.InsertRange(0, fields);
        }
        return result.ToArray();
    }

    private static readonly Lazy<GoField[]> s_compilerOptionFields = new(() =>
    {
        var result = new List<GoField>();
        foreach (FieldInfo field in Fields(typeof(CompilerOptions)))
        {
            result.Add(new GoField(field, JsonNameOf(field)));
        }
        return result.ToArray();
    });

    /// <summary>Go: <c>reflect.TypeFor[core.CompilerOptions]().Fields()</c> (exported fields).</summary>
    public static GoField[] CompilerOptionFields => s_compilerOptionFields.Value;

    public static GoField CompilerOptionField(string name)
    {
        foreach (GoField field in CompilerOptionFields)
        {
            if (field.Name == name)
            {
                return field;
            }
        }
        throw new InvalidOperationException("Missing compiler option " + name);
    }

    /// <summary>The json name of a CompilerOptions field: the single key MarshalJSONTo writes when only it is set.</summary>
    private static string JsonNameOf(FieldInfo field)
    {
        var options = new CompilerOptions();
        field.SetValue(options, NonZeroValue(field.FieldType));
        (string output, Exception? err) = JsonUtil.Marshal(options);
        Assert.Null(err);
        Assert.Null(JsonUtil.Unmarshal(output, out object? value));
        var map = Assert.IsAssignableFrom<IDictionary<string, object?>>(value);
        Assert.Single(map);
        foreach (string key in map.Keys)
        {
            return key;
        }
        throw new InvalidOperationException("unreachable");
    }

    private static object NonZeroValue(Type type)
    {
        switch (KindOf(type))
        {
            case GoKind.Uint8:
            case GoKind.Int32:
                return Enum.ToObject(type, 1);
            case GoKind.String:
                return ConvertString("x", type);
            case GoKind.Pointer:
                return New(type)!;
            case GoKind.Slice:
                return Array.CreateInstance(type.GetElementType()!, 1);
            default:
                throw new InvalidOperationException("Unhandled compiler option type: " + type);
        }
    }

    public static GoKind KindOf(Type type)
    {
        if (type == typeof(Tristate) || type == typeof(byte))
        {
            return GoKind.Uint8;
        }
        if (type.IsEnum)
        {
            return Enum.GetUnderlyingType(type) == typeof(byte) ? GoKind.Uint8 : GoKind.Int32;
        }
        if (type == typeof(int))
        {
            return GoKind.Int32;
        }
        if (type == typeof(string) || IsDistinctStringType(type))
        {
            return GoKind.String;
        }
        if (type == typeof(bool))
        {
            return GoKind.Bool;
        }
        if (type.IsArray)
        {
            return GoKind.Slice;
        }
        if (Nullable.GetUnderlyingType(type) is not null || IsOrderedMap(type))
        {
            return GoKind.Pointer;
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            return GoKind.Map;
        }
        if (type.IsValueType)
        {
            return GoKind.Struct;
        }
        return GoKind.Other;
    }

    public static bool IsOrderedMap(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(OrderedMap<,>);

    /// <summary>A Go <c>type X string</c>: a struct with an explicit conversion from string.</summary>
    public static bool IsDistinctStringType(Type type) => type.IsValueType && StringConversion(type) is not null;

    private static MethodInfo? StringConversion(Type type)
    {
        foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (method.Name == "op_Explicit" && method.ReturnType == type)
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 1 && parameters[0].ParameterType == typeof(string))
                {
                    return method;
                }
            }
        }
        return null;
    }

    /// <summary>Go: <c>reflect.ValueOf(s).Convert(t)</c> for a string kind.</summary>
    public static object ConvertString(string value, Type type)
    {
        if (type == typeof(string))
        {
            return value;
        }
        return StringConversion(type)!.Invoke(null, [value])!;
    }

    /// <summary>The underlying string of a Go string kind value.</summary>
    public static string StringOf(object? value) => value?.ToString() ?? "";

    /// <summary>Go: <c>reflect.Zero(t)</c>.</summary>
    public static object? Zero(Type type)
    {
        if (type == typeof(string))
        {
            return "";
        }
        if (Nullable.GetUnderlyingType(type) is not null)
        {
            return null; // a nil Go pointer
        }
        return type.IsValueType ? RuntimeHelpers.GetUninitializedObject(type) : null;
    }

    /// <summary>Go: <c>reflect.New(t.Elem()).Elem()</c> stored behind the pointer: a fresh zero value of what <paramref name="pointerType"/> points to.</summary>
    public static object? New(Type pointerType)
    {
        if (Nullable.GetUnderlyingType(pointerType) is Type underlying)
        {
            return Activator.CreateInstance(underlying);
        }
        return Activator.CreateInstance(pointerType);
    }

    /// <summary>Go: <c>reflect.MakeSlice(t, n, n)</c> (zero elements).</summary>
    public static Array MakeSlice(Type sliceType, int length)
    {
        Type element = sliceType.GetElementType()!;
        Array result = Array.CreateInstance(element, length);
        if (element == typeof(string))
        {
            for (int i = 0; i < length; i++)
            {
                result.SetValue("", i);
            }
        }
        return result;
    }

    /// <summary>Go: <c>value.IsZero()</c>.</summary>
    public static bool IsZero(object? value)
    {
        if (value is null)
        {
            return true;
        }
        if (value is string s)
        {
            return s.Length == 0;
        }
        Type type = value.GetType();
        if (IsDistinctStringType(type))
        {
            return StringOf(value).Length == 0;
        }
        if (type.IsValueType)
        {
            return DeepEqual(value, Zero(type));
        }
        return false;
    }

    /// <summary>Go: <c>reflect.Value.Pointer()</c> identity for pointer and slice kinds.</summary>
    public static bool SameReference(object? a, object? b) => ReferenceEquals(a, b);

    /// <summary>Fields that hold a Go <c>[]byte</c> (<c>json.Value</c>) as a C# string, where null is Go's nil slice.</summary>
    public static readonly HashSet<FieldInfo> ByteSliceStringFields = [typeof(TsSharp.ContentMapping.Definition).GetField("Options")!];

    /// <summary>Go: <c>reflect.DeepEqual</c>.</summary>
    public static bool DeepEqual(object? a, object? b) => DeepEqual(a, b, new HashSet<(object, object)>(ReferencePairComparer.Instance));

    private static bool DeepEqual(object? a, object? b, HashSet<(object, object)> visited)
    {
        if (a is string || b is string)
        {
            if ((a is null || a is string) && (b is null || b is string))
            {
                return string.Equals((string?)a ?? "", (string?)b ?? "", StringComparison.Ordinal);
            }
            return false;
        }
        if (a is null || b is null)
        {
            return a is null && b is null;
        }
        Type type = a.GetType();
        if (type != b.GetType())
        {
            return false;
        }
        if (type.IsPrimitive || type.IsEnum || type == typeof(decimal))
        {
            if (a is double x && b is double y)
            {
                return x == y;
            }
            if (a is float fx && b is float fy)
            {
                return fx == fy;
            }
            return a.Equals(b);
        }
        if (!type.IsValueType)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }
            if (!visited.Add((a, b)))
            {
                return true;
            }
        }
        if (a is Array arrayA)
        {
            var arrayB = (Array)b;
            if (arrayA.Length != arrayB.Length)
            {
                return false;
            }
            for (int i = 0; i < arrayA.Length; i++)
            {
                if (!DeepEqual(arrayA.GetValue(i), arrayB.GetValue(i), visited))
                {
                    return false;
                }
            }
            return true;
        }
        if (IsOrderedMap(type))
        {
            return OrderedMapEqual(a, b, visited);
        }
        if (a is IDictionary dictA)
        {
            var dictB = (IDictionary)b;
            if (dictA.Count != dictB.Count)
            {
                return false;
            }
            foreach (DictionaryEntry entry in dictA)
            {
                if (!dictB.Contains(entry.Key) || !DeepEqual(entry.Value, dictB[entry.Key], visited))
                {
                    return false;
                }
            }
            return true;
        }
        if (a is IList listA)
        {
            var listB = (IList)b;
            if (listA.Count != listB.Count)
            {
                return false;
            }
            for (int i = 0; i < listA.Count; i++)
            {
                if (!DeepEqual(listA[i], listB[i], visited))
                {
                    return false;
                }
            }
            return true;
        }
        if (a is Delegate)
        {
            // Go: func values are deeply equal only if both are nil.
            return false;
        }
        foreach (FieldInfo field in Fields(type, includeNonPublic: true))
        {
            if (ByteSliceStringFields.Contains(field))
            {
                // A Go []byte held as a C# string: nil and empty are different slices.
                var x = (string?)field.GetValue(a);
                var y = (string?)field.GetValue(b);
                if ((x is null) != (y is null) || !string.Equals(x, y, StringComparison.Ordinal))
                {
                    return false;
                }
                continue;
            }
            if (!DeepEqual(field.GetValue(a), field.GetValue(b), visited))
            {
                return false;
            }
        }
        return true;
    }

    private static bool OrderedMapEqual(object a, object b, HashSet<(object, object)> visited)
    {
        List<(object? key, object? value)> entriesA = OrderedMapEntries(a);
        List<(object? key, object? value)> entriesB = OrderedMapEntries(b);
        if (entriesA.Count != entriesB.Count)
        {
            return false;
        }
        for (int i = 0; i < entriesA.Count; i++)
        {
            if (!DeepEqual(entriesA[i].key, entriesB[i].key, visited) || !DeepEqual(entriesA[i].value, entriesB[i].value, visited))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The entries of a boxed OrderedMap, in order.</summary>
    public static List<(object? key, object? value)> OrderedMapEntries(object map)
    {
        var result = new List<(object? key, object? value)>();
        MethodInfo entryAt = map.GetType().GetMethod("EntryAt")!;
        for (int i = 0; ; i++)
        {
            object tuple = entryAt.Invoke(map, [i])!;
            Type tupleType = tuple.GetType();
            if (!(bool)tupleType.GetField("Item3")!.GetValue(tuple)!)
            {
                break;
            }
            result.Add((tupleType.GetField("Item1")!.GetValue(tuple), tupleType.GetField("Item2")!.GetValue(tuple)));
        }
        return result;
    }

    private sealed class ReferencePairComparer : IEqualityComparer<(object, object)>
    {
        public static readonly ReferencePairComparer Instance = new();

        public bool Equals((object, object) x, (object, object) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);

        public int GetHashCode((object, object) obj) => HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Item1), RuntimeHelpers.GetHashCode(obj.Item2));
    }
}
