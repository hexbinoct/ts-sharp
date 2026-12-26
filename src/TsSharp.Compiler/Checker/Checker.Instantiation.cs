// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 21883-24436: union/intersection signatures and
// properties, type parameters and constraints, type instantiation and mappers, mapped and conditional types, tuple
// normalization)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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
    internal Signature combineUnionOrIntersectionMemberSignatures(Signature left, Signature right, bool isUnion)
    {
        var typeParams = left.TypeParameters();
        if (len(typeParams) == 0)
        {
            typeParams = right.TypeParameters();
        }
        TypeMapper paramMapper = null;
        if (len(left.TypeParameters()) != 0 && len(right.TypeParameters()) != 0)
        {
            // We just use the type parameter defaults from the first signature
            paramMapper = newTypeMapper(right.TypeParameters(), left.TypeParameters());
        }
        var flags = (left.flags | right.flags) & (SignatureFlags.PropagatingFlags & ~SignatureFlags.HasRestParameter);
        var declaration = left.declaration;
        var @params = combineUnionOrIntersectionParameters(left, right, paramMapper, isUnion);
        var lastParam = CoreUtil.LastOrNil<Symbol>(@params);
        if (lastParam != null && (lastParam.CheckFlags() & CheckFlags.RestParameter) != 0)
        {
            flags |= SignatureFlags.HasRestParameter;
        }
        var thisParam = combineUnionOrIntersectionThisParam(left.ThisParameter(), right.ThisParameter(), paramMapper, isUnion);
        var minArgCount = Math.Max(left.minArgumentCount, right.minArgumentCount);
        var result = newSignature(flags, declaration, typeParams, thisParam, @params, null, null, minArgCount);
        Signature[] leftSignatures;
        if (left.getComposite() != null && left.getComposite().isUnion)
        {
            leftSignatures = left.getComposite().signatures;
        }
        else
        {
            leftSignatures = [left];
        }
        result.setComposite(this, new CompositeSignature { isUnion = isUnion, signatures = [.. leftSignatures, right] });
        if (paramMapper != null)
        {
            if (left.getComposite() != null && left.getComposite().isUnion == isUnion && left.mapper != null)
            {
                result.mapper = combineTypeMappers(left.mapper, paramMapper);
            }
            else
            {
                result.mapper = paramMapper;
            }
        }
        else if (left.getComposite() != null && left.getComposite().isUnion == isUnion)
        {
            result.mapper = left.mapper;
        }
        return result;
    }

    internal Symbol[] combineUnionOrIntersectionParameters(Signature left, Signature right, TypeMapper mapper, bool isUnion)
    {
        var leftCount = getParameterCount(left);
        var rightCount = getParameterCount(right);
        int longestCount;
        Signature longest, shorter;
        if (leftCount >= rightCount)
        {
            (longestCount, longest, shorter) = (leftCount, left, right);
        }
        else
        {
            (longestCount, longest, shorter) = (rightCount, right, left);
        }
        var eitherHasEffectiveRest = hasEffectiveRestParameter(left) || hasEffectiveRestParameter(right);
        var needsExtraRestElement = eitherHasEffectiveRest && !hasEffectiveRestParameter(longest);
        var @params = new Symbol[longestCount + CoreUtil.IfElse(needsExtraRestElement, 1, 0)];
        for (var i = 0; i < longestCount; i++)
        {
            var longestParamType = tryGetTypeAtPosition(longest, i);
            if (longest == right)
            {
                longestParamType = instantiateType(longestParamType, mapper);
            }
            var shorterParamType = CoreUtil.OrElse(tryGetTypeAtPosition(shorter, i), unknownType);
            if (shorter == right)
            {
                shorterParamType = instantiateType(shorterParamType, mapper);
            }
            var combinedParamType = getUnionOrIntersectionType([longestParamType, shorterParamType], !isUnion, UnionReduction.Literal);
            var isRestParam = eitherHasEffectiveRest && !needsExtraRestElement && i == (longestCount - 1);
            var isOptional = i >= getMinArgumentCount(longest) && i >= getMinArgumentCount(shorter);
            string leftName = "", rightName = "";
            if (i < leftCount)
            {
                leftName = getParameterNameAtPosition(left, i);
            }
            if (i < rightCount)
            {
                rightName = getParameterNameAtPosition(right, i);
            }
            string paramName = "";
            if (leftName == rightName)
            {
                paramName = leftName;
            }
            else if (leftName == "")
            {
                paramName = rightName;
            }
            else if (rightName == "")
            {
                paramName = leftName;
            }
            if (paramName == "")
            {
                paramName = "arg" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            var paramSymbol = newSymbolEx(SymbolFlags.FunctionScopedVariable | CoreUtil.IfElse(isOptional && !isRestParam, SymbolFlags.Optional, SymbolFlags.None), paramName,
                CoreUtil.IfElse(isRestParam, CheckFlags.RestParameter, CoreUtil.IfElse(isOptional, CheckFlags.OptionalParameter, (CheckFlags)0)));
            ref var links = ref valueSymbolLinks.Get(paramSymbol);
            if (isRestParam)
            {
                links.resolvedType = createArrayType(combinedParamType);
            }
            else
            {
                links.resolvedType = combinedParamType;
            }
            @params[i] = paramSymbol;
        }
        if (needsExtraRestElement)
        {
            var restParamSymbol = newSymbolEx(SymbolFlags.FunctionScopedVariable, "args", CheckFlags.RestParameter);
            ref var links = ref valueSymbolLinks.Get(restParamSymbol);
            links.resolvedType = createArrayType(getTypeAtPosition(shorter, longestCount));
            if (shorter == right)
            {
                links.resolvedType = instantiateType(links.resolvedType, mapper);
            }
            @params[longestCount] = restParamSymbol;
        }
        return @params;
    }

    internal Symbol combineUnionOrIntersectionThisParam(Symbol left, Symbol right, TypeMapper mapper, bool isUnion)
    {
        if (left == null)
        {
            return right;
        }
        if (right == null)
        {
            return left;
        }
        // A signature `this` type might be a read or a write position... It's very possible that it should be invariant
        // and we should refuse to merge signatures if there are `this` types and they do not match. However, so as to be
        // permissive when calling, for now, we'll intersect the `this` types just like we do for param types in union signatures.
        var thisType = getUnionOrIntersectionType([getTypeOfSymbol(left), instantiateType(getTypeOfSymbol(right), mapper)], !isUnion, UnionReduction.Literal);
        return createSymbolWithType(left, thisType);
    }

    internal void resolveIntersectionTypeMembers(Type t)
    {
        // The members and properties collections are empty for intersection types. To get all properties of an
        // intersection type use getPropertiesOfType (only the language service uses this).
        Signature[] callSignatures = null;
        Signature[] constructSignatures = null;
        IndexInfo[] indexInfos = null;
        var types = t.Types();
        var (mixinFlags, mixinCount) = findMixins(types);
        for (var i = 0; i < types.Length; i++)
        {
            var current = types[i];
            // When an intersection type contains mixin constructor types, the construct signatures from
            // those types are discarded and their return types are mixed into the return types of all
            // other construct signatures in the intersection type. For example, the intersection type
            // '{ new(...args: any[]) => A } & { new(s: string) => B }' has a single construct signature
            // 'new(s: string) => A & B'.
            if (!mixinFlags[i])
            {
                var signatures = getSignaturesOfType(current, SignatureKind.Construct);
                if (len(signatures) != 0 && mixinCount > 0)
                {
                    var index = i;
                    signatures = CoreUtil.Map<Signature, Signature>(signatures, s =>
                    {
                        var clone = cloneSignature(s);
                        clone.resolvedReturnType = includeMixinType(getReturnTypeOfSignature(s), types, mixinFlags, index);
                        return clone;
                    });
                }
                constructSignatures = appendSignatures(constructSignatures, signatures);
            }
            callSignatures = appendSignatures(callSignatures, getSignaturesOfType(current, SignatureKind.Call));
            foreach (var info in getIndexInfosOfType(current) ?? [])
            {
                indexInfos = appendIndexInfo(indexInfos, info, false /*union*/);
            }
        }
        setStructuredTypeMembers(t, null, callSignatures, constructSignatures, indexInfos);
    }

    internal Signature[] appendSignatures(Signature[] signatures, Signature[] newSignatures)
    {
        foreach (var sig in newSignatures ?? [])
        {
            if (len(signatures) == 0 || CoreUtil.Every(signatures, (c: this, sig), static (st, s) =>
                st.c.compareSignaturesIdentical(s, st.sig, false /*partialMatch*/, false /*ignoreThisTypes*/, false /*ignoreReturnTypes*/, st.c.compareTypesIdenticalFunc) == Ternary.False))
            {
                signatures = [.. signatures ?? [], sig];
            }
        }
        return signatures;
    }

    internal IndexInfo[] appendIndexInfo(IndexInfo[] indexInfos, IndexInfo newInfo, bool union)
    {
        for (var i = 0; i < len(indexInfos); i++)
        {
            var info = indexInfos[i];
            if (info.keyType == newInfo.keyType)
            {
                Type valueType;
                bool isReadonly;
                if (union)
                {
                    valueType = getUnionType([info.valueType, newInfo.valueType]);
                    isReadonly = info.isReadonly || newInfo.isReadonly;
                }
                else
                {
                    valueType = getIntersectionType([info.valueType, newInfo.valueType]);
                    isReadonly = info.isReadonly && newInfo.isReadonly;
                }
                indexInfos[i] = newIndexInfo(info.keyType, valueType, isReadonly, null, null);
                return indexInfos;
            }
        }
        return [.. indexInfos ?? [], newInfo];
    }

    internal (bool[], int) findMixins(Type[] types)
    {
        var mixinFlags = CoreUtil.Map<Type, bool>(types, isMixinConstructorType);
        int constructorTypeCount = 0, mixinCount = 0;
        var firstMixinIndex = -1;
        for (var i = 0; i < types.Length; i++)
        {
            if (len(getSignaturesOfType(types[i], SignatureKind.Construct)) > 0)
            {
                constructorTypeCount++;
            }
            if (mixinFlags[i])
            {
                if (firstMixinIndex < 0)
                {
                    firstMixinIndex = i;
                }
                mixinCount++;
            }
        }
        if (constructorTypeCount > 0 && constructorTypeCount == mixinCount)
        {
            mixinFlags[firstMixinIndex] = false;
            mixinCount--;
        }
        return (mixinFlags, mixinCount);
    }

    internal Type includeMixinType(Type t, Type[] types, bool[] mixinFlags, int index)
    {
        var mixedTypes = new List<Type>();
        for (var i = 0; i < types.Length; i++)
        {
            if (i == index)
            {
                mixedTypes.Add(t);
            }
            else if (mixinFlags[i])
            {
                mixedTypes.Add(getReturnTypeOfSignature(getSignaturesOfType(types[i], SignatureKind.Construct)[0]));
            }
        }
        return getIntersectionType(asSpan(mixedTypes));
    }

    /**
     * If the given type is an object type and that type has a property by the given name,
     * return the symbol for that property. Otherwise return undefined.
     */
    internal Symbol getPropertyOfObjectType(Type t, string name)
    {
        if ((t.flags & TypeFlags.Object) != 0)
        {
            var resolved = resolveStructuredTypeMembers(t);
            var symbol = resolved.getMember(name);
            if (symbol != null && symbolIsValue(symbol))
            {
                return symbol;
            }
        }
        return null;
    }

    internal Symbol getPropertyOfUnionOrIntersectionType(Type t, string name, bool skipObjectFunctionPropertyAugment)
    {
        var prop = getUnionOrIntersectionProperty(t, name, skipObjectFunctionPropertyAugment);
        // We need to filter out partial properties in union types
        if (prop != null && (prop.CheckFlags() & CheckFlags.ReadPartial) != 0)
        {
            return null;
        }
        return prop;
    }

    // Return the symbol for a given property in a union or intersection type, or undefined if the property
    // does not exist in any constituent type. Note that the returned property may only be present in some
    // constituents, in which case the isPartial flag is set when the containing type is union type. We need
    // these partial properties when identifying discriminant properties, but otherwise they are filtered out
    // and do not appear to be present in the union type.
    internal Symbol getUnionOrIntersectionProperty(Type t, string name, bool skipObjectFunctionPropertyAugment)
    {
        var data = t.AsUnionOrIntersectionType();
        if (skipObjectFunctionPropertyAugment)
        {
            var cached = data.propertyCacheWithoutFunctionPropertyAugment.Get(name);
            if (cached != null)
            {
                return cached;
            }
        }
        else
        {
            var cached = data.propertyCache.Get(name);
            if (cached != null)
            {
                return cached;
            }
            // Complete non-augmented properties are also valid for augmented
            // lookup. Share the entry instead of retaining it in both tables.
            cached = data.propertyCacheWithoutFunctionPropertyAugment.Get(name);
            if (cached != null && (cached.CheckFlags() & CheckFlags.Partial) == 0)
            {
                return cached;
            }
        }
        var prop = createUnionOrIntersectionProperty(t, name, skipObjectFunctionPropertyAugment);
        if (prop != null)
        {
            if (skipObjectFunctionPropertyAugment)
            {
                AstUtil.GetSymbolTable(ref data.propertyCacheWithoutFunctionPropertyAugment).Set(name, prop);
            }
            else
            {
                AstUtil.GetSymbolTable(ref data.propertyCache).Set(name, prop);
            }
        }
        return prop;
    }

    internal Symbol createUnionOrIntersectionProperty(Type containingType, string name, bool skipObjectFunctionPropertyAugment)
    {
        // C#-only: two lists that nobody keeps. A nested call takes others.
        const int mostKept = 64;
        var propSet = freePropertySet ?? new OrderedSet<Symbol>();
        freePropertySet = null;
        var propTypes = getTemporaryTypeSet();
        var result = createUnionOrIntersectionPropertyWorker(containingType, name, skipObjectFunctionPropertyAugment, propSet, propTypes);
        releaseTemporaryTypeSet(propTypes);
        if (propSet.Size() <= mostKept)
        {
            propSet.Clear();
            freePropertySet = propSet;
        }
        return result;
    }

    private OrderedSet<Symbol> freePropertySet;

    private Symbol createUnionOrIntersectionPropertyWorker(Type containingType, string name, bool skipObjectFunctionPropertyAugment, OrderedSet<Symbol> propSet, temporaryTypeSet propTypes)
    {
        var propFlags = SymbolFlags.None;
        Symbol singleProp = null;
        List<Type> indexTypes = null;
        var isUnion = (containingType.flags & TypeFlags.Union) != 0;
        // Flags we want to propagate to the result if they exist in all source symbols
        CheckFlags checkFlags = 0;
        SymbolFlags optionalFlag = SymbolFlags.None;
        if (!isUnion)
        {
            checkFlags = CheckFlags.Readonly;
            optionalFlag = SymbolFlags.Optional;
        }
        var syntheticFlag = CheckFlags.SyntheticMethod;
        var mergedInstantiations = false;
        foreach (var current in containingType.Types() ?? [])
        {
            var t = current;
            Symbol prop;
            var (member, ok) = getValueMemberOfResolvedObjectType(current, name, skipObjectFunctionPropertyAugment);
            if (ok)
            {
                prop = member;
            }
            else
            {
                t = getApparentType(current);
                if (isErrorType(t) || (t.flags & TypeFlags.Never) != 0)
                {
                    continue;
                }
                prop = getPropertyOfTypeEx(t, name, skipObjectFunctionPropertyAugment, false);
            }
            ModifierFlags modifiers;
            if (prop != null)
            {
                modifiers = getDeclarationModifierFlagsFromSymbol(prop);
                var writeModifiers = getDeclarationModifierFlagsFromSymbolEx(prop, true /*isWrite*/);
                if ((prop.Flags() & SymbolFlags.ClassMember) != 0)
                {
                    if (isUnion)
                    {
                        optionalFlag |= prop.Flags() & SymbolFlags.Optional;
                    }
                    else
                    {
                        optionalFlag &= prop.Flags();
                    }
                }
                if (singleProp == null)
                {
                    singleProp = prop;
                    propFlags = CoreUtil.OrElse(prop.Flags() & SymbolFlags.Accessor, SymbolFlags.Property);
                }
                else if (prop != singleProp)
                {
                    var isInstantiation = getTargetSymbol(prop) == getTargetSymbol(singleProp);
                    // If the symbols are instances of one another with identical types - consider the symbols
                    // equivalent and just use the first one, which thus allows us to avoid eliding private
                    // members when intersecting a (this-)instantiations of a class with its raw base or another instance
                    if (isInstantiation && compareProperties(singleProp, prop, compareTypesEqual) == Ternary.True)
                    {
                        // If we merged instantiations of a generic type, we replicate the symbol parent resetting behavior we used
                        // to do when we recorded multiple distinct symbols so that we still get, eg, `Array<T>.length` printed
                        // back and not `Array<string>.length` when we're looking at a `.length` access on a `string[] | number[]`
                        mergedInstantiations = singleProp.Parent() != null && len(getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(singleProp.Parent())) != 0;
                    }
                    else
                    {
                        if (propSet.Size() == 0)
                        {
                            propSet.Add(singleProp);
                        }
                        propSet.Add(prop);
                    }
                    // classes created by mixins are represented as intersections
                    // and overriding a property in a derived class redefines it completely at runtime
                    // so a get accessor can't be merged with a set accessor in a base class,
                    // for that reason the accessor flags are only used when they are the same in all constituents
                    if ((propFlags & SymbolFlags.Accessor) != 0 && ((prop.Flags() & SymbolFlags.Accessor) != (propFlags & SymbolFlags.Accessor)))
                    {
                        propFlags = (propFlags & ~SymbolFlags.Accessor) | SymbolFlags.Property;
                    }
                }
                if (isUnion && isReadonlySymbol(prop))
                {
                    checkFlags |= CheckFlags.Readonly;
                }
                else if (!isUnion && !isReadonlySymbol(prop))
                {
                    checkFlags &= ~CheckFlags.Readonly;
                }
                if ((modifiers & ModifierFlags.Protected) != 0 && (modifiers & ModifierFlags.Public) == 0)
                {
                    checkFlags |= CheckFlags.ContainsProtected;
                }
                else if ((modifiers & ModifierFlags.Private) != 0 && (modifiers & ModifierFlags.Public) == 0)
                {
                    checkFlags |= CheckFlags.ContainsPrivate;
                }
                else
                {
                    checkFlags |= CheckFlags.ContainsPublic;
                }
                if ((writeModifiers & ModifierFlags.Protected) != 0 && (writeModifiers & ModifierFlags.Public) == 0)
                {
                    checkFlags |= CheckFlags.ContainsWriteProtected;
                }
                else if ((writeModifiers & ModifierFlags.Private) != 0 && (writeModifiers & ModifierFlags.Public) == 0)
                {
                    checkFlags |= CheckFlags.ContainsWritePrivate;
                }
                else
                {
                    checkFlags |= CheckFlags.ContainsWritePublic;
                }
                if ((modifiers & ModifierFlags.Static) != 0)
                {
                    checkFlags |= CheckFlags.ContainsStatic;
                }
                if (!isPrototypeProperty(prop))
                {
                    syntheticFlag = CheckFlags.SyntheticProperty;
                }
            }
            else if (isUnion)
            {
                IndexInfo indexInfo = null;
                if (!isLateBoundName(name))
                {
                    indexInfo = getApplicableIndexInfoForName(t, name);
                }
                if (indexInfo != null)
                {
                    propFlags = propFlags & ~SymbolFlags.Accessor | SymbolFlags.Property;
                    checkFlags |= CheckFlags.WritePartial | CoreUtil.IfElse(indexInfo.isReadonly, CheckFlags.Readonly, (CheckFlags)0);
                    if (isTupleType(t))
                    {
                        var indexType = getRestTypeOfTupleType(t);
                        if (indexType == null)
                        {
                            indexType = undefinedType;
                        }
                        (indexTypes ??= new()).Add(indexType);
                    }
                    else
                    {
                        (indexTypes ??= new()).Add(indexInfo.valueType);
                    }
                }
                else if (isObjectLiteralType(t) && (t.objectFlags & ObjectFlags.ContainsSpread) == 0)
                {
                    checkFlags |= CheckFlags.WritePartial;
                    (indexTypes ??= new()).Add(undefinedType);
                }
                else
                {
                    checkFlags |= CheckFlags.ReadPartial;
                }
            }
        }
        if (singleProp == null)
        {
            // No property was found
            return null;
        }
        if (isUnion &&
            (propSet.Size() != 0 || (checkFlags & CheckFlags.Partial) != 0) &&
            (checkFlags & (CheckFlags.ContainsPrivate | CheckFlags.ContainsProtected | CheckFlags.ContainsWritePrivate | CheckFlags.ContainsWriteProtected)) != 0 &&
            !(propSet.Size() != 0 && hasCommonDeclaration(propSet)))
        {
            // A property in a union has a private or protected declaration in one constituent, but is missing
            // or has a different declaration in another constituent. If the private or protected declaration is
            // for reading, we don't create a property.
            if ((checkFlags & (CheckFlags.ContainsPrivate | CheckFlags.ContainsProtected)) != 0)
            {
                return null;
            }
            // Otherwise, if the private or protected declaration is for writing, reduce accessibility to that of
            // the most restricted constituent.
            if ((checkFlags & CheckFlags.ContainsWritePrivate) != 0)
            {
                checkFlags &= ~(CheckFlags.ContainsWritePublic | CheckFlags.ContainsWriteProtected);
            }
            else if ((checkFlags & CheckFlags.ContainsWriteProtected) != 0)
            {
                checkFlags &= ~CheckFlags.ContainsWritePublic;
            }
        }
        if (propSet.Size() == 0 && (checkFlags & CheckFlags.ReadPartial) == 0 && len(indexTypes) == 0)
        {
            if (!mergedInstantiations)
            {
                return singleProp;
            }
            // No symbol from a union/intersection should have a `.parent` set (since unions/intersections don't act as symbol parents)
            // Unless that parent is "reconstituted" from the "first value declaration" on the symbol (which is likely different than its instantiated parent!)
            // They also have a `.containingType` set, which affects some services endpoints behavior, like `getRootSymbol`
            Type singlePropType = null;
            TypeMapper singlePropMapper = null;
            if ((singleProp.Flags() & SymbolFlags.Transient) != 0)
            {
                ref var singleLinks = ref valueSymbolLinks.Get(singleProp);
                singlePropType = singleLinks.resolvedType;
                singlePropMapper = singleLinks.mapper;
            }
            var clone = createSymbolWithType(singleProp, singlePropType);
            if (singleProp.ValueDeclaration() != null)
            {
                clone.SetParent(singleProp.ValueDeclaration().Symbol().Parent());
            }
            ref var cloneLinks = ref valueSymbolLinks.Get(clone);
            cloneLinks.setContainingType(this, containingType);
            cloneLinks.mapper = singlePropMapper;
            cloneLinks.setWriteType(this, getWriteTypeOfSymbol(singleProp));
            return clone;
        }
        if (propSet.Size() == 0)
        {
            propSet.Add(singleProp);
        }
        Node[] declarations = null;
        Type firstType = null;
        Type nameType = null;
        List<Type> writeTypes = null;
        Node firstValueDeclaration = null;
        var hasNonUniformValueDeclaration = false;
        foreach (var prop in propSet.Values())
        {
            if (firstValueDeclaration == null)
            {
                firstValueDeclaration = prop.ValueDeclaration();
            }
            else if (prop.ValueDeclaration() != null && prop.ValueDeclaration() != firstValueDeclaration)
            {
                hasNonUniformValueDeclaration = true;
            }
            foreach (var declaration in prop.Declarations() ?? [])
            {
                declarations = CoreUtil.AppendIfUnique(declarations, declaration);
            }
            var t = getTypeOfSymbol(prop);
            if (firstType == null)
            {
                firstType = t;
                nameType = valueSymbolLinks.Get(prop).getNameType();
            }
            var writeType = getWriteTypeOfSymbol(prop);
            if (writeTypes != null || writeType != t)
            {
                if (writeTypes == null)
                {
                    writeTypes = [.. propTypes.AsSpan()];
                }
                writeTypes.Add(writeType);
            }
            if (t != firstType)
            {
                checkFlags |= CheckFlags.HasNonUniformType;
            }
            if (isLiteralType(t) || isPatternLiteralType(t))
            {
                checkFlags |= CheckFlags.HasLiteralType;
            }
            if ((t.flags & TypeFlags.Never) != 0 && t != uniqueLiteralType)
            {
                checkFlags |= CheckFlags.HasNeverType;
            }
            propTypes.add(t);
        }
        if (indexTypes != null)
        {
            propTypes.add(asSpan(indexTypes));
        }
        var result = newSymbolEx(propFlags | optionalFlag, name, checkFlags | syntheticFlag);
        result.SetDeclarations(declarations);
        if (!hasNonUniformValueDeclaration && firstValueDeclaration != null)
        {
            result.SetValueDeclaration(firstValueDeclaration);
            // Inherit information about parent type.
            result.SetParent(firstValueDeclaration.Symbol().Parent());
        }
        ref var links = ref valueSymbolLinks.Get(result);
        links.setContainingType(this, containingType);
        links.setNameType(this, nameType);
        if (propTypes.Count > 2)
        {
            // When `propTypes` has the potential to explode in size when normalized, defer normalization until absolutely needed
            result.SetCheckFlags(result.CheckFlags() | CheckFlags.DeferredType);
            ref var deferred = ref deferredSymbolLinks.Get(result);
            deferred.parent = containingType;
            deferred.constituents = propTypes.AsSpan().ToArray();
            deferred.writeConstituents = writeTypes?.ToArray();
            return result;
        }
        if (isUnion)
        {
            links.resolvedType = getUnionType(propTypes.AsSpan());
        }
        else
        {
            links.resolvedType = getIntersectionType(propTypes.AsSpan());
        }
        if (writeTypes != null)
        {
            if (isUnion)
            {
                links.setWriteType(this, getUnionType(asSpan(writeTypes)));
            }
            else
            {
                links.setWriteType(this, getIntersectionType(asSpan(writeTypes)));
            }
        }
        return result;
    }

    internal Symbol getTargetSymbol(Symbol s)
    {
        // if symbol is instantiated its flags are not copied from the 'target'
        // so we'll need to get back original 'target' symbol to work with correct set of flags
        if (s != null && (s.CheckFlags() & CheckFlags.Instantiated) != 0)
        {
            return valueSymbolLinks.Get(s).target;
        }
        return s;
    }
}

