// Ported from TypeScript v7.1.2: tsc/internal/checker/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.Module;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    public static Diagnostic NewDiagnosticForNode(Node node, Message message, params ReadOnlySpan<object> args)
    {
        SourceFile file = null;
        TextRange loc = default;
        if (node != null)
        {
            file = AstUtil.GetSourceFileOfNode(node);
            loc = ScannerUtil.GetErrorRangeForNode(file, node);
        }
        return AstUtil.NewDiagnostic(file, loc, message, args);
    }

    public static Diagnostic NewDiagnosticChainForNode(Diagnostic chain, Node node, Message message, params ReadOnlySpan<object> args)
    {
        if (chain != null)
        {
            return AstUtil.NewDiagnosticChain(chain, message, args);
        }
        return NewDiagnosticForNode(node, message, args);
    }

    // DIVERGENCE: Go iterates the map in random order and returns the first match; callers only use this where at most
    // one value matches.
    internal static V findInMap<K, V>(Dictionary<K, V> m, Func<V, bool> predicate) where K : notnull
    {
        if (m != null)
        {
            foreach (var value in m.Values)
            {
                if (predicate(value))
                {
                    return value;
                }
            }
        }
        return default;
    }

    internal static bool tokenIsIdentifierOrKeyword(Kind token) => token >= Kind.Identifier;

    internal static bool tokenIsIdentifierOrKeywordOrGreaterThan(Kind token) =>
        token == Kind.GreaterThanToken || tokenIsIdentifierOrKeyword(token);

    internal static bool hasOverrideModifier(Node node) => AstUtil.HasSyntacticModifier(node, ModifierFlags.Override);

    internal static bool hasAsyncModifier(Node node) => AstUtil.HasSyntacticModifier(node, ModifierFlags.Async);

    internal static ModifierFlags getSelectedModifierFlags(Node node, ModifierFlags flags) => node.ModifierFlags() & flags;

    internal static bool hasReadonlyModifier(Node node) => AstUtil.HasModifier(node, ModifierFlags.Readonly);

    internal static bool isStaticPrivateIdentifierProperty(Symbol s) =>
        s.ValueDeclaration() != null && AstUtil.IsPrivateIdentifierClassElementDeclaration(s.ValueDeclaration()) && AstUtil.IsStatic(s.ValueDeclaration());

    internal static bool isEmptyObjectLiteral(Node expression) =>
        AstUtil.IsObjectLiteralExpression(expression) && len(expression.Properties()) == 0;

    // Go: type AssignmentTarget = ast.Node // BinaryExpression | PrefixUnaryExpression | PostfixUnaryExpression | ForInOrOfStatement

    internal static AssignmentKind getAssignmentTargetKind(Node node)
    {
        var target = AstUtil.GetAssignmentTarget(node);
        if (target == null)
        {
            return AssignmentKind.None;
        }
        switch (target.Kind)
        {
            case Kind.BinaryExpression:
            {
                var binaryOperator = target.AsBinaryExpression().OperatorToken.Kind;
                if (binaryOperator == Kind.EqualsToken || AstUtil.IsLogicalOrCoalescingAssignmentOperator(binaryOperator))
                {
                    return AssignmentKind.Definite;
                }
                return AssignmentKind.Compound;
            }
            case Kind.PrefixUnaryExpression:
            case Kind.PostfixUnaryExpression:
                return AssignmentKind.Compound;
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
                return AssignmentKind.Definite;
        }
        throw new InvalidOperationException("Unhandled case in getAssignmentTargetKind");
    }

    internal static bool isDeleteTarget(Node node)
    {
        if (!AstUtil.IsAccessExpression(node))
        {
            return false;
        }
        node = AstUtil.WalkUpParenthesizedExpressions(node.Parent);
        return node != null && node.Kind == Kind.DeleteExpression;
    }

    internal static bool isInCompoundLikeAssignment(Node node)
    {
        var target = AstUtil.GetAssignmentTarget(node);
        return target != null && AstUtil.IsAssignmentExpression(target, true /*excludeCompoundAssignment*/) && isCompoundLikeAssignment(target);
    }

    internal static bool isCompoundLikeAssignment(Node assignment)
    {
        var right = AstUtil.SkipParentheses(assignment.AsBinaryExpression().Right);
        return right.Kind == Kind.BinaryExpression && isShiftOperatorOrHigher(right.AsBinaryExpression().OperatorToken.Kind);
    }

    internal static bool isConstTypeReference(Node node) =>
        AstUtil.IsTypeReferenceNode(node) && len(node.TypeArguments()) == 0 && AstUtil.IsIdentifier(node.AsTypeReferenceNode().TypeName) && node.AsTypeReferenceNode().TypeName.Text() == "const";

    /// <summary>
    /// isConstTypeReferenceName reports whether node is the `const` type name of a `const`
    /// assertion (`x as const` / `&lt;const&gt;x`), which must not be resolved as a real name.
    /// </summary>
    internal static bool isConstTypeReferenceName(Node node) =>
        node != null && AstUtil.IsIdentifier(node) &&
        node.Parent != null && isConstTypeReference(node.Parent) &&
        node.Parent.Parent != null && AstUtil.IsAssertionExpression(node.Parent.Parent);

    /// <summary>
    /// isExportAssignmentExpressionName reports whether node is (the root entity name of) the
    /// expression of an `export =` / `export default` assignment. Referencing a namespace or
    /// type-only name there is legal, and checkExportAssignment decides whether it is an error,
    /// so checkIdentifier must not report a value-usage error for it.
    /// </summary>
    internal static bool isExportAssignmentExpressionName(Node node)
    {
        if (node == null)
        {
            return false;
        }
        var current = node;
        while (current.Parent != null && AstUtil.IsPropertyAccessOrQualifiedName(current.Parent))
        {
            current = current.Parent;
        }
        return current.Parent != null && AstUtil.IsExportAssignment(current.Parent) && current.Parent.Expression() == current;
    }

    public static Node GetSingleVariableOfVariableStatement(Node node)
    {
        if (!AstUtil.IsVariableStatement(node))
        {
            return null;
        }
        return CoreUtil.FirstOrNil<Node>(node.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes);
    }

    internal static bool isTypeReferenceIdentifier(Node node)
    {
        while (node.Parent.Kind == Kind.QualifiedName)
        {
            node = node.Parent;
        }
        return AstUtil.IsTypeReferenceNode(node.Parent);
    }

    public static bool IsInTypeQuery(Node node) =>
        // TypeScript 1.0 spec (April 2014): 3.6.3
        // A type query consists of the keyword typeof followed by an expression.
        // The expression is restricted to a single identifier or a sequence of identifiers separated by periods
        AstUtil.FindAncestorOrQuit(node, static (Node n) =>
        {
            switch (n.Kind)
            {
                case Kind.TypeQuery:
                    return FindAncestorResult.True;
                case Kind.Identifier:
                case Kind.QualifiedName:
                    return FindAncestorResult.False;
            }
            return FindAncestorResult.Quit;
        }) != null;

    internal static bool canHaveLocals(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ArrowFunction:
            case Kind.Block:
            case Kind.CallSignature:
            case Kind.CaseBlock:
            case Kind.CatchClause:
            case Kind.ClassStaticBlockDeclaration:
            case Kind.ConditionalType:
            case Kind.Constructor:
            case Kind.ConstructorType:
            case Kind.ConstructSignature:
            case Kind.ForStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.FunctionType:
            case Kind.GetAccessor:
            case Kind.IndexSignature:
            case Kind.JSDocSignature:
            case Kind.MappedType:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.ModuleDeclaration:
            case Kind.SetAccessor:
            case Kind.SourceFile:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                return true;
        }
        return false;
    }

    internal static bool isShorthandAmbientModuleSymbol(Symbol moduleSymbol) => isShorthandAmbientModule(moduleSymbol.ValueDeclaration());

    internal static bool isShorthandAmbientModule(Node node) =>
        // The only kind of module that can be missing a body is a shorthand ambient module.
        node != null && node.Kind == Kind.ModuleDeclaration && node.Body() == null;

    internal static Node getAliasDeclarationFromName(Node node)
    {
        switch (node.Parent.Kind)
        {
            case Kind.ImportClause:
            case Kind.ImportSpecifier:
            case Kind.NamespaceImport:
            case Kind.ExportSpecifier:
            case Kind.ExportAssignment:
            case Kind.ImportEqualsDeclaration:
            case Kind.NamespaceExport:
                return node.Parent;
            case Kind.QualifiedName:
                return getAliasDeclarationFromName(node.Parent);
        }
        return null;
    }

    internal static string entityNameToString(Node name) => AstUtil.EntityNameToString(name, ScannerUtil.GetTextOfNode);

    internal static Node getContainingQualifiedNameNode(Node node)
    {
        while (AstUtil.IsQualifiedName(node.Parent))
        {
            node = node.Parent;
        }
        return node;
    }

    internal static bool isSideEffectImport(Node node)
    {
        var ancestor = AstUtil.FindAncestor(node, AstUtil.IsImportDeclaration);
        return ancestor != null && ancestor.ImportClause() == null;
    }

    internal static Node getExternalModuleRequireArgument(Node node)
    {
        if (AstUtil.IsVariableDeclarationInitializedToRequire(node))
        {
            return node.Initializer().Arguments()[0];
        }
        return null;
    }

    internal static bool isRightSideOfAccessExpression(Node node) =>
        node.Parent != null && (AstUtil.IsPropertyAccessExpression(node.Parent) && node.Parent.Name() == node ||
            AstUtil.IsElementAccessExpression(node.Parent) && node.Parent.AsElementAccessExpression().ArgumentExpression == node);

    internal static bool isTopLevelInExternalModuleAugmentation(Node node) =>
        node != null && node.Parent != null && AstUtil.IsModuleBlock(node.Parent) && AstUtil.IsExternalModuleAugmentation(node.Parent.Parent);

    internal static bool isSyntacticDefault(Node node) =>
        (AstUtil.IsExportAssignment(node) && !node.AsExportAssignment().IsExportEquals) ||
        AstUtil.HasSyntacticModifier(node, ModifierFlags.Default) ||
        AstUtil.IsExportSpecifier(node) ||
        AstUtil.IsNamespaceExport(node);

    internal static bool hasExportAssignmentSymbol(Symbol moduleSymbol) =>
        moduleSymbol.Exports().Get(AstUtil.InternalSymbolNameExportEquals) != null;

    internal static bool isTypeAlias(Node node) => AstUtil.IsTypeOrJSTypeAliasDeclaration(node);

    internal static bool hasOnlyExpressionInitializer(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.BindingElement:
            case Kind.PropertyDeclaration:
            case Kind.PropertyAssignment:
            case Kind.EnumMember:
                return true;
        }
        return false;
    }

    internal static bool hasDotDotDotToken(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Parameter:
                return node.AsParameterDeclaration().DotDotDotToken != null;
            case Kind.BindingElement:
                return node.AsBindingElement().DotDotDotToken != null;
            case Kind.NamedTupleMember:
                return node.AsNamedTupleMember().DotDotDotToken != null;
            case Kind.JsxExpression:
                return node.AsJsxExpression().DotDotDotToken != null;
        }
        return false;
    }

    public static bool IsTypeAny(Type t) => t != null && (t.flags & TypeFlags.Any) != 0;

    internal static bool isJSDocOptionalParameter(ParameterDeclaration node) => false; // !!!

    internal static bool isExclamationToken(Node node) => node != null && node.Kind == Kind.ExclamationToken;

    internal static bool isOptionalDeclaration(Node declaration) => AstUtil.HasQuestionToken(declaration);

    internal static bool isEmptyArrayLiteral(Node expression) =>
        AstUtil.IsArrayLiteralExpression(expression) && len(expression.Elements()) == 0;

    internal static bool declarationBelongsToPrivateAmbientMember(Node declaration)
    {
        var root = AstUtil.GetRootDeclaration(declaration);
        var memberDeclaration = root;
        if (root.Kind == Kind.Parameter)
        {
            memberDeclaration = root.Parent;
        }
        return isPrivateWithinAmbient(memberDeclaration);
    }

    internal static bool isPrivateWithinAmbient(Node node) =>
        (AstUtil.HasModifier(node, ModifierFlags.Private) || AstUtil.IsPrivateIdentifierClassElementDeclaration(node)) && (node.Flags & NodeFlags.Ambient) != 0;

    internal static bool isTypeAssertion(Node node) => AstUtil.IsAssertionExpression(AstUtil.SkipParentheses(node));

    internal static SymbolTable createSymbolTable(Symbol[] symbols)
    {
        if (len(symbols) == 0)
        {
            return null;
        }
        var result = AstUtil.NewSymbolTable();
        foreach (var symbol in symbols)
        {
            result.Set(symbol.Name(), symbol);
        }
        return result;
    }

    public static int CompareTypes(Type t1, Type t2)
    {
        if (t1 == t2)
        {
            return 0;
        }
        if (t1 == null)
        {
            return -1;
        }
        if (t2 == null)
        {
            return 1;
        }
        if (t1.checker != t2.checker)
        {
            throw new InvalidOperationException("Cannot compare types from different checkers");
        }
        int c;
        // First sort in order of increasing type flags values.
        if ((c = getSortOrderFlags(t1) - getSortOrderFlags(t2)) != 0)
        {
            return c;
        }
        // Order named types by name and, in the case of aliased types, by alias type arguments.
        if ((c = compareTypeNames(t1, t2)) != 0)
        {
            return c;
        }
        // We have unnamed types or types with identical names. Now sort by data specific to the type.
        if ((t1.flags & (TypeFlags.Any | TypeFlags.Unknown | TypeFlags.String | TypeFlags.Number | TypeFlags.Boolean | TypeFlags.BigInt | TypeFlags.ESSymbol | TypeFlags.Void | TypeFlags.Undefined | TypeFlags.Null | TypeFlags.Never | TypeFlags.NonPrimitive)) != 0)
        {
            // Only distinguished by type IDs, handled below.
        }
        else if ((t1.flags & TypeFlags.Object) != 0)
        {
            // Order instantiation expression types without relying on lazy symbol IDs.
            // Order other unnamed or identically named object types by symbol.
            if ((t1.objectFlags & ObjectFlags.InstantiationExpressionType) != 0 && (t2.objectFlags & ObjectFlags.InstantiationExpressionType) != 0)
            {
                Node declaration1 = null, declaration2 = null;
                if (t1.symbol != null && len(t1.symbol.Declarations()) != 0)
                {
                    declaration1 = t1.symbol.Declarations()[0];
                }
                if (t2.symbol != null && len(t2.symbol.Declarations()) != 0)
                {
                    declaration2 = t2.symbol.Declarations()[0];
                }
                // A single instantiation expression can produce multiple types for union constituents,
                // so compare their source declarations before comparing the shared expression node.
                if ((c = t1.checker.compareNodes(declaration1, declaration2)) != 0)
                {
                    return c;
                }
                if ((c = t1.checker.compareNodes(t1.AsInstantiationExpressionType().node, t2.AsInstantiationExpressionType().node)) != 0)
                {
                    return c;
                }
            }
            else if ((c = t1.checker.compareSymbols(t1.symbol, t2.symbol)) != 0)
            {
                return c;
            }
            // When object types have the same or no symbol, order by kind. We order type references before other kinds.
            if ((t1.objectFlags & ObjectFlags.Reference) != 0 && (t2.objectFlags & ObjectFlags.Reference) != 0)
            {
                var r1 = t1.AsTypeReference();
                var r2 = t2.AsTypeReference();
                if ((r1.target.objectFlags & ObjectFlags.Tuple) != 0 && (r2.target.objectFlags & ObjectFlags.Tuple) != 0)
                {
                    // Tuple types have no associated symbol, instead we order by tuple element information.
                    if ((c = compareTupleTypes(r1.target.AsTupleType(), r2.target.AsTupleType())) != 0)
                    {
                        return c;
                    }
                }
                // Here we know we have references to instantiations of the same type because we have matching targets.
                if (r1.node == null && r2.node == null)
                {
                    // Non-deferred type references with the same target are sorted by their type argument lists.
                    if ((c = compareTypeLists(t1.AsTypeReference().resolvedTypeArguments, t2.AsTypeReference().resolvedTypeArguments)) != 0)
                    {
                        return c;
                    }
                }
                else
                {
                    // Deferred type references with the same target are ordered by the source location of the reference.
                    if ((c = t1.checker.compareNodes(r1.node, r2.node)) != 0)
                    {
                        return c;
                    }
                    // Instantiations of the same deferred type reference are ordered by their associated type mappers
                    // (which reflect the mapping of in-scope type parameters to type arguments).
                    if ((c = compareTypeMappers(t1.AsObjectType().mapper, t2.AsObjectType().mapper)) != 0)
                    {
                        return c;
                    }
                }
            }
            else if ((t1.objectFlags & ObjectFlags.Reference) != 0)
            {
                return -1;
            }
            else if ((t2.objectFlags & ObjectFlags.Reference) != 0)
            {
                return 1;
            }
            else
            {
                // Order unnamed non-reference object types by kind and instantiation data.
                if ((c = (int)(t1.objectFlags & ObjectFlags.ObjectTypeKindMask) - (int)(t2.objectFlags & ObjectFlags.ObjectTypeKindMask)) != 0)
                {
                    return c;
                }
                if ((t1.objectFlags & ObjectFlags.ReverseMapped) != 0)
                {
                    var r1 = t1.AsReverseMappedType();
                    var r2 = t2.AsReverseMappedType();
                    if ((c = CompareTypes(r1.source, r2.source)) != 0)
                    {
                        return c;
                    }
                    if ((c = CompareTypes(r1.mappedType, r2.mappedType)) != 0)
                    {
                        return c;
                    }
                    if ((c = CompareTypes(r1.constraintType, r2.constraintType)) != 0)
                    {
                        return c;
                    }
                }
                var m1 = t1.AsObjectType().mapper;
                var m2 = t2.AsObjectType().mapper;
                if ((t1.objectFlags & ObjectFlags.Mapped) != 0)
                {
                    // instantiateAnonymousType prepends a fresh type parameter mapping.
                    // Compare the effective instantiation, not the identity of that fresh parameter.
                    if (m1 != null)
                    {
                        m1 = castTypeMapper<CompositeTypeMapper>(m1, TypeMapperKind.Composite).m2;
                    }
                    if (m2 != null)
                    {
                        m2 = castTypeMapper<CompositeTypeMapper>(m2, TypeMapperKind.Composite).m2;
                    }
                }
                if ((c = compareTypeMappers(m1, m2)) != 0)
                {
                    return c;
                }
            }
        }
        else if ((t1.flags & TypeFlags.Union) != 0)
        {
            // Unions are ordered by origin and then constituent type lists.
            var o1 = t1.AsUnionType().origin;
            var o2 = t2.AsUnionType().origin;
            if (o1 == null && o2 == null)
            {
                if ((c = compareTypeLists(t1.Types(), t2.Types())) != 0)
                {
                    return c;
                }
            }
            else if (o1 == null)
            {
                return 1;
            }
            else if (o2 == null)
            {
                return -1;
            }
            else
            {
                if ((c = CompareTypes(o1, o2)) != 0)
                {
                    return c;
                }
            }
        }
        else if ((t1.flags & TypeFlags.Intersection) != 0)
        {
            // Intersections are ordered by their constituent type lists.
            if ((c = compareTypeLists(t1.Types(), t2.Types())) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & (TypeFlags.Enum | TypeFlags.EnumLiteral | TypeFlags.UniqueESSymbol)) != 0)
        {
            // Enum members are ordered by their symbol (and thus their declaration order).
            if ((c = t1.checker.compareSymbols(t1.symbol, t2.symbol)) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.StringLiteral) != 0)
        {
            // String literal types are ordered by their values.
            if ((c = StringUtil.CompareCodePoints((string)t1.AsLiteralType().value, (string)t2.AsLiteralType().value)) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.NumberLiteral) != 0)
        {
            // Numeric literal types are ordered by their values.
            // Go: cmp.Compare on float64 (NaN first, NaN == NaN), which is double.CompareTo.
            if ((c = ((Number)t1.AsLiteralType().value).CompareTo((Number)t2.AsLiteralType().value)) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.BigIntLiteral) != 0)
        {
            if ((c = getBigIntLiteralValue(t1).Compare(getBigIntLiteralValue(t2))) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.BooleanLiteral) != 0)
        {
            var b1 = (bool)t1.AsLiteralType().value;
            var b2 = (bool)t2.AsLiteralType().value;
            if (b1 != b2)
            {
                if (b1)
                {
                    return 1;
                }
                return -1;
            }
        }
        else if ((t1.flags & TypeFlags.TypeParameter) != 0)
        {
            if ((c = t1.checker.compareSymbols(t1.symbol, t2.symbol)) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.Index) != 0)
        {
            if ((c = CompareTypes(t1.AsIndexType().target, t2.AsIndexType().target)) != 0)
            {
                return c;
            }
            if ((c = (int)t1.AsIndexType().indexFlags - (int)t2.AsIndexType().indexFlags) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.IndexedAccess) != 0)
        {
            if ((c = CompareTypes(t1.AsIndexedAccessType().objectType, t2.AsIndexedAccessType().objectType)) != 0)
            {
                return c;
            }
            if ((c = CompareTypes(t1.AsIndexedAccessType().indexType, t2.AsIndexedAccessType().indexType)) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.Conditional) != 0)
        {
            if ((c = t1.checker.compareNodes(t1.AsConditionalType().root.node.AsNode(), t2.AsConditionalType().root.node.AsNode())) != 0)
            {
                return c;
            }
            if ((c = compareTypeMappers(t1.AsConditionalType().mapper, t2.AsConditionalType().mapper)) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.Substitution) != 0)
        {
            if ((c = CompareTypes(t1.AsSubstitutionType().baseType, t2.AsSubstitutionType().baseType)) != 0)
            {
                return c;
            }
            if ((c = CompareTypes(t1.AsSubstitutionType().constraint, t2.AsSubstitutionType().constraint)) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.TemplateLiteral) != 0)
        {
            if ((c = compareStringSlices(t1.AsTemplateLiteralType().texts, t2.AsTemplateLiteralType().texts)) != 0)
            {
                return c;
            }
            if ((c = compareTypeLists(t1.AsTemplateLiteralType().types, t2.AsTemplateLiteralType().types)) != 0)
            {
                return c;
            }
        }
        else if ((t1.flags & TypeFlags.StringMapping) != 0)
        {
            if ((c = CompareTypes(t1.AsStringMappingType().target, t2.AsStringMappingType().target)) != 0)
            {
                return c;
            }
        }
        // Fall back to type IDs. This results in type creation order for built-in types.
        return (int)t1.id - (int)t2.id;
    }

    // Go: slices.Compare over strings (strings.Compare per element, then length).
    private static int compareStringSlices(string[] s1, string[] s2)
    {
        var n1 = len(s1);
        var n2 = len(s2);
        for (var i = 0; i < n1 && i < n2; i++)
        {
            var c = StringUtil.CompareCodePoints(s1[i], s2[i]);
            if (c != 0)
            {
                return c;
            }
        }
        return n1 < n2 ? -1 : n1 > n2 ? 1 : 0;
    }

    internal static int getSortOrderFlags(Type t)
    {
        // Return TypeFlagsEnum for all enum-like unit types (they'll be sorted by their symbols)
        if ((t.flags & (TypeFlags.EnumLiteral | TypeFlags.Enum)) != 0 && (t.flags & TypeFlags.Union) == 0)
        {
            return (int)TypeFlags.Enum;
        }
        return (int)t.flags;
    }

    internal static int compareTypeNames(Type t1, Type t2)
    {
        var s1 = getTypeNameSymbol(t1);
        var s2 = getTypeNameSymbol(t2);
        if (s1 == s2)
        {
            return compareTypeLists(t1.alias.TypeArguments(), t2.alias.TypeArguments());
        }
        if (s1 == null)
        {
            return 1;
        }
        if (s2 == null)
        {
            return -1;
        }
        var c = StringUtil.CompareCodePoints(s1.Name(), s2.Name());
        if (c != 0)
        {
            return c;
        }
        // Keep distinct same-named declarations together before comparing alias arguments or structure.
        return t1.checker.compareSymbols(s1, s2);
    }

    internal static Symbol getTypeNameSymbol(Type t)
    {
        if (t.alias != null)
        {
            return t.alias.symbol;
        }
        if ((t.flags & (TypeFlags.TypeParameter | TypeFlags.StringMapping)) != 0 || (t.objectFlags & (ObjectFlags.ClassOrInterface | ObjectFlags.Reference)) != 0)
        {
            return t.symbol;
        }
        return null;
    }

    internal static Symbol getObjectTypeName(Type t)
    {
        if ((t.objectFlags & (ObjectFlags.ClassOrInterface | ObjectFlags.Reference)) != 0)
        {
            return t.symbol;
        }
        return null;
    }

    internal static int compareTupleTypes(TupleType t1, TupleType t2)
    {
        if (t1 == t2)
        {
            return 0;
        }
        if (t1.@readonly != t2.@readonly)
        {
            return CoreUtil.IfElse(t1.@readonly, 1, -1);
        }
        if (len(t1.elementInfos) != len(t2.elementInfos))
        {
            return len(t1.elementInfos) - len(t2.elementInfos);
        }
        for (var i = 0; i < len(t1.elementInfos); i++)
        {
            var c = (int)t1.elementInfos[i].flags - (int)t2.elementInfos[i].flags;
            if (c != 0)
            {
                return c;
            }
        }
        for (var i = 0; i < len(t1.elementInfos); i++)
        {
            var c = compareElementLabels(t1.elementInfos[i].labeledDeclaration, t2.elementInfos[i].labeledDeclaration);
            if (c != 0)
            {
                return c;
            }
        }
        return 0;
    }

    internal static int compareElementLabels(Node n1, Node n2)
    {
        if (n1 == n2)
        {
            return 0;
        }
        if (n1 == null)
        {
            return -1;
        }
        if (n2 == null)
        {
            return 1;
        }
        return StringUtil.CompareCodePoints(n1.Name().Text(), n2.Name().Text());
    }

    internal static int compareTypeLists(Type[] s1, Type[] s2)
    {
        if (len(s1) != len(s2))
        {
            return len(s1) - len(s2);
        }
        for (var i = 0; i < len(s1); i++)
        {
            var c = CompareTypes(s1[i], s2[i]);
            if (c != 0)
            {
                return c;
            }
        }
        return 0;
    }

    internal static int compareTypeMappers(TypeMapper m1, TypeMapper m2)
    {
        if (m1 == m2)
        {
            return 0;
        }
        if (m1 == null)
        {
            return 1;
        }
        if (m2 == null)
        {
            return -1;
        }
        var kind1 = comparableMapperKind(m1.Kind());
        var kind2 = comparableMapperKind(m2.Kind());
        if (kind1 != kind2)
        {
            return (int)kind1 - (int)kind2;
        }
        switch (kind1)
        {
            case TypeMapperKind.Simple:
            {
                var s1 = castTypeMapper<SimpleTypeMapper>(m1, TypeMapperKind.Simple);
                var s2 = castTypeMapper<SimpleTypeMapper>(m2, TypeMapperKind.Simple);
                var c = CompareTypes(s1.source, s2.source);
                if (c != 0)
                {
                    return c;
                }
                return CompareTypes(s1.target, s2.target);
            }
            case TypeMapperKind.Array:
            {
                var a1 = castTypeMapper<ArrayTypeMapper>(m1, TypeMapperKind.Array);
                var a2 = castTypeMapper<ArrayTypeMapper>(m2, TypeMapperKind.Array);
                var c = compareTypeLists(a1.sources, a2.sources);
                if (c != 0)
                {
                    return c;
                }
                return compareTypeLists(a1.targets, a2.targets);
            }
            case TypeMapperKind.Merged:
            {
                var g1 = castTypeMapper<MergedTypeMapper>(m1, TypeMapperKind.Merged);
                var g2 = castTypeMapper<MergedTypeMapper>(m2, TypeMapperKind.Merged);
                var c = compareTypeMappers(g1.m1, g2.m1);
                if (c != 0)
                {
                    return c;
                }
                return compareTypeMappers(g1.m2, g2.m2);
            }
        }
        return 0;
    }

    // Only simple, array, and merged mappers have a structural ordering; all other
    // kinds compare as equal.
    internal static TypeMapperKind comparableMapperKind(TypeMapperKind kind)
    {
        switch (kind)
        {
            case TypeMapperKind.Simple:
            case TypeMapperKind.Array:
            case TypeMapperKind.Merged:
                return kind;
        }
        return TypeMapperKind.Unknown;
    }

    internal static ModifierFlags getDeclarationModifierFlagsFromSymbol(Symbol s) =>
        getDeclarationModifierFlagsFromSymbolEx(s, false /*isWrite*/);

    internal static ModifierFlags getDeclarationModifierFlagsFromSymbolEx(Symbol s, bool isWrite)
    {
        if ((s.CheckFlags() & CheckFlags.Synthetic) != 0)
        {
            ModifierFlags accessModifier = 0;
            if (!isWrite && (s.CheckFlags() & CheckFlags.ContainsPublic) != 0 || isWrite && (s.CheckFlags() & CheckFlags.ContainsWritePublic) != 0)
            {
                accessModifier = ModifierFlags.Public;
            }
            else if (!isWrite && (s.CheckFlags() & CheckFlags.ContainsProtected) != 0 || isWrite && (s.CheckFlags() & CheckFlags.ContainsWriteProtected) != 0)
            {
                accessModifier = ModifierFlags.Protected;
            }
            else if (!isWrite && (s.CheckFlags() & CheckFlags.ContainsPrivate) != 0 || isWrite && (s.CheckFlags() & CheckFlags.ContainsWritePrivate) != 0)
            {
                accessModifier = ModifierFlags.Private;
            }
            if ((s.CheckFlags() & CheckFlags.ContainsStatic) != 0)
            {
                return accessModifier | ModifierFlags.Static;
            }
            return accessModifier;
        }
        if (s.ValueDeclaration() != null)
        {
            Node declaration = null;
            if (isWrite)
            {
                declaration = CoreUtil.Find<Node>(s.Declarations(), AstUtil.IsSetAccessorDeclaration);
            }
            if (declaration == null && (s.Flags() & SymbolFlags.GetAccessor) != 0)
            {
                declaration = CoreUtil.Find<Node>(s.Declarations(), AstUtil.IsGetAccessorDeclaration);
            }
            if (declaration == null)
            {
                declaration = s.ValueDeclaration();
            }
            var flags = AstUtil.GetCombinedModifierFlags(declaration);
            if (s.Parent() != null && (s.Parent().Flags() & SymbolFlags.Class) != 0)
            {
                return flags;
            }
            return flags & ~ModifierFlags.AccessibilityModifier;
        }
        if ((s.Flags() & SymbolFlags.Prototype) != 0)
        {
            return ModifierFlags.Public | ModifierFlags.Static;
        }
        return ModifierFlags.None;
    }

    internal static bool isExponentiationOperator(Kind kind) => kind == Kind.AsteriskAsteriskToken;

    internal static bool isMultiplicativeOperator(Kind kind) =>
        kind == Kind.AsteriskToken || kind == Kind.SlashToken || kind == Kind.PercentToken;

    internal static bool isMultiplicativeOperatorOrHigher(Kind kind) => isExponentiationOperator(kind) || isMultiplicativeOperator(kind);

    internal static bool isAdditiveOperator(Kind kind) => kind == Kind.PlusToken || kind == Kind.MinusToken;

    internal static bool isAdditiveOperatorOrHigher(Kind kind) => isAdditiveOperator(kind) || isMultiplicativeOperatorOrHigher(kind);

    internal static bool isShiftOperator(Kind kind) =>
        kind == Kind.LessThanLessThanToken || kind == Kind.GreaterThanGreaterThanToken ||
        kind == Kind.GreaterThanGreaterThanGreaterThanToken;

    internal static bool isShiftOperatorOrHigher(Kind kind) => isShiftOperator(kind) || isAdditiveOperatorOrHigher(kind);

    internal static bool isRelationalOperator(Kind kind) =>
        kind == Kind.LessThanToken || kind == Kind.LessThanEqualsToken || kind == Kind.GreaterThanToken ||
        kind == Kind.GreaterThanEqualsToken || kind == Kind.InstanceOfKeyword || kind == Kind.InKeyword;

    internal static bool isRelationalOperatorOrHigher(Kind kind) => isRelationalOperator(kind) || isShiftOperatorOrHigher(kind);

    internal static bool isEqualityOperator(Kind kind) =>
        kind == Kind.EqualsEqualsToken || kind == Kind.EqualsEqualsEqualsToken ||
        kind == Kind.ExclamationEqualsToken || kind == Kind.ExclamationEqualsEqualsToken;

    internal static bool isEqualityOperatorOrHigher(Kind kind) => isEqualityOperator(kind) || isRelationalOperatorOrHigher(kind);

    internal static bool isBitwiseOperator(Kind kind) => kind == Kind.AmpersandToken || kind == Kind.BarToken || kind == Kind.CaretToken;

    internal static bool isBitwiseOperatorOrHigher(Kind kind) => isBitwiseOperator(kind) || isEqualityOperatorOrHigher(kind);

    internal static bool isLogicalOperatorOrHigher(Kind kind) => AstUtil.IsLogicalBinaryOperator(kind) || isBitwiseOperatorOrHigher(kind);

    internal static bool isAssignmentOperatorOrHigher(Kind kind) =>
        kind == Kind.QuestionQuestionToken || isLogicalOperatorOrHigher(kind) || AstUtil.IsAssignmentOperator(kind);

    internal static bool isBinaryOperator(Kind kind) => isAssignmentOperatorOrHigher(kind) || kind == Kind.CommaToken;

    internal static bool isObjectLiteralType(Type t) => (t.objectFlags & ObjectFlags.ObjectLiteral) != 0;

    internal static bool isDeclarationReadonly(Node declaration) =>
        (AstUtil.GetCombinedModifierFlags(declaration) & ModifierFlags.Readonly) != 0 && !AstUtil.IsParameterPropertyDeclaration(declaration, declaration.Parent);

    internal static Node getContainingFunctionOrClassStaticBlock(Node node) =>
        AstUtil.FindAncestor(node.Parent, AstUtil.IsFunctionLikeOrClassStaticBlockDeclaration);

    internal static bool isNodeDescendantOf(Node node, Node ancestor)
    {
        while (node != null)
        {
            if (node == ancestor)
            {
                return true;
            }
            node = node.Parent;
        }
        return false;
    }

    internal static bool isTypeUsableAsPropertyName(Type t) => (t.flags & TypeFlags.StringOrNumberLiteralOrUnique) != 0;

    /// <summary>Gets the symbolic name for a member from its type.</summary>
    internal static string getPropertyNameFromType(Type t)
    {
        if ((t.flags & TypeFlags.StringLiteral) != 0)
        {
            return (string)t.AsLiteralType().value;
        }
        if ((t.flags & TypeFlags.NumberLiteral) != 0)
        {
            return ((Number)t.AsLiteralType().value).String();
        }
        if ((t.flags & TypeFlags.UniqueESSymbol) != 0)
        {
            return t.AsUniqueESSymbolType().name;
        }
        throw new InvalidOperationException("Unhandled case in getPropertyNameFromType");
    }

    internal static bool isThisProperty(Node node) =>
        (AstUtil.IsPropertyAccessExpression(node) || AstUtil.IsElementAccessExpression(node)) && node.Expression().Kind == Kind.ThisKeyword;

    internal static bool isValidNumberString(string s, bool roundTripOnly)
    {
        if (s == "")
        {
            return false;
        }
        var n = JsNumUtil.FromString(s);
        return !n.IsNaN() && !n.IsInf() && (!roundTripOnly || n.String() == s);
    }

    internal static bool isValidBigIntString(string s, bool roundTripOnly)
    {
        if (s == "")
        {
            return false;
        }
        var scanner = TsSharp.Scanning.Scanner.NewScanner();
        scanner.SetSkipTrivia(false);
        var success = true;
        scanner.SetOnError((Message diagnostic, int start, int length, ReadOnlySpan<object> args) => success = false);
        scanner.SetText(s + "n");
        var result = scanner.Scan();
        var negative = result == Kind.MinusToken;
        if (negative)
        {
            result = scanner.Scan();
        }
        var flags = scanner.TokenFlags();
        // validate that
        // * scanning proceeded without error
        // * a bigint can be scanned, and that when it is scanned, it is
        // * the full length of the input string (so the scanner is one character beyond the augmented input length)
        // * it does not contain a numeric separator (the `BigInt` constructor does not accept a numeric separator in its input)
        return success && result == Kind.BigIntLiteral && scanner.TokenEnd() == s.Length + 1 && (flags & TokenFlags.ContainsSeparator) == 0 &&
            (!roundTripOnly || s == pseudoBigIntToString(JsNumUtil.NewPseudoBigInt(JsNumUtil.ParsePseudoBigInt(scanner.TokenValue()), negative)));
    }

    internal static bool isValidESSymbolDeclaration(Node node)
    {
        if (AstUtil.IsVariableDeclaration(node))
        {
            return AstUtil.IsVarConst(node) && AstUtil.IsIdentifier(node.AsVariableDeclaration().Name()) && isVariableDeclarationInVariableStatement(node);
        }
        if (AstUtil.IsPropertyDeclaration(node))
        {
            return hasReadonlyModifier(node) && AstUtil.HasStaticModifier(node);
        }
        return AstUtil.IsPropertySignatureDeclaration(node) && hasReadonlyModifier(node);
    }

    internal static bool isVariableDeclarationInVariableStatement(Node node) =>
        AstUtil.IsVariableDeclarationList(node.Parent) && AstUtil.IsVariableStatement(node.Parent.Parent);

    public static bool IsKnownSymbol(Symbol symbol) => isLateBoundName(symbol.Name());

    public static bool IsPrivateIdentifierSymbol(Symbol symbol)
    {
        if (symbol == null)
        {
            return false;
        }
        return symbol.Name().StartsWith(AstUtil.InternalSymbolNamePrefix + "#", StringComparison.Ordinal);
    }

    internal static bool isLateBoundName(string name) =>
        name.Length >= 2 && name[0] == AstUtil.InternalSymbolNamePrefixChar && name[1] == '@';

    internal static bool isObjectOrArrayLiteralType(Type t) =>
        (t.objectFlags & (ObjectFlags.ObjectLiteral | ObjectFlags.ArrayLiteral)) != 0;

    internal static Node getContainingClassExcludingClassDecorators(Node node)
    {
        var decorator = AstUtil.FindAncestorOrQuit(node.Parent, static (Node n) =>
        {
            if (AstUtil.IsClassLike(n))
            {
                return FindAncestorResult.Quit;
            }
            if (AstUtil.IsDecorator(n))
            {
                return FindAncestorResult.True;
            }
            return FindAncestorResult.False;
        });
        if (decorator != null && AstUtil.IsClassLike(decorator.Parent))
        {
            return AstUtil.GetContainingClass(decorator.Parent);
        }
        if (decorator != null)
        {
            return AstUtil.GetContainingClass(decorator);
        }
        return AstUtil.GetContainingClass(node);
    }

    internal static bool isThisTypeParameter(Type t) =>
        (t.flags & TypeFlags.TypeParameter) != 0 && t.AsTypeParameter().isThisType;

    internal static bool isClassInstanceProperty(Node node)
    {
        if (AstUtil.IsInJSFile(node) && AstUtil.IsExpandoPropertyDeclaration(node))
        {
            var left = node.AsBinaryExpression().Left;
            return (!AstUtil.IsBindableStaticAccessExpression(left, false /*excludeThisKeyword*/) || !AstUtil.IsPrototypeAccess(left.Expression())) &&
                !AstUtil.IsBindableStaticNameExpression(left, true /*excludeThisKeyword*/);
        }
        return node.Parent != null && AstUtil.IsClassLike(node.Parent) && AstUtil.IsPropertyDeclaration(node) && !AstUtil.HasAccessorModifier(node);
    }

    internal static bool isThisInitializedObjectBindingExpression(Node node) =>
        node != null && (AstUtil.IsShorthandPropertyAssignment(node) || AstUtil.IsPropertyAssignment(node)) && AstUtil.IsBinaryExpression(node.Parent.Parent) &&
        node.Parent.Parent.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken &&
        node.Parent.Parent.AsBinaryExpression().Right.Kind == Kind.ThisKeyword;

    internal static bool isThisInitializedDeclaration(Node node) =>
        node != null && AstUtil.IsVariableDeclaration(node) && node.Initializer() != null && node.Initializer().Kind == Kind.ThisKeyword;

    internal static bool isInfinityOrNaNString(string name) => name == "Infinity" || name == "-Infinity" || name == "NaN";

    internal static bool isInAmbientOrTypeNode(Node node) =>
        (node.Flags & NodeFlags.Ambient) != 0 || AstUtil.FindAncestor(node, static (Node n) =>
            AstUtil.IsInterfaceDeclaration(n) || AstUtil.IsTypeOrJSTypeAliasDeclaration(n) || AstUtil.IsTypeLiteralNode(n)) != null;

    internal static bool isLiteralExpressionOfObject(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ObjectLiteralExpression:
            case Kind.ArrayLiteralExpression:
            case Kind.RegularExpressionLiteral:
            case Kind.FunctionExpression:
            case Kind.ClassExpression:
                return true;
        }
        return false;
    }

    internal static bool canHaveFlowNode(Node node) => node.FlowNodeData() != null;

    internal static bool isNonNullAccess(Node node) => AstUtil.IsAccessExpression(node) && AstUtil.IsNonNullExpression(node.Expression());

    internal static Node getBindingElementPropertyName(Node node) => node.PropertyNameOrName();

    internal static bool isCallChain(Node node) => AstUtil.IsCallExpression(node) && (node.Flags & NodeFlags.OptionalChain) != 0;

    internal static bool isSuperCall(Node n) => AstUtil.IsCallExpression(n) && n.Expression().Kind == Kind.SuperKeyword;

    internal static Node[] getMembersOfDeclaration(Node node)
    {
        switch (node.Kind)
        {
            case Kind.InterfaceDeclaration:
            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
            case Kind.TypeLiteral:
                return node.Members();
            case Kind.ObjectLiteralExpression:
                return node.Properties();
        }
        return null;
    }

    internal static bool isInRightSideOfImportOrExportAssignment(Node node)
    {
        while (node.Parent.Kind == Kind.QualifiedName)
        {
            node = node.Parent;
        }

        return node.Parent.Kind == Kind.ImportEqualsDeclaration && node.Parent.AsImportEqualsDeclaration().ModuleReference == node ||
            node.Parent.Kind == Kind.ExportAssignment && node.Parent.Expression() == node;
    }

    internal static bool isJsxIntrinsicTagName(Node tagName) =>
        AstUtil.IsIdentifier(tagName) && ScannerUtil.IsIntrinsicJsxName(tagName.Text()) || AstUtil.IsJsxNamespacedName(tagName);

    internal static Node getContainingObjectLiteral(Node f)
    {
        if ((f.Kind == Kind.MethodDeclaration ||
            f.Kind == Kind.GetAccessor ||
            f.Kind == Kind.SetAccessor) && f.Parent.Kind == Kind.ObjectLiteralExpression)
        {
            return f.Parent;
        }
        else if (f.Kind == Kind.FunctionExpression && f.Parent.Kind == Kind.PropertyAssignment)
        {
            return f.Parent.Parent;
        }
        return null;
    }

    internal static Node isImportTypeQualifierPart(Node node)
    {
        var parent = node.Parent;
        while (AstUtil.IsQualifiedName(parent))
        {
            node = parent;
            parent = parent.Parent;
        }

        if (parent != null && parent.Kind == Kind.ImportType && parent.AsImportTypeNode().Qualifier == node)
        {
            return parent;
        }

        return null;
    }

    internal static bool isInNameOfExpressionWithTypeArgumentsOrHeritageTypeReference(Node node)
    {
        while (node.Parent.Kind == Kind.PropertyAccessExpression || node.Parent.Kind == Kind.QualifiedName)
        {
            node = node.Parent;
        }

        return node.Parent.Kind == Kind.ExpressionWithTypeArguments ||
            AstUtil.IsNameOfHeritageClauseTypeReference(node);
    }

    internal static Symbol getIndexSymbolFromSymbolTable(SymbolTable symbolTable) =>
        symbolTable.Get(AstUtil.InternalSymbolNameIndex);

    // Indicates whether the result of an `Expression` will be unused.
    // NOTE: This requires a node with a valid `parent` pointer.
    internal static bool expressionResultIsUnused(Node node)
    {
        while (true)
        {
            var parent = node.Parent;
            // walk up parenthesized expressions, but keep a pointer to the top-most parenthesized expression
            if (AstUtil.IsParenthesizedExpression(parent))
            {
                node = parent;
                continue;
            }
            // result is unused in an expression statement, `void` expression, or the initializer or incrementer of a `for` loop
            if (AstUtil.IsExpressionStatement(parent) || AstUtil.IsVoidExpression(parent) || AstUtil.IsForStatement(parent) && (parent.Initializer() == node || parent.AsForStatement().Incrementor == node))
            {
                return true;
            }
            if (AstUtil.IsBinaryExpression(parent) && parent.AsBinaryExpression().OperatorToken.Kind == Kind.CommaToken)
            {
                // left side of comma is always unused
                if (node == parent.AsBinaryExpression().Left)
                {
                    return true;
                }
                // right side of comma is unused if parent is unused
                node = parent;
                continue;
            }
            return false;
        }
    }

    internal static string pseudoBigIntToString(PseudoBigInt value) => value.String();

    internal static Node getSuperContainer(Node node, bool stopOnFunctions)
    {
        while (true)
        {
            node = node.Parent;
            if (node == null)
            {
                return null;
            }
            switch (node.Kind)
            {
                case Kind.ComputedPropertyName:
                    node = node.Parent;
                    break;
                case Kind.FunctionDeclaration:
                case Kind.FunctionExpression:
                case Kind.ArrowFunction:
                    if (!stopOnFunctions)
                    {
                        continue;
                    }
                    return node; // Go: fallthrough to the next case, which returns node
                case Kind.PropertyDeclaration:
                case Kind.PropertySignature:
                case Kind.MethodDeclaration:
                case Kind.MethodSignature:
                case Kind.Constructor:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                case Kind.ClassStaticBlockDeclaration:
                    return node;
                case Kind.Decorator:
                    // Decorators are always applied outside of the body of a class or method.
                    if (AstUtil.IsParameterDeclaration(node.Parent) && AstUtil.IsClassElement(node.Parent.Parent))
                    {
                        // If the decorator's parent is a Parameter, we resolve the this container from
                        // the grandparent class declaration.
                        node = node.Parent.Parent;
                    }
                    else if (AstUtil.IsClassElement(node.Parent))
                    {
                        // If the decorator's parent is a class element, we resolve the 'this' container
                        // from the parent class declaration.
                        node = node.Parent;
                    }
                    break;
            }
        }
    }

    internal static bool forEachYieldExpression(Node body, Func<Node, bool> visitor)
    {
        Func<Node, bool> traverse = null;
        traverse = (Node node) =>
        {
            switch (node.Kind)
            {
                case Kind.YieldExpression:
                {
                    if (visitor(node))
                    {
                        return true;
                    }
                    var operand = node.Expression();
                    if (operand == null)
                    {
                        return false;
                    }
                    return traverse(operand);
                }
                case Kind.EnumDeclaration:
                case Kind.InterfaceDeclaration:
                case Kind.ModuleDeclaration:
                case Kind.TypeAliasDeclaration:
                    // These are not allowed inside a generator now, but eventually they may be allowed
                    // as local types. Regardless, skip them to avoid the work.
                    break;
                default:
                    if (AstUtil.IsFunctionLike(node))
                    {
                        if (node.Name() != null && AstUtil.IsComputedPropertyName(node.Name()))
                        {
                            // Note that we will not include methods/accessors of a class because they would require
                            // first descending into the class. This is by design.
                            return traverse(node.Name().Expression());
                        }
                    }
                    else if (!AstUtil.IsPartOfTypeNode(node))
                    {
                        // This is the general case, which should include mostly expressions and statements.
                        // Also includes NodeArrays.
                        return node.ForEachChild(n => traverse(n));
                    }
                    break;
            }
            return false;
        };
        return traverse(body);
    }

    internal static Node getEnclosingContainer(Node node) =>
        AstUtil.FindAncestor(node.Parent, static (Node n) => (BinderUtil.GetContainerFlags(n) & ContainerFlags.IsContainer) != 0);

    internal static Node[] getDeclarationsOfKind(Symbol symbol, Kind kind) =>
        CoreUtil.Filter(symbol.Declarations(), d => d.Kind == kind);

    internal static bool hasType(Node node) => node.Type() != null;

    internal static int getNonRestParameterCount(Signature sig) =>
        len(sig.parameters) - CoreUtil.IfElse(signatureHasRestParameter(sig), 1, 0);

    internal static (int, int) minAndMax<T>(T[] slice, Func<T, int> getValue)
    {
        int minValue = 0, maxValue = 0;
        for (var i = 0; i < len(slice); i++)
        {
            var value = getValue(slice[i]);
            if (i == 0)
            {
                minValue = value;
                maxValue = value;
            }
            else
            {
                minValue = Math.Min(minValue, value);
                maxValue = Math.Max(maxValue, value);
            }
        }
        return (minValue, maxValue);
    }

    internal static TextRange rangeOfTypeParameters(SourceFile sourceFile, NodeList typeParameters) =>
        CoreUtil.NewTextRange(typeParameters.Pos() - 1, Math.Min(sourceFile.Text().Length, ScannerUtil.SkipTrivia(sourceFile.Text(), typeParameters.End()) + 1));

    internal static string tryGetPropertyAccessOrIdentifierToString(Node expr)
    {
        if (AstUtil.IsPropertyAccessExpression(expr))
        {
            var baseStr = tryGetPropertyAccessOrIdentifierToString(expr.Expression());
            if (baseStr != "")
            {
                return baseStr + "." + entityNameToString(expr.Name());
            }
        }
        else if (AstUtil.IsElementAccessExpression(expr))
        {
            var baseStr = tryGetPropertyAccessOrIdentifierToString(expr.Expression());
            if (baseStr != "" && AstUtil.IsPropertyName(expr.AsElementAccessExpression().ArgumentExpression))
            {
                return baseStr + "." + AstUtil.GetPropertyNameForPropertyNameNode(expr.AsElementAccessExpression().ArgumentExpression);
            }
        }
        else if (AstUtil.IsIdentifier(expr))
        {
            return expr.Text();
        }
        else if (AstUtil.IsJsxNamespacedName(expr))
        {
            return entityNameToString(expr);
        }
        return "";
    }

    internal static bool allDeclarationsInSameSourceFile(Symbol symbol)
    {
        if (len(symbol.Declarations()) > 1)
        {
            SourceFile sourceFile = null;
            var declarations = symbol.Declarations();
            for (var i = 0; i < declarations.Length; i++)
            {
                if (i == 0)
                {
                    sourceFile = AstUtil.GetSourceFileOfNode(declarations[i]);
                }
                else if (AstUtil.GetSourceFileOfNode(declarations[i]) != sourceFile)
                {
                    return false;
                }
            }
        }
        return true;
    }

    internal static bool containsNonMissingUndefinedType(Checker c, Type t)
    {
        Type candidate;
        if ((t.flags & TypeFlags.Union) != 0)
        {
            candidate = t.AsUnionType().types[0];
        }
        else
        {
            candidate = t;
        }
        return (candidate.flags & TypeFlags.Undefined) != 0 && candidate != c.missingType;
    }

    internal static Node getAnyImportSyntax(Node node)
    {
        Node importNode;
        switch (node.Kind)
        {
            case Kind.ImportEqualsDeclaration:
                importNode = node;
                break;
            case Kind.ImportClause:
                importNode = node.Parent;
                break;
            case Kind.NamespaceImport:
                importNode = node.Parent.Parent;
                break;
            case Kind.ImportSpecifier:
                importNode = node.Parent.Parent.Parent;
                break;
            default:
                return null;
        }
        return importNode;
    }

    // A reserved member name consists of the byte 0xFE (which is an invalid UTF-8 encoding) followed by one or more
    // characters where the first character is not '@' or '#'. The '@' character indicates that the name is denoted by
    // a well known ES Symbol instance and the '#' character indicates that the name is a PrivateIdentifier.
    internal static bool isReservedMemberName(string name) =>
        name.Length >= 2 && name[0] == AstUtil.InternalSymbolNamePrefixChar && name[1] != '@' && name[1] != '#';

    internal static bool introducesArgumentsExoticObject(Node node)
    {
        switch (node.Kind)
        {
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
                return true;
        }
        return false;
    }

    internal static Symbol[] symbolsToArray(SymbolTable symbols)
    {
        List<Symbol> result = null;
        foreach (var (id, symbol) in symbols.All())
        {
            if (!isReservedMemberName(id))
            {
                (result ??= new()).Add(symbol);
            }
        }
        return result?.ToArray();
    }

    public static Symbol SkipAlias(Symbol symbol, Checker checker)
    {
        if ((symbol.Flags() & SymbolFlags.Alias) != 0)
        {
            return checker.GetAliasedSymbol(symbol);
        }
        return symbol;
    }

    /// <summary>True if the symbol is for an external module, as opposed to a namespace.</summary>
    public static bool IsExternalModuleSymbol(Symbol moduleSymbol) => moduleSymbol.IsExternalModule();

    public static string ValueToString(object value)
    {
        switch (value)
        {
            case string s:
                return "\"" + PrinterUtil.EscapeString(s, QuoteChar.DoubleQuote) + "\"";
            case Number n:
                return n.String();
            case bool b:
                return CoreUtil.IfElse(b, "true", "false");
            case PseudoBigInt p:
                return p.String() + "n";
        }
        throw new InvalidOperationException("unhandled value type in valueToString");
    }

    internal static bool nodeStartsNewLexicalEnvironment(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Constructor:
            case Kind.FunctionExpression:
            case Kind.FunctionDeclaration:
            case Kind.ArrowFunction:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.ModuleDeclaration:
            case Kind.SourceFile:
                return true;
        }
        return false;
    }

    /// <summary>
    /// CreateModuleNotFoundChain computes the diagnostic message and arguments for a module-not-found
    /// error chain entry. This is shared between the checker (initial diagnostic creation) and the
    /// incremental builder (repopulation of cached diagnostics).
    /// Mirrors createModuleNotFoundChain in the TypeScript compiler's utilities.ts.
    /// </summary>
    public static DiagnosticDetails CreateModuleNotFoundChain(Program program, SourceFile file, string moduleReference, ModuleKind mode, string packageName)
    {
        var resolvedModule = program.GetResolvedModule(file, moduleReference, mode);

        if (resolvedModule != null && !resolvedModule.AlternateResult.IsEmpty)
        {
            if (resolvedModule.AlternateResult.ContainsLowercaseDirectorySequence("/node_modules/@types/"))
            {
                packageName = "@types/" + ModuleUtil.MangleScopedPackageName(packageName);
            }
            return new DiagnosticDetails
            {
                Message = Diagnostics.There_are_types_at_0_but_this_result_could_not_be_resolved_when_respecting_package_json_exports_The_1_library_may_need_to_update_its_package_json_or_typings,
                Args = [resolvedModule.AlternateResult, packageName],
            };
        }

        var packagesMap = program.GetPackagesMap();
        if (packagesMap.ContainsKey(ModuleUtil.GetTypesPackageName(packageName)))
        {
            return new DiagnosticDetails
            {
                Message = Diagnostics.If_the_0_package_actually_exposes_this_module_consider_sending_a_pull_request_to_amend_https_Colon_Slash_Slashgithub_com_SlashDefinitelyTyped_SlashDefinitelyTyped_Slashtree_Slashmaster_Slashtypes_Slash_1,
                Args = [packageName, ModuleUtil.MangleScopedPackageName(packageName)],
            };
        }
        if (packagesMap.TryGetValue(packageName, out var hasTypes) && hasTypes)
        {
            return new DiagnosticDetails
            {
                Message = Diagnostics.If_the_0_package_actually_exposes_this_module_try_adding_a_new_declaration_d_ts_file_containing_declare_module_1,
                Args = [packageName, moduleReference],
            };
        }
        return new DiagnosticDetails
        {
            Message = Diagnostics.Try_npm_i_save_dev_types_Slash_1_if_it_exists_or_add_a_new_declaration_d_ts_file_containing_declare_module_0,
            Args = [moduleReference, ModuleUtil.MangleScopedPackageName(packageName)],
        };
    }

    /// <summary>
    /// CreateModeMismatchDetails computes the diagnostic message and arguments for a mode-mismatch
    /// error chain entry. This is shared between the checker (initial diagnostic creation) and the
    /// incremental builder (repopulation of cached diagnostics).
    /// Mirrors createModeMismatchDetails in the TypeScript compiler's utilities.ts.
    /// </summary>
    public static DiagnosticDetails CreateModeMismatchDetails(Program program, SourceFile file)
    {
        var ext = file.FileName().Extension();
        var targetExt = CoreUtil.IfElse(ext == TsPathUtil.ExtensionTs, TsPathUtil.ExtensionMts, CoreUtil.IfElse(ext == TsPathUtil.ExtensionJs, TsPathUtil.ExtensionMjs, ""));
        var meta = program.GetSourceFileMetaData(file.PathKey());
        var packageJsonType = meta.PackageJsonType;
        var packageJsonDirectory = meta.PackageJsonDirectory;

        if (!packageJsonDirectory.IsEmpty && string.IsNullOrEmpty(packageJsonType))
        {
            if (targetExt != "")
            {
                return new DiagnosticDetails
                {
                    Message = Diagnostics.To_convert_this_file_to_an_ECMAScript_module_change_its_file_extension_to_0_or_add_the_field_type_Colon_module_to_1,
                    Args = [targetExt, packageJsonDirectory.ResolveFile("package.json").AsString()],
                };
            }
            return new DiagnosticDetails
            {
                Message = Diagnostics.To_convert_this_file_to_an_ECMAScript_module_add_the_field_type_Colon_module_to_0,
                Args = [packageJsonDirectory.ResolveFile("package.json").AsString()],
            };
        }
        if (targetExt != "")
        {
            return new DiagnosticDetails
            {
                Message = Diagnostics.To_convert_this_file_to_an_ECMAScript_module_change_its_file_extension_to_0_or_create_a_local_package_json_file_with_type_Colon_module,
                Args = [targetExt],
            };
        }
        return new DiagnosticDetails
        {
            Message = Diagnostics.To_convert_this_file_to_an_ECMAScript_module_create_a_local_package_json_file_with_type_Colon_module,
            Args = null,
        };
    }

    internal static Node walkUpOuterExpressions(Node node)
    {
        var parent = node.Parent;
        while (parent != null && AstUtil.IsOuterExpression(parent, OuterExpressionKinds.OEKAll))
        {
            parent = parent.Parent;
        }
        return parent;
    }

    public static Node GetSetAccessorValueParameter(Node accessor)
    {
        var parameters = accessor.Parameters();
        if (len(parameters) > 0)
        {
            var hasThis = parameters.Length == 2 && AstUtil.IsThisParameter(parameters[0]);
            return parameters[CoreUtil.IfElse(hasThis, 1, 0)];
        }
        return null;
    }

    internal static string quotedAndCommaSeparated(string[] items) =>
        string.Join(", ", CoreUtil.Map<string, string>(items, static item => "'" + item + "'"));
}

