// Ported from TypeScript v7.1.2: tsc/internal/checker/nodecopy.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.NodeBuilding;
using TsSharp.Printing;
using TsSharp.TsPath;
using static TsSharp.Checking.CheckerUtil;
using static TsSharp.Printing.EmitFlags;

namespace TsSharp.Checking;

public sealed partial class NodeBuilderImpl
{
    internal Node reuseNode(Node node)
    {
        if (node == null)
        {
            return node;
        }

        return tryReuseExistingNodeHelper(node);
    }

    internal Node tryJSTypeNodeToTypeNode(Node node) => reuseNode(node);

    internal Node reuseName(Node node, bool isMethod)
    {
        var res = reuseNode(node);
        if (res == null)
        {
            return res;
        }

        var (text, ok) = AstUtil.TryGetTextOfPropertyName(res);
        if (!ok)
        {
            return res;
        }

        var kind = classifyPropertyName(text, AstUtil.IsStringLiteral(res), isMethod);
        if (AstUtil.IsIdentifier(res) && kind == propertyNameNodeKind.Identifier)
        {
            return res;
        }
        if (AstUtil.IsStringLiteral(res) && kind == propertyNameNodeKind.StringLiteral)
        {
            return res;
        }

        Node renamed;
        switch (kind)
        {
            case propertyNameNodeKind.Identifier:
                renamed = newIdentifier(text, null);
                break;
            case propertyNameNodeKind.StringLiteral:
                renamed = f.NewStringLiteral(text, TokenFlags.None);
                break;
            default:
                return res;
        }
        e.SetOriginal(renamed, res);
        return setTextRange(renamed, res);
    }

    internal Node reuseTypeNode(Node node)
    {
        if (node == null)
        {
            return node;
        }
        var r = reuseNode(node);
        if (r != null)
        {
            // After successful reuse during hover, probe the reused AST for expandable
            // type references so canIncreaseExpansionDepth is set even though
            // typeToTypeNode (and shouldExpandType) were never called.
            if (ctx.maxExpansionDepth >= 0 && !ctx.canIncreaseExpansionDepth)
            {
                walkNodeForExpandability(node);
            }
            return r;
        }
        ctx.tracker.ReportInferenceFallback(node);
        var t = getTypeFromTypeNode(node, false);
        return typeToTypeNode(t);
    }

    // walkNodeForExpandability walks a reused AST node tree, calling checkTypeExpandability
    // on each type reference, type predicate, or import type node.
    // Short-circuits once canIncreaseExpansionDepth is set.
    internal void walkNodeForExpandability(Node node)
    {
        if (ctx.canIncreaseExpansionDepth || node == null)
        {
            return;
        }
        // Check these explicitly so we look into type arguments wehther or not they are in the tree or not.
        if (AstUtil.IsTypeReferenceNode(node) || AstUtil.IsExpressionWithTypeArguments(node) || AstUtil.IsTypePredicateNode(node) || AstUtil.IsImportTypeNode(node))
        {
            var t = getTypeFromTypeNode(node, false);
            if (t != null)
            {
                checkTypeExpandability(t);
                if (ctx.canIncreaseExpansionDepth)
                {
                    return;
                }
            }
        }
        node.ForEachChild(child =>
        {
            walkNodeForExpandability(child);
            return ctx.canIncreaseExpansionDepth;
        });
    }
}

internal sealed partial class recoveryBoundary
{
    internal void markError(Action f)
    {
        hadError = true;
        if (f != null)
        {
            (deferredReports ??= new()).Add(f);
        }
    }

    internal originalRecoveryScopeState startRecoveryScope()
    {
        var trackedSymbolsTop = len(ctx.trackedSymbols);
        var unreportedErrorsTop = len(deferredReports);
        return new originalRecoveryScopeState { trackedSymbolsTop = trackedSymbolsTop, unreportedErrorsTop = unreportedErrorsTop, hadError = hadError };
    }

    internal void endRecoveryScope(originalRecoveryScopeState state)
    {
        hadError = state.hadError;
        if (ctx.trackedSymbols != null)
        {
            ctx.trackedSymbols.RemoveRange(state.trackedSymbolsTop, ctx.trackedSymbols.Count - state.trackedSymbolsTop);
        }
        if (deferredReports != null)
        {
            deferredReports.RemoveRange(state.unreportedErrorsTop, deferredReports.Count - state.unreportedErrorsTop);
        }
    }
}

internal sealed partial class wrappingTracker
{
    public void PopErrorFallbackNode() => wrapped.PopErrorFallbackNode();

    public void PushErrorFallbackNode(Node node) => wrapped.PushErrorFallbackNode(node);

    public void ReportCyclicStructureError() => bound.markError(wrapped.ReportCyclicStructureError);

    public void ReportInaccessibleThisError() => bound.markError(wrapped.ReportInaccessibleThisError);

    public void ReportInaccessibleUniqueSymbolError() => bound.markError(wrapped.ReportInaccessibleUniqueSymbolError);

    public void ReportInferenceFallback(Node node) => wrapped.ReportInferenceFallback(node); // Should this also be deferred?

    public void ReportLikelyUnsafeImportRequiredError(string specifier, string symbolName) =>
        bound.markError(() => wrapped.ReportLikelyUnsafeImportRequiredError(specifier, symbolName));

    public void ReportNonSerializableProperty(string propertyName) =>
        bound.markError(() => wrapped.ReportNonSerializableProperty(propertyName));