public static partial class CheckerUtil
{
    /**
     * Return whether this symbol is a member of a prototype somewhere
     * Note that this is not tracked well within the compiler, so the answer may be incorrect.
     */
    internal static bool isPrototypeProperty(Symbol symbol) =>
        (symbol.Flags() & SymbolFlags.Method) != 0 || (symbol.CheckFlags() & CheckFlags.SyntheticMethod) != 0;
}

public sealed partial class Checker
{
    internal bool hasCommonDeclaration(OrderedSet<Symbol> symbols)
    {
        var commonDeclarations = new Set<Node>();
        foreach (var symbol in symbols.Values())
        {
            if (len(symbol.Declarations()) == 0)
            {
                return false;
            }
            if (commonDeclarations.Len() == 0)
            {
                foreach (var d in symbol.Declarations() ?? [])
                {
                    commonDeclarations.Add(d);
                }
                continue;
            }
            // Go deletes from the set while ranging over it; iterate over a snapshot here.
            var keys = new Node[commonDeclarations.Len()];
            commonDeclarations.Keys().CopyTo(keys);
            foreach (var d in keys)
            {
                if (!CoreUtil.Contains<Node>(symbol.Declarations(), d))
                {
                    commonDeclarations.Delete(d);
                }
            }
            if (commonDeclarations.Len() == 0)
            {
                return false;
            }
        }
        return commonDeclarations.Len() != 0;
    }

    internal Symbol createSymbolWithType(Symbol source, Type t)
    {
        var symbol = newSymbolEx(source.Flags(), source.Name(), source.CheckFlags() & CheckFlags.Readonly);
        symbol.SetDeclarations(source.Declarations());
        symbol.SetParent(source.Parent());
        symbol.SetValueDeclaration(source.ValueDeclaration());
        ref var links = ref valueSymbolLinks.Get(symbol);
        links.resolvedType = t;
        links.target = source;
        links.setNameType(this, valueSymbolLinks.Get(source).getNameType());
        return symbol;
    }

    internal bool isMappedTypeGenericIndexedAccess(Type t)
    {
        if ((t.flags & TypeFlags.IndexedAccess) != 0)
        {
            var objectType = t.AsIndexedAccessType().objectType;
            return (objectType.objectFlags & ObjectFlags.Mapped) != 0 && !isGenericMappedType(objectType) && isGenericIndexType(t.AsIndexedAccessType().indexType) &&
                (getMappedTypeModifiers(objectType) & MappedTypeModifiers.ExcludeOptional) == 0 && objectType.AsMappedType().declaration.NameType == null;
        }
        return false;
    }

    /**
     * For a type parameter, return the base constraint of the type parameter. For the string, number,
     * boolean, and symbol primitive types, return the corresponding object types. Otherwise return the
     * type itself.
     */
    internal Type getApparentType(Type t)
    {
        // Object types other than mapped types are their own apparent types. Checking this here
        // keeps the common case cheap enough to inline.
        if ((t.flags & TypeFlags.Object) != 0 && (t.objectFlags & ObjectFlags.Mapped) == 0)
        {
            return t;
        }
        return getApparentTypeWorker(t);
    }

    internal Type getApparentTypeWorker(Type t)
    {
        var originalType = t;
        if ((t.flags & TypeFlags.Instantiable) != 0)
        {
            t = getBaseConstraintOfType(t);
            if (t == null)
            {
                t = unknownType;
            }
        }
        if ((t.objectFlags & ObjectFlags.Mapped) != 0)
        {
            return getApparentTypeOfMappedType(t);
        }
        if ((t.objectFlags & ObjectFlags.Reference) != 0 && t != originalType)
        {
            return getTypeWithThisArgument(t, originalType, false /*needsApparentType*/);
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return getApparentTypeOfIntersectionType(t, originalType);
        }
        if ((t.flags & TypeFlags.StringLike) != 0)
        {
            return globalStringType;
        }
        if ((t.flags & TypeFlags.NumberLike) != 0)
        {
            return globalNumberType;
        }
        if ((t.flags & TypeFlags.BigIntLike) != 0)
        {
            return getGlobalBigIntType();
        }
        if ((t.flags & TypeFlags.BooleanLike) != 0)
        {
            return globalBooleanType;
        }
        if ((t.flags & TypeFlags.ESSymbolLike) != 0)
        {
            return getGlobalESSymbolType();
        }
        if ((t.flags & TypeFlags.NonPrimitive) != 0)
        {
            return emptyObjectType;
        }
        if ((t.flags & TypeFlags.Index) != 0)
        {
            return stringNumberSymbolType;
        }
        if ((t.flags & TypeFlags.Unknown) != 0 && !strictNullChecks)
        {
            return emptyObjectType;
        }
        return t;
    }

    internal Type getApparentTypeOfMappedType(Type t)
    {
        var m = t.AsMappedType();
        if (m.resolvedApparentType == null)
        {
            m.resolvedApparentType = getResolvedApparentTypeOfMappedType(t);
        }
        return m.resolvedApparentType;
    }

    internal Type getResolvedApparentTypeOfMappedType(Type t)
    {
        var target = CoreUtil.OrElse(t.AsMappedType().target, t);
        var typeVariable = getHomomorphicTypeVariable(target);
        if (typeVariable != null && target.AsMappedType().declaration.NameType == null)
        {
            // We have a homomorphic mapped type or an instantiation of a homomorphic mapped type, i.e. a type
            // of the form { [P in keyof T]: X }. Obtain the modifiers type (the T of the keyof T), and if it is
            // another generic mapped type, recursively obtain its apparent type. Otherwise, obtain its base
            // constraint. Then, if every constituent of the base constraint is an array or tuple type, apply
            // this mapped type to the base constraint. It is safe to recurse when the modifiers type is a
            // mapped type because we protect again circular constraints in getTypeFromMappedTypeNode.
            var modifiersType = getModifiersTypeFromMappedType(t);
            Type baseConstraint;
            if (isGenericMappedType(modifiersType))
            {
                baseConstraint = getApparentTypeOfMappedType(modifiersType);
            }
            else
            {
                baseConstraint = getBaseConstraintOfType(modifiersType);
            }
            if (baseConstraint != null && everyType(baseConstraint, t => isArrayOrTupleType(t) || isArrayOrTupleOrIntersection(t)))
            {
                return instantiateType(target, prependTypeMapping(typeVariable, baseConstraint, t.AsMappedType().mapper));
            }
        }
        return t;
    }