public sealed partial class Checker
{
    internal bool isOptionalParameter(Node node)
    {
        // !!! TODO: JSDoc support
        if (AstUtil.IsParameterDeclaration(node) && node.QuestionToken() != null)
        {
            return true;
        }
        if (!AstUtil.IsParameterDeclaration(node))
        {
            return false;
        }
        if (node.Initializer() != null)
        {
            var signature = getSignatureFromDeclaration(node.Parent);
            var parameterIndex = CoreUtil.FindIndex<Node>(node.Parent.Parameters(), p => p == node);
            Debug.Assert(parameterIndex >= 0);
            // Only consider syntactic or instantiated parameters as optional, not `void` parameters as this function is used
            // in grammar checks and checking for `void` too early results in parameter types widening too early
            // and causes some noImplicitAny errors to be lost.
            return parameterIndex >= getMinArgumentCountEx(signature, MinArgumentCountFlags.StrongArityForUntypedJS | MinArgumentCountFlags.VoidIsNonOptional);
        }
        var iife = AstUtil.GetImmediatelyInvokedFunctionExpression(node.Parent);
        if (iife != null)
        {
            var parameterIndex = CoreUtil.FindIndex<Node>(node.Parent.Parameters(), p => p == node);
            return node.Type() == null &&
                node.AsParameterDeclaration().DotDotDotToken == null &&
                parameterIndex >= len(getEffectiveCallArguments(iife));
        }
        return false;
    }

