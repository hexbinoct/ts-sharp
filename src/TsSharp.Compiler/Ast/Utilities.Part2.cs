// Ported from TypeScript v7.1.2: tsc/internal/ast/utilities.go (lines 1572-3121, Go function order)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Ast;

public static partial class AstUtil
{
    public static JSDeclarationKind GetAssignmentDeclarationKind(Node node)
    {
        switch (node.Kind)
        {
            case Kind.BinaryExpression:
                var bin = node.AsBinaryExpression();
                if (bin.OperatorToken.Kind == Kind.EqualsToken && IsAccessExpression(bin.Left))
                {
                    if (IsInJSFile(bin.Left))
                    {
                        if (IsModuleExportsAccessExpression(bin.Left) && !IsExportsIdentifier(bin.Right))
                        {
                            return JSDeclarationKind.ModuleExports;
                        }
                        if ((IsModuleExportsAccessExpression(bin.Left.Expression()) || IsExportsIdentifier(bin.Left.Expression())) &&
                            GetElementOrPropertyAccessName(bin.Left) != null)
                        {
                            return JSDeclarationKind.ExportsProperty;
                        }
                        if (bin.Left.Expression().Kind == Kind.ThisKeyword)
                        {
                            return JSDeclarationKind.ThisProperty;
                        }
                    }
                    if (bin.Left.Kind == Kind.PropertyAccessExpression && IsEntityNameExpressionEx(bin.Left.Expression(), IsInJSFile(bin.Left)) && IsIdentifier(bin.Left.Name()) ||
                        bin.Left.Kind == Kind.ElementAccessExpression && IsEntityNameExpressionEx(bin.Left.Expression(), IsInJSFile(bin.Left)))
                    {
                        return JSDeclarationKind.Property;
                    }
                }
                break;
            case Kind.CallExpression:
                if (IsInJSFile(node) && IsBindableObjectDefinePropertyCall(node))
                {
                    var entityName = node.Arguments()[0];
                    if (IsExportsIdentifier(entityName) || IsModuleExportsAccessExpression(entityName))
                    {
                        return JSDeclarationKind.ObjectDefinePropertyExports;
                    }
                    return JSDeclarationKind.ObjectDefinePropertyValue;
                }
                break;
        }
        return JSDeclarationKind.None;
    }

    public static bool IsBindableObjectDefinePropertyCall(Node node)
    {
        var args = node.Arguments();
        if (args != null && args.Length == 3)
        {
            var expr = node.Expression();
            if (IsPropertyAccessExpression(expr) &&
                IsIdentifier(expr.Expression()) && expr.Expression().Text() == "Object" &&
                expr.Name().Text() == "defineProperty" &&
                IsStringOrNumericLiteralLike(args[1]) &&
                IsBindableStaticNameExpression(args[0], true /*excludeThisKeyword*/))
            {
                return true;
            }
        }
        return false;
    }

    /**
     * A declaration has a dynamic name if all of the following are true:
     *   1. The declaration has a computed property name.
     *   2. The computed name is *not* expressed as a StringLiteral.
     *   3. The computed name is *not* expressed as a NumericLiteral.
     *   4. The computed name is *not* expressed as a PlusToken or MinusToken
     *      immediately followed by a NumericLiteral.
     */
    public static bool HasDynamicName(Node declaration)
    {
        var name = GetNameOfDeclaration(declaration);
        return name != null && IsDynamicName(name);
    }

    public static bool IsDynamicName(Node name)
    {
        Node expr;
        switch (name.Kind)
        {
            case Kind.ComputedPropertyName:
                expr = name.Expression();
                break;
            case Kind.ElementAccessExpression:
                expr = SkipParentheses(name.AsElementAccessExpression().ArgumentExpression);
                break;
            default:
                return false;
        }
        return !IsStringOrNumericLiteralLike(expr) && !IsSignedNumericLiteral(expr);
    }

    public static bool IsEntityNameExpression(Node node) => IsEntityNameExpressionEx(node, false /*allowJS*/);

    public static bool IsEntityNameExpressionEx(Node node, bool allowJS) =>
        IsIdentifier(node) ||
        IsPropertyAccessEntityNameExpression(node, allowJS) ||
        allowJS && (node.Kind == Kind.ThisKeyword || isElementAccessEntityNameExpression(node, allowJS));

    public static bool IsPropertyAccessEntityNameExpression(Node node, bool allowJS) =>
        IsPropertyAccessExpression(node) && IsIdentifier(node.Name()) && IsEntityNameExpressionEx(node.Expression(), allowJS);

    internal static bool isElementAccessEntityNameExpression(Node node, bool allowJS) =>
        IsElementAccessExpression(node) && IsStringOrNumericLiteralLike(node.AsElementAccessExpression().ArgumentExpression) && IsEntityNameExpressionEx(node.Expression(), allowJS);

