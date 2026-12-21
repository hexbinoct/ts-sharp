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
                foreach (var d in symbol.Declarations())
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
        var links = valueSymbolLinks.Get(symbol);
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
        CacheHashKey key = default;
        if (index == -1)
        {
            // A newly pushed mapper has an empty cache, and the result is not cached below.
            pushActiveMapper(m);
        }
        else
        {
            key = getActiveMapperCacheKey(t, alias);
            var (cachedType, ok) = activeTypeMappersCaches[index].get(key);
            if (ok)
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
            activeTypeMappersCaches[index].set(key, result);
        }
        instantiationStack.RemoveAt(instantiationStack.Count - 1);
        return result;
    }
}

public static partial class CheckerUtil
{
    // Without an alias the key is just the type ID, which avoids hashing. Hashed keys have
    // a nonzero high half with overwhelming probability, so the two kinds do not collide.
    internal static CacheHashKey getActiveMapperCacheKey(Type t, TypeAlias alias)
    {
        if (alias == null)
        {
            return new CacheHashKey(0, (ulong)t.id);
        }
        var b = new keyBuilder();
        b.writeType(t);
        b.writeAlias(alias);
        return b.hash();
    }
}
