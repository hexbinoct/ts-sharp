// Ported from TypeScript v7.1.2: tsc/internal/pseudochecker/type.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// Go embeds a PseudoType header in each data struct and stores the data behind an interface; here every data struct
// is a subclass of PseudoType (the Go embedding chain PseudoType <- PseudoTypeDefault <- PseudoTypeBase <- data), so
// the `As*` casts are plain reference casts that throw on a kind mismatch, like Go's type assertions.
#nullable disable
using TsSharp.Ast;

namespace TsSharp.PseudoChecking;

// `PseudoType`s are skeletons of types - partially interpreted expressions and type nodes
// composed to represent how you *should* construct a type out of them. They can be trivially
// mapped into actual types by a real `Checker`, or into a tree of `Node`s directly, without
// needing to make any intermediate types, by a `NodeBuilder`. Unlike checker `Type`s, these are
// never normalized, and multiple pseudo-types may refer to the same underlying `Type`.

// In strada, these were implicit in the AST nodes constructed in `expressionToTypeNode.ts`, which
// repurposed AST nodes for this purpose, but in so doing, often confused weather or not it had validated
// nested nodes for use at a given use-site. By keeping the mapping deferred like this, we can know we haven't
// done any use-site checks until we're ready to map the `PseudoType` into a `Node`, and can cache
// `PseudoType`s across multiple target positions.

public enum PseudoTypeKind : short
{
    Direct,
    Inferred,
    NoResult,
    MaybeConstLocation,
    Union,
    Undefined,
    Null,
    Any,
    String,
    Number,
    BigInt,
    Boolean,
    False,
    True,
    SingleCallSignature,
    Tuple,
    ObjectLiteral,
    StringLiteral,
    NumericLiteral,
    BigIntLiteral,
}

public abstract class PseudoType
{
    public PseudoTypeKind Kind;

    public PseudoType AsPseudoType() => this;

    public PseudoTypeDirect AsPseudoTypeDirect() => (PseudoTypeDirect)this;

    public PseudoTypeInferred AsPseudoTypeInferred() => (PseudoTypeInferred)this;

    public PseudoTypeNoResult AsPseudoTypeNoResult() => (PseudoTypeNoResult)this;

    public PseudoTypeMaybeConstLocation AsPseudoTypeMaybeConstLocation() => (PseudoTypeMaybeConstLocation)this;

    public PseudoTypeUnion AsPseudoTypeUnion() => (PseudoTypeUnion)this;

    public PseudoTypeSingleCallSignature AsPseudoTypeSingleCallSignature() => (PseudoTypeSingleCallSignature)this;

    public PseudoTypeTuple AsPseudoTypeTuple() => (PseudoTypeTuple)this;

    public PseudoTypeObjectLiteral AsPseudoTypeObjectLiteral() => (PseudoTypeObjectLiteral)this;

    public PseudoTypeLiteral AsPseudoTypeLiteral() => (PseudoTypeLiteral)this;
}

public class PseudoTypeDefault : PseudoType
{
}

public class PseudoTypeBase : PseudoTypeDefault
{
}

/// <summary>PseudoTypeDirect directly encodes the type referred to by a given TypeNode</summary>
public sealed class PseudoTypeDirect : PseudoTypeBase
{
    public Node TypeNode;
}

/// <summary>
/// PseudoTypeInferred directly encodes the type referred to by a given Expression
/// These represent cases where the expression was too complex for the pseudochecker.
/// Most of the time, these locations will produce an error under ID.
/// Specific error nodes (shorthand properties, spread assignments, etc.) are stored on the
/// ErrorNodes field, collected during pseudochecker construction.
/// </summary>
public sealed class PseudoTypeInferred : PseudoTypeBase
{
    public Node Expression;
    public Node[] ErrorNodes;
    public bool IsSignatureReturn;
}

/// <summary>
/// PseudoTypeNoResult is analogous to PseudoTypeInferred in that it references a case
/// where the type was too complex for the pseudochecker. Rather than an expression, however,
/// it is referring to the return type of a signature or declaration.
/// </summary>
public sealed class PseudoTypeNoResult : PseudoTypeBase
{
    public Node Declaration;
}

/// <summary>
/// PseudoTypeMaybeConstLocation encodes the const/regular types of a location so the builder
/// can later select the appropriate pseudotype based on the location's context. This is used
/// to ensure accuracy in nested expressions without exposing type-based functionality to the pseudochecker.
/// A nodebuilder that doesn't do contextual typing would need to, as policy, reject these types if they
/// are in a contextually typed position! (Otherwise they could pick one, but either type could be wrong, depending on context!)
/// At the top-level, which is generally what ID is concerned with, nothing is contextually typed, so these cases don't generally
/// cause problems. Once you get into reused nodes in nested expressions, however, this becomes important.
/// In strada, checker `isConstContext` functionality exposed to the pseudochecker + type comparison sanity checking
/// on nested results masks the need for this abstraction, but with it present it clearly highlights a shortcoming
/// of the ID infernce model and how "standalone" it can(n't) truly be without substantial restrictions on expression inference.
/// </summary>
public sealed class PseudoTypeMaybeConstLocation : PseudoTypeBase
{
    public Node Node;
    public PseudoType ConstType;
    public PseudoType RegularType;
}