    internal void sortSymbols(Symbol[] symbols) => GoSort.SortFunc<Symbol>(symbols, compareSymbolsComparison); // cached delegate

    internal int compareSymbolsWorker(Symbol s1, Symbol s2)
    {
        if (s1 == s2)
        {
            return 0;
        }
        if (s1 == null)
        {
            return 1;
        }
        if (s2 == null)
        {
            return -1;
        }
        if (len(s1.Declarations()) != 0 && len(s2.Declarations()) != 0)
        {
            var r = compareNodes(s1.Declarations()[0], s2.Declarations()[0]);
            if (r != 0)
            {
                return r;
            }
        }
        else if (len(s1.Declarations()) != 0)
        {
            return -1;
        }
        else if (len(s2.Declarations()) != 0)
        {
            return 1;
        }
        var c = StringUtil.CompareCodePoints(s1.Name(), s2.Name());
        if (c != 0)
        {
            return c;
        }
        // Fall back to symbol IDs. This is a last resort that should happen only when symbols have
        // no declaration and duplicate names.
        return AstUtil.GetSymbolId(s1).CompareTo(AstUtil.GetSymbolId(s2));
    }

    internal int compareNodes(Node n1, Node n2)
    {
        if (n1 == n2)
        {
            return 0;
        }
        if (n1 == null)
        {
            return 1;
        }
        if (n2 == null)
        {
            return -1;
        }
        if (n1.Parent != null && n1.Parent == n2.Parent)
        {
            return n1.Pos() - n2.Pos();
        }
        var s1 = AstUtil.GetSourceFileOfNode(n1);
        var s2 = AstUtil.GetSourceFileOfNode(n2);
        if (s1 != s2)
        {
            fileIndexMap.TryGetValue(s1, out var f1);
            fileIndexMap.TryGetValue(s2, out var f2);
            // Order by index of file in the containing program
            return f1 - f2;
        }
        // In the same file, order by source position
        return n1.Pos() - n2.Pos();
    }

