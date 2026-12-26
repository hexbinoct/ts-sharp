// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 24437-26441: tuple and array type
// predicates, type alias references, declared types of symbols, enums, type nodes, type references, tuple types,
// literal types).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Evaluation;
using TsSharp.JsNum;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    // C#-only helper for part E: Go's append(s, items...) on a slice used as a value (always copies here).
    internal static T[] partE_append<T>(T[] s, params ReadOnlySpan<T> items)
    {
        var n = s == null ? 0 : s.Length;
        var result = new T[n + items.Length];
        if (n != 0)
        {
            s.CopyTo(result, 0);
        }
        items.CopyTo(result.AsSpan(n));
        return result;
    }

    // Return count of ending consecutive tuple elements of the given kind(s)
    internal static int getEndElementCount(TupleType t, ElementFlags flags)
    {
        for (var i = len(t.elementInfos); i > 0; i--)
        {
            if ((t.elementInfos[i - 1].flags & flags) == 0)
            {
                return len(t.elementInfos) - i;
            }
        }
        return len(t.elementInfos);
    }

    internal static int getTotalFixedElementCount(TupleType t) => t.fixedLength + getEndElementCount(t, ElementFlags.Fixed);
}

public sealed partial class Checker
{
    internal Type[] getElementTypes(Type t)
    {
        var typeArguments = getTypeArguments(t);
        var arity = getTypeReferenceArity(t);
        if (len(typeArguments) == arity)
        {
            return typeArguments;
        }
        return typeArguments.AsSpan(0, arity).ToArray();
    }

    internal int getTypeReferenceArity(Type t)
    {
        // PERF: Go: len(t.TargetInterfaceType().TypeParameters()); TypeParameters() copies here, so count directly.
        var all = t.TargetInterfaceType().allTypeParameters;
        return len(all) == 0 ? 0 : all.Length - 1;
    }

    internal bool isArrayType(Type t) =>
        (t.objectFlags & ObjectFlags.Reference) != 0 && (t.Target() == globalArrayType || t.Target() == globalReadonlyArrayType);

    internal bool isReadonlyArrayType(Type t) => (t.objectFlags & ObjectFlags.Reference) != 0 && t.Target() == globalReadonlyArrayType;
}

public static partial class CheckerUtil
{
    internal static bool isTupleType(Type t) => (t.objectFlags & ObjectFlags.Reference) != 0 && (t.Target().objectFlags & ObjectFlags.Tuple) != 0;

    internal static bool isMutableTupleType(Type t) => isTupleType(t) && !t.TargetTupleType().@readonly;

    internal static bool isGenericTupleType(Type t) => isTupleType(t) && (t.TargetTupleType().combinedFlags & ElementFlags.Variadic) != 0;

    internal static bool isSingleElementGenericTupleType(Type t) => isGenericTupleType(t) && len(t.TargetTupleType().elementInfos) == 1;
}

public sealed partial class Checker
{
    internal bool isArrayOrTupleType(Type t) => isArrayType(t) || isTupleType(t);

    internal bool isMutableArrayOrTuple(Type t) => isArrayType(t) && !isReadonlyArrayType(t) || isTupleType(t) && !t.TargetTupleType().@readonly;

    internal Type getElementTypeOfArrayType(Type t)
    {
        if (isArrayType(t))
        {
            return getTypeArguments(t)[0];
        }
        return null;
    }

    internal bool isArrayLikeType(Type t) =>
        // A type is array-like if it is a reference to the global Array or global ReadonlyArray type,
        // or if it is not the undefined or null type and if it is assignable to ReadonlyArray<any>
        isArrayType(t) || (t.flags & TypeFlags.Nullable) == 0 && isTypeAssignableTo(t, anyReadonlyArrayType);

    internal bool isMutableArrayLikeType(Type t) =>
        // A type is mutable-array-like if it is a reference to the global Array type, or if it is not the
        // any, undefined, null or never type and if it is assignable to Array<any>
        isMutableArrayOrTuple(t) || (t.flags & (TypeFlags.Any | TypeFlags.Nullable | TypeFlags.Never)) == 0 && isTypeAssignableTo(t, anyArrayType);

    internal bool isEmptyArrayLiteralType(Type t)
    {
        var elementType = getElementTypeOfArrayType(t);
        return elementType != null && isEmptyLiteralType(elementType);
    }

    internal bool isEmptyLiteralType(Type t)
    {
        if (strictNullChecks)
        {
            return t == implicitNeverType;
        }
        return t == undefinedWideningType;
    }

    internal bool isTupleLikeType(Type t)
    {
        if (isTupleType(t) || getPropertyOfType(t, "0") != null)
        {
            return true;
        }
        if (isArrayLikeType(t))
        {
            var lengthType = getTypeOfPropertyOfType(t, "length");
            if (lengthType != null)
            {
                return everyType(lengthType, static t => (t.flags & TypeFlags.NumberLiteral) != 0);
            }
        }
        return false;
    }

    internal bool isArrayOrTupleLikeType(Type t) => isArrayLikeType(t) || isTupleLikeType(t);

    internal bool isArrayOrTupleOrIntersection(Type t) => (t.flags & TypeFlags.Intersection) != 0 && CoreUtil.Every(t.Types(), isArrayOrTupleType);

    internal Type getTupleElementType(Type t, int index)
    {
        var propType = getTypeOfPropertyOfType(t, index.ToString(CultureInfo.InvariantCulture));
        if (propType != null)
        {
            return propType;
        }
        if (everyType(t, isTupleType))
        {
            return getTupleElementTypeOutOfStartCount(t, index, CoreUtil.IfElse(compilerOptions.NoUncheckedIndexedAccess == Tristate.TSTrue, undefinedType, null));
        }
        return null;
    }

    /**
     * Get type from reference to type alias. When a type alias is generic, the declared type of the type alias may include
     * references to the type parameters of the alias. We replace those with the actual type arguments by instantiating the
     * declared type. Instantiations are cached using the type identities of the type arguments as the key.
     */
    internal Type getTypeFromTypeAliasReference(Node node, Symbol symbol)
    {
        var typeArguments = node.TypeArguments();
        if ((symbol.CheckFlags() & CheckFlags.Unresolved) != 0)
        {
            var alias = new TypeAlias { symbol = symbol, typeArguments = CoreUtil.Map(typeArguments, this, static (c, n) => c.getTypeFromTypeNode(n)) };
            var key = getAliasKey(alias);
            var errorType = errorTypes.GetValueOrDefault(key);
            if (errorType == null)
            {
                errorType = newIntrinsicType(TypeFlags.Any, "error");
                errorType.alias = alias;
                errorTypes[key] = errorType;
            }
            return errorType;
        }
        var t = getDeclaredTypeOfSymbol(symbol);
        var typeParameters = typeAliasLinks.Get(symbol).typeParameters;
        if (len(typeParameters) != 0)
        {
            var numTypeArguments = len(typeArguments);
            var minTypeArgumentCount = getMinTypeArgumentCount(typeParameters);
            if (numTypeArguments < minTypeArgumentCount || numTypeArguments > len(typeParameters))
            {
                var message = CoreUtil.IfElse(minTypeArgumentCount == len(typeParameters),
                    Diagnostics.Generic_type_0_requires_1_type_argument_s,
                    Diagnostics.Generic_type_0_requires_between_1_and_2_type_arguments);
                error(node, message, symbolToString(symbol), minTypeArgumentCount, len(typeParameters));
                return errorType;
            }
            // We refrain from associating a local type alias with an instantiation of a top-level type alias
            // because the local alias may end up being referenced in an inferred return type where it is not
            // accessible--which in turn may lead to a large structural expansion of the type when generating
            // a .d.ts file. See #43622 for an example.
            var aliasSymbol = getAliasSymbolForTypeNode(node);
            Symbol newAliasSymbol = null;
            if (aliasSymbol != null && (isLocalTypeAlias(symbol) || !isLocalTypeAlias(aliasSymbol)))
            {
                newAliasSymbol = aliasSymbol;
            }
            Type[] aliasTypeArguments = null;
            if (newAliasSymbol != null)
            {
                aliasTypeArguments = getTypeArgumentsForAliasSymbol(newAliasSymbol);
            }
            else if (AstUtil.IsTypeReferenceType(node))
            {
                var aliasSymbol2 = resolveTypeReferenceName(node, SymbolFlags.Alias, true /*ignoreErrors*/);
                // refers to an alias import/export/reexport - by making sure we use the target as an aliasSymbol,
                // we ensure the exported symbol is used to refer to the type when it is reserialized later
                if (aliasSymbol2 != null && aliasSymbol2 != unknownSymbol)
                {
                    var resolved = resolveAlias(aliasSymbol2);
                    if (resolved != null && (resolved.Flags() & SymbolFlags.TypeAlias) != 0)
                    {
                        newAliasSymbol = resolved;
                        aliasTypeArguments = getTypeArgumentsFromNode(node);
                    }
                }
            }
            TypeAlias newAlias = null;
            if (newAliasSymbol != null)
            {
                newAlias = new TypeAlias { symbol = newAliasSymbol, typeArguments = aliasTypeArguments };
            }
            return getTypeAliasInstantiation(symbol, getTypeArgumentsFromNode(node), newAlias);
        }
        if (checkNoTypeArguments(node, symbol))
        {
            return t;
        }
        return errorType;
    }

    internal Type getTypeAliasInstantiation(Symbol symbol, Type[] typeArguments, TypeAlias alias)
    {
        var t = getDeclaredTypeOfSymbol(symbol);
        if (t == intrinsicMarkerType)
        {
            if (intrinsicTypeKinds.TryGetValue(symbol.Name(), out var typeKind) && len(typeArguments) == 1)
            {
                switch (typeKind)
                {
                    case IntrinsicTypeKind.NoInfer:
                        return getNoInferType(typeArguments[0]);
                    default:
                        return getStringMappingType(symbol, typeArguments[0]);
                }
            }
        }
        ref var links = ref typeAliasLinks.Get(symbol);
        var typeParameters = links.typeParameters;
        var key = getTypeAliasInstantiationKey(typeArguments, alias);
        var instantiation = links.instantiations.GetValueOrDefault(key);
        if (instantiation == null)
        {
            var mapper = newTypeMapper(typeParameters, fillMissingTypeArguments(typeArguments, typeParameters, getMinTypeArgumentCount(typeParameters), AstUtil.IsInJSFile(symbol.ValueDeclaration())));
            instantiation = instantiateTypeWithAlias(t, mapper, alias);
            links.instantiations[key] = instantiation;
        }
        return instantiation;
    }
}

public static partial class CheckerUtil
{
    internal static bool isLocalTypeAlias(Symbol symbol)
    {
        var declaration = CoreUtil.Find(symbol.Declarations(), isTypeAlias);
        return declaration != null && AstUtil.GetContainingFunction(declaration) != null;
    }
}

public sealed partial class Checker
{
    internal Type getDeclaredTypeOfSymbol(Symbol symbol)
    {
        var result = tryGetDeclaredTypeOfSymbol(symbol);
        if (result == null)
        {
            result = errorType;
        }
        return result;
    }

    internal Type tryGetDeclaredTypeOfSymbol(Symbol symbol)
    {
        if ((symbol.Flags() & (SymbolFlags.Class | SymbolFlags.Interface)) != 0)
        {
            return getDeclaredTypeOfClassOrInterface(symbol);
        }
        if ((symbol.Flags() & SymbolFlags.TypeParameter) != 0)
        {
            return getDeclaredTypeOfTypeParameter(symbol);
        }
        if ((symbol.Flags() & SymbolFlags.TypeAlias) != 0)
        {
            return getDeclaredTypeOfTypeAlias(symbol);
        }
        if ((symbol.Flags() & SymbolFlags.Enum) != 0)
        {
            return getDeclaredTypeOfEnum(symbol);
        }
        if ((symbol.Flags() & SymbolFlags.EnumMember) != 0)
        {
            return getDeclaredTypeOfEnumMember(symbol);
        }
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            return getDeclaredTypeOfAlias(symbol);
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static Node getTypeReferenceName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.TypeReference:
                return node.AsTypeReferenceNode().TypeName;
            case Kind.ExpressionWithTypeArguments:
            {
                // We only support expressions that are simple qualified names. For other
                // expressions this produces nil
                var expr = node.Expression();
                if (AstUtil.IsEntityNameExpression(expr))
                {
                    return expr;
                }
                break;
            }
        }
        return null;
    }
}

