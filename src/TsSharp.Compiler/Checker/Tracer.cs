// Ported from TypeScript v7.1.2: tsc/internal/checker/tracer.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.EventTracing;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

/// <summary>
/// Tracer records types and trace events during type checking. A nil *Tracer
/// is a valid no-op, so call sites can use `if tr := c.tracer; tr != nil` to
/// gate work that only matters under --generateTrace.
/// </summary>
public sealed partial class Tracer
{
    internal Tracing tracing;
    internal EventTracing.Tracer recorder;
    internal int checkerIndex;

    public void RecordType(Type typ) => recorder.RecordType(wrapType(typ));

    public Action Push(Phase phase, string name, Dictionary<string, object> args, bool separateBeginAndEnd)
    {
        if (!separateBeginAndEnd)
        {
            return tracing.Push(phase, name, copyWithCheckerIndex(args), separateBeginAndEnd);
        }

        var (args2, restore) = temporarilyAddCheckerIndex(args);
        var pop = tracing.Push(phase, name, args2, separateBeginAndEnd);
        restore();

        return () =>
        {
            var (_, restoreEndArgs) = temporarilyAddCheckerIndex(args2);
            try
            {
                pop();
            }
            finally
            {
                restoreEndArgs();
            }
        };
    }

    public void Instant(Phase phase, string name, Dictionary<string, object> args) =>
        tracing.Instant(phase, name, copyWithCheckerIndex(args));

    internal Dictionary<string, object> copyWithCheckerIndex(Dictionary<string, object> args)
    {
        var withCheckerIndex = new Dictionary<string, object>((args == null ? 0 : args.Count) + 1);
        if (args != null)
        {
            foreach (var kv in args)
            {
                withCheckerIndex[kv.Key] = kv.Value;
            }
        }
        withCheckerIndex["checkerId"] = checkerIndex;
        return withCheckerIndex;
    }

    internal (Dictionary<string, object>, Action) temporarilyAddCheckerIndex(Dictionary<string, object> args)
    {
        if (args == null)
        {
            args = new Dictionary<string, object>();
        }

        var hadPrevious = args.TryGetValue("checkerId", out var previous);
        args["checkerId"] = checkerIndex;

        return (args, () =>
        {
            if (hadPrevious)
            {
                args["checkerId"] = previous;
            }
            else
            {
                args.Remove("checkerId");
            }
        });
    }
}

public static partial class CheckerUtil
{
    /// <summary>
    /// NewTracer creates a Tracer for the given checker index that records both
    /// type-creation events and trace events through the provided tracing session.
    /// </summary>
    public static Tracer NewTracer(Tracing tr, int checkerIndex) =>
        new() { tracing = tr, recorder = tr.NewTypeTracer(checkerIndex), checkerIndex = checkerIndex };

    internal static TracedType wrapType(Type t)
    {
        if (t == null)
        {
            return null;
        }
        return new tracedTypeAdapter { t = t, checker = t.checker };
    }

    internal static TracedType[] wrapTypes(Type[] types)
    {
        if (types == null || types.Length == 0)
        {
            return null;
        }
        var result = new TracedType[types.Length];
        for (var i = 0; i < types.Length; i++)
        {
            result[i] = wrapType(types[i]);
        }
        return result;
    }
}

/// <summary>tracedTypeAdapter adapts a Type to the tracing.TracedType interface</summary>
internal sealed partial class tracedTypeAdapter : TracedType
{
    internal Type t;
    internal Checker checker;

    public uint Id() => t.id;

    public string[] FormatFlags() => FormatTypeFlags(t.flags);

    public bool IsConditional() => (t.flags & TypeFlags.Conditional) != 0;

    public Symbol Symbol() => t.symbol;

    public Symbol AliasSymbol()
    {
        if (t.alias == null)
        {
            return null;
        }
        return t.alias.Symbol();
    }

    public TracedType[] AliasTypeArguments()
    {
        if (t.alias == null)
        {
            return null;
        }
        return wrapTypes(t.alias.TypeArguments());
    }

    public string IntrinsicName()
    {
        if ((t.flags & TypeFlags.Intrinsic) == 0)
        {
            return "";
        }
        if (t.kind != typeKind.Intrinsic)
        {
            return "";
        }
        return t.AsIntrinsicType().intrinsicName;
    }

    public TracedType[] UnionTypes()
    {
        if ((t.flags & TypeFlags.Union) == 0)
        {
            return null;
        }
        return wrapTypes(t.AsUnionType().types);
    }

    public TracedType[] IntersectionTypes()
    {
        if ((t.flags & TypeFlags.Intersection) == 0)
        {
            return null;
        }
        return wrapTypes(t.AsIntersectionType().types);
    }

