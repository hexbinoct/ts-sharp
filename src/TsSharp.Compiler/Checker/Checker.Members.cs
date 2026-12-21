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
        return newIndexInfo(unknownType, getIntersectionType(applicableTypes.ToArray()), isReadonly, null, null);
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
        foreach (var symbol in r.resolvedMembers.Values())
        {
            var index = s.lazy.layout.members.Find(symbol.Name());
            if (index >= 0)
            {
                if (s.properties == null)
                {
                    s.properties = new Symbol[s.lazy.layout.members.Len()];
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
        b.reserve(20 + 5 * len(baseTypes));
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

    internal MemberLayout createMemberLayout(Type t, Type[] baseTypes)
    {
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
                foreach (var symbol in baseType.AsTypeReference().lazy.layout.members.Values())
                {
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
                foreach (var declaration in t.symbol.Declarations())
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
        var typeParameters = t.AsTupleType().TypeParameters();
        var elementInfos = t.AsTupleType().elementInfos;
        var elementTypes = new Type[len(typeParameters)];
        for (var i = 0; i < elementTypes.Length; i++)
        {
            var tp = typeParameters[i];
            if ((elementInfos[i].flags & ElementFlags.Variadic) != 0)
            {
                elementTypes[i] = getIndexedAccessType(tp, numberType);
            }
            else
            {
                elementTypes[i] = tp;
            }
        }
        return createArrayTypeEx(getUnionType(elementTypes), t.AsTupleType().@readonly);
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
        CoreUtil.SameMap(sig.TypeParameters(), tp => instantiateType(tp, tp.Mapper()));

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
        var baseConstraintMapper = newTypeMapper(typeParameters, CoreUtil.Map<Type, Type>(typeParameters, tp =>
            CoreUtil.OrElse(getConstraintOfTypeParameter(tp), unknownType)));
        var baseConstraints = CoreUtil.Map<Type, Type>(typeParameters, tp => instantiateType(tp, baseConstraintMapper));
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
        applyToParameterTypes(sourceSignature, signature, (source, target) =>
        {
            // Type parameters from outer context referenced by source type are fixed by instantiation of the source type
            inferTypes(context.inferences, source, target, InferencePriority.None, false);
        });
        if (inferenceContext == null)
        {
            applyToReturnTypes(contextualSignature, signature, (source, target) =>
            {
                inferTypes(context.inferences, source, target, InferencePriority.ReturnType, false);
            });
        }
        return getSignatureInstantiation(signature, getInferredTypes(context), AstUtil.IsInJSFile(contextualSignature.declaration), null /*inferredTypeParameters*/);
    }

    internal void resolveBaseTypesOfInterface(Type t)
    {
        var data = t.AsInterfaceType();
        foreach (var declaration in t.symbol.Declarations())
        {
            if (AstUtil.IsInterfaceDeclaration(declaration))
            {
                foreach (var node in AstUtil.GetExtendsHeritageClauseElements(declaration))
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
            var newTypes = CoreUtil.SameMap(types, t => getTypeWithThisArgument(t, thisArgument, needApparentType));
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