public sealed partial class Checker
{
    internal TypeAlias getAliasForTypeNode(Node node)
    {
        var symbol = getAliasSymbolForTypeNode(node);
        if (symbol != null)
        {
            return new TypeAlias { symbol = symbol, typeArguments = getTypeArgumentsForAliasSymbol(symbol) };
        }
        return null;
    }

    internal Symbol getAliasSymbolForTypeNode(Node node)
    {
        var host = node.Parent;
        while (AstUtil.IsParenthesizedTypeNode(host) || AstUtil.IsTypeOperatorNode(host) && host.AsTypeOperatorNode().Operator == Kind.ReadonlyKeyword)
        {
            host = host.Parent;
        }
        if (isTypeAlias(host))
        {
            return getSymbolOfDeclaration(host);
        }
        return null;
    }

    internal Type[] getTypeArgumentsForAliasSymbol(Symbol symbol)
    {
        if (symbol != null)
        {
            return getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(symbol);
        }
        return null;
    }

    internal Type[] getOuterTypeParametersOfClassOrInterface(Symbol symbol)
    {
        var declaration = getClassOrInterfaceLikeDeclaration(symbol);
        Debug.Assert(declaration != null, "Class was missing valueDeclaration -OR- non-class had no interface declarations");
        return getOuterTypeParameters(declaration, false /*includeThisTypes*/);
    }

    // Returns the declaration used to obtain a class, interface, or function symbol's outer type parameters.
    internal Node getClassOrInterfaceLikeDeclaration(Symbol symbol)
    {
        if ((symbol.Flags() & (SymbolFlags.Class | SymbolFlags.Function)) != 0)
        {
            return symbol.ValueDeclaration();
        }
        return CoreUtil.Find(symbol.Declarations(), static (Node d) =>
        {
            if (AstUtil.IsInterfaceDeclaration(d))
            {
                return true;
            }
            if (!AstUtil.IsVariableDeclaration(d))
            {
                return false;
            }
            var initializer = d.Initializer();
            return initializer != null && AstUtil.IsFunctionExpressionOrArrowFunction(initializer);
        });
    }

    internal bool canGetTypeParametersOfClassOrInterface(Symbol symbol) => getClassOrInterfaceLikeDeclaration(symbol) != null;

    // Return the outer type parameters of a node or undefined if the node has no outer type parameters.
    internal Type[] getOuterTypeParameters(Node node, bool includeThisTypes)
    {
        while (true)
        {
            node = node.Parent;
            if (node == null)
            {
                return null;
            }
            var kind = node.Kind;
            switch (kind)
            {
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                case Kind.InterfaceDeclaration:
                case Kind.CallSignature:
                case Kind.ConstructSignature:
                case Kind.MethodSignature:
                case Kind.FunctionType:
                case Kind.ConstructorType:
                case Kind.FunctionDeclaration:
                case Kind.MethodDeclaration:
                case Kind.FunctionExpression:
                case Kind.ArrowFunction:
                case Kind.TypeAliasDeclaration:
                case Kind.JSTypeAliasDeclaration:
                case Kind.MappedType:
                case Kind.ConditionalType:
                {
                    var outerTypeParameters = getOuterTypeParameters(node, includeThisTypes);
                    if ((kind == Kind.FunctionExpression || kind == Kind.ArrowFunction || AstUtil.IsObjectLiteralMethod(node)) && isContextSensitive(node))
                    {
                        var signature = CoreUtil.FirstOrNil<Signature>(getSignaturesOfType(getTypeOfSymbol(getSymbolOfDeclaration(node)), SignatureKind.Call));
                        if (signature != null && len(signature.TypeParameters()) != 0)
                        {
                            return partE_append(outerTypeParameters, signature.TypeParameters());
                        }
                    }
                    if (kind == Kind.MappedType)
                    {
                        return partE_append(outerTypeParameters, getDeclaredTypeOfTypeParameter(getSymbolOfDeclaration(node.AsMappedTypeNode().TypeParameter)));
                    }
                    if (kind == Kind.ConditionalType)
                    {
                        return partE_append(outerTypeParameters, getInferTypeParameters(node));
                    }
                    var outerAndOwnTypeParameters = appendTypeParameters(outerTypeParameters, node.TypeParameters());
                    Type thisType = null;
                    if (includeThisTypes && (kind == Kind.ClassDeclaration || kind == Kind.ClassExpression || kind == Kind.InterfaceDeclaration))
                    {
                        thisType = getDeclaredTypeOfClassOrInterface(getSymbolOfDeclaration(node)).AsInterfaceType().thisType;
                    }
                    if (thisType != null)
                    {
                        return partE_append(outerAndOwnTypeParameters, thisType);
                    }
                    return outerAndOwnTypeParameters;
                }
            }
        }
    }

    internal Type[] getInferTypeParameters(Node node)
    {
        List<Type> result = null;
        foreach (var (_, symbol) in node.Locals().All())
        {
            if ((symbol.Flags() & SymbolFlags.TypeParameter) != 0)
            {
                (result ??= new()).Add(getDeclaredTypeOfSymbol(symbol));
            }
        }
        if (result == null)
        {
            return null;
        }
        GoSort.SortFunc(result, CompareTypes);
        return result.ToArray();
    }

    // The local type parameters are the combined set of type parameters from all declarations of the class,
    // interface, or type alias.
    internal Type[] getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(Symbol symbol) =>
        appendLocalTypeParametersOfClassOrInterfaceOrTypeAlias(null, symbol);

    internal Type[] appendLocalTypeParametersOfClassOrInterfaceOrTypeAlias(Type[] types, Symbol symbol)
    {
        foreach (var node in symbol.Declarations() ?? [])
        {
            if (AstUtil.NodeKindIs(node, Kind.InterfaceDeclaration, Kind.ClassDeclaration, Kind.ClassExpression) || isTypeAlias(node))
            {
                types = appendTypeParameters(types, node.TypeParameters());
            }
        }
        return types;
    }

    // Appends the type parameters given by a list of declarations to a set of type parameters and returns the resulting set.
    // The function allocates a new array if the input type parameter set is undefined, but otherwise it modifies the set
    // in-place and returns the same array.
    internal Type[] appendTypeParameters(Type[] typeParameters, Node[] declarations)
    {
        foreach (var declaration in declarations ?? [])
        {
            typeParameters = CoreUtil.AppendIfUnique(typeParameters, getDeclaredTypeOfTypeParameter(getSymbolOfDeclaration(declaration)));
        }
        return typeParameters;
    }

    internal Type getDeclaredTypeOfTypeParameter(Symbol symbol)
    {
        ref var links = ref declaredTypeLinks.Get(symbol);
        if (links.declaredType == null)
        {
            links.declaredType = newTypeParameter(symbol);
        }
        return links.declaredType;
    }

    internal Type getDeclaredTypeOfTypeAlias(Symbol symbol)
    {
        ref var links = ref typeAliasLinks.Get(symbol);
        if (links.declaredType == null)
        {
            // Note that we use the links object as the target here because the symbol object is used as the unique
            // identity for resolution of the 'type' property in SymbolLinks.
            if (!pushTypeResolution(symbol, TypeSystemPropertyName.DeclaredType))
            {
                return errorType;
            }
            var declaration = CoreUtil.Find(symbol.Declarations(), AstUtil.IsTypeOrJSTypeAliasDeclaration);
            var typeNode = declaration.Type();
            var t = getTypeFromTypeNode(typeNode);
            if (popTypeResolution())
            {
                var typeParameters = getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(symbol);
                if (len(typeParameters) != 0)
                {
                    // Initialize the instantiation cache for generic type aliases. The declared type corresponds to
                    // an instantiation of the type alias with the type parameters supplied as type arguments.
                    links.typeParameters = typeParameters;
                    links.instantiations = new CacheHashMap<Type>();
                    links.instantiations[getTypeListKey(typeParameters)] = t;
                }
                if (t == intrinsicMarkerType && symbol.Name() == "BuiltinIteratorReturn")
                {
                    t = getBuiltinIteratorReturnType();
                }
            }
            else
            {
                var errorNode = declaration.Name();
                if (errorNode == null)
                {
                    errorNode = declaration;
                }
                error(errorNode, Diagnostics.Type_alias_0_circularly_references_itself, symbolToString(symbol));
                t = errorType;
            }
            if (links.declaredType == null)
            {
                links.declaredType = t;
            }
        }
        return links.declaredType;
    }

    internal Type getDeclaredTypeOfEnum(Symbol symbol)
    {
        ref var links = ref declaredTypeLinks.Get(symbol);
        if (!(links.declaredType != null))
        {
            List<Type> memberTypeList = null;
            foreach (var declaration in symbol.Declarations() ?? [])
            {
                if (declaration.Kind == Kind.EnumDeclaration)
                {
                    foreach (var member in declaration.Members() ?? [])
                    {
                        if (!AstUtil.HasDynamicName(member))
                        {
                            var memberSymbol = getSymbolOfDeclaration(member);
                            var value = getEnumMemberValue(member).Value;
                            Type memberType;
                            if (value != null)
                            {
                                memberType = getEnumLiteralType(value, symbol, memberSymbol);
                            }
                            else
                            {
                                memberType = createComputedEnumType(memberSymbol);
                            }
                            declaredTypeLinks.Get(memberSymbol).declaredType = getFreshTypeOfLiteralType(memberType);
                            (memberTypeList ??= new()).Add(memberType);
                        }
                    }
                }
            }
            Type enumType;
            if (len(memberTypeList) != 0)
            {
                enumType = getUnionTypeEx(asSpan(memberTypeList), UnionReduction.Literal, new TypeAlias { symbol = symbol }, null /*origin*/);
            }
            else
            {
                enumType = createComputedEnumType(symbol);
            }
            if ((enumType.flags & TypeFlags.Union) != 0)
            {
                enumType.flags |= TypeFlags.EnumLiteral;
                enumType.symbol = symbol;
            }
            links.declaredType = enumType;
        }
        return links.declaredType;
    }

    internal Result getEnumMemberValue(Node node)
    {
        computeEnumMemberValues(node.Parent);
        return enumMemberLinks.Get(node).value;
    }

    internal Type createComputedEnumType(Symbol symbol)
    {
        var regularType = newLiteralType(TypeFlags.Enum, null, null);
        regularType.symbol = symbol;
        var freshType = newLiteralType(TypeFlags.Enum, null, regularType);
        freshType.symbol = symbol;
        regularType.AsLiteralType().freshType = freshType;
        freshType.AsLiteralType().freshType = freshType;
        return regularType;
    }

    internal Type getDeclaredTypeOfEnumMember(Symbol symbol)
    {
        ref var links = ref declaredTypeLinks.Get(symbol);
        if (!(links.declaredType != null))
        {
            var enumType = getDeclaredTypeOfEnum(getParentOfSymbol(symbol));
            if (links.declaredType == null)
            {
                links.declaredType = enumType;
            }
        }
        return links.declaredType;
    }

    internal void computeEnumMemberValues(Node node)
    {
        ref var nodeLinks = ref this.nodeLinks.Get(node);
        if (!((nodeLinks.flags & NodeCheckFlags.EnumValuesComputed) != 0))
        {
            nodeLinks.flags |= NodeCheckFlags.EnumValuesComputed;
            var autoValue = new StrongBox<Number>(0);
            Node previous = null;
            foreach (var member in node.Members() ?? [])
            {
                var result = computeEnumMemberValue(member, autoValue, previous);
                enumMemberLinks.Get(member).value = result;
                if (result.Value is Number value)
                {
                    var nextValue = value + 1;
                    autoValue = new StrongBox<Number>(nextValue);
                }
                else
                {
                    autoValue = null;
                }
                previous = member;
            }
        }
    }