    internal Type getApparentTypeOfIntersectionType(Type t, Type thisArgument)
    {
        if (t == thisArgument)
        {
            var d = t.AsIntersectionType();
            if (d.resolvedApparentType == null)
            {
                d.resolvedApparentType = getTypeWithThisArgument(t, thisArgument, true /*needApparentType*/);
            }
            return d.resolvedApparentType;
        }
        var key = new CachedTypeKey { kind = CachedTypeKind.ApparentType, typeId = thisArgument.id };
        var result = cachedTypes.GetValueOrDefault(key);
        if (result == null)
        {
            result = getTypeWithThisArgument(t, thisArgument, true /*needApparentType*/);
            cachedTypes[key] = result;
        }
        return result;
    }

    /**
     * Return the reduced form of the given type. For a union type, it is a union of the normalized constituent types.
     * For an intersection of types containing one or more mututally exclusive discriminant properties, it is 'never'.
     * For all other types, it is simply the type itself. Discriminant properties are considered mutually exclusive when
     * no constituent property has type 'never', but the intersection of the constituent property types is 'never'.
     */
    internal Type getReducedType(Type t)
    {
        // Only unions and intersections can reduce. Checking this here keeps the common case
        // cheap enough to inline.
        if ((t.flags & (TypeFlags.Union | TypeFlags.Intersection)) == 0)
        {
            return t;
        }
        return getReducedTypeWorker(t);
    }

    internal Type getReducedTypeWorker(Type t)
    {
        if ((t.flags & TypeFlags.Union) != 0)
        {
            if ((t.objectFlags & ObjectFlags.ContainsIntersections) != 0)
            {
                var cached = t.AsUnionType().resolvedReducedType;
                if (cached != null)
                {
                    return cached;
                }
                var reducedType = getReducedUnionType(t);
                t.AsUnionType().resolvedReducedType = reducedType;
                return reducedType;
            }
        }
        else if ((t.flags & TypeFlags.Intersection) != 0)
        {
            if ((t.objectFlags & ObjectFlags.IsNeverIntersectionComputed) == 0)
            {
                t.objectFlags |= ObjectFlags.IsNeverIntersectionComputed;
                if (!isMappingOfSameObjectType(t.Types()) && somePropertyReducesToNever(t))
                {
                    t.objectFlags |= ObjectFlags.IsNeverIntersection;
                }
            }
            if ((t.objectFlags & ObjectFlags.IsNeverIntersection) != 0)
            {
                return neverType;
            }
        }
        return t;
    }

    internal bool isMappingOfSameObjectType(Type[] types)
    {
        if (len(types) != 0 && (types[0].objectFlags & ObjectFlags.Mapped) != 0)
        {
            var firstType = getModifiersTypeFromMappedType(types[0]);
            if ((firstType.flags & TypeFlags.Object) != 0)
            {
                for (var i = 1; i < types.Length; i++)
                {
                    var t = types[i];
                    if ((t.objectFlags & ObjectFlags.Mapped) == 0 || getModifiersTypeFromMappedType(t) != firstType)
                    {
                        return false;
                    }
                }
                return true;
            }
        }
        return false;
    }

