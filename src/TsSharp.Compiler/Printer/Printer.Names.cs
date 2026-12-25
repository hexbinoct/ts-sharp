// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (literals, pseudo-literals, snippets, names, signature
// elements, type members)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Ast;
using TsSharp.Core;
using static TsSharp.Printing.EmitFlags;
using static TsSharp.Printing.ListFormat;
using static TsSharp.Printing.tokenEmitFlags;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    //
    // Literals
    //

    /// <summary>
    /// Emits literals of the following kinds: NumericLiteral, BigIntLiteral, StringLiteral, NoSubstitutionTemplateLiteral,
    /// RegularExpressionLiteral, TemplateHead, TemplateMiddle, TemplateTail.
    /// </summary>
    internal void emitLiteral(Node node, getLiteralTextFlags flags)
    {
        // Add NeverAsciiEscape flag if the printer option is set
        if (Options.NeverAsciiEscape)
        {
            flags |= getLiteralTextFlags.NeverAsciiEscape;
        }
        if (Options.TerminateUnterminatedLiterals)
        {
            flags |= getLiteralTextFlags.TerminateUnterminatedLiterals;
        }

        var text = getLiteralTextOfNode(node, null /*sourceFile*/, flags);

        // !!! Printer option to control source map emit, which causes us to use a different write method on the
        // emit text writer.

        // Quick info expects all literals to be called with writeStringLiteral, as there's no specific type for
        // numberLiterals
        writer.WriteStringLiteral(text);
    }

    internal void emitNumericLiteral(Node node)
    {
        var state = enterNode(node);
        emitLiteral(node, getLiteralTextFlags.None);
        exitNode(node, state);
    }

    internal void emitBigIntLiteral(Node node)
    {
        var state = enterNode(node);
        emitLiteral(node, getLiteralTextFlags.None); // TODO: Preserve numeric literal separators after Strada migration
        exitNode(node, state);
    }

    internal void emitStringLiteral(Node node)
    {
        var state = enterNode(node);
        emitLiteral(node, getLiteralTextFlags.None);
        exitNode(node, state);
    }

    internal void emitNoSubstitutionTemplateLiteral(Node node)
    {
        var state = enterNode(node);
        emitLiteral(node, getLiteralTextFlags.None);
        exitNode(node, state);
    }

    internal void emitRegularExpressionLiteral(Node node)
    {
        var state = enterNode(node);
        emitLiteral(node, getLiteralTextFlags.None);
        exitNode(node, state);
    }

    //
    // Pseudo-literals
    //

    internal void emitTemplateHead(Node node)
    {
        var state = enterNode(node);
        emitLiteral(node, getLiteralTextFlags.None);
        exitNode(node, state);
    }

    internal void emitTemplateMiddle(Node node)
    {
        var state = enterNode(node);
        emitLiteral(node, getLiteralTextFlags.None);
        exitNode(node, state);
    }

    internal void emitTemplateTail(Node node)
    {
        var state = enterNode(node);
        emitLiteral(node, getLiteralTextFlags.None);
        exitNode(node, state);
    }

    internal void emitTemplateMiddleTail(Node node)
    {
        switch (node.Kind)
        {
            case Kind.TemplateMiddle:
                emitTemplateMiddle(node);
                break;
            case Kind.TemplateTail:
                emitTemplateTail(node);
                break;
        }
    }

    //
    // Snippet Elements
    //

    internal void emitSnippetNode(Node node, SnippetElement snippetElement)
    {
        switch (snippetElement.Kind)
        {
            case SnippetKind.TabStop:
                emitTabStop(node, snippetElement);
                break;
            default:
                throw new InvalidOperationException("Unhandled snippet element kind: " + (int)snippetElement.Kind);
        }
    }

    internal void emitTabStop(Node node, SnippetElement snippetElement)
    {
        Debug.Assert(node.Kind == Kind.EmptyStatement, "Snippet tab stops can only be emitted on empty statements");
        writer.RawWrite("$" + snippetElement.Order.ToString(CultureInfo.InvariantCulture));
    }

    //
    // Names
    //

    internal void emitIdentifierText(Node node)
    {
#if DEBUG // PERF: the way up to the source file is long.
        var f = AstUtil.GetSourceFileOfNode(node);
        Debug.Assert(f == null || currentSourceFile == null || f.FileName() == currentSourceFile.FileName());
#endif
        var text = getTextOfNode(node, false /*includeTrivia*/);

        if (IdToSymbol != null && IdToSymbol.TryGetValue(node, out var symbol))
        {
            writeSymbol(text, symbol);
        }
        else
        {
            write(text);
        }
        emitDisplayTypeArguments(node, emitContext.DisplayTypeArguments(node));
    }

    internal void emitIdentifierName(Node node)
    {
        var state = enterNode(node);
        emitIdentifierText(node);
        exitNode(node, state);
    }

    internal void emitIdentifierNameNode(Node node)
    {
        if (node == null)
        {
            return;
        }
        emitIdentifierName(node);
    }

    internal Node getUniqueHelperName(string name)
    {
        uniqueHelperNames.TryGetValue(name, out var helperName);
        if (helperName == null)
        {
            var newHelperName = emitContext.Factory.NewUniqueNameEx(name, new AutoGenerateOptions { Flags = GeneratedIdentifierFlags.FileLevel | GeneratedIdentifierFlags.Optimistic });
            generateName(newHelperName);
            uniqueHelperNames[name] = newHelperName;
            return newHelperName;
        }
        return helperName.Clone(emitContext.Factory);
    }

    internal void emitIdentifierReference(Node node)
    {
        if ((externalHelpersModuleName != null || uniqueHelperNames != null) &&
            (emitContext.EmitFlags(node) & EFHelperName) != 0)
        {
            if (externalHelpersModuleName != null)
            {
                // Substitute `__helper` with `tslib_1.__helper`
                var helper = emitContext.Factory.NewPropertyAccessExpression(
                    externalHelpersModuleName.Clone(emitContext.Factory),
                    null, /*questionDotToken*/
                    node.Clone(emitContext.Factory),
                    NodeFlags.None);
                emitContext.AssignCommentAndSourceMapRanges(helper, node);
                emitPropertyAccessExpression(helper);
                return;
            }
            if (uniqueHelperNames != null)
            {
                // Substitute `__helper` with `__helper_1` if there is a conflict in an ES module.
                var helperName = getUniqueHelperName(node.AsIdentifier().Text);
                emitContext.AssignCommentAndSourceMapRanges(helperName, node);
                node = helperName;
            }
        }

        var state = enterNode(node);
        emitIdentifierText(node);
        exitNode(node, state);
    }

    internal void emitBindingIdentifier(Node node)
    {
        if (uniqueHelperNames != null &&
            (emitContext.EmitFlags(node) & EFHelperName) != 0)
        {
            // Substitute `__helper` with `__helper_1` if there is a conflict in an ES module.
            var helperName = getUniqueHelperName(node.AsIdentifier().Text);
            emitContext.AssignCommentAndSourceMapRanges(helperName, node);
            node = helperName;
        }

        var state = enterNode(node);
        emitIdentifierText(node);
        exitNode(node, state);
    }

    internal void emitLabelIdentifier(Node node)
    {
        var state = enterNode(node);
        emitIdentifierText(node);
        exitNode(node, state);
    }

    internal void emitPrivateIdentifier(Node node)
    {
        var state = enterNode(node);
        write(getTextOfNode(node, false /*includeTrivia*/));
        exitNode(node, state);
    }

    internal void emitQualifiedName(Node node)
    {
        var n = node.AsQualifiedName();
        var state = enterNode(node);
        emitEntityName(n.Left);
        writePunctuation(".");
        emitMemberName(n.Right);
        exitNode(node, state);
    }

    internal void emitComputedPropertyName(Node node)
    {
        var state = enterNode(node);
        writePunctuation("[");
        emitExpression(node.AsComputedPropertyName().Expression, OperatorPrecedence.DisallowComma);
        writePunctuation("]");
        exitNode(node, state);
    }

    internal void emitEntityName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierReference(node);
                break;
            case Kind.QualifiedName:
                emitQualifiedName(node);
                break;
            default:
                throw new InvalidOperationException("unexpected EntityName: " + node.Kind.String());
        }
    }

    internal void emitBindingName(Node node)
    {
        if (node == null)
        {
            return;
        }

        switch (node.Kind)
        {
            case Kind.Identifier:
                emitBindingIdentifier(node);
                break;
            case Kind.ObjectBindingPattern:
                emitObjectBindingPattern(node);
                break;
            case Kind.ArrayBindingPattern:
                emitArrayBindingPattern(node);
                break;
            default:
                throw new InvalidOperationException("unexpected BindingName: " + node.Kind.String());
        }
    }

    internal void emitPropertyName(Node node)
    {
        if (node == null)
        {
            return;
        }

        var savedWriteKind = writeKind;
        writeKind = WriteKind.Property;

        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierName(node);
                break;
            case Kind.PrivateIdentifier:
                emitPrivateIdentifier(node);
                break;
            case Kind.StringLiteral:
                emitStringLiteral(node);
                break;
            case Kind.NoSubstitutionTemplateLiteral:
                emitNoSubstitutionTemplateLiteral(node);
                break;
            case Kind.NumericLiteral:
                emitNumericLiteral(node);
                break;
            case Kind.BigIntLiteral:
                emitBigIntLiteral(node);
                break;
            case Kind.ComputedPropertyName:
                emitComputedPropertyName(node);
                break;
            default:
                throw new InvalidOperationException("unexpected PropertyName: " + node.Kind.String());
        }

        writeKind = savedWriteKind;
    }

    internal void emitMemberName(Node node)
    {
        if (node == null)
        {
            return;
        }

        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierName(node);
                break;
            case Kind.PrivateIdentifier:
                emitPrivateIdentifier(node);
                break;
            default:
                throw new InvalidOperationException("unexpected MemberName: " + node.Kind.String());
        }
    }

    internal void emitModuleName(Node node)
    {
        if (node == null)
        {
            return;
        }

        switch (node.Kind)
        {
            case Kind.Identifier:
                emitBindingIdentifier(node);
                break;
            case Kind.StringLiteral:
                emitStringLiteral(node);
                break;
            default:
                throw new InvalidOperationException("unexpected ModuleName: " + node.Kind.String());
        }
    }

    internal void emitModuleExportName(Node node)
    {
        if (node == null)
        {
            return;
        }

        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierName(node);
                break;
            case Kind.StringLiteral:
                emitStringLiteral(node);
                break;
            default:
                throw new InvalidOperationException("unexpected ModuleExportName: " + node.Kind.String());
        }
    }

    internal void emitImportAttributeName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierName(node);
                break;
            case Kind.StringLiteral:
                emitStringLiteral(node);
                break;
            default:
                throw new InvalidOperationException("unexpected ImportAttributeName: " + node.Kind.String());
        }
    }

    internal void emitNestedModuleName(Node node)
    {
        if (node == null)
        {
            return;
        }

        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierName(node);
                break;
            case Kind.StringLiteral:
                emitStringLiteral(node);
                break;
            default:
                throw new InvalidOperationException("unexpected ModuleName: " + node.Kind.String());
        }
    }

    //
    // Signature elements
    //

    private enum modifierListMode
    {
        None,
        Modifiers,
        Decorators,
    }

    internal int emitModifierList(Node parentNode, ModifierList modifiers, bool allowDecorators)
    {
        if (modifiers == null || modifiers.Nodes.Length == 0)
        {
            return parentNode.Pos();
        }

        if (allNodes(modifiers.Nodes, AstUtil.IsModifier))
        {
            // if all modifier-likes are `Modifier`, simply emit the list as modifiers.
            emitList(s_emitKeywordNode, parentNode, modifiers, LFModifiers);
        }
        else if (allNodes(modifiers.Nodes, AstUtil.IsDecorator))
        {
            if (!allowDecorators)
            {
                return parentNode.Pos();
            }

            // if all modifier-likes are `Decorator`, simply emit the list as decorators.
            emitList(s_emitModifierLike, parentNode, modifiers, LFDecorators);
        }
        else
        {
            PrintHandlers.OnBeforeEmitNodeList?.Invoke(modifiers);

            // partition modifiers into contiguous chunks of `Modifier` or `Decorator` so as to
            // use consistent formatting for each chunk
            var lastMode = modifierListMode.None;
            var mode = modifierListMode.None;
            var start = 0;
            var pos = 0;

            var nodes = modifiers.Nodes;
            while (start < nodes.Length)
            {
                while (pos < nodes.Length)
                {
                    var lastModifier = nodes[pos];
                    if (AstUtil.IsDecorator(lastModifier))
                    {
                        mode = modifierListMode.Decorators;
                    }
                    else
                    {
                        mode = modifierListMode.Modifiers;
                    }
                    if (lastMode == modifierListMode.None)
                    {
                        lastMode = mode;
                    }
                    else if (mode != lastMode)
                    {
                        break;
                    }
                    pos++;
                }

                var textRange = CoreUtil.NewTextRange(-1, -1);
                if (start == 0)
                {
                    textRange = CoreUtil.NewTextRange(modifiers.Pos(), textRange.End);
                }
                if (pos == nodes.Length - 1)
                {
                    textRange = CoreUtil.NewTextRange(textRange.Pos, modifiers.End());
                }
                if (allowDecorators || lastMode == modifierListMode.Modifiers)
                {
                    emitListItems(
                        s_emitModifierLike,
                        parentNode,
                        nodes.AsSpan(start, pos - start),
                        lastMode == modifierListMode.Modifiers ? LFModifiers : LFDecorators,
                        false, /*hasTrailingComma*/
                        textRange);
                }
                start = pos;
                lastMode = mode;
                pos++;
            }

            PrintHandlers.OnAfterEmitNodeList?.Invoke(modifiers);
        }

        return PrinterUtil.greatestEnd(parentNode.Pos(), CoreUtil.LastOrNil<Node>(modifiers.Nodes));
    }

    private static bool allNodes(Node[] nodes, Func<Node, bool> predicate)
    {
        foreach (var node in nodes)
        {
            if (!predicate(node))
            {
                return false;
            }
        }
        return true;
    }

    internal void emitTypeParameter(Node node)
    {
        var n = node.AsTypeParameterDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        emitBindingIdentifier(node.Name());
        if (n.Constraint != null)
        {
            writeSpace();
            writeKeyword("extends");
            writeSpace();
            emitTypeNodeOutsideExtends(n.Constraint);
        }
        if (n.DefaultType != null)
        {
            writeSpace();
            writeOperator("=");
            writeSpace();
            emitTypeNodeOutsideExtends(n.DefaultType);
        }
        exitNode(node, state);
    }

    internal void emitTypeParameterDeclarationNode(Node node)
    {
        emitTypeParameter(node);
    }

    internal void emitParameterName(Node node)
    {
        var savedWriteKind = writeKind;
        writeKind = WriteKind.Parameter;
        emitBindingName(node);
        writeKind = savedWriteKind;
    }

    internal void emitParameter(Node node)
    {
        var n = node.AsParameterDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), true /*allowDecorators*/);
        emitTokenNode(n.DotDotDotToken);
        emitParameterName(node.Name());
        emitTokenNode(n.QuestionToken);

        emitTypeAnnotation(n.Type);

        // The comment position has to fallback to any present node within the parameter declaration because as it turns
        // out, the parser can make parameter declarations with _just_ an initializer.
        emitInitializer(n.Initializer, PrinterUtil.greatestEnd(node.Pos(), n.Type, n.QuestionToken, node.Name(), node.Modifiers()), node);
        exitNode(node, state);
    }

    internal void emitParameterDeclarationNode(Node node)
    {
        emitParameter(node);
    }

    internal void emitDecorator(Node node)
    {
        var state = enterNode(node);
        writePunctuation("@");
        emitExpression(node.AsDecorator().Expression, OperatorPrecedence.LeftHandSide);
        exitNode(node, state);
    }

    internal void emitModifierLike(Node node)
    {
        if (AstUtil.IsDecorator(node))
        {
            emitDecorator(node);
        }
        else if (AstUtil.IsModifier(node))
        {
            emitKeywordNode(node);
        }
        else
        {
            throw new InvalidOperationException("unhandled ModifierLike: " + node.Kind.String());
        }
    }

    internal void emitTypeParameters(Node parentNode, NodeList nodes)
    {
        if (nodes == null)
        {
            return;
        }
        emitList(s_emitTypeParameterDeclarationNode, parentNode, nodes, LFTypeParameters | (AstUtil.IsArrowFunction(parentNode) /*p.shouldAllowTrailingComma(parentNode, nodes)*/ ? LFAllowTrailingComma : LFNone)); // TODO: preserve trailing comma after Strada migration
    }

    internal void emitSignatureTypeArgumentsOrParameters(Node node)
    {
        var arguments = emitContext.DisplayTypeArguments(node);
        if (arguments != null)
        {
            emitDisplayTypeArguments(node, arguments);
        }
        else
        {
            emitTypeParameters(node, node.FunctionLikeData().TypeParameters);
        }
    }

    internal void emitTypeAnnotation(Node node)
    {
        if (node == null)
        {
            return;
        }

        writePunctuation(":");
        writeSpace();
        emitTypeNodeOutsideExtends(node);
    }

    internal void emitInitializer(Node node, int equalTokenPos, Node contextNode)
    {
        if (node == null)
        {
            return;
        }

        writeSpace();
        emitToken(Kind.EqualsToken, equalTokenPos, WriteKind.Operator, contextNode);
        writeSpace();
        emitExpression(node, OperatorPrecedence.DisallowComma);
    }

    internal void emitParameters(Node parentNode, NodeList parameters)
    {
        generateAllNames(parameters);
        emitList(s_emitParameterDeclarationNode, parentNode, parameters, LFParameters /*|core.IfElse(p.shouldAllowTrailingComma(parentNode, parameters), LFAllowTrailingComma, LFNone)*/); // TODO: preserve trailing comma after Strada migration
    }

    internal static bool canEmitSimpleArrowHead(Node parentNode, NodeList parameters)
    {
        // only arrow functions with a single parameter may have simple arrow head
        if (!AstUtil.IsArrowFunction(parentNode) || parameters.Nodes.Length != 1)
        {
            return false;
        }

        var parent = parentNode.AsArrowFunction();
        var parameterNode = parameters.Nodes[0];
        var parameter = parameterNode.AsParameterDeclaration();

        return parameterNode.Pos() == parentNode.Pos() && // may not have parsed tokens between start of parent and parameter
            parent.TypeParameters == null && // parent may not have type parameters
            parent.Type == null && // parent may not have return type annotation
            (parentNode.Modifiers() == null || parentNode.Modifiers().Nodes.Length == 0) && // parent may not have modifiers
            !parameters.HasTrailingComma() && // parameters may not have a trailing comma
            parameterNode.Modifiers() == null && // parameter may not have decorators or modifiers
            parameter.DotDotDotToken == null && // parameter may not be rest
            parameter.QuestionToken == null && // parameter may not be optional
            parameter.Type == null && // parameter may not have a type annotation
            parameter.Initializer == null && // parameter may not have an initializer
            AstUtil.IsIdentifier(parameterNode.Name()); // parameter name must be identifier
    }

    internal void emitParametersForArrow(Node parentNode /*FunctionType | ConstructorType | ArrowFunction*/, NodeList parameters)
    {
        if (canEmitSimpleArrowHead(parentNode, parameters))
        {
            generateAllNames(parameters);
            emitList(s_emitParameterDeclarationNode, parentNode, parameters, LFSingleArrowParameter);
        }
        else
        {
            emitParameters(parentNode, parameters);
        }
    }

    internal void emitParametersForIndexSignature(Node parentNode, NodeList parameters)
    {
        generateAllNames(parameters);
        emitList(s_emitParameterDeclarationNode, parentNode, parameters, LFIndexSignatureParameters);
    }

    internal void emitSignature(Node node)
    {
        var n = node.FunctionLikeData();

        emitSignatureTypeArgumentsOrParameters(node);

        emitParameters(node, n.Parameters);
        emitTypeAnnotation(n.Type);
    }

    internal void emitFunctionBody(Node bodyNode)
    {
        var body = bodyNode.AsBlock();
        emitContext.AddEmitFlags(bodyNode, EFNoSourceMap);

        // Use only notification hooks for the body block, not the full comment pipeline.
        // Without this, trailing comments from the original method declaration
        // (e.g., "// Error") leak into synthesized comma expressions when methods
        // are hoisted into pending expressions.
        PrintHandlers.OnBeforeEmitNode?.Invoke(bodyNode);

        generateNames(bodyNode);

        // !!! Emit with comment after Strada migration
        ////p.emitTokenWithComment(ast.KindOpenBraceToken, body.Pos(), WriteKindPunctuation, body.AsNode())
        writePunctuation("{");

        increaseIndent();
        var detachedState = emitDetachedCommentsBeforeStatementList(bodyNode, body.Statements.Loc);
        var statementOffset = emitPrologueDirectives(body.Statements);
        var pos = writer.GetTextPos();
        emitHelpers(bodyNode);

        if (shouldEmitBlockFunctionBodyOnSingleLine(body) && statementOffset == 0 && pos == writer.GetTextPos())
        {
            decreaseIndent();
            emitListRange(s_emitStatement, bodyNode, body.Statements, LFSingleLineFunctionBodyStatements, statementOffset, -1);
            increaseIndent();
        }
        else
        {
            emitListRange(s_emitStatement, bodyNode, body.Statements, LFMultiLineFunctionBodyStatements, statementOffset, -1);
        }

        emitDetachedCommentsAfterStatementList(bodyNode, body.Statements.Loc, detachedState);
        decreaseIndent();

        // !!! Emit comment after Strada migration
        ////p.emitTokenEx(ast.KindCloseBraceToken, body.Statements.End(), WriteKindPunctuation, body.AsNode(), tefNone)
        emitTokenEx(Kind.CloseBraceToken, body.Statements.End(), WriteKind.Punctuation, bodyNode, tefNoComments);

        PrintHandlers.OnAfterEmitNode?.Invoke(bodyNode);
    }

    internal void emitFunctionBodyNode(Node node)
    {
        if (node == null)
        {
            writeTrailingSemicolon();
            return;
        }

        writeSpace();
        emitFunctionBody(node);
    }

    //
    // Type Members
    //

    internal void emitPropertySignature(Node node)
    {
        var n = node.AsPropertySignatureDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        emitPropertyName(node.Name());
        emitTokenNode(n.PostfixToken);
        emitTypeAnnotation(n.Type);
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitPropertyDeclaration(Node node)
    {
        var n = node.AsPropertyDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), true /*allowDecorators*/);
        emitPropertyName(node.Name());
        emitTokenNode(n.PostfixToken);
        emitTypeAnnotation(n.Type);
        emitInitializer(n.Initializer, PrinterUtil.greatestEnd(node.Name().End(), n.Type, n.PostfixToken), node);
        writeTrailingSemicolon();
        exitNode(node, state);
    }

    internal void emitMethodSignature(Node node)
    {
        var n = node.AsMethodSignatureDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        emitPropertyName(node.Name());
        emitTokenNode(n.PostfixToken);
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignature(node);
        writeTrailingSemicolon();
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitMethodDeclaration(Node node)
    {
        var n = node.AsMethodDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), true /*allowDecorators*/);
        emitTokenNode(n.AsteriskToken);
        emitPropertyName(node.Name());
        emitTokenNode(n.PostfixToken);
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignature(node);
        emitFunctionBodyNode(node.Body());
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitClassStaticBlockDeclaration(Node node)
    {
        var state = enterNode(node);
        writeKeyword("static");
        pushNameGenerationScope(node);
        // Go: node.Body is a plain field here (ClassStaticBlockDeclaration has no BodyBase, so Node.Body() is nil).
        emitFunctionBodyNode(node.AsClassStaticBlockDeclaration().Body);
        popNameGenerationScope(node);
        exitNode(node, state);
    }

    internal void emitConstructor(Node node)
    {
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        writeKeyword("constructor");
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignature(node);
        emitFunctionBodyNode(node.Body());
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitAccessorDeclaration(Kind token, Node node)
    {
        var state = enterNode(node);
        var pos = emitModifierList(node, node.Modifiers(), true /*allowDecorators*/);
        emitToken(token, pos, WriteKind.Keyword, node);
        writeSpace();
        emitPropertyName(node.Name());
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignature(node);
        emitFunctionBodyNode(node.Body());
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitGetAccessorDeclaration(Node node)
    {
        emitAccessorDeclaration(Kind.GetKeyword, node);
    }

    internal void emitSetAccessorDeclaration(Node node)
    {
        emitAccessorDeclaration(Kind.SetKeyword, node);
    }

    internal void emitCallSignature(Node node)
    {
        var state = enterNode(node);
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignature(node);
        writeTrailingSemicolon();
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitConstructSignature(Node node)
    {
        var state = enterNode(node);
        writeKeyword("new");
        writeSpace();
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignature(node);
        writeTrailingSemicolon();
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitIndexSignature(Node node)
    {
        var n = node.AsIndexSignatureDeclaration();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitParametersForIndexSignature(node, n.Parameters);
        emitTypeAnnotation(n.Type);
        writeTrailingSemicolon();
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitClassElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyDeclaration:
                emitPropertyDeclaration(node);
                break;
            case Kind.MethodDeclaration:
                emitMethodDeclaration(node);
                break;
            case Kind.ClassStaticBlockDeclaration:
                emitClassStaticBlockDeclaration(node);
                break;
            case Kind.Constructor:
                emitConstructor(node);
                break;
            case Kind.GetAccessor:
                emitGetAccessorDeclaration(node);
                break;
            case Kind.SetAccessor:
                emitSetAccessorDeclaration(node);
                break;
            case Kind.IndexSignature:
                emitIndexSignature(node);
                break;
            case Kind.SemicolonClassElement:
                emitSemicolonClassElement(node);
                break;
            case Kind.NotEmittedStatement:
                emitNotEmittedStatement(node);
                break;
            case Kind.JSTypeAliasDeclaration:
                emitTypeAliasDeclaration(node);
                break;
            default:
                throw new InvalidOperationException("unexpected ClassElement: " + node.Kind.String());
        }
    }

    internal void emitTypeElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertySignature:
                emitPropertySignature(node);
                break;
            case Kind.MethodSignature:
                emitMethodSignature(node);
                break;
            case Kind.CallSignature:
                emitCallSignature(node);
                break;
            case Kind.ConstructSignature:
                emitConstructSignature(node);
                break;
            case Kind.GetAccessor:
                emitGetAccessorDeclaration(node);
                break;
            case Kind.SetAccessor:
                emitSetAccessorDeclaration(node);
                break;
            case Kind.IndexSignature:
                emitIndexSignature(node);
                break;
            case Kind.NotEmittedTypeElement:
                emitNotEmittedTypeElement(node);
                break;
            default:
                throw new InvalidOperationException("unexpected TypeElement: " + node.Kind.String());
        }
    }

    internal void emitObjectLiteralElement(Node node)
    {
        switch (node.Kind)
        {
            case Kind.PropertyAssignment:
                emitPropertyAssignment(node);
                break;
            case Kind.ShorthandPropertyAssignment:
                emitShorthandPropertyAssignment(node);
                break;
            case Kind.SpreadAssignment:
                emitSpreadAssignment(node);
                break;
            case Kind.MethodDeclaration:
                emitMethodDeclaration(node);
                break;
            case Kind.GetAccessor:
                emitGetAccessorDeclaration(node);
                break;
            case Kind.SetAccessor:
                emitSetAccessorDeclaration(node);
                break;
            default:
                throw new InvalidOperationException("unhandled ObjectLiteralElement: " + node.Kind.String());
        }
    }
}
