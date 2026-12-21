// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (types, binding patterns, JSDoc types)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using static TsSharp.Printing.ListFormat;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    //
    // Types
    //

    internal void emitKeywordTypeNode(Node node)
    {
        emitKeywordNode(node);
    }

    internal void emitTypePredicateParameterName(Node node)
    {
        switch (node.Kind)
        {
            case Kind.Identifier:
                emitIdentifierReference(node);
                break;
            case Kind.ThisType:
                emitThisType(node);
                break;
            default:
                throw new InvalidOperationException("unexpected TypePredicateParameterName: " + node.Kind.String());
        }
    }

    internal void emitTypePredicate(Node node)
    {
        var n = node.AsTypePredicateNode();
        var state = enterNode(node);
        if (n.AssertsModifier != null)
        {
            emitTokenNode(n.AssertsModifier);
            writeSpace();
        }
        emitTypePredicateParameterName(n.ParameterName);
        if (n.Type != null)
        {
            writeSpace();
            writeKeyword("is");
            writeSpace();
            emitTypeNodeOutsideExtends(n.Type);
        }
        exitNode(node, state);
    }

    internal void emitTypeArgument(Node node)
    {
        emitTypeNodeOutsideExtends(node);
    }

    internal void emitTypeArguments(Node parentNode, NodeList nodes)
    {
        if (nodes == null)
        {
            return;
        }
        emitList(s_emitTypeArgument, parentNode, nodes, LFTypeArguments /*|core.IfElse(p.shouldAllowTrailingComma(parentNode, nodes), LFAllowTrailingComma, LFNone)*/); // TODO: preserve trailing comma after Strada migration
    }

    /// <summary>emitDisplayTypeArguments prints type arguments recorded for display. They can include type parameter declarations.</summary>
    internal void emitDisplayTypeArguments(Node parentNode, NodeList nodes)
    {
        if (nodes == null)
        {
            return;
        }
        emitList(s_emitDisplayTypeArgument, parentNode, nodes, LFTypeArguments);
    }

    internal void emitDisplayTypeArgument(Node node)
    {
        if (AstUtil.IsTypeParameterDeclaration(node))
        {
            emitTypeParameter(node);
        }
        else
        {
            emitTypeArgument(node);
        }
    }

    internal void emitTypeReference(Node node)
    {
        var n = node.AsTypeReferenceNode();
        var state = enterNode(node);
        emitEntityName(n.TypeName);
        emitTypeArguments(node, n.TypeArguments);
        exitNode(node, state);
    }

    /// <summary>Emits the return type of a FunctionTypeNode or ConstructorTypeNode, including the arrow (`=&gt;`).</summary>
    internal void emitReturnType(Node node)
    {
        if (node == null)
        {
            return;
        }
        writePunctuation("=>");
        writeSpace();
        if (inExtends && node.Kind == Kind.InferType && node.AsInferTypeNode().TypeParameter.AsTypeParameterDeclaration().Constraint != null)
        {
            // if the parent FunctionTypeNode or ConstructorTypeNode is in the `extends` clause of a ConditionalTypeNode,
            // we must parenthesize `infer ... extends ...` so as not to result in an ambiguous parse.
            //
            // `T extends () => infer U extends V ? W : X` would parse the `? W : X` as part of a ConditionalTypeNode in the
            // return type of the FunctionTypeNode, thus we must emit as `T extends () => (infer U extends V) ? W : X`
            emitTypeNodePreservingExtends(node, TypePrecedence.Highest);
        }
        else
        {
            emitTypeNodePreservingExtends(node, TypePrecedence.Lowest);
        }
    }

    internal void emitFunctionType(Node node)
    {
        var n = node.AsFunctionTypeNode();
        var state = enterNode(node);
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignatureTypeArgumentsOrParameters(node);
        emitParameters(node, n.Parameters);
        writeSpace();
        emitReturnType(n.Type);
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitConstructorType(Node node)
    {
        var n = node.AsConstructorTypeNode();
        var state = enterNode(node);
        emitModifierList(node, node.Modifiers(), false /*allowDecorators*/);
        writeKeyword("new");
        writeSpace();
        var indented = shouldEmitIndented(node);
        increaseIndentIf(indented);
        pushNameGenerationScope(node);
        emitSignatureTypeArgumentsOrParameters(node);
        emitParameters(node, n.Parameters);
        writeSpace();
        emitReturnType(n.Type);
        popNameGenerationScope(node);
        decreaseIndentIf(indented);
        exitNode(node, state);
    }

    internal void emitTypeQuery(Node node)
    {
        var n = node.AsTypeQueryNode();
        var state = enterNode(node);
        writeKeyword("typeof");
        writeSpace();
        emitEntityName(n.ExprName);
        emitTypeArguments(node, n.TypeArguments);
        exitNode(node, state);
    }

    internal void emitTypeLiteral(Node node)
    {
        var n = node.AsTypeLiteralNode();
        var state = enterNode(node);
        pushNameGenerationScope(node);
        generateAllMemberNames(n.Members);
        writePunctuation("{");
        var flags = shouldEmitOnSingleLine(node) ? LFSingleLineTypeLiteralMembers : LFMultiLineTypeLiteralMembers;
        emitList(s_emitTypeElement, node, n.Members, flags | LFNoSpaceIfEmpty);
        writePunctuation("}");
        popNameGenerationScope(node);
        exitNode(node, state);
    }

    internal void emitArrayType(Node node)
    {
        var state = enterNode(node);
        emitPostfixTypeOperand(node.AsArrayTypeNode().ElementType, node);
        writePunctuation("[");
        writePunctuation("]");
        exitNode(node, state);
    }

    /// <summary>
    /// emitPostfixTypeOperand emits the operand of a postfix type (ArrayType, IndexedAccessType,
    /// OptionalType). It is equivalent to `emitTypeNode(operand, TypePrecedencePostfix)` except
    /// that it preserves a parsed `typeof X` operand without adding parentheses (e.g.,
    /// `typeof C[K]` instead of `(typeof C)[K]`). TypeScript's `parenthesizeNonArrayTypeOfPostfixType`
    /// factory rule wraps `TypeQuery` in `ParenthesizedType` only when a postfix type is constructed
    /// via the factory, so parsed postfix types preserve the source as written during round-trip
    /// emit while synthesized postfix types (e.g., from declaration emit) still get the parentheses.
    /// </summary>
    internal void emitPostfixTypeOperand(Node operand, Node parent)
    {
        if (AstUtil.IsParseTreeNode(parent) && operand.Kind == Kind.TypeQuery)
        {
            emitTypeNode(operand, TypePrecedence.TypeOperator);
            return;
        }
        emitTypeNode(operand, TypePrecedence.Postfix);
    }

    internal void emitTupleElementType(Node node)
    {
        emitTypeNodeOutsideExtends(node);
    }

    internal void emitTupleType(Node node)
    {
        var n = node.AsTupleTypeNode();
        var state = enterNode(node);
        emitToken(Kind.OpenBracketToken, node.Pos(), WriteKind.Punctuation, node);
        var flags = shouldEmitOnSingleLine(node) ? LFSingleLineTupleTypeElements : LFMultiLineTupleTypeElements;
        emitList(s_emitTupleElementType, node, n.Elements, flags | LFNoSpaceIfEmpty);
        emitToken(Kind.CloseBracketToken, n.Elements.End(), WriteKind.Punctuation, node);
        exitNode(node, state);
    }

    internal void emitRestType(Node node)
    {
        var state = enterNode(node);
        writePunctuation("...");
        emitTypeNodeOutsideExtends(node.AsRestTypeNode().Type);
        exitNode(node, state);
    }

    internal void emitOptionalType(Node node)
    {
        var state = enterNode(node);
        // !!! May need extra parenthesization if we also have JSDocNullableType
        emitPostfixTypeOperand(node.AsOptionalTypeNode().Type, node);
        writePunctuation("?");
        exitNode(node, state);
    }

    internal void emitNamedTupleMember(Node node)
    {
        var n = node.AsNamedTupleMember();
        var state = enterNode(node);
        emitPunctuationNode(n.DotDotDotToken);
        emitIdentifierName(node.Name());
        emitPunctuationNode(n.QuestionToken);
        emitToken(Kind.ColonToken, PrinterUtil.greatestEnd(node.Name().End(), n.QuestionToken), WriteKind.Punctuation, node);
        writeSpace();
        emitTypeNodeOutsideExtends(n.Type);
        exitNode(node, state);
    }

    internal void emitUnionTypeConstituent(Node node)
    {
        emitTypeNode(node, TypePrecedence.TypeOperator);
    }

    internal void emitUnionType(Node node)
    {
        var state = enterNode(node);
        emitList(s_emitUnionTypeConstituent, node, node.AsUnionTypeNode().Types, LFUnionTypeConstituents);
        exitNode(node, state);
    }

    internal void emitIntersectionTypeConstituent(Node node)
    {
        emitTypeNode(node, TypePrecedence.TypeOperator);
    }

    internal void emitIntersectionType(Node node)
    {
        var state = enterNode(node);
        emitList(s_emitIntersectionTypeConstituent, node, node.AsIntersectionTypeNode().Types, LFIntersectionTypeConstituents /*, parenthesizer.parenthesizeConstituentTypeOfIntersectionType*/); // !!!
        exitNode(node, state);
    }

    internal void emitConditionalType(Node node)
    {
        var n = node.AsConditionalTypeNode();
        var state = enterNode(node);
        emitTypeNode(n.CheckType, TypePrecedence.Union);
        writeSpace();
        writeKeyword("extends");
        writeSpace();
        emitTypeNodeInExtends(n.ExtendsType);
        writeSpace();
        writePunctuation("?");
        writeSpace();
        emitTypeNodeOutsideExtends(n.TrueType);
        writeSpace();
        writePunctuation(":");
        writeSpace();
        emitTypeNodeOutsideExtends(n.FalseType);
        exitNode(node, state);
    }

    internal void emitInferTypeParameter(Node node)
    {
        var n = node.AsTypeParameterDeclaration();
        var state = enterNode(node);
        emitBindingIdentifier(node.Name());
        if (n.Constraint != null)
        {
            writeSpace();
            writeKeyword("extends");
            writeSpace();
            emitTypeNodeInExtends(n.Constraint);
        }
        exitNode(node, state);
    }

    internal void emitInferType(Node node)
    {
        var state = enterNode(node);
        writeKeyword("infer");
        writeSpace();
        emitInferTypeParameter(node.AsInferTypeNode().TypeParameter);
        exitNode(node, state);
    }

    internal void emitParenthesizedType(Node node)
    {
        var state = enterNode(node);
        writePunctuation("(");
        emitTypeNodeOutsideExtends(node.AsParenthesizedTypeNode().Type);
        writePunctuation(")");
        exitNode(node, state);
    }

    internal void emitThisType(Node node)
    {
        var state = enterNode(node);
        writeKeyword("this");
        exitNode(node, state);
    }

    internal void emitTypeOperator(Node node)
    {
        var n = node.AsTypeOperatorNode();
        var state = enterNode(node);
        emitToken(n.Operator, node.Pos(), WriteKind.Keyword, node);
        writeSpace();
        emitTypeNode(n.Type, n.Operator == Kind.ReadonlyKeyword ? TypePrecedence.Postfix : TypePrecedence.TypeOperator);
        exitNode(node, state);
    }

    internal void emitIndexedAccessType(Node node)
    {
        var n = node.AsIndexedAccessTypeNode();
        var state = enterNode(node);
        emitPostfixTypeOperand(n.ObjectType, node);
        writePunctuation("[");
        emitTypeNodeOutsideExtends(n.IndexType);
        writePunctuation("]");
        exitNode(node, state);
    }

    internal void emitMappedTypeParameter(Node node)
    {
        var state = enterNode(node);
        emitBindingIdentifier(node.Name());
        writeSpace();
        writeKeyword("in");
        writeSpace();
        emitTypeNodeOutsideExtends(node.AsTypeParameterDeclaration().Constraint);
        exitNode(node, state);
    }

    internal void emitMappedType(Node node)
    {
        var n = node.AsMappedTypeNode();
        var state = enterNode(node);
        var singleLine = shouldEmitOnSingleLine(node);
        writePunctuation("{");
        if (singleLine)
        {
            writeSpace();
        }
        else
        {
            writeLine();
            increaseIndent();
        }
        if (n.ReadonlyToken != null)
        {
            emitTokenNode(n.ReadonlyToken);
            if (n.ReadonlyToken.Kind != Kind.ReadonlyKeyword)
            {
                writeKeyword("readonly");
            }
            writeSpace();
        }
        writePunctuation("[");
        emitMappedTypeParameter(n.TypeParameter);
        if (n.NameType != null)
        {
            writeSpace();
            writeKeyword("as");
            writeSpace();
            emitTypeNodeOutsideExtends(n.NameType);
        }
        writePunctuation("]");
        if (n.QuestionToken != null)
        {
            emitPunctuationNode(n.QuestionToken);
            if (n.QuestionToken.Kind != Kind.QuestionToken)
            {
                writePunctuation("?");
            }
        }
        if (n.Type != null)
        {
            writePunctuation(":");
            writeSpace();
            emitTypeNodeOutsideExtends(n.Type);
        }
        writeTrailingSemicolon();
        if (n.Members != null)
        {
            if (n.Members.Nodes.Length > 0)
            {
                if (singleLine)
                {
                    writeSpace();
                }
                else
                {
                    writeLine();
                }
                emitList(s_emitTypeElement, node, n.Members, LFPreserveLines);
            }
        }
        if (singleLine)
        {
            writeSpace();
        }
        else
        {
            writeLine();
            decreaseIndent();
        }
        writePunctuation("}");
        exitNode(node, state);
    }

    internal void emitLiteralType(Node node)
    {
        var state = enterNode(node);
        emitExpression(node.AsLiteralTypeNode().Literal, OperatorPrecedence.Comma);
        exitNode(node, state);
    }

    internal void emitTemplateTypeSpan(Node node)
    {
        var n = node.AsTemplateLiteralTypeSpan();
        var state = enterNode(node);
        emitTypeNodeOutsideExtends(n.Type);
        emitTemplateMiddleTail(n.Literal);
        exitNode(node, state);
    }

    internal void emitTemplateTypeSpanNode(Node node)
    {
        emitTemplateTypeSpan(node);
    }

    internal void emitTemplateType(Node node)
    {
        var n = node.AsTemplateLiteralTypeNode();
        var state = enterNode(node);
        emitTemplateHead(n.Head);
        emitList(s_emitTemplateTypeSpanNode, node, n.TemplateSpans, LFTemplateExpressionSpans);
        exitNode(node, state);
    }

    internal void emitImportTypeNodeAttributes(Node node)
    {
        var n = node.AsImportAttributes();
        var state = enterNode(node);
        writePunctuation("{");
        writeSpace();
        writeKeyword(n.Token == Kind.AssertKeyword ? "assert" : "with");
        writePunctuation(":");
        writeSpace();
        emitList(s_emitImportAttributeNode, node, n.Attributes, LFImportAttributes);
        writeSpace();
        writePunctuation("}");
        exitNode(node, state);
    }

    internal void emitImportTypeNode(Node node)
    {
        var n = node.AsImportTypeNode();
        var state = enterNode(node);
        if (n.IsTypeOf)
        {
            writeKeyword("typeof");
            writeSpace();
        }
        writeKeyword("import");
        writePunctuation("(");
        emitTypeNodeOutsideExtends(n.Argument);
        if (n.Attributes != null)
        {
            writePunctuation(",");
            writeSpace();
            emitImportTypeNodeAttributes(n.Attributes);
        }
        writePunctuation(")");
        if (n.Qualifier != null)
        {
            writePunctuation(".");
            emitEntityName(n.Qualifier);
        }
        emitTypeArguments(node, n.TypeArguments);
        exitNode(node, state);
    }

    /// <summary>emits a Type node in the `extends` clause of a ConditionalType.</summary>
    internal void emitTypeNodeInExtends(Node node)
    {
        var savedInExtends = inExtends;
        inExtends = true;
        emitTypeNodePreservingExtends(node, TypePrecedence.Lowest);
        inExtends = savedInExtends;
    }

    /// <summary>emits a Type node not in the `extends` clause of a ConditionalType or InferType.</summary>
    internal void emitTypeNodeOutsideExtends(Node node)
    {
        var savedInExtends = inExtends;
        inExtends = false;
        emitTypeNodePreservingExtends(node, TypePrecedence.Lowest);
        inExtends = savedInExtends;
    }

    /// <summary>emits a Type node preserving whether or not we are currently in the `extends` clause of a ConditionalType or InferType.</summary>
    internal void emitTypeNodePreservingExtends(Node node, TypePrecedence precedence)
    {
        emitTypeNode(node, precedence);
    }

    internal void emitTypeNode(Node node, TypePrecedence precedence)
    {
        if (inExtends && precedence <= TypePrecedence.Conditional)
        {
            // in the `extends` clause of a ConditionalType or InferType, a ConditionalType must be parenthesized
            precedence = TypePrecedence.Function;
        }

        var savedInExtends = inExtends;
        var parens = AstUtil.GetTypeNodePrecedence(node) < precedence;
        if (parens)
        {
            inExtends = false;
            writePunctuation("(");
        }

        switch (node.Kind)
        {
            // Keyword Types
            case Kind.AnyKeyword:
            case Kind.UnknownKeyword:
            case Kind.NumberKeyword:
            case Kind.BigIntKeyword:
            case Kind.ObjectKeyword:
            case Kind.BooleanKeyword:
            case Kind.StringKeyword:
            case Kind.SymbolKeyword:
            case Kind.VoidKeyword:
            case Kind.UndefinedKeyword:
            case Kind.NeverKeyword:
            case Kind.IntrinsicKeyword:
                emitKeywordTypeNode(node);
                break;

            // Types
            case Kind.TypePredicate:
                emitTypePredicate(node);
                break;
            case Kind.TypeReference:
                emitTypeReference(node);
                break;
            case Kind.FunctionType:
                emitFunctionType(node);
                break;
            case Kind.ConstructorType:
                emitConstructorType(node);
                break;
            case Kind.TypeQuery:
                emitTypeQuery(node);
                break;
            case Kind.TypeLiteral:
                emitTypeLiteral(node);
                break;
            case Kind.ArrayType:
                emitArrayType(node);
                break;
            case Kind.TupleType:
                emitTupleType(node);
                break;
            case Kind.OptionalType:
                emitOptionalType(node);
                break;
            case Kind.RestType:
                emitRestType(node);
                break;
            case Kind.UnionType:
                emitUnionType(node);
                break;
            case Kind.IntersectionType:
                emitIntersectionType(node);
                break;
            case Kind.ConditionalType:
                emitConditionalType(node);
                break;
            case Kind.InferType:
                emitInferType(node);
                break;
            case Kind.ParenthesizedType:
                emitParenthesizedType(node);
                break;
            case Kind.ThisType:
                emitThisType(node);
                break;
            case Kind.TypeOperator:
                emitTypeOperator(node);
                break;
            case Kind.IndexedAccessType:
                emitIndexedAccessType(node);
                break;
            case Kind.MappedType:
                emitMappedType(node);
                break;
            case Kind.LiteralType:
                emitLiteralType(node);
                break;
            case Kind.NamedTupleMember:
                emitNamedTupleMember(node);
                break;
            case Kind.TemplateLiteralType:
                emitTemplateType(node);
                break;
            case Kind.TemplateLiteralTypeSpan:
                emitTemplateTypeSpan(node);
                break;
            case Kind.ImportType:
                emitImportTypeNode(node);
                break;

            case Kind.JSDocAllType:
                emitJSDocAllType(node);
                break;
            case Kind.JSDocNonNullableType:
                emitJSDocNonNullableType(node);
                break;
            case Kind.JSDocNullableType:
                emitJSDocNullableType(node);
                break;
            case Kind.JSDocOptionalType:
                emitJSDocOptionalType(node);
                break;
            case Kind.JSDocVariadicType:
                emitJSDocVariadicType(node);
                break;

            default:
                throw new InvalidOperationException("unhandled TypeNode: " + node.Kind.String());
        }

        if (parens)
        {
            writePunctuation(")");
        }

        inExtends = savedInExtends;
    }

    //
    // Binding patterns
    //

    internal void emitObjectBindingPattern(Node node)
    {
        var state = enterNode(node);
        writePunctuation("{");
        emitList(s_emitBindingElementNode, node, node.AsBindingPattern().Elements, LFObjectBindingPatternElements);
        writePunctuation("}");
        exitNode(node, state);
    }

    internal void emitArrayBindingPattern(Node node)
    {
        var state = enterNode(node);
        writePunctuation("[");
        emitList(s_emitBindingElementNode, node, node.AsBindingPattern().Elements, LFArrayBindingPatternElements);
        writePunctuation("]");
        exitNode(node, state);
    }

    internal void emitBindingElement(Node node)
    {
        var n = node.AsBindingElement();
        var state = enterNode(node);
        emitTokenNode(n.DotDotDotToken);
        if (n.PropertyName != null)
        {
            emitPropertyName(n.PropertyName);
            writePunctuation(":");
            writeSpace();
        }
        // Old parser used `OmittedExpression` as a substitute for `Elision`. New parser uses a `BindingElement` with nil members
        var name = node.Name();
        if (name != null)
        {
            emitBindingName(name);
            emitInitializer(n.Initializer, node.Name().End(), node);
        }
        exitNode(node, state);
    }

    internal void emitBindingElementNode(Node node)
    {
        emitBindingElement(node);
    }

    internal void emitJSDocAllType(Node node)
    {
        emitKeywordNode(node);
    }

    internal void emitJSDocNonNullableType(Node node)
    {
        var state = enterNode(node);
        writePunctuation("!");
        emitTypeNode(node.AsJSDocNonNullableType().Type, TypePrecedence.NonArray);
        exitNode(node, state);
    }

    internal void emitJSDocNullableType(Node node)
    {
        var state = enterNode(node);
        writePunctuation("?");
        emitTypeNode(node.AsJSDocNullableType().Type, TypePrecedence.NonArray);
        exitNode(node, state);
    }

    internal void emitJSDocOptionalType(Node node)
    {
        var state = enterNode(node);
        emitTypeNode(node.AsJSDocOptionalType().Type, TypePrecedence.JSDoc);
        writePunctuation("=");
        exitNode(node, state);
    }

    internal void emitJSDocVariadicType(Node node)
    {
        var state = enterNode(node);
        writePunctuation("...");
        emitTypeNode(node.AsJSDocVariadicType().Type, TypePrecedence.JSDoc);
        exitNode(node, state);
    }
}