    internal Result computeEnumMemberValue(Node member, StrongBox<Number> autoValue, Node previous)
    {
        if (AstUtil.IsComputedNonLiteralName(member.Name()))
        {
            error(member.Name(), Diagnostics.Computed_property_names_are_not_allowed_in_enums);
        }
        else if (AstUtil.IsBigIntLiteral(member.Name()))
        {
            error(member.Name(), Diagnostics.An_enum_member_cannot_have_a_numeric_name);
        }
        else
        {
            var text = AstUtil.GetTextOfPropertyName(member.Name());
            if (JsNumUtil.IsNumericLiteralName(text) && !AstUtil.IsInfinityOrNaNString(text))
            {
                error(member.Name(), Diagnostics.An_enum_member_cannot_have_a_numeric_name);
            }
        }
        if (member.Initializer() != null)
        {
            return computeConstantEnumMemberValue(member);
        }
        // In ambient non-const numeric enum declarations, enum members without initializers are
        // considered computed members (as opposed to having auto-incremented values).
        if ((member.Parent.Flags & NodeFlags.Ambient) != 0 && !AstUtil.IsEnumConst(member.Parent))
        {
            return EvaluatorUtil.NewResult(null, false, false, false);
        }
        // If the member declaration specifies no value, the member is considered a constant enum member.
        // If the member is the first member in the enum declaration, it is assigned the value zero.
        // Otherwise, it is assigned the value of the immediately preceding member plus one, and an error
        // occurs if the immediately preceding member is not a constant enum member.
        if (autoValue == null)
        {
            error(member.Name(), Diagnostics.Enum_member_must_have_initializer);
            return EvaluatorUtil.NewResult(null, false, false, false);
        }
        if (compilerOptions.GetIsolatedModules() && previous != null && previous.Initializer() != null)
        {
            var prevValue = getEnumMemberValue(previous);
            var prevIsNum = prevValue.Value is Number;
            if (!prevIsNum || prevValue.ResolvedOtherFiles)
            {
                error(member.Name(), Diagnostics.Enum_member_following_a_non_literal_numeric_member_must_have_an_initializer_when_isolatedModules_is_enabled);
            }
        }
        return EvaluatorUtil.NewResult(autoValue.Value, false, false, false);
    }

    internal Result computeConstantEnumMemberValue(Node member)
    {
        var isConstEnum = AstUtil.IsEnumConst(member.Parent);
        var initializer = member.Initializer();
        var result = evaluate(initializer, member);
        if (result.Value != null)
        {
            if (isConstEnum)
            {
                if (result.Value is Number numValue && (numValue.IsInf() || numValue.IsNaN()))
                {
                    error(initializer, CoreUtil.IfElse(numValue.IsNaN(),
                        Diagnostics.X_const_enum_member_initializer_was_evaluated_to_disallowed_value_NaN,
                        Diagnostics.X_const_enum_member_initializer_was_evaluated_to_a_non_finite_value));
                }
            }
            if (compilerOptions.GetIsolatedModules())
            {
                if (result.Value is string && !result.IsSyntacticallyString)
                {
                    var memberName = member.Parent.Name().Text() + "." + member.Name().Text();
                    error(initializer, Diagnostics.X_0_has_a_string_type_but_must_have_syntactically_recognizable_string_syntax_when_isolatedModules_is_enabled, memberName);
                }
            }
        }
        else if (isConstEnum)
        {
            error(initializer, Diagnostics.X_const_enum_member_initializers_must_be_constant_expressions);
        }
        else if ((member.Parent.Flags & NodeFlags.Ambient) != 0)
        {
            error(initializer, Diagnostics.In_ambient_enum_declarations_member_initializer_must_be_constant_expression);
        }
        else
        {
            checkTypeAssignableTo(checkExpression(initializer), numberType, initializer, Diagnostics.Type_0_is_not_assignable_to_type_1_as_required_for_computed_enum_member_values);
        }
        return result;
    }

    internal Result evaluateEntity(Node expr, Node location)
    {
        switch (expr.Kind)
        {
            case Kind.Identifier:
            case Kind.PropertyAccessExpression:
            {
                var symbol = resolveEntityName(expr, SymbolFlags.Value, true /*ignoreErrors*/, false, null);
                if (symbol == null)
                {
                    return EvaluatorUtil.NewResult(null, false, false, false);
                }
                if (expr.Kind == Kind.Identifier)
                {
                    if (AstUtil.IsInfinityOrNaNString(expr.Text()) && (symbol == getGlobalSymbol(expr.Text(), SymbolFlags.Value, null /*diagnostic*/)))
                    {
                        // Technically we resolved a global lib file here, but the decision to treat this as numeric
                        // is more predicated on the fact that the single-file resolution *didn't* resolve to a
                        // different meaning of `Infinity` or `NaN`. Transpilers handle this no problem.
                        return EvaluatorUtil.NewResult(JsNumUtil.FromString(expr.Text()), false, false, false);
                    }
                }
                if ((symbol.Flags() & SymbolFlags.EnumMember) != 0)
                {
                    if (location != null)
                    {
                        return evaluateEnumMember(expr, symbol, location);
                    }
                    return getEnumMemberValue(symbol.ValueDeclaration());
                }
                if (isConstantVariable(symbol))
                {
                    var declaration = symbol.ValueDeclaration();
                    if (declaration != null && AstUtil.IsVariableDeclaration(declaration) && declaration.Type() == null && declaration.Initializer() != null &&
                        (location == null || declaration != location && isBlockScopedNameDeclaredBeforeUse(declaration, location)))
                    {
                        var result = evaluate(declaration.Initializer(), declaration);
                        if (location != null && AstUtil.GetSourceFileOfNode(location) != AstUtil.GetSourceFileOfNode(declaration))
                        {
                            return EvaluatorUtil.NewResult(result.Value, false, true, true);
                        }
                        return EvaluatorUtil.NewResult(result.Value, result.IsSyntacticallyString, result.ResolvedOtherFiles, true /*hasExternalReferences*/);
                    }
                }
                return EvaluatorUtil.NewResult(null, false, false, false);
            }
            case Kind.ElementAccessExpression:
            {
                var root = expr.Expression();
                if (AstUtil.IsEntityNameExpression(root) && AstUtil.IsStringLiteralLike(expr.AsElementAccessExpression().ArgumentExpression))
                {
                    var rootSymbol = resolveEntityName(root, SymbolFlags.Value, true /*ignoreErrors*/, false, null);
                    if (rootSymbol != null && (rootSymbol.Flags() & SymbolFlags.Enum) != 0)
                    {
                        var name = expr.AsElementAccessExpression().ArgumentExpression.Text();
                        var member = rootSymbol.Exports().Get(name);
                        if (member != null && (member.Flags() & SymbolFlags.EnumMember) != 0)
                        {
                            if (location != null)
                            {
                                return evaluateEnumMember(expr, member, location);
                            }
                            return getEnumMemberValue(member.ValueDeclaration());
                        }
                    }
                }
                return EvaluatorUtil.NewResult(null, false, false, false);
            }
        }
        throw new InvalidOperationException("Unhandled case in evaluateEntity");
    }

    internal Result evaluateEnumMember(Node expr, Symbol symbol, Node location)
    {
        var declaration = symbol.ValueDeclaration();
        if (declaration == null || declaration == location)
        {
            error(expr, Diagnostics.Property_0_is_used_before_being_assigned, symbolToString(symbol));
            return EvaluatorUtil.NewResult(null, false, false, false);
        }
        if (!isBlockScopedNameDeclaredBeforeUse(declaration, location))
        {
            error(expr, Diagnostics.A_member_initializer_in_a_enum_declaration_cannot_reference_members_declared_after_it_including_members_defined_in_other_enums);
            return EvaluatorUtil.NewResult((Number)0, false, false, false);
        }
        var value = getEnumMemberValue(declaration);
        if (location.Parent != declaration.Parent)
        {
            return EvaluatorUtil.NewResult(value.Value, value.IsSyntacticallyString, value.ResolvedOtherFiles, true /*hasExternalReferences*/);
        }
        return value;
    }

    internal Type getDeclaredTypeOfAlias(Symbol symbol)
    {
        ref var links = ref declaredTypeLinks.Get(symbol);
        if (links.declaredType == null)
        {
            links.declaredType = getDeclaredTypeOfSymbol(resolveAlias(symbol));
        }
        return links.declaredType;
    }
}

