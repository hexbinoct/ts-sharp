// Ported from TypeScript v7.1.2: tsc/internal/printer/printer.go (General: Emit, EmitSourceFile, setSourceFile, Write)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.SourceMap;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Printing;

public sealed partial class Printer
{
    //
    // General
    //

    public string Emit(Node node, SourceFile sourceFile)
    {
        // ensure a reusable writer
        ownWriter ??= PrinterUtil.NewTextWriter(Options.NewLine.GetNewLineCharacter(), 0);

        Write(node, sourceFile, ownWriter, null /*sourceMapGenerator*/);
        var text = ownWriter.String();

        ownWriter.Clear();
        return text;
    }

    public string EmitSourceFile(SourceFile sourceFile)
    {
        return Emit(sourceFile.AsNode(), sourceFile);
    }

    internal void setSourceFile(SourceFile sourceFile)
    {
        currentSourceFile = sourceFile;
        uniqueHelperNames = null;
        externalHelpersModuleName = null;
        if (sourceFile != null)
        {
            if ((emitContext.EmitFlags(emitContext.MostOriginal(sourceFile.AsNode())) & EFExternalHelpers) != 0)
            {
                uniqueHelperNames = new Dictionary<string, Node>();
            }
            externalHelpersModuleName = emitContext.GetExternalHelpersModuleName(sourceFile);
            setSourceMapSource(sourceFile);
        }

        // !!!
    }

    /// <summary>C#-only: this printer writes a .d.ts file. Only a hint for the size of the buffer.</summary>
    internal bool WritesDeclarations { get; set; }

