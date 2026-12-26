// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 19605-21882: signatures and index infos of
// types, structured type member resolution, member layouts, base types, declared members, late binding, signatures
// of declarations, return types, type predicates)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal Signature[] getSignaturesOfType(Type t, SignatureKind kind) =>
        getSignaturesOfStructuredType(getReducedApparentType(t), kind);

    internal Signature[] getSignaturesOfStructuredType(Type t, SignatureKind kind)
    {
        if ((t.flags & TypeFlags.StructuredType) == 0 || (t.objectFlags & (ObjectFlags.Mapped | ObjectFlags.ReverseMapped)) != 0)
        {
            return null;
        }
        var resolved = resolveStructuredTypeMembers(t);
        if (resolved.extra == null)
        {
            return null;
        }
        // PERF: Go returns subslices of extra.signatures; we return the array itself when the subslice covers all of
        // it and a copy otherwise (callers never write through the result).
        var signatures = resolved.extra.signatures;
        var count = resolved.extra.callSignatureCount;
        if (kind == SignatureKind.Call)
        {
            if (count == len(signatures))
            {
                return signatures ?? [];
            }
            return signatures.AsSpan(0, count).ToArray();
        }
        if (count == 0)
        {
            return signatures ?? [];
        }
        return signatures.AsSpan(count).ToArray();
    }

    internal IndexInfo[] getIndexInfosOfType(Type t) => getIndexInfosOfStructuredType(getReducedApparentType(t));

    internal IndexInfo[] getIndexInfosOfStructuredType(Type t)
    {
        if ((t.flags & TypeFlags.StructuredType) != 0)
        {
            return resolveStructuredTypeMembers(t).getIndexInfos();
        }
        return null;
    }

    // Return the indexing info of the given kind in the given type. Creates synthetic union index types when necessary and
    // maps primitive types and type parameters are to their apparent types.
    internal IndexInfo getIndexInfoOfType(Type t, Type keyType) => CheckerUtil.findIndexInfo(getIndexInfosOfType(t), keyType);

    // Return the index type of the given kind in the given type. Creates synthetic union index types when necessary and
    // maps primitive types and type parameters are to their apparent types.
    internal Type getIndexTypeOfType(Type t, Type keyType)
    {
        var info = getIndexInfoOfType(t, keyType);
        if (info != null)
        {
            return info.valueType;
        }
        return null;
    }

    internal Type getIndexTypeOfTypeEx(Type t, Type keyType, Type defaultType)
    {
        var result = getIndexTypeOfType(t, keyType);
        if (result != null)
        {
            return result;
        }
        return defaultType;
    }

    internal IndexInfo getApplicableIndexInfo(Type t, Type keyType) => findApplicableIndexInfo(getIndexInfosOfType(t), keyType);

    internal IndexInfo getApplicableIndexInfoForName(Type t, string name)
    {
        var indexInfos = getIndexInfosOfType(t);
        // Most types have no index signatures, so avoid creating a literal type for the name.
        if (len(indexInfos) == 0)
        {
            return null;
        }
        if (isLateBoundName(name))
        {
            return findApplicableIndexInfo(indexInfos, esSymbolType);
        }
        return findApplicableIndexInfo(indexInfos, getStringLiteralType(name));
    }

    internal IndexInfo findApplicableIndexInfo(IndexInfo[] indexInfos, Type keyType)
    {
        // Index signatures for type 'string' are considered only when no other index signatures apply.
        IndexInfo stringIndexInfo = null;
        IndexInfo applicableInfo = null;
        // Value types of all applicable index signatures, collected only when there is more than one.
        List<Type> applicableTypes = null;
        var isReadonly = true;
        foreach (var info in indexInfos ?? [])
        {
            if (info.keyType == stringType)
            {
                stringIndexInfo = info;
            }
            else if (isApplicableIndexType(keyType, info.keyType))
            {
                if (applicableInfo == null)
                {
                    applicableInfo = info;
                }
                else
                {
                    if (applicableTypes == null)
                    {
                        applicableTypes = new List<Type>(len(indexInfos)) { applicableInfo.valueType };
                    }
                    applicableTypes.Add(info.valueType);
                }
                if (!info.isReadonly)
                {
                    isReadonly = false;
                }
            }
        }
        if (applicableInfo == null)
        {
            if (stringIndexInfo != null && isApplicableIndexType(keyType, stringType))
            {
                return stringIndexInfo;
            }
            return null;
        }
        if (applicableTypes == null)
        {
            return applicableInfo;
        }
        // When more than one index signature is applicable we create a synthetic IndexInfo. Instead of computing
        // the intersected key type, we just use unknownType for the key type as nothing actually depends on the
        // keyType property of the returned IndexInfo.
        return newIndexInfo(unknownType, getIntersectionType(asSpan(applicableTypes)), isReadonly, null, null);
    }

    internal bool isApplicableIndexType(Type source, Type target) =>
        // A 'string' index signature applies to types assignable to 'string' or 'number', and a 'number' index
        // signature applies to types assignable to 'number', `${number}` and numeric string literal types.
        isTypeAssignableTo(source, target) ||
        target == stringType && isTypeAssignableTo(source, numberType) ||
        target == numberType && (source == numericStringType || (source.flags & TypeFlags.StringLiteral) != 0 && JsNumUtil.IsNumericLiteralName(getStringLiteralValue(source)));

    internal StructuredType resolveStructuredTypeMembers(Type t)
    {
        if ((t.objectFlags & ObjectFlags.MembersResolved) == 0)
        {
            if ((t.flags & TypeFlags.Object) != 0)
            {
                if ((t.objectFlags & (ObjectFlags.ClassOrInterface | ObjectFlags.Reference)) != 0)
                {
                    resolveObjectTypeMembers(t);
                }
                else if ((t.objectFlags & ObjectFlags.ReverseMapped) != 0)
                {
                    resolveReverseMappedTypeMembers(t);
                }
                else if ((t.objectFlags & ObjectFlags.Anonymous) != 0)
                {
                    resolveAnonymousTypeMembers(t);
                }
                else if ((t.objectFlags & ObjectFlags.Mapped) != 0)
                {
                    resolveMappedTypeMembers(t);
                }
                else
                {
                    throw new InvalidOperationException("Unhandled case in resolveStructuredTypeMembers");
                }
            }
            else if ((t.flags & TypeFlags.Union) != 0)
            {
                resolveUnionTypeMembers(t);
            }
            else if ((t.flags & TypeFlags.Intersection) != 0)
            {
                resolveIntersectionTypeMembers(t);
            }
            else
            {
                throw new InvalidOperationException("Unhandled case in resolveStructuredTypeMembers");
            }
        }
        return t.AsStructuredType();
    }

    internal void resolveObjectTypeMembers(Type t)
    {
        TypeMapper mapper = null;
        Type[] typeParameters = null;
        Type[] typeArguments = null;
        Signature[] callSignatures;
        Signature[] constructSignatures;
        IndexInfo[] indexInfos;
        var source = getTargetType(t);
        if ((t.objectFlags & ObjectFlags.Reference) != 0)
        {
            typeParameters = source.AsInterfaceType().allTypeParameters;
            typeArguments = getTypeArguments(t);
            if (len(typeArguments) == len(typeParameters) - 1)
            {
                typeArguments = CoreUtil.Concatenate(typeArguments, [t]);
            }
        }
        var resolved = resolveDeclaredMembers(source);
        if (CoreUtil.SliceEqual<Type>(typeParameters, typeArguments))
        {
            callSignatures = resolved.declaredCallSignatures;
            constructSignatures = resolved.declaredConstructSignatures;
            indexInfos = resolved.declaredIndexInfos;
        }
        else
        {
            mapper = newTypeMapper(typeParameters, typeArguments);
            callSignatures = instantiateSignatures(resolved.declaredCallSignatures, mapper);
            constructSignatures = instantiateSignatures(resolved.declaredConstructSignatures, mapper);
            indexInfos = instantiateIndexInfos(resolved.declaredIndexInfos, mapper);
        }
        var baseTypes = getBaseTypes(source);
        // Declared members are available while the base types are instantiated,
        // as their type arguments can refer back to this type.
        (resolvingObjectTypeStack ??= new()).Add(new ResolvingObjectType { t = t, mapper = mapper });
        var instantiatedBaseTypes = baseTypes;
        var thisArgument = CoreUtil.LastOrNil<Type>(typeArguments);
        if (len(baseTypes) != 0 && thisArgument != null)
        {
            instantiatedBaseTypes = new Type[baseTypes.Length];
            for (var i = 0; i < baseTypes.Length; i++)
            {
                instantiatedBaseTypes[i] = getTypeWithThisArgument(instantiateType(baseTypes[i], mapper), thisArgument, false /*needsApparentType*/);
            }
        }
        resolvingObjectTypeStack[resolvingObjectTypeStack.Count - 1].baseTypes = instantiatedBaseTypes;
        // Member layout must be computed before inherited signatures, which may circularly depend on it
        var layout = getMemberLayout(t, instantiatedBaseTypes);
        foreach (var instantiatedBaseType in instantiatedBaseTypes ?? [])
        {
            callSignatures = CoreUtil.Concatenate(callSignatures, getSignaturesOfType(instantiatedBaseType, SignatureKind.Call));
            constructSignatures = CoreUtil.Concatenate(constructSignatures, getSignaturesOfType(instantiatedBaseType, SignatureKind.Construct));
            IndexInfo[] inheritedIndexInfos;
            if (instantiatedBaseType != anyType)
            {
                inheritedIndexInfos = getIndexInfosOfType(instantiatedBaseType);
            }
            else
            {
                inheritedIndexInfos = [anyBaseTypeIndexInfo];
            }
            var current = indexInfos;
            indexInfos = CoreUtil.Concatenate(indexInfos, CoreUtil.Filter(inheritedIndexInfos, info => CheckerUtil.findIndexInfo(current, info.keyType) == null));
        }
        setStructuredTypeMembers(t, null, callSignatures, constructSignatures, indexInfos);
        var lazyState = lazyStateArena.New();
        lazyState.layout = layout;
        lazyState.mapper = mapper;
        lazyState.baseTypes = instantiatedBaseTypes;
        t.AsTypeReference().lazy = lazyState;
        propagateResolvedDeclaredMembers();
        resolvingObjectTypeStack.RemoveAt(resolvingObjectTypeStack.Count - 1);
    }

    // Propagate members resolved by getDeclaredPropertyOfResolvingType
    internal void propagateResolvedDeclaredMembers()
    {
        var r = resolvingObjectTypeStack[resolvingObjectTypeStack.Count - 1];
        var s = r.t.AsTypeReference();
        foreach (var (_, symbol) in r.resolvedMembers.All())
        {
            var index = s.lazy.layout.Find(symbol.Name());
            if (index >= 0)
            {
                if (s.properties == null)
                {
                    s.properties = new Symbol[s.lazy.layout.Len()];
                }
                s.properties[index] = symbol;
            }
        }
        r.resolvedMembers = null;
    }

    internal MemberLayout getMemberLayout(Type t, Type[] baseTypes)
    {
        if ((t.objectFlags & ObjectFlags.Reference) == 0)
        {
            return createMemberLayout(t, baseTypes);
        }
        var source = getTargetType(t);
        var key = getMemberLayoutKey(source, baseTypes);
        var layout = memberLayoutCache?.GetValueOrDefault(key);
        if (layout == null)
        {
            layout = createMemberLayout(source, baseTypes);
            if (memberLayoutCache == null)
            {
                memberLayoutCache = new();
            }
            memberLayoutCache[key] = layout;
        }
        return layout;
    }

    internal CacheHashKey getMemberLayoutKey(Type t, Type[] baseTypes)
    {
        var b = new keyBuilder();
        b.writeType(t);
        // Late binding may add new declared members, so include the declared member count in the key
        b.writeInt(t.AsInterfaceType().declaredMembers.Len());
        b.writeInt(len(baseTypes));
        foreach (var baseType in baseTypes ?? [])
        {
            if ((baseType.objectFlags & ObjectFlags.Reference) != 0)
            {
                resolveStructuredTypeMembers(baseType);
                b.writeByte((byte)'+');
                b.writeUint32(baseType.AsTypeReference().lazy.layout.id);
            }
            else
            {
                b.writeByte((byte)'-');
                b.writeType(baseType);
            }
        }
        return b.hash();
    }

    // C#-only: for the layout of a tuple type's base type, that layout without "length", which each tuple type has itself.
    private Dictionary<MemberLayout, SymbolTable> inheritedTupleMembers;

    // Null if the base type is not Array, or if somebody has given Array a property with a number as its name.
    private SymbolTable getInheritedTupleMembers(Type[] baseTypes)
    {
        if (len(baseTypes) != 1 || (baseTypes[0].objectFlags & ObjectFlags.Reference) == 0)
        {
            return null;
        }
        resolveStructuredTypeMembers(baseTypes[0]);
        var layout = baseTypes[0].AsTypeReference().lazy.layout;
        inheritedTupleMembers ??= new(ReferenceEqualityComparer.Instance);
        if (!inheritedTupleMembers.TryGetValue(layout, out var members) && layout.tuple == null)
        {
            members = AstUtil.NewSymbolTable();
            foreach (var (name, symbol) in layout.members.All())
            {
                if (TupleType.parseElementName(name) >= 0)
                {
                    members = null;
                    break;
                }
                if (name != "length" && !isStaticPrivateIdentifierProperty(symbol))
                {
                    members.Set(name, symbol);
                }
            }
            inheritedTupleMembers[layout] = members;
        }
        return members;
    }

    internal MemberLayout createMemberLayout(Type t, Type[] baseTypes)
    {
        if ((t.objectFlags & ObjectFlags.Tuple) != 0 && getInheritedTupleMembers(baseTypes) is { } inherited)
        {
            var tupleLayout = memberLayoutArena.New();
            tupleLayout.id = memberLayoutCount++;
            tupleLayout.tuple = t.AsTupleType();
            tupleLayout.members = inherited;
            return tupleLayout;
        }
        // Reuse c.layoutMembers and c.layoutBaseIndices to avoid repeated allocations
        // PERF: Go reuses the layoutBaseIndices slice; here a List<int> is allocated per layout.
        var layoutMembers = this.layoutMembers;
        var layoutBaseIndices = new List<int>();
        this.layoutMembers = null;
        this.layoutBaseIndices = null;
        void addMember(Symbol symbol, int baseIndex)
        {
            if (layoutMembers == null)
            {
                layoutMembers = AstUtil.NewSymbolTable();
            }
            if (layoutMembers.AddIfAbsent(symbol.Name(), symbol))
            {
                layoutBaseIndices.Add(baseIndex);
            }
        }
        // Add declared members
        for (var i = 0; (t.objectFlags & ObjectFlags.Tuple) != 0 && i < t.AsTupleType().fixedLength; i++)
        {
            addMember(t.AsTupleType().getDeclaredMemberAt(i), -1);
        }
        foreach (var (id, symbol) in t.AsInterfaceType().declaredMembers.All())
        {
            if (isNamedMember(symbol, id))
            {
                addMember(symbol, -1);
            }
        }
        // Add inherited members
        for (var baseIndex = 0; baseIndex < len(baseTypes); baseIndex++)
        {
            var baseType = baseTypes[baseIndex];
            if ((baseType.objectFlags & (ObjectFlags.Reference | ObjectFlags.ClassOrInterface)) != 0)
            {
                resolveStructuredTypeMembers(baseType);
                var baseLayout = baseType.AsTypeReference().lazy.layout;
                for (var i = 0; i < baseLayout.Len(); i++)
                {
                    var symbol = baseLayout.SymbolAt(i);
                    if (!isStaticPrivateIdentifierProperty(symbol))
                    {
                        addMember(symbol, baseIndex);
                    }
                }
            }
            else
            {
                foreach (var symbol in getPropertiesOfType(baseType) ?? [])
                {
                    if (!isStaticPrivateIdentifierProperty(symbol))
                    {
                        addMember(symbol, baseIndex);
                    }
                }
            }
        }
        var layout = memberLayoutArena.New();
        layout.id = memberLayoutCount;
        layout.members = layoutMembers.Clone();
        layout.baseIndices = layoutBaseIndices.Count == 0 ? null : layoutBaseIndices.ToArray(); // Go: slices.Clone (nil for nil)
        memberLayoutCount++;
        layoutMembers.Clear();
        this.layoutMembers = layoutMembers;
        return layout;
    }
}