public sealed partial class Checker
{
    internal Type getTypeFromTypeQueryNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            // TypeScript 1.0 spec (April 2014): 3.6.3
            // The expression is processed as an identifier expression (section 4.3)
            // or property access expression(section 4.10),
            // the widened type(section 3.9) of which becomes the result.
            var t = checkExpressionWithTypeArguments(node);
            links.resolvedType = getRegularTypeOfLiteralType(getWidenedType(t));
        }
        return links.resolvedType;
    }

    internal Type getTypeFromArrayOrTupleTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var target = getArrayOrTupleTargetType(node);
            if (target == emptyGenericType)
            {
                links.resolvedType = emptyObjectType;
            }
            else if (!(node.Kind == Kind.TupleType && CoreUtil.Some(node.Elements(), isVariadicTupleElement)) && isDeferredTypeReferenceNode(node, false))
            {
                if (node.Kind == Kind.TupleType && len(node.Elements()) == 0)
                {
                    links.resolvedType = target;
                }
                else
                {
                    links.resolvedType = createDeferredTypeReference(target, node, null /*mapper*/, null /*alias*/);
                }
            }
            else
            {
                Type[] elementTypes;
                if (node.Kind == Kind.ArrayType)
                {
                    elementTypes = [getTypeFromTypeNode(node.AsArrayTypeNode().ElementType)];
                }
                else
                {
                    elementTypes = CoreUtil.Map(node.Elements(), this, static (c, n) => c.getTypeFromTypeNode(n));
                }
                if ((target.objectFlags & ObjectFlags.Tuple) != 0)
                {
                    links.resolvedType = createNormalizedTupleTypeEx(target, elementTypes, ObjectFlags.FromTypeNode);
                }
                else
                {
                    links.resolvedType = createTypeReferenceEx(target, elementTypes, ObjectFlags.FromTypeNode);
                }
            }
        }
        return links.resolvedType;
    }

    internal bool isVariadicTupleElement(Node node) => (getTupleElementFlags(node) & ElementFlags.Variadic) != 0;

    internal Type getArrayOrTupleTargetType(Node node)
    {
        var @readonly = isReadonlyTypeOperator(node.Parent);
        var elementType = getArrayElementTypeNode(node);
        if (elementType != null)
        {
            if (@readonly)
            {
                return globalReadonlyArrayType;
            }
            return globalArrayType;
        }
        return getTupleTargetType(CoreUtil.Map(node.Elements(), getTupleElementInfo), @readonly);
    }

    internal bool isReadonlyTypeOperator(Node node) =>
        AstUtil.IsTypeOperatorNode(node) && node.AsTypeOperatorNode().Operator == Kind.ReadonlyKeyword;

    internal Type getTypeFromNamedTupleTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            if (node.AsNamedTupleMember().DotDotDotToken != null)
            {
                links.resolvedType = getTypeFromRestTypeNode(node);
            }
            else
            {
                links.resolvedType = addOptionalityEx(getTypeFromTypeNode(node.Type()), true /*isProperty*/, node.QuestionToken() != null);
            }
        }
        return links.resolvedType;
    }

    internal Type getTypeFromRestTypeNode(Node node)
    {
        var typeNode = node.Type();
        var elementTypeNode = getArrayElementTypeNode(typeNode);
        if (elementTypeNode != null)
        {
            typeNode = elementTypeNode;
        }
        return getTypeFromTypeNode(typeNode);
    }

    internal Node getArrayElementTypeNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ParenthesizedType:
                return getArrayElementTypeNode(node.Type());
            case Kind.TupleType:
                if (len(node.Elements()) == 1)
                {
                    node = node.Elements()[0];
                    if (node.Kind == Kind.RestType)
                    {
                        return getArrayElementTypeNode(node.Type());
                    }
                    if (node.Kind == Kind.NamedTupleMember && node.AsNamedTupleMember().DotDotDotToken != null)
                    {
                        return getArrayElementTypeNode(node.Type());
                    }
                }
                break;
            case Kind.ArrayType:
                return node.AsArrayTypeNode().ElementType;
        }
        return null;
    }

    internal Type getTypeFromOptionalTypeNode(Node node) =>
        addOptionalityEx(getTypeFromTypeNode(node.Type()), true /*isProperty*/, true /*isOptional*/);

    internal Type getTypeFromUnionTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var alias = getAliasForTypeNode(node);
            var types = getTemporaryTypeSet();
            foreach (var n in node.AsUnionTypeNode().Types.Nodes)
            {
                types.add(getTypeFromTypeNode(n));
            }
            links.resolvedType = getUnionTypeEx(types.AsSpan(), UnionReduction.Literal, alias, null /*origin*/);
            releaseTemporaryTypeSet(types);
        }
        return links.resolvedType;
    }

    internal Type getTypeFromIntersectionTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var alias = getAliasForTypeNode(node);
            var types = CoreUtil.Map(node.AsIntersectionTypeNode().Types.Nodes, this, static (c, n) => c.getTypeFromTypeNode(n));
            // We perform no supertype reduction for X & {} or {} & X, where X is one of string, number, bigint,
            // or a pattern literal template type. This enables union types like "a" | "b" | string & {} or
            // "aa" | "ab" | `a${string}` which preserve the literal types for purposes of statement completion.
            var noSupertypeReduction = false;
            if (len(types) == 2)
            {
                var emptyIndex = CoreUtil.Index<Type>(types, emptyTypeLiteralType);
                if (emptyIndex >= 0)
                {
                    var t = types[1 - emptyIndex];
                    noSupertypeReduction = (t.flags & (TypeFlags.String | TypeFlags.Number | TypeFlags.BigInt)) != 0 || (t.flags & TypeFlags.TemplateLiteral) != 0 && isPatternLiteralType(t);
                }
            }
            links.resolvedType = getIntersectionTypeEx(types, CoreUtil.IfElse(noSupertypeReduction, IntersectionFlags.NoSupertypeReduction, (IntersectionFlags)0), alias);
        }
        return links.resolvedType;
    }

    internal Type getTypeFromTemplateTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var spans = node.AsTemplateLiteralTypeNode().TemplateSpans;
            var texts = new string[spans.Nodes.Length + 1];
            var types = new Type[spans.Nodes.Length];
            texts[0] = node.AsTemplateLiteralTypeNode().Head.Text();
            for (var i = 0; i < spans.Nodes.Length; i++)
            {
                var span = spans.Nodes[i];
                texts[i + 1] = span.AsTemplateLiteralTypeSpan().Literal.Text();
                types[i] = getTypeFromTypeNode(span.Type());
            }
            links.resolvedType = getTemplateLiteralType(texts, types);
        }
        return links.resolvedType;
    }

    internal Type getTypeFromMappedTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var t = newObjectType(ObjectFlags.Mapped, node.Symbol());
            t.AsMappedType().declaration = node.AsMappedTypeNode();
            t.alias = getAliasForTypeNode(node);
            links.resolvedType = t;
            // Eagerly resolve the constraint type which forces an error if the constraint type circularly
            // references itself through one or more type aliases.
            getConstraintTypeFromMappedType(t);
        }
        return links.resolvedType;
    }

    internal Type getTypeFromConditionalTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var checkType = getTypeFromTypeNode(node.AsConditionalTypeNode().CheckType);
            var alias = getAliasForTypeNode(node);
            var allOuterTypeParameters = getOuterTypeParameters(node, true /*includeThisTypes*/);
            Type[] outerTypeParameters;
            if (alias != null && len(alias.typeArguments) != 0)
            {
                outerTypeParameters = allOuterTypeParameters;
            }
            else
            {
                outerTypeParameters = CoreUtil.Filter(allOuterTypeParameters, (c: this, node), static (st, tp) => st.c.isTypeParameterPossiblyReferenced(tp, st.node)); // state: no closure per call
            }
            var root = new ConditionalRoot
            {
                node = node.AsConditionalTypeNode(),
                checkType = checkType,
                extendsType = getTypeFromTypeNode(node.AsConditionalTypeNode().ExtendsType),
                isDistributive = (checkType.flags & TypeFlags.TypeParameter) != 0,
                inferTypeParameters = getInferTypeParameters(node),
                outerTypeParameters = outerTypeParameters,
                instantiations = null,
                alias = alias,
            };
            links.resolvedType = getConditionalType(root, null /*mapper*/, false /*forConstraint*/, null);
            if (outerTypeParameters != null)
            {
                root.instantiations = new CacheHashMap<Type>();
                // The identity instantiation isn't the declared type itself when the type is declared in a
                // distributive context, as instantiation maps distributed type parameters back to their
                // non-distributed form.
                if (!isInDistributiveContext(node, null /*symbol*/))
                {
                    root.instantiations[getConditionalTypeKey(outerTypeParameters, null /*alias*/, false /*forConstraint*/)] = links.resolvedType;
                }
            }
        }
        return links.resolvedType;
    }

    internal Type getConditionalType(ConditionalRoot root, TypeMapper mapper, bool forConstraint, TypeAlias alias)
    {
        Type result = null;
        List<Type> extraTypes = null;
        var tailCount = 0;
        // We loop here for an immediately nested conditional type in the false position, effectively treating
        // types of the form 'A extends B ? X : C extends D ? Y : E extends F ? Z : ...' as a single construct for
        // purposes of resolution. We also loop here when resolution of a conditional type ends in resolution of
        // another (or, through recursion, possibly the same) conditional type. In the potentially tail-recursive
        // cases we increment the tail recursion counter and stop after 1000 iterations.
        while (true)
        {
            if (tailCount == 1000)
            {
                error(currentNode, Diagnostics.Type_instantiation_is_excessively_deep_and_possibly_infinite);
                return errorType;
            }
            var checkType = instantiateType(getActualTypeVariable(root.checkType), mapper);
            var extendsType = instantiateType(root.extendsType, mapper);
            if (checkType == errorType || extendsType == errorType)
            {
                return errorType;
            }
            if (checkType == wildcardType || extendsType == wildcardType)
            {
                return wildcardType;
            }
            var checkTypeNode = AstUtil.SkipTypeParentheses(root.node.CheckType);
            var extendsTypeNode = AstUtil.SkipTypeParentheses(root.node.ExtendsType);
            // When the check and extends types are simple tuple types of the same arity, we defer resolution of the
            // conditional type when any tuple elements are generic. This is such that non-distributable conditional
            // types can be written `[X] extends [Y] ? ...` and be deferred similarly to `X extends Y ? ...`.
            var checkTuples = isSimpleTupleType(checkTypeNode) && isSimpleTupleType(extendsTypeNode) && len(checkTypeNode.Elements()) == len(extendsTypeNode.Elements());
            var checkTypeDeferred = isDeferredType(checkType, checkTuples);
            TypeMapper combinedMapper = null;
            if (len(root.inferTypeParameters) != 0)
            {
                // When we're looking at making an inference for an infer type, when we get its constraint, it'll automagically be
                // instantiated with the context, so it doesn't need the mapper for the inference context - however the constraint
                // may refer to another _root_, _uncloned_ `infer` type parameter [1], or to something mapped by `mapper` [2].
                // [1] Eg, if we have `Foo<T, U extends T>` and `Foo<number, infer B>` - `B` is constrained to `T`, which, in turn, has been instantiated
                // as `number`
                // Conversely, if we have `Foo<infer A, infer B>`, `B` is still constrained to `T` and `T` is instantiated as `A`
                // [2] Eg, if we have `Foo<T, U extends T>` and `Foo<Q, infer B>` where `Q` is mapped by `mapper` into `number` - `B` is constrained to `T`
                // which is in turn instantiated as `Q`, which is in turn instantiated as `number`.
                // So we need to:
                //    * combine `context.nonFixingMapper` with `mapper` so their constraints can be instantiated in the context of `mapper` (otherwise they'd only get inference context information)
                //    * incorporate all of the component mappers into the combined mapper for the true and false members
                // This means we have two mappers that need applying:
                //    * The original `mapper` used to create this conditional
                //    * The mapper that maps the infer type parameter to its inference result (`context.mapper`)
                var context = newInferenceContext(root.inferTypeParameters, null /*signature*/, InferenceFlags.None, null);
                if (mapper != null)
                {
                    context.nonFixingMapper = combineTypeMappers(context.nonFixingMapper, mapper);
                }
                if (!checkTypeDeferred)
                {
                    // We don't want inferences from constraints as they may cause us to eagerly resolve the
                    // conditional type instead of deferring resolution. Also, we always want strict function
                    // types rules (i.e. proper contravariance) for inferences.
                    inferTypes(context.inferences, checkType, extendsType, InferencePriority.NoConstraints | InferencePriority.AlwaysStrict, false);
                }
                // It's possible for 'infer T' type parameters to be given uninstantiated constraints when the
                // those type parameters are used in type references (see getInferredTypeParameterConstraint). For
                // that reason we need context.mapper to be first in the combined mapper. See #42636 for examples.
                if (mapper != null)
                {
                    combinedMapper = combineTypeMappers(context.mapper, mapper);
                }
                else
                {
                    combinedMapper = context.mapper;
                }
            }
            // Instantiate the extends type including inferences for 'infer T' type parameters
            Type inferredExtendsType;
            if (combinedMapper != null)
            {
                inferredExtendsType = instantiateType(root.extendsType, combinedMapper);
            }
            else
            {
                inferredExtendsType = extendsType;
            }
            // We attempt to resolve the conditional type only when the check and extends types are non-generic
            if (!checkTypeDeferred && !isDeferredType(inferredExtendsType, checkTuples))
            {
                // Return falseType for a definitely false extends check. We check an instantiations of the two
                // types with type parameters mapped to the wildcard type, the most permissive instantiations
                // possible (the wildcard type is assignable to and from all types). If those are not related,
                // then no instantiations will be and we can just return the false branch type.
                if ((inferredExtendsType.flags & TypeFlags.AnyOrUnknown) == 0 && ((checkType.flags & TypeFlags.Any) != 0 || !isTypeAssignableTo(getPermissiveInstantiation(checkType), getPermissiveInstantiation(inferredExtendsType))))
                {
                    // Return union of trueType and falseType for 'any' since it matches anything. Furthermore, for a
                    // distributive conditional type applied to the constraint of a type variable, include trueType if
                    // there are possible values of the check type that are also possible values of the extends type.
                    // We use a reverse assignability check as it is less expensive than the comparable relationship
                    // and avoids false positives of a non-empty intersection check.
                    if ((checkType.flags & TypeFlags.Any) != 0 || forConstraint && (inferredExtendsType.flags & TypeFlags.Never) == 0 && someType(getPermissiveInstantiation(inferredExtendsType), (c: this, checkType), static (st, t) =>
                        st.c.isTypeAssignableTo(t, st.c.getPermissiveInstantiation(st.checkType))))
                    {
                        (extraTypes ??= new()).Add(instantiateType(getTypeOfBranch(root, true), CoreUtil.OrElse(combinedMapper, mapper)));
                    }
                    // If falseType is an immediately nested conditional type that isn't distributive or has an
                    // identical checkType, switch to that type and loop.
                    var falseType = getTypeOfBranch(root, false);
                    if ((falseType.flags & TypeFlags.Conditional) != 0)
                    {
                        var newRoot = falseType.AsConditionalType().root;
                        if (newRoot.node.Parent == root.node.AsNode() && (!newRoot.isDistributive || newRoot.checkType == root.checkType))
                        {
                            root = newRoot;
                            continue;
                        }
                        var (newRoot2, newRootMapper) = getTailRecursionRoot(falseType, mapper);
                        if (newRoot2 != null)
                        {
                            root = newRoot2;
                            mapper = newRootMapper;
                            alias = null;
                            if (newRoot2.alias != null)
                            {
                                tailCount++;
                            }
                            continue;
                        }
                    }
                    result = instantiateType(falseType, mapper);
                    break;
                }
                // Return trueType for a definitely true extends check. We check instantiations of the two
                // types with type parameters mapped to their restrictive form, i.e. a form of the type parameter
                // that has no constraint. This ensures that, for example, the type
                //   type Foo<T extends { x: any }> = T extends { x: string } ? string : number
                // doesn't immediately resolve to 'string' instead of being deferred.
                if ((inferredExtendsType.flags & TypeFlags.AnyOrUnknown) != 0 || isTypeAssignableTo(getRestrictiveInstantiation(checkType), getRestrictiveInstantiation(inferredExtendsType)))
                {
                    var trueType = getTypeOfBranch(root, true);
                    var trueMapper = CoreUtil.OrElse(combinedMapper, mapper);
                    var (newRoot, newRootMapper) = getTailRecursionRoot(trueType, trueMapper);
                    if (newRoot != null)
                    {
                        root = newRoot;
                        mapper = newRootMapper;
                        alias = null;
                        if (newRoot.alias != null)
                        {
                            tailCount++;
                        }
                        continue;
                    }
                    result = instantiateType(trueType, trueMapper);
                    break;
                }
            }
            // Return a deferred type for a check that is neither definitely true nor definitely false
            result = newConditionalType(root, mapper, combinedMapper);
            if (alias != null)
            {
                result.alias = alias;
            }
            else
            {
                result.alias = instantiateTypeAlias(root.alias, mapper);
            }
            break;
        }
        if (extraTypes != null)
        {
            extraTypes.Add(result);
            return getUnionType(asSpan(extraTypes));
        }
        return result;
    }

    // C#-only: getTypeFromTypeNode for a branch of a conditional type, kept in the root, since each instantiation asks for it.
    //
    // The type itself is kept in typeNodeLinks, but getConditionalFlowTypeOfType walks from the node to the statement each time, and for
    // each conditional type on the way it asks for the types of its check and extends types, which are such walks again. So these are
    // kept, too (getTypeOfConditionPart). A type is kept if a second call could do nothing but read the same types of the same nodes:
    //  - The type of each node that was asked for is in typeNodeLinks by then, and the constraints of the type parameters of
    //    mapped types are resolved, too. If one of them is replaced later, ReplacedTypes.Count changes.
    //  - What else a call can depend on (the stack of types being resolved, members resolved so far) counts in unsettledTypes.
    // Debug builds make each call and compare.
    internal Type getTypeOfBranch(ConditionalRoot root, bool isTrue)
    {
        ref var kept = ref isTrue ? ref root.trueType : ref root.falseType;
        var node = isTrue ? root.node.TrueType : root.node.FalseType;
        if (kept.isValid())
        {
            System.Diagnostics.Debug.Assert(kept.type == getTypeFromTypeNode(node)); // not the Debug of TsSharp.Core, which release builds run, too
            return kept.type;
        }
        var t = getSettledTypeFromTypeNode(node);
        kept = t;
        return t.type;
    }

    // C#-only: getTypeFromTypeNode for the check type or the extends type of a conditional type, or for the element of such a tuple type
    private Type getTypeOfConditionPart(Node node)
    {
        if (conditionPartTypes.TryGetValue(node, out var kept) && kept.isValid())
        {
            System.Diagnostics.Debug.Assert(kept.type == getTypeFromTypeNode(node)); // not the Debug of TsSharp.Core, which release builds run, too
            return kept.type;
        }
        kept = getSettledTypeFromTypeNode(node);
        conditionPartTypes[node] = kept;
        return kept.type;
    }

    private readonly Dictionary<Node, keptType> conditionPartTypes = new();

    private keptType getSettledTypeFromTypeNode(Node node)
    {
        var (replaced, unsettled) = (ReplacedTypes.Count, unsettledTypes);
        var t = getTypeFromTypeNode(node);
        return new keptType { type = t, replacedTypes = replaced, isSettled = unsettledTypes == unsettled && ReplacedTypes.Count == replaced };
    }

    // How often a type was made from something that can still change, see getTypeOfBranch
    private uint unsettledTypes;

    // We tail-recurse for generic conditional types that (a) have not already been evaluated and cached, and
    // (b) are non distributive, have a check type that is unaffected by instantiation, or have a non-union check
    // type. Note that recursion is possible only through aliased conditional types, so we only increment the tail
    // recursion counter for those.
    internal (ConditionalRoot, TypeMapper) getTailRecursionRoot(Type newType, TypeMapper newMapper)
    {
        if ((newType.flags & TypeFlags.Conditional) != 0 && newMapper != null)
        {
            var newRoot = newType.AsConditionalType().root;
            if (len(newRoot.outerTypeParameters) != 0)
            {
                // Go makes a composite mapper of the two for this loop: see CompositeTypeMapper.Map.
                var typeMapper = newType.AsConditionalType().mapper;
                var typeArguments = getTemporaryTypeSet();
                foreach (var tp in newRoot.outerTypeParameters)
                {
                    var mapped = typeMapper == null ? tp : typeMapper.Map(tp);
                    typeArguments.add(mapped != tp ? instantiateType(mapped, newMapper) : newMapper.Map(tp));
                }
                var newRootMapper = newTypeMapper(newRoot.outerTypeParameters, typeArguments.AsSpan());
                releaseTemporaryTypeSet(typeArguments);
                Type newCheckType = null;
                if (newRoot.isDistributive)
                {
                    newCheckType = getMappedType(newRoot.checkType, newRootMapper);
                }
                if (newCheckType == null || newCheckType == newRoot.checkType || (newCheckType.flags & (TypeFlags.Union | TypeFlags.Never)) == 0)
                {
                    return (newRoot, newRootMapper);
                }
            }
        }
        return (null, null);
    }

    internal bool isSimpleTupleType(Node node) =>
        AstUtil.IsTupleTypeNode(node) && len(node.Elements()) > 0 && !CoreUtil.Some(node.Elements(), static (Node e) =>
            AstUtil.IsOptionalTypeNode(e) || AstUtil.IsRestTypeNode(e) || AstUtil.IsNamedTupleMember(e) && (e.QuestionToken() != null || e.AsNamedTupleMember().DotDotDotToken != null));
}