    internal bool somePropertyReducesToNever(Type t)
    {
        // Collect declaration counts for each property across all constituent types of the intersection.
        var counts = getTemporaryPropertyCounts();
        try
        {
            // Property names are unique within each constituent, so the first
            // constituent's names can be added without looking them up.
            var types = t.Types();
            foreach (var prop in getLayoutPropertiesOfType(types[0]) ?? [])
            {
                counts.AddNew(prop.Name());
            }
            for (var i = 1; i < types.Length; i++)
            {
                foreach (var prop in getLayoutPropertiesOfType(types[i]) ?? [])
                {
                    counts.Add(prop.Name());
                }
            }
            // Check if any property appears in more than one constituent type and reduces to 'never'.
            // Go in the order the properties were found so the combined properties are created in the same order every time.
            for (var i = 0; i < len(counts.entries); i++)
            {
                var e = counts.entries[i];
                if (e.count > 1)
                {
                    var prop = getPropertyOfUnionOrIntersectionType(t, e.name, true /*skipObjectFunctionPropertyAugment*/);
                    if (prop != null && isNeverReducedProperty(prop))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
        finally
        {
            releaseTemporaryPropertyCounts(counts);
        }
    }

    internal Type getReducedUnionType(Type unionType)
    {
        var reducedTypes = CoreUtil.SameMap(unionType.Types(), getReducedType);
        if (CoreUtil.Same<Type>(reducedTypes, unionType.Types()))
        {
            return unionType;
        }
        var reduced = getUnionType(reducedTypes);
        if ((reduced.flags & TypeFlags.Union) != 0)
        {
            reduced.AsUnionType().resolvedReducedType = reduced;
        }
        return reduced;
    }

    internal bool isNeverReducedProperty(Symbol prop) => isDiscriminantWithNeverType(prop) || isConflictingPrivateProperty(prop);

    internal Type getReducedApparentType(Type t)
    {
        // Since getApparentType may return a non-reduced union or intersection type, we need to perform
        // type reduction both before and after obtaining the apparent type. For example, given a type parameter
        // 'T extends A | B', the type 'T & X' becomes 'A & X | B & X' after obtaining the apparent type, and
        // that type may need further reduction to remove empty intersections.
        if ((t.flags & TypeFlags.Object) != 0 && (t.objectFlags & ObjectFlags.Mapped) == 0)
        {
            // Neither reduces nor has a different apparent type.
            return t;
        }
        return getReducedType(getApparentType(getReducedType(t)));
    }

    internal Diagnostic elaborateNeverIntersection(Diagnostic chain, Node node, Type t)
    {
        if ((t.flags & TypeFlags.Intersection) != 0 && (t.objectFlags & ObjectFlags.IsNeverIntersection) != 0)
        {
            var neverProp = CoreUtil.Find<Symbol>(getPropertiesOfUnionOrIntersectionType(t), isDiscriminantWithNeverType);
            if (neverProp != null)
            {
                return NewDiagnosticChainForNode(chain, node, Diagnostics.The_intersection_0_was_reduced_to_never_because_property_1_has_conflicting_types_in_some_constituents, typeToStringEx(t, null, TypeFormatFlags.NoTypeReduction, null), symbolToString(neverProp));
            }
            var privateProp = CoreUtil.Find<Symbol>(getPropertiesOfUnionOrIntersectionType(t), isConflictingPrivateProperty);
            if (privateProp != null)
            {
                return NewDiagnosticChainForNode(chain, node, Diagnostics.The_intersection_0_was_reduced_to_never_because_property_1_exists_in_multiple_constituents_and_is_private_in_some, typeToStringEx(t, null, TypeFormatFlags.NoTypeReduction, null), symbolToString(privateProp));
            }
        }
        return chain;
    }

    internal bool isDiscriminantWithNeverType(Symbol prop) =>
        // Return true for a synthetic non-optional property with non-uniform types, where at least one is
        // a literal type and none is never, that reduces to never.
        (prop.Flags() & SymbolFlags.Optional) == 0 && (prop.CheckFlags() & (CheckFlags.NonUniformAndLiteral | CheckFlags.HasNeverType)) == CheckFlags.NonUniformAndLiteral && (getTypeOfSymbol(prop).flags & TypeFlags.Never) != 0;
}

public static partial class CheckerUtil
{
    internal static bool isConflictingPrivateProperty(Symbol prop) =>
        // Return true for a synthetic property with multiple declarations, at least one of which is private.
        prop.ValueDeclaration() == null && (prop.CheckFlags() & CheckFlags.ContainsPrivate) != 0;
}

public sealed partial class Checker
{
    internal Type[] getTypeArguments(Type t)
    {
        var d = t.AsTypeReference();
        if (d.resolvedTypeArguments == null)
        {
            var n = d.target.AsInterfaceType();
            if (!pushTypeResolution(t, TypeSystemPropertyName.ResolvedTypeArguments))
            {
                return getTypeArguments_repeatErrorType(len(n.TypeParameters()));
            }
            Type[] typeArguments = null;
            var node = t.AsTypeReference().node;
            if (node != null)
            {
                switch (node.Kind)
                {
                    case Kind.TypeReference:
                        typeArguments = [.. n.OuterTypeParameters() ?? [], .. getEffectiveTypeArguments(node, n.LocalTypeParameters()) ?? []];
                        break;
                    case Kind.ArrayType:
                        typeArguments = [getTypeFromTypeNode(node.AsArrayTypeNode().ElementType)];
                        break;
                    case Kind.TupleType:
                        typeArguments = CoreUtil.Map<Node, Type>(node.Elements(), getTypeFromTypeNode);
                        break;
                    default:
                        throw new InvalidOperationException("Unhandled case in getTypeArguments");
                }
            }
            if (popTypeResolution())
            {
                if (d.resolvedTypeArguments == null)
                {
                    d.resolvedTypeArguments = instantiateTypes(typeArguments, d.mapper);
                }
            }
            else
            {
                if (d.resolvedTypeArguments == null)
                {
                    d.resolvedTypeArguments = getTypeArguments_repeatErrorType(len(n.TypeParameters()));
                }
                var errorNode = CoreUtil.IfElse(node != null, node, currentNode);
                if (d.target.symbol != null)
                {
                    error(errorNode, Diagnostics.Type_arguments_for_0_circularly_reference_themselves, symbolToString(d.target.symbol));
                }
                else
                {
                    error(errorNode, Diagnostics.Tuple_type_arguments_circularly_reference_themselves);
                }
            }
        }
        return d.resolvedTypeArguments;
    }

    // Go: slices.Repeat([]*Type{c.errorType}, n)
    private Type[] getTypeArguments_repeatErrorType(int n)
    {
        var result = new Type[n];
        Array.Fill(result, errorType);
        return result;
    }

    internal Type[] getEffectiveTypeArguments(Node node, Type[] typeParameters) =>
        fillMissingTypeArguments(CoreUtil.Map<Node, Type>(node.TypeArguments(), getTypeFromTypeNode), typeParameters, getMinTypeArgumentCount(typeParameters), AstUtil.IsInJSFile(node));

    // Gets the minimum number of type arguments needed to satisfy all non-optional type parameters.
    internal int getMinTypeArgumentCount(Type[] typeParameters)
    {
        var minTypeArgumentCount = 0;
        for (var i = 0; i < len(typeParameters); i++)
        {
            if (!hasTypeParameterDefault(typeParameters[i]))
            {
                minTypeArgumentCount = i + 1;
            }
        }
        return minTypeArgumentCount;
    }

    internal bool hasTypeParameterDefault(Type t) =>
        t.symbol != null && CoreUtil.Some<Node>(t.symbol.Declarations(), d =>
            AstUtil.IsTypeParameterDeclaration(d) && d.AsTypeParameterDeclaration().DefaultType != null);

    internal Type[] fillMissingTypeArguments(Type[] typeArguments, Type[] typeParameters, int minTypeArgumentCount, bool isJavaScriptImplicitAny)
    {
        var numTypeParameters = len(typeParameters);
        if (numTypeParameters == 0)
        {
            return null;
        }
        var numTypeArguments = len(typeArguments);
        if (isJavaScriptImplicitAny || numTypeArguments < numTypeParameters)
        {
            var result = new Type[numTypeParameters];
            // Go: copy(result, typeArguments) copies min(len) elements
            for (var i = 0; i < numTypeArguments && i < numTypeParameters; i++)
            {
                result[i] = typeArguments[i];
            }
            // Map invalid forward references in default types to the error type
            for (var i = numTypeArguments; i < numTypeParameters; i++)
            {
                result[i] = errorType;
            }
            var baseDefaultType = getDefaultTypeArgumentType(isJavaScriptImplicitAny);
            for (var i = numTypeArguments; i < numTypeParameters; i++)
            {
                var defaultType = getDefaultFromTypeParameter(typeParameters[i]);

                if (isJavaScriptImplicitAny && defaultType != null && (isTypeIdenticalTo(defaultType, unknownType) || isTypeIdenticalTo(defaultType, emptyObjectType)))
                {
                    defaultType = anyType;
                }

                if (defaultType != null)
                {
                    result[i] = instantiateType(defaultType, newTypeMapper(typeParameters, result));
                }
                else
                {
                    result[i] = baseDefaultType;
                }
            }
            return result;
        }
        return typeArguments;
    }

    internal Type getDefaultTypeArgumentType(bool isInJavaScriptFile)
    {
        if (isInJavaScriptFile)
        {
            return anyType;
        }
        return unknownType;
    }

    // Gets the default type for a type parameter. If the type parameter is the result of an instantiation,
    // this gets the instantiated default type of its target. If the type parameter has no default type or
    // the default is circular, `undefined` is returned.
    internal Type getDefaultFromTypeParameter(Type t)
    {
        if ((t.flags & TypeFlags.TypeParameter) == 0)
        {
            return null;
        }
        var defaultType = getResolvedTypeParameterDefault(t);
        if (defaultType != noConstraintType && defaultType != circularConstraintType)
        {
            return defaultType;
        }
        return null;
    }

    internal Type getResolvedTypeParameterDefault(Type t)
    {
        var d = t.AsTypeParameter();
        if (d.resolvedDefaultType == null)
        {
            if (d.target != null)
            {
                var targetDefault = getResolvedTypeParameterDefault(d.target);
                if (targetDefault != null)
                {
                    d.resolvedDefaultType = instantiateType(targetDefault, d.mapper);
                }
                else
                {
                    d.resolvedDefaultType = noConstraintType;
                }
            }
            else
            {
                // To block recursion, set the initial value to the resolvingDefaultType.
                d.resolvedDefaultType = resolvingDefaultType;
                var defaultType = noConstraintType;
                if (t.symbol != null)
                {
                    var defaultDeclaration = CoreUtil.FirstNonNil<Node, Node>(t.symbol.Declarations(), decl =>
                    {
                        if (AstUtil.IsTypeParameterDeclaration(decl))
                        {
                            return decl.AsTypeParameterDeclaration().DefaultType;
                        }
                        return null;
                    });
                    if (defaultDeclaration != null)
                    {
                        defaultType = getTypeFromTypeNode(defaultDeclaration);
                    }
                }
                if (d.resolvedDefaultType == resolvingDefaultType)
                {
                    // If we have not been called recursively, set the correct default type.
                    d.resolvedDefaultType = defaultType;
                }
            }
        }
        else if (d.resolvedDefaultType == resolvingDefaultType)
        {
            // If we are called recursively for this type parameter, mark the default as circular.
            d.resolvedDefaultType = circularConstraintType;
        }
        return d.resolvedDefaultType;
    }

    internal Type getDefaultOrUnknownFromTypeParameter(Type t)
    {
        var result = getDefaultFromTypeParameter(t);
        return CoreUtil.IfElse(result != null, result, unknownType);
    }

    internal Symbol[] getNamedMembers(SymbolTable members)
    {
        if (members.Len() == 0)
        {
            return null;
        }
        var result = new List<Symbol>(members.Len());
        foreach (var (id, symbol) in members.All())
        {
            if (isNamedMember(symbol, id))
            {
                result.Add(symbol);
            }
        }
        var array = result.ToArray();
        sortSymbols(array);
        return array;
    }

    internal bool isNamedMember(Symbol symbol, string id) => !isReservedMemberName(id) && symbolIsValue(symbol);

    internal bool symbolIsValue(Symbol symbol) => symbolIsValueEx(symbol, false /*includeTypeOnlyMembers*/);

    internal bool symbolIsValueEx(Symbol symbol, bool includeTypeOnlyMembers) =>
        (symbol.Flags() & SymbolFlags.Value) != 0 || (symbol.Flags() & SymbolFlags.Alias) != 0 &&
        (getSymbolFlagsEx(symbol, !includeTypeOnlyMembers, false /*excludeLocalMeanings*/) & SymbolFlags.Value) != 0;

    internal Type instantiateType(Type t, TypeMapper m) => instantiateTypeWithAlias(t, m, null /*alias*/);

    internal Type instantiateTypeWithAlias(Type t, TypeMapper m, TypeAlias alias)
    {
        // Check for type variables in the alias, so things like `type Brand<T> = number & {}` can potentially be copied with new alias type args, despite them being unreferenced.
        // This is the behavior most people using aliases expect, and prevents the cache from leaking type parameters outside their scope of validity.
        // tests/cases/compiler/declarationEmitArrowFunctionNoRenaming.ts contains an example of this, which previously only worked in strada via some input node reuse logic instead.
        if (t == null || m == null || !(couldContainTypeVariables(t) || (t.alias != null && len(t.alias.typeArguments) > 0 && CoreUtil.Some<Type>(t.alias.typeArguments, couldContainTypeVariables))))
        {
            return t;
        }
        if (len(instantiationStack) == 100 || instantiationCount >= 5_000_000)
        {
            // We have reached 100 recursive type instantiations, or 5M type instantiations caused by the same statement
            // or expression. There is a very high likelihood we're dealing with a combination of infinite generic types
            // that perpetually generate new type identities, so we stop the recursion here by yielding the error type.
            var tr = tracer;
            if (tr != null)
            {
                tr.Instant(EventTracing.Phase.CheckTypes, "instantiateType_DepthLimit", new Dictionary<string, object> { ["typeId"] = t.id, ["instantiationDepth"] = len(instantiationStack), ["instantiationCount"] = instantiationCount });
            }
            var circularTypeNames = getCircularTypeNames();
            if (len(circularTypeNames) == 1)
            {
                error(currentNode, Diagnostics.Instantiations_of_type_0_appear_infinitely_circular, circularTypeNames[0]);
            }
            else if (len(circularTypeNames) > 1)
            {
                error(currentNode, Diagnostics.Instantiations_of_the_following_types_appear_infinitely_circular_Colon_0, quotedAndCommaSeparated(circularTypeNames));
            }
            else
            {
                error(currentNode, Diagnostics.Type_instantiation_is_excessively_deep_and_possibly_infinite);
            }
            return errorType;
        }
        var index = findActiveMapper(m);
        if (index == -1)
        {
            // A newly pushed mapper has an empty cache, and the result is not cached below.
            pushActiveMapper(m);
        }
        else
        {
            var cachedType = activeTypeMappersCaches[index].get(t, alias);
            if (cachedType != null)
            {
                return cachedType;
            }
        }
        TotalInstantiationCount++;
        instantiationCount++;
        (instantiationStack ??= new()).Add(t);
        var result = instantiateTypeWorker(t, m, alias);
        if (index == -1)
        {
            popActiveMapper();
        }
        else
        {
            activeTypeMappersCaches[index].set(t, alias, result);
        }
        instantiationStack.RemoveLast();
        return result;
    }
}

public static partial class CheckerUtil
{
    internal static CacheHashKey getActiveMapperCacheKey(TypeId id) => new(0, id);

    // Without an alias the key is just the type ID, which avoids hashing. Hashed keys have
    // a nonzero high half with overwhelming probability, so the two kinds do not collide.
    internal static CacheHashKey getActiveMapperCacheKey(Type t, TypeAlias alias)
    {
        if (alias == null)
        {
            return getActiveMapperCacheKey(t.id);
        }
        var b = new keyBuilder();
        b.writeType(t);
        b.writeAlias(alias);
        return b.hash();
    }
}

public sealed partial class Checker
{
    internal string[] getCircularTypeNames()
    {
        var typeCounts = new Dictionary<Type, int>();
        List<string> circularTypeNames = null;
        foreach (var t in CoreUtil.AsSpan(instantiationStack))
        {
            typeCounts[t] = typeCounts.GetValueOrDefault(t) + 1;
            if (typeCounts[t] == 3)
            {
                var symbol = t.symbol;
                if (t.alias != null)
                {
                    symbol = t.alias.symbol;
                }
                // UTF16: Go tests the first byte against 0xFE (InternalSymbolNamePrefix); the prefix is U+FFFE here.
                if (symbol != null && len(symbol.Name()) != 0 && !symbol.Name().StartsWith(AstUtil.InternalSymbolNamePrefix, StringComparison.Ordinal))
                {
                    var name = SymbolToString(symbol);
                    if (circularTypeNames == null || !circularTypeNames.Contains(name))
                    {
                        (circularTypeNames ??= new()).Add(name);
                    }
                }
            }
        }
        return circularTypeNames?.ToArray();
    }

    internal void pushActiveMapper(TypeMapper mapper)
    {
        (activeMappers ??= new()).Add(mapper);

        var lastIndex = activeTypeMappersCachesLen;
        if (activeTypeMappersCaches.Length > lastIndex)
        {
            // The cap may contain an empty cache from popActiveMapper; reuse it.
            activeTypeMappersCachesLen = lastIndex + 1;
        }
        else
        {
            // Go: append grows the backing array, keeping the existing (by value) caches.
            Array.Resize(ref activeTypeMappersCaches, Math.Max(4, activeTypeMappersCaches.Length * 2));
            activeTypeMappersCaches[lastIndex] = default;
            activeTypeMappersCachesLen = lastIndex + 1;
        }
    }

    internal void popActiveMapper()
    {
        activeMappers.RemoveLast();

        // Clear the cache, but leave it in the list for later reuse.
        var lastIndex = activeTypeMappersCachesLen - 1;
        activeTypeMappersCaches[lastIndex].clear();
        activeTypeMappersCachesLen = lastIndex;
    }

    // Go: core.FindLastIndex(c.activeMappers, func(m *TypeMapper) bool { return m == mapper }), written out as the
    // loop: this runs on every instantiateType, and the predicate would be a delegate call per element.
    internal int findActiveMapper(TypeMapper mapper)
    {
        var activeMappers = CoreUtil.AsSpan(this.activeMappers);
        for (var i = activeMappers.Length - 1; i >= 0; i--)
        {
            if (activeMappers[i] == mapper)
            {
                return i;
            }
        }
        return -1;
    }

    internal void clearActiveMapperCaches()
    {
        for (var i = 0; i < activeTypeMappersCachesLen; i++)
        {
            activeTypeMappersCaches[i].clear();
        }
    }

    // Return true if the given type could possibly reference a type parameter for which
    // we perform type inference (i.e. a type parameter of a generic function). We cache
    // results for union and intersection types for performance reasons.
    internal bool couldContainTypeVariablesWorker(Type t)
    {
        if ((t.flags & TypeFlags.StructuredOrInstantiable) == 0)
        {
            return false;
        }
        var objectFlags = t.objectFlags;
        if ((objectFlags & ObjectFlags.CouldContainTypeVariablesComputed) != 0)
        {
            return (objectFlags & ObjectFlags.CouldContainTypeVariables) != 0;
        }
        var result = (t.flags & TypeFlags.Instantiable) != 0 ||
            (t.flags & TypeFlags.Object) != 0 && !isNonGenericTopLevelType(t) && ((objectFlags & ObjectFlags.Reference) != 0 && (t.AsTypeReference().node != null || CoreUtil.Some<Type>(getTypeArguments(t), couldContainTypeVariables)) ||
                (objectFlags & ObjectFlags.Anonymous) != 0 && t.symbol != null && (t.symbol.Flags() & (SymbolFlags.Function | SymbolFlags.Method | SymbolFlags.Class | SymbolFlags.TypeLiteral | SymbolFlags.ObjectLiteral)) != 0 && t.symbol.Declarations() != null && !isModuleWrapperSymbol(t.symbol) ||
                (objectFlags & (ObjectFlags.Mapped | ObjectFlags.ReverseMapped | ObjectFlags.ObjectRestType | ObjectFlags.InstantiationExpressionType)) != 0) ||
            (t.flags & TypeFlags.UnionOrIntersection) != 0 && (t.flags & TypeFlags.EnumLiteral) == 0 && !isNonGenericTopLevelType(t) && CoreUtil.Some<Type>(t.Types(), couldContainTypeVariables);
        t.objectFlags |= ObjectFlags.CouldContainTypeVariablesComputed | CoreUtil.IfElse(result, ObjectFlags.CouldContainTypeVariables, ObjectFlags.None);
        return result;
    }

    internal bool isNonGenericTopLevelType(Type t)
    {
        if (t.alias != null && len(t.alias.typeArguments) == 0)
        {
            var declaration = AstUtil.GetDeclarationOfKind(t.alias.symbol, Kind.TypeAliasDeclaration);
            if (declaration == null)
            {
                declaration = AstUtil.GetDeclarationOfKind(t.alias.symbol, Kind.JSTypeAliasDeclaration);
            }
            return declaration != null && AstUtil.FindAncestorOrQuit(declaration.Parent, n =>
            {
                switch (n.Kind)
                {
                    case Kind.SourceFile:
                        return FindAncestorResult.True;
                    case Kind.ModuleDeclaration:
                        return FindAncestorResult.False;
                }
                return FindAncestorResult.Quit;
            }) != null;
        }
        return false;
    }

    internal Type instantiateTypeWorker(Type t, TypeMapper m, TypeAlias alias)
    {
        var flags = t.flags;
        if ((flags & TypeFlags.TypeParameter) != 0)
        {
            return getMappedType(t, m);
        }
        if ((flags & TypeFlags.Object) != 0)
        {
            var objectFlags = t.objectFlags;
            if ((objectFlags & (ObjectFlags.Reference | ObjectFlags.Anonymous | ObjectFlags.Mapped)) != 0)
            {
                if ((objectFlags & ObjectFlags.Reference) != 0 && t.AsTypeReference().node == null)
                {
                    var resolvedTypeArguments = t.AsTypeReference().resolvedTypeArguments;
                    var newTypeArguments = instantiateChangedTypes(resolvedTypeArguments, m);
                    if (newTypeArguments == null)
                    {
                        return t;
                    }
                    var reference = createNormalizedTypeReference(t.Target(), newTypeArguments.AsSpan());
                    releaseTemporaryTypeSet(newTypeArguments);
                    return reference;
                }
                if ((objectFlags & ObjectFlags.ReverseMapped) != 0)
                {
                    return instantiateReverseMappedType(t, m);
                }
                return getObjectTypeInstantiation(t, m, alias);
            }
            return t;
        }
        if ((flags & TypeFlags.UnionOrIntersection) != 0)
        {
            var source = t;
            if ((t.flags & TypeFlags.Union) != 0)
            {
                var origin = t.AsUnionType().origin;
                if (origin != null && (origin.flags & TypeFlags.UnionOrIntersection) != 0)
                {
                    source = origin;
                }
            }
            var types = source.Types();
            var newTypes = instantiateChangedTypes(types, m);
            if (newTypes == null && alias.Symbol() == t.alias.Symbol())
            {
                return t;
            }
            if (alias == null)
            {
                alias = instantiateTypeAlias(t.alias, m);
            }
            var newTypesOrSame = newTypes == null ? types : newTypes.AsSpan();
            var result = (source.flags & TypeFlags.Intersection) != 0 ?
                getIntersectionTypeEx(newTypesOrSame, IntersectionFlags.None, alias) :
                getUnionTypeEx(newTypesOrSame, UnionReduction.Literal, alias, null /*origin*/);
            if (newTypes != null)
            {
                releaseTemporaryTypeSet(newTypes);
            }
            return result;
        }
        if ((flags & TypeFlags.Index) != 0)
        {
            return getIndexType(instantiateType(t.Target(), m));
        }
        if ((flags & TypeFlags.IndexedAccess) != 0)
        {
            if (alias == null)
            {
                alias = instantiateTypeAlias(t.alias, m);
            }
            var d = t.AsIndexedAccessType();
            return getIndexedAccessTypeEx(instantiateType(d.objectType, m), instantiateType(d.indexType, m), d.accessFlags, null /*accessNode*/, alias);
        }
        if ((flags & TypeFlags.TemplateLiteral) != 0)
        {
            var template = t.AsTemplateLiteralType();
            var newTypes = instantiateChangedTypes(template.types, m);
            var result = getTemplateLiteralType(template.texts, newTypes == null ? template.types : newTypes.AsSpan());
            if (newTypes != null)
            {
                releaseTemporaryTypeSet(newTypes);
            }
            return result;
        }
        if ((flags & TypeFlags.StringMapping) != 0)
        {
            return getStringMappingType(t.symbol, instantiateType(t.AsStringMappingType().target, m));
        }
        if ((flags & TypeFlags.Conditional) != 0)
        {
            return getConditionalTypeInstantiation(t, combineTypeMappers(t.AsConditionalType().mapper, m), false /*forConstraint*/, alias);
        }
        if ((flags & TypeFlags.Substitution) != 0)
        {
            var newBaseType = instantiateType(t.AsSubstitutionType().baseType, m);
            if (isNoInferType(t))
            {
                return getNoInferType(newBaseType);
            }
            var newConstraint = instantiateType(t.AsSubstitutionType().constraint, m);
            // A substitution type originates in the true branch of a conditional type and can be resolved
            // to just the base type in the same cases as the conditional type resolves to its true branch
            // (because the base type is then known to satisfy the constraint).
            if ((newBaseType.flags & TypeFlags.TypeVariable) != 0 && isGenericType(newConstraint))
            {
                return getSubstitutionType(newBaseType, newConstraint);
            }
            if ((newConstraint.flags & TypeFlags.AnyOrUnknown) != 0 || isTypeAssignableTo(getRestrictiveInstantiation(newBaseType), getRestrictiveInstantiation(newConstraint)))
            {
                return newBaseType;
            }
            if ((newBaseType.flags & TypeFlags.TypeVariable) != 0)
            {
                return getSubstitutionType(newBaseType, newConstraint);
            }
            return getIntersectionType([newConstraint, newBaseType]);
        }
        return t;
    }

    // Handles instantiation of the following object types:
    // AnonymousType (ObjectFlagsAnonymous|ObjectFlagsSingleSignatureType)
    // TypeReference with node != nil (ObjectFlagsReference)
    // InstantiationExpressionType (ObjectFlagsInstantiationExpressionType)
    // MappedType (ObjectFlagsMapped)
    internal Type getObjectTypeInstantiation(Type t, TypeMapper m, TypeAlias alias)
    {
        Node declaration;
        Type target;
        Type[] typeParameters;
        if ((t.objectFlags & ObjectFlags.Reference) != 0)
        {
            // Deferred type reference
            declaration = t.AsTypeReference().node;
        }
        else if ((t.objectFlags & ObjectFlags.InstantiationExpressionType) != 0)
        {
            declaration = t.AsInstantiationExpressionType().node;
        }
        else
        {
            declaration = t.symbol.Declarations()[0];
        }
        ref var links = ref typeNodeLinks.Get(declaration);
        if ((t.objectFlags & ObjectFlags.Reference) != 0)
        {
            // Deferred type reference
            target = links.resolvedType;
        }
        else if ((t.objectFlags & ObjectFlags.Instantiated) != 0)
        {
            target = t.Target();
        }
        else
        {
            target = t;
        }
        typeParameters = links.getOuterTypeParameters();
        if (typeParameters == null)
        {
            // The first time an anonymous type is instantiated we compute and store a list of the type
            // parameters that are in scope (and therefore potentially referenced). For type literals that
            // aren't the right hand side of a generic type alias declaration we optimize by reducing the
            // set of type parameters to those that are possibly referenced in the literal.
            typeParameters = getOuterTypeParameters(declaration, true /*includeThisTypes*/);
            if (len(target.alias.TypeArguments()) == 0)
            {
                if ((t.objectFlags & (ObjectFlags.Reference | ObjectFlags.InstantiationExpressionType)) != 0)
                {
                    // Captures passed as state (no closure allocated on every call of this function).
                    typeParameters = CoreUtil.Filter(typeParameters, (c: this, declaration), static (st, tp) => st.c.isTypeParameterPossiblyReferenced(tp, st.declaration));
                }
                else if ((target.symbol.Flags() & (SymbolFlags.Method | SymbolFlags.TypeLiteral)) != 0)
                {
                    typeParameters = CoreUtil.Filter(typeParameters, (c: this, t), static (st, tp) =>
                        CoreUtil.Some(st.t.symbol.Declarations(), (st.c, tp), static (st, d) => st.c.isTypeParameterPossiblyReferenced(st.tp, d)));
                }
            }
            if (typeParameters == null)
            {
                typeParameters = [];
            }
            links.setOuterTypeParameters(this, typeParameters);
        }
        if (len(typeParameters) == 0)
        {
            return t;
        }
        // We are instantiating an anonymous type that has one or more type parameters in scope. Apply the
        // mapper to the type parameters to produce the effective list of type arguments, and compute the
        // instantiation cache key from the type IDs of the type arguments.
        var typeArguments = getTemporaryTypeSet();
        foreach (var typeParameter in typeParameters)
        {
            typeArguments.add(mapTypeWithCompositeMapper(typeParameter, t.Mapper(), m));
        }
        // The alias, too, only gets an object if the instantiation is new. (Go calls instantiateTypeAlias here.)
        var aliasSymbol = alias.Symbol();
        var aliasTypeArguments = alias.TypeArguments();
        temporaryTypeSet newAliasTypeArguments = null;
        if (alias == null && t.alias != null)
        {
            aliasSymbol = t.alias.symbol;
            aliasTypeArguments = t.alias.typeArguments;
            newAliasTypeArguments = instantiateChangedTypes(aliasTypeArguments, m);
        }
        var data = target.AsObjectType();
        var key = getTypeInstantiationKey(typeArguments.AsSpan(), alias != null || t.alias != null, aliasSymbol,
            newAliasTypeArguments == null ? aliasTypeArguments : newAliasTypeArguments.AsSpan(), (t.objectFlags & ObjectFlags.SingleSignatureType) != 0);
        if (data.instantiations == null)
        {
            data.instantiations = new();
            // The identity instantiation isn't the declared type itself when the type is declared in a
            // distributive context, as instantiation maps distributed type parameters back to their
            // non-distributed form.
            if (!isInDistributiveContext(declaration, null /*symbol*/))
            {
                data.instantiations[getTypeInstantiationKey(typeParameters, target.alias, false)] = target;
            }
        }
        var result = data.instantiations.GetValueOrDefault(key);
        if (result == null)
        {
            var newAlias = alias;
            if (newAlias == null && t.alias != null)
            {
                newAlias = new TypeAlias { symbol = aliasSymbol, typeArguments = newAliasTypeArguments == null ? aliasTypeArguments : newAliasTypeArguments.AsSpan().ToArray() };
            }
            var newMapper = newTypeMapper(typeParameters, typeArguments.AsSpan());
            if ((target.objectFlags & ObjectFlags.SingleSignatureType) != 0 && m != null)
            {
                newMapper = combineTypeMappers(newMapper, m);
            }
            if ((target.objectFlags & ObjectFlags.Reference) != 0)
            {
                result = createDeferredTypeReference(t.Target(), t.AsTypeReference().node, newMapper, newAlias);
            }
            else if ((target.objectFlags & ObjectFlags.Mapped) != 0)
            {
                result = instantiateMappedType(target, typeParameters, newMapper, newAlias);
            }
            else
            {
                result = instantiateAnonymousType(target, newMapper, newAlias);
            }
            data.instantiations[key] = result;
            if ((result.flags & TypeFlags.ObjectFlagsType) != 0 && (result.objectFlags & ObjectFlags.CouldContainTypeVariablesComputed) == 0)
            {
                // if `result` is one of the object types we tried to make (it may not be, due to how `instantiateMappedType` works), we can carry forward the type variable containment check from the input type arguments
                var resultCouldContainObjectFlags = someIn(typeArguments.AsSpan(), couldContainTypeVariables);
                if ((result.objectFlags & ObjectFlags.CouldContainTypeVariablesComputed) == 0)
                {
                    if ((result.objectFlags & (ObjectFlags.Mapped | ObjectFlags.Anonymous | ObjectFlags.Reference)) != 0)
                    {
                        result.objectFlags |= ObjectFlags.CouldContainTypeVariablesComputed | CoreUtil.IfElse(resultCouldContainObjectFlags, ObjectFlags.CouldContainTypeVariables, ObjectFlags.None);
                    }
                    else
                    {
                        // If none of the type arguments for the outer type parameters contain type variables, it follows
                        // that the instantiated type doesn't reference type variables.
                        // Intrinsics have `CouldContainTypeVariablesComputed` pre-set, so this should only cover unions and intersections resulting from `instantiateMappedType`
                        result.objectFlags |= CoreUtil.IfElse(!resultCouldContainObjectFlags, ObjectFlags.CouldContainTypeVariablesComputed, ObjectFlags.None);
                    }
                }
            }
        }
        if (newAliasTypeArguments != null)
        {
            releaseTemporaryTypeSet(newAliasTypeArguments);
        }
        releaseTemporaryTypeSet(typeArguments);
        return result;
    }

    // C#-only: the visitor of isTypeParameterPossiblyReferenced (Go: a closure), and the type parameter that it looks for.
    private Visitor possibleReferenceVisitor;
    private Type possibleReferenceTo;

    internal bool isTypeParameterPossiblyReferenced(Type tp, Node node)
    {
        var saveTypeParameter = possibleReferenceTo;
        possibleReferenceTo = tp;
        var result = isTypeParameterPossiblyReferencedWorker(tp, node);
        possibleReferenceTo = saveTypeParameter;
        return result;
    }

    private bool isTypeParameterPossiblyReferencedWorker(Type tp, Node node)
    {
        possibleReferenceVisitor ??= containsReference;
        // If the type parameter doesn't have exactly one declaration, if there are intervening statement blocks
        // between the node and the type parameter declaration, if the node contains actual references to the
        // type parameter, or if the node contains type queries that we can't prove couldn't contain references to the type parameter,
        // we consider the type parameter possibly referenced.
        if (tp.symbol != null && len(tp.symbol.Declarations()) == 1)
        {
            var container = tp.symbol.Declarations()[0].Parent;
            for (var n = node; n != container; n = n.Parent)
            {
                if (n == null || AstUtil.IsBlock(n) || AstUtil.IsConditionalTypeNode(n) && containsReference(n.AsConditionalTypeNode().ExtendsType))
                {
                    return true;
                }
            }
            return containsReference(node);
        }
        return true;

        bool containsReference(Node node)
        {
            var tp = possibleReferenceTo;
            switch (node.Kind)
            {
                case Kind.ThisType:
                    return tp.AsTypeParameter().isThisType;
                case Kind.TypeReference:
                    // use worker because we're looking for === equality
                    if (!tp.AsTypeParameter().isThisType && len(node.TypeArguments()) == 0 && getSymbolFromTypeReference(node) == tp.symbol)
                    {
                        return true;
                    }
                    break;
                case Kind.TypeQuery:
                {
                    var entityName = node.AsTypeQueryNode().ExprName;
                    var firstIdentifier = AstUtil.GetFirstIdentifier(entityName);
                    if (!AstUtil.IsThisIdentifier(firstIdentifier))
                    {
                        var firstIdentifierSymbol = getResolvedSymbol(firstIdentifier);
                        var tpDeclaration = tp.symbol.Declarations()[0]; // There is exactly one declaration, otherwise `containsReference` is not called
                        Node tpScope = null;
                        if (AstUtil.IsTypeParameterDeclaration(tpDeclaration))
                        {
                            tpScope = tpDeclaration.Parent; // Type parameter is a regular type parameter, e.g. foo<T>
                        }
                        else if (tp.AsTypeParameter().isThisType)
                        {
                            tpScope = tpDeclaration; // Type parameter is the this type, and its declaration is the class declaration.
                        }
                        if (tpScope != null)
                        {
                            return CoreUtil.Some(firstIdentifierSymbol.Declarations(), tpScope, static (tpScope, d) => isNodeDescendantOf(d, tpScope)) ||
                                anyContainsReference(node.TypeArguments());
                        }
                    }
                    return true;
                }
                case Kind.MethodDeclaration:
                case Kind.MethodSignature:
                {
                    var returnType = node.Type();
                    return returnType == null && node.Body() != null ||
                        anyContainsReference(node.TypeParameters()) ||
                        anyContainsReference(node.Parameters()) ||
                        returnType != null && containsReference(returnType);
                }
            }
            return node.ForEachChild(possibleReferenceVisitor);
        }

        bool anyContainsReference(Node[] nodes)
        {
            foreach (var n in nodes ?? [])
            {
                if (containsReference(n))
                {
                    return true;
                }
            }
            return false;
        }
    }

    internal Type instantiateAnonymousType(Type t, TypeMapper m, TypeAlias alias)
    {
        var result = newObjectType(t.objectFlags & ~(ObjectFlags.CouldContainTypeVariablesComputed | ObjectFlags.CouldContainTypeVariables) | ObjectFlags.Instantiated, t.symbol);
        if ((t.objectFlags & ObjectFlags.Mapped) != 0)
        {
            result.AsMappedType().declaration = t.AsMappedType().declaration;
            // C.f. instantiateSignature
            var origTypeParameter = getTypeParameterFromMappedType(t);
            var freshTypeParameter = cloneTypeParameter(origTypeParameter);
            result.AsMappedType().typeParameter = freshTypeParameter;
            m = combineTypeMappers(newSimpleTypeMapper(origTypeParameter, freshTypeParameter), m);
            freshTypeParameter.AsTypeParameter().mapper = m;
        }
        else if ((t.objectFlags & ObjectFlags.InstantiationExpressionType) != 0)
        {
            result.AsInstantiationExpressionType().node = t.AsInstantiationExpressionType().node;
        }
        if (alias == null)
        {
            alias = instantiateTypeAlias(t.alias, m);
        }
        result.alias = alias;
        if (alias != null && len(alias.typeArguments) != 0)
        {
            result.objectFlags |= getPropagatingFlagsOfTypes(result.alias.typeArguments, TypeFlags.None);
        }
        var d = result.AsObjectType();
        d.target = t;
        d.mapper = m;
        return result;
    }

    internal Type getConditionalTypeInstantiation(Type t, TypeMapper mapper, bool forConstraint, TypeAlias alias)
    {
        var root = t.AsConditionalType().root;
        if (len(root.outerTypeParameters) != 0)
        {
            // We are instantiating a conditional type that has one or more type parameters in scope. Apply the
            // mapper to the type parameters to produce the effective list of type arguments, and compute the
            // instantiation cache key from the type IDs of the type arguments.
            var typeArguments = mapTypeParameters(root.outerTypeParameters, mapper);
            var key = getConditionalTypeKey(typeArguments.AsSpan(), alias, forConstraint);
            var result = root.instantiations?.GetValueOrDefault(key);
            if (result == null)
            {
                var newMapper = newTypeMapper(root.outerTypeParameters, typeArguments.AsSpan());
                var checkType = root.checkType;
                Type distributionType = null;
                if (root.isDistributive)
                {
                    distributionType = getReducedType(getMappedType(checkType, newMapper));
                }
                // Distributive conditional types are distributed over union types. For example, when the
                // distributive conditional type T extends U ? X : Y is instantiated with A | B for T, the
                // result is (A extends U ? X : Y) | (B extends U ? X : Y).
                if (distributionType != null && checkType != distributionType && (distributionType.flags & (TypeFlags.Union | TypeFlags.Never)) != 0)
                {
                    // The closure's captures are passed as state: a capturing lambda here would allocate its
                    // closure on every call of this function, cache hits included.
                    result = mapTypeWithAlias(distributionType, (c: this, root, checkType, newMapper, forConstraint),
                        static (st, t) => st.c.getConditionalType(st.root, prependTypeMapping(st.checkType, t, st.newMapper), st.forConstraint, null), alias);
                }
                else
                {
                    result = getConditionalType(root, newMapper, forConstraint, alias);
                }
                root.instantiations[key] = result;
            }
            releaseTemporaryTypeSet(typeArguments);
            return result;
        }
        return t;
    }

    // Go: core.Map(typeParameters, mapper.Map), into a borrowed set
    private temporaryTypeSet mapTypeParameters(Type[] typeParameters, TypeMapper mapper)
    {
        var typeArguments = getTemporaryTypeSet();
        foreach (var tp in typeParameters)
        {
            typeArguments.add(mapper.Map(tp));
        }
        return typeArguments;
    }

    internal Type cloneTypeParameter(Type tp)
    {
        var result = newTypeParameter(tp.symbol);
        result.AsTypeParameter().target = tp;
        return result;
    }

    internal Type getHomomorphicTypeVariable(Type t)
    {
        var constraintType = getActualTypeVariable(getConstraintTypeFromMappedType(t));
        if ((constraintType.flags & TypeFlags.Index) != 0)
        {
            var typeVariable = getActualTypeVariable(constraintType.AsIndexType().target);
            if ((typeVariable.flags & TypeFlags.TypeParameter) != 0)
            {
                return typeVariable;
            }
        }
        return null;
    }

    internal Type instantiateMappedType(Type t, Type[] typeParameters, TypeMapper m, TypeAlias alias)
    {
        // For a homomorphic mapped type { [P in keyof T]: X }, where T is some type variable, the mapping
        // operation depends on T as follows:
        // * If T is a primitive type no mapping is performed and the result is simply T.
        // * If T is a union type we distribute the mapped type over the union.
        // * If T is an array we map to an array where the element type has been transformed.
        // * If T is a tuple we map to a tuple where the element types have been transformed.
        // * If T is an intersection of array or tuple types we map to an intersection of transformed array or tuple types.
        // * Otherwise we map to an object type where the type of each property has been transformed.
        // For example, when T is instantiated to a union type A | B, we produce { [P in keyof A]: X } |
        // { [P in keyof B]: X }, and when when T is instantiated to a union type A | undefined, we produce
        // { [P in keyof A]: X } | undefined.
        var d = t.AsMappedType();
        var typeVariable = getHomomorphicTypeVariable(t);
        Func<Type, Type> instantiateConstituent = null;
        instantiateConstituent = s =>
        {
            if ((s.flags & (TypeFlags.AnyOrUnknown | TypeFlags.InstantiableNonPrimitive | TypeFlags.Object | TypeFlags.Intersection)) == 0 || s == wildcardType || isErrorType(s))
            {
                return s;
            }
            if (d.declaration.NameType == null)
            {
                if (isArrayType(s) || (s.flags & TypeFlags.Any) != 0 && findResolutionCycleStartIndex(typeVariable, TypeSystemPropertyName.ResolvedBaseConstraint) < 0 && hasArrayOrTypeTypeConstraint(typeVariable))
                {
                    return instantiateMappedArrayType(s, t, prependTypeMapping(typeVariable, s, m));
                }
                if (isTupleType(s))
                {
                    return instantiateMappedTupleType(s, t, typeVariable, m);
                }
                if (isArrayOrTupleOrIntersection(s))
                {
                    return getIntersectionType(CoreUtil.Map<Type, Type>(s.Types(), instantiateConstituent));
                }
            }
            return getMappedTypeConstituentInstantiation(t, typeParameters, typeVariable, s, m);
        };
        if (typeVariable != null)
        {
            var mappedTypeVariable = instantiateType(typeVariable, m);
            if (typeVariable != mappedTypeVariable)
            {
                return mapTypeWithAlias(getReducedType(mappedTypeVariable), instantiateConstituent, alias);
            }
        }
        // If the constraint type of the instantiation is the wildcard type, return the wildcard type.
        if (instantiateType(getConstraintTypeFromMappedType(t), m) == wildcardType)
        {
            return wildcardType;
        }
        return instantiateAnonymousType(t, m, alias);
    }

    // Returns the instantiation of the homomorphic mapped type t for a single constituent of its type variable.
    // The result is cached under the key getObjectTypeInstantiation computes when the result is itself instantiated,
    // such that instantiating it again yields the same type instead of a structurally identical duplicate. The key
    // is independent of any alias of the enclosing instantiation, since that alias doesn't propagate to constituents.
    internal Type getMappedTypeConstituentInstantiation(Type t, Type[] typeParameters, Type typeVariable, Type s, TypeMapper m)
    {
        var mapper = prependTypeMapping(typeVariable, s, m);
        if (mapper.Map(typeVariable) != s)
        {
            // When s is itself a type parameter mapped by m, the merged mapper maps the type variable to the mapping
            // of s. The result then differs from the instantiation for its key, so it isn't cached.
            return instantiateAnonymousType(t, mapper, null);
        }
        var alias = instantiateTypeAlias(t.alias, mapper);
        var typeArguments = mapTypeParameters(typeParameters, mapper);
        var key = getTypeInstantiationKey(typeArguments.AsSpan(), alias, false /*singleSignature*/);
        releaseTemporaryTypeSet(typeArguments);
        var data = t.AsObjectType();
        var result = data.instantiations?.GetValueOrDefault(key);
        if (result == null)
        {
            result = instantiateAnonymousType(t, mapper, alias);
            data.instantiations[key] = result;
        }
        return result;
    }

    internal bool hasArrayOrTypeTypeConstraint(Type typeVariable)
    {
        var constraint = getConstraintOfTypeParameter(typeVariable);
        return constraint != null && everyType(constraint, isArrayOrTupleType);
    }

    internal Type instantiateMappedArrayType(Type arrayType, Type mappedType, TypeMapper m)
    {
        var elementType = instantiateMappedTypeTemplate(mappedType, numberType, true /*isOptional*/, m);
        if (isErrorType(elementType))
        {
            return errorType;
        }
        return createArrayTypeEx(elementType, getModifiedReadonlyState(isReadonlyArrayType(arrayType), getMappedTypeModifiers(mappedType)));
    }

    internal Type instantiateMappedTupleType(Type tupleType, Type mappedType, Type typeVariable, TypeMapper m)
    {
        // We apply the mapped type's template type to each of the fixed part elements. For variadic elements, we
        // apply the mapped type itself to the variadic element type. For other elements in the variable part of the
        // tuple, we surround the element type with an array type and apply the mapped type to that. This ensures
        // that we get sequential property key types for the fixed part of the tuple, and property key type number
        // for the remaining elements. For example
        //
        //   type Keys<T> = { [K in keyof T]: K };
        //   type Foo<T extends any[]> = Keys<[string, string, ...T, string]>; // ["0", "1", ...Keys<T>, number]
        //
        var elementInfos = tupleType.TargetTupleType().elementInfos;
        var fixedLength = tupleType.TargetTupleType().fixedLength;
        var fixedMapper = m;
        if (fixedLength != 0)
        {
            fixedMapper = prependTypeMapping(typeVariable, tupleType, m);
        }
        var modifiers = getMappedTypeModifiers(mappedType);
        var elementTypes = getElementTypes(tupleType);
        var newElementTypes = new Type[len(elementTypes)];
        var newElementInfos = (TupleElementInfo[])elementInfos?.Clone();
        for (var i = 0; i < newElementTypes.Length; i++)
        {
            var e = elementTypes[i];
            var flags = elementInfos[i].flags;
            Type mapped;
            if (i < fixedLength)
            {
                mapped = instantiateMappedTypeTemplate(mappedType, getStringLiteralType(i.ToString(System.Globalization.CultureInfo.InvariantCulture)), (flags & ElementFlags.Optional) != 0, fixedMapper);
            }
            else if ((flags & ElementFlags.Variadic) != 0)
            {
                mapped = instantiateType(mappedType, prependTypeMapping(typeVariable, e, m));
            }
            else
            {
                mapped = getElementTypeOfArrayType(instantiateType(mappedType, prependTypeMapping(typeVariable, createArrayType(e), m)));
                if (mapped == null)
                {
                    mapped = unknownType;
                }
            }
            if ((modifiers & MappedTypeModifiers.IncludeOptional) != 0)
            {
                if ((flags & ElementFlags.Required) != 0)
                {
                    newElementInfos[i].flags = ElementFlags.Optional;
                }
            }
            else if ((modifiers & MappedTypeModifiers.ExcludeOptional) != 0)
            {
                if ((flags & ElementFlags.Optional) != 0)
                {
                    newElementInfos[i].flags = ElementFlags.Required;
                }
            }
            newElementTypes[i] = mapped;
        }
        var newReadonly = getModifiedReadonlyState(tupleType.TargetTupleType().@readonly, getMappedTypeModifiers(mappedType));
        if (CoreUtil.Contains<Type>(newElementTypes, errorType))
        {
            return errorType;
        }
        return createTupleTypeEx(newElementTypes, newElementInfos, newReadonly);
    }

    internal Type instantiateMappedTypeTemplate(Type t, Type key, bool isOptional, TypeMapper m)
    {
        var templateMapper = appendTypeMapping(m, getTypeParameterFromMappedType(t), key);
        var propType = instantiateType(getTemplateTypeFromMappedType(CoreUtil.OrElse(t.AsMappedType().target, t)), templateMapper);
        var modifiers = getMappedTypeModifiers(t);
        if (strictNullChecks && (modifiers & MappedTypeModifiers.IncludeOptional) != 0 && !maybeTypeOfKind(propType, TypeFlags.Undefined | TypeFlags.Void))
        {
            return getOptionalType(propType, true /*isProperty*/);
        }
        if (strictNullChecks && (modifiers & MappedTypeModifiers.ExcludeOptional) != 0 && isOptional)
        {
            return removeMissingOrUndefinedType(propType);
        }
        return propType;
    }
}

public static partial class CheckerUtil
{
    internal static bool getModifiedReadonlyState(bool state, MappedTypeModifiers modifiers)
    {
        if ((modifiers & MappedTypeModifiers.IncludeReadonly) != 0)
        {
            return true;
        }
        if ((modifiers & MappedTypeModifiers.ExcludeReadonly) != 0)
        {
            return false;
        }
        return state;
    }
}

public sealed partial class Checker
{
    internal Type getTypeParameterFromMappedType(Type t)
    {
        var m = t.AsMappedType();
        if (m.typeParameter == null)
        {
            m.typeParameter = getDeclaredTypeOfTypeParameter(getSymbolOfDeclaration(m.declaration.TypeParameter));
        }
        return m.typeParameter;
    }

    internal Type getConstraintTypeFromMappedType(Type t)
    {
        var m = t.AsMappedType();
        if (m.constraintType == null)
        {
            ReplacedTypes.Set(ref m.constraintType, CoreUtil.OrElse(getConstraintOfTypeParameter(getTypeParameterFromMappedType(t)), errorType));
        }
        return m.constraintType;
    }

    internal Type getNameTypeFromMappedType(Type t)
    {
        var m = t.AsMappedType();
        if (m.declaration.NameType == null)
        {
            return null;
        }
        if (m.nameType == null)
        {
            m.nameType = instantiateType(getTypeFromTypeNode(m.declaration.NameType), m.mapper);
        }
        return m.nameType;
    }

    internal Type getTemplateTypeFromMappedType(Type t)
    {
        var m = t.AsMappedType();
        if (m.templateType == null)
        {
            if (m.declaration.Type != null)
            {
                m.templateType = instantiateType(addOptionalityEx(getTypeFromTypeNode(m.declaration.Type) /*isProperty*/, true, (getMappedTypeModifiers(t) & MappedTypeModifiers.IncludeOptional) != 0), m.mapper);
            }
            else
            {
                m.templateType = errorType;
            }
        }
        return m.templateType;
    }

    internal bool isMappedTypeWithKeyofConstraintDeclaration(Type t)
    {
        var constraintDeclaration = getConstraintDeclarationForMappedType(t);
        return AstUtil.IsTypeOperatorNode(constraintDeclaration) && constraintDeclaration.AsTypeOperatorNode().Operator == Kind.KeyOfKeyword;
    }

    internal Node getConstraintDeclarationForMappedType(Type t) =>
        t.AsMappedType().declaration.TypeParameter.AsTypeParameterDeclaration().Constraint;

    internal Type getApparentMappedTypeKeys(Type nameType, Type targetType)
    {
        var modifiersType = getApparentType(getModifiersTypeFromMappedType(targetType));
        List<Type> mappedKeys = null;
        forEachMappedTypePropertyKeyTypeAndIndexSignatureKeyType(modifiersType, TypeFlags.StringOrNumberLiteralOrUnique, false, t =>
        {
            (mappedKeys ??= new()).Add(instantiateType(nameType, appendTypeMapping(targetType.Mapper(), getTypeParameterFromMappedType(targetType), t)));
        });
        return getUnionType(asSpan(mappedKeys));
    }

    // Go: c.instantiateType(nameType, appendTypeMapping(mapper, typeParameter, keyType)), for each key of a mapped type.
    //
    // C#-only: most `as` clauses are a conditional type that refers to the type parameter for the keys and to no other, such as
    // `[K in keyof T as K extends string ? K : never]`, and the same types are asked for their keys again and again: in type-fest a
    // third of all instantiations. For these the instantiations of the conditional type are asked right away, without mappers.
    private Type instantiateNameType(Type nameType, TypeMapper mapper, Type typeParameter, Type keyType)
    {
        var known = getKnownNameType(nameType, mapper, typeParameter, keyType, out var instantiations);
        if (known != null)
        {
#if DEBUG
            var (total, count) = (TotalInstantiationCount, instantiationCount);
            var result = instantiateType(nameType, appendTypeMapping(mapper, typeParameter, keyType));
            Debug.Assert(result == known && TotalInstantiationCount - total == instantiations && instantiationCount - count == instantiations);
#else
            TotalInstantiationCount += instantiations;
            instantiationCount += instantiations;
#endif
            return known;
        }
        return instantiateType(nameType, appendTypeMapping(mapper, typeParameter, keyType));
    }

    // The type that instantiateNameType has to return, if it exists already and nothing else has to be done to find it, and the
    // number of calls of instantiateTypeWorker on the way. Otherwise null.
    private Type getKnownNameType(Type nameType, TypeMapper mapper, Type typeParameter, Type keyType, out uint instantiations)
    {
        instantiations = 1;
        if ((nameType.flags & TypeFlags.Conditional) == 0 || nameType.AsConditionalType().mapper != null)
        {
            return null;
        }
        var root = nameType.AsConditionalType().root;
        if (len(root.outerTypeParameters) != 1 || root.instantiations == null || getNonDistributedTypeParameter(typeParameter) != typeParameter)
        {
            return null;
        }
        if (mapper == null)
        {
            // Declared: the conditional type refers to the type parameter itself.
            if (root.outerTypeParameters[0] != typeParameter)
            {
                return null;
            }
        }
        else
        {
            // Instantiated (see instantiateAnonymousType): the type parameter of the declaration is mapped to typeParameter, which
            // was made for this type, and that is instantiated with the second mapper, which cannot know it. That is one more
            // instantiation, unless the second mapper is active and has done it before.
            if (mapper.kind != TypeMapperKind.Composite)
            {
                return null;
            }
            var composite = castTypeMapper<CompositeTypeMapper>(mapper, TypeMapperKind.Composite);
            if (composite.m1.kind != TypeMapperKind.Simple)
            {
                return null;
            }
            var declared = castTypeMapper<SimpleTypeMapper>(composite.m1, TypeMapperKind.Simple);
            if (declared.source != root.outerTypeParameters[0] || declared.target != typeParameter || declared.source == typeParameter ||
                !leavesAsItIs(composite.m2, typeParameter) || findActiveMapper(composite.m2) != -1)
            {
                return null;
            }
            instantiations = 2;
        }
        // The two limits of instantiateTypeWithAlias
        if (len(instantiationStack) + (int)instantiations > 100 || instantiationCount + instantiations > 5_000_000)
        {
            return null;
        }
        return root.instantiations.GetValueOrDefault(getConditionalTypeKey(new ReadOnlySpan<Type>(ref keyType), null /*alias*/, false /*forConstraint*/));
    }

    // Whether mapper.Map(t) is t, and does not instantiate anything to find that out.
    private static bool leavesAsItIs(TypeMapper mapper, Type t)
    {
        switch (mapper.kind)
        {
            case TypeMapperKind.Simple:
            case TypeMapperKind.Array:
            case TypeMapperKind.ArrayToSingle:
                return mapper.Map(t) == t;
            case TypeMapperKind.Merged:
                var merged = castTypeMapper<MergedTypeMapper>(mapper, TypeMapperKind.Merged);
                return leavesAsItIs(merged.m1, t) && leavesAsItIs(merged.m2, t);
            case TypeMapperKind.Prepended:
                var prepended = castTypeMapper<PrependedTypeMapper>(mapper, TypeMapperKind.Prepended);
                return (t != prepended.source || prepended.target == t) && leavesAsItIs(prepended.mapper, t);
            case TypeMapperKind.Appended:
                var appended = castTypeMapper<AppendedTypeMapper>(mapper, TypeMapperKind.Appended);
                return (t != appended.source || appended.target == t) && leavesAsItIs(appended.mapper, t);
            default:
                return false;
        }
    }

    internal void forEachMappedTypePropertyKeyTypeAndIndexSignatureKeyType(Type t, TypeFlags include, bool stringsOnly, Action<Type> cb)
    {
        foreach (var prop in getPropertiesOfType(t) ?? [])
        {
            cb(getLiteralTypeFromProperty(prop, include, false));
        }
        if ((t.flags & TypeFlags.Any) != 0)
        {
            cb(stringType);
        }
        else
        {
            foreach (var info in getIndexInfosOfType(t) ?? [])
            {
                if (!stringsOnly || (info.keyType.flags & (TypeFlags.String | TypeFlags.TemplateLiteral)) != 0)
                {
                    cb(info.keyType);
                }
            }
        }
    }

    internal Type instantiateReverseMappedType(Type t, TypeMapper m)
    {
        var r = t.AsReverseMappedType();
        var innerMappedType = instantiateType(r.mappedType, m);
        if ((innerMappedType.objectFlags & ObjectFlags.Mapped) == 0)
        {
            return t;
        }
        var innerIndexType = instantiateType(r.constraintType, m);
        if ((innerIndexType.flags & TypeFlags.Index) == 0)
        {
            return t;
        }
        var instantiated = inferTypeForHomomorphicMappedType(instantiateType(r.source, m), innerMappedType, innerIndexType);
        if (instantiated != null)
        {
            return instantiated;
        }
        return t;
        // Nested invocation of `inferTypeForHomomorphicMappedType` or the `source` instantiated into something unmappable
    }

    internal TypeAlias instantiateTypeAlias(TypeAlias alias, TypeMapper m)
    {
        if (alias == null)
        {
            return null;
        }
        return new TypeAlias { symbol = alias.symbol, typeArguments = instantiateTypes(alias.typeArguments, m) };
    }

    /// <summary>
    /// instantiateTypes into a borrowed set, which the caller has to release, or null if no type changes.
    /// </summary>
    internal temporaryTypeSet instantiateChangedTypes(Type[] types, TypeMapper m)
    {
        for (var i = 0; i < len(types); i++)
        {
            var mapped = instantiateType(types[i], m);
            if (mapped != types[i])
            {
                var result = getTemporaryTypeSet();
                result.add(types.AsSpan(0, i));
                result.add(mapped);
                for (var j = i + 1; j < types.Length; j++)
                {
                    result.add(instantiateType(types[j], m));
                }
                return result;
            }
        }
        return null;
    }

    internal Type[] instantiateTypes(Type[] types, TypeMapper m) =>
        instantiateList(types, m, static (c, v, m) => c.instantiateType(v, m));

    internal Symbol[] instantiateSymbols(Symbol[] symbols, TypeMapper m) =>
        instantiateList(symbols, m, static (c, v, m) => c.instantiateSymbol(v, m));

    internal Signature[] instantiateSignatures(Signature[] signatures, TypeMapper m) =>
        instantiateList(signatures, m, static (c, v, m) => c.instantiateSignature(v, m));

    internal IndexInfo[] instantiateIndexInfos(IndexInfo[] indexInfos, TypeMapper m) =>
        instantiateList(indexInfos, m, static (c, v, m) => c.instantiateIndexInfo(v, m));

    internal T[] instantiateList<T>(T[] values, TypeMapper m, Func<Checker, T, TypeMapper, T> instantiator)
    {
        for (var i = 0; i < len(values); i++)
        {
            var value = values[i];
            var mapped = instantiator(this, value, m);
            if (!ReferenceEquals(mapped, value)) // Go: pointer comparison (every T is a pointer type)
            {
                var result = new T[values.Length];
                Array.Copy(values, result, i);
                var dst = result.AsSpan(); // span stores skip the covariant array-store check
                dst[i] = mapped;
                for (var j = i + 1; j < values.Length; j++)
                {
                    dst[j] = instantiator(this, values[j], m);
                }
                return result;
            }
        }
        return values;
    }

    internal Type tryGetTypeFromTypeNode(Node node)
    {
        var typeNode = node.Type();
        if (typeNode != null)
        {
            return getTypeFromTypeNode(typeNode);
        }
        return null;
    }

    internal Type getTypeFromTypeNode(Node node) => getConditionalFlowTypeOfType(getTypeFromTypeNodeWorker(node), node);

    internal Type getTypeFromTypeNodeWorker(Node node)
    {
        switch (node.Kind)
        {
            case Kind.AnyKeyword:
            case Kind.JSDocAllType:
                return anyType;
            case Kind.JSDocNonNullableType:
                return getTypeFromTypeNode(node.Type());
            case Kind.JSDocNullableType:
            {
                unsettledTypes++; // this kind, and the others below that count, are not in typeNodeLinks
                var t = getTypeFromTypeNode(node.Type());
                if (strictNullChecks)
                {
                    return getNullableType(t, TypeFlags.Null);
                }
                else
                {
                    return t;
                }
            }
            case Kind.JSDocVariadicType:
                unsettledTypes++;
                return createArrayType(getTypeFromTypeNode(node.AsJSDocVariadicType().Type));
            case Kind.JSDocOptionalType:
                unsettledTypes++;
                return addOptionality(getTypeFromTypeNode(node.Type()));
            case Kind.UnknownKeyword:
                return unknownType;
            case Kind.StringKeyword:
                return stringType;
            case Kind.NumberKeyword:
                return numberType;
            case Kind.BigIntKeyword:
                return bigintType;
            case Kind.BooleanKeyword:
                return booleanType;
            case Kind.SymbolKeyword:
                return esSymbolType;
            case Kind.VoidKeyword:
                return voidType;
            case Kind.UndefinedKeyword:
                return undefinedType;
            case Kind.NullKeyword:
                return nullType;
            case Kind.NeverKeyword:
                return neverType;
            case Kind.ObjectKeyword:
                return nonPrimitiveType;
            case Kind.IntrinsicKeyword:
                return intrinsicMarkerType;
            case Kind.ThisType:
            case Kind.ThisKeyword:
                return getTypeFromThisTypeNode(node);
            case Kind.LiteralType:
                return getTypeFromLiteralTypeNode(node);
            case Kind.TypeReference:
            case Kind.ExpressionWithTypeArguments:
                return getTypeFromTypeReference(node);
            case Kind.TypePredicate:
                if (node.AsTypePredicateNode().AssertsModifier != null)
                {
                    return voidType;
                }
                return booleanType;
            case Kind.TypeQuery:
                return getTypeFromTypeQueryNode(node);
            case Kind.ArrayType:
            case Kind.TupleType:
                return getTypeFromArrayOrTupleTypeNode(node);
            case Kind.OptionalType:
                unsettledTypes++;
                return getTypeFromOptionalTypeNode(node);
            case Kind.UnionType:
                return getTypeFromUnionTypeNode(node);
            case Kind.IntersectionType:
                return getTypeFromIntersectionTypeNode(node);
            case Kind.NamedTupleMember:
                return getTypeFromNamedTupleTypeNode(node);
            case Kind.ParenthesizedType:
                return getTypeFromTypeNode(node.Type());
            case Kind.RestType:
                return getTypeFromRestTypeNode(node);
            case Kind.FunctionType:
            case Kind.ConstructorType:
            case Kind.TypeLiteral:
                return getTypeFromTypeLiteralOrFunctionOrConstructorTypeNode(node);
            case Kind.TypeOperator:
                return getTypeFromTypeOperatorNode(node);
            case Kind.IndexedAccessType:
                return getTypeFromIndexedAccessTypeNode(node);
            case Kind.TemplateLiteralType:
                return getTypeFromTemplateTypeNode(node);
            case Kind.MappedType:
                return getTypeFromMappedTypeNode(node);
            case Kind.ConditionalType:
                return getTypeFromConditionalTypeNode(node);
            case Kind.InferType:
                return getTypeFromInferTypeNode(node);
            case Kind.ImportType:
                return getTypeFromImportTypeNode(node);
            case Kind.Identifier:
            case Kind.QualifiedName:
            case Kind.PropertyAccessExpression:
            {
                // These aren't valid TypeNodes, but we treat them as such because `IsPartOfTypeNode` returns `true` for them
                // when they name a type. Callers should first ensure the node is a type expression by calling `IsPartOfTypeNode`.
                unsettledTypes++;
                var symbol = getSymbolAtLocation(node, false /*ignoreErrors*/);
                if (symbol != null)
                {
                    return getDeclaredTypeOfSymbol(symbol);
                }
                return errorType;
            }
            default:
                return errorType;
        }
    }

    internal Type getTypeFromThisTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            links.resolvedType = getThisType(node);
        }
        return links.resolvedType;
    }

    internal Type getThisType(Node node)
    {
        var container = AstUtil.GetThisContainer(node /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/, false);
        if (container != null)
        {
            var parent = container.Parent;
            if (parent != null && (AstUtil.IsClassLike(parent) || AstUtil.IsInterfaceDeclaration(parent)))
            {
                if (!AstUtil.IsStatic(container) && (!AstUtil.IsConstructorDeclaration(container) || isNodeDescendantOf(node, container.Body())))
                {
                    return CoreUtil.Coalesce(getDeclaredTypeOfClassOrInterface(getSymbolOfDeclaration(parent)).AsInterfaceType().thisType, errorType);
                }
            }
        }
        error(node, Diagnostics.A_this_type_is_available_only_in_a_non_static_member_of_a_class_or_interface);
        return errorType;
    }

    internal Type getTypeFromLiteralTypeNode(Node node)
    {
        if (node.AsLiteralTypeNode().Literal.Kind == Kind.NullKeyword)
        {
            return nullType;
        }
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            links.resolvedType = getRegularTypeOfLiteralType(checkExpression(node.AsLiteralTypeNode().Literal));
        }
        return links.resolvedType;
    }