    public static bool IsDottedName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.ThisKeyword:
            case Kind.SuperKeyword:
            case Kind.MetaProperty:
                return true;
            case Kind.PropertyAccessExpression:
            case Kind.ParenthesizedExpression:
                return IsDottedName(node.Expression());
        }
        return false;
    }

    public static bool IsAmbientModule(Node node) =>
        IsModuleDeclaration(node) && (node.AsModuleDeclaration().Name().Kind == Kind.StringLiteral || IsGlobalScopeAugmentation(node));

    public static bool IsAmbientModuleSymbolName(string s)
    {
        var (_, ok) = TryGetAmbientModuleNameFromSymbolName(s);
        return ok;
    }

    // Ambient module symbols are either of the form `"modulename"` or `InternalSymbolNamePrefix + "\"modulename\"pattern@nodeId"`;
    // see `getDeclarationName`.
    public static (string name, bool ok) TryGetAmbientModuleNameFromSymbolName(string s)
    {
        // Go: strings.HasPrefix(s, "\"") && strings.HasSuffix(s, "\"") — a lone `"` satisfies both, and Go's
        // s[1:len(s)-1] would then panic (1 > 0); C#'s s[1..^1] throws as well.
        if (s.StartsWith('"') && s.EndsWith('"'))
        {
            return (s[1..^1], true);
        }

        var patternPrefix = InternalSymbolNamePrefix + "\"";
        if (!s.StartsWith(patternPrefix, StringComparison.Ordinal))
        {
            return ("", false);
        }
        var rest = s.AsSpan(patternPrefix.Length);
        var markerIndex = rest.LastIndexOf("\"pattern@", StringComparison.Ordinal);
        if (markerIndex < 1)
        {
            return ("", false);
        }
        return (rest[..markerIndex].ToString(), true);
    }

    public static bool IsExternalModule(SourceFile file) => file.ExternalModuleIndicator != null;

    public static bool IsExternalOrCommonJSModule(SourceFile file) =>
        file.ExternalModuleIndicator != null || file.CommonJSModuleIndicator != null;

    // TODO: Should we deprecate `IsExternalOrCommonJSModule` in favor of this function?
    public static bool IsEffectiveExternalModule(SourceFile node, CompilerOptions compilerOptions) =>
        IsExternalModule(node) || (isCommonJSContainingModuleKind(compilerOptions.GetEmitModuleKind()) && node.CommonJSModuleIndicator != null);

    internal static bool isCommonJSContainingModuleKind(ModuleKind kind) =>
        kind == ModuleKind.CommonJS || ModuleKind.Node16 <= kind && kind <= ModuleKind.NodeNext;

    public static bool IsExternalModuleIndicator(Node node) =>
        // Exported top-level member indicates moduleness
        IsAnyImportOrReExport(node) || IsExportAssignment(node) || HasSyntacticModifier(node, ModifierFlags.Export);

    public static bool IsExportNamespaceAsDefaultDeclaration(Node node)
    {
        if (IsExportDeclaration(node))
        {
            var decl = node.AsExportDeclaration();
            return IsNamespaceExport(decl.ExportClause) && ModuleExportNameIsDefault(decl.ExportClause.Name());
        }
        return false;
    }

    public static bool IsGlobalScopeAugmentation(Node node) =>
        IsModuleDeclaration(node) && node.AsModuleDeclaration().Keyword == Kind.GlobalKeyword;

    public static bool IsModuleAugmentationExternal(Node node)
    {
        // external module augmentation is a ambient module declaration that is either:
        // - defined in the top level scope and source file is an external module
        // - defined inside ambient module declaration located in the top level scope and source file not an external module
        switch (node.Parent.Kind)
        {
            case Kind.SourceFile:
                return IsExternalModule(node.Parent.AsSourceFile());
            case Kind.ModuleBlock:
                var grandParent = node.Parent.Parent;
                return IsAmbientModule(grandParent) && IsSourceFile(grandParent.Parent) && !IsExternalModule(grandParent.Parent.AsSourceFile());
        }
        return false;
    }

    public static bool IsModuleWithStringLiteralName(Node node) =>
        IsModuleDeclaration(node) && node.Name().Kind == Kind.StringLiteral;

    public static Node GetContainingClass(Node node) => FindAncestor(node.Parent, IsClassLike);

    public static Node[] GetExtendsHeritageClauseElements(Node node) => GetHeritageElements(node, Kind.ExtendsKeyword);

    public static Node[] GetImplementsHeritageClauseElements(Node node) => GetHeritageElements(node, Kind.ImplementsKeyword);

    public static Node[] GetHeritageElements(Node node, Kind kind)
    {
        var clause = GetHeritageClause(node, kind);
        if (clause != null)
        {
            return clause.AsHeritageClause().Types.Nodes;
        }
        return null;
    }

    // GetHeritageClauseElementName returns the expression or type name of a heritage clause element.
    public static Node GetHeritageClauseElementName(Node node)
    {
        if (IsTypeReferenceNode(node))
        {
            return node.AsTypeReferenceNode().TypeName;
        }
        return node.AsExpressionWithTypeArguments().Expression;
    }

    public static bool IsNameOfHeritageClauseTypeReference(Node node)
    {
        while (IsQualifiedName(node.Parent))
        {
            node = node.Parent;
        }
        return IsTypeReferenceNode(node.Parent) &&
            node.Parent.AsTypeReferenceNode().TypeName == node &&
            IsHeritageClause(node.Parent.Parent);
    }

    public static Node GetHeritageClause(Node node, Kind kind)
    {
        var clauses = getHeritageClauses(node);
        if (clauses != null)
        {
            foreach (var clause in clauses.Span)
            {
                if (clause.AsHeritageClause().Token == kind)
                {
                    return clause;
                }
            }
        }
        return null;
    }

    internal static NodeList getHeritageClauses(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ClassDeclaration:
                return node.AsClassDeclaration().HeritageClauses;
            case Kind.ClassExpression:
                return node.AsClassExpression().HeritageClauses;
            case Kind.InterfaceDeclaration:
                return node.AsInterfaceDeclaration().HeritageClauses;
        }
        return null;
    }

    public static bool IsPartOfTypeQuery(Node node)
    {
        while (node.Kind == Kind.QualifiedName || node.Kind == Kind.Identifier)
        {
            node = node.Parent;
        }
        return node.Kind == Kind.TypeQuery;
    }

    /**
     * This function returns true if the this node's root declaration is a parameter.
     * For example, passing a `ParameterDeclaration` will return true, as will passing a
     * binding element that is a child of a `ParameterDeclaration`.
     *
     * If you are looking to test that a `Node` is a `ParameterDeclaration`, use `isParameter`.
     */
    public static bool IsPartOfParameterDeclaration(Node node) => GetRootDeclaration(node).Kind == Kind.Parameter;

    public static bool IsInTopLevelContext(Node node)
    {
        // The name of a class or function declaration is a BindingIdentifier in its surrounding scope.
        if (IsIdentifier(node))
        {
            var parent = node.Parent;
            if ((IsClassDeclaration(parent) || IsFunctionDeclaration(parent)) && parent.Name() == node)
            {
                node = parent;
            }
        }
        var container = GetThisContainer(node, true /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
        return IsSourceFile(container);
    }

    public static Node GetThisContainer(Node node, bool includeArrowFunctions, bool includeClassComputedPropertyName)
    {
        while (true)
        {
            node = node.Parent;
            if (node == null)
            {
                throw new InvalidOperationException("nil parent in getThisContainer");
            }
            switch (node.Kind)
            {
                case Kind.ComputedPropertyName:
                    if (includeClassComputedPropertyName && IsClassLike(node.Parent.Parent))
                    {
                        return node;
                    }
                    node = node.Parent.Parent;
                    break;
                case Kind.Decorator:
                    if (node.Parent.Kind == Kind.Parameter && IsClassElement(node.Parent.Parent))
                    {
                        // If the decorator's parent is a ParameterDeclaration, we resolve the this container from
                        // the grandparent class declaration.
                        node = node.Parent.Parent;
                    }
                    else if (IsClassElement(node.Parent))
                    {
                        // If the decorator's parent is a class element, we resolve the 'this' container
                        // from the parent class declaration.
                        node = node.Parent;
                    }
                    break;
                case Kind.ArrowFunction:
                    if (includeArrowFunctions)
                    {
                        return node;
                    }
                    break;
                case Kind.FunctionDeclaration:
                case Kind.FunctionExpression:
                case Kind.ModuleDeclaration:
                case Kind.ClassStaticBlockDeclaration:
                case Kind.PropertyDeclaration:
                case Kind.PropertySignature:
                case Kind.MethodDeclaration:
                case Kind.MethodSignature:
                case Kind.Constructor:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                case Kind.CallSignature:
                case Kind.ConstructSignature:
                case Kind.IndexSignature:
                case Kind.EnumDeclaration:
                case Kind.SourceFile:
                    return node;
            }
        }
    }

    public static Node GetSuperContainer(Node node, bool stopOnFunctions)
    {
        for (node = node.Parent; node != null; node = node.Parent)
        {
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
                    return node;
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
                    if (node.Parent.Kind == Kind.Parameter && IsClassElement(node.Parent.Parent))
                    {
                        // If the decorator's parent is a ParameterDeclaration, we resolve the this container from
                        // the grandparent class declaration.
                        node = node.Parent.Parent;
                    }
                    else if (IsClassElement(node.Parent))
                    {
                        // If the decorator's parent is a class element, we resolve the 'this' container
                        // from the parent class declaration.
                        node = node.Parent;
                    }
                    break;
            }
        }
        return null;
    }

    public static Node GetImmediatelyInvokedFunctionExpression(Node fn)
    {
        if (IsFunctionExpressionOrArrowFunction(fn))
        {
            var prev = fn;
            var parent = fn.Parent;
            while (IsParenthesizedExpression(parent))
            {
                prev = parent;
                parent = parent.Parent;
            }
            if (IsCallExpression(parent) && parent.Expression() == prev)
            {
                return parent;
            }
        }
        return null;
    }

    public static bool IsEnumConst(Node node) => (GetCombinedModifierFlags(node) & ModifierFlags.Const) != 0;

    public static bool ExpressionIsAlias(Node node) => IsEntityNameExpression(node) || IsClassExpression(node);

    public static bool IsInstanceOfExpression(Node node) =>
        IsBinaryExpression(node) && node.AsBinaryExpression().OperatorToken.Kind == Kind.InstanceOfKeyword;

    public static bool IsAnyImportOrReExport(Node node) => IsImportNode(node) || IsExportDeclaration(node);

    public static bool IsImportNode(Node node) => IsAnyImportSyntax(node) || NodeKindIs(node, Kind.JSImportDeclaration);

    // Checks if the node is a genuine import declation. In particular the re-parsed KindJSImportDeclaration
    // is explicitly excluded because the callers of this function are typically not prepared to handle it properly.
    // For more permissive check, use IsImportNode.
    public static bool IsAnyImportSyntax(Node node) => NodeKindIs(node, Kind.ImportDeclaration, Kind.ImportEqualsDeclaration);

    public static bool IsJsonSourceFile(SourceFile file) => file.ScriptKind == ScriptKind.JSON;

    public static bool IsInJsonFile(Node node) => (node.Flags & NodeFlags.JsonFile) != 0;

    public static Node GetExternalModuleName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ExportDeclaration:
                return node.ModuleSpecifier();
            case Kind.ImportEqualsDeclaration:
                if (node.AsImportEqualsDeclaration().ModuleReference.Kind == Kind.ExternalModuleReference)
                {
                    return node.AsImportEqualsDeclaration().ModuleReference.Expression();
                }
                return null;
            case Kind.ImportType:
                return getImportTypeNodeLiteral(node);
            case Kind.CallExpression:
                return CoreUtil.FirstOrNil<Node>(node.Arguments());
            case Kind.ModuleDeclaration:
                if (IsStringLiteral(node.AsModuleDeclaration().Name()))
                {
                    return node.AsModuleDeclaration().Name();
                }
                return null;
        }
        throw new InvalidOperationException("Unhandled case in getExternalModuleName");
    }

    public static bool HasImportAttributes(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ExportDeclaration:
            case Kind.ImportType:
                return true;
        }
        return false;
    }

    public static Node GetImportAttributes(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                return node.AsImportDeclaration().Attributes;
            case Kind.ExportDeclaration:
                return node.AsExportDeclaration().Attributes;
            case Kind.ImportType:
                return node.AsImportTypeNode().Attributes;
        }
        throw new InvalidOperationException("Unhandled case in getImportAttributes: " + node.Kind.String());
    }

    internal static Node getImportTypeNodeLiteral(Node node)
    {
        if (IsImportTypeNode(node))
        {
            var importTypeNode = node.AsImportTypeNode();
            if (IsLiteralTypeNode(importTypeNode.Argument))
            {
                var literalTypeNode = importTypeNode.Argument.AsLiteralTypeNode();
                if (IsStringLiteral(literalTypeNode.Literal))
                {
                    return literalTypeNode.Literal;
                }
            }
        }
        return null;
    }

    public static bool IsExpressionNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.SuperKeyword:
            case Kind.NullKeyword:
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.RegularExpressionLiteral:
            case Kind.ArrayLiteralExpression:
            case Kind.ObjectLiteralExpression:
            case Kind.PropertyAccessExpression:
            case Kind.ElementAccessExpression:
            case Kind.CallExpression:
            case Kind.NewExpression:
            case Kind.TaggedTemplateExpression:
            case Kind.AsExpression:
            case Kind.TypeAssertionExpression:
            case Kind.SatisfiesExpression:
            case Kind.NonNullExpression:
            case Kind.ParenthesizedExpression:
            case Kind.FunctionExpression:
            case Kind.ClassExpression:
            case Kind.ArrowFunction:
            case Kind.VoidExpression:
            case Kind.DeleteExpression:
            case Kind.TypeOfExpression:
            case Kind.PrefixUnaryExpression:
            case Kind.PostfixUnaryExpression:
            case Kind.BinaryExpression:
            case Kind.ConditionalExpression:
            case Kind.SpreadElement:
            case Kind.TemplateExpression:
            case Kind.OmittedExpression:
            case Kind.JsxElement:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxFragment:
            case Kind.YieldExpression:
            case Kind.AwaitExpression:
                return true;
            case Kind.MetaProperty:
                // `import.<phase>` in `import.<phase>(...)` is not an expression
                return !IsImportCall(node.Parent) || node.Parent.Expression() != node;
            case Kind.ExpressionWithTypeArguments:
                return !IsHeritageClause(node.Parent);
            case Kind.QualifiedName:
                while (node.Parent.Kind == Kind.QualifiedName)
                {
                    node = node.Parent;
                }
                return IsTypeQueryNode(node.Parent) || IsJSDocLinkLike(node.Parent) || IsJSDocNameReference(node.Parent) || IsJsxTagName(node);
            case Kind.PrivateIdentifier:
                return IsBinaryExpression(node.Parent) && node.Parent.AsBinaryExpression().Left == node && node.Parent.AsBinaryExpression().OperatorToken.Kind == Kind.InKeyword;
            case Kind.Identifier:
                if (IsTypeQueryNode(node.Parent) || IsJSDocLinkLike(node.Parent) || IsJSDocNameReference(node.Parent) || IsJsxTagName(node))
                {
                    return true;
                }
                goto case Kind.NumericLiteral; // Go: fallthrough
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.StringLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.ThisKeyword:
                return IsInExpressionContext(node);
            default:
                return false;
        }
    }

    public static bool IsInExpressionContext(Node node)
    {
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.EnumMember:
            case Kind.PropertyAssignment:
            case Kind.BindingElement:
                return parent.Initializer() == node;
            case Kind.ExpressionStatement:
            case Kind.IfStatement:
            case Kind.DoStatement:
            case Kind.WhileStatement:
            case Kind.ReturnStatement:
            case Kind.WithStatement:
            case Kind.SwitchStatement:
            case Kind.CaseClause:
            case Kind.DefaultClause:
            case Kind.ThrowStatement:
            case Kind.TypeAssertionExpression:
            case Kind.AsExpression:
            case Kind.TemplateSpan:
            case Kind.ComputedPropertyName:
            case Kind.SatisfiesExpression:
                return parent.Expression() == node;
            case Kind.ForStatement:
            {
                var s = parent.AsForStatement();
                return s.Initializer == node && s.Initializer.Kind != Kind.VariableDeclarationList || s.Condition == node || s.Incrementor == node;
            }
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            {
                var s = parent.AsForInOrOfStatement();
                return s.Initializer == node && s.Initializer.Kind != Kind.VariableDeclarationList || s.Expression == node;
            }
            case Kind.Decorator:
            case Kind.JsxExpression:
            case Kind.JsxSpreadAttribute:
            case Kind.SpreadAssignment:
                return true;
            case Kind.ExpressionWithTypeArguments:
                return parent.Expression() == node && !IsPartOfTypeNode(parent);
            case Kind.ShorthandPropertyAssignment:
                return parent.AsShorthandPropertyAssignment().ObjectAssignmentInitializer == node;
            case Kind.FunctionExpression:
            case Kind.ClassExpression:
                // The name of a function or class expression is a declaration name, not an expression.
                return parent.Name() != node;
            default:
                return IsExpressionNode(parent);
        }
    }

    public static bool IsPartOfTypeNode(Node node)
    {
        var kind = node.Kind;
        if (kind >= Kind.FirstTypeNode && kind <= Kind.LastTypeNode)
        {
            return true;
        }
        switch (node.Kind)
        {
            case Kind.AnyKeyword:
            case Kind.UnknownKeyword:
            case Kind.NumberKeyword:
            case Kind.BigIntKeyword:
            case Kind.StringKeyword:
            case Kind.BooleanKeyword:
            case Kind.SymbolKeyword:
            case Kind.ObjectKeyword:
            case Kind.UndefinedKeyword:
            case Kind.NullKeyword:
            case Kind.NeverKeyword:
                return true;
            case Kind.VoidKeyword:
                return node.Parent.Kind != Kind.VoidExpression;
            case Kind.ExpressionWithTypeArguments:
                return isPartOfTypeExpressionWithTypeArguments(node);
            case Kind.TypeParameter:
                return node.Parent.Kind == Kind.MappedType || node.Parent.Kind == Kind.InferType;
            case Kind.Identifier:
                var parent = node.Parent;
                if (IsQualifiedName(parent) && parent.AsQualifiedName().Right == node)
                {
                    return isPartOfTypeNodeInParent(parent);
                }
                if (IsPropertyAccessExpression(parent) && parent.AsPropertyAccessExpression().Name() == node)
                {
                    return isPartOfTypeNodeInParent(parent);
                }
                return isPartOfTypeNodeInParent(node);
            case Kind.QualifiedName:
            case Kind.PropertyAccessExpression:
            case Kind.ThisKeyword:
                return isPartOfTypeNodeInParent(node);
        }
        return false;
    }

    internal static bool isPartOfTypeNodeInParent(Node node)
    {
        var parent = node.Parent;
        if (parent.Kind == Kind.TypeQuery)
        {
            return false;
        }
        if (parent.Kind == Kind.ImportType)
        {
            return !parent.AsImportTypeNode().IsTypeOf;
        }

        // Do not recursively call isPartOfTypeNode on the parent. In the example:
        //
        //     let a: A.B.C;
        //
        // Calling isPartOfTypeNode would consider the qualified name A.B a type node.
        // Only C and A.B.C are type nodes.
        if (parent.Kind >= Kind.FirstTypeNode && parent.Kind <= Kind.LastTypeNode)
        {
            return true;
        }
        switch (parent.Kind)
        {
            case Kind.ExpressionWithTypeArguments:
                return isPartOfTypeExpressionWithTypeArguments(parent);
            case Kind.TypeParameter:
                return node == parent.AsTypeParameterDeclaration().Constraint;
            case Kind.VariableDeclaration:
            case Kind.Parameter:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.Constructor:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.CallSignature:
            case Kind.ConstructSignature:
            case Kind.IndexSignature:
            case Kind.TypeAssertionExpression:
                return node == parent.Type();
            case Kind.CallExpression:
            case Kind.NewExpression:
            case Kind.TaggedTemplateExpression:
                // Go: slices.Contains(parent.TypeArguments(), node) (nil slice → false)
                var typeArguments = parent.TypeArguments();
                return typeArguments != null && Array.IndexOf(typeArguments, node) >= 0;
        }
        return false;
    }

    internal static bool isPartOfTypeExpressionWithTypeArguments(Node node)
    {
        var parent = node.Parent;
        return IsHeritageClause(parent) && (!IsClassLike(parent.Parent) || parent.AsHeritageClause().Token == Kind.ImplementsKeyword);
    }

    public static bool IsJSDocLinkLike(Node node) => NodeKindIs(node, Kind.JSDocLink, Kind.JSDocLinkCode, Kind.JSDocLinkPlain);

    public static bool IsJSDocTag(Node node) => node.Kind >= Kind.FirstJSDocTagNode && node.Kind <= Kind.LastJSDocTagNode;

    public static bool IsSuperCall(Node node) => IsCallExpression(node) && node.Expression().Kind == Kind.SuperKeyword;

    public static bool IsImportCall(Node node)
    {
        if (!IsCallExpression(node))
        {
            return false;
        }
        var e = node.Expression();
        return e.Kind == Kind.ImportKeyword || IsImportPhaseMetaProperty(e);
    }

    public static bool IsImportPhaseMetaProperty(Node node) => IsImportDeferMetaProperty(node) || IsImportSourceMetaProperty(node);

    public static bool IsImportDeferMetaProperty(Node node) => isImportMetaProperty(node, "defer");

    public static bool IsImportSourceMetaProperty(Node node) => isImportMetaProperty(node, "source");

    internal static bool isImportMetaProperty(Node node, string name) =>
        IsMetaProperty(node) && node.AsMetaProperty().KeywordToken == Kind.ImportKeyword && node.AsMetaProperty().Name().Text() == name;

    public static bool IsSourcePhaseImport(Node node)
    {
        if (IsImportDeclaration(node))
        {
            var clause = node.AsImportDeclaration().ImportClause;
            return clause != null && clause.AsImportClause().PhaseModifier == Kind.SourceKeyword;
        }
        return IsSourcePhaseImportCall(node);
    }

    public static bool IsSourcePhaseImportCall(Node node) => IsCallExpression(node) && IsImportSourceMetaProperty(node.Expression());

    public static bool IsComputedNonLiteralName(Node name) => IsComputedPropertyName(name) && !IsStringOrNumericLiteralLike(name.Expression());

    public static bool IsQuestionToken(Node node) => node != null && node.Kind == Kind.QuestionToken;

    public static string EntityNameToString(Node name, Func<Node, string> getTextOfNode)
    {
        switch (name.Kind)
        {
            case Kind.ThisKeyword:
                return "this";
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
                if (NodeIsSynthesized(name) || getTextOfNode == null)
                {
                    return name.Text();
                }
                return getTextOfNode(name);
            case Kind.QualifiedName:
                return EntityNameToString(name.AsQualifiedName().Left, getTextOfNode) + "." + EntityNameToString(name.AsQualifiedName().Right, getTextOfNode);
            case Kind.PropertyAccessExpression:
                return EntityNameToString(name.Expression(), getTextOfNode) + "." + EntityNameToString(name.AsPropertyAccessExpression().Name(), getTextOfNode);
            case Kind.JsxNamespacedName:
                return EntityNameToString(name.AsJsxNamespacedName().Namespace, getTextOfNode) + ":" + EntityNameToString(name.AsJsxNamespacedName().Name(), getTextOfNode);
        }
        throw new InvalidOperationException("Unhandled case in EntityNameToString");
    }

    public static string GetTextOfPropertyName(Node name)
    {
        var (text, _) = TryGetTextOfPropertyName(name);
        return text;
    }

    public static (string value, bool ok) TryGetTextOfPropertyName(Node name)
    {
        switch (name.Kind)
        {
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
            case Kind.StringLiteral:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.NoSubstitutionTemplateLiteral:
                return (name.Text(), true);
            case Kind.ComputedPropertyName:
                if (IsStringOrNumericLiteralLike(name.Expression()))
                {
                    return (name.Expression().Text(), true);
                }
                break;
            case Kind.JsxNamespacedName:
                return (name.AsJsxNamespacedName().Namespace.Text() + ":" + name.Name().Text(), true);
        }
        return ("", false);
    }

    public static bool IsJSDocNode(Node node) => node.Kind >= Kind.FirstJSDocNode && node.Kind <= Kind.LastJSDocNode;

    public static bool IsNonWhitespaceToken(Node node) => IsTokenKind(node.Kind) && !IsWhitespaceOnlyJsxText(node);

    public static bool IsWhitespaceOnlyJsxText(Node node) => node.Kind == Kind.JsxText && node.AsJsxText().ContainsOnlyTriviaWhiteSpaces;

    public static Node GetNewTargetContainer(Node node)
    {
        var container = GetThisContainer(node, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
        if (container != null)
        {
            switch (container.Kind)
            {
                case Kind.Constructor:
                case Kind.FunctionDeclaration:
                case Kind.FunctionExpression:
                    return container;
            }
        }
        return null;
    }

    public static Node GetEnclosingBlockScopeContainer(Node node) =>
        FindAncestor(node.Parent, static current => IsBlockScope(current, current.Parent));

    public static bool IsBlockScope(Node node, Node parentNode)
    {
        switch (node.Kind)
        {
            case Kind.SourceFile:
            case Kind.CaseBlock:
            case Kind.CatchClause:
            case Kind.ModuleDeclaration:
            case Kind.ForStatement:
            case Kind.ForInStatement:
            case Kind.ForOfStatement:
            case Kind.Constructor:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.PropertyDeclaration:
            case Kind.ClassStaticBlockDeclaration:
                return true;
            case Kind.Block:
                // function block is not considered block-scope container
                // see comment in binder.ts: bind(...), case for SyntaxKind.Block
                return !IsFunctionLikeOrClassStaticBlockDeclaration(parentNode);
        }
        return false;
    }

    public static SemanticMeaning GetMeaningFromDeclaration(Node node)
    {
        switch (node.Kind)
        {
            case Kind.VariableDeclaration:
                return SemanticMeaning.Value;
            case Kind.Parameter:
            case Kind.BindingElement:
            case Kind.PropertyDeclaration:
            case Kind.PropertySignature:
            case Kind.PropertyAssignment:
            case Kind.ShorthandPropertyAssignment:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
            case Kind.Constructor:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.CatchClause:
            case Kind.JsxAttribute:
                return SemanticMeaning.Value;

            case Kind.TypeParameter:
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.TypeLiteral:
                return SemanticMeaning.Type;
            case Kind.EnumMember:
            case Kind.ClassDeclaration:
                return SemanticMeaning.Value | SemanticMeaning.Type;

            case Kind.ModuleDeclaration:
                if (IsAmbientModule(node))
                {
                    return SemanticMeaning.Namespace | SemanticMeaning.Value;
                }
                else if (GetModuleInstanceState(node) == ModuleInstanceState.Instantiated)
                {
                    return SemanticMeaning.Namespace | SemanticMeaning.Value;
                }
                else
                {
                    return SemanticMeaning.Namespace;
                }

            case Kind.EnumDeclaration:
            case Kind.NamedImports:
            case Kind.ImportSpecifier:
            case Kind.ImportEqualsDeclaration:
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ExportAssignment:
            case Kind.ExportDeclaration:
                return SemanticMeaning.All;

            // An external module can be a Value
            case Kind.SourceFile:
                return SemanticMeaning.Namespace | SemanticMeaning.Value;
        }

        return SemanticMeaning.All;
    }

    public static bool IsPropertyAccessOrQualifiedName(Node node) =>
        node.Kind == Kind.PropertyAccessExpression || node.Kind == Kind.QualifiedName;

    public static bool IsLabelName(Node node) => IsLabelOfLabeledStatement(node) || IsJumpStatementTarget(node);

    public static bool IsLabelOfLabeledStatement(Node node)
    {
        if (!IsIdentifier(node))
        {
            return false;
        }
        if (!IsLabeledStatement(node.Parent))
        {
            return false;
        }
        return node == node.Parent.Label();
    }

    public static bool IsJumpStatementTarget(Node node)
    {
        if (!IsIdentifier(node))
        {
            return false;
        }
        if (!IsBreakOrContinueStatement(node.Parent))
        {
            return false;
        }
        return node == node.Parent.Label();
    }

    public static bool IsBreakOrContinueStatement(Node node) => NodeKindIs(node, Kind.BreakStatement, Kind.ContinueStatement);

    // GetModuleInstanceState is used during binding as well as in transformations and tests, and therefore may be invoked
    // with a node that does not yet have its `Parent` pointer set. In this case, an `ancestors` represents a stack of
    // virtual `Parent` pointers that can be used to walk up the tree. Since `getModuleInstanceStateForAliasTarget` may
    // potentially walk up out of the provided `Node`, merely setting the parent pointers for a given `ModuleDeclaration`
    // prior to invoking `GetModuleInstanceState` is not sufficient. It is, however, necessary that the `Parent` pointers
    // for all ancestors of the `Node` provided to `GetModuleInstanceState` have been set.

    // Push a virtual parent pointer onto `ancestors` and return it.
    internal static AncestorSlice pushAncestor(AncestorSlice ancestors, Node parent) => ancestors.Append(parent);

    // If a virtual `Parent` exists on the stack, returns the previous stack entry and the virtual `Parent“.
    // Otherwise, we return `nil` and the value of `node.Parent`.
    internal static (AncestorSlice ancestors, Node parent) popAncestor(AncestorSlice ancestors, Node node)
    {
        if (ancestors.Length == 0)
        {
            return (default, node.Parent);
        }
        var n = ancestors.Length - 1;
        return (ancestors.Slice(n), ancestors[n]);
    }

    public static ModuleInstanceState GetModuleInstanceState(Node node) => getModuleInstanceState(node, default, null);

    internal static ModuleInstanceState getModuleInstanceState(Node node, AncestorSlice ancestors, Dictionary<NodeId, ModuleInstanceState> visited)
    {
        var module = node.AsModuleDeclaration();
        if (module.Body != null)
        {
            return getModuleInstanceStateCached(module.Body, pushAncestor(ancestors, node), visited);
        }
        else
        {
            return ModuleInstanceState.Instantiated;
        }
    }

    internal static ModuleInstanceState getModuleInstanceStateCached(Node node, AncestorSlice ancestors, Dictionary<NodeId, ModuleInstanceState> visited)
    {
        visited ??= new Dictionary<NodeId, ModuleInstanceState>();
        var nodeId = GetNodeId(node);
        if (visited.TryGetValue(nodeId, out var cached))
        {
            if (cached != ModuleInstanceState.Unknown)
            {
                return cached;
            }
            return ModuleInstanceState.NonInstantiated;
        }
        visited[nodeId] = ModuleInstanceState.Unknown;
        var result = getModuleInstanceStateWorker(node, ancestors, visited);
        visited[nodeId] = result;
        return result;
    }

    internal static ModuleInstanceState getModuleInstanceStateWorker(Node node, AncestorSlice ancestors, Dictionary<NodeId, ModuleInstanceState> visited)
    {
        // A module is uninstantiated if it contains only
        switch (node.Kind)
        {
            case Kind.InterfaceDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
                return ModuleInstanceState.NonInstantiated;
            case Kind.EnumDeclaration:
                if (IsEnumConst(node))
                {
                    return ModuleInstanceState.ConstEnumOnly;
                }
                break;
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            case Kind.ImportEqualsDeclaration:
                if (!HasSyntacticModifier(node, ModifierFlags.Export))
                {
                    return ModuleInstanceState.NonInstantiated;
                }
                break;
            case Kind.ExportDeclaration:
                var decl = node.AsExportDeclaration();
                if (decl.ModuleSpecifier == null && decl.ExportClause != null && decl.ExportClause.Kind == Kind.NamedExports)
                {
                    var state = ModuleInstanceState.NonInstantiated;
                    ancestors = pushAncestor(ancestors, node);
                    ancestors = pushAncestor(ancestors, decl.ExportClause);
                    foreach (var specifier in decl.ExportClause.Elements().AsSpan())
                    {
                        var specifierState = getModuleInstanceStateForAliasTarget(specifier, ancestors, visited);
                        if (specifierState > state)
                        {
                            state = specifierState;
                        }
                        if (state == ModuleInstanceState.Instantiated)
                        {
                            return state;
                        }
                    }
                    return state;
                }
                break;
            case Kind.ModuleBlock:
            {
                // PERF: Go passes a closure capturing `state`; a struct visitor carries the same state without allocating.
                var v = new moduleBlockInstanceStateVisitor
                {
                    state = ModuleInstanceState.NonInstantiated,
                    ancestors = pushAncestor(ancestors, node),
                    visited = visited,
                };
                node.ForEachChild(ref v);
                return v.state;
            }
            case Kind.ModuleDeclaration:
                return getModuleInstanceState(node, ancestors, visited);
        }
        return ModuleInstanceState.Instantiated;
    }

    private struct moduleBlockInstanceStateVisitor : INodeVisitor
    {
        internal ModuleInstanceState state;
        internal AncestorSlice ancestors;
        internal Dictionary<NodeId, ModuleInstanceState> visited;

        public bool Visit(Node n)
        {
            var childState = getModuleInstanceStateCached(n, ancestors, visited);
            switch (childState)
            {
                case ModuleInstanceState.NonInstantiated:
                    return false;
                case ModuleInstanceState.ConstEnumOnly:
                    state = ModuleInstanceState.ConstEnumOnly;
                    return false;
                case ModuleInstanceState.Instantiated:
                    state = ModuleInstanceState.Instantiated;
                    return true;
            }
            throw new InvalidOperationException("Unhandled case in getModuleInstanceStateWorker");
        }
    }

    internal static ModuleInstanceState getModuleInstanceStateForAliasTarget(Node node, AncestorSlice ancestors, Dictionary<NodeId, ModuleInstanceState> visited)
    {
        var name = node.PropertyNameOrName();
        if (name.Kind != Kind.Identifier)
        {
            // Skip for invalid syntax like this: export { "x" }
            return ModuleInstanceState.Instantiated;
        }
        Node p;
        for ((ancestors, p) = popAncestor(ancestors, node); p != null; (ancestors, p) = popAncestor(ancestors, p))
        {
            if (IsBlock(p) || IsModuleBlock(p) || IsSourceFile(p))
            {
                var found = ModuleInstanceState.Unknown;
                var statementsAncestors = pushAncestor(ancestors, p);
                foreach (var statement in p.Statements().AsSpan())
                {
                    if (NodeHasName(statement, name))
                    {
                        var state = getModuleInstanceStateCached(statement, statementsAncestors, visited);
                        if (found == ModuleInstanceState.Unknown || state > found)
                        {
                            found = state;
                        }
                        if (found == ModuleInstanceState.Instantiated)
                        {
                            return found;
                        }
                        if (statement.Kind == Kind.ImportEqualsDeclaration)
                        {
                            // Treat re-exports of import aliases as instantiated since they're ambiguous. This is consistent
                            // with `export import x = mod.x` being treated as instantiated:
                            //   import x = mod.x;
                            //   export { x };
                            found = ModuleInstanceState.Instantiated;
                        }
                    }
                }
                if (found != ModuleInstanceState.Unknown)
                {
                    return found;
                }
            }
        }
        // Couldn't locate, assume could refer to a value
        return ModuleInstanceState.Instantiated;
    }

    public static bool IsInstantiatedModule(Node node, bool preserveConstEnums)
    {
        var moduleState = GetModuleInstanceState(node);
        return moduleState == ModuleInstanceState.Instantiated ||
            (preserveConstEnums && moduleState == ModuleInstanceState.ConstEnumOnly);
    }

    public static bool NodeHasName(Node statement, Node id)
    {
        var name = statement.Name();
        if (name != null)
        {
            return IsIdentifier(name) && name.Text() == id.Text();
        }
        if (IsVariableStatement(statement))
        {
            var declarations = statement.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes;
            // Go: core.Some(declarations, func(d *Node) bool { return NodeHasName(d, id) })
            foreach (var d in declarations.AsSpan())
            {
                if (NodeHasName(d, id))
                {
                    return true;
                }
            }
            return false;
        }
        return false;
    }

    public static bool IsInternalModuleImportEqualsDeclaration(Node node) =>
        IsImportEqualsDeclaration(node) && node.AsImportEqualsDeclaration().ModuleReference.Kind != Kind.ExternalModuleReference;

    public static bool IsConstAssertion(Node node)
    {
        switch (node.Kind)
        {
            case Kind.AsExpression:
            case Kind.TypeAssertionExpression:
                return IsConstTypeReference(node.Type());
        }
        return false;
    }

    public static bool IsConstTypeReference(Node node)
    {
        if (!IsTypeReferenceNode(node))
        {
            return false;
        }
        var typeArguments = node.TypeArguments();
        return (typeArguments == null || typeArguments.Length == 0) && IsIdentifier(node.AsTypeReferenceNode().TypeName) && node.AsTypeReferenceNode().TypeName.Text() == "const";
    }

    public static bool IsGlobalSourceFile(Node node) => node.Kind == Kind.SourceFile && !IsExternalOrCommonJSModule(node.AsSourceFile());

    public static bool IsParameterLike(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Parameter:
            case Kind.TypeParameter:
                return true;
        }
        return false;
    }

    public static Node GetDeclarationOfKind(Symbol symbol, Kind kind)
    {
        foreach (var declaration in symbol.Declarations().AsSpan())
        {
            if (declaration.Kind == kind)
            {
                return declaration;
            }
        }
        return null;
    }

    public static Node FindConstructorDeclaration(Node node)
    {
        foreach (var member in node.Members().AsSpan())
        {
            if (IsConstructorDeclaration(member) && NodeIsPresent(member.Body()))
            {
                return member;
            }
        }
        return null;
    }

    public static Node GetFirstIdentifier(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                return node;
            case Kind.QualifiedName:
                return GetFirstIdentifier(node.AsQualifiedName().Left);
            case Kind.PropertyAccessExpression:
                return GetFirstIdentifier(node.AsPropertyAccessExpression().Expression);
        }
        throw new InvalidOperationException("Unhandled case in GetFirstIdentifier");
    }

    public static Node GetNamespaceDeclarationNode(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                var importClause = node.ImportClause();
                if (importClause != null && importClause.AsImportClause().NamedBindings != null && IsNamespaceImport(importClause.AsImportClause().NamedBindings))
                {
                    return importClause.AsImportClause().NamedBindings;
                }
                break;
            case Kind.ImportEqualsDeclaration:
                return node;
            case Kind.ExportDeclaration:
                var exportClause = node.AsExportDeclaration().ExportClause;
                if (exportClause != null && IsNamespaceExport(exportClause))
                {
                    return exportClause;
                }
                break;
            default:
                throw new InvalidOperationException("Unhandled case in getNamespaceDeclarationNode");
        }
        return null;
    }

    public static bool ModuleExportNameIsDefault(Node node) => node.Text() == InternalSymbolNameDefault;

    public static bool IsDefaultImport(Node node /*ImportDeclaration | ImportEqualsDeclaration | ExportDeclaration*/)
    {
        switch (node.Kind)
        {
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
                var importClause = node.ImportClause();
                return importClause != null && importClause.AsImportClause().name != null;
        }
        return false;
    }

    public static ModuleKind GetImpliedNodeFormatForFile(RootedFilePath fileName, string packageJsonType)
    {
        var impliedNodeFormat = ResolutionMode.None;
        if (fileName.ExtensionIsOneOf([TsPathUtil.ExtensionDmts, TsPathUtil.ExtensionMts, TsPathUtil.ExtensionMjs]))
        {
            impliedNodeFormat = ResolutionMode.ESM;
        }
        else if (fileName.ExtensionIsOneOf([TsPathUtil.ExtensionDcts, TsPathUtil.ExtensionCts, TsPathUtil.ExtensionCjs]))
        {
            impliedNodeFormat = ResolutionMode.CommonJS;
        }
        else if (fileName.ExtensionIsOneOf([TsPathUtil.ExtensionDts, TsPathUtil.ExtensionTs, TsPathUtil.ExtensionTsx, TsPathUtil.ExtensionJs, TsPathUtil.ExtensionJsx]))
        {
            impliedNodeFormat = CoreUtil.IfElse(packageJsonType == "module", ResolutionMode.ESM, ResolutionMode.CommonJS);
        }

        return impliedNodeFormat;
    }

    public static ModuleKind GetEmitModuleFormatOfFileWorker(RootedFilePath fileName, CompilerOptions options, SourceFileMetaData sourceFileMetaData)
    {
        var result = GetImpliedNodeFormatForEmitWorker(fileName, options.GetEmitModuleKind(), sourceFileMetaData);
        if (result != ModuleKind.None)
        {
            return result;
        }
        return options.GetEmitModuleKind();
    }

    public static ModuleKind GetImpliedNodeFormatForEmitWorker(RootedFilePath fileName, ModuleKind emitModuleKind, SourceFileMetaData sourceFileMetaData)
    {
        if (ModuleKind.Node16 <= emitModuleKind && emitModuleKind <= ModuleKind.NodeNext)
        {
            return sourceFileMetaData.ImpliedNodeFormat;
        }
        if (sourceFileMetaData.ImpliedNodeFormat == ModuleKind.CommonJS &&
            (sourceFileMetaData.PackageJsonType == "commonjs" ||
                fileName.ExtensionIsOneOf([TsPathUtil.ExtensionCjs, TsPathUtil.ExtensionCts])))
        {
            return ModuleKind.CommonJS;
        }
        if (sourceFileMetaData.ImpliedNodeFormat == ModuleKind.ESNext &&
            (sourceFileMetaData.PackageJsonType == "module" ||
                fileName.ExtensionIsOneOf([TsPathUtil.ExtensionMjs, TsPathUtil.ExtensionMts])))
        {
            return ModuleKind.ESNext;
        }
        return ModuleKind.None;
    }

    public static Node GetDeclarationContainer(Node node) =>
        FindAncestor(GetRootDeclaration(node), static node =>
        {
            switch (node.Kind)
            {
                case Kind.VariableDeclaration:
                case Kind.VariableDeclarationList:
                case Kind.ImportSpecifier:
                case Kind.NamedImports:
                case Kind.NamespaceImport:
                case Kind.ImportClause:
                    return false;
                default:
                    return true;
            }
        }).Parent;

    // Indicates that a symbol is an alias that does not merge with a local declaration.
    // OR Is a JSContainer which may merge an alias with a local declaration
    public static bool IsNonLocalAlias(Symbol symbol, SymbolFlags excludes)
    {
        if (symbol == null)
        {
            return false;
        }
        return (symbol.Flags() & (SymbolFlags.Alias | excludes)) == SymbolFlags.Alias ||
            (symbol.Flags() & SymbolFlags.Alias) != 0 && (symbol.Flags() & SymbolFlags.Assignment) != 0;
    }

    // An alias symbol is created by one of the following declarations:
    //
    //	import <symbol> = ...
    //	const <symbol> = ... (JS only)
    //	const { <symbol>, ... } = ... (JS only)
    //	import <symbol> from ...
    //	import * as <symbol> from ...
    //	import { x as <symbol> } from ...
    //	export { x as <symbol> } from ...
    //	export * as ns <symbol> from ...
    //	export = <EntityNameExpression>
    //	export default <EntityNameExpression>
    //	module.exports = <EntityNameExpression> (JS only)
    //	module.exports.<symbol> = <EntityNameExpression> (JS only)
    //	exports.<symbol> = <EntityNameExpression> (JS only)
    public static bool IsAliasSymbolDeclaration(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportEqualsDeclaration:
            case Kind.NamespaceExportDeclaration:
            case Kind.NamespaceImport:
            case Kind.NamespaceExport:
            case Kind.ImportSpecifier:
            case Kind.ExportSpecifier:
                return true;
            case Kind.ImportClause:
                return node.AsImportClause().Name() != null;
            case Kind.ExportAssignment:
                return ExpressionIsAlias(node.Expression());
            case Kind.VariableDeclaration:
            case Kind.BindingElement:
                return IsVariableDeclarationInitializedToRequire(node);
            case Kind.BinaryExpression:
                switch (GetAssignmentDeclarationKind(node))
                {
                    case JSDeclarationKind.ModuleExports:
                    case JSDeclarationKind.ExportsProperty:
                        return ExpressionIsAlias(node.AsBinaryExpression().Right);
                }
                break;
        }
        return false;
    }

    public static bool IsParseTreeNode(Node node) => (node.Flags & NodeFlags.Synthesized) == 0;

    // Returns a token if position is in [start-of-leading-trivia, end), includes JSDoc only if requested
    public static Node GetNodeAtPosition(SourceFile file, int position, bool includeJSDoc)
    {
        var current = file.AsNode();
        while (true)
        {
            Node child = null;
            if (includeJSDoc)
            {
                foreach (var jsdoc in current.JSDoc(file).AsSpan())
                {
                    if (nodeContainsPosition(jsdoc, position))
                    {
                        child = jsdoc;
                        break;
                    }
                }
            }
            if (child == null)
            {
                // PERF: Go passes a closure capturing `child`; a struct visitor does the same without allocating.
                var v = new nodeAtPositionVisitor { position = position };
                current.ForEachChild(ref v);
                child = v.child;
            }
            if (child == null || IsMetaProperty(child))
            {
                return current;
            }
            current = child;
        }
    }

    private struct nodeAtPositionVisitor : INodeVisitor
    {
        internal int position;
        internal Node child;

        public bool Visit(Node node)
        {
            if (nodeContainsPosition(node, position))
            {
                child = node;
                return true;
            }
            return false;
        }
    }

    internal static bool nodeContainsPosition(Node node, int position) =>
        node.Kind >= Kind.FirstNode && node.Pos() <= position && (position < node.End() || position == node.End() && node.Kind == Kind.EndOfFile);

    // UTF16: index/size are UTF-16 offsets/lengths; "import"/"require" are ASCII, so sizes 6/7 are unchanged.
    internal static (int index, int size) findImportOrRequire(string text, int start)
    {
        var index = Math.Max(start, 0);
        var span = text.AsSpan();
        var n = span.Length;
        while (index < n)
        {
            var next = span[index..].IndexOfAny('i', 'r');
            if (next < 0)
            {
                break;
            }
            index += next;

            int size;
            ReadOnlySpan<char> expected;
            if (span[index] == 'i')
            {
                size = 6;
                expected = "import";
            }
            else
            {
                size = 7;
                expected = "require";
            }
            if (index + size <= n && span.Slice(index, size).SequenceEqual(expected))
            {
                return (index, size);
            }
            index++;
        }

        return (-1, 0);
    }

    public static bool ForEachDynamicImportOrRequireCall(
        SourceFile file,
        bool includeTypeSpaceImports,
        bool requireStringLiteralLikeArgument,
        Func<Node, Node, bool> cb)
    {
        var isJavaScriptFile = IsInJSFile(file.AsNode());
        var (lastIndex, size) = findImportOrRequire(file.Text(), 0);
        while (lastIndex >= 0)
        {
            var node = GetNodeAtPosition(file, lastIndex, isJavaScriptFile && includeTypeSpaceImports);
            if (isJavaScriptFile && IsRequireCall(node, requireStringLiteralLikeArgument))
            {
                if (cb(node, node.Arguments()[0]))
                {
                    return true;
                }
            }
            else if (IsImportCall(node) && (node.Arguments()?.Length ?? 0) > 0 && (!requireStringLiteralLikeArgument || IsStringLiteralLike(node.Arguments()[0])))
            {
                if (cb(node, node.Arguments()[0]))
                {
                    return true;
                }
            }
            else if (includeTypeSpaceImports && IsLiteralImportTypeNode(node))
            {
                if (cb(node, node.AsImportTypeNode().Argument.AsLiteralTypeNode().Literal))
                {
                    return true;
                }
            }
            // skip past import/require
            lastIndex += size;
            (lastIndex, size) = findImportOrRequire(file.Text(), lastIndex);
        }
        return false;
    }

    // Returns true if the node is a CallExpression to the identifier 'require' with
    // exactly one argument (of the form 'require("name")').
    // This function does not test if the node is in a JavaScript file or not.
    public static bool IsRequireCall(Node node, bool requireStringLiteralLikeArgument)
    {
        if (!IsCallExpression(node))
        {
            return false;
        }
        var call = node.AsCallExpression();
        if (!IsIdentifier(call.Expression) || call.Expression.Text() != "require")
        {
            return false;
        }
        if ((call.Arguments.Nodes?.Length ?? 0) != 1)
        {
            return false;
        }
        return !requireStringLiteralLikeArgument || IsStringLiteralLike(call.Arguments.Nodes[0]);
    }

    public static bool IsRequireVariableStatement(Node node)
    {
        if (IsVariableStatement(node))
        {
            var declarations = node.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes;
            if (declarations != null && declarations.Length > 0)
            {
                return CoreUtil.Every<Node>(declarations, IsVariableDeclarationInitializedToRequire);
            }
        }
        return false;
    }

    public static string GetJSXImplicitImportBase(CompilerOptions compilerOptions, SourceFile file)
    {
        var jsxImportSourcePragma = GetPragmaFromSourceFile(file, "jsximportsource");
        var jsxRuntimePragma = GetPragmaFromSourceFile(file, "jsxruntime");
        if (GetPragmaArgument(jsxRuntimePragma, "factory") == "classic")
        {
            return "";
        }
        if (compilerOptions.Jsx == JsxEmit.ReactJSX ||
            compilerOptions.Jsx == JsxEmit.ReactJSXDev ||
            compilerOptions.JsxImportSource != "" ||
            jsxImportSourcePragma != null ||
            GetPragmaArgument(jsxRuntimePragma, "factory") == "automatic")
        {
            var result = GetPragmaArgument(jsxImportSourcePragma, "factory");
            if (result == "")
            {
                result = compilerOptions.JsxImportSource;
            }
            if (result == "")
            {
                result = "react";
            }
            return result;
        }
        return "";
    }

    public static string GetJSXRuntimeImport(string @base, CompilerOptions options)
    {
        if (@base == "")
        {
            return @base;
        }
        return @base + "/" + CoreUtil.IfElse(options.Jsx == JsxEmit.ReactJSXDev, "jsx-dev-runtime", "jsx-runtime");
    }

    // Go returns *Pragma pointing into file.Pragmas; Pragma is a struct here, so a copy (or null) is returned.
    public static Pragma? GetPragmaFromSourceFile(SourceFile file, string name)
    {
        Pragma? result = null;
        if (file != null && file.Pragmas != null)
        {
            var pragmas = file.Pragmas;
            for (var i = 0; i < pragmas.Count; i++)
            {
                if (pragmas[i].Name == name)
                {
                    result = pragmas[i]; // Last one wins
                }
            }
        }
        return result;
    }

    public static string GetPragmaArgument(Pragma? pragma, string name)
    {
        if (pragma != null)
        {
            // Go: a lookup in a nil map is a miss.
            var args = pragma.Value.Args;
            if (args != null && args.TryGetValue(name, out var arg))
            {
                return arg.Value;
            }
        }
        return "";
    }

    // Of the form: `const x = require("x")` or `const { x } = require("x")` or with `var` or `let`
    // The variable must not be exported and must not have a type annotation, even a jsdoc one.
    // The initializer must be a call to `require` with a string literal or a string literal-like argument.
    public static bool IsVariableDeclarationInitializedToRequire(Node node)
    {
        if (node.Kind == Kind.BindingElement)
        {
            node = node.Parent.Parent;
        }
        return isVariableDeclarationInitializedWithRequireHelper(node, false /*allowAccessedRequire*/);
    }

    public static bool IsVariableDeclarationInitializedToBareOrAccessedRequire(Node node) =>
        isVariableDeclarationInitializedWithRequireHelper(node, true /*allowAccessedRequire*/);

    internal static bool isVariableDeclarationInitializedWithRequireHelper(Node node, bool allowAccessedRequire)
    {
        if (!IsInJSFile(node))
        {
            return false;
        }
        if (node.Kind != Kind.VariableDeclaration)
        {
            return false;
        }
        var initializer = node.Initializer();
        if (initializer == null)
        {
            return false;
        }
        if (allowAccessedRequire)
        {
            initializer = GetLeftmostAccessExpression(initializer);
        }

        return (node.Parent.Parent.ModifierFlags() & ModifierFlags.Export) == 0 &&
            node.Type() == null &&
            IsRequireCall(initializer, true /*requireStringLiteralLikeArgument*/);
    }

    public static Node GetModuleSpecifierOfBareOrAccessedRequire(Node node)
    {
        if (isVariableDeclarationInitializedWithRequireHelper(node, false /*allowAccessedRequire*/))
        {
            return node.Initializer().Arguments()[0];
        }
        if (isVariableDeclarationInitializedWithRequireHelper(node, true /*allowAccessedRequire*/))
        {
            var leftmost = GetLeftmostAccessExpression(node.Initializer());
            if (IsRequireCall(leftmost, true /*requireStringLiteralLikeArgument*/))
            {
                return leftmost.Arguments()[0];
            }
        }
        return null;
    }

    public static bool IsModuleExportsAccessExpression(Node node)
    {
        if (IsAccessExpression(node) && IsModuleIdentifier(node.Expression()))
        {
            var name = GetElementOrPropertyAccessName(node);
            if (name != null)
            {
                return name.Text() == "exports";
            }
        }
        return false;
    }

    public static bool IsModuleExportsQualifiedName(Node node) =>
        IsQualifiedName(node) && IsModuleIdentifier(node.AsQualifiedName().Left) && node.AsQualifiedName().Right.Text() == "exports";

    public static bool IsCheckJSEnabledForFile(SourceFile sourceFile, CompilerOptions compilerOptions)
    {
        if (sourceFile.CheckJsDirective != null)
        {
            return sourceFile.CheckJsDirective.Value.Enabled;
        }
        return compilerOptions.CheckJs == Tristate.TSTrue;
    }

    public static bool IsPlainJSFile(SourceFile file, Tristate checkJs) =>
        file != null && (file.ScriptKind == ScriptKind.JS || file.ScriptKind == ScriptKind.JSX) && file.CheckJsDirective == null && checkJs == Tristate.TSUnknown;

    public static Node GetLeftmostAccessExpression(Node expr)
    {
        while (IsAccessExpression(expr))
        {
            expr = expr.Expression();
        }
        return expr;
    }

    public static bool IsTypeOnlyImportDeclaration(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ImportSpecifier:
                return node.IsTypeOnly() || node.Parent.Parent.IsTypeOnly();
            case Kind.NamespaceImport:
                return node.Parent.IsTypeOnly();
            case Kind.ImportClause:
            case Kind.ImportEqualsDeclaration:
                return node.IsTypeOnly();
        }
        return false;
    }

    internal static bool isTypeOnlyExportDeclaration(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ExportSpecifier:
                return node.IsTypeOnly() || node.Parent.Parent.IsTypeOnly();
            case Kind.ExportDeclaration:
                var d = node.AsExportDeclaration();
                return d.IsTypeOnly && d.ModuleSpecifier != null && d.ExportClause == null;
            case Kind.NamespaceExport:
                return node.Parent.IsTypeOnly();
        }
        return false;
    }

    public static bool IsTypeOnlyImportOrExportDeclaration(Node node) => IsTypeOnlyImportDeclaration(node) || isTypeOnlyExportDeclaration(node);

    public static bool IsExclusivelyTypeOnlyImportOrExport(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ExportDeclaration:
                return node.IsTypeOnly();
            case Kind.ImportDeclaration:
            case Kind.JSImportDeclaration:
            {
                var importClause = node.ImportClause();
                if (importClause != null)
                {
                    return importClause.AsImportClause().IsTypeOnly();
                }
                break;
            }
            case Kind.JSDocImportTag:
            {
                var importClause = node.ImportClause();
                if (importClause != null)
                {
                    return importClause.AsImportClause().IsTypeOnly();
                }
                break;
            }
        }
        return false;
    }

    public static Node GetClassLikeDeclarationOfSymbol(Symbol symbol) => CoreUtil.Find<Node>(symbol.Declarations(), IsClassLike);

    public static bool IsCallLikeExpression(Node node)
    {
        switch (node.Kind)
        {
            case Kind.JsxOpeningElement:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxOpeningFragment:
            case Kind.CallExpression:
            case Kind.NewExpression:
            case Kind.TaggedTemplateExpression:
            case Kind.Decorator:
                return true;
            case Kind.BinaryExpression:
                return node.AsBinaryExpression().OperatorToken.Kind == Kind.InstanceOfKeyword;
        }
        return false;
    }

    public static bool IsJsxCallLike(Node node)
    {
        switch (node.Kind)
        {
            case Kind.JsxOpeningElement:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxOpeningFragment:
                return true;
        }
        return false;
    }

    public static bool IsCallLikeOrFunctionLikeExpression(Node node) => IsCallLikeExpression(node) || IsFunctionExpressionOrArrowFunction(node);

    public static bool NodeHasKind(Node node, Kind kind)
    {
        if (node == null)
        {
            return false;
        }
        return node.Kind == kind;
    }

    public static bool IsContextualKeyword(Kind token) => Kind.FirstContextualKeyword <= token && token <= Kind.LastContextualKeyword;

    public static bool IsThisInTypeQuery(Node node)
    {
        if (!IsThisIdentifier(node))
        {
            return false;
        }
        while (IsQualifiedName(node.Parent) && node.Parent.AsQualifiedName().Left == node)
        {
            node = node.Parent;
        }
        return node.Parent.Kind == Kind.TypeQuery;
    }

    // Gets whether a bound `VariableDeclaration` or `VariableDeclarationList` is part of a `let` declaration.
    public static bool IsLet(Node node) => (GetCombinedNodeFlags(node) & NodeFlags.BlockScoped) == NodeFlags.Let;

    public static bool IsClassMemberModifier(Kind token) =>
        IsParameterPropertyModifier(token) || token == Kind.StaticKeyword ||
        token == Kind.OverrideKeyword || token == Kind.AccessorKeyword;

    public static bool IsParameterPropertyModifier(Kind kind) => (ModifierToFlag(kind) & ModifierFlags.ParameterPropertyModifier) != 0;
}