    internal temporaryTypeSet getTemporaryTypeSet()
    {
        var set = freeTypeSets;
        if (set == null)
        {
            set = new temporaryTypeSet();
            set.values = new List<Type>(set.inline.Length); // Go: set.inline[:0]
        }
        else
        {
            freeTypeSets = set.next;
            set.next = null;
        }
        return set;
    }

    internal void releaseTemporaryTypeSet(temporaryTypeSet set)
    {
        set.values.Clear(); // Go: clear(set.values); the inline backing array is the List's own storage here
        set.valuesByKey?.Clear();
        // Do not retain arbitrarily large temporary unions and their dedup maps.
        if (set.values.Capacity > 4096)
        {
            set.values = new List<Type>(set.inline.Length);
            set.valuesByKey = null;
        }
        set.next = freeTypeSets;
        freeTypeSets = set;
    }

    internal temporaryPropertyCounts getTemporaryPropertyCounts()
    {
        var counts = freePropertyCounts;
        if (counts == null)
        {
            return new temporaryPropertyCounts();
        }
        freePropertyCounts = counts.next;
        counts.next = null;
        return counts;
    }

    internal void releaseTemporaryPropertyCounts(temporaryPropertyCounts counts)
    {
        var size = counts.Size();
        counts.Clear();
        // Recursive reductions borrow separate maps. Do not retain unusually
        // large property tables or references to their names in the free list.
        if (size > 4096)
        {
            return;
        }
        counts.next = freePropertyCounts;
        freePropertyCounts = counts;
    }

