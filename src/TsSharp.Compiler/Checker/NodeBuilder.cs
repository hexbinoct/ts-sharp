// Ported from TypeScript v7.1.2: tsc/internal/checker/nodebuilder.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class NodeBuilder
{
    // EmitContext implements NodeBuilderInterface.
    public EmitContext EmitContext()
    {
        return impl.e;
    }

    internal void enterContext(Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        var verbosityLevel = -1;
        var maxTruncationLength = 0;
        if (verbosity != null)
        {
            verbosityLevel = verbosity.Level;
            maxTruncationLength = verbosity.MaxTruncationLength;
        }
        (ctxStack ??= new()).Add(impl.ctx);
        impl.ctx = new NodeBuilderContext
        {
            host = host,
            tracker = tracker,
            flags = flags,
            internalFlags = internalFlags,
            maxExpansionDepth = verbosityLevel,
            maxTruncationLength = maxTruncationLength,
            enclosingDeclaration = enclosingDeclaration,
            enclosingFile = AstUtil.GetSourceFileOfNode(enclosingDeclaration),
            inferTypeParameters = [],
            symbolDepth = new Dictionary<CompositeSymbolIdentity, int>(),
            trackedSymbols = new List<TrackedSymbolArgs>(),
            reverseMappedStack = new List<Symbol>(),
            enclosingSymbolTypes = new Dictionary<SymbolId, Type>(),
            remappedSymbolReferences = new Dictionary<SymbolId, Symbol>(),
            // Go: these collections are value fields whose zero value is ready to use; the C# classes need instances.
            typeParameterNames = new CopyOnWriteMap<TypeId, Identifier>(),
            typeParameterNamesByText = new CopyOnWriteSet<string>(),
            typeParameterNamesByTextNextNameCount = new CopyOnWriteMap<string, int>(),
            typeParameterSymbolList = new CopyOnWriteSet<SymbolId>(),
        };
        tracker = NewSymbolTrackerImpl(impl.ctx, tracker);
        impl.ctx.tracker = tracker;
    }

    // propagateVerbosityOut copies expansion signals from the context to the VerbosityContext output.
    internal void propagateVerbosityOut()
    {
        if (verbosity != null)
        {
            // Only set to true, never clear — multiple calls share the same VerbosityContext
            if (impl.ctx.canIncreaseExpansionDepth)
            {
                verbosity.CanIncreaseVerbosity = true;
            }
            if (impl.ctx.expansionTruncated)
            {
                verbosity.Truncated = true;
            }
        }
    }

    internal void popContext()
    {
        var stackSize = len(ctxStack);
        if (stackSize == 0)
        {
            impl.ctx = null;
        }
        else
        {
            impl.ctx = ctxStack[stackSize - 1];
            ctxStack.RemoveAt(stackSize - 1);
        }
    }

    internal Node exitContext(Node result)
    {
        propagateVerbosityOut();
        exitContextCheck();
        try
        {
            if (impl.ctx.encounteredError)
            {
                return null;
            }
            return result;
        }
        finally
        {
            popContext();
        }
    }

    internal Node[] exitContextSlice(NodeSlice result)
    {
        propagateVerbosityOut();
        exitContextCheck();
        try
        {
            if (impl.ctx.encounteredError)
            {
                return null;
            }
            return result;
        }
        finally
        {
            popContext();
        }
    }

    internal void exitContextCheck()
    {
        if (impl.ctx.truncating && (impl.ctx.flags & Flags.NoTruncation) != 0)
        {
            impl.ctx.tracker.ReportTruncationError();
        }
    }

    // IndexInfoToIndexSignatureDeclaration implements NodeBuilderInterface.
    public Node IndexInfoToIndexSignatureDeclaration(IndexInfo info, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.indexInfoToIndexSignatureDeclarationHelper(info, null));
    }

    // SerializeReturnTypeForSignature implements NodeBuilderInterface.
    public Node SerializeReturnTypeForSignature(Node signatureDeclaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        var signature = impl.ch.getSignatureFromDeclaration(signatureDeclaration);
        var (_, cleanup) = impl.enterSignatureScope(signature);
        var result = impl.serializeReturnTypeForSignature(signature, true);
        cleanup();
        return exitContext(result);
    }

    public Node[] SerializeTypeParametersForSignature(Node signatureDeclaration, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        var symbol = impl.ch.getSymbolOfDeclaration(signatureDeclaration);
        var typeParams = SymbolToTypeParameterDeclarations(symbol, enclosingDeclaration, flags, internalFlags, tracker);
        return exitContextSlice(typeParams);
    }

    // SerializeTypeForDeclaration implements NodeBuilderInterface.
    public Node SerializeTypeForDeclaration(Node declaration, Symbol symbol, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.serializeTypeForDeclaration(declaration, null, symbol, true));
    }

    // SerializeTypeForExpression implements NodeBuilderInterface.
    public Node SerializeTypeForExpression(Node expr, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.serializeTypeForExpression(expr));
    }

    // SignatureToSignatureDeclaration implements NodeBuilderInterface.
    public Node SignatureToSignatureDeclaration(Signature signature, Kind kind, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.signatureToSignatureDeclarationHelper(signature, kind, null));
    }

    // ExpandSymbolForHover produces declaration nodes for a symbol with verbosity level support.
    public Node[] ExpandSymbolForHover(Symbol symbol, SymbolFlags meaning)
    {
        enterContext(null, Flags.IgnoreErrors | Flags.MultilineObjectLiterals | Flags.UseAliasDefinedOutsideCurrentScope, InternalFlags.None, null);

        // Push the declared type onto the type stack to prevent re-expansion.
        // We push a nil sentinel after the real type so that isTypeOnStack
        // (which skips the last element) still checks declaredType.
        var declaredType = impl.ch.getDeclaredTypeOfSymbol(symbol);
        (impl.ctx.typeStack ??= new()).Add(declaredType);
        impl.ctx.typeStack.Add(null);

        var nodes = impl.expandSymbolForHover(symbol);

        impl.ctx.typeStack.RemoveRange(impl.ctx.typeStack.Count - 2, 2);

        propagateVerbosityOut();

        // Simplify declarations by applying original modifiers
        var result = new List<Node>(len(nodes));
        foreach (var node in nodes ?? [])
        {
            switch (node.Kind)
            {
                case Kind.ClassDeclaration:
                    result.Add(simplifyClassDeclaration(impl.f, node, symbol));
                    break;
                case Kind.EnumDeclaration:
                    result.Add(simplifyModifiers(impl.f, node, AstUtil.IsEnumDeclaration, symbol));
                    break;
                case Kind.InterfaceDeclaration:
                    if ((meaning & SymbolFlags.Interface) != 0)
                    {
                        result.Add(simplifyModifiers(impl.f, node, AstUtil.IsInterfaceDeclaration, symbol));
                    }
                    break;
                case Kind.ModuleDeclaration:
                    result.Add(simplifyModifiers(impl.f, node, AstUtil.IsModuleDeclaration, symbol));
                    break;
            }
        }

        return exitContextSlice(result.ToArray());
    }

    // SymbolToEntityName implements NodeBuilderInterface.
    public Node SymbolToEntityName(Symbol symbol, SymbolFlags meaning, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.symbolToName(symbol, meaning, false));
    }

    // SymbolToExpression implements NodeBuilderInterface.
    public Node SymbolToExpression(Symbol symbol, SymbolFlags meaning, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.symbolToExpression(symbol, meaning));
    }

    // SymbolToNode implements NodeBuilderInterface.
    public Node SymbolToNode(Symbol symbol, SymbolFlags meaning, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.symbolToNode(symbol, meaning));
    }

    // SymbolToParameterDeclaration implements NodeBuilderInterface.
    // Go has a value receiver here: the context is pushed onto and popped off a copy's ctxStack, which leaves this
    // builder's stack as it was; pushing and popping the shared list has the same net effect.
    public Node SymbolToParameterDeclaration(Symbol symbol, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.symbolToParameterDeclaration(symbol, false));
    }

    // SymbolToTypeParameterDeclarations implements NodeBuilderInterface.
    public Node[] SymbolToTypeParameterDeclarations(Symbol symbol, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContextSlice(impl.symbolToTypeParameterDeclarations(symbol));
    }

    // TypeParameterToDeclaration implements NodeBuilderInterface.
    public Node TypeParameterToDeclaration(Type parameter, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.typeParameterToDeclaration(parameter));
    }

    // TypePredicateToTypePredicateNode implements NodeBuilderInterface.
    public Node TypePredicateToTypePredicateNode(TypePredicate predicate, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.typePredicateToTypePredicateNode(predicate));
    }

    // TypeToTypeNode implements NodeBuilderInterface.
    public Node TypeToTypeNode(Type typ, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.typeToTypeNode(typ));
    }

    public Node TryJSTypeNodeToTypeNode(Node node, Node enclosingDeclaration, Flags flags, InternalFlags internalFlags, SymbolTracker tracker)
    {
        enterContext(enclosingDeclaration, flags, internalFlags, tracker);
        return exitContext(impl.tryJSTypeNodeToTypeNode(node));
    }
}

