// Ported from TypeScript v7.1.2: tsc/internal/printer/emitflags.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.Printing;

/// <summary>Go: <c>printer.EmitFlags</c>. Members keep the Go <c>EF</c> prefix (use <c>using static TsSharp.Printing.EmitFlags;</c>).</summary>
[Flags]
public enum EmitFlags : uint
{
    EFSingleLine = 1u << 0, // The contents of this node should be emitted on a single line.
    EFMultiLine = 1u << 1, // The contents of this node should be emitted on multiple lines.
    EFNoLeadingSourceMap = 1u << 2, // Do not emit a leading source map location for this node.
    EFNoTrailingSourceMap = 1u << 3, // Do not emit a trailing source map location for this node.
    EFNoNestedSourceMaps = 1u << 4, // Do not emit source map locations for children of this node.
    EFNoTokenLeadingSourceMaps = 1u << 5, // Do not emit leading source map location for token nodes.
    EFNoTokenTrailingSourceMaps = 1u << 6, // Do not emit trailing source map location for token nodes.
    EFNoLeadingComments = 1u << 7, // Do not emit leading comments for this node.
    EFNoTrailingComments = 1u << 8, // Do not emit trailing comments for this node.
    EFNoNestedComments = 1u << 9, // Do not emit nested comments for children of this node.
    EFHelperName = 1u << 10, // The Identifier refers to an *unscoped* emit helper (one that is emitted at the top of the file)
    EFExportName = 1u << 11, // Ensure an export prefix is added for an identifier that points to an exported declaration with a local name (see SymbolFlags.ExportHasLocal).
    EFLocalName = 1u << 12, // Ensure an export prefix is not added for an identifier that points to an exported declaration.
    EFIndented = 1u << 13, // Adds an explicit extra indentation level for class and function bodies when printing (used to match old emitter).
    EFNoIndentation = 1u << 14, // Do not indent the node.
    EFReuseTempVariableScope = 1u << 15, // Reuse the existing temp variable scope during emit.
    EFCustomPrologue = 1u << 16, // Treat the statement as if it were a prologue directive (NOTE: Prologue directives are *not* transformed).
    EFNoAsciiEscaping = 1u << 17, // When synthesizing nodes that lack an original node or textSourceNode, we want to write the text on the node with ASCII escaping substitutions.
    EFExternalHelpers = 1u << 18, // This source file has external helpers
    EFStartOnNewLine = 1u << 19, // Start this node on a new line
    EFIndirectCall = 1u << 20, // Emit CallExpression as an indirect call: `(0, f)()`
    EFAsyncFunctionBody = 1u << 21, // The node was originally an async function body.
    EFNoLexicalArguments = 1u << 22, // Do not capture `arguments` for this arrow function. Set on arrows lowered from class static blocks, where `arguments` is an error; preserves Strada's emit behavior.
    EFTransformPrivateStaticElements = 1u << 23, // Indicates static private elements in a file or class should be transformed regardless of --target (used by esDecorators transform).
    EFNoLexicalThis = 1u << 24, // Do not capture `this` for this node's subtree. Set on relocated static initializers, where `this` is handled by the class fields transform.
    EFNone = 0,
    EFNoSourceMap = EFNoLeadingSourceMap | EFNoTrailingSourceMap, // Do not emit a source map location for this node.
    EFNoTokenSourceMaps = EFNoTokenLeadingSourceMaps | EFNoTokenTrailingSourceMaps, // Do not emit source map locations for tokens of this node.
    EFNoComments = EFNoLeadingComments | EFNoTrailingComments, // Do not emit comments for this node.
}
