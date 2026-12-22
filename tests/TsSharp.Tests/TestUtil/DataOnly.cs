// Ported from TypeScript v7.1.2: tsc/internal/testutil/testutil.go (CheckDataOnly)
// The Go walk over reflect kinds becomes a walk over .NET types:
//   - Go func / interface / chan / unsafe.Pointer → a delegate, an interface, object (Go's any), a
//     System.Threading.Channels type, or a pointer;
//   - Go pointer / slice / array → arrays and Nullable<T>; Go map, and the collections (BCL generics and
//     TsSharp.Collections) → their generic arguments (key / value / element), not their storage;
//   - Go struct → every instance field (public and private) of the class or struct and its base classes;
//   - the always-allowed Go leaves sync.Mutex / RWMutex / Once → Lock, ReaderWriterLockSlim, and the lazy-init lock
//     object fields named "*Lock"/"*lock"/"*once" (C#'s LazyInitializer and lock() take an object).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;

namespace TsSharp.Tests.TestUtil;

internal static class DataOnly
{
    /// <summary>Go: <c>testutil.CheckDataOnly</c> — rejects opaque references except within explicitly allowed leaf types.</summary>
    public static string? CheckDataOnly(Type root, Type[] leaves)
    {
        var seen = new HashSet<Type>(leaves) { typeof(Lock), typeof(ReaderWriterLockSlim) };

        string? Visit(Type type, string path)
        {
            if (!seen.Add(type))
            {
                return null;
            }
            if (typeof(Delegate).IsAssignableFrom(type) || type.IsInterface || type.IsPointer || type == typeof(object) ||
                type.Namespace == "System.Threading.Channels")
            {
                return $"{path} contains {type}; shared data must not retain hosts or opaque payloads";
            }
            if (type.IsArray)
            {
                return Visit(type.GetElementType()!, path + "[]");
            }
            if (Nullable.GetUnderlyingType(type) is Type underlying)
            {
                return Visit(underlying, path);
            }
            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal))
            {
                return null;
            }
            if (type.IsGenericType &&
                (type.Namespace is not null && type.Namespace.StartsWith("System", StringComparison.Ordinal) || type.Namespace == "TsSharp.Collections"))
            {
                // A collection: inspect what it holds (Go: map key/value, slice element).
                foreach (Type argument in type.GetGenericArguments())
                {
                    string? error = Visit(argument, path + "[" + argument.Name + "]");
                    if (error is not null)
                    {
                        return error;
                    }
                }
                return null;
            }
            if (type.Namespace is null || !type.Namespace.StartsWith("TsSharp", StringComparison.Ordinal))
            {
                return null;
            }
            for (Type? t = type; t is not null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
            {
                foreach (FieldInfo field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (field.FieldType == typeof(object) && IsLockField(field.Name))
                    {
                        continue; // Go: sync.Mutex / sync.Once
                    }
                    string? error = Visit(field.FieldType, path + "." + field.Name);
                    if (error is not null)
                    {
                        return error;
                    }
                }
            }
            return null;
        }

        return Visit(root, root.Name);
    }

    private static bool IsLockField(string name) =>
        name.EndsWith("Lock", StringComparison.Ordinal) || name.EndsWith("lock", StringComparison.Ordinal) ||
        name.EndsWith("once", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Mu", StringComparison.Ordinal) || name.EndsWith("mu", StringComparison.Ordinal);
}
