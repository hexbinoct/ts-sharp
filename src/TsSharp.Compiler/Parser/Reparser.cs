// Ported from TypeScript v7.1.2: tsc/internal/parser/reparser.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Scanning;
using static TsSharp.Ast.AstUtil;

namespace TsSharp.Parsing;

public sealed partial class Parser
{
    internal void finishReparsedNode(Node node, Node locationNode)
    {
        node.Flags = contextFlags | NodeFlags.Reparsed;
        node.Loc = locationNode.Loc;
        overrideParentInImmediateChildren(node);
    }

    internal void finishMutatedNode(Node node)
    {
        overrideParentInImmediateChildren(node);
        // Wrapping an assignment's right side can make it a CommonJS export assignment.
        checkCommonJSModuleIndicator(node);
    }

    /// <summary>
    /// Deep-clone the given node and add the clone to the reparsed clone list. The list is used by ast.GetReparsedNodeForNode
    /// to locate reparsed clones of JSDoc nodes. Since the binder attaches symbols to reparsed nodes and not to JSDoc nodes, we
    /// need the mapping when obtaining symbols and types from JSDoc nodes.
    /// </summary>
    internal Node addDeepCloneReparse(Node node)
    {
        var clone = factory.DeepCloneReparse(node);
        if (clone != null)
        {
            reparsedClones.Add(clone);
        }
        return clone;
    }

    internal Node addTransformedReparse(Node newNode, Node old)
    {
        finishReparsedNode(newNode, old);
        newNode.Flags |= NodeFlags.ReparserTransformedLiteral;
        reparsedClones.Add(newNode);
        return newNode;
    }

    internal Node checkNonIdentifierName(Node name)
    {
        // Handles the case of anonymous functions
        if (name == null)
        {
            return null;
        }
        if (IsIdentifier(name) && !ScannerUtil.IsValidIdentifier(name.AsIdentifier().Text))
        {
            var errLoc = name.Loc;
            if (errLoc.Len == 0)
            { // missing name, emit error on the character before the missing name node
                errLoc = CoreUtil.NewTextRange(name.Loc.Pos - 1, name.Loc.Pos);
            }
            parseErrorAtRange(errLoc, Diagnostics.Identifier_expected);
        }
        return name;
    }

    /// <summary>
    /// Hosted tags find a host and add their children to the correct location under the host.
    /// Unhosted tags add synthetic nodes to the reparse list.
    /// </summary>
    internal void reparseTags(Node parent, Node[] jsDoc)
    {
        foreach (var j in jsDoc)
        {
            var isLast = j == jsDoc[^1];
            var tags = j.AsJSDoc().Tags;
            if (tags == null)
            {
                continue;
            }
            foreach (var tag in tags.Nodes)
            {
                reparseUnhosted(tag, parent, j);
                if (isLast)
                {
                    reparseHosted(tag, parent, j);
                }
            }
        }
    }

    private void addToReparseList(Node node)
    {
        // Go: p.reparseList = append(p.reparseList, node) (append to a nil slice allocates).
        (reparseList ??= new List<Node>()).Add(node);
    }

