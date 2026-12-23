// Ported from TypeScript v7.1.2: tsc/internal/project/programcounter.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Projects;

internal sealed class ProgramCounter
{
    private readonly Lock mu = new();
    private readonly Dictionary<Program, int> refs = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Ref increments the reference count for a program. If the program is not
    /// yet tracked, it is added with a reference count of 1.
    /// </summary>
    public void Ref(Program program)
    {
        lock (mu) refs[program] = refs.GetValueOrDefault(program) + 1;
    }

    /// <returns>True if that was the last use.</returns>
    public bool Deref(Program program)
    {
        lock (mu)
        {
            if (!refs.TryGetValue(program, out int count)) return false;
            if (--count == 0)
            {
                refs.Remove(program);
                return true;
            }
            refs[program] = count;
            return false;
        }
    }

    public int Len()
    {
        lock (mu) return refs.Count;
    }
}
