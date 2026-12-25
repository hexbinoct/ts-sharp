// Ported from TypeScript v7.1.2: tsc/internal/transformers/jsxtransforms/jsx.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The package-level helpers of jsx.go (hasKeyAfterPropsSpread, insertStatementAfterPrologue, sortImportSpecifiers,
// getSortedSpecifiers, hasProto, addLineOfJsxText, fixupWhitespaceAndDecodeEntities, decodeEntities, decodeEntity,
// entities) are static members of JSXTransformer so the Go function order is kept.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Scanning;
using static TsSharp.Ast.SubtreeFacts;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Transformers.JsxTransforms;

public sealed partial class JSXTransformer : Transformer
{
    internal CompilerOptions compilerOptions;
    internal EmitResolver emitResolver;

    internal string importSpecifier = "";
    internal Node filenameDeclaration;
    internal readonly OrderedMap<string, Dictionary<string, Node>> utilizedImplicitRuntimeImports = new();
    internal bool inJsxChild;

    internal SourceFile currentSourceFile;
}

public static partial class JsxTransformsUtil
{
    public static Transformer NewJSXTransformer(TransformOptions opts)
    {
        var compilerOptions = opts.CompilerOptions;
        var emitContext = opts.Context;
        var tx = new JSXTransformer
        {
            compilerOptions = compilerOptions,
            emitResolver = opts.EmitResolver,
        };
        return tx.NewTransformer(tx.visit, emitContext);
    }
}

public sealed partial class JSXTransformer
{
    internal Node getCurrentFileNameExpression()
    {
        if (filenameDeclaration != null)
        {
            return filenameDeclaration.AsVariableDeclaration().Name();
        }
        var d = Factory().NewVariableDeclaration(
            Factory().NewUniqueNameEx("_jsxFileName", new AutoGenerateOptions
            {
                Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel,
            }),
            null,
            null,
            Factory().NewStringLiteral(currentSourceFile.FileName().AsString(), TokenFlags.None));
        filenameDeclaration = d;
        return d.AsVariableDeclaration().Name();
    }

    internal string getJsxFactoryCalleePrimitive(bool isStaticChildren)
    {
        if (compilerOptions.Jsx == JsxEmit.ReactJSXDev)
        {
            return "jsxDEV";
        }
        if (isStaticChildren)
        {
            return "jsxs";
        }
        return "jsx";
    }

    internal Node getJsxFactoryCallee(bool isStaticChildren)
    {
        var t = getJsxFactoryCalleePrimitive(isStaticChildren);
        return getImplicitImportForName(t);
    }

    internal Node getImplicitJsxFragmentReference()
    {
        return getImplicitImportForName("Fragment");
    }

    internal Node getImplicitImportForName(string name)
    {
        var importSource = importSpecifier;
        if (name != "createElement")
        {
            importSource = AstUtil.GetJSXRuntimeImport(importSource, compilerOptions);
        }
        var (existing, ok) = utilizedImplicitRuntimeImports.Get(importSource);
        if (ok)
        {
            if (existing.TryGetValue(name, out var elem))
            {
                return elem.AsImportSpecifier().Name();
            }
        }
        else
        {
            existing = new Dictionary<string, Node>();
            utilizedImplicitRuntimeImports.Set(importSource, existing);
        }

        var generatedName = Factory().NewUniqueNameEx("_" + name, new AutoGenerateOptions
        {
            Flags = GeneratedIdentifierFlags.Optimistic | GeneratedIdentifierFlags.FileLevel | GeneratedIdentifierFlags.AllowNameSubstitution,
        });
        var specifier = Factory().NewImportSpecifier(false, Factory().NewIdentifier(name), generatedName);
        emitResolver.SetReferencedImportDeclaration(generatedName, specifier);
        existing[name] = specifier;
        return specifier.Name();
    }

    internal void setInChild(bool v)
    {
        inJsxChild = v;
    }

    internal Node visit(Node node)
    {
        if (node == null)
        {
            return null;
        }
        if ((node.SubtreeFacts() & SubtreeContainsJsx) == 0)
        {
            return node;
        }
        switch (node.Kind)
        {
            case Kind.SourceFile:
                setInChild(false);
                return visitSourceFile(node.AsSourceFile());
            case Kind.JsxElement:
                return visitJsxElement(node.AsJsxElement());
            case Kind.JsxSelfClosingElement:
                return visitJsxSelfClosingElement(node.AsJsxSelfClosingElement());
            case Kind.JsxFragment:
                return visitJsxFragment(node.AsJsxFragment());
            case Kind.JsxOpeningElement:
                throw new InvalidOperationException("JsxOpeningElement should not be visited, handled in visitJsxElement");
            case Kind.JsxOpeningFragment:
                throw new InvalidOperationException("JsxOpeningFragment should not be visited, handled in visitJsxFragment");
            case Kind.JsxText:
                setInChild(false);
                return visitJsxText(node.AsJsxText());
            case Kind.JsxExpression:
                setInChild(false);
                return visitJsxExpression(node.AsJsxExpression());
        }
        setInChild(false);
        return Visitor().VisitEachChild(node); // by default, do nothing
    }

    /// <summary>The react jsx/jsxs transform falls back to `createElement` when an explicit `key` argument comes after a spread</summary>
    internal static bool hasKeyAfterPropsSpread(Node node)
    {
        var spread = false;
        var opener = node;
        if (node.Kind == Kind.JsxElement)
        {
            opener = node.AsJsxElement().OpeningElement;
        } // otherwise self-closing
        foreach (var elem in opener.Attributes().Properties())
        {
            if (AstUtil.IsJsxSpreadAttribute(elem) && (!AstUtil.IsObjectLiteralExpression(elem.Expression()) || CoreUtil.Some<Node>(elem.Expression().Properties(), AstUtil.IsSpreadAssignment)))
            {
                spread = true;
            }
            else if (spread && AstUtil.IsJsxAttribute(elem) && AstUtil.IsIdentifier(elem.Name()) && elem.Name().Text() == "key")
            {
                return true;
            }
        }
        return false;
    }

    internal bool shouldUseCreateElement(Node node)
    {
        return importSpecifier.Length == 0 || hasKeyAfterPropsSpread(node);
    }