    public TracedType IndexType()
    {
        if ((t.flags & TypeFlags.Index) == 0)
        {
            return null;
        }
        var t2 = t.AsIndexType().target;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType IndexedAccessObjectType()
    {
        if ((t.flags & TypeFlags.IndexedAccess) == 0)
        {
            return null;
        }
        var t2 = t.AsIndexedAccessType().objectType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType IndexedAccessIndexType()
    {
        if ((t.flags & TypeFlags.IndexedAccess) == 0)
        {
            return null;
        }
        var t2 = t.AsIndexedAccessType().indexType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType ConditionalCheckType()
    {
        if ((t.flags & TypeFlags.Conditional) == 0)
        {
            return null;
        }
        var t2 = t.AsConditionalType().checkType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType ConditionalExtendsType()
    {
        if ((t.flags & TypeFlags.Conditional) == 0)
        {
            return null;
        }
        var t2 = t.AsConditionalType().extendsType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType ConditionalTrueType()
    {
        if ((t.flags & TypeFlags.Conditional) == 0)
        {
            return null;
        }
        var t2 = t.AsConditionalType().resolvedTrueType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType ConditionalFalseType()
    {
        if ((t.flags & TypeFlags.Conditional) == 0)
        {
            return null;
        }
        var t2 = t.AsConditionalType().resolvedFalseType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType SubstitutionBaseType()
    {
        if ((t.flags & TypeFlags.Substitution) == 0)
        {
            return null;
        }
        var t2 = t.AsSubstitutionType().baseType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType SubstitutionConstraintType()
    {
        if ((t.flags & TypeFlags.Substitution) == 0)
        {
            return null;
        }
        var t2 = t.AsSubstitutionType().constraint;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType ReferenceTarget()
    {
        if ((t.flags & TypeFlags.Object) == 0 || (t.objectFlags & ObjectFlags.Reference) == 0)
        {
            return null;
        }
        var t2 = t.AsTypeReference().target;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType ReverseMappedSourceType()
    {
        if ((t.flags & TypeFlags.Object) == 0 || (t.objectFlags & ObjectFlags.ReverseMapped) == 0)
        {
            return null;
        }
        var t2 = t.AsReverseMappedType().source;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType ReverseMappedMappedType()
    {
        if ((t.flags & TypeFlags.Object) == 0 || (t.objectFlags & ObjectFlags.ReverseMapped) == 0)
        {
            return null;
        }
        var t2 = t.AsReverseMappedType().mappedType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType ReverseMappedConstraintType()
    {
        if ((t.flags & TypeFlags.Object) == 0 || (t.objectFlags & ObjectFlags.ReverseMapped) == 0)
        {
            return null;
        }
        var t2 = t.AsReverseMappedType().constraintType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType EvolvingArrayElementType()
    {
        if ((t.flags & TypeFlags.Object) == 0 || (t.objectFlags & ObjectFlags.EvolvingArray) == 0)
        {
            return null;
        }
        var t2 = t.AsEvolvingArrayType().elementType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType EvolvingArrayFinalType()
    {
        if ((t.flags & TypeFlags.Object) == 0 || (t.objectFlags & ObjectFlags.EvolvingArray) == 0)
        {
            return null;
        }
        var t2 = t.AsEvolvingArrayType().finalArrayType;
        if (t2 == null)
        {
            return null;
        }
        return wrapType(t2);
    }

    public TracedType[] ReferenceTypeArguments()
    {
        if ((t.flags & TypeFlags.Object) == 0 || (t.objectFlags & ObjectFlags.Reference) == 0)
        {
            return null;
        }
        return wrapTypes(t.AsTypeReference().resolvedTypeArguments);
    }

    public Node ReferenceNode()
    {
        if ((t.flags & TypeFlags.Object) == 0 || (t.objectFlags & ObjectFlags.Reference) == 0)
        {
            return null;
        }
        return t.AsTypeReference().node;
    }

    public bool IsTuple() => (t.objectFlags & ObjectFlags.Tuple) != 0;

    public Node Pattern()
    {
        if (checker == null)
        {
            return null;
        }
        return checker.patternForType.TryGetValue(t, out var p) ? p : null;
    }

    public object RecursionIdentity() => getRecursionIdentity(t).value;

    public string Display()
    {
        // Compute display text only for Anonymous|Literal types, matching TypeScript.
        // Printing a type is not free: it resolves parts of the type that checking
        // never needed, which creates new types. For unions, intersections, and
        // template literals built from deferred conditional types, that work is
        // unbounded in practice and has exhausted memory on real code.
        // Incomplete types during tracing can cause panics, which we intentionally
        // suppress (returning ""), matching TypeScript's try/catch around typeToString.
        if (checker == null)
        {
            return "";
        }
        if ((t.objectFlags & ObjectFlags.Anonymous) != 0 || (t.flags & TypeFlags.Literal) != 0)
        {
            try
            {
                return checker.TypeToString(t);
            }
            catch (Exception)
            {
                return ""; // Go: recover()
            }
        }
        return "";
    }
}