    public void ReportNonlocalAugmentation(SourceFile containingFile, Symbol parentSymbol, Symbol augmentingSymbol) =>
        wrapped.ReportNonlocalAugmentation(containingFile, parentSymbol, augmentingSymbol); // Should this also be deferred?

    public void ReportPrivateInBaseOfClassExpression(string propertyName) =>
        bound.markError(() => wrapped.ReportPrivateInBaseOfClassExpression(propertyName));

    public void ReportTruncationError() => wrapped.ReportTruncationError(); // Should this also be deferred?

    public bool TrackSymbol(Symbol symbol, Node enclosingDeclaration, SymbolFlags meaning)
    {
        (bound.trackedSymbols ??= new()).Add(new TrackedSymbolArgs { symbol = symbol, enclosingDeclaration = enclosingDeclaration, meaning = meaning });
        return false;
    }
}

public static partial class CheckerUtil
{
    internal static wrappingTracker newWrappingTracker(SymbolTracker inner, recoveryBoundary bound) =>
        new wrappingTracker
        {
            wrapped = inner,
            bound = bound,
        };
}

public sealed partial class NodeBuilderImpl
{
    internal recoveryBoundary createRecoveryBoundary()
    {
        ch.checkNotCanceled();
        // Go shares the trackedSymbols slice; ctx.trackedSymbols is reset below and restored in finalizeBoundary, so a
        // snapshot is equivalent.
        var bound = new recoveryBoundary { ctx = ctx, oldTracker = ctx.tracker, oldTrackedSymbols = ctx.trackedSymbols?.ToArray(), oldEncounteredError = ctx.encounteredError, oldApproximateLength = ctx.approximateLength };
        var newTracker = NewSymbolTrackerImpl(ctx, newWrappingTracker(ctx.tracker, bound));
        ctx.tracker = newTracker;
        ctx.trackedSymbols = null;
        return bound;
    }

    internal bool finalizeBoundary(recoveryBoundary bound)
    {
        ctx.tracker = bound.oldTracker;
        ctx.trackedSymbols = bound.oldTrackedSymbols == null ? null : new List<TrackedSymbolArgs>(bound.oldTrackedSymbols);
        ctx.encounteredError = bound.oldEncounteredError;
        ctx.approximateLength = bound.oldApproximateLength;

        if (bound.deferredReports != null)
        {
            foreach (var f in bound.deferredReports)
            {
                f();
            }
        }
        if (bound.hadError)
        {
            return false;
        }
        if (bound.trackedSymbols != null)
        {
            foreach (var a in bound.trackedSymbols)
            {
                ctx.tracker.TrackSymbol(a.symbol, a.enclosingDeclaration, a.meaning);
            }
        }
        return true;
    }

    internal Node tryReuseExistingNodeHelper(Node existing)
    {
        var bound = createRecoveryBoundary();
        Node transformed;
        var v = getExistingNodeTreeVisitor(this, bound); // !!! TODO: Cache visitor and just reset bound+host builder? We try this for a *lot* of nodes.
        transformed = v.VisitNode(existing);
        if (!finalizeBoundary(bound))
        {
            return null;
        }
        ctx.approximateLength += existing.Loc.End - existing.Loc.Pos;
        return transformed;
    }

    internal string getModuleSpecifierOverride(Node parent, Node lit)
    {
        if (ctx.enclosingFile != AstUtil.GetSourceFileOfNode(lit))
        {
            var mode = ModuleKind.None;
            if (parent.AsImportTypeNode().Attributes != null)
            {
                (mode, _) = parent.AsImportTypeNode().Attributes.AsImportAttributes().GetResolutionModeOverride(null);
            }
            var name = lit.Text();
            var originalName = name;
            var nodeSymbol = tryGetResolvedSymbolFromTypeNode(parent);
            var meaning = SymbolFlags.Type;
            if (parent.AsImportTypeNode().IsTypeOf)
            {
                meaning = SymbolFlags.Value;
            }
            Symbol parentSymbol = null;
            if (nodeSymbol != null && ch.IsSymbolAccessible(nodeSymbol, ctx.enclosingDeclaration, meaning, false).Accessibility == SymbolAccessibility.Accessible)
            {
                parentSymbol = lookupSymbolChain(nodeSymbol, meaning, true)[0];
            }
            if (parentSymbol != null && IsExternalModuleSymbol(parentSymbol))
            {
                name = getSpecifierForModuleSymbol(parentSymbol, mode).specifier.AsString();
            }
            else
            {
                var targetFile = ch.getExternalModuleFileFromDeclaration(parent);
                if (targetFile != null)
                {
                    name = getSpecifierForModuleSymbol(targetFile.Symbol, mode).specifier.AsString();
                }
            }
            if (len(name) > 0 && name.Contains("/node_modules/", StringComparison.Ordinal))
            {
                ctx.encounteredError = true;
                ctx.tracker.ReportLikelyUnsafeImportRequiredError(name, "");
            }
            if (name != originalName)
            {
                return name;
            }
        }
        return "";
    }

    internal Node rewriteModuleSpecifier(Node parent, Node lit)
    {
        var newName = getModuleSpecifierOverride(parent, lit);
        if (len(newName) == 0)
        {
            newName = rewriteContentMappedModuleSpecifier(TsPathUtil.ToModuleSpecifier(lit.Text())).AsString();
            if (newName == lit.Text())
            {
                return lit;
            }
        }
        var res = f.NewStringLiteral(newName, TokenFlags.None);
        e.SetOriginal(res, lit);
        return res;
    }

