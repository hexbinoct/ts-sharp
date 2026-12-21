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
        throw new NotImplementedException("port: ast/utilities.go:IsPropertyAccessOrQualifiedName");

    public static bool IsLabelName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLabelName");

    public static bool IsLabelOfLabeledStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLabelOfLabeledStatement");

    public static bool IsJumpStatementTarget(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJumpStatementTarget");

    public static bool IsBreakOrContinueStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsBreakOrContinueStatement");

    internal static Node[] pushAncestor(Node[] ancestors, Node parent) =>
        throw new NotImplementedException("port: ast/utilities.go:pushAncestor");

    internal static (Node[] value, Node ok) popAncestor(Node[] ancestors, Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:popAncestor");

    public static ModuleInstanceState GetModuleInstanceState(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetModuleInstanceState");

    internal static ModuleInstanceState getModuleInstanceState(Node node, Node[] ancestors, Dictionary<NodeId, ModuleInstanceState> visited) =>
        throw new NotImplementedException("port: ast/utilities.go:getModuleInstanceState");

    internal static ModuleInstanceState getModuleInstanceStateCached(Node node, Node[] ancestors, Dictionary<NodeId, ModuleInstanceState> visited) =>
        throw new NotImplementedException("port: ast/utilities.go:getModuleInstanceStateCached");

    internal static ModuleInstanceState getModuleInstanceStateWorker(Node node, Node[] ancestors, Dictionary<NodeId, ModuleInstanceState> visited) =>
        throw new NotImplementedException("port: ast/utilities.go:getModuleInstanceStateWorker");

    internal static ModuleInstanceState getModuleInstanceStateForAliasTarget(Node node, Node[] ancestors, Dictionary<NodeId, ModuleInstanceState> visited) =>
        throw new NotImplementedException("port: ast/utilities.go:getModuleInstanceStateForAliasTarget");

    public static bool IsInstantiatedModule(Node node, bool preserveConstEnums) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInstantiatedModule");

    public static bool NodeHasName(Node statement, Node id) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeHasName");

    public static bool IsInternalModuleImportEqualsDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsInternalModuleImportEqualsDeclaration");

    public static bool IsConstAssertion(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsConstAssertion");

    public static bool IsConstTypeReference(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsConstTypeReference");

    public static bool IsGlobalSourceFile(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsGlobalSourceFile");

    public static bool IsParameterLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsParameterLike");

    public static Node GetDeclarationOfKind(Symbol symbol, Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:GetDeclarationOfKind");

    public static Node FindConstructorDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:FindConstructorDeclaration");

    public static Node GetFirstIdentifier(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetFirstIdentifier");

    public static Node GetNamespaceDeclarationNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetNamespaceDeclarationNode");

    public static bool ModuleExportNameIsDefault(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:ModuleExportNameIsDefault");

    public static bool IsDefaultImport(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsDefaultImport");

    public static ModuleKind GetImpliedNodeFormatForFile(RootedFilePath fileName, string packageJsonType) =>
        throw new NotImplementedException("port: ast/utilities.go:GetImpliedNodeFormatForFile");

    public static ModuleKind GetEmitModuleFormatOfFileWorker(RootedFilePath fileName, CompilerOptions options, SourceFileMetaData sourceFileMetaData) =>
        throw new NotImplementedException("port: ast/utilities.go:GetEmitModuleFormatOfFileWorker");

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
        throw new NotImplementedException("port: ast/utilities.go:GetDeclarationContainer");

    public static bool IsNonLocalAlias(Symbol symbol, SymbolFlags excludes) =>
        throw new NotImplementedException("port: ast/utilities.go:IsNonLocalAlias");

    public static bool IsAliasSymbolDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsAliasSymbolDeclaration");

    public static bool IsParseTreeNode(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsParseTreeNode");

    public static Node GetNodeAtPosition(SourceFile file, int position, bool includeJSDoc) =>
        throw new NotImplementedException("port: ast/utilities.go:GetNodeAtPosition");

    internal static bool nodeContainsPosition(Node node, int position) =>
        throw new NotImplementedException("port: ast/utilities.go:nodeContainsPosition");

    internal static (int index, int size) findImportOrRequire(string text, int start) =>
        throw new NotImplementedException("port: ast/utilities.go:findImportOrRequire");

    public static bool ForEachDynamicImportOrRequireCall(SourceFile file, bool includeTypeSpaceImports, bool requireStringLiteralLikeArgument, Func<Node, Node, bool> cb) =>
        throw new NotImplementedException("port: ast/utilities.go:ForEachDynamicImportOrRequireCall");

    public static bool IsRequireCall(Node node, bool requireStringLiteralLikeArgument) =>
        throw new NotImplementedException("port: ast/utilities.go:IsRequireCall");

    public static bool IsRequireVariableStatement(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsRequireVariableStatement");

    public static string GetJSXImplicitImportBase(CompilerOptions compilerOptions, SourceFile file) =>
        throw new NotImplementedException("port: ast/utilities.go:GetJSXImplicitImportBase");

    public static string GetJSXRuntimeImport(string @base, CompilerOptions options) =>
        throw new NotImplementedException("port: ast/utilities.go:GetJSXRuntimeImport");

    public static Pragma GetPragmaFromSourceFile(SourceFile file, string name) =>
        throw new NotImplementedException("port: ast/utilities.go:GetPragmaFromSourceFile");

    public static string GetPragmaArgument(Pragma pragma, string name) =>
        throw new NotImplementedException("port: ast/utilities.go:GetPragmaArgument");

    public static bool IsVariableDeclarationInitializedToRequire(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVariableDeclarationInitializedToRequire");

    public static bool IsVariableDeclarationInitializedToBareOrAccessedRequire(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsVariableDeclarationInitializedToBareOrAccessedRequire");

    internal static bool isVariableDeclarationInitializedWithRequireHelper(Node node, bool allowAccessedRequire) =>
        throw new NotImplementedException("port: ast/utilities.go:isVariableDeclarationInitializedWithRequireHelper");

    public static Node GetModuleSpecifierOfBareOrAccessedRequire(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:GetModuleSpecifierOfBareOrAccessedRequire");

    public static bool IsModuleExportsAccessExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModuleExportsAccessExpression");

    public static bool IsModuleExportsQualifiedName(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsModuleExportsQualifiedName");

    public static bool IsCheckJSEnabledForFile(SourceFile sourceFile, CompilerOptions compilerOptions) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCheckJSEnabledForFile");

    public static bool IsPlainJSFile(SourceFile file, Tristate checkJs) =>
        throw new NotImplementedException("port: ast/utilities.go:IsPlainJSFile");

    public static Node GetLeftmostAccessExpression(Node expr) =>
        throw new NotImplementedException("port: ast/utilities.go:GetLeftmostAccessExpression");

    public static bool IsTypeOnlyImportDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeOnlyImportDeclaration");

    internal static bool isTypeOnlyExportDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:isTypeOnlyExportDeclaration");

    public static bool IsTypeOnlyImportOrExportDeclaration(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsTypeOnlyImportOrExportDeclaration");

    public static bool IsExclusivelyTypeOnlyImportOrExport(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsExclusivelyTypeOnlyImportOrExport");

    public static Node GetClassLikeDeclarationOfSymbol(Symbol symbol) =>
        throw new NotImplementedException("port: ast/utilities.go:GetClassLikeDeclarationOfSymbol");

    public static bool IsCallLikeExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCallLikeExpression");

    public static bool IsJsxCallLike(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsJsxCallLike");

    public static bool IsCallLikeOrFunctionLikeExpression(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsCallLikeOrFunctionLikeExpression");

    public static bool NodeHasKind(Node node, Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:NodeHasKind");

    public static bool IsContextualKeyword(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsContextualKeyword");

    public static bool IsThisInTypeQuery(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsThisInTypeQuery");

    public static bool IsLet(Node node) =>
        throw new NotImplementedException("port: ast/utilities.go:IsLet");

    public static bool IsClassMemberModifier(Kind token) =>
        throw new NotImplementedException("port: ast/utilities.go:IsClassMemberModifier");

    public static bool IsParameterPropertyModifier(Kind kind) =>
        throw new NotImplementedException("port: ast/utilities.go:IsParameterPropertyModifier");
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