/// <summary>PseudoTypeUnion is a collection of psudotypes joined into a union</summary>
public sealed class PseudoTypeUnion : PseudoTypeBase
{
    public PseudoType[] Types;
}

public sealed class PseudoParameter
{
    public bool Rest;
    public Node Name;
    public bool Optional;
    public PseudoType Type;
}

/// <summary>PseudoTypeSingleCallSignature represents an object type with a single call signature, like an arrow or function expression</summary>
public sealed class PseudoTypeSingleCallSignature : PseudoTypeBase
{
    public Node Signature;
    public PseudoParameter[] Parameters;
    public TypeParameterDeclaration[] TypeParameters;
    public PseudoType ReturnType;
}

/// <summary>PseudoTypeTuple represents a tuple originaing from an `as const` array literal</summary>
public sealed class PseudoTypeTuple : PseudoTypeBase
{
    public PseudoType[] Elements;
}

public abstract class PseudoObjectElement
{
    public Node Name;
    public bool Optional;
    public PseudoObjectElementKind Kind;

    public PseudoObjectElement AsPseudoObjectElement() => this;

    public Node Signature()
    {
        switch (Kind)
        {
            case PseudoObjectElementKind.Method:
                return AsPseudoObjectMethod().Signature;
            case PseudoObjectElementKind.SetAccessor:
                return AsPseudoSetAccessor().Signature;
            case PseudoObjectElementKind.GetAccessor:
                return AsPseudoGetAccessor().Signature;
            default:
                return null;
        }
    }

    public PseudoObjectMethod AsPseudoObjectMethod() => (PseudoObjectMethod)this;

    public PseudoPropertyAssignment AsPseudoPropertyAssignment() => (PseudoPropertyAssignment)this;

    public PseudoSetAccessor AsPseudoSetAccessor() => (PseudoSetAccessor)this;

    public PseudoGetAccessor AsPseudoGetAccessor() => (PseudoGetAccessor)this;
}

public enum PseudoObjectElementKind : sbyte
{
    Method,
    PropertyAssignment,
    SetAccessor,
    GetAccessor,
}

public sealed class PseudoObjectMethod : PseudoObjectElement
{
    public new Node Signature;
    public TypeParameterDeclaration[] TypeParameters;
    public PseudoParameter[] Parameters;
    public PseudoType ReturnType;
}

public sealed class PseudoPropertyAssignment : PseudoObjectElement
{
    public bool Readonly;
    public PseudoType Type;
}

public sealed class PseudoSetAccessor : PseudoObjectElement
{
    public new Node Signature;
    public PseudoParameter Parameter;
}

public sealed class PseudoGetAccessor : PseudoObjectElement
{
    public new Node Signature;
    public PseudoType Type;
}

/// <summary>PseudoTypeObjectLiteral represents an object type originaing from an object literal</summary>
public sealed class PseudoTypeObjectLiteral : PseudoTypeBase
{
    public PseudoObjectElement[] Elements;
}

/// <summary>PseudoTypeLiteral represents a literal type</summary>
public sealed class PseudoTypeLiteral : PseudoTypeBase
{
    public Node Node;
}

public static partial class PseudoCheckerUtil
{
    internal static PseudoType newPseudoType(PseudoTypeKind kind, PseudoType data)
    {
        var n = data.AsPseudoType();
        n.Kind = kind;
        return n;
    }

    public static readonly PseudoType PseudoTypeUndefined = newPseudoType(PseudoTypeKind.Undefined, new PseudoTypeBase());
    public static readonly PseudoType PseudoTypeNull = newPseudoType(PseudoTypeKind.Null, new PseudoTypeBase());
    public static readonly PseudoType PseudoTypeAny = newPseudoType(PseudoTypeKind.Any, new PseudoTypeBase());
    public static readonly PseudoType PseudoTypeString = newPseudoType(PseudoTypeKind.String, new PseudoTypeBase());
    public static readonly PseudoType PseudoTypeNumber = newPseudoType(PseudoTypeKind.Number, new PseudoTypeBase());
    public static readonly PseudoType PseudoTypeBigInt = newPseudoType(PseudoTypeKind.BigInt, new PseudoTypeBase());
    public static readonly PseudoType PseudoTypeBoolean = newPseudoType(PseudoTypeKind.Boolean, new PseudoTypeBase());
    public static readonly PseudoType PseudoTypeFalse = newPseudoType(PseudoTypeKind.False, new PseudoTypeBase());
    public static readonly PseudoType PseudoTypeTrue = newPseudoType(PseudoTypeKind.True, new PseudoTypeBase());