    internal bool isConstantVariable(Symbol symbol) =>
        (symbol.Flags() & SymbolFlags.Variable) != 0 && (getDeclarationNodeFlagsFromSymbol(symbol) & NodeFlags.Constant) != 0;

    internal bool isParameterOrMutableLocalVariable(Symbol symbol)
    {
        // Return true if symbol is a parameter, a catch clause variable, or a mutable local variable
        if (symbol.ValueDeclaration() != null)
        {
            var declaration = AstUtil.GetRootDeclaration(symbol.ValueDeclaration());
            return declaration != null && (AstUtil.IsParameterDeclaration(declaration) || AstUtil.IsVariableDeclaration(declaration) && (AstUtil.IsCatchClause(declaration.Parent) || isMutableLocalVariableDeclaration(declaration)));
        }
        return false;
    }

    internal bool isMutableLocalVariableDeclaration(Node declaration) =>
        // Return true if symbol is a non-exported and non-global `let` variable
        (declaration.Parent.Flags & NodeFlags.Let) != 0 && !((AstUtil.GetCombinedModifierFlags(declaration) & ModifierFlags.Export) != 0 || declaration.Parent.Parent.Kind == Kind.VariableStatement && AstUtil.IsGlobalSourceFile(declaration.Parent.Parent.Parent));