public sealed partial class Checker
{
    internal bool isDeferredType(Type t, bool checkTuples) =>
        isGenericType(t) || checkTuples && isTupleType(t) && CoreUtil.Some(getElementTypes(t), this, static (c, e) => c.isGenericType(e));

    internal Type getPermissiveInstantiation(Type t)
    {
        if ((t.flags & (TypeFlags.Primitive | TypeFlags.AnyOrUnknown | TypeFlags.Never)) != 0)
        {
            return t;
        }
        var key = new CachedTypeKey { kind = CachedTypeKind.PermissiveInstantiation, typeId = t.id };
        var cached = cachedTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var result = instantiateType(t, permissiveMapper);
        cachedTypes[key] = result;
        return result;
    }

    internal Type getRestrictiveInstantiation(Type t)
    {
        if ((t.flags & (TypeFlags.Primitive | TypeFlags.AnyOrUnknown | TypeFlags.Never)) != 0)
        {
            return t;
        }
        var key = new CachedTypeKey { kind = CachedTypeKind.RestrictiveInstantiation, typeId = t.id };
        var cached = cachedTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var result = instantiateType(t, restrictiveMapper);
        cachedTypes[key] = result;
        // We set the following so we don't attempt to set the restrictive instance of a restrictive instance
        // which is redundant - we'll produce new type identities, but all type params have already been mapped.
        // This also gives us a way to detect restrictive instances upon comparisons and _disable_ the "distributeive constraint"
        // assignability check for them, which is distinctly unsafe, as once you have a restrctive instance, all the type parameters
        // are constrained to `unknown` and produce tons of false positives/negatives!
        cachedTypes[new CachedTypeKey { kind = CachedTypeKind.RestrictiveInstantiation, typeId = result.id }] = result;
        return result;
    }

    internal Type getRestrictiveTypeParameter(Type t)
    {
        if (t.AsTypeParameter().constraint == null && getConstraintDeclaration(t) == null || t.AsTypeParameter().constraint == noConstraintType)
        {
            return t;
        }
        var key = new CachedTypeKey { kind = CachedTypeKind.RestrictiveTypeParameter, typeId = t.id };
        var cached = cachedTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var result = newTypeParameter(t.symbol);
        result.AsTypeParameter().constraint = noConstraintType;
        cachedTypes[key] = result;
        return result;
    }

    internal Type restrictiveMapperWorker(Type t)
    {
        if ((t.flags & TypeFlags.TypeParameter) != 0)
        {
            return getRestrictiveTypeParameter(t);
        }
        return t;
    }

    internal Type permissiveMapperWorker(Type t)
    {
        if ((t.flags & TypeFlags.TypeParameter) != 0)
        {
            return wildcardType;
        }
        return t;
    }

    internal Type getTrueTypeFromConditionalType(Type t)
    {
        var d = t.AsConditionalType();
        if (d.resolvedTrueType == null)
        {
            d.resolvedTrueType = instantiateType(getTypeFromTypeNode(d.root.node.TrueType), d.mapper);
        }
        return d.resolvedTrueType;
    }

    internal Type getFalseTypeFromConditionalType(Type t)
    {
        var d = t.AsConditionalType();
        if (d.resolvedFalseType == null)
        {
            d.resolvedFalseType = instantiateType(getTypeFromTypeNode(d.root.node.FalseType), d.mapper);
        }
        return d.resolvedFalseType;
    }

    internal Type getInferredTrueTypeFromConditionalType(Type t)
    {
        var d = t.AsConditionalType();
        if (d.resolvedInferredTrueType == null)
        {
            if (d.combinedMapper != null)
            {
                d.resolvedInferredTrueType = instantiateType(getTypeFromTypeNode(d.root.node.TrueType), d.combinedMapper);
            }
            else
            {
                d.resolvedInferredTrueType = getTrueTypeFromConditionalType(t);
            }
        }
        return d.resolvedInferredTrueType;
    }