public static partial class CheckerUtil
{
    internal static IndexInfo findIndexInfo(IndexInfo[] indexInfos, Type keyType)
    {
        foreach (var info in indexInfos ?? [])
        {
            if (info.keyType == keyType)
            {
                return info;
            }
        }
        return null;
    }
}

public sealed partial class Checker
{
    internal Type[] getBaseTypes(Type t)
    {
        if ((t.objectFlags & (ObjectFlags.ClassOrInterface | ObjectFlags.Tuple)) == 0)
        {
            return null;
        }
        var data = t.AsInterfaceType();
        if (!data.baseTypesResolved)
        {
            if (!pushTypeResolution(t, TypeSystemPropertyName.ResolvedBaseTypes))
            {
                return data.resolvedBaseTypes;
            }
            if ((t.objectFlags & ObjectFlags.Tuple) != 0)
            {
                data.resolvedBaseTypes = [getTupleBaseType(t)];
            }
            else if ((t.symbol.Flags() & (SymbolFlags.Class | SymbolFlags.Interface)) != 0)
            {
                if ((t.symbol.Flags() & SymbolFlags.Class) != 0)
                {
                    resolveBaseTypesOfClass(t);
                }
                if ((t.symbol.Flags() & SymbolFlags.Interface) != 0)
                {
                    resolveBaseTypesOfInterface(t);
                }
            }
            else
            {
                throw new InvalidOperationException("Unhandled case in getBaseTypes");
            }
            if (!popTypeResolution() && t.symbol.Declarations() != null)
            {
                foreach (var declaration in t.symbol.Declarations() ?? [])
                {
                    if (AstUtil.IsClassDeclaration(declaration) || AstUtil.IsInterfaceDeclaration(declaration))
                    {
                        reportCircularBaseType(declaration, t);
                    }
                }
            }
            // In general, base type resolution always precedes member resolution. However, it is possible
            // for resolution of type parameter defaults to cause circularity errors, possibly leaving
            // members partially resolved. Here we ensure any such partial resolution is reset.
            // See https://github.com/microsoft/TypeScript/issues/16861 for an example.
            t.objectFlags &= ~ObjectFlags.MembersResolved;
            data.baseTypesResolved = true;
        }
        return data.resolvedBaseTypes;
    }

    internal Type getTupleBaseType(Type t)
    {
        var elementInfos = t.AsTupleType().elementInfos;
        var elementTypes = getTemporaryTypeSet();
        for (var i = 0; i < len(elementInfos); i++)
        {
            var tp = t.AsTupleType().allTypeParameters[i];
            if ((elementInfos[i].flags & ElementFlags.Variadic) != 0)
            {
                elementTypes.add(getIndexedAccessType(tp, numberType));
            }
            else
            {
                elementTypes.add(tp);
            }
        }
        var elementType = getUnionType(elementTypes.AsSpan());
        releaseTemporaryTypeSet(elementTypes);
        return createArrayTypeEx(elementType, t.AsTupleType().@readonly);
    }

    internal void resolveBaseTypesOfClass(Type t)
    {
        var baseConstructorType = getApparentType(getBaseConstructorTypeOfClass(t));
        if ((baseConstructorType.flags & (TypeFlags.Object | TypeFlags.Intersection | TypeFlags.Any)) == 0)
        {
            return;
        }
        var baseTypeNode = getBaseTypeNodeOfClass(t);
        Type baseType;
        Type originalBaseType = null;
        if (baseConstructorType.symbol != null)
        {
            originalBaseType = getDeclaredTypeOfSymbol(baseConstructorType.symbol);
        }
        if (baseConstructorType.symbol != null && (baseConstructorType.symbol.Flags() & SymbolFlags.Class) != 0 && areAllOuterTypeParametersApplied(originalBaseType))
        {
            // When base constructor type is a class with no captured type arguments we know that the constructors all have the same type parameters as the
            // class and all return the instance type of the class. There is no need for further checks and we can apply the
            // type arguments in the same manner as a type reference to get the same error reporting experience.
            baseType = getTypeFromClassOrInterfaceReference(baseTypeNode, baseConstructorType.symbol);
        }
        else if ((baseConstructorType.flags & TypeFlags.Any) != 0)
        {
            baseType = baseConstructorType;
        }
        else
        {
            // The class derives from a "class-like" constructor function, check that we have at least one construct signature
            // with a matching number of type parameters and use the return type of the first instantiated signature. Elsewhere
            // we check that all instantiated signatures return the same type.
            var constructors = getInstantiatedConstructorsForTypeArguments(baseConstructorType, baseTypeNode.TypeArguments(), baseTypeNode);
            if (len(constructors) == 0)
            {
                error(baseTypeNode.Expression(), Diagnostics.No_base_constructor_has_the_specified_number_of_type_arguments);
                return;
            }
            baseType = getReturnTypeOfSignature(constructors[0]);
        }
        if (isErrorType(baseType))
        {
            return;
        }
        var reducedBaseType = getReducedType(baseType);
        if (!isValidBaseType(reducedBaseType))
        {
            var errorNode = baseTypeNode.Expression();
            var diagnostic = elaborateNeverIntersection(null, errorNode, baseType);
            diagnostic = NewDiagnosticChainForNode(diagnostic, errorNode, Diagnostics.Base_constructor_return_type_0_is_not_an_object_type_or_intersection_of_object_types_with_statically_known_members, TypeToString(reducedBaseType));
            addDiagnostic(diagnostic);
            return;
        }
        if (t == reducedBaseType || hasBaseType(reducedBaseType, t))
        {
            error(t.symbol.ValueDeclaration(), Diagnostics.Type_0_recursively_references_itself_as_a_base_type, TypeToString(t));
            return;
        }
        t.AsInterfaceType().resolvedBaseTypes = [reducedBaseType];
    }
}

public static partial class CheckerUtil
{
    internal static Node getBaseTypeNodeOfClass(Type t)
    {
        var decl = AstUtil.GetClassLikeDeclarationOfSymbol(t.symbol);
        if (decl != null)
        {
            return AstUtil.GetClassExtendsHeritageElement(decl);
        }
        return null;
    }
}

public sealed partial class Checker
{
    internal Signature[] getInstantiatedConstructorsForTypeArguments(Type t, Node[] typeArgumentNodes, Node location)
    {
        var signatures = getConstructorsForTypeArguments(t, typeArgumentNodes, location);
        var typeArguments = CoreUtil.Map<Node, Type>(typeArgumentNodes, getTypeFromTypeNode);
        return CoreUtil.SameMap(signatures, sig =>
        {
            if (len(sig.TypeParameters()) != 0)
            {
                return getSignatureInstantiation(sig, typeArguments, AstUtil.IsInJSFile(location), null);
            }
            return sig;
        });
    }

    internal Signature[] getConstructorsForTypeArguments(Type t, Node[] typeArgumentNodes, Node location)
    {
        var typeArgCount = len(typeArgumentNodes);
        return CoreUtil.Filter(getSignaturesOfType(t, SignatureKind.Construct), sig =>
            typeArgCount >= getMinTypeArgumentCount(sig.TypeParameters()) && typeArgCount <= len(sig.TypeParameters()));
    }

    internal Signature getSignatureInstantiation(Signature sig, Type[] typeArguments, bool isJavaScript, Type[] inferredTypeParameters)
    {
        var instantiatedSignature = getSignatureInstantiationWithoutFillingInTypeArguments(sig, fillMissingTypeArguments(typeArguments, sig.TypeParameters(), getMinTypeArgumentCount(sig.TypeParameters()), isJavaScript));
        if (len(inferredTypeParameters) != 0)
        {
            var returnSignature = getSingleCallOrConstructSignature(getReturnTypeOfSignature(instantiatedSignature));
            if (returnSignature != null)
            {
                var newReturnSignature = cloneSignature(returnSignature);
                newReturnSignature.setTypeParameters(this, inferredTypeParameters);
                var newReturnType = getOrCreateTypeFromSignature(newReturnSignature);
                newReturnType.AsObjectType().mapper = instantiatedSignature.mapper;
                var newInstantiatedSignature = cloneSignature(instantiatedSignature);
                newInstantiatedSignature.resolvedReturnType = newReturnType;
                return newInstantiatedSignature;
            }
        }
        return instantiatedSignature;
    }

    internal Signature cloneSignature(Signature sig)
    {
        var result = newSignature(sig.flags & SignatureFlags.PropagatingFlags, sig.declaration, sig.TypeParameters(), sig.ThisParameter(), sig.parameters, null, null, sig.minArgumentCount);
        result.target = sig.target;
        result.mapper = sig.mapper;
        result.setComposite(this, sig.getComposite());
        return result;
    }

    internal Signature getSignatureInstantiationWithoutFillingInTypeArguments(Signature sig, Type[] typeArguments)
    {
        var key = new CachedSignatureKey { sig = sig, key = getTypeListKey(typeArguments) };
        var instantiation = cachedSignatures.GetValueOrDefault(key);
        if (instantiation == null)
        {
            instantiation = createSignatureInstantiation(sig, typeArguments);
            cachedSignatures[key] = instantiation;
        }
        return instantiation;
    }

    internal Signature createSignatureInstantiation(Signature sig, Type[] typeArguments) =>
        instantiateSignatureEx(sig, createSignatureTypeMapper(sig, typeArguments), true /*eraseTypeParameters*/);

    internal TypeMapper createSignatureTypeMapper(Signature sig, Type[] typeArguments) =>
        newTypeMapper(getTypeParametersForMapper(sig), typeArguments);

    internal Type[] getTypeParametersForMapper(Signature sig) =>
        CoreUtil.SameMap(sig.TypeParameters(), this, static (c, tp) => c.instantiateType(tp, tp.Mapper()));

    // If type has a single call signature and no other members, return that signature. Otherwise, return nil.
    internal Signature getSingleCallSignature(Type t) => getSingleSignature(t, SignatureKind.Call, false /*allowMembers*/);

    internal Signature getSingleCallOrConstructSignature(Type t)
    {
        var callSig = getSingleSignature(t, SignatureKind.Call, false /*allowMembers*/);
        if (callSig != null)
        {
            return callSig;
        }
        return getSingleSignature(t, SignatureKind.Construct, false /*allowMembers*/);
    }

    internal Signature getSingleSignature(Type t, SignatureKind kind, bool allowMembers)
    {
        if ((t.flags & TypeFlags.Object) != 0)
        {
            var resolved = resolveStructuredTypeMembers(t);
            if (allowMembers || !resolved.hasProperties() && len(resolved.getIndexInfos()) == 0)
            {
                if (kind == SignatureKind.Call && len(resolved.CallSignatures()) == 1 && len(resolved.ConstructSignatures()) == 0)
                {
                    return resolved.CallSignatures()[0];
                }
                if (kind == SignatureKind.Construct && len(resolved.ConstructSignatures()) == 1 && len(resolved.CallSignatures()) == 0)
                {
                    return resolved.ConstructSignatures()[0];
                }
            }
        }
        return null;
    }

    internal Type getOrCreateTypeFromSignature(Signature sig)
    {
        // There are two ways to declare a construct signature, one is by declaring a class constructor
        // using the constructor keyword, and the other is declaring a bare construct signature in an
        // object type literal or interface (using the new keyword). Each way of declaring a constructor
        // will result in a different declaration kind.
        if (sig.getIsolatedSignatureType() == null)
        {
            Kind kind = Kind.Unknown;
            if (sig.declaration != null)
            {
                kind = sig.declaration.Kind;
            }
            // If declaration is undefined, it is likely to be the signature of the default constructor.
            var isConstructor = kind == Kind.Unknown || kind == Kind.Constructor || kind == Kind.ConstructSignature || kind == Kind.ConstructorType;

            Symbol symbol = null;
            if (sig.declaration != null)
            {
                symbol = sig.declaration.Symbol();
            }
            var t = newObjectType(ObjectFlags.Anonymous | ObjectFlags.SingleSignatureType, symbol);
            if (isConstructor)
            {
                setStructuredTypeMembers(t, null, null, [sig], null);
            }
            else
            {
                setStructuredTypeMembers(t, null, [sig], null, null);
            }
            sig.ensureExtra(this).isolatedSignatureType = t;
        }
        return sig.getIsolatedSignatureType();
    }

    internal Signature getErasedSignature(Signature signature)
    {
        if (len(signature.TypeParameters()) == 0)
        {
            return signature;
        }
        var key = new CachedSignatureKey { sig = signature, key = SignatureKeyErased };
        var erased = cachedSignatures.GetValueOrDefault(key);
        if (erased == null)
        {
            erased = instantiateSignatureEx(signature, newArrayToSingleTypeMapper(signature.TypeParameters(), anyType), true /*eraseTypeParameters*/);
            cachedSignatures[key] = erased;
        }
        return erased;
    }

    internal Signature getCanonicalSignature(Signature signature)
    {
        if (len(signature.TypeParameters()) == 0)
        {
            return signature;
        }
        var key = new CachedSignatureKey { sig = signature, key = SignatureKeyCanonical };
        var canonical = cachedSignatures.GetValueOrDefault(key);
        if (canonical == null)
        {
            canonical = createCanonicalSignature(signature);
            cachedSignatures[key] = canonical;
        }
        return canonical;
    }