public static partial class CheckerUtil
{
    internal static Node simplifyClassDeclaration(NodeFactory f, Node classDecl, Symbol symbol)
    {
        var classDeclarations = CoreUtil.Filter(symbol.Declarations(), AstUtil.IsClassLike);
        Node originalClassDecl;
        if (len(classDeclarations) > 0)
        {
            originalClassDecl = classDeclarations[0];
        }
        else
        {
            originalClassDecl = classDecl;
        }
        var modifiers = originalClassDecl.ModifierFlags() & ~(ModifierFlags.Export | ModifierFlags.Ambient);
        var isAnonymous = AstUtil.IsClassExpression(originalClassDecl);
        if (isAnonymous)
        {
            var cd = classDecl.AsClassDeclaration();
            classDecl = f.UpdateClassDeclaration(
                cd,
                classDecl.Modifiers(),
                null,
                cd.TypeParameters,
                cd.HeritageClauses,
                cd.Members);
        }
        return AstUtil.ReplaceModifiers(f, classDecl, f.NewModifierList(AstUtil.CreateModifiersFromModifierFlags(modifiers, f.NewModifier)));
    }

    internal static Node simplifyModifiers(NodeFactory f, Node newDecl, Func<Node, bool> isDeclKind, Symbol symbol)
    {
        var decls = CoreUtil.Filter(symbol.Declarations(), isDeclKind);
        Node declWithModifiers;
        if (len(decls) > 0)
        {
            declWithModifiers = decls[0];
        }
        else
        {
            declWithModifiers = newDecl;
        }
        var modifiers = declWithModifiers.ModifierFlags() & ~(ModifierFlags.Export | ModifierFlags.Ambient);
        return AstUtil.ReplaceModifiers(f, newDecl, f.NewModifierList(AstUtil.CreateModifiersFromModifierFlags(modifiers, f.NewModifier)));
    }

