// Ported from TypeScript v7.1.2: tsc/internal/checker/printer.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    // TODO: Memoize once per checker to retain threadsafety
    internal static Printer createPrinterWithDefaults(EmitContext emitContext)
    {
        return PrinterUtil.NewPrinter(new PrinterOptions(), new PrintHandlers(), emitContext);
    }

    internal static Printer createPrinterWithRemoveComments(EmitContext emitContext)
    {
        return PrinterUtil.NewPrinter(new PrinterOptions { RemoveComments = true }, new PrintHandlers(), emitContext);
    }

    internal static Printer createPrinterWithRemoveCommentsOmitTrailingSemicolon(EmitContext emitContext)
    {
        return PrinterUtil.NewPrinter(new PrinterOptions
        {
            RemoveComments = true,
            OmitTrailingSemicolon = true,
        }, new PrintHandlers(), emitContext);
    }

    internal static Printer createPrinterWithRemoveCommentsOmitTrailingSemicolonNeverAsciiEscape(EmitContext emitContext)
    {
        return PrinterUtil.NewPrinter(new PrinterOptions
        {
            RemoveComments = true,
            OmitTrailingSemicolon = true,
            NeverAsciiEscape = true,
        }, new PrintHandlers(), emitContext);
    }

    internal static Printer createPrinterWithRemoveCommentsNeverAsciiEscape(EmitContext emitContext)
    {
        return PrinterUtil.NewPrinter(new PrinterOptions
        {
            RemoveComments = true,
            NeverAsciiEscape = true,
        }, new PrintHandlers(), emitContext);
    }

    internal static Flags toNodeBuilderFlags(TypeFormatFlags flags)
    {
        return (Flags)(flags & TypeFormatFlags.NodeBuilderFlagsMask);
    }
}

public sealed partial class Checker
{
    public string TypeToString(Type t)
    {
        return typeToString(t, null);
    }

    internal string typeToString(Type t, Node enclosingDeclaration)
    {
        return typeToStringEx(t, enclosingDeclaration, TypeFormatFlags.AllowUniqueESSymbolType | TypeFormatFlags.UseAliasDefinedOutsideCurrentScope, null);
    }

    public string TypeToStringEx(Type t, Node enclosingDeclaration, TypeFormatFlags flags, VerbosityContext vc)
    {
        return typeToStringEx(t, enclosingDeclaration, flags, vc);
    }