    internal Signature createCanonicalSignature(Signature signature)
    {
        // Create an instantiation of the signature where each unconstrained type parameter is replaced with
        // its original. When a generic class or interface is instantiated, each generic method in the class or
        // interface is instantiated with a fresh set of cloned type parameters (which we need to handle scenarios
        // where different generations of the same type parameter are in scope). This leads to a lot of new type
        // identities, and potentially a lot of work comparing those identities, so here we create an instantiation
        // that uses the original type identities for all unconstrained type parameters.
        var typeArguments = CoreUtil.Map<Type, Type>(signature.TypeParameters(), tp =>
        {
            if (tp.Target() != null && getConstraintOfTypeParameter(tp.Target()) == null)
            {
                return tp.Target();
            }
            return tp;
        });
        return getSignatureInstantiation(signature, typeArguments, AstUtil.IsInJSFile(signature.declaration), null /*inferredTypeParameters*/);
    }

    internal Signature getBaseSignature(Signature signature)
    {
        var typeParameters = signature.TypeParameters();
        if (len(typeParameters) == 0)
        {
            return signature;
        }
        var key = new CachedSignatureKey { sig = signature, key = SignatureKeyBase };
        var cached = cachedSignatures.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var baseConstraintMapper = newTypeMapper(typeParameters, CoreUtil.Map(typeParameters, this, static (c, tp) =>
            CoreUtil.OrElse(c.getConstraintOfTypeParameter(tp), c.unknownType)));
        var baseConstraints = CoreUtil.Map(typeParameters, (c: this, baseConstraintMapper), static (st, tp) => st.c.instantiateType(tp, st.baseConstraintMapper));
        // Run the immediate constraint mapper N-1 times so non-circular interdependent type parameters
        // resolve to their external dependencies without adding an extra expansion step for self-recursive constraints.
        for (var i = 0; i < typeParameters.Length - 1; i++)
        {
            baseConstraints = instantiateTypes(baseConstraints, baseConstraintMapper);
        }
        // and then apply a type eraser to remove any remaining circularly dependent type parameters
        baseConstraints = instantiateTypes(baseConstraints, newArrayToSingleTypeMapper(typeParameters, anyType));
        var result = instantiateSignatureEx(signature, newTypeMapper(typeParameters, baseConstraints), true /*eraseTypeParameters*/);
        cachedSignatures[key] = result;
        return result;
    }

    // Instantiate a generic signature in the context of a non-generic signature (section 3.8.5 in TypeScript spec)
    internal Signature instantiateSignatureInContextOf(Signature signature, Signature contextualSignature, InferenceContext inferenceContext, TypeComparer compareTypes)
    {
        var context = newInferenceContext(getTypeParametersForMapper(signature), signature, InferenceFlags.None, compareTypes);
        // We clone the inferenceContext to avoid fixing. For example, when the source signature is <T>(x: T) => T[] and
        // the contextual signature is (...args: A) => B, we want to infer the element type of A's constraint (say 'any')
        // for T but leave it possible to later infer '[any]' back to A.
        var restType = getEffectiveRestType(contextualSignature);
        TypeMapper mapper = null;
        if (inferenceContext != null)
        {
            if (restType != null && (restType.flags & TypeFlags.TypeParameter) != 0)
            {
                mapper = inferenceContext.nonFixingMapper;
            }
            else
            {
                mapper = inferenceContext.mapper;
            }
        }
        Signature sourceSignature;
        if (mapper != null)
        {
            sourceSignature = instantiateSignature(contextualSignature, mapper);
        }
        else
        {
            sourceSignature = contextualSignature;
        }
        applyToParameterTypes(sourceSignature, signature, (c: this, context), static (st, source, target) =>
        {
            // Type parameters from outer context referenced by source type are fixed by instantiation of the source type
            st.c.inferTypes(st.context.inferences, source, target, InferencePriority.None, false);
        });
        if (inferenceContext == null)
        {
            applyToReturnTypes(contextualSignature, signature, (c: this, context), static (st, source, target) =>
            {
                st.c.inferTypes(st.context.inferences, source, target, InferencePriority.ReturnType, false);
            });
        }
        return getSignatureInstantiation(signature, getInferredTypes(context), AstUtil.IsInJSFile(contextualSignature.declaration), null /*inferredTypeParameters*/);
    }

    internal void resolveBaseTypesOfInterface(Type t)
    {
        var data = t.AsInterfaceType();
        foreach (var declaration in t.symbol.Declarations() ?? [])
        {
            if (AstUtil.IsInterfaceDeclaration(declaration))
            {
                foreach (var node in AstUtil.GetExtendsHeritageClauseElements(declaration) ?? [])
                {
                    var baseType = getReducedType(getTypeFromTypeNode(node));
                    if (!isErrorType(baseType))
                    {
                        if (isValidBaseType(baseType))
                        {
                            if (t != baseType && !hasBaseType(baseType, t))
                            {
                                data.resolvedBaseTypes = [.. data.resolvedBaseTypes ?? [], baseType];
                            }
                            else
                            {
                                reportCircularBaseType(declaration, t);
                            }
                        }
                        else
                        {
                            error(node, Diagnostics.An_interface_can_only_extend_an_object_type_or_intersection_of_object_types_with_statically_known_members);
                        }
                    }
                }
            }
        }
    }

    internal bool areAllOuterTypeParametersApplied(Type t)
    {
        // An unapplied type parameter has its symbol still the same as the matching argument symbol.
        // Since parameters are applied outer-to-inner, only the last outer parameter needs to be checked.
        var outerTypeParameters = t.AsInterfaceType().OuterTypeParameters();
        if (len(outerTypeParameters) != 0)
        {
            var last = outerTypeParameters.Length - 1;
            var typeArguments = getTypeArguments(t);
            return outerTypeParameters[last].symbol != typeArguments[last].symbol;
        }
        return true;
    }

    internal void reportCircularBaseType(Node node, Type t) =>
        error(node, Diagnostics.Type_0_recursively_references_itself_as_a_base_type, typeToStringEx(t, null, TypeFormatFlags.WriteArrayAsGenericType, null));

    // A valid base type is `any`, an object type or intersection of object types.
    internal bool isValidBaseType(Type t)
    {
        if ((t.flags & TypeFlags.TypeParameter) != 0)
        {
            var constraint = getBaseConstraintOfType(t);
            if (constraint != null)
            {
                return isValidBaseType(constraint);
            }
        }
        // TODO: Given that we allow type parameters here now, is this `!isGenericMappedType(type)` check really needed?
        // There's no reason a `T` should be allowed while a `Readonly<T>` should not.
        return (t.flags & (TypeFlags.Object | TypeFlags.NonPrimitive | TypeFlags.Any)) != 0 && !isGenericMappedType(t) ||
            (t.flags & TypeFlags.Intersection) != 0 && CoreUtil.Every<Type>(t.Types(), isValidBaseType);
    }

    // TODO: GH#18217 If `checkBase` is undefined, we should not call this because this will always return false.
    internal bool hasBaseType(Type t, Type checkBase)
    {
        // Paths through base types only branch at types with several base types and at
        // intersections. Searching each of those once keeps shared base types from making
        // the search exponential, and single inheritance allocates nothing.
        var visited = new Set<Type>();
        Func<Type, bool> check = null;
        check = t =>
        {
            if ((t.objectFlags & (ObjectFlags.ClassOrInterface | ObjectFlags.Reference)) != 0)
            {
                var target = CheckerUtil.getTargetType(t);
                if (target == checkBase)
                {
                    return true;
                }
                var baseTypes = getBaseTypes(target);
                return (len(baseTypes) < 2 || visited.AddIfAbsent(target)) && CoreUtil.Some<Type>(baseTypes, check);
            }
            if ((t.flags & TypeFlags.Intersection) != 0)
            {
                return visited.AddIfAbsent(t) && CoreUtil.Some<Type>(t.Types(), check);
            }
            return false;
        };
        return check(t);
    }
}

public static partial class CheckerUtil
{
    internal static Type getTargetType(Type t)
    {
        if ((t.objectFlags & ObjectFlags.Reference) != 0)
        {
            return t.Target();
        }
        return t;
    }
}

public sealed partial class Checker
{
    internal Type getTypeWithThisArgument(Type t, Type thisArgument, bool needApparentType)
    {
        if ((t.objectFlags & ObjectFlags.Reference) != 0)
        {
            var target = t.Target();
            var typeArguments = getTypeArguments(t);
            if (len(target.AsInterfaceType().TypeParameters()) == len(typeArguments))
            {
                if (thisArgument == null)
                {
                    thisArgument = target.AsInterfaceType().thisType;
                }
                return createTypeReference(target, CoreUtil.Concatenate(typeArguments, [thisArgument]));
            }
            return t;
        }
        else if ((t.flags & TypeFlags.Intersection) != 0)
        {
            var types = t.Types();
            // State, not a closure over the parameters (which would be allocated on every call).
            var newTypes = CoreUtil.SameMap(types, (c: this, thisArgument, needApparentType), static (st, t) => st.c.getTypeWithThisArgument(t, st.thisArgument, st.needApparentType));
            if (CoreUtil.Same<Type>(newTypes, types))
            {
                return t;
            }
            return getIntersectionType(newTypes);
        }
        if (needApparentType)
        {
            return getApparentType(t);
        }
        return t;
    }

    internal SymbolTable addInheritedMembers(SymbolTable symbols, Symbol[] baseSymbols)
    {
        foreach (var @base in baseSymbols ?? [])
        {
            if (isInheritedMember(symbols, @base))
            {
                if (symbols == null)
                {
                    symbols = AstUtil.NewSymbolTable();
                }
                symbols.Set(@base.Name(), @base);
            }
        }
        return symbols;
    }
}

public static partial class CheckerUtil
{
    // Reports whether addInheritedMembers would add the base symbol to the given symbols.
    internal static bool isInheritedMember(SymbolTable symbols, Symbol @base)
    {
        if (isStaticPrivateIdentifierProperty(@base))
        {
            return false;
        }
        var (s, ok) = symbols.Lookup(@base.Name());
        return !ok || (s.Flags() & SymbolFlags.Value) == 0;
    }
}

public sealed partial class Checker
{
    internal InterfaceType resolveDeclaredMembers(Type t)
    {
        var d = t.AsInterfaceType();
        if (!d.declaredMembersResolved)
        {
            var members = getMembersOfSymbol(t.symbol);
            d.declaredMembersResolved = true;
            d.declaredMembers = members;
            d.declaredCallSignatures = getSignaturesOfSymbol(d.declaredMembers.Get(AstUtil.InternalSymbolNameCall));
            d.declaredConstructSignatures = getSignaturesOfSymbol(d.declaredMembers.Get(AstUtil.InternalSymbolNameNew));
            d.declaredIndexInfos = getIndexInfosOfSymbol(t.symbol);
        }
        return d;
    }
}

public sealed partial class Checker
{
    internal IndexInfo[] getIndexInfosOfSymbol(Symbol symbol)
    {
        var indexSymbol = getIndexSymbol(symbol);
        if (indexSymbol != null)
        {
            List<Symbol> siblings = null; // Go: slices.Collect (nil when empty)
            foreach (var (_, member) in getMembersOfSymbol(symbol).All())
            {
                (siblings ??= new()).Add(member);
            }
            return getIndexInfosOfIndexSymbol(indexSymbol, siblings?.ToArray());
        }
        return null;
    }

    // note intentional similarities to index signature building in `checkObjectLiteral` for parity
    internal IndexInfo[] getIndexInfosOfIndexSymbol(Symbol indexSymbol, Symbol[] siblingSymbols)
    {
        IndexInfo[] indexInfos = null;
        var hasComputedStringProperty = false;
        var hasComputedNumberProperty = false;
        var hasComputedSymbolProperty = false;
        var readonlyComputedStringProperty = true;
        var readonlyComputedNumberProperty = true;
        var readonlyComputedSymbolProperty = true;
        List<Symbol> propertySymbols = null;
        foreach (var declaration in indexSymbol.Declarations() ?? [])
        {
            if (AstUtil.IsIndexSignatureDeclaration(declaration))
            {
                var parameters = declaration.Parameters();
                var returnTypeNode = declaration.Type();
                if (len(parameters) == 1)
                {
                    var typeNode = parameters[0].Type();
                    if (typeNode != null)
                    {
                        var valueType = anyType;
                        if (returnTypeNode != null)
                        {
                            valueType = getTypeFromTypeNode(returnTypeNode);
                        }
                        forEachType(getTypeFromTypeNode(typeNode), keyType =>
                        {
                            if (isValidIndexKeyType(keyType) && CheckerUtil.findIndexInfo(indexInfos, keyType) == null)
                            {
                                var indexInfo = newIndexInfo(keyType, valueType, AstUtil.HasModifier(declaration, ModifierFlags.Readonly), declaration, null);
                                indexInfos = [.. indexInfos ?? [], indexInfo];
                            }
                        });
                    }
                }
            }
            else if (hasLateBindableIndexSignature(declaration))
            {
                Node declName;
                if (AstUtil.IsBinaryExpression(declaration))
                {
                    declName = declaration.AsBinaryExpression().Left;
                }
                else
                {
                    declName = declaration.Name();
                }
                Type keyType;
                if (AstUtil.IsElementAccessExpression(declName))
                {
                    keyType = checkExpressionCached(declName.AsElementAccessExpression().ArgumentExpression);
                }
                else
                {
                    keyType = checkComputedPropertyName(declName);
                }
                if (CheckerUtil.findIndexInfo(indexInfos, keyType) != null)
                {
                    continue;
                    // Explicit index for key type takes priority
                }
                if (isTypeAssignableTo(keyType, stringNumberSymbolType))
                {
                    if (isTypeAssignableTo(keyType, numberType))
                    {
                        hasComputedNumberProperty = true;
                        if (!hasReadonlyModifier(declaration))
                        {
                            readonlyComputedNumberProperty = false;
                        }
                    }
                    else if (isTypeAssignableTo(keyType, esSymbolType))
                    {
                        hasComputedSymbolProperty = true;
                        if (!hasReadonlyModifier(declaration))
                        {
                            readonlyComputedSymbolProperty = false;
                        }
                    }
                    else
                    {
                        hasComputedStringProperty = true;
                        if (!hasReadonlyModifier(declaration))
                        {
                            readonlyComputedStringProperty = false;
                        }
                    }
                    (propertySymbols ??= new()).Add(declaration.Symbol());
                }
            }
        }
        if (hasComputedStringProperty || hasComputedNumberProperty || hasComputedSymbolProperty)
        {
            foreach (var sym in siblingSymbols ?? [])
            {
                if (sym != indexSymbol)
                {
                    (propertySymbols ??= new()).Add(sym);
                }
            }
            var props = propertySymbols?.ToArray();
            // aggregate similar index infos implied to be the same key to the same combined index info
            if (hasComputedStringProperty && CheckerUtil.findIndexInfo(indexInfos, stringType) == null)
            {
                indexInfos = [.. indexInfos ?? [], getObjectLiteralIndexInfo(readonlyComputedStringProperty, props, stringType)];
            }
            if (hasComputedNumberProperty && CheckerUtil.findIndexInfo(indexInfos, numberType) == null)
            {
                indexInfos = [.. indexInfos ?? [], getObjectLiteralIndexInfo(readonlyComputedNumberProperty, props, numberType)];
            }
            if (hasComputedSymbolProperty && CheckerUtil.findIndexInfo(indexInfos, esSymbolType) == null)
            {
                indexInfos = [.. indexInfos ?? [], getObjectLiteralIndexInfo(readonlyComputedSymbolProperty, props, esSymbolType)];
            }
        }
        return indexInfos;
    }