    internal Type getTypeFromTypeLiteralOrFunctionOrConstructorTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            // Deferred resolution of members is handled by resolveObjectTypeMembers
            var alias = getAliasForTypeNode(node);
            var sym = node.Symbol();
            if (sym == null || getMembersOfSymbol(sym).Len() == 0 && alias == null)
            {
                links.resolvedType = emptyTypeLiteralType;
            }
            else
            {
                var t = newObjectType(ObjectFlags.Anonymous, node.Symbol());
                t.alias = alias;
                links.resolvedType = t;
            }
        }
        return links.resolvedType;
    }
}

public sealed partial class Checker
{
    internal Type getTypeFromIndexedAccessTypeNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var objectType = getTypeFromTypeNode(node.AsIndexedAccessTypeNode().ObjectType);
            var indexType = getTypeFromTypeNode(node.AsIndexedAccessTypeNode().IndexType);
            var potentialAlias = getAliasForTypeNode(node);
            links.resolvedType = getIndexedAccessTypeEx(objectType, indexType, AccessFlags.None, node, potentialAlias);
        }
        return links.resolvedType;
    }

    internal Type getTypeFromTypeOperatorNode(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            var argType = node.Type();
            switch (node.AsTypeOperatorNode().Operator)
            {
                case Kind.KeyOfKeyword:
                    links.resolvedType = getIndexType(getTypeFromTypeNode(argType));
                    break;
                case Kind.UniqueKeyword:
                    if (argType.Kind == Kind.SymbolKeyword)
                    {
                        links.resolvedType = getESSymbolLikeTypeForNode(AstUtil.WalkUpParenthesizedTypes(node.Parent));
                    }
                    else
                    {
                        links.resolvedType = errorType;
                    }
                    break;
                case Kind.ReadonlyKeyword:
                    links.resolvedType = getTypeFromTypeNode(argType);
                    break;
                default:
                    throw new InvalidOperationException("Unhandled case in getTypeFromTypeOperatorNode");
            }
        }
        return links.resolvedType;
    }

    internal Type getESSymbolLikeTypeForNode(Node node)
    {
        if (isValidESSymbolDeclaration(node))
        {
            var symbol = getSymbolOfNode(node);
            if (symbol != null)
            {
                var uniqueType = uniqueESSymbolTypes.GetValueOrDefault(symbol);
                if (uniqueType == null)
                {
                    var b = new System.Text.StringBuilder();
                    b.Append(AstUtil.InternalSymbolNamePrefix);
                    b.Append('@');
                    b.Append(symbol.Name());
                    b.Append('@');
                    b.Append(((ulong)AstUtil.GetSymbolId(symbol)).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    uniqueType = newUniqueESSymbolType(symbol, b.ToString());
                    uniqueESSymbolTypes[symbol] = uniqueType;
                }
                return uniqueType;
            }
        }
        return esSymbolType;
    }

    internal Type getTypeFromTypeReference(Node node)
    {
        ref var links = ref typeNodeLinks.Get(node);
        if (links.resolvedType == null)
        {
            // Cache both the resolved symbol and the resolved type. The resolved symbol is needed when we check the
            // type reference in checkTypeReferenceNode.
            // handle LS queries on the `const` in `x as const` by resolving to the type of `x`
            if (isConstTypeReference(node) && AstUtil.IsAssertionExpression(node.Parent))
            {
                links.resolvedType = checkExpressionCached(node.Parent.Expression());
            }
            else
            {
                var t = getIntendedTypeFromJSDocTypeReference(node);
                if (t != null)
                {
                    links.resolvedType = t;
                }
                else
                {
                    links.resolvedType = getDistributedTypeParameter(node, getTypeReferenceType(node, getSymbolFromTypeReference(node)));
                }
            }
        }
        return links.resolvedType;
    }

    internal Type getDistributedTypeParameter(Node node, Type t)
    {
        if ((t.flags & TypeFlags.TypeParameter) != 0 && !t.AsTypeParameter().isDistributed && isInDistributiveContext(node, t.symbol))
        {
            // If node is contained in a distributive conditional type for the given type parameter,
            // return the distributed form of the type parameter.
            return getDistributedTypeFromTypeParameter(t);
        }
        return t;
    }

    // Returns true if the node is, or is contained in, a distributive conditional type for the given type
    // parameter symbol, or for any type parameter when symbol is nil. Types declared in such a context may
    // reference distributed type parameters, so their identity instantiation isn't the declared type itself
    // (instantiation maps distributed type parameters back to their non-distributed form).
    internal bool isInDistributiveContext(Node node, Symbol symbol)
    {
        for (var n = node; n != null && !AstUtil.IsStatement(n); n = n.Parent)
        {
            if (AstUtil.IsConditionalTypeNode(n))
            {
                var checkTypeNode = n.AsConditionalTypeNode().CheckType;
                if (isSimpleIdentifierTypeReference(checkTypeNode))
                {
                    var s = getSymbolFromTypeReference(checkTypeNode);
                    if (s != null && (s.Flags() & SymbolFlags.TypeParameter) != 0 && (symbol == null || s == symbol))
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    internal Type getDistributedTypeFromTypeParameter(Type t)
    {
        var tp = t.AsTypeParameter();
        if (tp.distributedType == null)
        {
            tp.distributedType = newTypeParameter(t.symbol);
            tp.distributedType.AsTypeParameter().isDistributed = true;
            tp.distributedType.AsTypeParameter().constraint = t;
        }
        return tp.distributedType;
    }

    // Returns the given conditional type with references to the distributed form of its check type parameter
    // mapped back to the non-distributed form. This is the identity instantiation of the conditional type,
    // which is cached in the instantiation map of the conditional type's root.
    internal Type getNonDistributedConditionalType(Type t)
    {
        var checkType = t.AsConditionalType().checkType;
        var typeParameter = getNonDistributedTypeParameter(checkType);
        if (typeParameter == checkType)
        {
            return t;
        }
        var key = new CachedTypeKey { kind = CachedTypeKind.NonDistributedConditionalType, typeId = t.id };
        var cached = cachedTypes.GetValueOrDefault(key);
        if (cached != null)
        {
            return cached;
        }
        var result = instantiateType(t, newSimpleTypeMapper(typeParameter, typeParameter));
        Debug.Assert((result.flags & TypeFlags.Conditional) != 0, "Identity instantiation of a conditional type should remain deferred");
        cachedTypes[key] = result;
        return result;
    }
}

public static partial class CheckerUtil
{
    internal static Type getNonDistributedTypeParameter(Type t)
    {
        if ((t.flags & TypeFlags.TypeParameter) != 0 && t.AsTypeParameter().isDistributed)
        {
            return t.AsTypeParameter().constraint;
        }
        return t;
    }

    internal static bool isSimpleIdentifierTypeReference(Node node) =>
        AstUtil.IsTypeReferenceNode(node) && AstUtil.IsIdentifier(node.AsTypeReferenceNode().TypeName) && node.TypeArgumentList() == null;

    // isHeritageTypeReference reports whether node names the class or interface
    // in a heritage clause or a JSDoc @augments or @implements tag.
    internal static bool isHeritageTypeReference(Node node) =>
        AstUtil.IsHeritageClause(node.Parent) || AstUtil.IsJSDocAugmentsTag(node.Parent) || AstUtil.IsJSDocImplementsTag(node.Parent);
}

public sealed partial class Checker
{
    internal Type getIntendedTypeFromJSDocTypeReference(Node node)
    {
        if ((node.Flags & NodeFlags.JSDoc) != 0 && AstUtil.IsTypeReferenceNode(node) && !isHeritageTypeReference(node))
        {
            var typeName = node.AsTypeReferenceNode().TypeName;
            if (AstUtil.IsIdentifier(typeName))
            {
                var typeArgs = node.TypeArguments();
                switch (typeName.Text())
                {
                    case "String":
                        checkNoTypeArguments(node, null);
                        return stringType;
                    case "Number":
                        checkNoTypeArguments(node, null);
                        return numberType;
                    case "BigInt":
                        checkNoTypeArguments(node, null);
                        return bigintType;
                    case "Boolean":
                        checkNoTypeArguments(node, null);
                        return booleanType;
                    case "Void":
                        checkNoTypeArguments(node, null);
                        return voidType;
                    case "Undefined":
                        checkNoTypeArguments(node, null);
                        return undefinedType;
                    case "Null":
                        checkNoTypeArguments(node, null);
                        return nullType;
                    case "Function":
                    case "function":
                        checkNoTypeArguments(node, null);
                        return globalFunctionType;
                    case "array":
                        if (len(typeArgs) == 0 && !noImplicitAny)
                        {
                            return anyArrayType;
                        }
                        break;
                    case "promise":
                        if (len(typeArgs) == 0 && !noImplicitAny)
                        {
                            return createPromiseType(anyType);
                        }
                        break;
                    case "Object":
                        if (len(typeArgs) == 2)
                        {
                            var recordSymbol = getGlobalRecordSymbol();
                            if (recordSymbol != null)
                            {
                                var indexType = getTypeFromTypeNode(typeArgs[0]);
                                if (isValidIndexKeyType(indexType))
                                {
                                    return getTypeAliasInstantiation(recordSymbol, [indexType, getTypeFromTypeNode(typeArgs[1])], null);
                                }
                            }
                            return anyType;
                        }
                        if (!noImplicitAny)
                        {
                            checkNoTypeArguments(node, null);
                            return anyType;
                        }
                        break;
                }
            }
        }
        return null;
    }

    internal Symbol getSymbolFromTypeReference(Node node)
    {
        ref var links = ref symbolNodeLinks.Get(node);
        if (links.resolvedSymbol == null)
        {
            // The `const` in a `const` assertion resolves to nothing; resolveName knows not to
            // report an error for it, so no special-casing is needed here.
            links.resolvedSymbol = resolveTypeReferenceName(node, SymbolFlags.Type, false /*ignoreErrors*/);
        }
        return links.resolvedSymbol;
    }

    internal Symbol resolveTypeReferenceName(Node typeReference, SymbolFlags meaning, bool ignoreErrors)
    {
        var name = getTypeReferenceName(typeReference);
        if (name == null)
        {
            return unknownSymbol;
        }
        var symbol = resolveEntityName(name, meaning, ignoreErrors, false /*dontResolveAlias*/, null /*location*/);
        if (symbol != null && symbol != unknownSymbol)
        {
            return symbol;
        }
        if (ignoreErrors)
        {
            return unknownSymbol;
        }
        return getUnresolvedSymbolForEntityName(name);
    }

    internal Symbol getUnresolvedSymbolForEntityName(Node name)
    {
        Node identifier;
        switch (name.Kind)
        {
            case Kind.QualifiedName:
                identifier = name.AsQualifiedName().Right;
                break;
            case Kind.PropertyAccessExpression:
                identifier = name.Name();
                break;
            default:
                identifier = name;
                break;
        }
        var text = identifier.Text();
        if (text != "")
        {
            Symbol parentSymbol = null;
            switch (name.Kind)
            {
                case Kind.QualifiedName:
                    parentSymbol = getUnresolvedSymbolForEntityName(name.AsQualifiedName().Left);
                    break;
                case Kind.PropertyAccessExpression:
                    parentSymbol = getUnresolvedSymbolForEntityName(name.Expression());
                    break;
            }
            string path;
            if (parentSymbol != null)
            {
                path = getSymbolPath(parentSymbol) + "." + text;
            }
            else
            {
                path = text;
            }
            var result = unresolvedSymbols.GetValueOrDefault(path);
            if (result == null)
            {
                result = newSymbolEx(SymbolFlags.TypeAlias, text, CheckFlags.Unresolved);
                unresolvedSymbols[path] = result;
                result.SetParent(parentSymbol);
                typeAliasLinks.Get(result).declaredType = unresolvedType;
            }
            return result;
        }
        return unknownSymbol;
    }
}

public static partial class CheckerUtil
{
    internal static string getSymbolPath(Symbol symbol)
    {
        if (symbol.Parent() != null)
        {
            return getSymbolPath(symbol.Parent()) + "." + symbol.Name();
        }
        return symbol.Name();
    }
}

public sealed partial class Checker
{
    internal Type getTypeReferenceType(Node node, Symbol symbol)
    {
        if (symbol == unknownSymbol)
        {
            return errorType;
        }
        if ((symbol.Flags() & (SymbolFlags.Class | SymbolFlags.Interface)) != 0)
        {
            return getTypeFromClassOrInterfaceReference(node, symbol);
        }
        if ((symbol.Flags() & SymbolFlags.TypeAlias) != 0)
        {
            return getTypeFromTypeAliasReference(node, symbol);
        }
        // Get type from reference to named type that cannot be generic (enum or type parameter)
        var res = tryGetDeclaredTypeOfSymbol(symbol);
        if (res != null && checkNoTypeArguments(node, symbol))
        {
            return getRegularTypeOfLiteralType(res);
        }

        // !!! Resolving values as types for JS
        return errorType;
    }

    /**
     * Get type from type-reference that reference to class or interface
     */
    internal Type getTypeFromClassOrInterfaceReference(Node node, Symbol symbol)
    {
        var t = getDeclaredTypeOfClassOrInterface(getMergedSymbol(symbol));
        var d = t.AsInterfaceType();
        var typeParameters = d.LocalTypeParameters();
        if (len(typeParameters) != 0)
        {
            var numTypeArguments = len(node.TypeArguments());
            var minTypeArgumentCount = getMinTypeArgumentCount(typeParameters);
            var isJs = AstUtil.IsInJSFile(node);
            var isJsImplicitAny = !noImplicitAny && isJs;
            if (!isJsImplicitAny && (numTypeArguments < minTypeArgumentCount || numTypeArguments > typeParameters.Length))
            {
                Message message;

                var missingAugmentsTag = isJs && AstUtil.IsExpressionWithTypeArguments(node);
                if (missingAugmentsTag)
                {
                    message = Diagnostics.Expected_0_type_arguments_provide_these_with_an_extends_tag;
                    if (minTypeArgumentCount < typeParameters.Length)
                    {
                        message = Diagnostics.Expected_0_1_type_arguments_provide_these_with_an_extends_tag;
                    }
                }
                else
                {
                    message = Diagnostics.Generic_type_0_requires_1_type_argument_s;
                    if (minTypeArgumentCount < typeParameters.Length)
                    {
                        message = Diagnostics.Generic_type_0_requires_between_1_and_2_type_arguments;
                    }
                }
                var typeStr = TypeToStringEx(t, null /*enclosingDeclaration*/, TypeFormatFlags.WriteArrayAsGenericType, null);
                error(node, message, typeStr, minTypeArgumentCount, typeParameters.Length);
                if (!isJs)
                {
                    // TODO: Adopt same permissive behavior in TS as in JS to reduce follow-on editing experience failures (requires editing fillMissingTypeArguments)
                    return errorType;
                }
            }
            if (node.Kind == Kind.TypeReference && isDeferredTypeReferenceNode(node, numTypeArguments != typeParameters.Length))
            {
                return createDeferredTypeReference(t, node, null /*mapper*/, null /*alias*/);
            }
            // In a type reference, the outer type parameters of the referenced class or interface are automatically
            // supplied as type arguments and the type reference only specifies arguments for the local type parameters
            // of the class or interface.
            var localTypeArguments = fillMissingTypeArguments(getTypeArgumentsFromNode(node), typeParameters, minTypeArgumentCount, isJs);
            Type[] typeArguments = [.. d.OuterTypeParameters() ?? [], .. localTypeArguments ?? []];
            return createTypeReferenceEx(t, typeArguments, ObjectFlags.FromTypeNode);
        }
        if (checkNoTypeArguments(node, symbol))
        {
            return t;
        }
        return errorType;
    }

    internal Type[] getTypeArgumentsFromNode(Node node) => CoreUtil.Map<Node, Type>(node.TypeArguments(), getTypeFromTypeNode);

    internal bool checkNoTypeArguments(Node node, Symbol symbol)
    {
        if (len(node.TypeArguments()) != 0)
        {
            string typeName;
            if (symbol != null)
            {
                typeName = symbolToString(symbol);
            }
            else
            {
                typeName = Scanning.ScannerUtil.DeclarationNameToString(node.AsTypeReferenceNode().TypeName);
            }
            error(node, Diagnostics.Type_0_is_not_generic, typeName);
            return false;
        }
        return true;
    }

    // Return true if the given type reference node is directly aliased or if it needs to be deferred
    // because it is possibly contained in a circular chain of eagerly resolved types.
    internal bool isDeferredTypeReferenceNode(Node node, bool hasDefaultTypeArguments)
    {
        if (getAliasSymbolForTypeNode(node) != null)
        {
            return true;
        }
        if (isResolvedByTypeAlias(node))
        {
            switch (node.Kind)
            {
                case Kind.ArrayType:
                    return mayResolveTypeAlias(node.AsArrayTypeNode().ElementType);
                case Kind.TupleType:
                    return CoreUtil.Some<Node>(node.Elements(), mayResolveTypeAlias);
                case Kind.TypeReference:
                    return hasDefaultTypeArguments || CoreUtil.Some<Node>(node.TypeArguments(), mayResolveTypeAlias);
            }
            throw new InvalidOperationException("Unhandled case in isDeferredTypeReferenceNode");
        }
        return false;
    }

    // Return true when the given node is transitively contained in type constructs that eagerly
    // resolve their constituent types. We include SyntaxKind.TypeReference because type arguments
    // of type aliases are eagerly resolved.
    internal bool isResolvedByTypeAlias(Node node)
    {
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.ParenthesizedType:
            case Kind.NamedTupleMember:
            case Kind.TypeReference:
            case Kind.UnionType:
            case Kind.IntersectionType:
            case Kind.IndexedAccessType:
            case Kind.ConditionalType:
            case Kind.TypeOperator:
            case Kind.ArrayType:
            case Kind.TupleType:
                return isResolvedByTypeAlias(parent);
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                return true;
        }
        return false;
    }

    // Return true if resolving the given node (i.e. getTypeFromTypeNode) possibly causes resolution
    // of a type alias.
    internal bool mayResolveTypeAlias(Node node)
    {
        switch (node.Kind)
        {
            case Kind.TypeReference:
                return (resolveTypeReferenceName(node, SymbolFlags.Type, false).Flags() & SymbolFlags.TypeAlias) != 0;
            case Kind.TypeQuery:
                return true;
            case Kind.TypeOperator:
                return node.AsTypeOperatorNode().Operator != Kind.UniqueKeyword && mayResolveTypeAlias(node.Type());
            case Kind.ParenthesizedType:
            case Kind.OptionalType:
            case Kind.NamedTupleMember:
                return mayResolveTypeAlias(node.Type());
            case Kind.RestType:
                return node.Type().Kind != Kind.ArrayType || mayResolveTypeAlias(node.Type().AsArrayTypeNode().ElementType);
            case Kind.UnionType:
                return CoreUtil.Some<Node>(node.AsUnionTypeNode().Types.Nodes, mayResolveTypeAlias);
            case Kind.IntersectionType:
                return CoreUtil.Some<Node>(node.AsIntersectionTypeNode().Types.Nodes, mayResolveTypeAlias);
            case Kind.IndexedAccessType:
                return mayResolveTypeAlias(node.AsIndexedAccessTypeNode().ObjectType) || mayResolveTypeAlias(node.AsIndexedAccessTypeNode().IndexType);
            case Kind.ConditionalType:
                return mayResolveTypeAlias(node.AsConditionalTypeNode().CheckType) || mayResolveTypeAlias(node.AsConditionalTypeNode().ExtendsType) ||
                    mayResolveTypeAlias(node.AsConditionalTypeNode().TrueType) || mayResolveTypeAlias(node.AsConditionalTypeNode().FalseType);
        }
        return false;
    }

    internal Type createNormalizedTypeReference(Type target, ReadOnlySpan<Type> typeArguments)
    {
        if ((target.objectFlags & ObjectFlags.Tuple) != 0)
        {
            return createNormalizedTupleType(target, typeArguments);
        }
        return createTypeReference(target, typeArguments);
    }

    internal Type createNormalizedTupleTypeEx(Type target, ReadOnlySpan<Type> elementTypes, ObjectFlags objectFlags)
    {
        var d = target.AsTupleType();
        if ((d.combinedFlags & ElementFlags.NonRequired) == 0)
        {
            // No need to normalize when we only have regular required elements
            return createTypeReferenceEx(target, elementTypes, objectFlags);
        }
        if ((d.combinedFlags & ElementFlags.Variadic) != 0)
        {
            for (var i = 0; i < elementTypes.Length; i++)
            {
                var e = elementTypes[i];
                if (i < len(d.elementInfos) && (d.elementInfos[i].flags & ElementFlags.Variadic) != 0 && (e.flags & (TypeFlags.Never | TypeFlags.Union)) != 0)
                {
                    // Transform [A, ...(X | Y | Z)] into [A, ...X] | [A, ...Y] | [A, ...Z]
                    var checkTypes = getTemporaryTypeSet();
                    for (var j = 0; j < elementTypes.Length; j++)
                    {
                        checkTypes.add(j < len(d.elementInfos) && (d.elementInfos[j].flags & ElementFlags.Variadic) != 0 ? elementTypes[j] : unknownType);
                    }
                    var ok = checkCrossProductUnion(checkTypes.AsSpan());
                    releaseTemporaryTypeSet(checkTypes);
                    if (ok)
                    {
                        // Captures passed as state: closures over the parameters would be allocated on every call.
                        return mapType(e, (c: this, target, elementTypes: elementTypes.ToArray(), index: i, objectFlags), static (st, t) => st.c.createNormalizedTupleTypeEx(st.target, CoreUtil.ReplaceElement<Type>(st.elementTypes, st.index, t), st.objectFlags));
                    }
                }
            }
        }
        // We have optional, rest, or variadic elements that may need normalizing. Normalization ensures that all variadic
        // elements are generic and that the tuple type has one of the following layouts, disregarding variadic elements:
        // (1) Zero or more required elements, followed by zero or more optional elements, followed by zero or one rest element.
        // (2) Zero or more required elements, followed by a rest element, followed by zero or more required elements.
        // In either layout, zero or more generic variadic elements may be present at any location.
        // Note that the element types may contain an extra 'this' type argument that we want to ignore during normalization
        // and then just append to the normalized element types.
        // The normalizer and its lists are borrowed like a temporaryTypeSet: most tuple types exist already.
        var n = freeTupleNormalizers ?? new TupleNormalizer();
        freeTupleNormalizers = n.next;
        var result = createNormalizedTupleType(n, d, elementTypes, objectFlags);
        n.types.reset();
        n.infos.Clear();
        n.next = freeTupleNormalizers;
        freeTupleNormalizers = n;
        return result;
    }

    // n is a borrowed normalizer with empty lists.
    private Type createNormalizedTupleType(TupleNormalizer n, TupleType d, ReadOnlySpan<Type> elementTypes, ObjectFlags objectFlags)
    {
        var infoCount = len(d.elementInfos);
        if (!n.normalize(this, elementTypes[..infoCount], d.elementInfos))
        {
            return errorType;
        }
        if (elementTypes.Length > infoCount)
        {
            n.types.add(elementTypes[infoCount]);
        }
        var tupleTarget = getTupleTargetType(CollectionsMarshal.AsSpan(n.infos), d.@readonly);
        if (tupleTarget == emptyGenericType)
        {
            return emptyObjectType;
        }
        if (n.types.Count != 0)
        {
            return createTypeReferenceEx(tupleTarget, n.types.AsSpan(), objectFlags);
        }
        return tupleTarget;
    }

    internal Type createNormalizedTupleType(Type target, ReadOnlySpan<Type> elementTypes) =>
        createNormalizedTupleTypeEx(target, elementTypes, ObjectFlags.None);
}

public sealed partial class TupleNormalizer
{
    internal bool normalize(Checker c, ReadOnlySpan<Type> elementTypes, TupleElementInfo[] elementInfos)
    {
        this.c = c;
        lastRequiredIndex = -1;
        firstRestIndex = -1;
        lastOptionalOrRestIndex = -1;
        for (var i = 0; i < elementTypes.Length; i++)
        {
            var t = elementTypes[i];
            var info = elementInfos[i];
            if ((info.flags & ElementFlags.Variadic) != 0)
            {
                if ((t.flags & TypeFlags.Any) != 0)
                {
                    add(t, new TupleElementInfo { flags = ElementFlags.Rest, labeledDeclaration = info.labeledDeclaration });
                }
                else if (someContainedType(t, c, static (c, t) => (t.flags & TypeFlags.InstantiableNonPrimitive) != 0 || c.isGenericMappedType(t)))
                {
                    // Generic variadic elements stay as they are.
                    add(t, info);
                }
                else if (isTupleType(t))
                {
                    var spreadTypes = c.getElementTypes(t);
                    if (len(spreadTypes) + types.Count >= 10_000)
                    {
                        // c.currentNode is nil when declaration emit resolves a type through the emit
                        // resolver. There is no location to report against, and a diagnostic raised
                        // during emit would never be shown on the command line or in the editor.
                        if (c.currentNode != null)
                        {
                            var message = CoreUtil.IfElse(AstUtil.IsPartOfTypeNode(c.currentNode),
                                Diagnostics.Type_produces_a_tuple_type_that_is_too_large_to_represent,
                                Diagnostics.Expression_produces_a_tuple_type_that_is_too_large_to_represent);
                            c.error(c.currentNode, message);
                        }
                        return false;
                    }
                    // Spread variadic elements with tuple types into the resulting tuple.
                    var spreadInfos = t.TargetTupleType().elementInfos;
                    for (var j = 0; j < len(spreadTypes); j++)
                    {
                        add(spreadTypes[j], spreadInfos[j]);
                    }
                }
                else
                {
                    // Treat everything else as an array type and create a rest element.
                    Type s = null;
                    if (c.isArrayLikeType(t))
                    {
                        s = c.getIndexTypeOfType(t, c.numberType);
                    }
                    if (s == null)
                    {
                        s = c.errorType;
                    }
                    add(s, new TupleElementInfo { flags = ElementFlags.Rest, labeledDeclaration = info.labeledDeclaration });
                }
            }
            else
            {
                // Copy other element kinds with no change.
                add(t, info);
            }
        }
        // Turn optional elements preceding the last required element into required elements
        for (var i = 0; i < lastRequiredIndex; i++)
        {
            if ((infos[i].flags & ElementFlags.Optional) != 0)
            {
                CollectionsMarshal.AsSpan(infos)[i].flags = ElementFlags.Required;
            }
        }
        if (firstRestIndex >= 0 && firstRestIndex < lastOptionalOrRestIndex)
        {
            // Turn elements between first rest and last optional/rest into a single rest element
            var restTypes = c.getTemporaryTypeSet();
            for (var i = firstRestIndex; i <= lastOptionalOrRestIndex; i++)
            {
                var t = types[i];
                if ((infos[i].flags & ElementFlags.Variadic) != 0)
                {
                    t = c.getIndexedAccessType(t, c.numberType);
                }
                restTypes.add(t);
            }
            types[firstRestIndex] = c.getUnionType(restTypes.AsSpan());
            c.releaseTemporaryTypeSet(restTypes);
            types.delete(firstRestIndex + 1, lastOptionalOrRestIndex - firstRestIndex);
            infos.RemoveRange(firstRestIndex + 1, lastOptionalOrRestIndex - firstRestIndex);
        }
        return true;
    }

    internal void add(Type t, TupleElementInfo info)
    {
        if ((info.flags & ElementFlags.Required) != 0)
        {
            lastRequiredIndex = types.Count;
        }
        if ((info.flags & ElementFlags.Rest) != 0 && firstRestIndex < 0)
        {
            firstRestIndex = types.Count;
        }
        if ((info.flags & (ElementFlags.Optional | ElementFlags.Rest)) != 0)
        {
            lastOptionalOrRestIndex = types.Count;
        }
        types.add(c.addOptionalityEx(t, true /*isProperty*/, (info.flags & ElementFlags.Optional) != 0));
        infos.Add(info);
    }
}

public static partial class CheckerUtil
{
    // Return count of starting consecutive tuple elements of the given kind(s)
    internal static int getStartElementCount(TupleType t, ElementFlags flags)
    {
        for (var i = 0; i < len(t.elementInfos); i++)
        {
            if ((t.elementInfos[i].flags & flags) == 0)
            {
                return i;
            }
        }
        return len(t.elementInfos);
    }
}
