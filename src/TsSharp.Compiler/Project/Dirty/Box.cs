// Ported from TypeScript v7.1.2: tsc/internal/project/dirty/box.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.Projects.Dirty;

/// <summary>A single copy-on-write value.</summary>
public sealed class Box<T>(T? original) : Value<T> where T : class, Cloneable<T>
{
    private readonly T? original = original;
    private T? value = original;
    private bool dirty;
    private bool delete;

    public T? Value() => delete ? null : value;

    public T? Original() => original;

    public bool Dirty() => dirty;

    public void Set(T? value)
    {
        this.value = value;
        delete = false;
        dirty = true;
    }

    public void Change(Action<T> apply)
    {
        if (!dirty)
        {
            value = value!.Clone();
            dirty = true;
        }
        apply(value!);
    }

    public bool ChangeIf(Func<T, bool> cond, Action<T> apply)
    {
        if (cond(value!))
        {
            Change(apply);
            return true;
        }
        return false;
    }

    public void Delete() => delete = true;

    public void Locked(Action<Value<T>> fn) => fn(this);

    public (T? value, bool changed) Finalize() => (Value(), dirty || delete);
}