    // NOTE: currently does not make pattern literal indexers, eg `${number}px`
    internal IndexInfo getObjectLiteralIndexInfo(bool isReadonly, Symbol[] properties, Type keyType)
    {
        List<Type> propTypes = null;
        List<Node> components = null;
        foreach (var prop in properties ?? [])
        {
            if (keyType == stringType && !isSymbolWithSymbolName(prop) ||
                keyType == numberType && isSymbolWithNumericName(prop) ||
                keyType == esSymbolType && isSymbolWithSymbolName(prop))
            {
                (propTypes ??= new()).Add(getTypeOfSymbol(prop));
                if (isSymbolWithComputedName(prop))
                {
                    (components ??= new()).Add(prop.Declarations()[0]);
                }
            }
        }
        var unionType = undefinedType;
        if (len(propTypes) != 0)
        {
            unionType = getUnionTypeEx(asSpan(propTypes), UnionReduction.Subtype, null, null);
        }
        return newIndexInfo(keyType, unionType, isReadonly, null /*declaration*/, components?.ToArray());
    }

    internal bool isSymbolWithSymbolName(Symbol symbol)
    {
        if (IsKnownSymbol(symbol))
        {
            return true;
        }
        if (len(symbol.Declarations()) != 0)
        {
            var name = symbol.Declarations()[0].Name();
            return name != null && AstUtil.IsComputedPropertyName(name) && isTypeAssignableToKind(checkComputedPropertyName(name), TypeFlags.ESSymbol);
        }
        return false;
    }

    internal bool isSymbolWithNumericName(Symbol symbol)
    {
        if (JsNumUtil.IsNumericLiteralName(symbol.Name()))
        {
            return true;
        }
        if (len(symbol.Declarations()) != 0)
        {
            var name = symbol.Declarations()[0].Name();
            return name != null && isNumericName(name);
        }
        return false;
    }

    internal bool isSymbolWithComputedName(Symbol symbol)
    {
        if (len(symbol.Declarations()) != 0)
        {
            var name = symbol.Declarations()[0].Name();
            return name != null && AstUtil.IsComputedPropertyName(name);
        }
        return false;
    }

    internal bool isNumericName(Node name)
    {
        switch (name.Kind)
        {
            case Kind.ComputedPropertyName:
                return isNumericComputedName(name);
            case Kind.Identifier:
            case Kind.NumericLiteral:
            case Kind.StringLiteral:
                return JsNumUtil.IsNumericLiteralName(name.Text());
        }
        return false;
    }

    internal bool isNumericComputedName(Node name) =>
        // It seems odd to consider an expression of type Any to result in a numeric name,
        // but this behavior is consistent with checkIndexedAccess
        isTypeAssignableToKind(checkComputedPropertyName(name), TypeFlags.NumberLike);

    internal bool isValidIndexKeyType(Type t) =>
        (t.flags & (TypeFlags.String | TypeFlags.Number | TypeFlags.ESSymbol)) != 0 ||
        isPatternLiteralType(t) ||
        (t.flags & TypeFlags.Intersection) != 0 && !isGenericType(t) && CoreUtil.Some<Type>(t.Types(), isValidIndexKeyType);

    internal IndexInfo findIndexInfo(IndexInfo[] indexInfos, Type keyType)
    {
        foreach (var info in indexInfos ?? [])
        {
            if (info.keyType == keyType)
            {
                return info;
            }
        }
        return null;
    }

    internal Symbol getIndexSymbol(Symbol symbol) => getMembersOfSymbol(symbol).Get(AstUtil.InternalSymbolNameIndex);

    internal Signature[] getSignaturesOfSymbol(Symbol symbol)
    {
        if (symbol == null)
        {
            return null;
        }
        List<Signature> result = null;
        var declarations = symbol.Declarations();
        for (var i = 0; i < len(declarations); i++)
        {
            var decl = declarations[i];
            if (!AstUtil.IsFunctionLike(decl))
            {
                continue;
            }
            // Don't include signature if node is the implementation of an overloaded function. A node is considered
            // an implementation node if it has a body and the previous node is of the same kind and immediately
            // precedes the implementation node (i.e. has the same parent and ends where the implementation starts).
            if (i > 0 && decl.Body() != null)
            {
                var previous = declarations[i - 1];
                if (decl.Parent == previous.Parent && decl.Kind == previous.Kind &&
                    (decl.Pos() == previous.End() || (previous.Flags & NodeFlags.Reparsed) != 0))
                {
                    continue;
                }
            }
            // If this is a function or method declaration, get the signature from the @type tag for the sake of optional parameters.
            // Exclude contextually-typed kinds because we already apply the @type tag to the context, plus applying it here to the initializer would suppress checks that the two are compatible.
            var sig = getSignatureOfFullSignatureType(decl);
            if (sig == null)
            {
                sig = getSignatureFromDeclaration(decl);
            }
            (result ??= new()).Add(sig);
        }
        return result?.ToArray();
    }

    internal Signature getSignatureFromDeclaration(Node declaration)
    {
        ref var links = ref signatureLinks.Get(declaration);
        if (links.resolvedSignature != null)
        {
            return links.resolvedSignature;
        }
        List<Symbol> parameters = null;
        SignatureFlags flags = 0;
        Symbol thisParameter = null;
        var minArgumentCount = 0;
        var hasThisParameter = false;
        var iife = AstUtil.GetImmediatelyInvokedFunctionExpression(declaration);
        var isUntypedSignatureInJSFile = iife == null &&
            AstUtil.IsInJSFile(declaration) &&
            (AstUtil.IsFunctionExpression(declaration) || AstUtil.IsArrowFunction(declaration) || AstUtil.IsMethodOrAccessor(declaration) || AstUtil.IsFunctionDeclaration(declaration) || AstUtil.IsConstructorDeclaration(declaration)) &&
            CoreUtil.Every<Node>(declaration.Parameters(), param => param.Type() == null) &&
            getContextualType(declaration, ContextFlags.Signature) == null;
        if (isUntypedSignatureInJSFile)
        {
            flags |= SignatureFlags.IsUntypedSignatureInJSFile;
        }
        var declParameters = declaration.Parameters();
        for (var i = 0; i < len(declParameters); i++)
        {
            var param = declParameters[i];
            var paramSymbol = param.Symbol();
            var typeNode = param.Type();
            // Include parameter symbol instead of property symbol in the signature
            if (paramSymbol != null && (paramSymbol.Flags() & SymbolFlags.Property) != 0 && !AstUtil.IsBindingPattern(param.Name()))
            {
                var resolvedSymbol = resolveName(param, paramSymbol.Name(), SymbolFlags.Value, null /*nameNotFoundMessage*/, false /*isUse*/, false /*excludeGlobals*/);
                paramSymbol = resolvedSymbol;
            }
            if (i == 0 && paramSymbol.Name() == AstUtil.InternalSymbolNameThis)
            {
                hasThisParameter = true;
                thisParameter = param.Symbol();
            }
            else
            {
                (parameters ??= new()).Add(paramSymbol);
            }
            if (typeNode != null && typeNode.Kind == Kind.LiteralType)
            {
                flags |= SignatureFlags.HasLiteralTypes;
            }
            // Record a new minimum argument count if this is not an optional parameter
            var isOptionalParameter = isOptionalDeclaration(param) ||
                param.Initializer() != null ||
                isRestParameter(param) ||
                iife != null && len(parameters) > len(iife.Arguments()) && typeNode == null;
            if (!isOptionalParameter)
            {
                minArgumentCount = len(parameters);
            }
        }
        // If only one accessor includes a this-type annotation, the other behaves as if it had the same type annotation
        if ((AstUtil.IsGetAccessorDeclaration(declaration) || AstUtil.IsSetAccessorDeclaration(declaration)) && hasBindableName(declaration) && (!hasThisParameter || thisParameter == null))
        {
            var otherKind = CoreUtil.IfElse(AstUtil.IsGetAccessorDeclaration(declaration), Kind.SetAccessor, Kind.GetAccessor);
            var other = AstUtil.GetDeclarationOfKind(getSymbolOfDeclaration(declaration), otherKind);
            if (other != null)
            {
                thisParameter = getAnnotatedAccessorThisParameter(other);
            }
        }
        Type classType = null;
        if (AstUtil.IsConstructorDeclaration(declaration))
        {
            classType = getDeclaredTypeOfClassOrInterface(getMergedSymbol(declaration.Parent.Symbol()));
        }
        Type[] typeParameters;
        if (classType != null)
        {
            typeParameters = classType.AsInterfaceType().LocalTypeParameters();
        }
        else
        {
            typeParameters = getTypeParametersFromDeclaration(declaration);
        }
        if (hasRestParameter(declaration))
        {
            flags |= SignatureFlags.HasRestParameter;
        }
        if (AstUtil.IsConstructorTypeNode(declaration) || AstUtil.IsConstructorDeclaration(declaration) || AstUtil.IsConstructSignatureDeclaration(declaration))
        {
            flags |= SignatureFlags.Construct;
        }
        if (AstUtil.IsConstructorTypeNode(declaration) && AstUtil.HasSyntacticModifier(declaration, ModifierFlags.Abstract) || AstUtil.IsConstructorDeclaration(declaration) && AstUtil.HasSyntacticModifier(declaration.Parent, ModifierFlags.Abstract))
        {
            flags |= SignatureFlags.Abstract;
        }
        links.resolvedSignature = newSignature(flags, declaration, typeParameters, thisParameter, parameters?.ToArray(), null /*resolvedReturnType*/, null /*resolvedTypePredicate*/, minArgumentCount);
        return links.resolvedSignature;
    }

    internal Type[] getTypeParametersFromDeclaration(Node declaration)
    {
        var sig = getSignatureOfFullSignatureType(declaration);
        if (sig != null)
        {
            return sig.TypeParameters();
        }
        Type[] result = null;
        foreach (var node in declaration.TypeParameters() ?? [])
        {
            result = CoreUtil.AppendIfUnique(result, getDeclaredTypeOfTypeParameter(node.Symbol()));
        }
        return result;
    }

    internal Symbol getAnnotatedAccessorThisParameter(Node accessor)
    {
        var parameter = getAccessorThisParameter(accessor);
        if (parameter != null)
        {
            return parameter.Symbol();
        }
        return null;
    }

    internal Node getAccessorThisParameter(Node accessor)
    {
        if (len(accessor.Parameters()) == CoreUtil.IfElse(AstUtil.IsGetAccessorDeclaration(accessor), 1, 2))
        {
            return AstUtil.GetThisParameter(accessor);
        }
        return null;
    }

    /**
     * Indicates whether a declaration has an early-bound name or a dynamic name that can be late-bound.
     */
    internal bool hasBindableName(Node node) => !AstUtil.HasDynamicName(node) || hasLateBindableName(node);

    /**
     * Indicates whether a declaration has a late-bindable dynamic name.
     */
    internal bool hasLateBindableName(Node node)
    {
        var name = AstUtil.GetNameOfDeclaration(node);
        return name != null && isLateBindableName(name);
    }

    /**
     * Indicates whether a declaration name is definitely late-bindable.
     * A declaration name is only late-bindable if:
     * - It is a `ComputedPropertyName`.
     * - Its expression is an `Identifier` or either a `PropertyAccessExpression` an
     * `ElementAccessExpression` consisting only of these same three types of nodes.
     * - The type of its expression is a string or numeric literal type, or is a `unique symbol` type.
     */
    internal bool isLateBindableName(Node node)
    {
        if (!isLateBindableAST(node))
        {
            return false;
        }
        if (AstUtil.IsComputedPropertyName(node))
        {
            return isTypeUsableAsPropertyName(checkComputedPropertyName(node));
        }
        return isTypeUsableAsPropertyName(checkExpressionCached(node.AsElementAccessExpression().ArgumentExpression));
    }

    internal bool hasLateBindableIndexSignature(Node node)
    {
        var name = AstUtil.GetNameOfDeclaration(node);
        return name != null && isLateBindableIndexSignature(name);
    }

    internal bool isLateBindableIndexSignature(Node node)
    {
        if (!isLateBindableAST(node))
        {
            return false;
        }
        if (AstUtil.IsComputedPropertyName(node))
        {
            return isTypeUsableAsIndexSignatureDeclaration(checkComputedPropertyName(node));
        }
        return isTypeUsableAsIndexSignatureDeclaration(checkExpressionCached(node.AsElementAccessExpression().ArgumentExpression));
    }

    internal bool isTypeUsableAsIndexSignatureDeclaration(Type t) => isTypeAssignableTo(t, stringNumberSymbolType);
}

public static partial class CheckerUtil
{
    internal static bool isLateBindableAST(Node node)
    {
        Node expr = null;
        if (AstUtil.IsComputedPropertyName(node))
        {
            expr = node.Expression();
        }
        else if (AstUtil.IsElementAccessExpression(node))
        {
            expr = node.AsElementAccessExpression().ArgumentExpression;
        }
        return expr != null && AstUtil.IsEntityNameExpression(expr);
    }
}

public sealed partial class Checker
{
    internal Type getReturnTypeOfSignature(Signature sig)
    {
        if (sig.resolvedReturnType != null)
        {
            return sig.resolvedReturnType;
        }
        if (!pushTypeResolution(sig, TypeSystemPropertyName.ResolvedReturnType))
        {
            return errorType;
        }
        Type t;
        if (sig.target != null)
        {
            t = instantiateType(getReturnTypeOfSignature(sig.target), sig.mapper);
        }
        else if (sig.getComposite() != null)
        {
            t = instantiateType(getUnionOrIntersectionType(CoreUtil.Map<Signature, Type>(sig.getComposite().signatures, getReturnTypeOfSignature), sig.getComposite().isUnion, UnionReduction.Subtype), sig.mapper);
        }
        else
        {
            t = getReturnTypeFromAnnotation(sig.declaration);
            if (t == null)
            {
                if (!AstUtil.NodeIsMissing(sig.declaration.Body()))
                {
                    t = getReturnTypeFromBody(sig.declaration, CheckMode.Normal);
                }
                else
                {
                    t = anyType;
                }
            }
        }
        if ((sig.flags & SignatureFlags.IsInnerCallChain) != 0)
        {
            t = addOptionalTypeMarker(t);
        }
        else if ((sig.flags & SignatureFlags.IsOuterCallChain) != 0)
        {
            t = getOptionalType(t, false /*isProperty*/);
        }
        if (!popTypeResolution())
        {
            if (sig.declaration != null)
            {
                var typeNode = sig.declaration.Type();
                if (typeNode != null)
                {
                    error(typeNode, Diagnostics.Return_type_annotation_circularly_references_itself);
                }
                else if (noImplicitAny)
                {
                    var name = AstUtil.GetNameOfDeclaration(sig.declaration);
                    if (name != null)
                    {
                        error(name, Diagnostics.X_0_implicitly_has_return_type_any_because_it_does_not_have_a_return_type_annotation_and_is_referenced_directly_or_indirectly_in_one_of_its_return_expressions, Scanning.ScannerUtil.DeclarationNameToString(name));
                    }
                    else
                    {
                        error(sig.declaration, Diagnostics.Function_implicitly_has_return_type_any_because_it_does_not_have_a_return_type_annotation_and_is_referenced_directly_or_indirectly_in_one_of_its_return_expressions);
                    }
                }
            }
            t = anyType;
        }
        if (sig.resolvedReturnType == null)
        {
            sig.resolvedReturnType = t;
        }
        return sig.resolvedReturnType;
    }