    internal void reparseUnhosted(Node tag, Node parent, Node jsDoc)
    {
        switch (tag.Kind)
        {
            case Kind.JSDocTypedefTag:
            {
                var typeExpression = tag.TypeExpression();
                if (typeExpression == null)
                {
                    break;
                }
                var fullName = tag.Name();
                var isNamespace = fullName != null && IsModuleDeclaration(fullName);
                ModifierList modifiers = null;
                if (isNamespace)
                {
                    modifiers = createExportModifier(tag);
                }
                var typeAlias = factory.NewJSTypeAliasDeclaration(modifiers, addDeepCloneReparse(checkNonIdentifierName(getInnermostNameOfJSDocNamespace(fullName))), null, null);
                typeAlias.AsTypeAliasDeclaration().TypeParameters = gatherTypeParameters(jsDoc, true /*typedefOrCallback*/);
                Node t;
                switch (typeExpression.Kind)
                {
                    case Kind.JSDocTypeExpression:
                        t = addDeepCloneReparse(typeExpression.Type());
                        break;
                    case Kind.JSDocTypeLiteral:
                        t = reparseJSDocTypeLiteral(typeExpression);
                        break;
                    default:
                        throw new InvalidOperationException("typedef tag type expression should be a name reference or a type expression" + typeExpression.Kind.String());
                }
                typeAlias.AsTypeAliasDeclaration().Type = t;
                finishReparsedNode(typeAlias, tag);
                jsdocInfos.Add(new JSDocInfo { parent = typeAlias, jsDocs = [jsDoc] });
                typeAlias.Flags |= NodeFlags.HasJSDoc;
                var result = wrapInJSDocNamespace(fullName, typeAlias, false /*nested*/);
                addToReparseList(result);
                break;
            }
            case Kind.JSDocCallbackTag:
            {
                var typeExpression = tag.TypeExpression();
                if (typeExpression == null)
                {
                    break;
                }
                var fullName = tag.Name();
                var isNamespace = fullName != null && IsModuleDeclaration(fullName);
                ModifierList modifiers = null;
                if (isNamespace)
                {
                    modifiers = createExportModifier(tag);
                }
                var functionType = reparseJSDocSignature(typeExpression, tag, jsDoc, tag, null);
                var typeAlias = factory.NewJSTypeAliasDeclaration(modifiers, addDeepCloneReparse(getInnermostNameOfJSDocNamespace(fullName)), null, functionType);
                typeAlias.AsTypeAliasDeclaration().TypeParameters = gatherTypeParameters(jsDoc, true /*typedefOrCallback*/);
                finishReparsedNode(typeAlias, tag);
                jsdocInfos.Add(new JSDocInfo { parent = typeAlias, jsDocs = [jsDoc] });
                typeAlias.Flags |= NodeFlags.HasJSDoc;
                var result = wrapInJSDocNamespace(fullName, typeAlias, false /*nested*/);
                addToReparseList(result);
                break;
            }
            case Kind.JSDocImportTag:
            {
                var importTag = tag.AsJSDocImportTag();
                if (importTag.ImportClause == null)
                {
                    break;
                }
                var importClause = addDeepCloneReparse(importTag.ImportClause);
                importClause.AsImportClause().PhaseModifier = Kind.TypeKeyword;
                var importDeclaration = factory.NewJSImportDeclaration(
                    factory.DeepCloneReparseModifiers(importTag.Modifiers()),
                    importClause,
                    addDeepCloneReparse(importTag.ModuleSpecifier),
                    addDeepCloneReparse(importTag.Attributes));
                finishReparsedNode(importDeclaration, tag);
                addToReparseList(importDeclaration);
                break;
            }
            case Kind.JSDocOverloadTag:
                // Create overload signatures only for function, method, and constructor declarations outside object literals
                if ((IsFunctionDeclaration(parent) || IsMethodDeclaration(parent) || IsConstructorDeclaration(parent)) && (parsingContexts & (1 << (int)ParsingContext.ObjectLiteralMembers)) == 0)
                {
                    addToReparseList(reparseJSDocSignature(tag.AsJSDocOverloadTag().TypeExpression, parent, jsDoc, tag, parent.Modifiers()));
                }
                break;
        }
    }