    public static PseudoType NewPseudoTypeDirect(Node typeNode) =>
        newPseudoType(PseudoTypeKind.Direct, new PseudoTypeDirect { TypeNode = typeNode });

    public static PseudoType NewPseudoTypeInferred(Node expr, bool isSignatureReturn) =>
        newPseudoType(PseudoTypeKind.Inferred, new PseudoTypeInferred { Expression = expr, IsSignatureReturn = isSignatureReturn });

    public static PseudoType NewPseudoTypeInferredWithErrors(Node expr, bool isSignatureReturn, NodeSlice errorNodes) =>
        newPseudoType(PseudoTypeKind.Inferred, new PseudoTypeInferred { Expression = expr, ErrorNodes = errorNodes, IsSignatureReturn = isSignatureReturn });

    public static PseudoType NewPseudoTypeNoResult(Node decl) =>
        newPseudoType(PseudoTypeKind.NoResult, new PseudoTypeNoResult { Declaration = decl });

    public static PseudoType NewPseudoTypeMaybeConstLocation(Node loc, PseudoType ct, PseudoType reg) =>
        newPseudoType(PseudoTypeKind.MaybeConstLocation, new PseudoTypeMaybeConstLocation { Node = loc, ConstType = ct, RegularType = reg });

    public static PseudoType NewPseudoTypeUnion(PseudoType[] types) =>
        newPseudoType(PseudoTypeKind.Union, new PseudoTypeUnion { Types = types });

    public static PseudoParameter NewPseudoParameter(bool isRest, Node name, bool isOptional, PseudoType t) =>
        new() { Rest = isRest, Name = name, Optional = isOptional, Type = t };

    public static PseudoType NewPseudoTypeSingleCallSignature(Node signature, PseudoParameter[] parameters, TypeParameterDeclaration[] typeParameters, PseudoType returnType) =>
        newPseudoType(PseudoTypeKind.SingleCallSignature, new PseudoTypeSingleCallSignature
        {
            Signature = signature,
            Parameters = parameters,
            TypeParameters = typeParameters,
            ReturnType = returnType,
        });

    public static PseudoType NewPseudoTypeTuple(PseudoType[] elements) =>
        newPseudoType(PseudoTypeKind.Tuple, new PseudoTypeTuple
        {
            Elements = elements,
        });

    internal static PseudoObjectElement newPseudoObjectElement(PseudoObjectElementKind kind, Node name, bool optional, PseudoObjectElement data)
    {
        var e = data.AsPseudoObjectElement();
        e.Kind = kind;
        e.Name = name;
        e.Optional = optional;
        return e;
    }

    public static PseudoObjectElement NewPseudoObjectMethod(Node signature, Node name, bool optional, TypeParameterDeclaration[] typeParameters, PseudoParameter[] parameters, PseudoType returnType) =>
        newPseudoObjectElement(PseudoObjectElementKind.Method, name, optional, new PseudoObjectMethod
        {
            Signature = signature,
            TypeParameters = typeParameters,
            Parameters = parameters,
            ReturnType = returnType,
        });

    public static PseudoObjectElement NewPseudoPropertyAssignment(bool @readonly, Node name, bool optional, PseudoType t) =>
        newPseudoObjectElement(PseudoObjectElementKind.PropertyAssignment, name, optional, new PseudoPropertyAssignment
        {
            Readonly = @readonly,
            Type = t,
        });

    public static PseudoObjectElement NewPseudoSetAccessor(Node signature, Node name, bool optional, PseudoParameter p) =>
        newPseudoObjectElement(PseudoObjectElementKind.SetAccessor, name, optional, new PseudoSetAccessor
        {
            Signature = signature,
            Parameter = p,
        });

    public static PseudoObjectElement NewPseudoGetAccessor(Node signature, Node name, bool optional, PseudoType t) =>
        newPseudoObjectElement(PseudoObjectElementKind.GetAccessor, name, optional, new PseudoGetAccessor
        {
            Signature = signature,
            Type = t,
        });

    public static PseudoType NewPseudoTypeObjectLiteral(PseudoObjectElement[] elements) =>
        newPseudoType(PseudoTypeKind.ObjectLiteral, new PseudoTypeObjectLiteral
        {
            Elements = elements,
        });

    public static PseudoType NewPseudoTypeStringLiteral(Node node) =>
        newPseudoType(PseudoTypeKind.StringLiteral, new PseudoTypeLiteral
        {
            Node = node,
        });

    public static PseudoType NewPseudoTypeNumericLiteral(Node node) =>
        newPseudoType(PseudoTypeKind.NumericLiteral, new PseudoTypeLiteral
        {
            Node = node,
        });

    public static PseudoType NewPseudoTypeBigIntLiteral(Node node) =>
        newPseudoType(PseudoTypeKind.BigIntLiteral, new PseudoTypeLiteral
        {
            Node = node,
        });
}