    internal Type getNonCircularReturnTypeOfSignature(Signature sig)
    {
        if (isResolvingReturnTypeOfSignature(sig))
        {
            return anyType;
        }
        return getReturnTypeOfSignature(sig);
    }

    internal Type getReturnTypeFromAnnotation(Node declaration)
    {
        if (AstUtil.IsConstructorDeclaration(declaration))
        {
            return getDeclaredTypeOfClassOrInterface(getMergedSymbol(declaration.Parent.Symbol()));
        }
        var returnType = declaration.Type();
        if (returnType != null)
        {
            return getTypeFromTypeNode(returnType);
        }
        if (AstUtil.IsGetAccessorDeclaration(declaration) && hasBindableName(declaration))
        {
            return getAnnotatedAccessorType(AstUtil.GetDeclarationOfKind(getSymbolOfDeclaration(declaration), Kind.SetAccessor));
        }
        return getReturnTypeOfFullSignature(declaration);
    }

    internal Signature getSignatureOfFullSignatureType(Node node)
    {
        if (AstUtil.IsInJSFile(node) && (AstUtil.IsFunctionDeclaration(node) || AstUtil.IsMethodDeclaration(node) || AstUtil.IsFunctionExpressionOrArrowFunction(node)) && node.FunctionLikeData().FullSignature != null)
        {
            return getSingleCallSignature(getTypeFromTypeNode(node.FunctionLikeData().FullSignature));
        }
        return null;
    }

    internal Type getParameterTypeOfFullSignature(Node node, Node parameter)
    {
        var signature = getSignatureOfFullSignatureType(node);
        if (signature != null)
        {
            var pos = CoreUtil.Index<Node>(node.Parameters(), parameter);
            if (parameter.AsParameterDeclaration().DotDotDotToken != null)
            {
                return getRestTypeAtPosition(signature, pos, false /*readonly*/);
            }
            else
            {
                return getTypeAtPosition(signature, pos);
            }
        }
        return null;
    }

    internal Type getReturnTypeOfFullSignature(Node node)
    {
        var signature = getSignatureOfFullSignatureType(node);
        if (signature != null)
        {
            return getReturnTypeOfSignature(signature);
        }
        return null;
    }

    internal Type getAnnotatedAccessorType(Node accessor)
    {
        var node = getAnnotatedAccessorTypeNode(accessor);
        if (node != null)
        {
            return getTypeFromTypeNode(node);
        }
        return null;
    }