    internal Node reparseJSDocSignature(Node jsSignature, Node fun, Node jsDoc, Node tag, ModifierList modifiers)
    {
        Node signature;
        var clonedModifiers = factory.DeepCloneReparseModifiers(modifiers);
        switch (fun.Kind)
        {
            case Kind.FunctionDeclaration:
                signature = factory.NewFunctionDeclaration(clonedModifiers, null, factory.DeepCloneReparse(checkNonIdentifierName(fun.Name())), null, null, null, null, null);
                break;
            case Kind.MethodDeclaration:
                signature = factory.NewMethodDeclaration(clonedModifiers, null, factory.DeepCloneReparse(checkNonIdentifierName(fun.Name())), null, null, null, null, null, null);
                break;
            case Kind.Constructor:
                signature = factory.NewConstructorDeclaration(clonedModifiers, null, null, null, null, null);
                break;
            case Kind.JSDocCallbackTag:
                signature = factory.NewFunctionTypeNode(null, null, factory.NewKeywordTypeNode(Kind.AnyKeyword));
                break;
            default:
                throw new InvalidOperationException("Unexpected kind " + fun.Kind.String());
        }

        if (tag.Kind != Kind.JSDocCallbackTag)
        {
            signature.FunctionLikeData().TypeParameters = gatherTypeParameters(jsDoc, false /*typedefOrCallback*/);
        }
        var parameters = rentNodeList();
        var jsParameters = jsSignature.AsJSDocSignature().Parameters.Nodes;
        for (var pi = 0; pi < jsParameters.Length; pi++)
        {
            var param = jsParameters[pi];
            Node parameter = null;
            if (param.Kind == Kind.JSDocThisTag)
            {
                var thisTag = param.AsJSDocThisTag();
                var thisIdent = factory.NewIdentifier("this");
                thisIdent.Loc = thisTag.Loc;
                thisIdent.Flags = contextFlags | NodeFlags.Reparsed;
                parameter = factory.NewParameterDeclaration(null, null, thisIdent, null, null, null);
                if (thisTag.TypeExpression != null)
                {
                    parameter.AsParameterDeclaration().Type = addDeepCloneReparse(thisTag.TypeExpression.Type());
                }
            }
            else if (param.Kind == Kind.JSDocParameterTag || param.Kind == Kind.JSDocPropertyTag)
            {
                var jsparam = param.AsJSDocParameterOrPropertyTag();
                // Skip sub-property parameters (e.g., @param x.y) - these have QualifiedNames
                // and describe properties of a parent parameter, not standalone parameters.
                if (IsQualifiedName(jsparam.Name()))
                {
                    continue;
                }
                Node dotDotDotToken = null;
                Node paramType = null;

                if (jsparam.TypeExpression != null)
                {
                    if (jsparam.TypeExpression.Type().Kind == Kind.JSDocVariadicType)
                    {
                        dotDotDotToken = factory.NewToken(Kind.DotDotDotToken);
                        dotDotDotToken.Loc = jsparam.Loc;
                        dotDotDotToken.Flags = contextFlags | NodeFlags.Reparsed;

                        var variadicType = jsparam.TypeExpression.Type().AsJSDocVariadicType();
                        paramType = reparseJSDocTypeLiteral(variadicType.Type);
                    }
                    else
                    {
                        paramType = reparseJSDocTypeLiteral(jsparam.TypeExpression.Type());
                    }
                }
                var name = jsparam.Name();
                if (IsIdentifier(name) && !ScannerUtil.IsValidIdentifier(name.AsIdentifier().Text))
                {
                    // drop invalid chars for _, if empty, write _0, etc., so we have a valid param name to emit later
                    var result = new StringBuilder();
                    var text = name.AsIdentifier().Text;
                    for (var i = 0; i < text.Length;)
                    {
                        // Go: for i, ch := range text (code points; i is the offset, so i == 0 is the first one).
                        var ch = CharUtil.CodePointAt(text, i, out var size);
                        if (i == 0)
                        {
                            if (!ScannerUtil.IsIdentifierStart(ch))
                            {
                                result.Append('_');
                            }
                            else
                            {
                                result.Append(text, i, size);
                            }
                            i += size;
                            continue;
                        }
                        else if (!ScannerUtil.IsIdentifierPart(ch))
                        {
                            result.Append('_');
                        }
                        else
                        {
                            result.Append(text, i, size);
                        }
                        i += size;
                    }
                    if (result.Length == 0)
                    {
                        result.Append('_');
                        result.Append(pi.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    name = addTransformedReparse(factory.NewIdentifier(result.ToString()), name);
                }
                else
                {
                    name = addDeepCloneReparse(name);
                }
                parameter = factory.NewParameterDeclaration(null, dotDotDotToken, name, makeQuestionIfOptional(jsparam), paramType, null);
            }
            finishReparsedNode(parameter, param);
            parameters.Add(parameter);
            reparseJSDocComment(parameter, param);
        }
        signature.FunctionLikeData().Parameters = newNodeList(jsSignature.AsJSDocSignature().Parameters.Loc, toArrayAndReturn(parameters));

        var returnTag = jsSignature.AsJSDocSignature().Type;
        if (returnTag != null && returnTag.TypeExpression() != null)
        {
            signature.FunctionLikeData().Type = addDeepCloneReparse(returnTag.TypeExpression().Type());
        }
        var loc = jsSignature;
        if (tag.Kind == Kind.JSDocOverloadTag)
        {
            loc = tag.TagName();
        }
        finishReparsedNode(signature, loc);
        return signature;
    }

    internal Node reparseJSDocTypeLiteral(Node t)
    {
        if (t == null)
        {
            return null;
        }
        if (t.Kind == Kind.JSDocTypeLiteral)
        {
            var jstypeliteral = t.AsJSDocTypeLiteral();
            var isArrayType = jstypeliteral.IsArrayType;
            var properties = rentNodeList();
            if (jstypeliteral.JSDocPropertyTags != null)
            {
                foreach (var prop in jstypeliteral.JSDocPropertyTags)
                {
                    if (prop.Kind != Kind.JSDocPropertyTag && prop.Kind != Kind.JSDocParameterTag)
                    {
                        continue;
                    }
                    var jsprop = prop.AsJSDocParameterOrPropertyTag();
                    var name = prop.Name();
                    if (name.Kind == Kind.QualifiedName)
                    {
                        name = name.AsQualifiedName().Right;
                    }
                    if (IsIdentifier(name) && !ScannerUtil.IsValidIdentifier(name.AsIdentifier().Text))
                    {
                        name = addTransformedReparse(factory.NewStringLiteral(name.AsIdentifier().Text, TokenFlags.None), name);
                    }
                    else
                    {
                        name = addDeepCloneReparse(name);
                    }
                    var property = factory.NewPropertySignatureDeclaration(null, name, makeQuestionIfOptional(jsprop), null, null);
                    if (jsprop.TypeExpression != null)
                    {
                        property.AsPropertySignatureDeclaration().Type = reparseJSDocTypeLiteral(jsprop.TypeExpression.Type());
                    }
                    finishReparsedNode(property, prop);
                    properties.Add(property);
                    reparseJSDocComment(property, prop);
                }
            }
            t = factory.NewTypeLiteralNode(newNodeList(jstypeliteral.Loc, toArrayAndReturn(properties)));
            if (isArrayType)
            {
                finishReparsedNode(t, jstypeliteral);
                t = factory.NewArrayTypeNode(t);
            }
            finishReparsedNode(t, jstypeliteral);
            return t;
        }
        return addDeepCloneReparse(t);
    }

    internal void reparseJSDocComment(Node node, Node tag)
    {
        var comment = tag.CommentList();
        if (comment != null)
        {
            var nodes = comment.Nodes;
            var cloned = nodes.Length == 0 ? [] : new Node[nodes.Length];
            for (var i = 0; i < nodes.Length; i++)
            {
                cloned[i] = factory.DeepCloneReparse(nodes[i]);
            }
            var newComment = factory.NewNodeList(cloned);
            newComment.Loc = comment.Loc;
            var propJSDoc = factory.NewJSDoc(newComment, null);
            finishReparsedNode(propJSDoc, tag);
            propJSDoc.Parent = node;
            jsdocInfos.Add(new JSDocInfo { parent = node, jsDocs = [propJSDoc] });
            node.Flags |= NodeFlags.HasJSDoc;
        }
    }

    internal NodeList gatherTypeParameters(Node j, bool typedefOrCallback)
    {
        List<Node> typeParameters = null;
        var pos = -1;
        var endPos = -1;
        var firstTemplate = true;
        foreach (var tag in j.AsJSDoc().Tags.Nodes)
        {
            // When a JSDoc comment contains an `@typedef` or `@callback` tag, `@template` type parameter
            // declarations apply to the type being defined.
            if (!typedefOrCallback && (IsJSDocTypedefTag(tag) || IsJSDocCallbackTag(tag)))
            {
                if (typeParameters != null)
                {
                    returnNodeList(typeParameters);
                }
                return null;
            }
            if (!IsJSDocTemplateTag(tag))
            {
                continue;
            }
            if (firstTemplate)
            {
                pos = tag.Pos();
                firstTemplate = false;
            }
            endPos = tag.End();
            var constraint = tag.AsJSDocTemplateTag().Constraint;
            var firstTypeParameter = true;
            foreach (var tp in tag.TypeParameters())
            {
                Node reparse;
                if (constraint != null && firstTypeParameter)
                {
                    reparse = factory.NewTypeParameterDeclaration(
                        factory.DeepCloneReparseModifiers(tp.Modifiers()),
                        addDeepCloneReparse(checkNonIdentifierName(tp.Name())),
                        addDeepCloneReparse(constraint.Type()),
                        null, // expression
                        addDeepCloneReparse(tp.AsTypeParameterDeclaration().DefaultType));
                    finishReparsedNode(reparse, tp);
                }
                else
                {
                    reparse = addDeepCloneReparse(tp);
                }
                typeParameters ??= rentNodeList();
                typeParameters.Add(reparse);
                firstTypeParameter = false;
            }
        }
        if (typeParameters == null || typeParameters.Count == 0)
        {
            if (typeParameters != null)
            {
                returnNodeList(typeParameters);
            }
            return null;
        }
        else
        {
            return newNodeList(CoreUtil.NewTextRange(pos, endPos), toArrayAndReturn(typeParameters));
        }
    }

    internal void reparseHosted(Node tag, Node parent, Node jsDoc)
    {
        switch (tag.Kind)
        {
            case Kind.JSDocTypeTag:
            {
                switch (parent.Kind)
                {
                    case Kind.VariableStatement:
                        if (parent.AsVariableStatement().DeclarationList != null)
                        {
                            foreach (var declaration in parent.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes)
                            {
                                if (declaration.Type() == null && tag.TypeExpression() != null)
                                {
                                    declaration.AsMutable().SetType(addDeepCloneReparse(tag.TypeExpression().Type()));
                                    finishMutatedNode(declaration);
                                    return;
                                }
                            }
                        }
                        break;
                    case Kind.VariableDeclaration:
                    case Kind.ExportAssignment:
                    case Kind.PropertyDeclaration:
                    case Kind.PropertyAssignment:
                    case Kind.ShorthandPropertyAssignment:
                    case Kind.GetAccessor:
                        if (parent.Type() == null && tag.TypeExpression() != null)
                        {
                            parent.AsMutable().SetType(addDeepCloneReparse(tag.TypeExpression().Type()));
                            finishMutatedNode(parent);
                            return;
                        }
                        break;
                    case Kind.Parameter:
                        if (parent.Type() == null && tag.TypeExpression() != null)
                        {
                            parent.AsMutable().SetType(reparseJSDocTypeLiteral(tag.TypeExpression().Type()));
                            finishMutatedNode(parent);
                            return;
                        }
                        break;
                    case Kind.ExpressionStatement:
                        if (parent.Expression().Kind == Kind.BinaryExpression)
                        {
                            var bin = parent.Expression().AsBinaryExpression();
                            var kind = GetAssignmentDeclarationKind(bin);
                            if (kind != JSDeclarationKind.None && tag.TypeExpression() != null)
                            {
                                bin.AsMutable().SetType(addDeepCloneReparse(tag.TypeExpression().Type()));
                                finishMutatedNode(bin);
                                return;
                            }
                        }
                        break;
                    case Kind.ReturnStatement:
                    case Kind.ParenthesizedExpression:
                        if (parent.Expression() != null && tag.TypeExpression() != null)
                        {
                            parent.AsMutable().SetExpression(makeNewCast(
                                addDeepCloneReparse(tag.TypeExpression().Type()),
                                parent.Expression(),
                                true /*isAssertion*/));
                            finishMutatedNode(parent);
                            return;
                        }
                        break;
                }
                var fun = getFunctionLikeHost(parent);
                if (fun != null)
                {
                    var noTypedParams = true;
                    foreach (var param in fun.Parameters())
                    {
                        if (param.Type() != null)
                        {
                            noTypedParams = false;
                            break;
                        }
                    }
                    if (fun.TypeParameterList() == null && fun.Type() == null && noTypedParams && tag.TypeExpression() != null)
                    {
                        fun.FunctionLikeData().FullSignature = addDeepCloneReparse(tag.TypeExpression().Type());
                        finishMutatedNode(fun);
                    }
                }
                break;
            }
            case Kind.JSDocSatisfiesTag:
                switch (parent.Kind)
                {
                    case Kind.VariableStatement:
                        if (parent.AsVariableStatement().DeclarationList != null)
                        {
                            foreach (var declaration in parent.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes)
                            {
                                if (declaration.Initializer() != null && tag.TypeExpression() != null)
                                {
                                    declaration.AsMutable().SetInitializer(makeNewCast(
                                        addDeepCloneReparse(tag.TypeExpression().Type()),
                                        declaration.Initializer(),
                                        false /*isAssertion*/));
                                    finishMutatedNode(declaration);
                                    break;
                                }
                            }
                        }
                        break;
                    case Kind.VariableDeclaration:
                    case Kind.PropertyDeclaration:
                    case Kind.PropertyAssignment:
                        if (parent.Initializer() != null && tag.TypeExpression() != null)
                        {
                            parent.AsMutable().SetInitializer(makeNewCast(
                                addDeepCloneReparse(tag.TypeExpression().Type()),
                                parent.Initializer(),
                                false /*isAssertion*/));
                            finishMutatedNode(parent);
                        }
                        break;
                    case Kind.ShorthandPropertyAssignment:
                    {
                        var shorthand = parent.AsShorthandPropertyAssignment();
                        if (shorthand.ObjectAssignmentInitializer != null && tag.AsJSDocSatisfiesTag().TypeExpression != null)
                        {
                            shorthand.ObjectAssignmentInitializer = makeNewCast(
                                addDeepCloneReparse(tag.AsJSDocSatisfiesTag().TypeExpression.Type()),
                                shorthand.ObjectAssignmentInitializer,
                                false /*isAssertion*/);
                            finishMutatedNode(parent);
                        }
                        break;
                    }
                    case Kind.ReturnStatement:
                    case Kind.ParenthesizedExpression:
                    case Kind.ExportAssignment:
                        if (parent.Expression() != null && tag.TypeExpression() != null)
                        {
                            parent.AsMutable().SetExpression(makeNewCast(
                                addDeepCloneReparse(tag.TypeExpression().Type()),
                                parent.Expression(),
                                false /*isAssertion*/));
                            finishMutatedNode(parent);
                        }
                        break;
                    case Kind.ExpressionStatement:
                        if (parent.Expression().Kind == Kind.BinaryExpression)
                        {
                            var bin = parent.Expression().AsBinaryExpression();
                            var kind = GetAssignmentDeclarationKind(bin);
                            if (kind != JSDeclarationKind.None && tag.TypeExpression() != null)
                            {
                                bin.Right = makeNewCast(
                                    addDeepCloneReparse(tag.TypeExpression().Type()),
                                    bin.Right,
                                    false /*isAssertion*/);
                                finishMutatedNode(bin);
                            }
                        }
                        break;
                }
                break;
            case Kind.JSDocTemplateTag:
            {
                var fun = getFunctionLikeHost(parent);
                if (fun != null)
                {
                    if (fun.TypeParameters() == null && fun.FunctionLikeData().FullSignature == null)
                    {
                        fun.FunctionLikeData().TypeParameters = gatherTypeParameters(jsDoc, false /*typedefOrCallback*/);
                        finishMutatedNode(fun);
                    }
                }
                else if (parent.Kind == Kind.ClassDeclaration)
                {
                    var @class = parent.AsClassDeclaration();
                    if (@class.TypeParameters == null)
                    {
                        @class.TypeParameters = gatherTypeParameters(jsDoc, false /*typedefOrCallback*/);
                        finishMutatedNode(parent);
                    }
                }
                else if (parent.Kind == Kind.ClassExpression)
                {
                    var @class = parent.AsClassExpression();
                    if (@class.TypeParameters == null)
                    {
                        @class.TypeParameters = gatherTypeParameters(jsDoc, false /*typedefOrCallback*/);
                        finishMutatedNode(parent);
                    }
                }
                break;
            }
            case Kind.JSDocParameterTag:
            {
                var fun = getFunctionLikeHost(parent);
                if (fun != null && fun.FunctionLikeData().FullSignature == null)
                {
                    var parameterTag = tag.AsJSDocParameterOrPropertyTag();
                    var (param, ok) = findMatchingParameter(fun, parameterTag, jsDoc);
                    if (ok)
                    {
                        if (param.Type == null && parameterTag.TypeExpression != null)
                        {
                            param.AsParameterDeclaration().Type = reparseJSDocTypeLiteral(parameterTag.TypeExpression.Type());
                        }
                        if (param.QuestionToken == null)
                        {
                            var question = makeQuestionIfOptional(parameterTag);
                            if (question != null)
                            {
                                param.QuestionToken = question;
                            }
                        }
                        finishMutatedNode(param);
                    }
                }
                break;
            }
            case Kind.JSDocThisTag:
            {
                var fun = getFunctionLikeHost(parent);
                if (fun != null)
                {
                    var @params = fun.Parameters();
                    if (@params.Length == 0 || (@params[0].Name().Kind != Kind.ThisKeyword && !IsThisIdentifier(@params[0].Name())))
                    {
                        var thisParam = factory.NewParameterDeclaration(
                            null, /* decorators */
                            null, /* modifiers */
                            factory.NewIdentifier("this"),
                            null, /* questionToken */
                            null, /* type */
                            null /* initializer */);
                        if (tag.AsJSDocThisTag().TypeExpression != null)
                        {
                            thisParam.AsParameterDeclaration().Type = addDeepCloneReparse(tag.AsJSDocThisTag().TypeExpression.Type());
                        }
                        finishReparsedNode(thisParam, tag.TagName());

                        var newParams = new Node[@params.Length + 1];
                        newParams[0] = thisParam;
                        for (var i = 0; i < @params.Length; i++)
                        {
                            newParams[i + 1] = @params[i];
                        }

                        fun.FunctionLikeData().Parameters = newNodeList(fun.ParameterList().Loc, newParams);
                        finishMutatedNode(fun);
                    }
                }
                break;
            }
            case Kind.JSDocReturnTag:
            {
                var fun = getFunctionLikeHost(parent);
                if (fun != null && fun.FunctionLikeData().FullSignature == null)
                {
                    if (fun.Type() == null && tag.TypeExpression() != null)
                    {
                        fun.FunctionLikeData().Type = addDeepCloneReparse(tag.TypeExpression().Type());
                        finishMutatedNode(fun);
                    }
                }
                break;
            }
            case Kind.JSDocReadonlyTag:
            case Kind.JSDocPrivateTag:
            case Kind.JSDocPublicTag:
            case Kind.JSDocProtectedTag:
            case Kind.JSDocOverrideTag:
                if (parent.Kind == Kind.ExpressionStatement)
                {
                    parent = parent.Expression();
                }
                switch (parent.Kind)
                {
                    case Kind.MethodDeclaration:
                    case Kind.GetAccessor:
                    case Kind.SetAccessor:
                        // In object literals these aren't class-like members, so JSDoc modifiers like @override
                        // or @readonly aren't real modifiers there; reparsing them produces spurious grammar errors (#4437).
                        if ((parsingContexts & (1 << (int)ParsingContext.ObjectLiteralMembers)) != 0)
                        {
                            return;
                        }
                        goto case Kind.PropertyDeclaration;
                    case Kind.PropertyDeclaration:
                    case Kind.Constructor:
                    case Kind.BinaryExpression:
                    {
                        var keyword = Kind.Unknown;
                        switch (tag.Kind)
                        {
                            case Kind.JSDocReadonlyTag:
                                keyword = Kind.ReadonlyKeyword;
                                break;
                            case Kind.JSDocPrivateTag:
                                keyword = Kind.PrivateKeyword;
                                break;
                            case Kind.JSDocPublicTag:
                                keyword = Kind.PublicKeyword;
                                break;
                            case Kind.JSDocProtectedTag:
                                keyword = Kind.ProtectedKeyword;
                                break;
                            case Kind.JSDocOverrideTag:
                                keyword = Kind.OverrideKeyword;
                                break;
                        }
                        var modifier = factory.NewModifier(keyword);
                        modifier.Loc = tag.Loc;
                        modifier.Flags = contextFlags | NodeFlags.Reparsed;
                        Node[] nodes;
                        TextRange loc;
                        if (parent.Modifiers() == null)
                        {
                            nodes = [modifier];
                            loc = tag.Loc;
                        }
                        else
                        {
                            // Go: append(parent.ModifierNodes(), modifier) (may share the backing array; the old
                            // list is replaced below, so a fresh array is equivalent).
                            var old = parent.ModifierNodes();
                            nodes = new Node[old.Length + 1];
                            old.CopyTo(nodes, 0);
                            nodes[old.Length] = modifier;
                            loc = parent.Modifiers().Loc;
                        }
                        parent.AsMutable().SetModifiers(newModifierList(loc, nodes));
                        finishMutatedNode(parent);
                        break;
                    }
                }
                break;
            case Kind.JSDocImplementsTag:
            {
                var @class = getClassLikeData(parent);
                if (@class != null)
                {
                    var implementsTag = tag.AsJSDocImplementsTag();

                    if (@class.HeritageClauses != null)
                    {
                        Node implementsClause = null;
                        foreach (var node in @class.HeritageClauses.Nodes)
                        {
                            if (node.AsHeritageClause().Token == Kind.ImplementsKeyword)
                            {
                                implementsClause = node;
                                break;
                            }
                        }
                        if (implementsClause != null)
                        {
                            var types = implementsClause.AsHeritageClause().Types;
                            types.Nodes = appendNode(types.Nodes, addDeepCloneReparse(implementsTag.ClassName));
                            finishMutatedNode(implementsClause);
                            return;
                        }
                    }
                    var typesList = newNodeList(implementsTag.ClassName.Loc, [addDeepCloneReparse(implementsTag.ClassName)]);

                    var heritageClause = factory.NewHeritageClause(Kind.ImplementsKeyword, typesList);
                    finishReparsedNode(heritageClause, implementsTag.ClassName);

                    if (@class.HeritageClauses == null)
                    {
                        var heritageClauses = newNodeList(implementsTag.ClassName.Loc, [heritageClause]);
                        @class.HeritageClauses = heritageClauses;
                    }
                    else
                    {
                        @class.HeritageClauses.Nodes = appendNode(@class.HeritageClauses.Nodes, heritageClause);
                    }
                    finishMutatedNode(parent);
                }
                break;
            }
            case Kind.JSDocAugmentsTag:
            {
                var @class = getClassLikeData(parent);
                if (@class != null && @class.HeritageClauses != null)
                {
                    Node extendsClause = null;
                    foreach (var node in @class.HeritageClauses.Nodes)
                    {
                        if (node.AsHeritageClause().Token == Kind.ExtendsKeyword)
                        {
                            extendsClause = node;
                            break;
                        }
                    }
                    if (extendsClause != null && extendsClause.AsHeritageClause().Types.Nodes.Length == 1)
                    {
                        var target = extendsClause.AsHeritageClause().Types.Nodes[0].AsExpressionWithTypeArguments();
                        var source = tag.ClassName().AsTypeReferenceNode();
                        if (target.TypeArguments == null && source.TypeArguments != null && target.Expression.Kind != Kind.NullKeyword && (!IsEntityNameExpression(target.Expression) || isSameEntityName(target.Expression, source.TypeName)))
                        {
                            setReparsedTypeArguments(target, source.TypeArguments);
                        }
                    }
                }
                break;
            }
        }
    }

    /// <summary>Go: <c>append(nodes, node)</c> on a node list's backing slice.</summary>
    private static Node[] appendNode(Node[] nodes, Node node)
    {
        var result = new Node[nodes.Length + 1];
        nodes.CopyTo(result, 0);
        result[nodes.Length] = node;
        return result;
    }

    /// <summary>
    /// isSameEntityName reports whether an entity name expression, such as a.b,
    /// spells the same name as an entity name.
    /// </summary>
    internal static bool isSameEntityName(Node expression, Node name)
    {
        if (IsIdentifier(expression) && IsIdentifier(name))
        {
            return expression.Text() == name.Text();
        }
        if (IsPropertyAccessExpression(expression) && IsQualifiedName(name))
        {
            return expression.Name().Text() == name.AsQualifiedName().Right.Text() &&
                isSameEntityName(expression.Expression(), name.AsQualifiedName().Left);
        }
        return false;
    }

    internal void setReparsedTypeArguments(ExpressionWithTypeArguments target, NodeList source)
    {
        var typeArguments = new Node[source.Nodes.Length];
        for (var i = 0; i < source.Nodes.Length; i++)
        {
            typeArguments[i] = addDeepCloneReparse(source.Nodes[i]);
        }
        target.TypeArguments = newNodeList(source.Loc, typeArguments);
        finishMutatedNode(target);
    }

    internal Node makeQuestionIfOptional(JSDocParameterOrPropertyTag parameter)
    {
        Node questionToken = null;
        if (parameter.IsBracketed || parameter.TypeExpression != null && parameter.TypeExpression.Type().Kind == Kind.JSDocOptionalType)
        {
            questionToken = factory.NewToken(Kind.QuestionToken);
            questionToken.Loc = parameter.Loc;
            questionToken.Flags = contextFlags | NodeFlags.Reparsed;
        }
        return questionToken;
    }

    internal static (ParameterDeclaration value, bool ok) findMatchingParameter(Node fun, JSDocParameterOrPropertyTag parameterTag, Node jsDoc)
    {
        var tagIndex = -1;
        var paramCount = -1;
        foreach (var tag in jsDoc.AsJSDoc().Tags.Nodes)
        {
            if (tag.Kind == Kind.JSDocParameterTag)
            {
                paramCount++;
                if (tag.AsJSDocParameterOrPropertyTag() == parameterTag)
                {
                    tagIndex = paramCount;
                    break;
                }
            }
        }
        var parameters = fun.Parameters();
        for (var parameterIndex = 0; parameterIndex < parameters.Length; parameterIndex++)
        {
            var parameter = parameters[parameterIndex];
            if (parameter.Name().Kind == Kind.Identifier)
            {
                if (parameterTag.Name().Kind == Kind.Identifier &&
                    ((parameter.Name().Text() == parameterTag.Name().Text()) || (parameterIndex == tagIndex && parameterTag.Name().Text().Length == 0)))
                {
                    return (parameter.AsParameterDeclaration(), true);
                }
            }
            else if (parameterIndex == tagIndex)
            {
                return (parameter.AsParameterDeclaration(), true);
            }
        }
        return (null, false);
    }

    internal static Node skipSatisfiesExpressions(Node node)
    {
        while (node != null && node.Kind == Kind.SatisfiesExpression)
        {
            node = node.Expression();
        }
        return node;
    }

    internal static Node getFunctionLikeHost(Node host)
    {
        var fun = host;
        switch (host.Kind)
        {
            case Kind.VariableStatement:
            {
                var nodes = host.AsVariableStatement().DeclarationList.AsVariableDeclarationList().Declarations.Nodes;
                if (nodes.Length != 0)
                {
                    fun = nodes[0].Initializer();
                }
                break;
            }
            case Kind.PropertyAssignment:
            case Kind.PropertyDeclaration:
                fun = host.Initializer();
                break;
            case Kind.ExportAssignment:
            case Kind.ReturnStatement:
                fun = host.Expression();
                break;
            case Kind.ExpressionStatement:
                fun = GetRightMostAssignedExpression(host.Expression());
                break;
        }
        fun = skipSatisfiesExpressions(fun);
        if (IsFunctionLike(fun))
        {
            return fun;
        }
        return null;
    }

    internal Node makeNewCast(Node t, Node e, bool isAssertion)
    {
        Node assert;
        if (isAssertion)
        {
            assert = factory.NewAsExpression(e, t);
        }
        else
        {
            assert = factory.NewSatisfiesExpression(e, t);
        }
        finishNodeWithEnd(assert, e.Pos(), e.End());
        return assert;
    }

    internal static ClassLikeBase getClassLikeData(Node parent)
    {
        ClassLikeBase @class = null;
        switch (parent.Kind)
        {
            case Kind.ClassDeclaration:
                @class = parent.AsClassDeclaration().ClassLikeData();
                break;
            case Kind.ClassExpression:
                @class = parent.AsClassExpression().ClassLikeData();
                break;
        }
        return @class;
    }

    internal ModifierList createExportModifier(Node locationNode)
    {
        var exportModifier = factory.NewModifier(Kind.ExportKeyword);
        exportModifier.Loc = locationNode.Loc;
        exportModifier.Flags = contextFlags | NodeFlags.Reparsed;
        return newModifierList(locationNode.Loc, [exportModifier]);
    }

    /// <summary>
    /// getInnermostNameOfJSDocNamespace returns the innermost identifier from a
    /// JSDoc namespace chain (ModuleDeclaration). For a simple identifier, it returns
    /// the identifier itself. For "A.B.C", it returns the identifier "C".
    /// </summary>
    internal Node getInnermostNameOfJSDocNamespace(Node fullName)
    {
        if (fullName == null)
        {
            return null;
        }
        while (fullName.Kind == Kind.ModuleDeclaration)
        {
            var body = fullName.AsModuleDeclaration().Body;
            if (body == null)
            {
                return fullName.Name();
            }
            fullName = body;
        }
        return fullName;
    }

    /// <summary>
    /// wrapInJSDocNamespace wraps a statement (typically a type alias) in namespace
    /// declarations corresponding to a JSDoc dotted name. For example, given name
    /// "A.B.C" and a type alias for C, this produces:
    ///
    ///     namespace A { namespace B { type C = ... } }
    ///
    /// If the name is a simple identifier (not a ModuleDeclaration), it returns the
    /// statement as-is.
    /// </summary>
    internal Node wrapInJSDocNamespace(Node fullName, Node statement, bool nested)
    {
        if (fullName == null || !IsModuleDeclaration(fullName))
        {
            return statement;
        }
        // Recursively wrap from outermost to innermost. Inner namespaces always get an export modifier
        // so members are accessible via dotted access from outside. The outermost namespace is treated as
        // exported only in module files via IsImplicitlyExportedJSDocDeclaration (in the binder), so it
        // does not get an explicit export modifier here.
        var wrapped = wrapInJSDocNamespace(fullName.Body(), statement, true /*nested*/);
        var block = factory.NewModuleBlock(newNodeList(fullName.Loc, [wrapped]));
        finishReparsedNode(block, fullName);
        ModifierList modifiers = null;
        if (nested)
        {
            modifiers = createExportModifier(fullName);
        }
        var result = factory.NewModuleDeclaration(modifiers, Kind.NamespaceKeyword, addDeepCloneReparse(fullName.Name()), null, block);
        finishReparsedNode(result, fullName);
        reparsedClones.Add(result);
        return result;
    }
}
