// C#-only stopgaps for part C's Checker.Modules.cs (no Go counterpart).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Threading;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    // Go: ambientModulesOnce sync.Once. The foundation declares the flag as an int; this lock makes the
    // once-initialisation in GetAmbientModules block concurrent callers like sync.Once.Do does.
    private readonly Lock GetAmbientModules_lock = new();
}