    internal Node getAnnotatedAccessorTypeNode(Node accessor)
    {
        if (accessor != null)
        {
            switch (accessor.Kind)
            {
                case Kind.GetAccessor:
                case Kind.PropertyDeclaration:
                    return accessor.Type();
                case Kind.SetAccessor:
                    return getEffectiveSetAccessorTypeAnnotationNode(accessor);
            }
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static Node getEffectiveSetAccessorTypeAnnotationNode(Node node)
    {
        var param = GetSetAccessorValueParameter(node);
        if (param != null)
        {
            return param.Type();
        }
        return null;
    }
}

public sealed partial class Checker
{
    internal Type getReturnTypeFromBody(Node fn, CheckMode checkMode)
    {
        var body = fn.Body();
        if (body == null)
        {
            return errorType;
        }
        var functionFlags = AstUtil.GetFunctionFlags(fn);
        var isAsync = (functionFlags & FunctionFlags.Async) != 0;
        var isGenerator = (functionFlags & FunctionFlags.Generator) != 0;
        Type returnType = null;
        Type yieldType = null;
        Type nextType = null;
        Type fallbackReturnType = voidType;
        if (!AstUtil.IsBlock(body))
        {
            returnType = checkExpressionCachedEx(body, checkMode & ~CheckMode.SkipGenericFunctions);
            if (isConstContext(body))
            {
                returnType = getRegularTypeOfLiteralType(returnType);
            }
            if (isAsync)
            {
                // From within an async function you can return either a non-promise value or a promise. Any
                // Promise/A+ compatible implementation will always assimilate any foreign promise, so the
                // return type of the body should be unwrapped to its awaited type, which we will wrap in
                // the native Promise<T> type later in this function.
                returnType = unwrapAwaitedType(checkAwaitedType(returnType, false /*withAlias*/, fn /*errorNode*/, Diagnostics.The_return_type_of_an_async_function_must_either_be_a_valid_promise_or_must_not_contain_a_callable_then_member));
            }
        }
        else if (isGenerator)
        {
            var (returnTypes, isNeverReturning) = checkAndAggregateReturnExpressionTypes(fn, checkMode);
            if (isNeverReturning)
            {
                fallbackReturnType = neverType;
            }
            else if (len(returnTypes) != 0)
            {
                returnType = getUnionTypeEx(returnTypes, UnionReduction.Subtype, null, null);
            }
            var (yieldTypes, nextTypes) = checkAndAggregateYieldOperandTypes(fn, checkMode);
            if (len(yieldTypes) != 0)
            {
                yieldType = getUnionTypeEx(yieldTypes, UnionReduction.Subtype, null, null);
            }
            if (len(nextTypes) != 0)
            {
                nextType = getIntersectionType(nextTypes);
            }
        }
        else
        {
            var (types, isNeverReturning) = checkAndAggregateReturnExpressionTypes(fn, checkMode);
            if (isNeverReturning)
            {
                // For an async function, the return type will not be never, but rather a Promise for never.
                if ((functionFlags & FunctionFlags.Async) != 0)
                {
                    return createPromiseReturnType(fn, neverType);
                }
                // Normal function
                return neverType;
            }
            if (len(types) == 0)
            {
                // For an async function, the return type will not be void/undefined, but rather a Promise for void/undefined.
                var contextualReturnType = getContextualReturnType(fn, ContextFlags.None);
                Type voidOrUndefinedType;
                if (contextualReturnType != null && someType(CoreUtil.OrElse(unwrapReturnType(contextualReturnType, functionFlags), voidType), t => (t.flags & TypeFlags.Undefined) != 0))
                {
                    voidOrUndefinedType = undefinedType;
                }
                else
                {
                    voidOrUndefinedType = voidType;
                }
                if ((functionFlags & FunctionFlags.Async) != 0)
                {
                    return createPromiseReturnType(fn, voidOrUndefinedType);
                }
                // Normal function
                return voidOrUndefinedType;
            }
            // Return a union of the return expression types.
            returnType = getUnionTypeEx(types, UnionReduction.Subtype, null, null);
        }
        if (returnType != null || yieldType != null || nextType != null)
        {
            if (yieldType != null)
            {
                reportErrorsFromWidening(fn, yieldType, WideningKind.GeneratorYield);
            }
            if (returnType != null)
            {
                reportErrorsFromWidening(fn, returnType, WideningKind.FunctionReturn);
            }
            if (nextType != null)
            {
                reportErrorsFromWidening(fn, nextType, WideningKind.GeneratorNext);
            }
            if (returnType != null && isUnitType(returnType) || yieldType != null && isUnitType(yieldType) || nextType != null && isUnitType(nextType))
            {
                var contextualSignature = getContextualSignatureForFunctionLikeDeclaration(fn);
                Type contextualType = null;
                if (contextualSignature == null)
                {
                    // No contextual type
                }
                else if (contextualSignature == getSignatureFromDeclaration(fn))
                {
                    if (!isGenerator)
                    {
                        contextualType = returnType;
                    }
                }
                else
                {
                    contextualType = instantiateContextualType(getReturnTypeOfSignature(contextualSignature), fn, ContextFlags.None);
                }
                if (isGenerator)
                {
                    yieldType = getWidenedLiteralLikeTypeForContextualIterationTypeIfNeeded(yieldType, contextualType, IterationTypeKind.Yield, isAsync);
                    returnType = getWidenedLiteralLikeTypeForContextualIterationTypeIfNeeded(returnType, contextualType, IterationTypeKind.Return, isAsync);
                    nextType = getWidenedLiteralLikeTypeForContextualIterationTypeIfNeeded(nextType, contextualType, IterationTypeKind.Next, isAsync);
                }
                else
                {
                    returnType = getWidenedLiteralLikeTypeForContextualReturnTypeIfNeeded(returnType, contextualType, isAsync);
                }
            }
            if (yieldType != null)
            {
                yieldType = getWidenedType(yieldType);
            }
            if (returnType != null)
            {
                returnType = getWidenedType(returnType);
            }
            if (nextType != null)
            {
                nextType = getWidenedType(nextType);
            }
        }
        if (returnType == null)
        {
            returnType = fallbackReturnType;
        }
        if (isGenerator)
        {
            if (yieldType == null)
            {
                yieldType = neverType;
            }
            if (nextType == null)
            {
                nextType = getContextualIterationType(IterationTypeKind.Next, fn);
                if (nextType == null)
                {
                    nextType = unknownType;
                }
            }
            return createGeneratorType(yieldType, returnType, nextType, isAsync);
        }
        // From within an async function you can return either a non-promise value or a promise. Any
        // Promise/A+ compatible implementation will always assimilate any foreign promise, so the
        // return type of the body is awaited type of the body, wrapped in a native Promise<T> type.
        if (isAsync)
        {
            return createPromiseType(returnType);
        }
        return returnType;
    }

    // Returns the aggregated list of return types, plus a bool indicating a never-returning function.
    internal (Type[], bool) checkAndAggregateReturnExpressionTypes(Node fn, CheckMode checkMode)
    {
        var functionFlags = AstUtil.GetFunctionFlags(fn);
        Type[] aggregatedTypes = null;
        var hasReturnWithNoExpression = functionHasImplicitReturn(fn);
        var hasReturnOfTypeNever = false;
        AstUtil.ForEachReturnStatement(fn.Body(), returnStatement =>
        {
            var expr = returnStatement.Expression();
            if (expr == null)
            {
                hasReturnWithNoExpression = true;
                return false;
            }
            expr = AstUtil.SkipParentheses(expr);
            // Bare calls to this same function don't contribute to inference
            // and `return await` is also safe to unwrap here
            if ((functionFlags & FunctionFlags.Async) != 0 && AstUtil.IsAwaitExpression(expr))
            {
                expr = AstUtil.SkipParentheses(expr.Expression());
            }
            if (AstUtil.IsCallExpression(expr) && AstUtil.IsIdentifier(expr.Expression()) && checkExpressionCached(expr.Expression()).symbol == getMergedSymbol(fn.Symbol()) &&
                (!AstUtil.IsFunctionExpressionOrArrowFunction(fn.Symbol().ValueDeclaration()) || isConstantReference(expr.Expression())))
            {
                hasReturnOfTypeNever = true;
                return false;
            }
            var t = checkExpressionCachedEx(expr, checkMode & ~CheckMode.SkipGenericFunctions);
            if ((functionFlags & FunctionFlags.Async) != 0)
            {
                // From within an async function you can return either a non-promise value or a promise. Any
                // Promise/A+ compatible implementation will always assimilate any foreign promise, so the
                // return type of the body should be unwrapped to its awaited type, which should be wrapped in
                // the native Promise<T> type by the caller.
                t = unwrapAwaitedType(checkAwaitedType(t, false /*withAlias*/, fn, Diagnostics.The_return_type_of_an_async_function_must_either_be_a_valid_promise_or_must_not_contain_a_callable_then_member));
            }
            if ((t.flags & TypeFlags.Never) != 0)
            {
                hasReturnOfTypeNever = true;
            }
            if (isConstContext(expr))
            {
                t = getRegularTypeOfLiteralType(t);
            }
            aggregatedTypes = CoreUtil.AppendIfUnique(aggregatedTypes, t);
            return false;
        });
        if (len(aggregatedTypes) == 0 && !hasReturnWithNoExpression && (hasReturnOfTypeNever || mayReturnNever(fn)))
        {
            return (null, true);
        }
        if (strictNullChecks && len(aggregatedTypes) != 0 && hasReturnWithNoExpression)
        {
            aggregatedTypes = CoreUtil.AppendIfUnique(aggregatedTypes, undefinedType);
        }
        return (aggregatedTypes, false);
    }

    internal bool functionHasImplicitReturn(Node fn)
    {
        var endFlowNode = fn.BodyData().EndFlowNode;
        return endFlowNode != null && isReachableFlowNode(endFlowNode);
    }
}

public static partial class CheckerUtil
{
    internal static bool mayReturnNever(Node fn)
    {
        switch (fn.Kind)
        {
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
                return true;
            case Kind.MethodDeclaration:
                return AstUtil.IsObjectLiteralExpression(fn.Parent);
        }
        return false;
    }
}

public sealed partial class Checker
{
    internal (Type[] yieldTypes, Type[] nextTypes) checkAndAggregateYieldOperandTypes(Node fn, CheckMode checkMode)
    {
        Type[] yieldTypes = null;
        Type[] nextTypes = null;
        var isAsync = (AstUtil.GetFunctionFlags(fn) & FunctionFlags.Async) != 0;
        forEachYieldExpression(fn.Body(), yieldExpr =>
        {
            var yieldExprType = undefinedWideningType;
            if (yieldExpr.Expression() != null)
            {
                yieldExprType = checkExpressionEx(yieldExpr.Expression(), checkMode & ~CheckMode.SkipGenericFunctions);
            }
            if (yieldExpr.Expression() != null && isConstContext(yieldExpr.Expression()))
            {
                yieldExprType = getRegularTypeOfLiteralType(yieldExprType);
            }
            var yieldedType = getYieldedTypeOfYieldExpression(yieldExpr, yieldExprType, anyType, isAsync);
            if (yieldedType != null)
            {
                yieldTypes = CoreUtil.AppendIfUnique(yieldTypes, yieldedType);
            }
            Type nextType;
            if (yieldExpr.AsYieldExpression().AsteriskToken != null)
            {
                var iterationTypes = getIterationTypesOfIterable(yieldExprType, CoreUtil.IfElse(isAsync, IterationUse.AsyncYieldStar, IterationUse.YieldStar), yieldExpr.Expression());
                nextType = iterationTypes.nextType;
            }
            else
            {
                nextType = getContextualType(yieldExpr, ContextFlags.None);
            }
            if (nextType != null)
            {
                nextTypes = CoreUtil.AppendIfUnique(nextTypes, nextType);
            }
            return false;
        });
        return (yieldTypes, nextTypes);
    }
}

public sealed partial class Checker
{
    internal Type createPromiseType(Type promisedType)
    {
        // creates a `Promise<T>` type where `T` is the promisedType argument
        var globalPromiseType = getGlobalPromiseTypeChecked();
        if (globalPromiseType != emptyGenericType)
        {
            // if the promised type is itself a promise, get the underlying type; otherwise, fallback to the promised type
            // Unwrap an `Awaited<T>` to `T` to improve inference.
            promisedType = CoreUtil.OrElse(getAwaitedTypeNoAlias(unwrapAwaitedType(promisedType)), unknownType);
            return createTypeReference(globalPromiseType, [promisedType]);
        }
        return unknownType;
    }

    internal Type createPromiseLikeType(Type promisedType)
    {
        // creates a `PromiseLike<T>` type where `T` is the promisedType argument
        var globalPromiseLikeType = getGlobalPromiseLikeType();
        if (globalPromiseLikeType != emptyGenericType)
        {
            // if the promised type is itself a promise, get the underlying type; otherwise, fallback to the promised type
            // Unwrap an `Awaited<T>` to `T` to improve inference.
            promisedType = CoreUtil.OrElse(getAwaitedTypeNoAlias(unwrapAwaitedType(promisedType)), unknownType);
            return createTypeReference(globalPromiseLikeType, [promisedType]);
        }
        return unknownType;
    }

    internal Type createPromiseReturnType(Node fn, Type promisedType)
    {
        var promiseType = createPromiseType(promisedType);
        if (promiseType == unknownType)
        {
            error(fn, CoreUtil.IfElse(AstUtil.IsImportCall(fn),
                Diagnostics.A_dynamic_import_call_returns_a_Promise_Make_sure_you_have_a_declaration_for_Promise_or_include_ES2015_in_your_lib_option,
                Diagnostics.An_async_function_or_method_must_return_a_Promise_Make_sure_you_have_a_declaration_for_Promise_or_include_ES2015_in_your_lib_option));
            return errorType;
        }
        if (getGlobalPromiseConstructorSymbol() == null)
        {
            error(fn, CoreUtil.IfElse(AstUtil.IsImportCall(fn),
                Diagnostics.A_dynamic_import_call_in_ES5_requires_the_Promise_constructor_Make_sure_you_have_a_declaration_for_the_Promise_constructor_or_include_ES2015_in_your_lib_option,
                Diagnostics.An_async_function_or_method_in_ES5_requires_the_Promise_constructor_Make_sure_you_have_a_declaration_for_the_Promise_constructor_or_include_ES2015_in_your_lib_option));
        }
        return promiseType;
    }

    internal Type unwrapReturnType(Type returnType, FunctionFlags functionFlags)
    {
        var isGenerator = (functionFlags & FunctionFlags.Generator) != 0;
        var isAsync = (functionFlags & FunctionFlags.Async) != 0;
        if (isGenerator)
        {
            var returnIterationType = getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Return, returnType, isAsync);
            if (returnIterationType == null)
            {
                return errorType;
            }
            if (isAsync)
            {
                return getAwaitedTypeNoAlias(unwrapAwaitedType(returnIterationType));
            }
            return returnIterationType;
        }
        if (isAsync)
        {
            return CoreUtil.OrElse(getAwaitedTypeNoAlias(returnType), errorType);
        }
        return returnType;
    }

    internal Type getWidenedLiteralLikeTypeForContextualReturnTypeIfNeeded(Type t, Type contextualSignatureReturnType, bool isAsync)
    {
        if (t != null && isUnitType(t))
        {
            Type contextualType = null;
            if (contextualSignatureReturnType == null)
            {
                // No contextual type
            }
            else if (isAsync)
            {
                contextualType = GetPromisedTypeOfPromise(contextualSignatureReturnType);
            }
            else
            {
                contextualType = contextualSignatureReturnType;
            }
            t = getWidenedLiteralLikeTypeForContextualType(t, contextualType);
        }
        return t;
    }

    internal Type getWidenedLiteralLikeTypeForContextualIterationTypeIfNeeded(Type t, Type contextualSignatureReturnType, IterationTypeKind kind, bool isAsyncGenerator)
    {
        if (t != null && isUnitType(t))
        {
            Type contextualType = null;
            if (contextualSignatureReturnType != null)
            {
                contextualType = getIterationTypeOfGeneratorFunctionReturnType(kind, contextualSignatureReturnType, isAsyncGenerator);
            }
            t = getWidenedLiteralLikeTypeForContextualType(t, contextualType);
        }
        return t;
    }

    internal Type createGeneratorType(Type yieldType, Type returnType, Type nextType, bool isAsyncGenerator)
    {
        var resolver = CoreUtil.IfElse(isAsyncGenerator, asyncIterationTypesResolver, syncIterationTypesResolver);
        var globalGeneratorType = resolver.getGlobalGeneratorType();
        yieldType = CoreUtil.OrElse(resolver.resolveIterationType(yieldType, null /*errorNode*/), unknownType);
        returnType = CoreUtil.OrElse(resolver.resolveIterationType(returnType, null /*errorNode*/), unknownType);
        if (globalGeneratorType == emptyGenericType)
        {
            // Fall back to the global IterableIterator type.
            var globalIterableIteratorType = resolver.getGlobalIterableIteratorType();
            if (globalIterableIteratorType != emptyGenericType)
            {
                return createTypeFromGenericGlobalType(globalIterableIteratorType, [yieldType, returnType, nextType]);
            }
            // The global Generator type doesn't exist, so report an error
            resolver.getGlobalIterableIteratorTypeChecked();
            return emptyObjectType;
        }
        return createTypeFromGenericGlobalType(globalGeneratorType, [yieldType, returnType, nextType]);
    }

    internal void reportErrorsFromWidening(Node declaration, Type t, WideningKind wideningKind)
    {
        if (noImplicitAny && (t.objectFlags & ObjectFlags.ContainsWideningType) != 0)
        {
            if (wideningKind == WideningKind.Normal || AstUtil.IsFunctionLikeDeclaration(declaration) && shouldReportErrorsFromWideningWithContextualSignature(declaration, wideningKind))
            {
                // Report implicit any error within type if possible, otherwise report error on declaration
                if (!reportWideningErrorsInType(t))
                {
                    reportImplicitAny(declaration, t, wideningKind);
                }
            }
        }
    }

    internal bool shouldReportErrorsFromWideningWithContextualSignature(Node declaration, WideningKind wideningKind)
    {
        var signature = getContextualSignatureForFunctionLikeDeclaration(declaration);
        if (signature == null)
        {
            return true;
        }
        var returnType = getReturnTypeOfSignature(signature);
        var flags = AstUtil.GetFunctionFlags(declaration);
        switch (wideningKind)
        {
            case WideningKind.FunctionReturn:
                if ((flags & FunctionFlags.Generator) != 0)
                {
                    returnType = CoreUtil.OrElse(getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Return, returnType, (flags & FunctionFlags.Async) != 0), returnType);
                }
                else if ((flags & FunctionFlags.Async) != 0)
                {
                    returnType = CoreUtil.OrElse(getAwaitedTypeNoAlias(returnType), returnType);
                }
                return isGenericType(returnType);
            case WideningKind.GeneratorYield:
            {
                var yieldType = getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Yield, returnType, (flags & FunctionFlags.Async) != 0);
                return yieldType != null && isGenericType(yieldType);
            }
            case WideningKind.GeneratorNext:
            {
                var nextType = getIterationTypeOfGeneratorFunctionReturnType(IterationTypeKind.Next, returnType, (flags & FunctionFlags.Async) != 0);
                return nextType != null && isGenericType(nextType);
            }
        }
        return false;
    }

    // Reports implicit any errors that occur as a result of widening 'null' and 'undefined'
    // to 'any'. A call to reportWideningErrorsInType is normally accompanied by a call to
    // getWidenedType. But in some cases getWidenedType is called without reporting errors
    // (type argument inference is an example).
    //
    // The return value indicates whether an error was in fact reported. The particular circumstances
    // are on a best effort basis. Currently, if the null or undefined that causes widening is inside
    // an object literal property (arbitrarily deeply), this function reports an error. If no error is
    // reported, reportImplicitAnyError is a suitable fallback to report a general error.
    internal bool reportWideningErrorsInType(Type t)
    {
        var errorReported = false;
        if ((t.objectFlags & ObjectFlags.ContainsWideningType) != 0)
        {
            if ((t.flags & TypeFlags.Union) != 0)
            {
                if (CoreUtil.Some<Type>(t.Types(), isEmptyObjectType))
                {
                    errorReported = true;
                }
                else
                {
                    foreach (var s in t.Types() ?? [])
                    {
                        errorReported = errorReported || reportWideningErrorsInType(s);
                    }
                }
            }
            else if (isArrayOrTupleType(t))
            {
                foreach (var s in getTypeArguments(t) ?? [])
                {
                    errorReported = errorReported || reportWideningErrorsInType(s);
                }
            }
            else if (isObjectLiteralType(t))
            {
                foreach (var p in getPropertiesOfObjectType(t) ?? [])
                {
                    var s = getTypeOfSymbol(p);
                    if ((s.objectFlags & ObjectFlags.ContainsWideningType) != 0)
                    {
                        errorReported = reportWideningErrorsInType(s);
                        if (!errorReported)
                        {
                            // we need to account for property types coming from object literal type normalization in unions
                            var valueDeclaration = CoreUtil.Find<Node>(p.Declarations(), d =>
                            {
                                var valueDeclaration = d.Symbol().ValueDeclaration();
                                return valueDeclaration != null && valueDeclaration.Parent == t.symbol.ValueDeclaration();
                            });
                            if (valueDeclaration != null)
                            {
                                error(valueDeclaration, Diagnostics.Object_literal_s_property_0_implicitly_has_an_1_type, symbolToString(p), TypeToString(getWidenedType(s)));
                                errorReported = true;
                            }
                        }
                    }
                }
            }
        }
        return errorReported;
    }

    internal TypePredicate getTypePredicateFromBody(Node fn)
    {
        switch (fn.Kind)
        {
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                return null;
        }
        var functionFlags = AstUtil.GetFunctionFlags(fn);
        if (functionFlags != FunctionFlags.Normal)
        {
            return null;
        }
        // Only attempt to infer a type predicate if there's exactly one return.
        Node singleReturn = null;
        var body = fn.Body();
        if (body != null && !AstUtil.IsBlock(body))
        {
            // arrow function
            singleReturn = body;
        }
        else
        {
            var bailedEarly = AstUtil.ForEachReturnStatement(body, returnStatement =>
            {
                if (singleReturn != null || returnStatement.Expression() == null)
                {
                    return true;
                }
                singleReturn = returnStatement.Expression();
                return false;
            });
            if (bailedEarly || singleReturn == null || functionHasImplicitReturn(fn))
            {
                return null;
            }
        }
        return checkIfExpressionRefinesAnyParameter(fn, singleReturn);
    }

    internal TypePredicate checkIfExpressionRefinesAnyParameter(Node fn, Node expr)
    {
        expr = AstUtil.SkipParentheses(expr);
        var returnType = checkExpressionCached(expr);
        if ((returnType.flags & TypeFlags.Boolean) == 0)
        {
            return null;
        }
        var parameters = fn.Parameters();
        for (var i = 0; i < len(parameters); i++)
        {
            var param = parameters[i];
            var initType = getTypeOfSymbol(param.Symbol());
            if (initType == null || (initType.flags & TypeFlags.Boolean) != 0 || !AstUtil.IsIdentifier(param.Name()) || isSymbolAssigned(param.Symbol()) || isRestParameter(param))
            {
                // Refining "x: boolean" to "x is true" or "x is false" isn't useful.
                continue;
            }
            var trueType = checkIfExpressionRefinesParameter(fn, expr, param, initType);
            if (trueType != null)
            {
                return newTypePredicate(TypePredicateKind.Identifier, param.Name().Text(), i, trueType);
            }
        }
        return null;
    }

    internal Type checkIfExpressionRefinesParameter(Node fn, Node expr, Node param, Type initType)
    {
        var antecedent = getFlowNodeOfNode(expr);
        if (antecedent == null && AstUtil.IsReturnStatement(expr.Parent))
        {
            antecedent = getFlowNodeOfNode(expr.Parent);
        }
        if (antecedent == null)
        {
            antecedent = new FlowNode { Flags = FlowFlags.Start };
        }
        var trueCondition = new FlowNode { Flags = FlowFlags.TrueCondition, Node = expr, Antecedent = antecedent };
        var trueType = getFlowTypeOfReferenceEx(param.Name(), initType, initType, fn, trueCondition);
        if (trueType == initType)
        {
            return null;
        }
        // "x is T" means that x is T if and only if it returns true. If it returns false then x is not T.
        // This means that if the function is called with an argument of type trueType, there can't be anything left in the `else` branch. It must reduce to `never`.
        var falseCondition = new FlowNode { Flags = FlowFlags.FalseCondition, Node = expr, Antecedent = antecedent };
        var falseSubtype = getReducedType(getFlowTypeOfReferenceEx(param.Name(), initType, trueType, fn, falseCondition));
        if ((falseSubtype.flags & TypeFlags.Never) != 0)
        {
            return trueType;
        }
        return null;
    }

    internal Type addOptionalTypeMarker(Type t)
    {
        if (strictNullChecks)
        {
            return getUnionType([t, optionalType]);
        }
        return t;
    }

    internal Signature instantiateSignature(Signature sig, TypeMapper m) =>
        instantiateSignatureEx(sig, m, m == permissiveMapper /*eraseTypeParameters*/);

    internal Signature instantiateSignatureEx(Signature sig, TypeMapper m, bool eraseTypeParameters)
    {
        Type[] freshTypeParameters = null;
        if (len(sig.TypeParameters()) != 0 && !eraseTypeParameters)
        {
            // First create a fresh set of type parameters, then include a mapping from the old to the
            // new type parameters in the mapper function. Finally store this mapper in the new type
            // parameters such that we can use it when instantiating constraints.
            freshTypeParameters = CoreUtil.Map<Type, Type>(sig.TypeParameters(), cloneTypeParameter);
            m = combineTypeMappers(newTypeMapper(sig.TypeParameters(), freshTypeParameters), m);
            foreach (var tp in freshTypeParameters)
            {
                tp.AsTypeParameter().mapper = m;
            }
        }
        // Don't compute resolvedReturnType and resolvedTypePredicate now,
        // because using `mapper` now could trigger inferences to become fixed. (See `createInferenceContext`.)
        // See GH#17600.
        var result = newSignature(sig.flags & SignatureFlags.PropagatingFlags, sig.declaration, freshTypeParameters,
            instantiateSymbol(sig.ThisParameter(), m), instantiateSymbols(sig.parameters, m),
            null /*resolvedReturnType*/, null /*resolvedTypePredicate*/, sig.minArgumentCount);
        result.target = sig;
        result.mapper = m;
        return result;
    }

    internal IndexInfo instantiateIndexInfo(IndexInfo info, TypeMapper m)
    {
        var newValueType = instantiateType(info.valueType, m);
        if (newValueType == info.valueType)
        {
            return info;
        }
        return newIndexInfo(info.keyType, newValueType, info.isReadonly, info.declaration, info.components);
    }

    internal void resolveAnonymousTypeMembers(Type t)
    {
        var d = t.AsObjectType();
        if (d.target != null)
        {
            setStructuredTypeMembers(t, null, null, null, null);
            var instantiatedMembers = createInstantiatedSymbolTable(getPropertiesOfObjectType(d.target), d.mapper);
            var instantiatedCallSignatures = instantiateSignatures(getSignaturesOfType(d.target, SignatureKind.Call), d.mapper);
            var instantiatedConstructSignatures = instantiateSignatures(getSignaturesOfType(d.target, SignatureKind.Construct), d.mapper);
            var instantiatedIndexInfos = instantiateIndexInfos(getIndexInfosOfType(d.target), d.mapper);
            setStructuredTypeMembers(t, instantiatedMembers, instantiatedCallSignatures, instantiatedConstructSignatures, instantiatedIndexInfos);
            return;
        }
        var symbol = getMergedSymbol(t.symbol);
        if ((symbol.Flags() & SymbolFlags.TypeLiteral) != 0)
        {
            setStructuredTypeMembers(t, null, null, null, null);
            var literalMembers = getMembersOfSymbol(symbol);
            var literalCallSignatures = getSignaturesOfSymbol(literalMembers.Get(AstUtil.InternalSymbolNameCall));
            var literalConstructSignatures = getSignaturesOfSymbol(literalMembers.Get(AstUtil.InternalSymbolNameNew));
            var literalIndexInfos = getIndexInfosOfSymbol(symbol);
            setStructuredTypeMembers(t, literalMembers, literalCallSignatures, literalConstructSignatures, literalIndexInfos);
            return;
        }
        // Combinations of function, class, enum and module
        var members = getExportsOfSymbol(symbol);
        if (symbol == globalThisSymbol)
        {
            var varsOnly = AstUtil.NewSymbolTable();
            foreach (var (_, p) in members.All())
            {
                if ((p.Flags() & SymbolFlags.BlockScoped) == 0 && !((p.Flags() & SymbolFlags.ValueModule) != 0 && len(p.Declarations()) != 0 && CoreUtil.Every<Node>(p.Declarations(), AstUtil.IsAmbientModule)))
                {
                    varsOnly.Set(p.Name(), p);
                }
            }
            members = varsOnly;
        }
        IndexInfo baseConstructorIndexInfo = null;
        if ((symbol.Flags() & SymbolFlags.Class) != 0)
        {
            var classType = getDeclaredTypeOfClassOrInterface(symbol);
            var baseConstructorType = getBaseConstructorTypeOfClass(classType);
            if ((baseConstructorType.flags & (TypeFlags.Object | TypeFlags.Intersection | TypeFlags.TypeVariable)) != 0)
            {
                // Base static members are usually all shadowed (e.g. 'prototype'), in which case
                // the exports table can be used as is.
                var baseProps = getPropertiesOfType(baseConstructorType);
                var current = members;
                var i = CoreUtil.FindIndex<Symbol>(baseProps, @base => isInheritedMember(current, @base));
                if (i >= 0)
                {
                    members = members.Clone();
                    addInheritedMembers(members, baseProps.AsSpan(i).ToArray());
                }
            }
            else if (baseConstructorType == anyType)
            {
                baseConstructorIndexInfo = anyBaseTypeIndexInfo;
            }
        }
        setStructuredTypeMembers(t, members, null, null, null);
        IndexInfo[] indexInfos = null;
        var indexSymbol = members.Get(AstUtil.InternalSymbolNameIndex);
        if (indexSymbol != null)
        {
            List<Symbol> values = null; // Go: slices.Collect (nil when empty)
            foreach (var (_, member) in members.All())
            {
                (values ??= new()).Add(member);
            }
            indexInfos = getIndexInfosOfIndexSymbol(indexSymbol, values?.ToArray());
        }
        else
        {
            if (baseConstructorIndexInfo != null)
            {
                indexInfos = [.. indexInfos ?? [], baseConstructorIndexInfo];
            }
            if ((symbol.Flags() & SymbolFlags.Enum) != 0 && ((getDeclaredTypeOfSymbol(symbol).flags & TypeFlags.Enum) != 0 || CoreUtil.Some<Symbol>(d.getProperties(), prop =>
                (getTypeOfSymbol(prop).flags & TypeFlags.NumberLike) != 0)))
            {
                indexInfos = [.. indexInfos ?? [], enumNumberIndexInfo];
            }
        }
        if (len(indexInfos) != 0)
        {
            d.ensureExtra().indexInfos = indexInfos;
        }
        // We resolve the members before computing the signatures because a signature may use
        // typeof with a qualified name expression that circularly references the type we are
        // in the process of resolving (see issue #6072). The temporarily empty signature list
        // will never be observed because a qualified name can't reference signatures.
        if ((symbol.Flags() & (SymbolFlags.Function | SymbolFlags.Method)) != 0)
        {
            var signatures = getSignaturesOfSymbol(symbol);
            if (len(signatures) != 0)
            {
                var extra = d.ensureExtra();
                extra.signatures = signatures;
                extra.callSignatureCount = signatures.Length;
            }
        }
        // And likewise for construct signatures for classes
        if ((symbol.Flags() & SymbolFlags.Class) != 0)
        {
            var classType = getDeclaredTypeOfClassOrInterface(symbol);
            var constructSignatures = getSignaturesOfSymbol(symbol.Members().Get(AstUtil.InternalSymbolNameConstructor));
            if (len(constructSignatures) == 0)
            {
                constructSignatures = getDefaultConstructSignatures(classType);
            }
            if (len(constructSignatures) != 0)
            {
                var extra = d.ensureExtra();
                extra.signatures = [.. extra.signatures ?? [], .. constructSignatures];
            }
        }
    }

    internal SymbolTable createInstantiatedSymbolTable(Symbol[] symbols, TypeMapper m)
    {
        if (len(symbols) == 0)
        {
            return null;
        }
        var result = AstUtil.NewSymbolTableWithCapacity(symbols.Length);
        foreach (var symbol in symbols)
        {
            result.Set(symbol.Name(), instantiateSymbol(symbol, m));
        }
        return result;
    }

    internal Symbol instantiateSymbol(Symbol symbol, TypeMapper m)
    {
        if (symbol == null || m == null)
        {
            return symbol;
        }
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (m.MapsThisOnly() && isThisless(symbol))
        {
            return symbol;
        }
        // If the type of the symbol is already resolved, and if that type could not possibly
        // be affected by instantiation, simply return the symbol itself.
        if (links.resolvedType != null && !couldContainTypeVariables(links.resolvedType))
        {
            if ((symbol.Flags() & SymbolFlags.SetAccessor) == 0)
            {
                return symbol;
            }
            // If we're a setter, check writeType.
            if (links.getWriteType() != null && !couldContainTypeVariables(links.getWriteType()))
            {
                return symbol;
            }
        }
        if ((symbol.CheckFlags() & CheckFlags.Instantiated) != 0)
        {
            // If symbol being instantiated is itself a instantiation, fetch the original target and combine the
            // type mappers. This ensures that original type identities are properly preserved and that aliases
            // always reference a non-aliases.
            symbol = links.target;
            m = combineTypeMappers(links.mapper, m);
        }
        // Create a new transient symbol that shares the underlying data with the original symbol.
        var result = newSharedDataSymbol(symbol);
        result.SetCheckFlags(CheckFlags.Instantiated | symbol.CheckFlags() & (CheckFlags.Readonly | CheckFlags.Late | CheckFlags.OptionalParameter | CheckFlags.RestParameter));
        ref var resultLinks = ref valueSymbolLinks.Get(result);
        resultLinks.target = symbol;
        resultLinks.mapper = m;
        resultLinks.setNameType(this, links.getNameType());
        return result;
    }
}