    internal static List<Node> insertStatementAfterPrologue<T>(List<Node> to, Node statement, Func<T, Node, bool> isPrologueDirective, T callee)
    {
        if (statement == null)
        {
            return to;
        }
        var statementIdx = 0;
        // skip all prologue directives to insert at the correct position
        for (; statementIdx < to.Count; statementIdx++)
        {
            if (!isPrologueDirective(callee, to[statementIdx]))
            {
                break;
            }
        }
        to.Insert(statementIdx, statement);
        return to;
    }

    internal bool isAnyPrologueDirective(Node node)
    {
        return AstUtil.IsPrologueDirective(node) || (EmitContext().EmitFlags(node) & EFCustomPrologue) != 0;
    }

    internal List<Node> insertStatementAfterCustomPrologue(List<Node> to, Node statement)
    {
        return insertStatementAfterPrologue(to, statement, static (JSXTransformer callee, Node node) => callee.isAnyPrologueDirective(node), this);
    }

    internal static int sortImportSpecifiers(Node a, Node b)
    {
        var res = StringUtil.CompareStringsCaseSensitive(a.PropertyName().Text(), b.PropertyName().Text());
        if (res != 0)
        {
            return res;
        }
        return StringUtil.CompareStringsCaseSensitive(a.AsImportSpecifier().Name().Text(), b.AsImportSpecifier().Name().Text());
    }

    internal static Node[] getSortedSpecifiers(Dictionary<string, Node> m)
    {
        // Go: slices.Collect(maps.Values(m)) has a random order; the sort below is total, so the result is deterministic.
        var res = new Node[m.Count];
        m.Values.CopyTo(res, 0);
        GoSort.SortFunc<Node>(res, sortImportSpecifiers);
        return res;
    }

    internal Node visitSourceFile(SourceFile file)
    {
        if (file.IsDeclarationFile)
        {
            return file.AsNode();
        }

        currentSourceFile = file;
        importSpecifier = AstUtil.GetJSXImplicitImportBase(compilerOptions, file);
        filenameDeclaration = null;
        utilizedImplicitRuntimeImports.Clear();

        var visited = Visitor().VisitEachChild(file.AsNode());
        EmitContext().AddEmitHelper(visited.AsNode(), EmitContext().ReadEmitHelpers());
        var statements = new List<Node>(visited.Statements().ToArray());
        var statementsUpdated = false;
        if (filenameDeclaration != null)
        {
            statements = insertStatementAfterCustomPrologue(statements, Factory().NewVariableStatement(null, Factory().NewVariableDeclarationList(
                Factory().NewNodeList([filenameDeclaration]),
                NodeFlags.Const)));
            statementsUpdated = true;
        }

        if (utilizedImplicitRuntimeImports.Size() > 0)
        {
            if (AstUtil.IsExternalModule(file))
            {
                statementsUpdated = true;
                var newStatements = new List<Node>(utilizedImplicitRuntimeImports.Size());
                foreach (var entry in utilizedImplicitRuntimeImports.Entries())
                {
                    var importSource = entry.Key;
                    var importSpecifiersMap = entry.Value;
                    var s = Factory().NewImportDeclaration(
                        null,
                        Factory().NewImportClause(Kind.Unknown, null, Factory().NewNamedImports(Factory().NewNodeList(getSortedSpecifiers(importSpecifiersMap)))),
                        Factory().NewStringLiteral(importSource, TokenFlags.None),
                        null);
                    AstUtil.SetParentInChildren(s);
                    newStatements.Add(s);
                }
                foreach (var e in newStatements)
                {
                    statements = insertStatementAfterCustomPrologue(statements, e);
                }
            }
            else if (AstUtil.IsExternalOrCommonJSModule(file))
            {
                statementsUpdated = true;
                var newStatements = new List<Node>(utilizedImplicitRuntimeImports.Size());
                foreach (var entry in utilizedImplicitRuntimeImports.Entries())
                {
                    var importSource = entry.Key;
                    var importSpecifiersMap = entry.Value;
                    var sorted = getSortedSpecifiers(importSpecifiersMap);
                    var asBindingElems = new List<Node>(sorted.Length);
                    foreach (var elem in sorted)
                    {
                        asBindingElems.Add(Factory().NewBindingElement(null, elem.PropertyName(), elem.AsImportSpecifier().Name(), null));
                    }
                    var s = Factory().NewVariableStatement(null, Factory().NewVariableDeclarationList(Factory().NewNodeList([Factory().NewVariableDeclaration(
                        Factory().NewBindingPattern(Kind.ObjectBindingPattern, Factory().NewNodeList(asBindingElems.ToArray())),
                        null,
                        null,
                        Factory().NewCallExpression(
                            Factory().NewIdentifier("require"),
                            null,
                            null,
                            Factory().NewNodeList([Factory().NewStringLiteral(importSource, TokenFlags.None)]), NodeFlags.None))]), NodeFlags.Const));
                    AstUtil.SetParentInChildren(s);
                    newStatements.Add(s);
                }
                foreach (var e in newStatements)
                {
                    statements = insertStatementAfterCustomPrologue(statements, e);
                }
            }
            else
            {
                // Do nothing (script file) - consider an error in the checker?
            }
        }

        if (statementsUpdated)
        {
            visited = Factory().UpdateSourceFile(file, Factory().NewNodeList(statements.ToArray()), file.EndOfFileToken);
        }

        currentSourceFile = null;
        importSpecifier = "";
        filenameDeclaration = null;
        utilizedImplicitRuntimeImports.Clear();

        return visited;
    }

