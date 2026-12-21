// Ported from TypeScript v7.1.2: tsc/internal/checker/exports.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    public RelationCacheSizes GetRelationCacheSizes()
    {
        return new RelationCacheSizes
        {
            Assignable = assignableRelation.size(),
            Identity = identityRelation.size(),
            Subtype = subtypeRelation.size(),
            StrictSubtype = strictSubtypeRelation.size(),
        };
    }

    public Type GetStringType()
    {
        return stringType;
    }

    public Type GetNumberType()
    {
        return numberType;
    }

    public Type GetBooleanType()
    {
        return booleanType;
    }

    public Type GetVoidType()
    {
        return voidType;
    }

    public Type GetUndefinedType()
    {
        return undefinedType;
    }

    public Type GetNullType()
    {
        return nullType;
    }

    public Type GetAnyType()
    {
        return anyType;
    }

    public Type GetErrorType()
    {
        return errorType;
    }

    public Type GetNeverType()
    {
        return neverType;
    }

    public Type GetUnknownType()
    {
        return unknownType;
    }

    public Type GetBigIntType()
    {
        return bigintType;
    }

    public Type GetESSymbolType()
    {
        return esSymbolType;
    }

    public Type GetNonPrimitiveType()
    {
        return nonPrimitiveType;
    }

    public Type GetStringLiteralType(string value)
    {
        return getStringLiteralType(value);
    }

    public Type GetNumberLiteralType(Number value)
    {
        return getNumberLiteralType(value);
    }

    public Type GetBigIntLiteralType(PseudoBigInt value)
    {
        return getBigIntLiteralType(value);
    }

    public Type GetNullableType(Type t, TypeFlags flags)
    {
        return getNullableType(t, flags);
    }

    public Type GetFalseType()
    {
        return regularFalseType;
    }

    public Type GetTrueType()
    {
        return regularTrueType;
    }

    public Type GetBaseTypeOfLiteralType(Type t)
    {
        return getBaseTypeOfLiteralType(t);
    }

    public Symbol GetPrivateIdentifierPropertyOfType(Type leftType, string name, Node location)
    {
        var lexicallyScopedIdentifier = lookupSymbolForPrivateIdentifierDeclaration(name, location);
        if (lexicallyScopedIdentifier == null)
        {
            return null;
        }
        return getPrivateIdentifierPropertyOfType(leftType, lexicallyScopedIdentifier);
    }

    public Symbol GetUnknownSymbol()
    {
        return unknownSymbol;
    }

    public Symbol GetUndefinedSymbol()
    {
        return undefinedSymbol;
    }

    public Symbol GetArgumentsSymbol()
    {
        return argumentsSymbol;
    }

    public Signature GetUnknownSignature()
    {
        return unknownSignature;
    }

    public Type GetUnionType(Type[] types)
    {
        return getUnionType(types);
    }

    public Type GetNameTypeOfSymbol(Symbol symbol)
    {
        var links = valueSymbolLinks.TryGet(symbol);
        if (links != null)
        {
            return links.getNameType();
        }
        return null;
    }

    public Symbol GetGlobalSymbol(string name, SymbolFlags meaning, Message diagnostic)
    {
        return getGlobalSymbol(name, meaning, diagnostic);
    }

    public Symbol GetMergedSymbol(Symbol symbol)
    {
        return getMergedSymbol(symbol);
    }

    public Symbol GetSymbolOfNode(Node node)
    {
        return getSymbolOfNode(node);
    }

    public Symbol GetSymbolOfDeclaration(Node node)
    {
        return getSymbolOfDeclaration(node);
    }

    public Symbol GetParentOfSymbol(Symbol symbol)
    {
        return getParentOfSymbol(symbol);
    }

    public Symbol TryFindAmbientModule(string moduleName)
    {
        return tryFindAmbientModule(moduleName, true /*withAugmentations*/);
    }

    public Symbol GetImmediateAliasedSymbol(Symbol symbol)
    {
        return getImmediateAliasedSymbol(symbol);
    }

    public Symbol GetTargetSymbol(Symbol symbol)
    {
        return getTargetSymbol(symbol);
    }

    public Node GetTypeOnlyAliasDeclaration(Symbol symbol)
    {
        return getTypeOnlyAliasDeclaration(symbol);
    }

    public Symbol ResolveExternalModuleName(Node moduleSpecifier, Type importAttributesType)
    {
        return resolveExternalModuleName(moduleSpecifier, moduleSpecifier, true /*ignoreErrors*/, importAttributesType);
    }

    public Symbol ResolveExternalModuleSymbol(Symbol moduleSymbol)
    {
        return resolveExternalModuleSymbol(moduleSymbol, false /*dontResolveAlias*/);
    }

    public Type GetTypeFromTypeNode(Node node)
    {
        return getTypeFromTypeNode(node);
    }

    public bool IsArrayLikeType(Type t)
    {
        return isArrayLikeType(t);
    }

    public Symbol[] GetPropertiesOfType(Type t)
    {
        return getPropertiesOfType(t);
    }

    public Symbol GetPropertyOfType(Type t, string name)
    {
        return getPropertyOfType(t, name);
    }

    public bool TypeHasCallOrConstructSignatures(Type t)
    {
        return typeHasCallOrConstructSignatures(t);
    }

    // Checks if a property can be accessed in a location.
    // The location is given by the `node` parameter.
    // The node does not need to be a property access.
    // @param node location where to check property accessibility
    // @param isSuper whether to consider this a `super` property access, e.g. `super.foo`.
    // @param isWrite whether this is a write access, e.g. `++foo.x`.
    // @param containingType type where the property comes from.
    // @param property property symbol.
    public bool IsPropertyAccessible(Node node, bool isSuper, bool isWrite, Type containingType, Symbol property)
    {
        return isPropertyAccessible(node, isSuper, isWrite, containingType, property);
    }

    public Type GetTypeOfPropertyOfContextualType(Type t, string name)
    {
        return getTypeOfPropertyOfContextualType(t, name);
    }

    public bool WasCanceled()
    {
        return wasCanceled;
    }

    public Signature[] GetSignaturesOfType(Type t, SignatureKind kind)
    {
        return getSignaturesOfType(t, kind);
    }

    public Type GetDeclaredTypeOfSymbol(Symbol symbol)
    {
        return getDeclaredTypeOfSymbol(symbol);
    }

    public Type GetTypeOfSymbol(Symbol symbol)
    {
        return getTypeOfSymbol(symbol);
    }

    public Type GetNonMissingTypeOfSymbol(Symbol symbol)
    {
        return getNonMissingTypeOfSymbol(symbol);
    }

    public Type GetConstraintOfTypeParameter(Type typeParameter)
    {
        return getConstraintOfTypeParameter(typeParameter);
    }

    public Type GetTrueTypeOfConditionalType(Type t)
    {
        return getTrueTypeFromConditionalType(t);
    }

    public Type GetFalseTypeOfConditionalType(Type t)
    {
        return getFalseTypeFromConditionalType(t);
    }

    public Type GetDefaultFromTypeParameter(Type typeParameter)
    {
        return getDefaultFromTypeParameter(typeParameter);
    }

    public ModifierFlags GetEffectiveDeclarationFlags(Node n, ModifierFlags flagsToCheck)
    {
        return getEffectiveDeclarationFlags(n, flagsToCheck);
    }

    public Type GetBaseConstraintOfType(Type t)
    {
        return getBaseConstraintOfType(t);
    }

    public TypePredicate GetTypePredicateOfSignature(Signature sig)
    {
        return getTypePredicateOfSignature(sig);
    }

    public bool IsArrayType(Type t)
    {
        return isArrayType(t);
    }

    public bool IsReadonlySymbol(Symbol symbol)
    {
        return isReadonlySymbol(symbol);
    }

    public Type GetReturnTypeOfSignature(Signature sig)
    {
        return getReturnTypeOfSignature(sig);
    }

    public bool HasEffectiveRestParameter(Signature signature)
    {
        return hasEffectiveRestParameter(signature);
    }

    public Type[] GetLocalTypeParametersOfClassOrInterfaceOrTypeAlias(Symbol symbol)
    {
        return getLocalTypeParametersOfClassOrInterfaceOrTypeAlias(symbol);
    }

    public Type GetContextualTypeForObjectLiteralElement(Node element, ContextFlags contextFlags)
    {
        return getContextualTypeForObjectLiteralElement(element, contextFlags);
    }

    public string TypePredicateToString(TypePredicate t)
    {
        return typePredicateToString(t);
    }

    public Symbol[][] GetExpandedParameters(Signature signature, bool skipUnionExpanding)
    {
        return getExpandedParameters(signature, skipUnionExpanding);
    }

    public Signature GetResolvedSignature(Node node)
    {
        return getResolvedSignature(node, null, CheckMode.Normal);
    }

    // Return the type of the given property in the given type, or nil if no such property exists
    public Type GetTypeOfPropertyOfType(Type t, string name)
    {
        return getTypeOfPropertyOfType(t, name);
    }

    public Type GetContextualTypeForArgumentAtIndex(Node node, int argIndex)
    {
        return getContextualTypeForArgumentAtIndex(node, argIndex);
    }

    public Type GetAwaitedType(Type t)
    {
        return getAwaitedType(t);
    }

    public Node[] GetIndexSignaturesAtLocation(Node node)
    {
        return getIndexSignaturesAtLocation(node);
    }

    public Symbol GetResolvedSymbol(Node node)
    {
        return getResolvedSymbol(node);
    }

    public string GetJsxNamespace(Node location)
    {
        return getJsxNamespace(location);
    }

    public string GetJsxFragmentFactory(Node location)
    {
        var entity = getJsxFragmentFactoryEntity(location);
        if (entity != null)
        {
            return AstUtil.GetFirstIdentifier(entity).Text();
        }
        return "";
    }

    public Symbol ResolveName(string name, Node location, SymbolFlags meaning, bool excludeGlobals)
    {
        return resolveName(location, name, meaning, null, true, excludeGlobals);
    }

    public SymbolFlags GetSymbolFlags(Symbol symbol, bool excludeTypeOnlyMeanings)
    {
        return getSymbolFlagsEx(symbol, excludeTypeOnlyMeanings, false /*excludeLocalMeanings*/);
    }

    public Type[] GetBaseTypes(Type t)
    {
        return getBaseTypes(t);
    }

    public Type GetApparentType(Type t)
    {
        return getApparentType(t);
    }

    public Type GetReducedType(Type t)
    {
        return getReducedType(t);
    }

    // GetFullyQualifiedName returns the fully qualified name of a symbol, walking up
    // its parent chain (e.g. `"/path/to/module".Namespace.Name`).
    public string GetFullyQualifiedName(Symbol symbol)
    {
        return getFullyQualifiedName(symbol, null /*containingLocation*/);
    }

    public Type GetBaseConstructorTypeOfClass(Type t)
    {
        return getBaseConstructorTypeOfClass(t);
    }

    public MemberOverrideStatus GetMemberOverrideModifierStatus(Node node, Node member, Symbol memberSymbol)
    {
        return getMemberOverrideModifierStatus(node, member, memberSymbol);
    }

    public Type GetRestTypeOfSignature(Signature sig)
    {
        return getRestTypeOfSignature(sig);
    }

    public Type[] GetTypeArguments(Type t)
    {
        return getTypeArguments(t);
    }

    public IndexInfo GetIndexInfoOfType(Type t, Type keyType)
    {
        return getIndexInfoOfType(t, keyType);
    }

    public Type GetIndexTypeOfType(Type t, Type keyType)
    {
        return getIndexTypeOfType(t, keyType);
    }

    public IndexInfo[] GetIndexInfosOfType(Type t)
    {
        return getIndexInfosOfType(t);
    }

    public IndexInfo[] GetIndexInfosOfIndexSymbol(Symbol symbol)
    {
        Symbol[] siblingSymbols = null;
        if (symbol.Parent() != null)
        {
            siblingSymbols = new List<Symbol>(getMembersOfSymbol(symbol.Parent()).Values()).ToArray();
        }
        return getIndexInfosOfIndexSymbol(symbol, siblingSymbols);
    }

    public bool IsContextSensitive(Node node)
    {
        return isContextSensitive(node);
    }

    public Type[] FillMissingTypeArguments(Type[] typeArguments, Type[] typeParameters, int minTypeArgumentCount, bool isJavaScriptImplicitAny)
    {
        return fillMissingTypeArguments(typeArguments, typeParameters, minTypeArgumentCount, isJavaScriptImplicitAny);
    }

    public int GetMinTypeArgumentCount(Type[] typeParameters)
    {
        return getMinTypeArgumentCount(typeParameters);
    }

    public Type GetWidenedLiteralType(Type t)
    {
        return getWidenedLiteralType(t);
    }

    public bool IsTypeAssignableTo(Type source, Type target)
    {
        return isTypeAssignableTo(source, target);
    }

    public Type GetUnionTypeEx(Type[] types, UnionReduction unionReduction)
    {
        return getUnionTypeEx(types, unionReduction, null, null);
    }

    public bool RequiresAddingImplicitUndefined(Node node)
    {
        var enclosingDeclaration = AstUtil.FindAncestor(node, AstUtil.IsDeclaration);
        if (enclosingDeclaration == null)
        {
            enclosingDeclaration = AstUtil.GetSourceFileOfNode(node).AsNode();
        }
        var symbol = node.Symbol();
        if (symbol == null)
        {
            return false;
        }
        return requiresAddingImplicitUndefined(node, symbol, enclosingDeclaration);
    }

    public Type RemoveMissingOrUndefinedType(Type t)
    {
        return removeMissingOrUndefinedType(t);
    }

    public Type GetWidenedType(Type t)
    {
        return getWidenedType(t);
    }

    public int CompareSymbols(Symbol s1, Symbol s2)
    {
        return compareSymbols(s1, s2);
    }
}

public static partial class CheckerUtil
{
    public static bool IsTypeUsableAsPropertyName(Type t)
    {
        return isTypeUsableAsPropertyName(t);
    }

    public static string GetPropertyNameFromType(Type t)
    {
        return getPropertyNameFromType(t);
    }

    public static ModifierFlags GetDeclarationModifierFlagsFromSymbol(Symbol s)
    {
        return getDeclarationModifierFlagsFromSymbol(s);
    }

    public static bool IsTupleType(Type t)
    {
        return isTupleType(t);
    }

    public static int GetEndElementCount(TupleType t, ElementFlags flags)
    {
        return getEndElementCount(t, flags);
    }

    public static bool IsTupleTypeTarget(Type t)
    {
        return isTupleType(t) && t.Target() == t;
    }

    public static bool IsDistributedTypeParameter(Type t)
    {
        return (t.flags & TypeFlags.TypeParameter) != 0 && t.AsTypeParameter().isDistributed;
    }
}