public static partial class CheckerUtil
{
    // Returns true if the parameter or class/interface member given by the symbol is free of "this" references. The
    // function may return false for symbols that are actually free of "this" references because it is not
    // feasible to perform a complete analysis in all cases. In particular, property members with types
    // inferred from their initializers and function members with inferred return types are conservatively
    // assumed not to be free of "this" references.
    internal static bool isThisless(Symbol symbol)
    {
        if (len(symbol.Declarations()) == 1)
        {
            var declaration = symbol.Declarations()[0];
            if (declaration != null)
            {
                switch (declaration.Kind)
                {
                    case Kind.Parameter:
                        return isThislessVariableLikeDeclaration(declaration);
                    case Kind.PropertyDeclaration:
                    case Kind.PropertySignature:
                        return isThislessVariableLikeDeclaration(declaration);
                    case Kind.MethodDeclaration:
                    case Kind.MethodSignature:
                    case Kind.Constructor:
                    case Kind.GetAccessor:
                    case Kind.SetAccessor:
                        return isThislessFunctionLikeDeclaration(declaration);
                }
            }
        }
        return false;
    }

    // A variable-like declaration is free of this references if it has a type annotation
    // that is thisless, or if it has no type annotation and no initializer (and is thus of type any).
    internal static bool isThislessVariableLikeDeclaration(Node node)
    {
        var typeNode = node.Type();
        if (typeNode != null)
        {
            return isThislessType(typeNode);
        }
        return node.Initializer() == null;
    }

    // A type is free of this references if it's the any, string, number, boolean, symbol, or void keyword, a string
    // literal type, an array with an element type that is free of this references, or a type reference that is
    // free of this references.
    internal static bool isThislessType(Node node)
    {
        switch (node.Kind)
        {
            case Kind.AnyKeyword:
            case Kind.UnknownKeyword:
            case Kind.StringKeyword:
            case Kind.NumberKeyword:
            case Kind.BigIntKeyword:
            case Kind.BooleanKeyword:
            case Kind.SymbolKeyword:
            case Kind.ObjectKeyword:
            case Kind.VoidKeyword:
            case Kind.UndefinedKeyword:
            case Kind.NeverKeyword:
            case Kind.LiteralType:
                return true;
            case Kind.ArrayType:
                return isThislessType(node.AsArrayTypeNode().ElementType);
            case Kind.TypeReference:
                return CoreUtil.Every<Node>(node.TypeArguments(), isThislessType);
        }
        return false;
    }

    // A function-like declaration is considered free of `this` references if it has a return type
    // annotation that is free of this references and if each parameter is thisless and if
    // each type parameter (if present) is thisless.
    internal static bool isThislessFunctionLikeDeclaration(Node node)
    {
        var returnType = node.Type();
        return (AstUtil.IsConstructorDeclaration(node) || returnType != null && isThislessType(returnType)) &&
            CoreUtil.Every<Node>(node.Parameters(), isThislessVariableLikeDeclaration) &&
            CoreUtil.Every<Node>(node.TypeParameters(), isThislessTypeParameter);
    }

    // A type parameter is thisless if its constraint is thisless, or if it has no constraint. */
    internal static bool isThislessTypeParameter(Node node)
    {
        var constraint = node.AsTypeParameterDeclaration().Constraint;
        return constraint == null || isThislessType(constraint);
    }
}

public sealed partial class Checker
{
    internal Signature[] getDefaultConstructSignatures(Type classType)
    {
        var baseConstructorType = getBaseConstructorTypeOfClass(classType);
        var baseSignatures = getSignaturesOfType(baseConstructorType, SignatureKind.Construct);
        var declaration = AstUtil.GetClassLikeDeclarationOfSymbol(classType.symbol);
        var isAbstract = declaration != null && AstUtil.HasSyntacticModifier(declaration, ModifierFlags.Abstract);
        if (len(baseSignatures) == 0)
        {
            var flags = CoreUtil.IfElse(isAbstract, SignatureFlags.Construct | SignatureFlags.Abstract, SignatureFlags.Construct);
            return [newSignature(flags, null, classType.AsInterfaceType().LocalTypeParameters(), null, null, classType, null, 0)];
        }
        var baseTypeNode = getBaseTypeNodeOfClass(classType);
        var isJavaScript = declaration != null && AstUtil.IsInJSFile(declaration);
        var typeArguments = getTypeArgumentsFromNode(baseTypeNode);
        var typeArgCount = len(typeArguments);
        List<Signature> result = null;
        foreach (var baseSig in baseSignatures)
        {
            var minTypeArgumentCount = getMinTypeArgumentCount(baseSig.TypeParameters());
            var typeParamCount = len(baseSig.TypeParameters());
            if (isJavaScript || typeArgCount >= minTypeArgumentCount && typeArgCount <= typeParamCount)
            {
                Signature sig;
                if (typeParamCount != 0)
                {
                    sig = createSignatureInstantiation(baseSig, fillMissingTypeArguments(typeArguments, baseSig.TypeParameters(), minTypeArgumentCount, isJavaScript));
                }
                else
                {
                    sig = cloneSignature(baseSig);
                }
                sig.setTypeParameters(this, classType.AsInterfaceType().LocalTypeParameters());
                sig.resolvedReturnType = classType;
                if (isAbstract)
                {
                    sig.flags |= SignatureFlags.Abstract;
                }
                else
                {
                    sig.flags &= ~SignatureFlags.Abstract;
                }
                (result ??= new()).Add(sig);
            }
        }
        return result?.ToArray();
    }
}