/// <summary>
/// Go <c>[]*Node</c> as used by the virtual-parent stack of <c>GetModuleInstanceState</c> (C#-only type). Go's
/// <c>append</c> writes in place while the backing array has spare capacity, so stacks derived from one slice share
/// elements: a nested push can overwrite an entry a caller still reads. This struct reproduces that aliasing exactly
/// (same capacity growth as Go's <c>growslice</c> for pointer slices of up to 512 elements; Go's size-class rounding
/// beyond that is not modelled and only matters for namespaces nested more than 512 deep).
/// </summary>
internal readonly struct AncestorSlice
{
    private readonly Node[] array; // Go: backing array; cap(s) == array.Length
    private readonly int length;

    private AncestorSlice(Node[] array, int length)
    {
        this.array = array;
        this.length = length;
    }

    public int Length => length;

    public Node this[int index]
    {
        get
        {
            if ((uint)index >= (uint)length)
            {
                throw new IndexOutOfRangeException();
            }
            return array[index];
        }
    }

    /// <summary>Go: <c>s[:n]</c> (keeps the backing array and capacity).</summary>
    public AncestorSlice Slice(int n)
    {
        if ((uint)n > (uint)(array?.Length ?? 0))
        {
            throw new IndexOutOfRangeException();
        }
        return new AncestorSlice(array, n);
    }

    /// <summary>Go: <c>append(s, node)</c>.</summary>
    public AncestorSlice Append(Node node)
    {
        var arr = array;
        var oldCap = arr?.Length ?? 0;
        if (length == oldCap)
        {
            // Go runtime growslice: double below 256, then grow by ~1.25x.
            var newLen = length + 1;
            var newCap = oldCap;
            var doubleCap = newCap + newCap;
            if (newLen > doubleCap)
            {
                newCap = newLen;
            }
            else if (oldCap < 256)
            {
                newCap = doubleCap;
            }
            else
            {
                while (newCap < newLen)
                {
                    newCap += (newCap + 3 * 256) >> 2;
                }
            }
            var grown = new Node[newCap];
            if (arr != null)
            {
                Array.Copy(arr, grown, length);
            }
            arr = grown;
        }
        arr[length] = node;
        return new AncestorSlice(arr, length + 1);
    }
}

public enum JSDeclarationKind
{
    None = 0,
    // module.exports = expr, except for module.exports = exports
    ModuleExports,
    // exports.name = expr
    // module.exports.name = expr
    ExportsProperty,
    // this.name = expr
    ThisProperty,
    // F.name = expr, F[name] = expr, in JS or TS file
    Property,
    // Object.defineProperty(x, 'name', { value: any, writable?: boolean (false by default) });
    // Object.defineProperty(x, 'name', { get: Function, set: Function });
    // Object.defineProperty(x, 'name', { get: Function });
    // Object.defineProperty(x, 'name', { set: Function });
    ObjectDefinePropertyValue,
    // Object.defineProperty(exports || module.exports, 'name', ...);
    ObjectDefinePropertyExports,
}

[Flags]
public enum SemanticMeaning : int
{
    None = 0,
    Value = 1 << 0,
    Type = 1 << 1,
    Namespace = 1 << 2,
    All = Value | Type | Namespace,
}

public enum ModuleInstanceState : int
{
    Unknown = 0,
    NonInstantiated = 1,
    Instantiated = 2,
    ConstEnumOnly = 3,
}