    internal string typeToStringEx(Type t, Node enclosingDeclaration, TypeFormatFlags flags, VerbosityContext vc)
    {
        // Serialization of types can lead to (lazy) resolution of members, which can cause diagnostics that again require
        // serialization of types. This can potentially result in infinite recursion and stack overflows. To prevent that,
        // after a certain number of recursive invocations the function simply returns "?".
        if (serializationLevel >= maxSerializationLevel)
        {
            return "?";
        }
        var newLine = "";
        if ((flags & TypeFormatFlags.MultilineObjectLiterals) != 0)
        {
            newLine = "\n";
        }
        var writer = PrinterUtil.NewTextWriter(newLine, 0);
        var noTruncation = ((vc == null || vc.MaxTruncationLength == 0) && compilerOptions.NoErrorTruncation == Tristate.TSTrue) || ((flags & TypeFormatFlags.NoTruncation) != 0);
        var combinedFlags = toNodeBuilderFlags(flags) | Flags.IgnoreErrors;
        if (noTruncation)
        {
            combinedFlags = combinedFlags | Flags.NoTruncation;
        }
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            var oldVerbosity = nodeBuilder.verbosity;
            nodeBuilder.verbosity = vc;
            try
            {
                serializationLevel++;
                var typeNode = nodeBuilder.TypeToTypeNode(t, enclosingDeclaration, combinedFlags, InternalFlags.None, null);
                serializationLevel--;
                if (typeNode == null)
                {
                    throw new InvalidOperationException("should always get typenode");
                }
                // The unresolved type gets a synthesized comment on `any` to hint to users that it's not a plain `any`.
                // Otherwise, we always strip comments out.
                Printer p;
                if (t == unresolvedType)
                {
                    p = createPrinterWithDefaults(nodeBuilder.EmitContext());
                }
                else
                {
                    p = createPrinterWithRemoveComments(nodeBuilder.EmitContext());
                }
                SourceFile sourceFile = null;
                if (enclosingDeclaration != null)
                {
                    sourceFile = AstUtil.GetSourceFileOfNode(enclosingDeclaration);
                }
                p.Write(typeNode, sourceFile, writer, null);
                var result = writer.String();
                (writer as IGrowableWriter)?.Release();

                var maxLength = defaultMaximumTruncationLength * 2;
                if (vc != null && vc.MaxTruncationLength > 0)
                {
                    maxLength = vc.MaxTruncationLength * 10; // hard cutoff matching Strada's absoluteMaximumLength
                }
                if (noTruncation)
                {
                    maxLength = noTruncationMaximumTruncationLength * 2;
                }
                // UTF16: Go compares and slices UTF-8 byte lengths here; the truncation point can differ for non-ASCII text.
                if (maxLength > 0 && result != "" && result.Length >= maxLength)
                {
                    if (vc != null)
                    {
                        vc.Truncated = true;
                    }
                    return result.Substring(0, maxLength - "...".Length) + "...";
                }
                return result;
            }
            finally
            {
                nodeBuilder.verbosity = oldVerbosity;
            }
        }
        finally
        {
            release();
        }
    }

    public string SymbolToString(Symbol s)
    {
        return symbolToString(s);
    }

    internal string symbolToString(Symbol symbol)
    {
        return symbolToStringEx(symbol, null, SymbolFlags.All, SymbolFormatFlags.AllowAnyNodeKind);
    }

    public string SymbolToStringEx(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, SymbolFormatFlags flags)
    {
        return symbolToStringEx(symbol, enclosingDeclaration, meaning, flags);
    }

    internal string symbolToStringEx(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning, SymbolFormatFlags flags)
    {
        var (writer, putWriter) = PrinterUtil.GetSingleLineStringWriter();
        using (putWriter)
        {
            var nodeFlags = Flags.IgnoreErrors;
            var internalNodeFlags = InternalFlags.None;
            if ((flags & SymbolFormatFlags.UseOnlyExternalAliasing) != 0)
            {
                nodeFlags |= Flags.UseOnlyExternalAliasing;
            }
            if ((flags & SymbolFormatFlags.WriteTypeParametersOrArguments) != 0)
            {
                nodeFlags |= Flags.WriteTypeParametersInQualifiedName;
            }
            if ((flags & SymbolFormatFlags.UseAliasDefinedOutsideCurrentScope) != 0)
            {
                nodeFlags |= Flags.UseAliasDefinedOutsideCurrentScope;
            }
            if ((flags & SymbolFormatFlags.DoNotIncludeSymbolChain) != 0)
            {
                internalNodeFlags |= InternalFlags.DoNotIncludeSymbolChain;
            }
            if ((flags & SymbolFormatFlags.WriteComputedProps) != 0)
            {
                internalNodeFlags |= InternalFlags.WriteComputedProps;
            }

            var (nodeBuilder, release) = getNodeBuilder();
            try
            {
                SourceFile sourceFile = null;
                if (enclosingDeclaration != null)
                {
                    sourceFile = AstUtil.GetSourceFileOfNode(enclosingDeclaration);
                }
                Printer printer_;
                // add neverAsciiEscape for GH#39027
                if (enclosingDeclaration != null && enclosingDeclaration.Kind == Kind.SourceFile)
                {
                    printer_ = createPrinterWithRemoveCommentsOmitTrailingSemicolonNeverAsciiEscape(nodeBuilder.EmitContext());
                }
                else
                {
                    printer_ = createPrinterWithRemoveCommentsOmitTrailingSemicolon(nodeBuilder.EmitContext());
                }

                Func<Symbol, SymbolFlags, Node, Flags, InternalFlags, SymbolTracker, Node> builder;
                if ((flags & SymbolFormatFlags.AllowAnyNodeKind) != 0)
                {
                    builder = nodeBuilder.SymbolToNode;
                }
                else
                {
                    builder = nodeBuilder.SymbolToEntityName;
                }
                var entity = builder(symbol, meaning, enclosingDeclaration, nodeFlags, internalNodeFlags, null); // TODO: GH#18217
                printer_.Write(entity, sourceFile /*sourceFile*/, writer, null); // TODO: GH#18217
                return writer.String();
            }
            finally
            {
                release();
            }
        }
    }

    internal string signatureToString(Signature signature)
    {
        return signatureToStringEx(signature, null, TypeFormatFlags.None, null);
    }

    public string SignatureToStringEx(Signature signature, Node enclosingDeclaration, TypeFormatFlags flags, VerbosityContext vc)
    {
        return signatureToStringEx(signature, enclosingDeclaration, flags, vc);
    }

    internal string signatureToStringEx(Signature signature, Node enclosingDeclaration, TypeFormatFlags flags, VerbosityContext vc)
    {
        var isConstructor = (signature.flags & SignatureFlags.Construct) != 0 && (flags & TypeFormatFlags.WriteCallStyleSignature) == 0;
        Kind sigOutput;
        if ((flags & TypeFormatFlags.WriteArrowStyleSignature) != 0)
        {
            sigOutput = isConstructor ? Kind.ConstructorType : Kind.FunctionType;
        }
        else
        {
            sigOutput = isConstructor ? Kind.ConstructSignature : Kind.CallSignature;
        }

        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            var oldVerbosity = nodeBuilder.verbosity;
            nodeBuilder.verbosity = vc;
            try
            {
                var combinedFlags = toNodeBuilderFlags(flags) | Flags.IgnoreErrors | Flags.WriteTypeParametersInQualifiedName;
                var sig = nodeBuilder.SignatureToSignatureDeclaration(signature, sigOutput, enclosingDeclaration, combinedFlags, InternalFlags.None, null);
                var p = createPrinterWithRemoveCommentsOmitTrailingSemicolonNeverAsciiEscape(nodeBuilder.EmitContext());
                SourceFile sourceFile = null;
                if (enclosingDeclaration != null)
                {
                    sourceFile = AstUtil.GetSourceFileOfNode(enclosingDeclaration);
                }
                if ((flags & TypeFormatFlags.MultilineObjectLiterals) != 0)
                {
                    var multiWriter = PrinterUtil.NewTextWriter("\n", 0);
                    p.Write(sig, sourceFile, multiWriter, null);
                    return multiWriter.String();
                }
                var (writer, putWriter) = PrinterUtil.GetSingleLineStringWriter();
                using (putWriter)
                {
                    p.Write(sig, sourceFile, writer, null);
                    return writer.String();
                }
            }
            finally
            {
                nodeBuilder.verbosity = oldVerbosity;
            }
        }
        finally
        {
            release();
        }
    }

    internal string typePredicateToString(TypePredicate typePredicate)
    {
        return typePredicateToStringEx(typePredicate, null, TypeFormatFlags.UseAliasDefinedOutsideCurrentScope);
    }

    public string TypePredicateToStringEx(TypePredicate typePredicate, Node enclosingDeclaration, TypeFormatFlags flags)
    {
        return typePredicateToStringEx(typePredicate, enclosingDeclaration, flags);
    }

    internal string typePredicateToStringEx(TypePredicate typePredicate, Node enclosingDeclaration, TypeFormatFlags flags)
    {
        var (writer, putWriter) = PrinterUtil.GetSingleLineStringWriter();
        using (putWriter)
        {
            var (nodeBuilder, release) = getNodeBuilder();
            try
            {
                var combinedFlags = toNodeBuilderFlags(flags) | Flags.IgnoreErrors | Flags.WriteTypeParametersInQualifiedName;
                var predicate = nodeBuilder.TypePredicateToTypePredicateNode(typePredicate, enclosingDeclaration, combinedFlags, InternalFlags.None, null); // TODO: GH#18217
                var printer_ = createPrinterWithRemoveComments(nodeBuilder.EmitContext());
                SourceFile sourceFile = null;
                if (enclosingDeclaration != null)
                {
                    sourceFile = AstUtil.GetSourceFileOfNode(enclosingDeclaration);
                }
                printer_.Write(predicate, sourceFile /*sourceFile*/, writer, null);
                return writer.String();
            }
            finally
            {
                release();
            }
        }
    }

    internal string valueToString(object value)
    {
        return ValueToString(value);
    }

    internal Type[] formatUnionTypes(Type[] types, bool expandingEnum)
    {
        List<Type> result = null;
        TypeFlags flags = 0;
        for (var i = 0; i < len(types); i++)
        {
            var t = types[i];
            flags |= t.flags;
            if ((t.flags & TypeFlags.Nullable) == 0)
            {
                if ((t.flags & TypeFlags.BooleanLiteral) != 0 || (!expandingEnum && (t.flags & TypeFlags.EnumLike) != 0))
                {
                    Type baseType;
                    if ((t.flags & TypeFlags.BooleanLiteral) != 0)
                    {
                        baseType = booleanType;
                    }
                    else
                    {
                        baseType = getBaseTypeOfEnumLikeType(t);
                    }
                    if ((baseType.flags & TypeFlags.Union) != 0)
                    {
                        var count = len(baseType.AsUnionType().types);
                        if (i + count <= len(types) && getRegularTypeOfLiteralType(types[i + count - 1]) == getRegularTypeOfLiteralType(baseType.AsUnionType().types[count - 1]))
                        {
                            (result ??= new()).Add(baseType);
                            i += count - 1;
                            continue;
                        }
                    }
                }
                (result ??= new()).Add(t);
            }
        }
        if ((flags & TypeFlags.Null) != 0)
        {
            (result ??= new()).Add(nullType);
        }
        if ((flags & TypeFlags.Undefined) != 0)
        {
            (result ??= new()).Add(undefinedType);
        }
        return result?.ToArray();
    }

    public Node TypeToTypeNode(Type t, Node enclosingDeclaration, Flags flags, Dictionary<Node, Symbol> idToSymbol)
    {
        flags &= ~hoverOnlyNodeBuilderFlags;
        var nodeBuilder = getNodeBuilderEx(idToSymbol);
        return nodeBuilder.TypeToTypeNode(t, enclosingDeclaration, flags, InternalFlags.None, null);
    }

    public Node SignatureToSignatureDeclaration(Signature signature, Kind kind, Node enclosingDeclaration, Flags flags)
    {
        flags &= ~hoverOnlyNodeBuilderFlags;
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            return nodeBuilder.SignatureToSignatureDeclaration(signature, kind, enclosingDeclaration, flags, InternalFlags.None, null);
        }
        finally
        {
            release();
        }
    }

    public Node SymbolToEntityName(Symbol symbol, SymbolFlags meaning, Node enclosingDeclaration, Flags flags)
    {
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            return nodeBuilder.SymbolToEntityName(symbol, meaning, enclosingDeclaration, flags, InternalFlags.None, null);
        }
        finally
        {
            release();
        }
    }

    public Node SymbolToExpression(Symbol symbol, SymbolFlags meaning, Node enclosingDeclaration, Flags flags)
    {
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            return nodeBuilder.SymbolToExpression(symbol, meaning, enclosingDeclaration, flags, InternalFlags.None, null);
        }
        finally
        {
            release();
        }
    }

    public Node SymbolToParameterDeclaration(Symbol symbol, Node enclosingDeclaration, Flags flags)
    {
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            return nodeBuilder.SymbolToParameterDeclaration(symbol, enclosingDeclaration, flags, InternalFlags.None, null);
        }
        finally
        {
            release();
        }
    }

    public Node[] SymbolToTypeParameterDeclarations(Symbol symbol, Node enclosingDeclaration, Flags flags)
    {
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            return nodeBuilder.SymbolToTypeParameterDeclarations(symbol, enclosingDeclaration, flags, InternalFlags.None, null);
        }
        finally
        {
            release();
        }
    }

    public Node TypeParameterToDeclaration(Type parameter, Node enclosingDeclaration, Flags flags)
    {
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            return nodeBuilder.TypeParameterToDeclaration(parameter, enclosingDeclaration, flags, InternalFlags.None, null);
        }
        finally
        {
            release();
        }
    }

    public Node IndexInfoToIndexSignatureDeclaration(IndexInfo info, Node enclosingDeclaration, Flags flags)
    {
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            return nodeBuilder.IndexInfoToIndexSignatureDeclaration(info, enclosingDeclaration, flags, InternalFlags.None, null);
        }
        finally
        {
            release();
        }
    }

    // ExpandSymbolForHover produces declaration strings for a symbol with verbosity support for expandable hover.
    public string ExpandSymbolForHover(Symbol symbol, SymbolFlags meaning, VerbosityContext vc)
    {
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            var oldVerbosity = nodeBuilder.verbosity;
            nodeBuilder.verbosity = vc;
            try
            {
                var nodes = nodeBuilder.ExpandSymbolForHover(symbol, meaning);
                if (len(nodes) == 0)
                {
                    return "";
                }
                var p = createPrinterWithRemoveComments(nodeBuilder.EmitContext());
                SourceFile sourceFile = null;
                if (symbol.ValueDeclaration() != null)
                {
                    sourceFile = AstUtil.GetSourceFileOfNode(symbol.ValueDeclaration());
                }
                var b = new StringBuilder();
                for (var i = 0; i < nodes.Length; i++)
                {
                    if (i > 0)
                    {
                        b.Append('\n');
                    }
                    b.Append(p.Emit(nodes[i], sourceFile));
                }
                return b.ToString();
            }
            finally
            {
                nodeBuilder.verbosity = oldVerbosity;
            }
        }
        finally
        {
            release();
        }
    }

    // TypeParameterToStringEx renders a type parameter declaration (e.g. "T extends Foo") with optional verbosity support.
    public string TypeParameterToStringEx(Type t, Node enclosingDeclaration, VerbosityContext vc)
    {
        var (nodeBuilder, release) = getNodeBuilder();
        try
        {
            var oldVerbosity = nodeBuilder.verbosity;
            nodeBuilder.verbosity = vc;
            try
            {
                var typeParamNode = nodeBuilder.TypeParameterToDeclaration(t, enclosingDeclaration, Flags.IgnoreErrors, InternalFlags.None, null);
                if (typeParamNode == null)
                {
                    return TypeToString(t);
                }
                var p = createPrinterWithRemoveComments(nodeBuilder.EmitContext());
                SourceFile sourceFile = null;
                if (enclosingDeclaration != null)
                {
                    sourceFile = AstUtil.GetSourceFileOfNode(enclosingDeclaration);
                }
                return p.Emit(typeParamNode, sourceFile);
            }
            finally
            {
                nodeBuilder.verbosity = oldVerbosity;
            }
        }
        finally
        {
            release();
        }
    }

    public Node TypeToTypeNodeEx(Type t, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, Dictionary<Node, Symbol> idToSymbol)
    {
        var nodeBuilder = getNodeBuilderEx(idToSymbol);
        return nodeBuilder.TypeToTypeNode(t, enclosingDeclaration, flags, internalFlags, null);
    }

    public Node TypePredicateToTypePredicateNode(TypePredicate t, Node enclosingDeclaration, Flags flags, Dictionary<Node, Symbol> idToSymbol)
    {
        var nodeBuilder = getNodeBuilderEx(idToSymbol);
        return nodeBuilder.TypePredicateToTypePredicateNode(t, enclosingDeclaration, flags, InternalFlags.None, null);
    }
}