    internal Type getTypeFromInferTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            links.resolvedType = getDeclaredTypeOfTypeParameter(getSymbolOfDeclaration(node.AsInferTypeNode().TypeParameter));
        }
        return links.resolvedType;
    }

    internal Type getTypeFromImportTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var n = node.AsImportTypeNode();
            if (!AstUtil.IsLiteralImportTypeNode(node))
            {
                error(n.Argument, Diagnostics.String_literal_expected);
                symbolNodeLinks.Get(node).resolvedSymbol = unknownSymbol;
                links.resolvedType = errorType;
                return links.resolvedType;
            }
            var targetMeaning = CoreUtil.IfElse(n.IsTypeOf, SymbolFlags.Value, SymbolFlags.Type);
            // TODO: Future work: support unions/generics/whatever via a deferred import-type
            var innerModuleSymbol = resolveExternalModuleName(node, n.Argument.AsLiteralTypeNode().Literal, false /*ignoreErrors*/, getTypeFromImportAttributes(AstUtil.GetImportAttributes(node)));
            if (innerModuleSymbol == null)
            {
                symbolNodeLinks.Get(node).resolvedSymbol = unknownSymbol;
                links.resolvedType = errorType;
                return links.resolvedType;
            }
            var moduleSymbol = resolveExternalModuleSymbol(innerModuleSymbol, false /*dontResolveAlias*/);
            if (!AstUtil.NodeIsMissing(n.Qualifier))
            {
                var nameChain = getIdentifierChain(n.Qualifier);
                var currentNamespace = moduleSymbol;
                for (var i = 0; i < nameChain.Length; i++)
                {
                    var current = nameChain[i];
                    var meaning = SymbolFlags.Namespace;
                    if (i == nameChain.Length - 1)
                    {
                        meaning = targetMeaning;
                    }
                    // typeof a.b.c is normally resolved using `checkExpression` which in turn defers to `checkQualifiedName`
                    // That, in turn, ultimately uses `getPropertyOfType` on the type of the symbol, which differs slightly from
                    // the `exports` lookup process that only looks up namespace members which is used for most type references
                    var mergedResolvedSymbol = getMergedSymbol(resolveSymbol(currentNamespace));
                    Symbol symbolFromVariable = null;
                    Symbol symbolFromModule = null;
                    if (n.IsTypeOf)
                    {
                        symbolFromVariable = getPropertyOfTypeEx(getTypeOfSymbol(mergedResolvedSymbol), current.Text(), false /*skipObjectFunctionPropertyAugment*/, true /*includeTypeOnlyMembers*/);
                    }
                    else
                    {
                        symbolFromModule = getSymbol(getExportsOfSymbol(mergedResolvedSymbol), current.Text(), meaning);
                        if (symbolFromModule == null)
                        {
                            // a CommonJS module might have typedefs exported alongside an export=
                            // !!!
                            var immediateModuleSymbol = resolveExternalModuleSymbol(innerModuleSymbol, true /*dontResolveAlias*/);
                            if (immediateModuleSymbol != null && CoreUtil.Some(immediateModuleSymbol.Declarations(), static (Node d) =>
                                AstUtil.GetAssignmentDeclarationKind(d) == JSDeclarationKind.ModuleExports))
                            {
                                symbolFromModule = getSymbol(getExportsOfSymbol(immediateModuleSymbol.Parent()), current.Text(), meaning);
                            }
                        }
                    }
                    var next = CoreUtil.OrElse(symbolFromModule, symbolFromVariable);
                    if (next == null)
                    {
                        error(current, Diagnostics.Namespace_0_has_no_exported_member_1, getFullyQualifiedName(currentNamespace, null), TsSharp.Scanning.ScannerUtil.DeclarationNameToString(current));
                        links.resolvedType = errorType;
                        return links.resolvedType;
                    }
                    symbolNodeLinks.Get(current).resolvedSymbol = next;
                    symbolNodeLinks.Get(current.Parent).resolvedSymbol = next;
                    currentNamespace = next;
                }
                links.resolvedType = resolveImportSymbolType(node, currentNamespace, targetMeaning);
            }
            else
            {
                if ((getSymbolFlags(moduleSymbol) & targetMeaning) != 0)
                {
                    links.resolvedType = resolveImportSymbolType(node, moduleSymbol, targetMeaning);
                }
                else
                {
                    var message = CoreUtil.IfElse(targetMeaning == SymbolFlags.Value,
                        Diagnostics.Module_0_does_not_refer_to_a_value_but_is_used_as_a_value_here,
                        Diagnostics.Module_0_does_not_refer_to_a_type_but_is_used_as_a_type_here_Did_you_mean_typeof_import_0);
                    error(node, message, n.Argument.AsLiteralTypeNode().Literal.Text());
                    symbolNodeLinks.Get(node).resolvedSymbol = unknownSymbol;
                    links.resolvedType = errorType;
                }
            }
        }
        return links.resolvedType;
    }

    internal Node[] getIdentifierChain(Node node)
    {
        if (AstUtil.IsIdentifier(node))
        {
            return [node];
        }
        return partE_append(getIdentifierChain(node.AsQualifiedName().Left), node.AsQualifiedName().Right);
    }

    internal Type resolveImportSymbolType(Node node, Symbol symbol, SymbolFlags meaning)
    {
        var resolvedSymbol = resolveSymbol(symbol);
        symbolNodeLinks.Get(node).resolvedSymbol = resolvedSymbol;
        if (meaning == SymbolFlags.Value)
        {
            // intentionally doesn't use resolved symbol so type is cached as expected on the alias
            return getInstantiationExpressionType(getTypeOfSymbol(symbol), node);
        }
        // getTypeReferenceType doesn't handle aliases - it must get the resolved symbol
        return getTypeReferenceType(node, resolvedSymbol);
    }

    internal Type createTypeFromGenericGlobalType(Type genericGlobalType, ReadOnlySpan<Type> typeArguments)
    {
        if (genericGlobalType != emptyGenericType)
        {
            return createTypeReference(genericGlobalType, typeArguments);
        }
        return emptyObjectType;
    }

    internal Type getGlobalStrictFunctionType(string name)
    {
        if (strictBindCallApply)
        {
            return getGlobalType(name, 0 /*arity*/, true /*reportErrors*/);
        }
        return globalFunctionType;
    }

    internal Type getGlobalImportMetaExpressionType()
    {
        if (deferredGlobalImportMetaExpressionType == null)
        {
            // Create a synthetic type `ImportMetaExpression { meta: MetaProperty }`
            var symbol = newSymbol(SymbolFlags.None, "ImportMetaExpression");
            var importMetaType = getGlobalImportMetaType();
            var metaPropertySymbol = newSymbolEx(SymbolFlags.Property, "meta", CheckFlags.Readonly);
            metaPropertySymbol.SetParent(symbol);
            valueSymbolLinks.Get(metaPropertySymbol).resolvedType = importMetaType;
            var members = createSymbolTable([metaPropertySymbol]);
            symbol.SetMembers(members, symbolExtraArena);
            deferredGlobalImportMetaExpressionType = newAnonymousType(symbol, members, null, null, null);
        }
        return deferredGlobalImportMetaExpressionType;
    }

    internal Type createIterableType(Type iteratedType) =>
        createTypeFromGenericGlobalType(getGlobalIterableTypeChecked(), [iteratedType, voidType, undefinedType]);

    internal Type createArrayType(Type elementType) => createArrayTypeEx(elementType, false /*readonly*/);

    internal Type createArrayTypeEx(Type elementType, bool @readonly) =>
        createTypeFromGenericGlobalType(CoreUtil.IfElse(@readonly, globalReadonlyArrayType, globalArrayType), [elementType]);

    internal ElementFlags getTupleElementFlags(Node node)
    {
        switch (node.Kind)
        {
            case Kind.OptionalType:
                return ElementFlags.Optional;
            case Kind.RestType:
                return CoreUtil.IfElse(getArrayElementTypeNode(node.Type()) != null, ElementFlags.Rest, ElementFlags.Variadic);
            case Kind.NamedTupleMember:
            {
                var named = node.AsNamedTupleMember();
                if (named.QuestionToken != null)
                {
                    return ElementFlags.Optional;
                }
                if (named.DotDotDotToken != null)
                {
                    return CoreUtil.IfElse(getArrayElementTypeNode(named.Type) != null, ElementFlags.Rest, ElementFlags.Variadic);
                }
                return ElementFlags.Required;
            }
        }
        return ElementFlags.Required;
    }

    internal TupleElementInfo getTupleElementInfo(Node node) => new TupleElementInfo
    {
        flags = getTupleElementFlags(node),
        labeledDeclaration = CoreUtil.IfElse(AstUtil.IsNamedTupleMember(node) || AstUtil.IsParameterDeclaration(node), node, null),
    };

    internal Type createTupleType(Type[] elementTypes)
    {
        var elementInfos = CoreUtil.Map(elementTypes, static _ => new TupleElementInfo { flags = ElementFlags.Required });
        return createTupleTypeEx(elementTypes, elementInfos, false /*readonly*/);
    }

    internal Type createTupleTypeEx(ReadOnlySpan<Type> elementTypes, ReadOnlySpan<TupleElementInfo> elementInfos, bool @readonly)
    {
        var tupleTarget = getTupleTargetType(elementInfos, @readonly);
        if (tupleTarget == emptyGenericType)
        {
            return emptyObjectType;
        }
        if (elementTypes.Length != 0)
        {
            return createNormalizedTypeReference(tupleTarget, elementTypes);
        }
        return tupleTarget;
    }

    internal Type getTupleTargetType(ReadOnlySpan<TupleElementInfo> elementInfos, bool @readonly)
    {
        if (elementInfos.Length == 1 && (elementInfos[0].flags & ElementFlags.Rest) != 0)
        {
            // [...X[]] is equivalent to just X[]
            if (@readonly)
            {
                return globalReadonlyArrayType;
            }
            return globalArrayType;
        }
        var key = getTupleKey(elementInfos, @readonly);
        var t = tupleTypes.GetValueOrDefault(key);
        if (t == null)
        {
            t = createTupleTargetType(elementInfos.ToArray(), @readonly);
            tupleTypes[key] = t;
        }
        return t;
    }

    // We represent tuple types as type references to synthesized generic interface types created by
    // this function. The types are of the form:
    //
    //	interface Tuple<T0, T1, T2, ...> extends Array<T0 | T1 | T2 | ...> { 0: T0, 1: T1, 2: T2, ... }
    //
    // Note that the generic type created by this function has no symbol associated with it. The same
    // is true for each of the synthesized type parameters.
    internal Type createTupleTargetType(TupleElementInfo[] elementInfos, bool @readonly)
    {
        var arity = len(elementInfos);
        var minLength = CoreUtil.CountWhere(elementInfos, static e => (e.flags & (ElementFlags.Required | ElementFlags.Variadic)) != 0);
        var allTypeParameters = new Type[arity + 1]; // Go: typeParameters, and later one more for thisType
        var combinedFlags = ElementFlags.None;
        var fixedLength = 0;
        for (var i = 0; i < arity; i++)
        {
            allTypeParameters[i] = newTypeParameter(null);
            combinedFlags |= elementInfos[i].flags;
            if ((combinedFlags & ElementFlags.Variable) == 0)
            {
                // Go makes the property symbol "i" of type Ti here. Hardly anybody asks for them, and there are many tuples with
                // hundreds of elements, so TupleType.getElementProperty makes each when it is needed.
                SymbolCount++;
                fixedLength++;
            }
        }
        var members = AstUtil.NewSymbolTableWithCapacity(1);
        var lengthSymbol = newSymbolEx(SymbolFlags.Property, "length", CoreUtil.IfElse(@readonly, CheckFlags.Readonly, (CheckFlags)0));
        if ((combinedFlags & ElementFlags.Variable) != 0)
        {
            valueSymbolLinks.Get(lengthSymbol).resolvedType = numberType;
        }
        else
        {
            List<Type> literalTypes = null;
            for (var i = minLength; i <= arity; i++)
            {
                (literalTypes ??= new()).Add(getNumberLiteralType(i));
            }
            valueSymbolLinks.Get(lengthSymbol).resolvedType = getUnionType(asSpan(literalTypes));
        }
        members.Set(lengthSymbol.Name(), lengthSymbol);
        var t = newObjectType(ObjectFlags.Tuple | ObjectFlags.Reference, null);
        var d = t.AsTupleType();
        d.thisType = newTypeParameter(null);
        d.thisType.AsTypeParameter().isThisType = true;
        d.thisType.AsTypeParameter().constraint = t;
        allTypeParameters[arity] = d.thisType;
        d.allTypeParameters = allTypeParameters;
        d.instantiations = new CacheHashMap<Type>();
        d.instantiations[getTypeListKey(allTypeParameters.AsSpan(0, arity))] = t;
        d.target = t;
        d.resolvedTypeArguments = d.TypeParameters();
        d.declaredMembersResolved = true;
        d.declaredMembers = members; // only "length": see TupleType.getElementProperty
        d.elementInfos = elementInfos;
        d.minLength = minLength;
        d.fixedLength = fixedLength;
        d.combinedFlags = combinedFlags;
        d.@readonly = @readonly;
        return t;
    }

    internal Type getElementTypeOfSliceOfTupleType(Type t, int index, int endSkipCount, bool writing, bool noReductions)
    {
        var length = getTypeReferenceArity(t) - endSkipCount;
        var elementInfos = t.TargetTupleType().elementInfos;
        if (index < length)
        {
            var typeArguments = getTypeArguments(t);
            var elementTypes = new List<Type>();
            for (var i = index; i < length; i++)
            {
                var e = typeArguments[i];
                if ((elementInfos[i].flags & ElementFlags.Variadic) != 0)
                {
                    e = getIndexedAccessType(e, numberType);
                }
                elementTypes.Add(e);
            }
            if (writing)
            {
                return getIntersectionType(asSpan(elementTypes));
            }
            return getUnionTypeEx(asSpan(elementTypes), CoreUtil.IfElse(noReductions, UnionReduction.None, UnionReduction.Literal), null, null);
        }
        return null;
    }

    internal Type getRestTypeOfTupleType(Type t) => getElementTypeOfSliceOfTupleType(t, t.TargetTupleType().fixedLength, 0, false, false);

    internal Type getTupleElementTypeOutOfStartCount(Type t, Number index, Type undefinedLikeType) =>
        mapType(t, t =>
        {
            var restType = getRestTypeOfTupleType(t);
            if (restType == null)
            {
                return undefinedType;
            }
            if (undefinedLikeType != null && index >= getTotalFixedElementCount(t.TargetTupleType()))
            {
                return getUnionType([restType, undefinedLikeType]);
            }
            return restType;
        });

    internal bool isGenericType(Type t) => getGenericObjectFlags(t) != 0;

    internal bool isGenericObjectType(Type t) => (getGenericObjectFlags(t) & ObjectFlags.IsGenericObjectType) != 0;

    internal bool isGenericIndexType(Type t) => (getGenericObjectFlags(t) & ObjectFlags.IsGenericIndexType) != 0;

    internal ObjectFlags getGenericObjectFlags(Type t)
    {
        ObjectFlags combinedFlags = 0;
        if ((t.flags & (TypeFlags.UnionOrIntersection | TypeFlags.Substitution)) != 0)
        {
            if ((t.objectFlags & ObjectFlags.IsGenericTypeComputed) == 0)
            {
                if ((t.flags & TypeFlags.UnionOrIntersection) != 0)
                {
                    foreach (var u in t.Types() ?? [])
                    {
                        combinedFlags |= getGenericObjectFlags(u);
                    }
                }
                else
                {
                    combinedFlags = getGenericObjectFlags(t.AsSubstitutionType().baseType) | getGenericObjectFlags(t.AsSubstitutionType().constraint);
                }
                t.objectFlags |= ObjectFlags.IsGenericTypeComputed | combinedFlags;
            }
            return t.objectFlags & ObjectFlags.IsGenericType;
        }
        if ((t.flags & TypeFlags.InstantiableNonPrimitive) != 0 || isGenericMappedType(t) || isGenericTupleType(t))
        {
            combinedFlags |= ObjectFlags.IsGenericObjectType;
        }
        if ((t.flags & (TypeFlags.InstantiableNonPrimitive | TypeFlags.Index)) != 0 || isGenericStringLikeType(t))
        {
            combinedFlags |= ObjectFlags.IsGenericIndexType;
        }
        return combinedFlags;
    }

    internal bool isGenericTupleType(Type t) => isTupleType(t) && (t.TargetTupleType().combinedFlags & ElementFlags.Variadic) != 0;

    internal bool isGenericMappedType(Type t)
    {
        if ((t.objectFlags & ObjectFlags.Mapped) != 0)
        {
            var constraint = getConstraintTypeFromMappedType(t);
            if (isGenericIndexType(constraint))
            {
                return true;
            }
            // A mapped type is generic if the 'as' clause references generic types other than the iteration type.
            // To determine this, we substitute the constraint type (that we now know isn't generic) for the iteration
            // type and check whether the resulting type is generic.
            var nameType = getNameTypeFromMappedType(t);
            if (nameType != null && isGenericIndexType(instantiateType(nameType, newSimpleTypeMapper(getTypeParameterFromMappedType(t), constraint))))
            {
                return true;
            }
        }
        return false;
    }

    /**
     * A union type which is reducible upon instantiation (meaning some members are removed under certain instantiations)
     * must be kept generic, as that instantiation information needs to flow through the type system. By replacing all
     * type parameters in the union with a special never type that is treated as a literal in `getReducedType`, we can cause
     * the `getReducedType` logic to reduce the resulting type if possible (since only intersections with conflicting
     * literal-typed properties are reducible).
     */
    internal bool isGenericReducibleType(Type t) =>
        (t.flags & TypeFlags.Union) != 0 && (t.objectFlags & ObjectFlags.ContainsIntersections) != 0 && CoreUtil.Some(t.Types(), isGenericReducibleType) ||
        (t.flags & TypeFlags.Intersection) != 0 && isReducibleIntersection(t);

    internal bool isReducibleIntersection(Type t)
    {
        var d = t.AsIntersectionType();
        if (d.uniqueLiteralFilledInstantiation == null)
        {
            d.uniqueLiteralFilledInstantiation = instantiateType(t, uniqueLiteralMapper);
        }
        return getReducedType(d.uniqueLiteralFilledInstantiation) != d.uniqueLiteralFilledInstantiation;
    }

    internal Type getUniqueLiteralTypeForTypeParameter(Type t)
    {
        if ((t.flags & TypeFlags.TypeParameter) != 0)
        {
            return uniqueLiteralType;
        }
        return t;
    }

    internal Type getConditionalFlowTypeOfType(Type t, Node node)
    {
        List<Type> constraints = null;
        var covariant = true;
        while (node != null && !AstUtil.IsStatement(node) && node.Kind != Kind.JSDoc)
        {
            var parent = node.Parent;
            // only consider variance flipped by parameter locations - `keyof` types would usually be considered variance inverting, but
            // often get used in indexed accesses where they behave sortof invariantly, but our checking is lax
            if (AstUtil.IsParameterDeclaration(parent))
            {
                covariant = !covariant;
            }
            // Always substitute on type parameters, regardless of variance, since even
            // in contravariant positions, they may rely on substituted constraints to be valid
            if ((covariant || (t.flags & TypeFlags.TypeVariable) != 0) && AstUtil.IsConditionalTypeNode(parent) && node == parent.AsConditionalTypeNode().TrueType)
            {
                var constraint = getImpliedConstraint(t, parent.AsConditionalTypeNode().CheckType, parent.AsConditionalTypeNode().ExtendsType);
                if (constraint != null)
                {
                    (constraints ??= new()).Add(constraint);
                }
            }
            else if ((t.flags & TypeFlags.TypeParameter) != 0 && AstUtil.IsMappedTypeNode(parent) && parent.AsMappedTypeNode().NameType == null && node == parent.Type())
            {
                var mappedType = getTypeFromTypeNode(parent);
                if (getTypeParameterFromMappedType(mappedType) == getActualTypeVariable(t))
                {
                    var typeParameter = getHomomorphicTypeVariable(mappedType);
                    if (typeParameter != null)
                    {
                        var constraint = getConstraintOfTypeParameter(typeParameter);
                        if (typeParameter.AsConstrainedType().resolvedBaseConstraint == null)
                        {
                            unsettledTypes++; // asked for while it is resolved, which looks like a circular constraint
                        }
                        if (constraint != null && everyType(constraint, isArrayOrTupleType))
                        {
                            (constraints ??= new()).Add(getUnionType([numberType, numericStringType]));
                        }
                    }
                }
            }
            node = parent;
        }
        if (len(constraints) != 0)
        {
            if (constraints.Count > 1 || (constraints[0].flags & TypeFlags.Intersection) != 0)
            {
                unsettledTypes++; // an intersection leaves out supertypes and empty object types, as far as they are resolved
            }
            return getSubstitutionType(t, getIntersectionType(asSpan(constraints)));
        }
        return t;
    }

    internal Type getImpliedConstraint(Type t, Node checkNode, Node extendsNode)
    {
        if (isUnaryTupleTypeNode(checkNode) && isUnaryTupleTypeNode(extendsNode))
        {
            return getImpliedConstraint(t, checkNode.Elements()[0], extendsNode.Elements()[0]);
        }
        if (getActualTypeVariable(getTypeOfConditionPart(checkNode)) == getActualTypeVariable(t))
        {
            return getTypeOfConditionPart(extendsNode);
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static bool isUnaryTupleTypeNode(Node node) => AstUtil.IsTupleTypeNode(node) && len(node.Elements()) == 1;
}

public sealed partial class Checker
{
    internal Type newType(TypeFlags flags, ObjectFlags objectFlags, Type t, typeKind kind)
    {
        TypeCount++;
        t.flags = flags;
        t.objectFlags = objectFlags & ~(ObjectFlags.CouldContainTypeVariablesComputed | ObjectFlags.CouldContainTypeVariables | ObjectFlags.MembersResolved);
        t.id = (TypeId)TypeCount;
        t.kind = kind;
        t.checker = this;
        if (tracer != null)
        {
            tracer.RecordType(t);
        }
        return t;
    }

    internal Type newIntrinsicType(TypeFlags flags, string intrinsicName) => newIntrinsicTypeEx(flags, intrinsicName, ObjectFlags.None);

    internal Type newIntrinsicTypeEx(TypeFlags flags, string intrinsicName, ObjectFlags objectFlags)
    {
        var data = new IntrinsicType();
        data.intrinsicName = intrinsicName;
        return newType(flags, objectFlags, data.AsType(), typeKind.Intrinsic);
    }

    internal Type createWideningType(Type nonWideningType)
    {
        if (strictNullChecks)
        {
            return nonWideningType;
        }
        var t = newIntrinsicType(nonWideningType.flags, nonWideningType.AsIntrinsicType().intrinsicName);
        t.objectFlags |= ObjectFlags.ContainsWideningType;
        return t;
    }

    internal Type createUnknownUnionType()
    {
        if (strictNullChecks)
        {
            return getUnionType([undefinedType, nullType, unknownEmptyObjectType]);
        }
        return unknownType;
    }

    internal Type newLiteralType(TypeFlags flags, object value, Type regularType)
    {
        var data = literalTypeArena.New();
        data.value = value;
        var t = newType(flags, ObjectFlags.None, data.AsType(), typeKind.Literal);
        if (regularType != null)
        {
            data.regularType = regularType;
        }
        else
        {
            data.regularType = t;
        }
        return t;
    }

    internal Type newUniqueESSymbolType(Symbol symbol, string name)
    {
        var data = new UniqueESSymbolType();
        data.name = name;
        var t = newType(TypeFlags.UniqueESSymbol, ObjectFlags.None, data.AsType(), typeKind.UniqueESSymbol);
        t.symbol = symbol;
        return t;
    }

    internal Type newObjectType(ObjectFlags objectFlags, Symbol symbol)
    {
        Type t;
        typeKind kind;
        if ((objectFlags & ObjectFlags.ClassOrInterface) != 0)
        {
            t = interfaceTypeArena.New();
            kind = typeKind.Interface;
        }
        else if ((objectFlags & ObjectFlags.Tuple) != 0)
        {
            t = new TupleType();
            kind = typeKind.Tuple;
        }
        else if ((objectFlags & ObjectFlags.Reference) != 0)
        {
            t = typeReferenceArena.New();
            kind = typeKind.TypeReference;
        }
        else if ((objectFlags & ObjectFlags.Mapped) != 0)
        {
            t = mappedTypeArena.New();
            kind = typeKind.Mapped;
        }
        else if ((objectFlags & ObjectFlags.ReverseMapped) != 0)
        {
            t = new ReverseMappedType();
            kind = typeKind.ReverseMapped;
        }
        else if ((objectFlags & ObjectFlags.EvolvingArray) != 0)
        {
            t = new EvolvingArrayType();
            kind = typeKind.EvolvingArray;
        }
        else if ((objectFlags & ObjectFlags.InstantiationExpressionType) != 0)
        {
            t = new InstantiationExpressionType();
            kind = typeKind.InstantiationExpression;
        }
        else if ((objectFlags & ObjectFlags.Anonymous) != 0)
        {
            t = objectTypeArena.New();
            kind = typeKind.Object;
        }
        else
        {
            throw new InvalidOperationException("Unhandled case in newObjectType");
        }
        newType(TypeFlags.Object, objectFlags, t, kind);
        t.symbol = symbol;
        return t;
    }

    internal Type newAnonymousType(Symbol symbol, SymbolTable members, Signature[] callSignatures, Signature[] constructSignatures, IndexInfo[] indexInfos)
    {
        var t = newObjectType(ObjectFlags.Anonymous, symbol);
        setStructuredTypeMembers(t, members, callSignatures, constructSignatures, indexInfos);
        return t;
    }

    internal Type tryCreateTypeReference(Type target, Type[] typeArguments)
    {
        if (len(typeArguments) != 0 && target == emptyGenericType)
        {
            return unknownType;
        }
        return createTypeReference(target, typeArguments);
    }

    internal Type createTypeReference(Type target, ReadOnlySpan<Type> typeArguments) => createTypeReferenceEx(target, typeArguments, ObjectFlags.None);

    // Only a new type gets an array for its type arguments.
    internal Type createTypeReferenceEx(Type target, ReadOnlySpan<Type> typeArguments, ObjectFlags objectFlags)
    {
        var id = getTypeListKey(typeArguments);
        var intf = target.AsInterfaceType();
        if (intf.instantiations.TryGetValue(id, out var existing))
        {
            return existing;
        }
        var t = newObjectType(ObjectFlags.Reference | objectFlags | getPropagatingFlagsOfTypes(typeArguments, TypeFlags.None), target.symbol);
        var d = t.AsTypeReference();
        d.target = target;
        d.resolvedTypeArguments = typeArguments.ToArray();
        intf.instantiations[id] = t;
        return t;
    }

    internal Type createDeferredTypeReference(Type target, Node node, TypeMapper mapper, TypeAlias alias)
    {
        if (alias == null)
        {
            alias = getAliasForTypeNode(node);
            if (alias != null && mapper != null)
            {
                alias.typeArguments = instantiateTypes(alias.typeArguments, mapper);
            }
        }
        var t = newObjectType(ObjectFlags.Reference, target.symbol);
        t.alias = alias;
        var d = t.AsTypeReference();
        d.target = target;
        d.mapper = mapper;
        d.node = node;
        return t;
    }

    internal Type cloneTypeReference(Type source)
    {
        var t = newObjectType(ObjectFlags.Reference, source.symbol);
        t.objectFlags = source.objectFlags & ~ObjectFlags.MembersResolved;
        t.AsTypeReference().target = source.AsTypeReference().target;
        t.AsTypeReference().resolvedTypeArguments = source.AsTypeReference().resolvedTypeArguments;
        return t;
    }

    internal void setStructuredTypeMembers(Type t, SymbolTable members, Signature[] callSignatures, Signature[] constructSignatures, IndexInfo[] indexInfos)
    {
        t.objectFlags |= ObjectFlags.MembersResolved;
        var data = t.AsStructuredType();
        data.members = members;
        data.properties = getNamedMembers(members);
        setStructuredTypeSignatures(data, callSignatures, constructSignatures, indexInfos);
    }

    internal void setStructuredTypeSignatures(StructuredType data, Signature[] callSignatures, Signature[] constructSignatures, IndexInfo[] indexInfos)
    {
        if (data.extra == null && callSignatures == null && constructSignatures == null && indexInfos == null)
        {
            return;
        }
        var extra = data.ensureExtra();
        if (len(callSignatures) != 0)
        {
            if (len(constructSignatures) != 0)
            {
                extra.signatures = CoreUtil.Concatenate(callSignatures, constructSignatures);
            }
            else
            {
                extra.signatures = callSignatures; // Go: slices.Clip(callSignatures)
            }
            extra.callSignatureCount = len(callSignatures);
        }
        else
        {
            if (len(constructSignatures) != 0)
            {
                extra.signatures = constructSignatures; // Go: slices.Clip(constructSignatures)
            }
            else
            {
                extra.signatures = null;
            }
            extra.callSignatureCount = 0;
        }
        extra.indexInfos = indexInfos; // Go: slices.Clip(indexInfos)
    }

    internal Type newTypeParameter(Symbol symbol)
    {
        var t = newType(TypeFlags.TypeParameter, ObjectFlags.None, typeParameterArena.New(), typeKind.TypeParameter);
        t.symbol = symbol;
        return t;
    }

    // This function is used to propagate certain flags when creating new object type references and union types.
    // It is only necessary to do so if a constituent type might be the undefined type, the null type, the type
    // of an object literal or a non-inferrable type. This is because there are operations in the type checker
    // that care about the presence of such types at arbitrary depth in a containing type.
    internal ObjectFlags getPropagatingFlagsOfTypes(ReadOnlySpan<Type> types, TypeFlags excludeKinds)
    {
        var result = ObjectFlags.None;
        foreach (var t in types)
        {
            if ((t.flags & excludeKinds) == 0)
            {
                result |= t.objectFlags;
            }
        }
        return result & ObjectFlags.PropagatingFlags;
    }

    internal Type newUnionType(ObjectFlags objectFlags, ReadOnlySpan<Type> types)
    {
        var data = unionTypeArena.New();
        data.types = typeListArena.Clone(types);
        return newType(TypeFlags.Union, objectFlags, data, typeKind.Union);
    }

    internal Type newIntersectionType(ObjectFlags objectFlags, ReadOnlySpan<Type> types)
    {
        var data = intersectionTypeArena.New();
        data.types = typeListArena.Clone(types);
        return newType(TypeFlags.Intersection, objectFlags, data, typeKind.Intersection);
    }

    internal Type newIndexedAccessType(Type objectType, Type indexType, AccessFlags accessFlags)
    {
        var data = indexedAccessTypeArena.New();
        data.objectType = objectType;
        data.indexType = indexType;
        data.accessFlags = accessFlags;
        return newType(TypeFlags.IndexedAccess, ObjectFlags.None, data, typeKind.IndexedAccess);
    }

    internal Type newIndexType(Type target, IndexFlags indexFlags)
    {
        var data = new IndexType();
        data.target = target;
        data.indexFlags = indexFlags;
        return newType(TypeFlags.Index, ObjectFlags.None, data, typeKind.Index);
    }

    internal Type newTemplateLiteralType(string[] texts, Type[] types)
    {
        var data = new TemplateLiteralType();
        data.texts = texts;
        data.types = types;
        return newType(TypeFlags.TemplateLiteral, ObjectFlags.None, data, typeKind.TemplateLiteral);
    }

    internal Type newStringMappingType(Symbol symbol, Type target)
    {
        var data = new StringMappingType();
        data.target = target;
        var t = newType(TypeFlags.StringMapping, ObjectFlags.None, data, typeKind.StringMapping);
        t.symbol = symbol;
        return t;
    }

    internal Type newConditionalType(ConditionalRoot root, TypeMapper mapper, TypeMapper combinedMapper)
    {
        var data = conditionalTypeArena.New();
        data.root = root;
        data.checkType = instantiateType(root.checkType, mapper);
        data.extendsType = instantiateType(root.extendsType, mapper);
        data.mapper = mapper;
        data.combinedMapper = combinedMapper;
        return newType(TypeFlags.Conditional, ObjectFlags.None, data, typeKind.Conditional);
    }

    internal Type newSubstitutionType(Type baseType, Type constraint)
    {
        var data = new SubstitutionType();
        data.baseType = baseType;
        data.constraint = constraint;
        return newType(TypeFlags.Substitution, ObjectFlags.None, data, typeKind.Substitution);
    }

    internal Signature newSignature(SignatureFlags flags, Node declaration, Type[] typeParameters, Symbol thisParameter, Symbol[] parameters, Type resolvedReturnType, TypePredicate resolvedTypePredicate, int minArgumentCount)
    {
        SignatureCount++;
        var sig = signatureArena.New();
        sig.id = (SignatureId)SignatureCount;
        sig.flags = flags;
        sig.declaration = declaration;
        sig.setTypeParameters(this, typeParameters);
        sig.parameters = parameters;
        sig.setThisParameter(this, thisParameter);
        sig.resolvedReturnType = resolvedReturnType;
        sig.setResolvedTypePredicate(this, resolvedTypePredicate);
        sig.minArgumentCount = minArgumentCount;
        sig.resolvedMinArgumentCount = -1;
        return sig;
    }

    internal IndexInfo newIndexInfo(Type keyType, Type valueType, bool isReadonly, Node declaration, Node[] components)
    {
        var info = indexInfoArena.New();
        info.keyType = keyType;
        info.valueType = valueType;
        info.isReadonly = isReadonly;
        info.declaration = declaration;
        info.components = components;
        return info;
    }

    internal Type getRegularTypeOfLiteralType(Type t)
    {
        if ((t.flags & TypeFlags.Freshable) != 0)
        {
            return t.AsLiteralType().regularType;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            var u = t.AsUnionType();
            if (u.regularType == null)
            {
                u.regularType = mapType(t, getRegularTypeOfLiteralType);
            }
            return u.regularType;
        }
        return t;
    }

    internal Type getFreshTypeOfLiteralType(Type t)
    {
        if ((t.flags & TypeFlags.Freshable) != 0)
        {
            var d = t.AsLiteralType();
            if (d.freshType == null)
            {
                var f = newLiteralType(t.flags, d.value, t);
                f.symbol = t.symbol;
                f.AsLiteralType().freshType = f;
                d.freshType = f;
            }
            return d.freshType;
        }
        return t;
    }
}

public static partial class CheckerUtil
{
    internal static bool isFreshLiteralType(Type t) => (t.flags & TypeFlags.Freshable) != 0 && t.AsLiteralType().freshType == t;
}

public sealed partial class Checker
{
    internal Type getStringLiteralType(string value) => stringLiteralTypes.get(value) ?? newStringLiteralType(value);

    // Only a new type needs a string.
    internal Type getStringLiteralType(ReadOnlySpan<char> value) => stringLiteralTypes.get(value) ?? newStringLiteralType(value.ToString());

    private Type newStringLiteralType(string value)
    {
        var t = newLiteralType(TypeFlags.StringLiteral, value, null);
        stringLiteralTypes.add(t);
        return t;
    }

    internal Type getNumberLiteralType(Number value)
    {
        // NaN cannot be used as a Go map key because NaN != NaN in IEEE 754,
        // so Go map lookups for NaN always miss. Cache NaN type separately.
        if (value.IsNaN())
        {
            if (nanType == null)
            {
                nanType = newLiteralType(TypeFlags.NumberLiteral, value, null);
            }
            return nanType;
        }
        var t = numberLiteralTypes.GetValueOrDefault(value);
        if (t == null)
        {
            t = newLiteralType(TypeFlags.NumberLiteral, value, null);
            numberLiteralTypes[value] = t;
        }
        return t;
    }

    internal Type getBigIntLiteralType(PseudoBigInt value)
    {
        var t = bigintLiteralTypes.GetValueOrDefault(value);
        if (t == null)
        {
            t = newLiteralType(TypeFlags.BigIntLiteral, value, null);
            bigintLiteralTypes[value] = t;
        }
        return t;
    }

    // text is a valid bigint string excluding a trailing `n`, but including a possible prefix `-`.
    // Use `isValidBigIntString(text, roundTripOnly)` before calling this function.
    internal Type parseBigIntLiteralType(string text) => getBigIntLiteralType(JsNumUtil.ParseValidBigInt(text));
}

public static partial class CheckerUtil
{
    internal static string getStringLiteralValue(Type t) => (string)t.AsLiteralType().value;

    internal static Number getNumberLiteralValue(Type t) => (Number)t.AsLiteralType().value;

    internal static PseudoBigInt getBigIntLiteralValue(Type t) => (PseudoBigInt)t.AsLiteralType().value;

    internal static bool getBooleanLiteralValue(Type t) => (bool)t.AsLiteralType().value;
}

public sealed partial class Checker
{
    internal Type getEnumLiteralType(object value, Symbol enumSymbol, Symbol symbol)
    {
        TypeFlags flags;
        switch (value)
        {
            case string:
                flags = TypeFlags.EnumLiteral | TypeFlags.StringLiteral;
                break;
            case Number v:
                flags = TypeFlags.EnumLiteral | TypeFlags.NumberLiteral;
                // NaN cannot be used as a Go map key because NaN != NaN in IEEE 754,
                // so Go map lookups for NaN always miss. Cache NaN enum types separately by enum symbol.
                if (v.IsNaN())
                {
                    var nt = enumNaNLiteralTypes.GetValueOrDefault(enumSymbol);
                    if (nt == null)
                    {
                        nt = newLiteralType(flags, value, null);
                        nt.symbol = symbol;
                        enumNaNLiteralTypes[enumSymbol] = nt;
                    }
                    return nt;
                }
                break;
            default:
                throw new InvalidOperationException("Unhandled case in getEnumLiteralType");
        }
        var key = new EnumLiteralKey { enumSymbol = enumSymbol, value = value };
        var t = enumLiteralTypes.GetValueOrDefault(key);
        if (t == null)
        {
            t = newLiteralType(flags, value, null);
            t.symbol = symbol;
            enumLiteralTypes[key] = t;
        }
        return t;
    }

    // Look up the plain literal that contains this enum member without creating a new type.
    internal Type getMatchingNonEnumLiteral(Type t)
    {
        if ((t.flags & TypeFlags.EnumLiteral) != 0)
        {
            if ((t.flags & TypeFlags.StringLiteral) != 0)
            {
                return stringLiteralTypes.get(getStringLiteralValue(t));
            }
            if ((t.flags & TypeFlags.NumberLiteral) != 0)
            {
                return numberLiteralTypes.GetValueOrDefault(getNumberLiteralValue(t));
            }
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static bool isLiteralType(Type t)
    {
        if ((t.flags & TypeFlags.Boolean) != 0)
        {
            return true;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            if ((t.flags & TypeFlags.EnumLiteral) != 0)
            {
                return true;
            }
            return CoreUtil.Every(t.Types(), isUnitType);
        }
        return isUnitType(t);
    }
}