    internal Node getEnclosingDeclarationIgnoringFakeScope()
    {
        var enc = ctx.enclosingDeclaration;
        while (enc != null && links.Get(enc).fakeScopeForSignatureDeclaration != null)
        {
            enc = enc.Parent;
        }
        return enc;
    }
}

public static partial class CheckerUtil
{
    internal static NodeVisitor getExistingNodeTreeVisitor(NodeBuilderImpl b, recoveryBoundary bound)
    {
        // TODO: wrap all these closures into methods on an object so we can guarantee we reuse the same memory on each invocation by reusing/resetting the object
        // instead of re-closing-over all of these each time we need a visitor. In theory the compiler could handle this, but in practice closure inlining hasn't been reliable
        NodeVisitor visitor = null;
        // note: also handles renaming type parameters renamed within the current context
        Node attachSymbolToLeftmostIdentifier(Node leftmost, Node node, Symbol sym)
        {
            NodeVisitor vis = null;
            Node visitorFunc(Node node)
            {
                if (node == leftmost)
                {
                    Type type_ = null;
                    Node name = null;
                    if (sym != null)
                    {
                        type_ = b.ch.getDeclaredTypeOfSymbol(sym);
                        if ((sym.Flags() & SymbolFlags.TypeParameter) != 0)
                        {
                            name = b.typeParameterToName(type_).AsNode();
                        }
                    }
                    if (name == null)
                    {
                        name = b.newIdentifier(node.Text(), sym);
                    }
                    name = b.setTextRange(name, node);
                    b.e.AddEmitFlags(name, EFNoAsciiEscaping);
                    return name;
                }
                return b.setTextRange(node.VisitEachChild(vis), node);
            }
            vis = AstUtil.NewNodeVisitor(visitorFunc, b.f, new NodeVisitorHooks());
            return visitorFunc(node);
        }
        (bool, Node, Symbol) trackExistingEntityName(Node node, Node overrideEnclosing)
        {
            var enclosingDeclaration = b.ctx.enclosingDeclaration;
            if (overrideEnclosing != null)
            {
                enclosingDeclaration = overrideEnclosing;
            }
            var introducesError = false;
            var leftmost = AstUtil.GetFirstIdentifier(node);
            if (AstUtil.IsInJSFile(node) && (AstUtil.IsExportsIdentifier(leftmost) || AstUtil.IsModuleExportsAccessExpression(leftmost.Parent) || (AstUtil.IsQualifiedName(leftmost.Parent) && AstUtil.IsModuleIdentifier(leftmost.Parent.AsQualifiedName().Left) && AstUtil.IsExportsIdentifier(leftmost.Parent.AsQualifiedName().Right))))
            {
                introducesError = true;
                return (introducesError, b.setTextRange(b.f.DeepCloneNode(node), node), null);
            }
            var meaning = getMeaningOfEntityNameReference(node);
            Symbol sym;
            if (AstUtil.IsThisIdentifier(leftmost))
            {
                // `this` isn't a bindable identifier - skip resolution, find a relevant `this` symbol directly and avoid exhaustive scope traversal
                sym = b.ch.getSymbolOfDeclaration(b.ch.getThisContainer(leftmost, false, false));
                if (b.ch.IsSymbolAccessible(sym, leftmost, meaning, false).Accessibility != SymbolAccessibility.Accessible)
                {
                    introducesError = true;
                    b.ctx.tracker.ReportInaccessibleThisError();
                }
                return (introducesError, attachSymbolToLeftmostIdentifier(leftmost, node, sym), null);
            }
            sym = b.ch.resolveEntityName(leftmost, meaning, true, true, null);
            if (b.ctx.enclosingDeclaration != null && !(sym != null && (sym.Flags() & SymbolFlags.TypeParameter) != 0))
            {
                sym = b.ch.getExportSymbolOfValueSymbolIfExported(sym);
                // Some declarations may be transplanted to a new location.
                // When this happens we need to make sure that the name has the same meaning at both locations
                // We also check for the unknownSymbol because when we create a fake scope some parameters may actually not be usable
                // either because they are the expanded rest parameter,
                // or because they are the newly added parameters from the tuple, which might have different meanings in the original context
                var symAtLocation = b.ch.resolveEntityName(leftmost, meaning, true, true, b.ctx.enclosingDeclaration);
                if (
                // Check for unusable parameters symbols
                symAtLocation == b.ch.unknownSymbol ||
                    // If the symbol is not found, but was not found in the original scope either we probably have an error, don't reuse the node
                    (symAtLocation == null && sym != null) ||
                    // If the symbol is found both in declaration scope and in current scope then it should point to the same reference
                    (symAtLocation != null && sym != null && b.ch.getSymbolIfSameReference(b.ch.getExportSymbolOfValueSymbolIfExported(symAtLocation), sym) == null))
                {
                    // In isolated declaration we will not do rest parameter expansion so there is no need to report on these.
                    if (symAtLocation != b.ch.unknownSymbol)
                    {
                        b.ctx.tracker.ReportInferenceFallback(node);
                    }
                    introducesError = true;
                    return (introducesError, b.setTextRange(b.f.DeepCloneNode(node), node), sym);
                }
                else
                {
                    sym = symAtLocation;
                }
            }

            if (sym != null)
            {
                // If a parameter is resolvable in the current context it is also visible, so no need to go to symbol accesibility
                if ((sym.Flags() & SymbolFlags.FunctionScopedVariable) != 0 && sym.ValueDeclaration() != null)
                {
                    if (AstUtil.IsPartOfParameterDeclaration(sym.ValueDeclaration()) || AstUtil.IsJSDocParameterTag(sym.ValueDeclaration()))
                    {
                        return (introducesError, attachSymbolToLeftmostIdentifier(leftmost, node, sym), null);
                    }
                }
                if ((sym.Flags() & SymbolFlags.TypeParameter) == 0 /* Type parameters are visible in the current context if they are are resolvable */ && !AstUtil.IsDeclarationName(node) &&
                    b.ch.IsSymbolAccessible(sym, enclosingDeclaration, meaning, false).Accessibility != SymbolAccessibility.Accessible)
                {
                    b.ctx.tracker.ReportInferenceFallback(node);
                    introducesError = true;
                }
                else
                {
                    b.ctx.tracker.TrackSymbol(sym, enclosingDeclaration, meaning);
                }
                return (introducesError, attachSymbolToLeftmostIdentifier(leftmost, node, sym), null);
            }
            return (introducesError, b.setTextRange(b.f.DeepCloneNode(node), node), null);
        }
        Node tryVisitIndexedAccess(Node node)
        {
            var resultObjectType = tryVisitSimpleTypeNode(node.AsIndexedAccessTypeNode().ObjectType);
            if (resultObjectType == null)
            {
                return null;
            }
            return b.setTextRange(b.f.UpdateIndexedAccessTypeNode(node.AsIndexedAccessTypeNode(), resultObjectType, visitor.VisitNode(node.AsIndexedAccessTypeNode().IndexType)), node);
        }
        Node tryVisitKeyOf(Node node)
        {
            var to = node.AsTypeOperatorNode();
            var t = tryVisitSimpleTypeNode(to.Type);
            if (t == null)
            {
                return null;
            }
            return b.setTextRange(b.f.UpdateTypeOperatorNode(to, to.Operator, t), node);
        }
        Node tryVisitTypeQuery(Node node)
        {
            var (introducesError, exprName, _) = trackExistingEntityName(node.AsTypeQueryNode().ExprName, null);
            if (!introducesError)
            {
                return b.setTextRange(b.f.UpdateTypeQueryNode(
                    node.AsTypeQueryNode(),
                    exprName,
                    visitor.VisitNodes(node.AsTypeQueryNode().TypeArguments)), node);
            }

            var serializedName = b.serializeTypeName(node.AsTypeQueryNode().ExprName, true, visitor.VisitNodes(node.AsTypeQueryNode().TypeArguments));
            if (serializedName != null)
            {
                return b.setTextRange(serializedName, node.AsTypeQueryNode().ExprName);
            }
            return null;
        }
        Node tryVisitTypeReference(Node node)
        {
            if (AstUtil.IsConstTypeReference(node))
            {
                return null;
            }
            var s = b.tryGetResolvedSymbolFromTypeNode(node);
            if (s == null)
            {
                return null; // ???
            }
            if ((s.Flags() & SymbolFlags.TypeParameter) != 0)
            {
                var declaredType = b.ch.getDeclaredTypeOfSymbol(s);
                if (b.ctx.mapper != null && getMappedType(declaredType, b.ctx.mapper) != declaredType)
                {
                    return null; // refers to type parameter remapped by context (TODO improvement: just return the remapped param name?)
                }
            }
            if (!b.canReuseExistingJSTypeNode(node, b.getTypeFromTypeNode(node, false)))
            {
                // fallback to serialization for jsdoc types that have insufficient or incomplete type args, or are remapped by the checker in only jsdoc contexts
                // TODO: remappings like `promise` -> `Promise<any>` are static, we *could* statically remap the nodes, too. But that only matters for `isolatedDeclarations`
                // in JS, should we enable that.
                return null;
            }
            var (introducesError, newName, _) = trackExistingEntityName(node.AsTypeReferenceNode().TypeName, null);
            if (!introducesError)
            {
                var typeArguments = visitor.VisitNodes(node.AsTypeReferenceNode().TypeArguments);
                return b.setTextRange(b.f.UpdateTypeReferenceNode(
                    node.AsTypeReferenceNode(),
                    newName,
                    typeArguments), node);
            }
            else
            {
                var serializedName = b.serializeTypeName(node.AsTypeReferenceNode().TypeName, false, visitor.VisitNodes(node.AsTypeReferenceNode().TypeArguments));
                if (serializedName != null)
                {
                    return b.setTextRange(serializedName, node.AsTypeReferenceNode().TypeName);
                }
                return null;
            }
        }
        Node tryVisitSimpleTypeNode(Node node)
        {
            var innerNode = AstUtil.SkipParentheses(node);
            switch (innerNode.Kind)
            {
                case Kind.TypeReference:
                    return tryVisitTypeReference(innerNode);
                case Kind.TypeQuery:
                    return tryVisitTypeQuery(innerNode);
                case Kind.IndexedAccessType:
                    return tryVisitIndexedAccess(innerNode);
                case Kind.TypeOperator:
                    if (innerNode.AsTypeOperatorNode().Operator == Kind.KeyOfKeyword)
                    {
                        return tryVisitKeyOf(innerNode);
                    }
                    break;
            }
            return visitor.VisitNode(node);
        }
        Node visitExistingNodeTreeSymbolsWorker(Node node)
        {
            var factory = b.f;
            // !!! TODO: the reparser *should* make all the jsdoc remapping logic here redundant,
            // assuming we only ever try to preserve reparsed nodes and never walk back to the jsdoc "originals"
            // accidentally.
            // Still, what can be ported of the logic is here, just in case.
            // Begin JSDoc handling
            if (node.Kind == Kind.JSDocTypeExpression)
            {
                // Unwrap JSDocTypeExpressions
                return visitor.VisitNode(node.AsJSDocTypeExpression().Type);
            }
            // !!! TODO: We don't _actually_ support jsdoc namepath types, emit `any` instead; verify we handle as gracefully as strada
            if (node.Kind == Kind.JSDocAllType /* || node.Kind == ast.JSDocNamepathType */)
            {
                return factory.NewKeywordTypeNode(Kind.AnyKeyword);
            }
            // !!! TODO: verify JSDocUnknwonType is hopefully just parsed into `unknown` upfront; the kind no longer exists
            // if node.Kind == ast.KindJSDocUnknownType {
            // 	return factory.NewKeywordTypeNode(ast.KindUnknownKeyword)
            // }
            if (node.Kind == Kind.JSDocNullableType)
            {
                Node[] unionMembers =
                [
                    visitor.VisitNode(node.AsJSDocNullableType().Type),
                    factory.NewLiteralTypeNode(factory.NewKeywordExpression(Kind.NullKeyword)),
                ];
                return factory.NewUnionTypeNode(factory.NewNodeList(unionMembers));
            }
            if (node.Kind == Kind.JSDocOptionalType)
            {
                Node[] unionMembers =
                [
                    visitor.VisitNode(node.AsJSDocOptionalType().Type),
                    factory.NewKeywordTypeNode(Kind.UndefinedKeyword),
                ];
                return factory.NewUnionTypeNode(factory.NewNodeList(unionMembers));
            }
            if (node.Kind == Kind.JSDocNonNullableType)
            {
                // Unwrap
                return visitor.VisitNode(node.AsJSDocNonNullableType().Type);
            }
            if (node.Kind == Kind.JSDocVariadicType)
            { // !!! TODO: verify this matches how jsdoc variadics are actually handled now?
                return factory.NewArrayTypeNode(visitor.VisitNode(node.AsJSDocVariadicType().Type));
            }
            if (node.Kind == Kind.JSDocTypeLiteral)
            {
                List<Node> members = null;
                foreach (var t in node.AsJSDocTypeLiteral().JSDocPropertyTags)
                {
                    if (t.Kind != Kind.JSDocPropertyTag && t.Kind != Kind.JSDocParameterTag)
                    {
                        continue;
                    }
                    var n = t.Name();
                    Node targetName;
                    if (AstUtil.IsIdentifier(n))
                    {
                        targetName = n;
                    }
                    else
                    {
                        targetName = n.AsQualifiedName().Right; // !!! TODO: without typesystem backup, doing this cast unguarded seems really suspect, even though it is what strada does
                    }
                    var name = visitor.VisitNode(targetName);
                    var shouldBeOptional = t.AsJSDocParameterOrPropertyTag().IsBracketed || (t.TypeExpression() != null && t.TypeExpression().Kind == Kind.JSDocOptionalType);
                    Node question = null;
                    if (shouldBeOptional)
                    {
                        question = factory.NewToken(Kind.QuestionToken);
                    }
                    var ty = visitor.VisitNode(t.TypeExpression()); // !!! TODO: alternate lookup locations for the type? serialize on demand if it doesn't serialze? strada does something funky here.

                    (members ??= new()).Add(factory.NewPropertySignatureDeclaration(null, name, question, ty, null));
                }
                return factory.NewTypeLiteralNode(factory.NewNodeList(members?.ToArray()));
            }
            // if (ast.IsExpressionWithTypeArguments(node) || ast.IsTypeReferenceNode(node)) && ast.IsJSDocIndexSignature(node) { /// !!! TODO: JSDocIndexSignature handling hasn't been ported - readd if it's readded
            // 	args := node.TypeArguments()
            // 	if len(args) != 2 {
            // 		return factory.NewKeywordTypeNode(ast.KindAnyKeyword) // shouldn't be flagged as a jsdoc index signature in the first place
            // 	}
            // 	return factory.NewTypeLiteralNode(factory.NewNodeList([]*ast.Node{
            // 		factory.NewIndexSignatureDeclaration(nil, factory.NewNodeList([]*ast.Node{
            // 			factory.NewParameterDeclaration(nil, nil, factory.NewIdentifier("x"), nil, visitor.VisitNode(args[0]), nil),
            // 		}), visitor.VisitNode(args[1])),
            // 	}))
            // }
            // if node.Kind == ast.KindJSDocFunctionType {} // !!! no longer exists
            // End JSDoc handling

            if (AstUtil.IsTypeReferenceNode(node) && AstUtil.IsIdentifier(node.AsTypeReferenceNode().TypeName) && node.AsTypeReferenceNode().TypeName.AsIdentifier().Text == "")
            {
                var replacement = factory.NewKeywordTypeNode(Kind.AnyKeyword);
                b.e.SetOriginal(replacement, node);
                return replacement;
            }
            if (AstUtil.IsThisTypeNode(node))
            {
                // TODO: strada never marks `this` type nodes as an error - it calls `canReuseTypeNode` on it, but that function always returns `true` for `this`
                // type nodes, which in turn fails to verify that the `this` context is the same between the source and target locations. The conservative thing is to
                // _never_ copy a `this`. We could improve this, but strada is *definitely* wrong and overbroad here. (note that we're inling uses of `canReuseTypeNode`
                // in corsa because of the unfurled host structure meaning we don't need to defer to a host object for functionality it needs)
                // bound.markError(nil) // conservative approach
                return node;
            }
            if (AstUtil.IsTypeParameterDeclaration(node))
            {
                var (_, newName, _) = trackExistingEntityName(node.Name(), null);
                return factory.UpdateTypeParameterDeclaration(
                    node.AsTypeParameterDeclaration(),
                    visitor.VisitModifiers(node.Modifiers()),
                    newName,
                    visitor.VisitNode(node.AsTypeParameterDeclaration().Constraint),
                    visitor.VisitNode(node.AsTypeParameterDeclaration().Expression),
                    visitor.VisitNode(node.AsTypeParameterDeclaration().DefaultType));
            }
            if (AstUtil.IsIndexedAccessTypeNode(node))
            {
                var result = tryVisitIndexedAccess(node);
                if (result != null)
                {
                    return result;
                }
                bound.markError(null);
                return node;
            }
            if (AstUtil.IsTypeReferenceNode(node))
            {
                var result = tryVisitTypeReference(node);
                if (result != null)
                {
                    return result;
                }
                bound.markError(null);
                return node;
            }
            if (AstUtil.IsTypeQueryNode(node))
            {
                var result = tryVisitTypeQuery(node);
                if (result != null)
                {
                    return result;
                }
                bound.markError(null);
                return node;
            }
            if (AstUtil.IsTypeOperatorNode(node))
            {
                if (node.AsTypeOperatorNode().Operator == Kind.UniqueKeyword && node.AsTypeOperatorNode().Type.Kind == Kind.SymbolKeyword)
                {
                    var nonFakeEnclosing = b.getEnclosingDeclarationIgnoringFakeScope();
                    var sameScope = AstUtil.FindAncestor(node, a => a == nonFakeEnclosing);
                    if (sameScope == null)
                    {
                        bound.markError(null);
                        return node;
                    }
                }
                else if (node.AsTypeOperatorNode().Operator == Kind.KeyOfKeyword)
                {
                    var result = tryVisitKeyOf(node);
                    if (result != null)
                    {
                        return result;
                    }
                    bound.markError(null);
                    return node;
                }
            }
            if (AstUtil.IsLiteralImportTypeNode(node))
            {
                // assert keyword in imported attributes is deprecated, so we don't reuse types that contain it
                // Ex: import("pkg", { assert: {} }
                if (node.AsImportTypeNode().Attributes != null && node.AsImportTypeNode().Attributes.AsImportAttributes().Token == Kind.AssertKeyword)
                {
                    bound.markError(null);
                    return node;
                }
                var t = b.getTypeFromTypeNode(node, true);
                if (t == null)
                {
                    bound.markError(null);
                    return node;
                }
                if (AstUtil.IsInJSFile(node))
                {
                    // !!! TODO: invalidate node reuse if js fallback logic used in type param list/typeof lookup (but isn't this logic gone?)
                    // s := b.ch.symbolNodeLinks.Get(node).resolvedSymbol
                }
                var originalSpec = node.AsImportTypeNode().Argument.AsLiteralTypeNode().Literal;
                var specifier = b.rewriteModuleSpecifier(node, originalSpec);
                if (originalSpec == specifier)
                {
                    specifier = visitor.VisitNode(specifier); // visit node if not replaced
                }
                var arg = node.AsImportTypeNode().Argument;
                if (specifier != originalSpec)
                {
                    arg = factory.NewLiteralTypeNode(specifier);
                }
                return factory.UpdateImportTypeNode(
                    node.AsImportTypeNode(),
                    node.AsImportTypeNode().IsTypeOf,
                    arg,
                    visitor.VisitNode(node.AsImportTypeNode().Attributes),
                    visitor.VisitNode(node.AsImportTypeNode().Qualifier),
                    visitor.VisitNodes(node.AsImportTypeNode().TypeArguments));
            }
            if (node.Name() != null && node.Name().Kind == Kind.ComputedPropertyName && !b.ch.hasLateBindableName(node))
            {
                if (!AstUtil.HasDynamicName(node))
                {
                    // !!! TODO: This matches strada, but rather than recursing, this should probably fall down to later cases.
                    // Take a `["field"]` property declaration - it still needs a `: any` appended to it
                    return visitor.VisitEachChild(node);
                }
                // !!! TODO: this condition matches strada, but it just seems wrong? Or at the very least extraordinarily approximate, and doesn't flag a builder error...
                var shouldRemoveDeclaration = !(((b.ctx.internalFlags & InternalFlags.AllowUnresolvedNames) != 0) && AstUtil.IsEntityNameExpression(node.Name().AsComputedPropertyName().Expression) && ((b.ch.checkComputedPropertyName(node.Name()).flags & TypeFlags.Any) != 0));
                if (shouldRemoveDeclaration)
                {
                    return null;
                }
            }
            if ((AstUtil.IsFunctionLike(node) && node.Type() == null) || (AstUtil.IsPropertyDeclaration(node) && node.Type() == null && node.Initializer() == null) || (AstUtil.IsPropertySignatureDeclaration(node) && node.Type() == null && node.Initializer() == null) || (AstUtil.IsParameterDeclaration(node) && node.Type() == null && node.Initializer() == null))
            {
                var visited = visitor.VisitEachChild(node);
                if (visited == node)
                {
                    visited = b.setTextRange(node.Clone(factory), node);
                }
                node = visited;
                var newType = factory.NewKeywordTypeNode(Kind.AnyKeyword);
                switch (node.Kind)
                {
                    case Kind.PropertyDeclaration:
                        return factory.UpdatePropertyDeclaration(
                            node.AsPropertyDeclaration(),
                            node.Modifiers(),
                            node.Name(),
                            node.PostfixToken(),
                            newType,
                            null);
                    case Kind.PropertySignature:
                        return factory.UpdatePropertySignatureDeclaration(
                            node.AsPropertySignatureDeclaration(),
                            node.Modifiers(),
                            node.Name(),
                            node.PostfixToken(),
                            newType,
                            null);
                    case Kind.Parameter:
                        return factory.UpdateParameterDeclaration(
                            node.AsParameterDeclaration(),
                            null,
                            node.AsParameterDeclaration().DotDotDotToken,
                            node.Name(),
                            node.AsParameterDeclaration().QuestionToken,
                            newType,
                            null);
                    case Kind.MethodSignature:
                        return factory.UpdateMethodSignatureDeclaration(
                            node.AsMethodSignatureDeclaration(),
                            node.Modifiers(),
                            node.Name(),
                            node.AsMethodSignatureDeclaration().PostfixToken,
                            node.AsMethodSignatureDeclaration().TypeParameters,
                            node.AsMethodSignatureDeclaration().Parameters,
                            newType);
                    case Kind.CallSignature:
                        return factory.UpdateCallSignatureDeclaration(
                            node.AsCallSignatureDeclaration(),
                            node.AsCallSignatureDeclaration().TypeParameters,
                            node.AsCallSignatureDeclaration().Parameters,
                            newType);
                    case Kind.JSDocSignature:
                        return factory.UpdateJSDocSignature(
                            node.AsJSDocSignature(),
                            node.AsJSDocSignature().TypeParameters,
                            node.AsJSDocSignature().Parameters,
                            newType);
                    case Kind.ConstructSignature:
                        return factory.UpdateConstructSignatureDeclaration(
                            node.AsConstructSignatureDeclaration(),
                            node.AsConstructSignatureDeclaration().TypeParameters,
                            node.AsConstructSignatureDeclaration().Parameters,
                            newType);
                    case Kind.IndexSignature:
                        return factory.UpdateIndexSignatureDeclaration(
                            node.AsIndexSignatureDeclaration(),
                            node.Modifiers(),
                            node.AsIndexSignatureDeclaration().Parameters,
                            newType);
                    case Kind.FunctionType:
                        return factory.UpdateFunctionTypeNode(
                            node.AsFunctionTypeNode(),
                            node.AsFunctionTypeNode().TypeParameters,
                            node.AsFunctionTypeNode().Parameters,
                            newType);
                    case Kind.ConstructorType:
                        return factory.UpdateConstructorTypeNode(
                            node.AsConstructorTypeNode(),
                            node.Modifiers(),
                            node.AsConstructorTypeNode().TypeParameters,
                            node.AsConstructorTypeNode().Parameters,
                            newType);
                }
            }
            if (AstUtil.IsComputedPropertyName(node) && AstUtil.IsEntityNameExpression(node.AsComputedPropertyName().Expression))
            {
                var (introducesError, result, _) = trackExistingEntityName(node.AsComputedPropertyName().Expression, null);
                if (!introducesError)
                {
                    return factory.UpdateComputedPropertyName(node.AsComputedPropertyName(), result);
                }
                else
                {
                    // !!! TODO: rewriting computed names based on evaluator/typecheck results?
                    // strada's behavior seems hard to justify vs marking an error and moving on
                    bound.markError(null);
                    return visitor.VisitEachChild(node);
                }
            }
            if (AstUtil.IsTypePredicateNode(node))
            {
                Node parameterName;
                if (AstUtil.IsIdentifier(node.AsTypePredicateNode().ParameterName))
                {
                    var (introducesError, result, _) = trackExistingEntityName(node.AsTypePredicateNode().ParameterName, null);
                    // Should not usually happen the only case is when a type predicate comes from a JSDoc type annotation with it's own parameter symbol definition.
                    // /** @type {(v: unknown) => v is undefined} */
                    // const isUndef = v => v === undefined;
                    if (introducesError)
                    {
                        bound.markError(null);
                    }
                    parameterName = result;
                }
                else
                {
                    parameterName = node.AsTypePredicateNode().ParameterName.Clone(factory);
                }
                return factory.UpdateTypePredicateNode(
                    node.AsTypePredicateNode(),
                    visitor.VisitNode(node.AsTypePredicateNode().AssertsModifier),
                    parameterName,
                    visitor.VisitNode(node.AsTypePredicateNode().Type));
            }
            if (AstUtil.IsConditionalTypeNode(node))
            {
                var checkType = visitor.VisitNode(node.AsConditionalTypeNode().CheckType);
                var dispose = b.enterNewScope(node, null, b.ch.getInferTypeParameters(node), null, null);
                var extendsType = visitor.VisitNode(node.AsConditionalTypeNode().ExtendsType);
                var trueType = visitor.VisitNode(node.AsConditionalTypeNode().TrueType);
                dispose();
                var falseType = visitor.VisitNode(node.AsConditionalTypeNode().FalseType);
                return factory.UpdateConditionalTypeNode(
                    node.AsConditionalTypeNode(),
                    checkType,
                    extendsType,
                    trueType,
                    falseType);
            }

            // style applications
            if (AstUtil.IsTupleTypeNode(node) || ((b.ctx.flags & Flags.MultilineObjectLiterals) == 0 && AstUtil.IsTypeLiteralNode(node)) || AstUtil.IsMappedTypeNode(node))
            {
                // make tuples/types/mappedtypes single line
                var res = visitor.VisitEachChild(node);
                if (res == node)
                {
                    res = res.Clone(factory);
                    res = b.setTextRange(res, node);
                }
                b.e.AddEmitFlags(res, EFSingleLine);
                return res;
            }

            if (AstUtil.IsStringLiteralLike(node))
            {
                // Preserve the original characters of the literal (e.g. emojis) in declaration emit
                // rather than escaping them as ASCII Unicode escapes. Mirrors TypeScript's behavior
                // for synthesized string literal types in the node builder (checker.ts:6853).
                var c = node.Clone(b.f);
                if (AstUtil.IsStringLiteral(node) && (b.ctx.flags & Flags.UseSingleQuotesForStringLiteralType) != 0 && (node.AsStringLiteral().TokenFlags & TokenFlags.SingleQuote) == 0)
                {
                    // set single quote on string literals
                    c.AsStringLiteral().TokenFlags ^= TokenFlags.SingleQuote;
                }
                b.e.AddEmitFlags(c, EFNoAsciiEscaping);
                return c;
            }

            return visitor.VisitEachChild(node);
        }
        var nonLocalNode = true;
        visitor = AstUtil.NewNodeVisitor(node =>
        {
            // If there was an error in a sibling node bail early, the result will be discarded anyway
            if (bound.hadError)
            {
                return node;
            }
            var recover_ = bound.startRecoveryScope();
            var introducesNewScope = AstUtil.IsFunctionLike(node) || AstUtil.IsMappedTypeNode(node);
            Action exit = null;
            if (introducesNewScope)
            {
                Symbol[] @params = null;
                Type[] typeParams = null;
                if (AstUtil.IsFunctionLike(node))
                {
                    var sig = b.ch.getSignatureFromDeclaration(node);
                    @params = sig.parameters;
                    typeParams = sig.TypeParameters();
                }
                else if (AstUtil.IsConditionalTypeNode(node))
                { // !!! TODO: impossible in combination with the scope start check???
                    typeParams = b.ch.getInferTypeParameters(node);
                }
                else if (AstUtil.IsMappedTypeNode(node))
                {
                    typeParams = [b.ch.getDeclaredTypeOfTypeParameter(b.ch.getSymbolOfDeclaration(node.AsMappedTypeNode().TypeParameter))];
                }
                exit = b.enterNewScope(node, @params, typeParams, null, null);
            }
            var result = visitExistingNodeTreeSymbolsWorker(node);
            if (exit != null)
            {
                exit();
            }

            if (result == node && !AstUtil.NodeIsSynthesized(node))
            {
                result = b.f.DeepCloneNode(node); // always clone a new node
            }

            // We want to clone the subtree, so when we mark it up with __pos and __end in quickfixes,
            //  we don't get odd behavior because of reused nodes. We also need to clone to _remove_
            //  the position information if the node comes from a different file than the one the node builder
            //  is set to build for (even though we are reusing the node structure, the position information
            //  would make the printer print invalid spans for literals and identifiers, and the formatter would
            //  choke on the mismatched positonal spans between a parent and an injected child from another file).
            result = b.setTextRange(result, node);

            if (bound.hadError)
            {
                if (AstUtil.IsTypeNode(node) && !AstUtil.IsTypePredicateNode(node))
                {
                    bound.endRecoveryScope(recover_);
                    // TODO: this fallback matches strada behavior, but it lacks any verification that the type from `node` actually matches
                    // the type we'd expect at this traversal position within the parent type.
                    var t = b.getTypeFromTypeNode(node, false);
                    return b.typeToTypeNode(t);
                }
                return b.setTextRange(node.Clone(b.f), node);
            }

            return result;
        }, b.f, new NodeVisitorHooks
        {
            VisitNodes = (nodes, v) =>
            {
                var res = v.VisitNodes(nodes);
                if (nonLocalNode && res != null)
                {
                    // Remove position data from node lists originating in other files
                    if (res == nodes)
                    {
                        res = nodes.Clone(b.f);
                    }
                    res.Loc = CoreUtil.NewTextRange(-1, -1);
                }
                return res;
            },
            VisitNode = (node, v) =>
            {
                // Capture if the current node is in the current file so node lists knoww if they can keep positions or not
                var oldNonLocalNode = nonLocalNode;
                nonLocalNode = b.ctx.enclosingFile == null || b.ctx.enclosingFile != AstUtil.GetSourceFileOfNode(b.e.MostOriginal(node));
                var res = v.VisitNode(node);
                nonLocalNode = oldNonLocalNode;
                return res;
            },
        });
        return visitor;
    }
}