    internal bool callLikeExpressionMayHaveTypeArguments(Node node) =>
        AstUtil.IsCallOrNewExpression(node) || AstUtil.IsTaggedTemplateExpression(node) || AstUtil.IsJsxOpeningLikeElement(node);

    internal bool isCanceled() => ctx.IsCancellationRequested; // Go: c.ctx != nil && c.ctx.Err() != nil

    internal void checkNotCanceled()
    {
        if (wasCanceled)
        {
            throw new InvalidOperationException("Checker was previously cancelled");
        }
    }

    internal Dictionary<string, bool> getPackagesMap()
    {
        if (packagesMap == null)
        {
            packagesMap = new Dictionary<string, bool>();
            var resolvedModules = program.GetResolvedModules();
            foreach (var resolvedModulesInFile in resolvedModules.Values)
            {
                if (resolvedModulesInFile == null)
                {
                    continue; // Go: ranging over a nil map
                }
                foreach (var module in resolvedModulesInFile.Values)
                {
                    if (!string.IsNullOrEmpty(module.PackageId.Name))
                    {
                        packagesMap.TryGetValue(module.PackageId.Name, out var existing);
                        packagesMap[module.PackageId.Name] = existing || module.Extension == TsPathUtil.ExtensionDts;
                    }
                }
            }
        }
        return packagesMap;
    }

