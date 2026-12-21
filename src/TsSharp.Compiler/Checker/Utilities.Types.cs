// Ported from TypeScript v7.1.2: tsc/internal/checker/utilities.go (type declarations)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Generated as a draft by tools/checkerplan (-decls) and edited by hand; the functions of utilities.go are in the files the
// split plan (docs/CHECKER.md) assigns them to.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Evaluation;
using TsSharp.JsNum;
using TsSharp.Module;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.PseudoChecking;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public enum AssignmentKind : int
{
    None = 0,
    Definite = 1,
    Compound = 2,
}

// alias: type AssignmentTarget = AssignmentTarget

public static partial class CheckerUtil { internal const int orderedSetMapThreshold = 16; }

internal sealed partial class orderedSet<T>
{
    internal HashSet<T> valuesByKey;
    internal T[] values;
}

internal sealed partial class temporaryTypeSet
{
    // embeds orderedSet[*Type]
    internal Type[] inline;
    internal temporaryTypeSet next;
}

internal sealed partial class temporaryPropertyCounts
{
    internal List<propertyCount> entries; // Go: appended slice
    internal Dictionary<string, int> indices;
    internal temporaryPropertyCounts next;
}

internal partial struct propertyCount
{
    internal string name;
    internal int count;
}

public partial struct FeatureMapEntry
{
    internal string lib;
    internal string[] props;
}

//   var Func<Dictionary<string, FeatureMapEntry[]>> getFeatureMap

public partial struct DiagnosticDetails
{
    public Message Message;
    public object[] Args;
}