    // var _ NodeBuilderInterface = NewNodeBuilderAPI(nil, nil)

    public static NodeBuilder NewNodeBuilder(Checker ch, EmitContext e)
    {
        return NewNodeBuilderEx(ch, e, null /*idToSymbol*/);
    }

    public static NodeBuilder NewNodeBuilderEx(Checker ch, EmitContext e, Dictionary<Node, Symbol> idToSymbol)
    {
        var impl = newNodeBuilderImpl(ch, e, idToSymbol);
        return new NodeBuilder { impl = impl, ctxStack = new List<NodeBuilderContext>(1), host = ch.program };
    }
}

public sealed partial class Checker
{
    internal (NodeBuilder, Action) getNodeBuilder()
    {
        void releaseNodes()
        {
            typeToStringNodebuilder.EmitContext().Factory.ReleaseArenas(); // Allow any allocated nodes to be freed if they're no longer in a cache
            if (typeToStringNodebuilder.impl.ctx == null)
            {
                // Nested operations return during the outermost operation, so only the outermost one clears.
                typeToStringNodebuilder.EmitContext().ClearDisplayTypeArguments();
            }
        }
        if (typeToStringNodebuilder != null)
        {
            return (typeToStringNodebuilder, releaseNodes);
        }
        typeToStringNodebuilder = getNodeBuilderEx(null /*idToSymbol*/);
        return (typeToStringNodebuilder, releaseNodes);
    }

    internal NodeBuilder getNodeBuilderEx(Dictionary<Node, Symbol> idToSymbol)
    {
        var b = NewNodeBuilderEx(this, PrinterUtil.NewEmitContext(), idToSymbol);
        return b;
    }
}
