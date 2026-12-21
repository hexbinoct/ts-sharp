// SHIM (checker lane): the API of tsc/internal/tracing/tracing.go that checker/tracer.go uses.
// Owner: whichever lane ports tracing (with --generateTrace, M6) — replace with the real port, keep these names.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;

namespace TsSharp.EventTracing;

/// <summary>Tracer is an interface for recording types during type checking.</summary>
public interface Tracer
{
    /// <summary>RecordType records a type for later dumping.</summary>
    void RecordType(TracedType t);

    /// <summary>DumpTypes writes all recorded types to disk.</summary>
    Exception DumpTypes();
}

/// <summary>TracedType is an interface that represents a type that can be traced.</summary>
public interface TracedType
{
    uint Id();
    string[] FormatFlags();
    bool IsConditional();
    Symbol Symbol();
    Symbol AliasSymbol();
    TracedType[] AliasTypeArguments();
    string IntrinsicName();
    TracedType[] UnionTypes();
    TracedType[] IntersectionTypes();
    TracedType IndexType();
    TracedType IndexedAccessObjectType();
    TracedType IndexedAccessIndexType();
    TracedType ConditionalCheckType();
    TracedType ConditionalExtendsType();
    TracedType ConditionalTrueType();
    TracedType ConditionalFalseType();
    TracedType SubstitutionBaseType();
    TracedType SubstitutionConstraintType();
    TracedType ReferenceTarget();
    TracedType[] ReferenceTypeArguments();
    Node ReferenceNode();
    TracedType ReverseMappedSourceType();
    TracedType ReverseMappedMappedType();
    TracedType ReverseMappedConstraintType();
    TracedType EvolvingArrayElementType();
    TracedType EvolvingArrayFinalType();
    bool IsTuple();
    Node Pattern();
    object RecursionIdentity();
    string Display();
}

/// <summary>Go: <c>type Phase string</c>.</summary>
public enum Phase
{
    Parse,
    Program,
    Bind,
    Check,
    CheckTypes,
    Emit,
    Session,
}

public sealed class Tracing
{
    public void Instant(Phase phase, string name, Dictionary<string, object> args) =>
        throw new NotImplementedException("port: tracing/tracing.go:Instant");

    public Action Push(Phase phase, string name, Dictionary<string, object> args, bool separateBeginAndEnd) =>
        throw new NotImplementedException("port: tracing/tracing.go:Push");

    public Tracer NewTypeTracer(int checkerIndex) =>
        throw new NotImplementedException("port: tracing/tracing.go:NewTypeTracer");
}