    public void Write(Node node, SourceFile sourceFile, EmitTextWriter writer, Generator sourceMapGenerator)
    {
        var savedCurrentSourceFile = currentSourceFile;
        var savedWriter = this.writer;
        var savedUniqueHelperNames = uniqueHelperNames;
        var savedSourceMapsDisabled = sourceMapsDisabled;
        var savedSourceMapGenerator = this.sourceMapGenerator;
        var savedSourceMapSource = sourceMapSource;
        var savedSourceMapSourceIndex = sourceMapSourceIndex;
        var savedSourceMapLineCharCache = sourceMapLineCharCache;

        sourceMapsDisabled = sourceMapGenerator == null;
        this.sourceMapGenerator = sourceMapGenerator;
        sourceMapSource = null;
        sourceMapSourceIndex = -1;
        sourceMapLineCharCache = null;

        setSourceFile(sourceFile);
        if (Options.OmitTrailingSemicolon)
        {
            writer = PrinterUtil.getTrailingSemicolonDeferringWriter(writer);
        }
        this.writer = writer;
        plainWriter = writer as textWriter;
        this.writer.Clear();
        if (sourceFile != null && node == sourceFile.AsNode())
        {
            if (this.writer is IGrowableWriter grower)
            {
                // Go: the length of the text, also for a declaration file, which is a small part of it.
                grower.Grow(sourceFile.Text().Length / (WritesDeclarations ? 8 : 1));
            }
        }

        switch (node.Kind)
        {
            // Pseudo-literals
            case Kind.TemplateHead:
                emitTemplateHead(node);
                break;
            case Kind.TemplateMiddle:
                emitTemplateMiddle(node);
                break;
            case Kind.TemplateTail:
                emitTemplateTail(node);
                break;

            // Identifiers
            case Kind.Identifier:
                emitIdentifierName(node);
                break;

            // PrivateIdentifiers
            case Kind.PrivateIdentifier:
                emitPrivateIdentifier(node);
                break;

            // Parse tree nodes
            // Names
            case Kind.QualifiedName:
                emitQualifiedName(node);
                break;
            case Kind.ComputedPropertyName:
                emitComputedPropertyName(node);
                break;

            // Signature elements
            case Kind.TypeParameter:
                emitTypeParameter(node);
                break;
            case Kind.Parameter:
                emitParameter(node);
                break;
            case Kind.Decorator:
                emitDecorator(node);
                break;

            // Type members
            case Kind.PropertySignature:
                emitPropertySignature(node);
                break;
            case Kind.PropertyDeclaration:
                emitPropertyDeclaration(node);
                break;
            case Kind.MethodSignature:
                emitMethodSignature(node);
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
            case Kind.CallSignature:
                emitCallSignature(node);
                break;
            case Kind.ConstructSignature:
                emitConstructSignature(node);
                break;
            case Kind.IndexSignature:
                emitIndexSignature(node);
                break;

            // Binding patterns
            case Kind.ObjectBindingPattern:
                emitObjectBindingPattern(node);
                break;
            case Kind.ArrayBindingPattern:
                emitArrayBindingPattern(node);
                break;
            case Kind.BindingElement:
                emitBindingElement(node);
                break;

            // Misc
            case Kind.TemplateSpan:
                emitTemplateSpan(node);
                break;
            case Kind.SemicolonClassElement:
                emitSemicolonClassElement(node);
                break;

            // Declarations (non-statement)
            case Kind.VariableDeclaration:
                emitVariableDeclaration(node);
                break;
            case Kind.VariableDeclarationList:
                emitVariableDeclarationList(node);
                break;
            case Kind.ModuleBlock:
                emitModuleBlock(node);
                break;
            case Kind.CaseBlock:
                emitCaseBlock(node);
                break;
            case Kind.ImportClause:
                emitImportClause(node);
                break;
            case Kind.NamespaceImport:
                emitNamespaceImport(node);
                break;
            case Kind.NamespaceExport:
                emitNamespaceExport(node);
                break;
            case Kind.NamedImports:
                emitNamedImports(node);
                break;
            case Kind.ImportSpecifier:
                emitImportSpecifier(node);
                break;
            case Kind.NamedExports:
                emitNamedExports(node);
                break;
            case Kind.ExportSpecifier:
                emitExportSpecifier(node);
                break;
            case Kind.ImportAttributes:
                emitImportAttributes(node);
                break;
            case Kind.ImportAttribute:
                emitImportAttribute(node);
                break;

            // Module references
            case Kind.ExternalModuleReference:
                emitExternalModuleReference(node);
                break;

            // JSX (non-expression)
            case Kind.JsxText:
                emitJsxText(node);
                break;
            case Kind.JsxOpeningElement:
                emitJsxOpeningElement(node);
                break;
            case Kind.JsxOpeningFragment:
                emitJsxOpeningFragment(node);
                break;
            case Kind.JsxClosingElement:
                emitJsxClosingElement(node);
                break;
            case Kind.JsxClosingFragment:
                emitJsxClosingFragment(node);
                break;
            case Kind.JsxAttribute:
                emitJsxAttribute(node);
                break;
            case Kind.JsxAttributes:
                emitJsxAttributes(node);
                break;
            case Kind.JsxSpreadAttribute:
                emitJsxSpreadAttribute(node);
                break;
            case Kind.JsxExpression:
                emitJsxExpression(node);
                break;
            case Kind.JsxNamespacedName:
                emitJsxNamespacedName(node);
                break;

            // Clauses
            case Kind.CaseClause:
                emitCaseClause(node);
                break;
            case Kind.DefaultClause:
                emitDefaultClause(node);
                break;
            case Kind.HeritageClause:
                emitHeritageClause(node);
                break;
            case Kind.CatchClause:
                emitCatchClause(node);
                break;

            // Property assignments
            case Kind.PropertyAssignment:
                emitPropertyAssignment(node);
                break;
            case Kind.ShorthandPropertyAssignment:
                emitShorthandPropertyAssignment(node);
                break;
            case Kind.SpreadAssignment:
                emitSpreadAssignment(node);
                break;

            // Enum
            case Kind.EnumMember:
                emitEnumMember(node);
                break;

            // Top-level nodes
            case Kind.SourceFile:
                emitSourceFile(node.AsSourceFile());
                break;

            // Transformation nodes
            case Kind.NotEmittedTypeElement:
                emitNotEmittedTypeElement(node);
                break;

            default:
                if (AstUtil.IsTypeNode(node))
                {
                    emitTypeNodeOutsideExtends(node);
                }
                else if (AstUtil.IsStatement(node))
                {
                    emitStatement(node);
                }
                else if (AstUtil.IsExpression(node))
                {
                    emitExpression(node, OperatorPrecedence.Lowest);
                }
                else if (AstUtil.IsKeywordKind(node.Kind))
                {
                    emitKeywordNode(node);
                }
                else if (AstUtil.IsPunctuationKind(node.Kind))
                {
                    emitPunctuationNode(node);
                }
                else if (AstUtil.IsJSDocKind(node.Kind))
                {
                    emitJSDocNode(node);
                }
                else
                {
                    throw new InvalidOperationException("unhandled Node: " + node.Kind.String());
                }
                break;
        }

        currentSourceFile = savedCurrentSourceFile;
        this.writer = savedWriter;
        plainWriter = savedWriter as textWriter;
        uniqueHelperNames = savedUniqueHelperNames;
        sourceMapsDisabled = savedSourceMapsDisabled;
        this.sourceMapGenerator = savedSourceMapGenerator;
        sourceMapSource = savedSourceMapSource;
        sourceMapSourceIndex = savedSourceMapSourceIndex;
        sourceMapLineCharCache = savedSourceMapLineCharCache;
    }
}