public sealed partial class Checker
{
    internal void resolveMappedTypeMembers(Type t)
    {
        var members = AstUtil.NewSymbolTable();
        IndexInfo[] indexInfos = null;
        // Resolve upfront such that recursive references see an empty object type.
        setStructuredTypeMembers(t, null, null, null, null);
        // In { [P in K]: T }, we refer to P as the type parameter type, K as the constraint type,
        // and T as the template type.
        var typeParameter = getTypeParameterFromMappedType(t);
        var constraintType = getConstraintTypeFromMappedType(t);
        var mappedType = CoreUtil.OrElse(t.AsMappedType().target, t);
        var nameType = getNameTypeFromMappedType(mappedType);
        var shouldLinkPropDeclarations = getMappedTypeNameTypeKind(mappedType) != MappedTypeNameTypeKind.Remapping;
        var templateType = getTemplateTypeFromMappedType(mappedType);
        var modifiersType = getApparentType(getModifiersTypeFromMappedType(t));
        // The 'T' in 'keyof T'
        var templateModifiers = getMappedTypeModifiers(t);
        var include = TypeFlags.StringOrNumberLiteralOrUnique;
        void addMemberForKeyTypeWorker(Type keyType, Type propNameType)
        {
            // If the current iteration type constituent is a string literal type, create a property.
            // Otherwise, for type string create a string index signature.
            if (isTypeUsableAsPropertyName(propNameType))
            {
                var propName = getPropertyNameFromType(propNameType);
                // String enum members from separate enums with identical values
                // are distinct types with the same property name. Make the resulting
                // property symbol's name type be the union of those enum member types.
                var existingProp = members.Get(propName);
                if (existingProp != null)
                {
                    ref var valueLinks = ref valueSymbolLinks.Get(existingProp);
                    valueLinks.setNameType(this, getUnionType([valueLinks.getNameType(), propNameType]));
                    ref var mappedLinks = ref mappedSymbolLinks.Get(existingProp);
                    mappedLinks.keyType = getUnionType([mappedLinks.keyType, keyType]);
                }
                else
                {
                    Symbol modifiersProp = null;
                    if (isTypeUsableAsPropertyName(keyType))
                    {
                        modifiersProp = getPropertyOfType(modifiersType, getPropertyNameFromType(keyType));
                    }
                    var isOptional = (templateModifiers & MappedTypeModifiers.IncludeOptional) != 0 || (templateModifiers & MappedTypeModifiers.ExcludeOptional) == 0 && modifiersProp != null && (modifiersProp.Flags() & SymbolFlags.Optional) != 0;
                    var isReadonly = (templateModifiers & MappedTypeModifiers.IncludeReadonly) != 0 || (templateModifiers & MappedTypeModifiers.ExcludeReadonly) == 0 && modifiersProp != null && isReadonlySymbol(modifiersProp);
                    var stripOptional = strictNullChecks && !isOptional && modifiersProp != null && (modifiersProp.Flags() & SymbolFlags.Optional) != 0;
                    CheckFlags lateFlag = 0;
                    if (modifiersProp != null)
                    {
                        lateFlag = modifiersProp.CheckFlags() & CheckFlags.Late;
                    }
                    var prop = newSymbol(SymbolFlags.Property | CoreUtil.IfElse(isOptional, SymbolFlags.Optional, SymbolFlags.None), propName);
                    prop.SetCheckFlags(lateFlag | CheckFlags.Mapped | CoreUtil.IfElse(isReadonly, CheckFlags.Readonly, (CheckFlags)0) | CoreUtil.IfElse(stripOptional, CheckFlags.StripOptional, (CheckFlags)0));
                    ref var valueLinks = ref valueSymbolLinks.Get(prop);
                    valueLinks.setContainingType(this, t);
                    valueLinks.setNameType(this, propNameType);
                    ref var mappedLinks = ref mappedSymbolLinks.Get(prop);
                    mappedLinks.keyType = keyType;
                    if (modifiersProp != null)
                    {
                        mappedLinks.syntheticOrigin = modifiersProp;
                        if (shouldLinkPropDeclarations)
                        {
                            prop.SetDeclarations(modifiersProp.Declarations());
                        }
                    }
                    members.Set(propName, prop);
                }
            }
            else if (isValidIndexKeyType(propNameType) || (propNameType.flags & (TypeFlags.Any | TypeFlags.Enum)) != 0)
            {
                var indexKeyType = propNameType;
                if ((propNameType.flags & (TypeFlags.Any | TypeFlags.String)) != 0)
                {
                    indexKeyType = stringType;
                }
                else if ((propNameType.flags & (TypeFlags.Number | TypeFlags.Enum)) != 0)
                {
                    indexKeyType = numberType;
                }
                var propType = instantiateType(templateType, appendTypeMapping(t.AsMappedType().mapper, typeParameter, keyType));
                var modifiersIndexInfo = getApplicableIndexInfo(modifiersType, propNameType);
                var isReadonly = (templateModifiers & MappedTypeModifiers.IncludeReadonly) != 0 || (templateModifiers & MappedTypeModifiers.ExcludeReadonly) == 0 && modifiersIndexInfo != null && modifiersIndexInfo.isReadonly;
                var indexInfo = newIndexInfo(indexKeyType, propType, isReadonly, null, null);
                indexInfos = appendIndexInfo(indexInfos, indexInfo, true /*union*/);
            }
        }
        void addMemberForKeyType(Type keyType)
        {
            var propNameType = keyType;
            if (nameType != null)
            {
                propNameType = instantiateType(nameType, appendTypeMapping(t.AsMappedType().mapper, typeParameter, keyType));
            }
            // Go: forEachType(propNameType, func(t *Type) { addMemberForKeyTypeWorker(keyType, t) }). Unrolled here:
            // the lambda would allocate a closure and a delegate per key.
            if ((propNameType.flags & TypeFlags.Union) != 0)
            {
                foreach (var u in propNameType.Types() ?? [])
                {
                    addMemberForKeyTypeWorker(keyType, u);
                }
            }
            else
            {
                addMemberForKeyTypeWorker(keyType, propNameType);
            }
        }
        if (isMappedTypeWithKeyofConstraintDeclaration(t))
        {
            // We have a { [P in keyof T]: X }
            forEachMappedTypePropertyKeyTypeAndIndexSignatureKeyType(modifiersType, include, false /*stringsOnly*/, addMemberForKeyType);
        }
        else
        {
            forEachType(getLowerBoundOfKeyType(constraintType), addMemberForKeyType);
        }
        setStructuredTypeMembers(t, members, null, null, indexInfos);
    }

    internal Type getTypeOfMappedSymbol(Symbol symbol)
    {
        ref var links = ref valueSymbolLinks.Get(symbol);
        if (links.resolvedType == null)
        {
            var mappedType = links.getContainingType();
            if (!pushTypeResolution(symbol, TypeSystemPropertyName.Type))
            {
                mappedType.AsMappedType().containsError = true;
                return errorType;
            }
            var templateType = getTemplateTypeFromMappedType(CoreUtil.OrElse(mappedType.AsMappedType().target, mappedType));
            var mapper = appendTypeMapping(mappedType.AsMappedType().mapper, getTypeParameterFromMappedType(mappedType), mappedSymbolLinks.Get(symbol).keyType);
            var propType = instantiateType(templateType, mapper);
            // When creating an optional property in strictNullChecks mode, if 'undefined' isn't assignable to the
            // type, we include 'undefined' in the type. Similarly, when creating a non-optional property in strictNullChecks
            // mode, if the underlying property is optional we remove 'undefined' from the type.
            if (strictNullChecks && (symbol.Flags() & SymbolFlags.Optional) != 0 && !maybeTypeOfKind(propType, TypeFlags.Undefined | TypeFlags.Void))
            {
                propType = getOptionalType(propType, true /*isProperty*/);
            }
            else if ((symbol.CheckFlags() & CheckFlags.StripOptional) != 0)
            {
                propType = removeMissingOrUndefinedType(propType);
            }
            if (popTypeResolution())
            {
                if (links.resolvedType == null)
                {
                    links.resolvedType = propType;
                }
            }
            else
            {
                if (links.resolvedType == null)
                {
                    links.resolvedType = errorType;
                }
                error(currentNode, Diagnostics.Type_of_property_0_circularly_references_itself_in_mapped_type_1, symbolToString(symbol), TypeToString(mappedType));
            }
        }
        return links.resolvedType;
    }

    // Return the lower bound of the key type in a mapped type. Intuitively, the lower
    // bound includes those keys that are known to always be present, for example because
    // because of constraints on type parameters (e.g. 'keyof T' for a constrained T).
    internal Type getLowerBoundOfKeyType(Type t)
    {
        if ((t.flags & TypeFlags.Index) != 0)
        {
            var target = getApparentType(t.AsIndexType().target);
            if (isGenericTupleType(target))
            {
                return getKnownKeysOfTupleType(target);
            }
            return getIndexType(target);
        }
        if ((t.flags & TypeFlags.Conditional) != 0)
        {
            if (t.AsConditionalType().root.isDistributive)
            {
                var checkType = t.AsConditionalType().checkType;
                var constraint = getLowerBoundOfKeyType(checkType);
                if (constraint != checkType)
                {
                    return getConditionalTypeInstantiation(t, prependTypeMapping(t.AsConditionalType().root.checkType, constraint, t.AsConditionalType().mapper), false /*forConstraint*/, null);
                }
            }
            return t;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return mapTypeEx(t, getLowerBoundOfKeyType, true /*noReductions*/);
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            // Similarly to getTypeFromIntersectionTypeNode, we preserve the special string & {}, number & {},
            // and bigint & {} intersections that are used to prevent subtype reduction in union types.
            var types = t.Types();
            if (types.Length == 2 && (types[0].flags & (TypeFlags.String | TypeFlags.Number | TypeFlags.BigInt)) != 0 && types[1] == emptyTypeLiteralType)
            {
                return t;
            }
            return getIntersectionType(CoreUtil.SameMap(t.Types(), getLowerBoundOfKeyType));
        }
        return t;
    }

    internal void resolveUnionTypeMembers(Type t)
    {
        // The members and properties collections are empty for union types. To get all properties of a union
        // type use getPropertiesOfType (only the language service uses this).
        var callSignatures = getUnionSignatures(CoreUtil.Map<Type, Signature[]>(t.Types(), t =>
        {
            if (t == globalFunctionType)
            {
                return [unknownSignature];
            }
            return getSignaturesOfType(t, SignatureKind.Call);
        }));
        if (len(callSignatures) == 0)
        {
            callSignatures = getArrayMemberCallSignatures(t);
        }
        var constructSignatures = getUnionSignatures(CoreUtil.Map<Type, Signature[]>(t.Types(), t => getSignaturesOfType(t, SignatureKind.Construct)));
        var indexInfos = getUnionIndexInfos(t.Types());
        setStructuredTypeMembers(t, null, callSignatures, constructSignatures, indexInfos);
    }

    internal Signature[] getArrayMemberCallSignatures(Type t)
    {
        // Check if union is exclusively instantiations of a member of the global Array or ReadonlyArray type.
        string memberName = "";
        var types = t.Types();
        for (var i = 0; i < types.Length; i++)
        {
            var member = types[i];
            if ((member.objectFlags & ObjectFlags.Instantiated) == 0 || member.symbol == null || member.symbol.Parent() == null || !isArrayOrTupleSymbol(member.symbol.Parent()))
            {
                return null;
            }
            if (i == 0)
            {
                memberName = member.symbol.Name();
            }
            else if (memberName != member.symbol.Name())
            {
                return null;
            }
        }
        // Transform the type from `(A[] | B[])["member"]` to `(A | B)[]["member"]` (since we pretend array is covariant anyway).
        var arrayArg = mapType(t, t =>
            getMappedType(CoreUtil.IfElse(isReadonlyArraySymbol(t.symbol.Parent()), globalReadonlyArrayType, globalArrayType).AsInterfaceType().TypeParameters()[0], t.Mapper()));
        var arrayType = createArrayTypeEx(arrayArg, someType(t, t => isReadonlyArraySymbol(t.symbol.Parent())));
        return getSignaturesOfType(getTypeOfPropertyOfType(arrayType, memberName), SignatureKind.Call);
    }

    internal bool isArrayOrTupleSymbol(Symbol symbol)
    {
        if (symbol == null || globalArrayType.symbol == null || globalReadonlyArrayType.symbol == null)
        {
            return false;
        }
        return getSymbolIfSameReference(symbol, globalArrayType.symbol) != null || getSymbolIfSameReference(symbol, globalReadonlyArrayType.symbol) != null;
    }

    internal bool isReadonlyArraySymbol(Symbol symbol)
    {
        if (symbol == null || globalReadonlyArrayType.symbol == null)
        {
            return false;
        }
        return getSymbolIfSameReference(symbol, globalReadonlyArrayType.symbol) != null;
    }

    // The signatures of a union type are those signatures that are present in each of the constituent types.
    // Generic signatures must match exactly, but non-generic signatures are allowed to have extra optional
    // parameters and may differ in return types. When signatures differ in return types, the resulting return
    // type is the union of the constituent return types.
    internal Signature[] getUnionSignatures(Signature[][] signatureLists)
    {
        List<Signature> result = null;
        var indexWithLengthOverOne = 0;
        var countLengthOverOne = 0;
        for (var i = 0; i < signatureLists.Length; i++)
        {
            if (len(signatureLists[i]) == 0)
            {
                return null;
            }
            if (signatureLists[i].Length > 1)
            {
                indexWithLengthOverOne = i;
                countLengthOverOne++;
            }
            foreach (var signature in signatureLists[i])
            {
                // Only process signatures with parameter lists that aren't already in the result list
                if (result == null || findMatchingSignature(result.ToArray(), signature, false /*partialMatch*/, false /*ignoreThisTypes*/, true /*ignoreReturnTypes*/) == null)
                {
                    var unionSignatures = findMatchingSignatures(signatureLists, signature, i);
                    if (unionSignatures != null)
                    {
                        var s = signature;
                        // Union the result types when more than one signature matches
                        if (unionSignatures.Length > 1)
                        {
                            var thisParameter = signature.ThisParameter();
                            var firstThisParameterOfUnionSignatures = CoreUtil.FirstNonNil<Signature, Symbol>(unionSignatures, sig => sig.ThisParameter());
                            if (firstThisParameterOfUnionSignatures != null)
                            {
                                var thisType = getIntersectionType(CoreUtil.MapNonNil<Signature, Type>(unionSignatures, sig =>
                                {
                                    if (sig.ThisParameter() != null)
                                    {
                                        return getTypeOfSymbol(sig.ThisParameter());
                                    }
                                    return null;
                                })?.ToArray());
                                thisParameter = createSymbolWithType(firstThisParameterOfUnionSignatures, thisType);
                            }
                            s = createUnionSignature(signature, unionSignatures);
                            s.setThisParameter(this, thisParameter);
                        }
                        (result ??= new()).Add(s);
                    }
                }
            }
        }
        if (len(result) == 0 && countLengthOverOne <= 1)
        {
            // No sufficiently similar signature existed to subsume all the other signatures in the union - time to see if we can make a single
            // signature that handles all of them. We only do this when there are overloads in only one constituent. (Overloads are conditional in
            // nature and having overloads in multiple constituents would necessitate making a power set of signatures from the type, whose
            // ordering would be non-obvious)
            var masterList = signatureLists[indexWithLengthOverOne];
            Signature[] results = (Signature[])masterList.Clone();
            foreach (var signatures in signatureLists)
            {
                if (!CoreUtil.Same<Signature>(signatures, masterList))
                {
                    var signature = signatures[0];
                    Debug.Assert(signature != null, "getUnionSignatures bails early on empty signature lists and should not have empty lists on second pass");
                    if (len(signature.TypeParameters()) != 0 && CoreUtil.Some<Signature>(results, s =>
                        len(s.TypeParameters()) != 0 && !compareTypeParametersIdentical(signature.TypeParameters(), s.TypeParameters())))
                    {
                        results = null;
                    }
                    else
                    {
                        results = CoreUtil.Map<Signature, Signature>(results, sig => combineUnionOrIntersectionMemberSignatures(sig, signature, true /*isUnion*/));
                    }
                    if (results == null)
                    {
                        break;
                    }
                }
            }
            return results;
        }
        return result?.ToArray();
    }
}