    internal Node visitJsxElement(JsxElement element)
    {
        var location = CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(currentSourceFile.Text(), element.Pos()), element.End());
        if (shouldUseCreateElement(element.AsNode()))
        {
            return visitJsxOpeningLikeElementCreateElement(element.OpeningElement, element.Children, location);
        }
        return visitJsxOpeningLikeElementJSX(element.OpeningElement, element.Children, location);
    }

    internal Node visitJsxSelfClosingElement(JsxSelfClosingElement element)
    {
        var location = CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(currentSourceFile.Text(), element.Pos()), element.End());
        if (shouldUseCreateElement(element.AsNode()))
        {
            return visitJsxOpeningLikeElementCreateElement(element.AsNode(), null, location);
        }
        return visitJsxOpeningLikeElementJSX(element.AsNode(), null, location);
    }

    internal Node visitJsxFragment(JsxFragment fragment)
    {
        var location = CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(currentSourceFile.Text(), fragment.Pos()), fragment.End());
        if (importSpecifier.Length == 0)
        {
            return visitJsxOpeningFragmentCreateElement(fragment.OpeningFragment.AsJsxOpeningFragment(), fragment.Children, location);
        }
        return visitJsxOpeningFragmentJSX(fragment.OpeningFragment.AsJsxOpeningFragment(), fragment.Children, location);
    }

    internal Node convertJsxChildrenToChildrenPropObject(NodeSlice children)
    {
        var prop = convertJsxChildrenToChildrenPropAssignment(children);
        if (prop == null)
        {
            return null;
        }
        return Factory().NewObjectLiteralExpression(Factory().NewNodeList([prop]), false);
    }

    internal Node transformJsxChildToExpression(Node node)
    {
        var prev = inJsxChild;
        setInChild(true);
        try
        {
            return Visitor().Visit(node);
        }
        finally
        {
            setInChild(prev);
        }
    }

    internal Node convertJsxChildrenToChildrenPropAssignment(NodeSlice children)
    {
        var nonWhitespceChildren = AstUtil.GetSemanticJsxChildren(children);
        if (nonWhitespceChildren.Length == 1 && (nonWhitespceChildren[0].Kind != Kind.JsxExpression || nonWhitespceChildren[0].AsJsxExpression().DotDotDotToken == null))
        {
            var result = transformJsxChildToExpression(nonWhitespceChildren[0]);
            if (result == null)
            {
                return null;
            }
            return Factory().NewPropertyAssignment(null, Factory().NewIdentifier("children"), null, null, result);
        }
        // For multiple children in the children property array, don't set StartOnNewLine
        // on child elements — the array literal is single-line.
        var results = new List<Node>(nonWhitespceChildren.Length);
        foreach (var child in nonWhitespceChildren)
        {
            var res = transformJsxChildToExpression(child);
            if (res == null)
            {
                continue;
            }
            EmitContext().SetEmitFlags(res, EmitContext().EmitFlags(res) & ~EFStartOnNewLine);
            results.Add(res);
        }
        if (results.Count == 0)
        {
            return null;
        }
        return Factory().NewPropertyAssignment(null, Factory().NewIdentifier("children"), null, null, Factory().NewArrayLiteralExpression(Factory().NewNodeList(results.ToArray()), false));
    }

    internal Node getTagName(Node node)
    {
        if (node.Kind == Kind.JsxElement)
        {
            return getTagName(node.AsJsxElement().OpeningElement);
        }
        else if (AstUtil.IsJsxOpeningLikeElement(node))
        {
            var tagName = node.TagName();
            if (AstUtil.IsIdentifier(tagName) && ScannerUtil.IsIntrinsicJsxName(tagName.Text()))
            {
                return Factory().NewStringLiteral(tagName.Text(), TokenFlags.None);
            }
            else if (AstUtil.IsJsxNamespacedName(tagName))
            {
                return Factory().NewStringLiteral(
                    tagName.AsJsxNamespacedName().Namespace.Text() + ":" + tagName.AsJsxNamespacedName().Name().Text(), TokenFlags.None);
            }
            else
            {
                return Factory().CreateExpressionFromEntityName(tagName);
            }
        }
        else
        {
            throw new InvalidOperationException("unhandled node kind passed to getTagName: " + node.Kind.String());
        }
    }

    internal Node visitJsxOpeningLikeElementJSX(Node element, NodeList children, TextRange location)
    {
        var tagName = getTagName(element);
        Node childrenProp = null;
        if (children != null && children.Nodes.Length > 0)
        {
            childrenProp = convertJsxChildrenToChildrenPropAssignment(children.Nodes);
        }
        Node keyAttr = null;
        var attrs = element.Attributes().Properties();
        for (var i = 0; i < attrs.Length; i++)
        {
            var p = attrs[i];
            if (p.Kind == Kind.JsxAttribute && p.AsJsxAttribute().Name() != null && AstUtil.IsIdentifier(p.AsJsxAttribute().Name()) && p.AsJsxAttribute().Name().Text() == "key")
            {
                keyAttr = p;
                attrs = [.. attrs[..i], .. attrs[(i + 1)..]];
                break;
            }
        }
        Node @object;
        if (attrs.Length > 0)
        {
            @object = transformJsxAttributesToObjectProps(attrs, childrenProp);
        }
        else
        {
            var objectChildren = new List<Node>();
            if (childrenProp != null)
            {
                objectChildren.Add(childrenProp);
            }
            @object = Factory().NewObjectLiteralExpression(Factory().NewNodeList(objectChildren.ToArray()), false); // When there are no attributes, React wants {}
        }
        return visitJsxOpeningLikeElementOrFragmentJSX(
            tagName,
            @object,
            keyAttr,
            children,
            location);
    }

    internal Node transformJsxAttributesToObjectProps(NodeSlice attrs, Node childrenProp)
    {
        var target = compilerOptions.GetEmitScriptTarget();
        if (target >= ScriptTarget.ES2018)
        {
            // target has object spreads, can keep as-is
            return Factory().NewObjectLiteralExpression(Factory().NewNodeList(transformJsxAttributesToProps(attrs, childrenProp).ToArray()), false);
        }
        return transformJsxAttributesToExpression(attrs, childrenProp);
    }

    internal Node transformJsxAttributesToExpression(NodeSlice attrs, Node childrenProp)
    {
        var expressions = new List<Node>(2);
        var properties = new List<Node>(attrs.Length);

        foreach (var attr in attrs)
        {
            if (AstUtil.IsJsxSpreadAttribute(attr))
            {
                // as an optimization we try to flatten the first level of spread inline object
                // as if its props would be passed as JSX attributes
                if (AstUtil.IsObjectLiteralExpression(attr.Expression()) && !hasProto(attr.Expression().AsObjectLiteralExpression()))
                {
                    foreach (var prop in attr.Expression().Properties())
                    {
                        if (AstUtil.IsSpreadAssignment(prop))
                        {
                            properties = combinePropertiesIntoNewExpression(expressions, properties);
                            expressions.Add(Visitor().Visit(prop.Expression()));
                            continue;
                        }
                        properties.Add(Visitor().Visit(prop));
                    }
                    continue;
                }
                properties = combinePropertiesIntoNewExpression(expressions, properties);
                expressions.Add(Visitor().Visit(attr.Expression()));
                continue;
            }
            properties.Add(transformJsxAttributeToObjectLiteralElement(attr.AsJsxAttribute()));
        }

        if (childrenProp != null)
        {
            properties.Add(childrenProp);
        }

        combinePropertiesIntoNewExpression(expressions, properties);

        if (expressions.Count > 0 && !AstUtil.IsObjectLiteralExpression(expressions[0]))
        {
            // We must always emit at least one object literal before a spread attribute
            // as the JSX always factory expects a fresh object, so we need to make a copy here
            // we also avoid mutating an external reference by doing this (first expression is used as assign's target)
            expressions.Insert(0, Factory().NewObjectLiteralExpression(Factory().NewNodeList([]), false));
        }

        if (expressions.Count == 1)
        {
            return expressions[0];
        }
        return Factory().NewAssignHelper(expressions.ToArray(), compilerOptions.GetEmitScriptTarget());
    }

    /// <summary>Go returns the updated (expressions, props) pair; here `expressions` is appended in place and the new props list is returned.</summary>
    internal List<Node> combinePropertiesIntoNewExpression(List<Node> expressions, List<Node> props)
    {
        if (props == null || props.Count == 0)
        {
            return props;
        }
        var newObj = Factory().NewObjectLiteralExpression(Factory().NewNodeList(props.ToArray()), false);
        expressions.Add(newObj);
        return new List<Node>();
    }

    internal List<Node> transformJsxAttributesToProps(NodeSlice attrs, Node childrenProp)
    {
        var props = new List<Node>(attrs.Length);
        foreach (var attr in attrs)
        {
            if (attr.Kind == Kind.JsxSpreadAttribute)
            {
                var res = transformJsxSpreadAttributesToProps(attr.AsJsxSpreadAttribute());
                if (res != null)
                {
                    props.AddRange(res);
                }
            }
            else
            {
                props.Add(transformJsxAttributeToObjectLiteralElement(attr.AsJsxAttribute()));
            }
        }
        if (childrenProp != null)
        {
            props.Add(childrenProp);
        }
        return props;
    }

    internal static bool hasProto(ObjectLiteralExpression obj)
    {
        foreach (var p in obj.Properties.Nodes)
        {
            if (AstUtil.IsPropertyAssignment(p) && (AstUtil.IsStringLiteral(p.Name()) || AstUtil.IsIdentifier(p.Name())) && p.Name().Text() == "__proto__")
            {
                return true;
            }
        }
        return false;
    }

    internal Node[] transformJsxSpreadAttributesToProps(JsxSpreadAttribute node)
    {
        if (AstUtil.IsObjectLiteralExpression(node.Expression) && !hasProto(node.Expression.AsObjectLiteralExpression()))
        {
            var (res, _) = Visitor().VisitSlice(node.Expression.Properties());
            return res;
        }
        return [Factory().NewSpreadAssignment(Visitor().Visit(node.Expression))];
    }

    internal Node transformJsxAttributeToObjectLiteralElement(JsxAttribute node)
    {
        var name = getAttributeName(node);
        var expression = transformJsxAttributeInitializer(node.Initializer);
        return Factory().NewPropertyAssignment(null, name, null, null, expression);
    }

    /// <summary>
    /// Emit an attribute name, which is quoted if it needs to be quoted. Because
    /// these emit into an object literal property name, we don't need to be worried
    /// about keywords, just non-identifier characters
    /// </summary>
    internal Node getAttributeName(JsxAttribute node)
    {
        var name = node.Name();
        if (AstUtil.IsIdentifier(name))
        {
            var text = name.Text();
            if (ScannerUtil.IsIdentifierText(text, LanguageVariant.Standard))
            {
                return name;
            }
            return Factory().NewStringLiteral(text, TokenFlags.None);
        }
        // must be jsx namespace
        return Factory().NewStringLiteral(
            name.AsJsxNamespacedName().Namespace.Text() + ":" + name.AsJsxNamespacedName().Name().Text(), TokenFlags.None);
    }

    internal Node transformJsxAttributeInitializer(Node node)
    {
        if (node == null)
        {
            return Factory().NewTrueExpression();
        }
        if (node.Kind == Kind.StringLiteral)
        {
            // Always recreate the literal to escape any escape sequences or newlines which may be in the original jsx string and which
            // Need to be escaped to be handled correctly in a normal string
            var res = Factory().NewStringLiteral(decodeEntities(node.Text()), node.AsStringLiteral().TokenFlags);
            res.Loc = node.Loc;
            // Preserve the original quote style (single vs double quotes)
            res.AsStringLiteral().TokenFlags = node.AsStringLiteral().TokenFlags;
            return res;
        }
        if (node.Kind == Kind.JsxExpression)
        {
            if (node.Expression() == null)
            {
                return Factory().NewTrueExpression();
            }
            return Visitor().Visit(node.Expression());
        }
        if (AstUtil.IsJsxElement(node) || AstUtil.IsJsxSelfClosingElement(node) || AstUtil.IsJsxFragment(node))
        {
            setInChild(false);
            return Visitor().Visit(node);
        }
        throw new InvalidOperationException("Unhandled node kind found in jsx initializer: " + node.Kind.String());
    }

    internal Node visitJsxOpeningLikeElementOrFragmentJSX(
        Node tagName,
        Node @object,
        Node keyAttr,
        NodeList children,
        TextRange location)
    {
        Node[] nonWhitespaceChildren = null;
        if (children != null)
        {
            nonWhitespaceChildren = AstUtil.GetSemanticJsxChildren(children.Nodes);
        }
        var nonWhitespaceChildrenCount = nonWhitespaceChildren?.Length ?? 0;
        var isStaticChildren = nonWhitespaceChildrenCount > 1 || (nonWhitespaceChildrenCount == 1 && AstUtil.IsJsxExpression(nonWhitespaceChildren[0]) && nonWhitespaceChildren[0].AsJsxExpression().DotDotDotToken != null);
        var args = new List<Node>(3) { tagName, @object };
        // function jsx(type, config, maybeKey) {}
        // "maybeKey" is optional. It is acceptable to use "_jsx" without a third argument
        if (keyAttr != null)
        {
            args.Add(transformJsxAttributeInitializer(keyAttr.Initializer()));
        }

        if (compilerOptions.Jsx == JsxEmit.ReactJSXDev)
        {
            var originalFile = EmitContext().MostOriginal(currentSourceFile.AsNode());
            if (originalFile != null && AstUtil.IsSourceFile(originalFile))
            {
                // "maybeKey" has to be replaced with "void 0" to not break the jsxDEV signature
                if (keyAttr == null)
                {
                    args.Add(Factory().NewVoidZeroExpression());
                }
                // isStaticChildren development flag
                if (isStaticChildren)
                {
                    args.Add(Factory().NewTrueExpression());
                }
                else
                {
                    args.Add(Factory().NewFalseExpression());
                }
                // __source development flag
                var (line, col) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(originalFile.AsSourceFile(), location.Pos);
                args.Add(Factory().NewObjectLiteralExpression(Factory().NewNodeList([
                    Factory().NewPropertyAssignment(null, Factory().NewIdentifier("fileName"), null, null, getCurrentFileNameExpression()),
                    Factory().NewPropertyAssignment(null, Factory().NewIdentifier("lineNumber"), null, null, Factory().NewNumericLiteral(((long)(line + 1)).ToString(CultureInfo.InvariantCulture), TokenFlags.None)),
                    Factory().NewPropertyAssignment(null, Factory().NewIdentifier("columnNumber"), null, null, Factory().NewNumericLiteral(((long)col + 1).ToString(CultureInfo.InvariantCulture), TokenFlags.None)),
                ]), false));
                // __self development flag
                args.Add(Factory().NewThisExpression());
            }
        }

        var element = Factory().NewCallExpression(getJsxFactoryCallee(isStaticChildren), null, null, Factory().NewNodeList(args.ToArray()), NodeFlags.None);
        element.Loc = location;

        if (inJsxChild)
        {
            EmitContext().AddEmitFlags(element, EFStartOnNewLine);
        }

        return element;
    }

    internal Node visitJsxOpeningFragmentJSX(JsxOpeningFragment fragment, NodeList children, TextRange location)
    {
        Node childrenProps = null;
        if (children != null && children.Nodes.Length > 0)
        {
            var result = convertJsxChildrenToChildrenPropObject(children.Nodes);
            if (result != null)
            {
                childrenProps = result;
            }
        }
        if (childrenProps == null)
        {
            childrenProps = Factory().NewObjectLiteralExpression(Factory().NewNodeList([]), false);
        }
        return visitJsxOpeningLikeElementOrFragmentJSX(
            getImplicitJsxFragmentReference(),
            childrenProps,
            null,
            children,
            location);
    }

    internal Node createReactNamespace(string reactNamespace, Node parent)
    {
        // To ensure the emit resolver can properly resolve the namespace, we need to
        // treat this identifier as if it were a source tree node by clearing the `Synthesized`
        // flag and setting a parent node. TODO: Is this still true? The emit resolver is supposed to be
        // hardened aginast this, so long as the node retains original node pointers back to a parsed node
        if (string.IsNullOrEmpty(reactNamespace))
        {
            reactNamespace = "React";
        }
        var react = Factory().NewIdentifier(reactNamespace);
        react.Flags &= ~NodeFlags.Synthesized;

        // Set the parent that is in parse tree
        // this makes sure that parent chain is intact for checker to traverse complete scope tree
        react.Parent = EmitContext().ParseNode(parent); // Parent is intentionally wired to a parse-tree node for resolver traversal.

        // If the identifier refers to an exported member of a namespace, substitute with
        // a qualified namespace property access (e.g., `React` -> `M.React`).
        // See also: RuntimeSyntaxTransformer.visitExpressionIdentifier in runtimesyntax.go
        var container = emitResolver.GetReferencedExportContainer(react, false /*prefixLocals*/);
        if (container != null && AstUtil.IsModuleDeclaration(container))
        {
            var containerName = Factory().NewGeneratedNameForNode(container);
            return Factory().NewPropertyAccessExpression(containerName, null, react, NodeFlags.None);
        }

        return react;
    }

    internal Node createJsxFactoryExpressionFromEntityName(Node e, Node parent)
    {
        if (AstUtil.IsQualifiedName(e))
        {
            var left = createJsxFactoryExpressionFromEntityName(e.AsQualifiedName().Left, parent);
            var right = Factory().NewIdentifier(e.AsQualifiedName().Right.Text());
            return Factory().NewPropertyAccessExpression(left, null, right, NodeFlags.None);
        }
        return createReactNamespace(e.Text(), parent);
    }

    internal Node createJsxPseudoFactoryExpression(Node parent, Node e, string target)
    {
        if (e != null)
        {
            return createJsxFactoryExpressionFromEntityName(e, parent);
        }
        return Factory().NewPropertyAccessExpression(
            createReactNamespace(compilerOptions.ReactNamespace, parent),
            null,
            Factory().NewIdentifier(target),
            NodeFlags.None);
    }

    internal Node createJsxFactoryExpression(Node parent)
    {
        var e = emitResolver.GetJsxFactoryEntity(currentSourceFile.AsNode());
        return createJsxPseudoFactoryExpression(parent, e, "createElement");
    }

    internal Node createJsxFragmentFactoryExpression(Node parent)
    {
        var e = emitResolver.GetJsxFragmentFactoryEntity(currentSourceFile.AsNode());
        return createJsxPseudoFactoryExpression(parent, e, "Fragment");
    }

    internal Node visitJsxOpeningLikeElementCreateElement(Node element, NodeList children, TextRange location)
    {
        var tagName = getTagName(element);
        var attrs = element.Attributes().Properties();
        Node objectProperties;
        if (attrs.Length > 0)
        {
            objectProperties = transformJsxAttributesToObjectProps(attrs, null);
        }
        else
        {
            objectProperties = Factory().NewKeywordExpression(Kind.NullKeyword); // When there are no attributes, React wants "null"
        }

        Node callee;
        if (importSpecifier.Length == 0)
        {
            callee = createJsxFactoryExpression(element);
        }
        else
        {
            callee = getImplicitImportForName("createElement");
        }

        var newChildren = new List<Node>();
        if (children != null && children.Nodes.Length > 0)
        {
            foreach (var c in children.Nodes)
            {
                var res = transformJsxChildToExpression(c);
                if (res != null)
                {
                    newChildren.Add(res);
                }
            }
        }

        // Add StartOnNewLine flag only if there are multiple actual children (after filtering)
        if (newChildren.Count > 1)
        {
            foreach (var child in newChildren)
            {
                EmitContext().AddEmitFlags(child, EFStartOnNewLine);
            }
        }

        var args = new List<Node>(newChildren.Count + 2);
        args.Add(tagName);
        args.Add(objectProperties);
        args.AddRange(newChildren);

        var result = Factory().NewCallExpression(
            callee,
            null,
            null,
            Factory().NewNodeList(args.ToArray()),
            NodeFlags.None);
        result.Loc = location;

        if (inJsxChild)
        {
            EmitContext().AddEmitFlags(result, EFStartOnNewLine);
        }
        return result;
    }

    internal Node visitJsxOpeningFragmentCreateElement(JsxOpeningFragment fragment, NodeList children, TextRange location)
    {
        var tagName = createJsxFragmentFactoryExpression(fragment.AsNode());
        var callee = createJsxFactoryExpression(fragment.AsNode());

        var newChildren = new List<Node>();
        if (children != null && children.Nodes.Length > 0)
        {
            foreach (var c in children.Nodes)
            {
                var res = transformJsxChildToExpression(c);
                if (res != null)
                {
                    newChildren.Add(res);
                }
            }
        }

        // Add StartOnNewLine flag only if there are multiple actual children (after filtering)
        if (newChildren.Count > 1)
        {
            foreach (var child in newChildren)
            {
                EmitContext().AddEmitFlags(child, EFStartOnNewLine);
            }
        }

        var args = new List<Node>(newChildren.Count + 2);
        args.Add(tagName);
        args.Add(Factory().NewKeywordExpression(Kind.NullKeyword));
        args.AddRange(newChildren);

        var result = Factory().NewCallExpression(
            callee,
            null,
            null,
            Factory().NewNodeList(args.ToArray()),
            NodeFlags.None);
        result.Loc = location;

        if (inJsxChild)
        {
            EmitContext().AddEmitFlags(result, EFStartOnNewLine);
        }
        return result;
    }

    internal Node visitJsxText(JsxText text)
    {
        var @fixed = fixupWhitespaceAndDecodeEntities(text.Text);
        if (@fixed.Length == 0)
        {
            return null;
        }
        return Factory().NewStringLiteral(@fixed, TokenFlags.None);
    }

    internal static void addLineOfJsxText(StringBuilder b, string trimmedLine, bool isInitial)
    {
        // We do not escape the string here as that is handled by the printer
        // when it emits the literal. We do, however, need to decode JSX entities.
        var decoded = decodeEntities(trimmedLine);
        if (!isInitial)
        {
            b.Append(' ');
        }
        b.Append(decoded);
    }

    /// <summary>
    /// JSX trims whitespace at the end and beginning of lines, except that the
    /// start/end of a tag is considered a start/end of a line only if that line is
    /// on the same line as the closing tag. See examples in
    /// tests/cases/conformance/jsx/tsxReactEmitWhitespace.tsx
    /// See also https://www.w3.org/TR/html4/struct/text.html#h-9.1 and https://www.w3.org/TR/CSS2/text.html#white-space-model
    ///
    /// An equivalent algorithm would be:
    /// - If there is only one line, return it.
    /// - If there is only whitespace (but multiple lines), return `undefined`.
    /// - Split the text into lines.
    /// - 'trimRight' the first line, 'trimLeft' the last line, 'trim' middle lines.
    /// - Decode entities on each line (individually).
    /// - Remove empty lines and join the rest with " ".
    /// </summary>
    internal static string fixupWhitespaceAndDecodeEntities(string text)
    {
        var acc = new StringBuilder();
        var initial = true;
        // First non-whitespace character on this line.
        var firstNonWhitespace = 0;
        // End position of the last non-whitespace character on this line.
        var lastNonWhitespaceEnd = -1;
        // These initial values are special because the first line is:
        // firstNonWhitespace = 0 to indicate that we want leading whitespace,
        // but lastNonWhitespaceEnd = -1 as a special flag to indicate that we *don't* include the line if it's all whitespace.
        // UTF16: Go walks UTF-8 bytes; positions here are UTF-16 offsets, used consistently for slicing.
        for (var i = 0; i < text.Length; i++)
        {
            var c = CharUtil.CodePointAt(text, i, out var size);
            if (StringUtil.IsLineBreak(c))
            {
                // If we've seen any non-whitespace characters on this line, add the 'trim' of the line.
                // (lastNonWhitespaceEnd === -1 is a special flag to detect whether the first line is all whitespace.)
                if (firstNonWhitespace != -1 && lastNonWhitespaceEnd != -1)
                {
                    addLineOfJsxText(acc, text[firstNonWhitespace..(lastNonWhitespaceEnd + 1)], initial);
                    initial = false;
                }

                // Reset firstNonWhitespace for the next line.
                // Don't bother to reset lastNonWhitespaceEnd because we ignore it if firstNonWhitespace = -1.
                firstNonWhitespace = -1;
            }
            else if (!StringUtil.IsWhiteSpaceSingleLine(c))
            {
                lastNonWhitespaceEnd = i + size - 1; // Store the end position of the character
                if (firstNonWhitespace == -1)
                {
                    firstNonWhitespace = i;
                }
            }

            if (size > 1)
            {
                i += size - 1;
            }
        }

        if (firstNonWhitespace != -1)
        {
            // Last line had a non-whitespace character. Emit the 'trimLeft', meaning keep trailing whitespace.
            addLineOfJsxText(acc, text[firstNonWhitespace..], initial);
        }
        return acc.ToString();
    }

    internal Node visitJsxExpression(JsxExpression expression)
    {
        var e = Visitor().Visit(expression.Expression);
        if (expression.DotDotDotToken != null)
        {
            return Factory().NewSpreadElement(e);
        }
        return e;
    }

    /// <summary>
    /// Replace entities like "&amp;nbsp;", "&amp;#123;", and "&amp;#xDEADBEEF;" with the characters they encode.
    /// See https://en.wikipedia.org/wiki/List_of_XML_and_HTML_character_entity_references
    /// </summary>
    internal static string decodeEntities(string text)
    {
        var i = text.IndexOf('&');
        if (i < 0)
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        while (true)
        {
            result.Append(text, 0, i);
            text = text[i..];

            var semi = text.IndexOf(';');
            if (semi < 0)
            {
                break;
            }

            // Skip past any intervening '&' characters between the current '&'
            // and the ';'. Each such '&' is not part of a valid entity, so emit
            // it (and any text before the next '&') as literals.
            while (true)
            {
                var nextAmp = text.AsSpan(1, semi - 1).IndexOf('&');
                if (nextAmp < 0)
                {
                    break;
                }
                result.Append(text, 0, nextAmp + 1);
                text = text[(nextAmp + 1)..];
                semi -= nextAmp + 1;
            }

            var entity = text[1..semi];
            var (decoded, ok) = decodeEntity(entity);
            if (ok)
            {
                // Use the JS-string encoder so lone surrogates (e.g. "&#xD800;")
                // are preserved rather than being lost to U+FFFD by WriteRune.
                result.Append(StringUtil.EncodeJSStringRune(decoded));
            }
            else
            {
                result.Append(text, 0, semi + 1);
            }
            text = text[(semi + 1)..];

            i = text.IndexOf('&');
            if (i < 0)
            {
                break;
            }
        }
        result.Append(text);
        return result.ToString();
    }

    internal static (int, bool) decodeEntity(string entity)
    {
        if (entity.Length == 0)
        {
            return (0, false);
        }

        if (entity[0] == '#')
        {
            entity = entity[1..];
            if (entity.Length == 0)
            {
                return (0, false);
            }

            var @base = 10;
            if (entity[0] == 'x')
            {
                @base = 16;
                entity = entity[1..];
            }

            if (entity.Length == 0)
            {
                return (0, false);
            }

            // Go ranges over runes; every non-ASCII rune (and so every UTF-16 unit of one) fails both digit checks.
            foreach (var c in entity)
            {
                if (@base == 16 && !StringUtil.IsHexDigit(c))
                {
                    return (0, false);
                }
                if (@base == 10 && !StringUtil.IsDigit(c))
                {
                    return (0, false);
                }
            }

            // Go: strconv.ParseInt(entity, base, 32) — fails when the value does not fit in an int32.
            long parsed = 0;
            foreach (var c in entity)
            {
                var digit = c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
                parsed = parsed * @base + digit;
                if (parsed > int.MaxValue)
                {
                    return (0, false);
                }
            }
            return ((int)parsed, true);
        }

        if (entities.TryGetValue(entity, out var r))
        {
            return (r, true);
        }
        return (0, false);
    }

    internal static readonly Dictionary<string, int> entities = new()
    {
        { "quot", 0x0022 },
        { "amp", 0x0026 },
        { "apos", 0x0027 },
        { "lt", 0x003C },
        { "gt", 0x003E },
        { "nbsp", 0x00A0 },
        { "iexcl", 0x00A1 },
        { "cent", 0x00A2 },
        { "pound", 0x00A3 },
        { "curren", 0x00A4 },
        { "yen", 0x00A5 },
        { "brvbar", 0x00A6 },
        { "sect", 0x00A7 },
        { "uml", 0x00A8 },
        { "copy", 0x00A9 },
        { "ordf", 0x00AA },
        { "laquo", 0x00AB },
        { "not", 0x00AC },
        { "shy", 0x00AD },
        { "reg", 0x00AE },
        { "macr", 0x00AF },
        { "deg", 0x00B0 },
        { "plusmn", 0x00B1 },
        { "sup2", 0x00B2 },
        { "sup3", 0x00B3 },
        { "acute", 0x00B4 },
        { "micro", 0x00B5 },
        { "para", 0x00B6 },
        { "middot", 0x00B7 },
        { "cedil", 0x00B8 },
        { "sup1", 0x00B9 },
        { "ordm", 0x00BA },
        { "raquo", 0x00BB },
        { "frac14", 0x00BC },
        { "frac12", 0x00BD },
        { "frac34", 0x00BE },
        { "iquest", 0x00BF },
        { "Agrave", 0x00C0 },
        { "Aacute", 0x00C1 },
        { "Acirc", 0x00C2 },
        { "Atilde", 0x00C3 },
        { "Auml", 0x00C4 },
        { "Aring", 0x00C5 },
        { "AElig", 0x00C6 },
        { "Ccedil", 0x00C7 },
        { "Egrave", 0x00C8 },
        { "Eacute", 0x00C9 },
        { "Ecirc", 0x00CA },
        { "Euml", 0x00CB },
        { "Igrave", 0x00CC },
        { "Iacute", 0x00CD },
        { "Icirc", 0x00CE },
        { "Iuml", 0x00CF },
        { "ETH", 0x00D0 },
        { "Ntilde", 0x00D1 },
        { "Ograve", 0x00D2 },
        { "Oacute", 0x00D3 },
        { "Ocirc", 0x00D4 },
        { "Otilde", 0x00D5 },
        { "Ouml", 0x00D6 },
        { "times", 0x00D7 },
        { "Oslash", 0x00D8 },
        { "Ugrave", 0x00D9 },
        { "Uacute", 0x00DA },
        { "Ucirc", 0x00DB },
        { "Uuml", 0x00DC },
        { "Yacute", 0x00DD },
        { "THORN", 0x00DE },
        { "szlig", 0x00DF },
        { "agrave", 0x00E0 },
        { "aacute", 0x00E1 },
        { "acirc", 0x00E2 },
        { "atilde", 0x00E3 },
        { "auml", 0x00E4 },
        { "aring", 0x00E5 },
        { "aelig", 0x00E6 },
        { "ccedil", 0x00E7 },
        { "egrave", 0x00E8 },
        { "eacute", 0x00E9 },
        { "ecirc", 0x00EA },
        { "euml", 0x00EB },
        { "igrave", 0x00EC },
        { "iacute", 0x00ED },
        { "icirc", 0x00EE },
        { "iuml", 0x00EF },
        { "eth", 0x00F0 },
        { "ntilde", 0x00F1 },
        { "ograve", 0x00F2 },
        { "oacute", 0x00F3 },
        { "ocirc", 0x00F4 },
        { "otilde", 0x00F5 },
        { "ouml", 0x00F6 },
        { "divide", 0x00F7 },
        { "oslash", 0x00F8 },
        { "ugrave", 0x00F9 },
        { "uacute", 0x00FA },
        { "ucirc", 0x00FB },
        { "uuml", 0x00FC },
        { "yacute", 0x00FD },
        { "thorn", 0x00FE },
        { "yuml", 0x00FF },
        { "OElig", 0x0152 },
        { "oelig", 0x0153 },
        { "Scaron", 0x0160 },
        { "scaron", 0x0161 },
        { "Yuml", 0x0178 },
        { "fnof", 0x0192 },
        { "circ", 0x02C6 },
        { "tilde", 0x02DC },
        { "Alpha", 0x0391 },
        { "Beta", 0x0392 },
        { "Gamma", 0x0393 },
        { "Delta", 0x0394 },
        { "Epsilon", 0x0395 },
        { "Zeta", 0x0396 },
        { "Eta", 0x0397 },
        { "Theta", 0x0398 },
        { "Iota", 0x0399 },
        { "Kappa", 0x039A },
        { "Lambda", 0x039B },
        { "Mu", 0x039C },
        { "Nu", 0x039D },
        { "Xi", 0x039E },
        { "Omicron", 0x039F },
        { "Pi", 0x03A0 },
        { "Rho", 0x03A1 },
        { "Sigma", 0x03A3 },
        { "Tau", 0x03A4 },
        { "Upsilon", 0x03A5 },
        { "Phi", 0x03A6 },
        { "Chi", 0x03A7 },
        { "Psi", 0x03A8 },
        { "Omega", 0x03A9 },
        { "alpha", 0x03B1 },
        { "beta", 0x03B2 },
        { "gamma", 0x03B3 },
        { "delta", 0x03B4 },
        { "epsilon", 0x03B5 },
        { "zeta", 0x03B6 },
        { "eta", 0x03B7 },
        { "theta", 0x03B8 },
        { "iota", 0x03B9 },
        { "kappa", 0x03BA },
        { "lambda", 0x03BB },
        { "mu", 0x03BC },
        { "nu", 0x03BD },
        { "xi", 0x03BE },
        { "omicron", 0x03BF },
        { "pi", 0x03C0 },
        { "rho", 0x03C1 },
        { "sigmaf", 0x03C2 },
        { "sigma", 0x03C3 },
        { "tau", 0x03C4 },
        { "upsilon", 0x03C5 },
        { "phi", 0x03C6 },
        { "chi", 0x03C7 },
        { "psi", 0x03C8 },
        { "omega", 0x03C9 },
        { "thetasym", 0x03D1 },
        { "upsih", 0x03D2 },
        { "piv", 0x03D6 },
        { "ensp", 0x2002 },
        { "emsp", 0x2003 },
        { "thinsp", 0x2009 },
        { "zwnj", 0x200C },
        { "zwj", 0x200D },
        { "lrm", 0x200E },
        { "rlm", 0x200F },
        { "ndash", 0x2013 },
        { "mdash", 0x2014 },
        { "lsquo", 0x2018 },
        { "rsquo", 0x2019 },
        { "sbquo", 0x201A },
        { "ldquo", 0x201C },
        { "rdquo", 0x201D },
        { "bdquo", 0x201E },
        { "dagger", 0x2020 },
        { "Dagger", 0x2021 },
        { "bull", 0x2022 },
        { "hellip", 0x2026 },
        { "permil", 0x2030 },
        { "prime", 0x2032 },
        { "Prime", 0x2033 },
        { "lsaquo", 0x2039 },
        { "rsaquo", 0x203A },
        { "oline", 0x203E },
        { "frasl", 0x2044 },
        { "euro", 0x20AC },
        { "image", 0x2111 },
        { "weierp", 0x2118 },
        { "real", 0x211C },
        { "trade", 0x2122 },
        { "alefsym", 0x2135 },
        { "larr", 0x2190 },
        { "uarr", 0x2191 },
        { "rarr", 0x2192 },
        { "darr", 0x2193 },
        { "harr", 0x2194 },
        { "crarr", 0x21B5 },
        { "lArr", 0x21D0 },
        { "uArr", 0x21D1 },
        { "rArr", 0x21D2 },
        { "dArr", 0x21D3 },
        { "hArr", 0x21D4 },
        { "forall", 0x2200 },
        { "part", 0x2202 },
        { "exist", 0x2203 },
        { "empty", 0x2205 },
        { "nabla", 0x2207 },
        { "isin", 0x2208 },
        { "notin", 0x2209 },
        { "ni", 0x220B },
        { "prod", 0x220F },
        { "sum", 0x2211 },
        { "minus", 0x2212 },
        { "lowast", 0x2217 },
        { "radic", 0x221A },
        { "prop", 0x221D },
        { "infin", 0x221E },
        { "ang", 0x2220 },
        { "and", 0x2227 },
        { "or", 0x2228 },
        { "cap", 0x2229 },
        { "cup", 0x222A },
        { "int", 0x222B },
        { "there4", 0x2234 },
        { "sim", 0x223C },
        { "cong", 0x2245 },
        { "asymp", 0x2248 },
        { "ne", 0x2260 },
        { "equiv", 0x2261 },
        { "le", 0x2264 },
        { "ge", 0x2265 },
        { "sub", 0x2282 },
        { "sup", 0x2283 },
        { "nsub", 0x2284 },
        { "sube", 0x2286 },
        { "supe", 0x2287 },
        { "oplus", 0x2295 },
        { "otimes", 0x2297 },
        { "perp", 0x22A5 },
        { "sdot", 0x22C5 },
        { "lceil", 0x2308 },
        { "rceil", 0x2309 },
        { "lfloor", 0x230A },
        { "rfloor", 0x230B },
        { "lang", 0x2329 },
        { "rang", 0x232A },
        { "loz", 0x25CA },
        { "spades", 0x2660 },
        { "clubs", 0x2663 },
        { "hearts", 0x2665 },
        { "diams", 0x2666 },
    };
}
