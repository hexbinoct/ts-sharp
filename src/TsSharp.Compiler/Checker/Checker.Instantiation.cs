// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 21883-24436: union/intersection signatures and
// properties, type parameters and constraints, type instantiation and mappers, mapped and conditional types, tuple
// normalization)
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
            var links = valueSymbolLinks.Get(paramSymbol);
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
            var links = valueSymbolLinks.Get(restParamSymbol);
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
            if (len(signatures) == 0 || CoreUtil.Every<Signature>(signatures, s =>
                compareSignaturesIdentical(s, sig, false /*partialMatch*/, false /*ignoreThisTypes*/, false /*ignoreReturnTypes*/, compareTypesIdentical) == Ternary.False))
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
        return getIntersectionType(mixedTypes.ToArray());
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
        var propFlags = SymbolFlags.None;
        Symbol singleProp = null;
        var propSet = new OrderedSet<Symbol>();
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
        foreach (var current in containingType.Types())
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
                var singleLinks = valueSymbolLinks.Get(singleProp);
                singlePropType = singleLinks.resolvedType;
                singlePropMapper = singleLinks.mapper;
            }
            var clone = createSymbolWithType(singleProp, singlePropType);
            if (singleProp.ValueDeclaration() != null)
            {
                clone.SetParent(singleProp.ValueDeclaration().Symbol().Parent());
            }
            var cloneLinks = valueSymbolLinks.Get(clone);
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
        var propTypes = new List<Type>();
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
                    writeTypes = new List<Type>(propTypes);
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
            propTypes.Add(t);
        }
        if (indexTypes != null)
        {
            propTypes.AddRange(indexTypes);
        }
        var result = newSymbolEx(propFlags | optionalFlag, name, checkFlags | syntheticFlag);
        result.SetDeclarations(declarations);
        if (!hasNonUniformValueDeclaration && firstValueDeclaration != null)
        {
            result.SetValueDeclaration(firstValueDeclaration);
            // Inherit information about parent type.
            result.SetParent(firstValueDeclaration.Symbol().Parent());
        }
        var links = valueSymbolLinks.Get(result);
        links.setContainingType(this, containingType);
        links.setNameType(this, nameType);
        if (propTypes.Count > 2)
        {
            // When `propTypes` has the potential to explode in size when normalized, defer normalization until absolutely needed
            result.SetCheckFlags(result.CheckFlags() | CheckFlags.DeferredType);
            var deferred = deferredSymbolLinks.Get(result);
            deferred.parent = containingType;
            deferred.constituents = propTypes.ToArray();
            deferred.writeConstituents = writeTypes?.ToArray();
            return result;
        }
        if (isUnion)
        {
            links.resolvedType = getUnionType(propTypes.ToArray());
        }
        else
        {
            links.resolvedType = getIntersectionType(propTypes.ToArray());
        }
        if (writeTypes != null)
        {
            if (isUnion)
            {
                links.setWriteType(this, getUnionType(writeTypes.ToArray()));
            }
            else
            {
                links.setWriteType(this, getIntersectionType(writeTypes.ToArray()));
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