    internal bool typesPackageExists(string packageName)
    {
        var packagesMap = getPackagesMap();
        return packagesMap.ContainsKey(ModuleUtil.GetTypesPackageName(packageName));
    }

    internal bool packageBundlesTypes(string packageName)
    {
        var packagesMap = getPackagesMap();
        packagesMap.TryGetValue(packageName, out var hasTypes);
        return hasTypes;
    }

    // Determines whether a did-you-mean error should be a suggestion in an unchecked JS file.
    // Only applies to unchecked JS files without checkJS, // @ts-check or // @ts-nocheck
    // It does not suggest when the suggestion:
    // - Is from a global file that is different from the reference file, or
    // - (optionally) Is a class, or is a this.x property access expression
    internal bool isUncheckedJSSuggestion(Node node, Symbol suggestion, bool excludeClasses)
    {
        var file = AstUtil.GetSourceFileOfNode(node);
        if (file != null)
        {
            if (compilerOptions.CheckJs.IsUnknown() && file.CheckJsDirective == null && (file.ScriptKind == ScriptKind.JS || file.ScriptKind == ScriptKind.JSX))
            {
                SourceFile declarationFile = null;
                if (suggestion != null)
                {
                    var firstDeclaration = CoreUtil.FirstOrNil<Node>(suggestion.Declarations());
                    if (firstDeclaration != null)
                    {
                        declarationFile = AstUtil.GetSourceFileOfNode(firstDeclaration);
                    }
                }
                var suggestionHasNoExtendsOrDecorators = suggestion == null ||
                    suggestion.ValueDeclaration() == null ||
                    !AstUtil.IsClassLike(suggestion.ValueDeclaration()) ||
                    len(AstUtil.GetExtendsHeritageClauseElements(suggestion.ValueDeclaration())) != 0 ||
                    AstUtil.ClassOrConstructorParameterIsDecorated(false, suggestion.ValueDeclaration());
                return !(file != declarationFile && declarationFile != null && AstUtil.IsGlobalSourceFile(declarationFile.AsNode())) &&
                    !(excludeClasses && suggestion != null && (suggestion.Flags() & SymbolFlags.Class) != 0 && suggestionHasNoExtendsOrDecorators) &&
                    !(node != null && excludeClasses && AstUtil.IsPropertyAccessExpression(node) && node.Expression().Kind == Kind.ThisKeyword && suggestionHasNoExtendsOrDecorators);
            }
        }
        return false;
    }

    // Returns if a type is or consists of a JSLiteral object type
    // In addition to objects which are directly literals,
    // * unions where every element is a jsliteral
    // * intersections where at least one element is a jsliteral
    // * and instantiable types constrained to a jsliteral
    // Should all count as literals and not print errors on access or assignment of possibly existing properties.
    // This mirrors the behavior of the index signature propagation, to which this behaves similarly (but doesn't affect assignability or inference).
    internal bool isJSLiteralType(Type t)
    {
        if (noImplicitAny)
        {
            return false;
            // Flag is meaningless under `noImplicitAny` mode
        }
        if ((t.objectFlags & ObjectFlags.JSLiteral) != 0)
        {
            return true;
        }
        if ((t.flags & TypeFlags.Union) != 0)
        {
            return CoreUtil.Every<Type>(t.AsUnionType().types, isJSLiteralType);
        }
        if ((t.flags & TypeFlags.Intersection) != 0)
        {
            return CoreUtil.Some<Type>(t.AsIntersectionType().types, isJSLiteralType);
        }
        if ((t.flags & TypeFlags.Instantiable) != 0)
        {
            var constraint = getResolvedBaseConstraint(t, null);
            return constraint != t && isJSLiteralType(constraint);
        }
        return false;
    }
}

public enum AssignmentKind : int
{
    None = 0,
    Definite = 1,
    Compound = 2,
}

public static partial class CheckerUtil
{
    // orderedSetMapThreshold is the size at which an orderedSet materializes its dedup map.
    // Below this, contains() scans the values slice.
    internal const int orderedSetMapThreshold = 16;
}

internal partial class orderedSet<T>
{
    internal HashSet<T> valuesByKey;
    internal List<T> values; // Go: appended slice

    internal bool contains(T value)
    {
        if (valuesByKey == null)
        {
            return values != null && values.Contains(value);
        }
        return valuesByKey.Contains(value);
    }

    internal void add(T value)
    {
        (values ??= new()).Add(value);
        // Small sets are served by a linear scan over values; only materialize the map once the set
        // grows large enough for hashing to win.
        if (valuesByKey == null)
        {
            if (values.Count <= orderedSetMapThreshold)
            {
                return;
            }
            valuesByKey = new HashSet<T>(values.Count);
            for (var i = 0; i < values.Count - 1; i++)
            {
                valuesByKey.Add(values[i]);
            }
        }
        valuesByKey.Add(value);
    }

    // replace preserves order. The caller must ensure newValue is not already in the set.
    internal bool replace(T oldValue, T newValue)
    {
        if (!contains(oldValue))
        {
            return false;
        }
        values[values.IndexOf(oldValue)] = newValue;
        if (valuesByKey != null)
        {
            valuesByKey.Remove(oldValue);
            valuesByKey.Add(newValue);
        }
        return true;
    }
}

/// <summary>
/// Composite type construction often finds an existing interned type. Borrow
/// workspace for normalization, and copy constituents only when publishing a
/// new type. Each recursive construction borrows a separate set.
/// </summary>
/// <remarks>Go embeds orderedSet[*Type] and an inline [16]*Type backing array; here the class derives from
/// orderedSet&lt;Type&gt; and the List's own storage plays the inline array (PERF: same reuse, no separate array).</remarks>
internal sealed partial class temporaryTypeSet : orderedSet<Type>
{
    internal readonly Type[] inline = new Type[16];
    internal temporaryTypeSet next;
}

/// <summary>temporaryPropertyCounts counts property names in first-occurrence order.</summary>
internal sealed partial class temporaryPropertyCounts
{
    internal List<propertyCount> entries; // Go: appended slice
    internal Dictionary<string, int> indices;
    internal temporaryPropertyCounts next;

    public void Add(string name)
    {
        if (indices != null && indices.TryGetValue(name, out var i))
        {
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(entries)[i].count++;
            return;
        }
        AddNew(name);
    }

    /// <summary>AddNew adds a name known not to have been added yet, skipping the lookup.</summary>
    public void AddNew(string name)
    {
        indices ??= new Dictionary<string, int>();
        entries ??= new List<propertyCount>();
        indices[name] = entries.Count;
        entries.Add(new propertyCount { name = name, count = 1 });
    }

    public int Count(string name)
    {
        if (indices != null && indices.TryGetValue(name, out var i))
        {
            return entries[i].count;
        }
        return 0;
    }

    public int Size() => len(entries);

    public void Clear()
    {
        entries?.Clear();
        indices?.Clear();
    }
}

internal partial struct propertyCount
{
    internal string name;
    internal int count;
}

public partial struct FeatureMapEntry
{
    internal string lib;
    internal string[] props;
}

/// <summary>
/// DiagnosticDetails holds a resolved diagnostic message and its arguments,
/// used for sharing diagnostic chain computation between the checker and incremental builder.
/// </summary>
public partial struct DiagnosticDetails
{
    public Message Message;
    public object[] Args;
}

public static partial class CheckerUtil
{
    // utilities.go:1443 (Go: sync.OnceValue)
    internal static readonly Func<Dictionary<string, FeatureMapEntry[]>> getFeatureMap = CoreUtil.Memoize(() =>
        new Dictionary<string, FeatureMapEntry[]>
        {
            ["Array"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["find", "findIndex", "fill", "copyWithin", "entries", "keys", "values"] },
                new FeatureMapEntry { lib = "es2016", props = ["includes"] },
                new FeatureMapEntry { lib = "es2019", props = ["flat", "flatMap"] },
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["Iterator"] =
            [
                new FeatureMapEntry { lib = "es2015", props = [] },
            ],
            ["IteratorConstructor"] =
            [
                new FeatureMapEntry { lib = "es2026", props = ["concat"] },
            ],
            ["RawJSON"] =
            [
                new FeatureMapEntry { lib = "es2026", props = [] },
            ],
            ["JSON"] =
            [
                new FeatureMapEntry { lib = "es2026", props = ["isRawJSON", "rawJSON"] },
            ],
            ["AsyncIterator"] =
            [
                new FeatureMapEntry { lib = "es2015", props = [] },
            ],
            ["ArrayBuffer"] =
            [
                new FeatureMapEntry { lib = "es2024", props = ["maxByteLength", "resizable", "resize", "detached", "transfer", "transferToFixedLength"] },
            ],
            ["Atomics"] =
            [
                new FeatureMapEntry { lib = "es2017", props = ["add", "and", "compareExchange", "exchange", "isLockFree", "load", "or", "store", "sub", "wait", "notify", "xor"] },
                new FeatureMapEntry { lib = "es2024", props = ["waitAsync"] },
            ],
            ["SharedArrayBuffer"] =
            [
                new FeatureMapEntry { lib = "es2017", props = ["byteLength", "slice"] },
                new FeatureMapEntry { lib = "es2024", props = ["growable", "maxByteLength", "grow"] },
            ],
            ["AsyncIterable"] =
            [
                new FeatureMapEntry { lib = "es2018", props = [] },
            ],
            ["AsyncIterableIterator"] =
            [
                new FeatureMapEntry { lib = "es2018", props = [] },
            ],
            ["AsyncGenerator"] =
            [
                new FeatureMapEntry { lib = "es2018", props = [] },
            ],
            ["AsyncGeneratorFunction"] =
            [
                new FeatureMapEntry { lib = "es2018", props = [] },
            ],
            ["RegExp"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["flags", "sticky", "unicode"] },
                new FeatureMapEntry { lib = "es2018", props = ["dotAll"] },
                new FeatureMapEntry { lib = "es2024", props = ["unicodeSets"] },
            ],
            ["RegExpConstructor"] =
            [
                new FeatureMapEntry { lib = "es2025", props = ["escape"] },
            ],
            ["Reflect"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["apply", "construct", "defineProperty", "deleteProperty", "get", "getOwnPropertyDescriptor", "getPrototypeOf", "has", "isExtensible", "ownKeys", "preventExtensions", "set", "setPrototypeOf"] },
            ],
            ["ArrayConstructor"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["from", "of"] },
                new FeatureMapEntry { lib = "es2026", props = ["fromAsync"] },
            ],
            ["ObjectConstructor"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["assign", "getOwnPropertySymbols", "keys", "is", "setPrototypeOf"] },
                new FeatureMapEntry { lib = "es2017", props = ["values", "entries", "getOwnPropertyDescriptors"] },
                new FeatureMapEntry { lib = "es2019", props = ["fromEntries"] },
                new FeatureMapEntry { lib = "es2022", props = ["hasOwn"] },
                new FeatureMapEntry { lib = "es2024", props = ["groupBy"] },
            ],
            ["NumberConstructor"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["isFinite", "isInteger", "isNaN", "isSafeInteger", "parseFloat", "parseInt"] },
            ],
            ["Math"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["clz32", "imul", "sign", "log10", "log2", "log1p", "expm1", "cosh", "sinh", "tanh", "acosh", "asinh", "atanh", "hypot", "trunc", "fround", "cbrt"] },
                new FeatureMapEntry { lib = "es2025", props = ["f16round"] },
                new FeatureMapEntry { lib = "es2026", props = ["sumPrecise"] },
            ],
            ["Map"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["entries", "keys", "values"] },
                new FeatureMapEntry { lib = "es2026", props = ["getOrInsert", "getOrInsertComputed"] },
            ],
            ["MapConstructor"] =
            [
                new FeatureMapEntry { lib = "es2024", props = ["groupBy"] },
            ],
            ["Set"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["entries", "keys", "values"] },
                new FeatureMapEntry { lib = "es2025", props = ["union", "intersection", "difference", "symmetricDifference", "isSubsetOf", "isSupersetOf", "isDisjointFrom"] },
            ],
            ["PromiseConstructor"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["all", "race", "reject", "resolve"] },
                new FeatureMapEntry { lib = "es2020", props = ["allSettled"] },
                new FeatureMapEntry { lib = "es2021", props = ["any"] },
                new FeatureMapEntry { lib = "es2024", props = ["withResolvers"] },
                new FeatureMapEntry { lib = "es2025", props = ["try"] },
            ],
            ["Symbol"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["for", "keyFor"] },
                new FeatureMapEntry { lib = "es2019", props = ["description"] },
            ],
            ["WeakMap"] =
            [
                new FeatureMapEntry { lib = "es2015", props = [] },
                new FeatureMapEntry { lib = "es2026", props = ["getOrInsert", "getOrInsertComputed"] },
            ],
            ["WeakSet"] =
            [
                new FeatureMapEntry { lib = "es2015", props = [] },
            ],
            ["String"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["codePointAt", "includes", "endsWith", "normalize", "repeat", "startsWith", "anchor", "big", "blink", "bold", "fixed", "fontcolor", "fontsize", "italics", "link", "small", "strike", "sub", "sup"] },
                new FeatureMapEntry { lib = "es2017", props = ["padStart", "padEnd"] },
                new FeatureMapEntry { lib = "es2019", props = ["trimStart", "trimEnd", "trimLeft", "trimRight"] },
                new FeatureMapEntry { lib = "es2020", props = ["matchAll"] },
                new FeatureMapEntry { lib = "es2021", props = ["replaceAll"] },
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2024", props = ["isWellFormed", "toWellFormed"] },
            ],
            ["StringConstructor"] =
            [
                new FeatureMapEntry { lib = "es2015", props = ["fromCodePoint", "raw"] },
            ],
            ["DateTimeFormat"] =
            [
                new FeatureMapEntry { lib = "es2017", props = ["formatToParts"] },
            ],
            ["Promise"] =
            [
                new FeatureMapEntry { lib = "es2015", props = [] },
                new FeatureMapEntry { lib = "es2018", props = ["finally"] },
            ],
            ["RegExpMatchArray"] =
            [
                new FeatureMapEntry { lib = "es2018", props = ["groups"] },
            ],
            ["RegExpExecArray"] =
            [
                new FeatureMapEntry { lib = "es2018", props = ["groups"] },
            ],
            ["Intl"] =
            [
                new FeatureMapEntry { lib = "es2018", props = ["PluralRules"] },
                new FeatureMapEntry { lib = "es2020", props = ["RelativeTimeFormat", "Locale", "DisplayNames"] },
                new FeatureMapEntry { lib = "es2021", props = ["ListFormat", "DateTimeFormat"] },
                new FeatureMapEntry { lib = "es2022", props = ["Segmenter"] },
                new FeatureMapEntry { lib = "es2025", props = ["DurationFormat"] },
            ],
            ["NumberFormat"] =
            [
                new FeatureMapEntry { lib = "es2018", props = ["formatToParts"] },
            ],
            ["SymbolConstructor"] =
            [
                new FeatureMapEntry { lib = "es2020", props = ["matchAll"] },
                new FeatureMapEntry { lib = "esnext", props = ["metadata", "dispose", "asyncDispose"] },
            ],
            ["DataView"] =
            [
                new FeatureMapEntry { lib = "es2020", props = ["setBigInt64", "setBigUint64", "getBigInt64", "getBigUint64"] },
                new FeatureMapEntry { lib = "es2025", props = ["setFloat16", "getFloat16"] },
            ],
            ["BigInt"] =
            [
                new FeatureMapEntry { lib = "es2020", props = [] },
            ],
            ["RelativeTimeFormat"] =
            [
                new FeatureMapEntry { lib = "es2020", props = ["format", "formatToParts", "resolvedOptions"] },
            ],
            ["Int8Array"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["Uint8Array"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
                new FeatureMapEntry { lib = "es2026", props = ["toBase64", "setFromBase64", "toHex", "setFromHex"] },
            ],
            ["Uint8ClampedArray"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["Int16Array"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["Uint16Array"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["Int32Array"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["Uint32Array"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["Float16Array"] =
            [
                new FeatureMapEntry { lib = "es2025", props = [] },
            ],
            ["Float32Array"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["Float64Array"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["BigInt64Array"] =
            [
                new FeatureMapEntry { lib = "es2020", props = [] },
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["BigUint64Array"] =
            [
                new FeatureMapEntry { lib = "es2020", props = [] },
                new FeatureMapEntry { lib = "es2022", props = ["at"] },
                new FeatureMapEntry { lib = "es2023", props = ["findLastIndex", "findLast", "toReversed", "toSorted", "toSpliced", "with"] },
            ],
            ["Error"] =
            [
                new FeatureMapEntry { lib = "es2022", props = ["cause"] },
            ],
            ["ErrorConstructor"] =
            [
                new FeatureMapEntry { lib = "es2026", props = ["isError"] },
            ],
            ["Uint8ArrayConstructor"] =
            [
                new FeatureMapEntry { lib = "es2026", props = ["fromBase64", "fromHex"] },
            ],
            ["DisposableStack"] =
            [
                new FeatureMapEntry { lib = "esnext", props = [] },
            ],
            ["AsyncDisposableStack"] =
            [
                new FeatureMapEntry { lib = "esnext", props = [] },
            ],
            ["Date"] =
            [
                new FeatureMapEntry { lib = "esnext", props = ["toTemporalInstant"] },
            ],
        });
}
