// Ported from TypeScript v7.1.2: tsc/internal/checker/nodebuilderscopes.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.NodeBuilding;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    internal static Action cloneNodeBuilderContext(NodeBuilderContext context)
    {
        // Make type parameters created within this context not consume the name outside this context
        // The symbol serializer ends up creating many sibling scopes that all need "separate" contexts when
        // it comes to naming things - within a normal `typeToTypeNode` call, the node builder only ever descends
        // through the type tree, so the only cases where we could have used distinct sibling scopes was when there
        // were multiple generic overloads with similar generated type parameter names
        // The effect:
        // When we write out
        // export const x: <T>(x: T) => T
        // export const y: <T>(x: T) => T
        // we write it out like that, rather than as
        // export const x: <T>(x: T) => T
        // export const y: <T_1>(x: T_1) => T_1
        var restoreNames = context.typeParameterNames.EnterScope();
        var restoreNamesByText = context.typeParameterNamesByText.EnterScope();
        var restoreNamesByTextNextNameCount = context.typeParameterNamesByTextNextNameCount.EnterScope();
        var restoreSymbolList = context.typeParameterSymbolList.EnterScope();
        return () =>
        {
            restoreNames.Restore();
            restoreNamesByText.Restore();
            restoreNamesByTextNextNameCount.Restore();
            restoreSymbolList.Restore();
        };
    }
}

public sealed partial class NodeBuilderImpl
{
    internal Action addSymbolTypeToContext(Symbol symbol, Type t)
    {
        var id = AstUtil.GetSymbolId(symbol);
        var oldTypeExists = ctx.enclosingSymbolTypes.TryGetValue(id, out var oldType);
        ctx.enclosingSymbolTypes[id] = t;
        return () =>
        {
            if (oldTypeExists)
            {
                ctx.enclosingSymbolTypes[id] = oldType;
            }
            else
            {
                ctx.enclosingSymbolTypes.Remove(id);
            }
        };
    }

    internal (Symbol[] expandedParams, Action cleanup) enterSignatureScope(Signature signature)
    {
        var expandedParams = ch.getExpandedParameters(signature, true /*skipUnionExpanding*/)[0];
        var cleanup = enterNewScope(signature.declaration, expandedParams, signature.TypeParameters(), signature.parameters, signature.mapper);
        return (expandedParams, cleanup);
    }

    internal Action enterNewScope(Node declaration, Symbol[] expandedParams, Type[] typeParameters, Symbol[] originalParameters, TypeMapper mapper)
    {
        var cleanupContext = cloneNodeBuilderContext(ctx);
        // For regular function/method declarations, the enclosing declaration will already be signature.declaration,
        // so this is a no-op, but for arrow functions and function expressions, the enclosing declaration will be
        // the declaration that the arrow function / function expression is assigned to.
        //
        // If the parameters or return type include "typeof globalThis.paramName", using the wrong scope will lead
        // us to believe that we can emit "typeof paramName" instead, even though that would refer to the parameter,
        // not the global. Make sure we are in the right scope by changing the enclosingDeclaration to the function.
        //
        // We can't use the declaration directly; it may be in another file and so we may lose access to symbols
        // accessible to the current enclosing declaration, or gain access to symbols not accessible to the current
        // enclosing declaration. To keep this chain accurate, insert a fake scope into the chain which makes the
        // function's parameters visible.
        Action cleanupParams = null;
        Action cleanupTypeParams = null;
        var oldEnclosingDecl = ctx.enclosingDeclaration;
        var oldMapper = ctx.mapper;
        if (mapper != null)
        {
            ctx.mapper = mapper;
        }
        if (ctx.enclosingDeclaration != null && declaration != null)
        {
            // As a performance optimization, reuse the same fake scope within this chain.
            // This is especially needed when we are working on an excessively deep type;
            // if we don't do this, then we spend all of our time adding more and more
            // scopes that need to be searched in isSymbolAccessible later. Since all we
            // really want to do is to mark certain names as unavailable, we can just keep
            // all of the names we're introducing in one large table and push/pop from it as
            // needed; isSymbolAccessible will walk upward and find the closest "fake" scope,
            // which will conveniently report on any and all faked scopes in the chain.
            //
            // It'd likely be better to store this somewhere else for isSymbolAccessible, but
            // since that API _only_ uses the enclosing declaration (and its parents), this is
            // seems like the best way to inject names into that search process.
            //
            // Note that we only check the most immediate enclosingDeclaration; the only place we
            // could potentially add another fake scope into the chain is right here, so we don't
            // traverse all ancestors.
            Action pushFakeScope(string kind, Action<Action<string, Symbol>> addAll)
            {
                // We only ever need to look two declarations upward.
                Debug.Assert(ctx.enclosingDeclaration != null);
                Node existingFakeScope = null;
                if (links.Has(ctx.enclosingDeclaration))
                {
                    ref var l = ref links.Get(ctx.enclosingDeclaration);
                    if (l.fakeScopeForSignatureDeclaration != null && l.fakeScopeForSignatureDeclaration.Value == kind)
                    {
                        existingFakeScope = ctx.enclosingDeclaration;
                    }
                }
                if (existingFakeScope == null && ctx.enclosingDeclaration.Parent != null)
                {
                    if (links.Has(ctx.enclosingDeclaration.Parent))
                    {
                        ref var l = ref links.Get(ctx.enclosingDeclaration.Parent);
                        if (l.fakeScopeForSignatureDeclaration != null && l.fakeScopeForSignatureDeclaration.Value == kind)
                        {
                            existingFakeScope = ctx.enclosingDeclaration.Parent;
                        }
                    }
                }
                Debug.Assert(existingFakeScope == null || AstUtil.IsBlock(existingFakeScope));

                SymbolTable locals = null;
                if (existingFakeScope != null)
                {
                    locals = existingFakeScope.Locals();
                }
                if (locals == null)
                {
                    locals = AstUtil.NewSymbolTable();
                }
                var newLocals = new List<string>();
                var oldLocals = new List<localsRecord>();
                addAll((name, symbol) =>
                {
                    // Add cleanup information only if we don't own the fake scope
                    if (existingFakeScope != null)
                    {
                        var (oldSymbol, ok) = locals.Lookup(name);
                        if (!ok || oldSymbol == null)
                        {
                            newLocals.Add(name);
                        }
                        else
                        {
                            oldLocals.Add(new localsRecord { name = name, oldSymbol = oldSymbol });
                        }
                    }
                    locals.Set(name, symbol);
                });

                if (existingFakeScope == null)
                {
                    // Use a Block for this; the type of the node doesn't matter so long as it
                    // has locals, and this is cheaper/easier than using a function-ish Node.
                    var fakeScope = f.NewBlock(f.NewNodeList([]), false);
                    links.Get(fakeScope).fakeScopeForSignatureDeclaration = new StrongBox<string>(kind);
                    var data = fakeScope.LocalsContainerData();
                    data.Locals = locals;
                    fakeScope.Parent = ctx.enclosingDeclaration;
                    ctx.enclosingDeclaration = fakeScope;
                    return null;
                }
                else
                {
                    // We did not create the current scope, so we have to clean it up
                    void undo()
                    {
                        foreach (var s in newLocals)
                        {
                            locals.Delete(s);
                        }
                        foreach (var s in oldLocals)
                        {
                            locals.Set(s.name, s.oldSymbol);
                        }
                    }
                    return undo;
                }
            }

            if (expandedParams == null || !CoreUtil.Some(expandedParams, p => p != null))
            {
                cleanupParams = null;
            }
            else
            {
                cleanupParams = pushFakeScope("params", add =>
                {
                    if (expandedParams == null)
                    {
                        return;
                    }
                    for (var pIndex = 0; pIndex < expandedParams.Length; pIndex++)
                    {
                        var param = expandedParams[pIndex];
                        Symbol originalParam = null;
                        if (pIndex < len(originalParameters))
                        {
                            originalParam = originalParameters[pIndex];
                        }
                        if (originalParameters != null && originalParam != param)
                        {
                            // Can't reference the expanded parameter name, just the original, unless we've expanded the param list for some reason
                            if (originalParam != null)
                            {
                                add(originalParam.Name(), originalParam);
                            }
                        }
                        else if (!CoreUtil.Some(param.Declarations(), d =>
                        {
                            void bindPattern(Node p)
                            {
                                foreach (var e in p.AsBindingPattern().Elements.Nodes)
                                {
                                    switch (e.Kind)
                                    {
                                        case Kind.OmittedExpression:
                                            continue;
                                        case Kind.BindingElement:
                                            bindElement(e);
                                            continue;
                                        default:
                                            throw new InvalidOperationException("Unhandled binding element kind");
                                    }
                                }
                            }

                            void bindElement(Node e)
                            {
                                if (e.Name() != null && AstUtil.IsBindingPattern(e.Name()))
                                {
                                    bindPattern(e.Name());
                                    return;
                                }
                                var symbol = ch.getSymbolOfDeclaration(e);
                                if (symbol != null)
                                { // omitted expressions are now parsed as nameless binding patterns and also have no symbol
                                    add(symbol.Name(), symbol);
                                }
                            }

                            if (AstUtil.IsParameterDeclaration(d) && d.Name() != null && AstUtil.IsBindingPattern(d.Name()))
                            {
                                bindPattern(d.Name());
                                return true;
                            }
                            return false;
                        }))
                        {
                            add(param.Name(), param);
                        }
                    }
                });
            }

            if ((ctx.flags & Flags.GenerateNamesForShadowedTypeParams) != 0 && typeParameters != null && CoreUtil.Some(typeParameters, p => p != null))
            {
                cleanupTypeParams = pushFakeScope("typeParams", add =>
                {
                    if (typeParameters == null)
                    {
                        return;
                    }
                    foreach (var typeParam in typeParameters)
                    {
                        if (typeParam == null)
                        {
                            continue;
                        }
                        var typeParamName = typeParameterToName(typeParam).Text;
                        add(typeParamName, typeParam.symbol);
                    }
                });
            }
        }

        return () =>
        {
            if (cleanupParams != null)
            {
                cleanupParams();
            }
            if (cleanupTypeParams != null)
            {
                cleanupTypeParams();
            }
            cleanupContext();
            ctx.enclosingDeclaration = oldEnclosingDecl;
            ctx.mapper = oldMapper;
        };
    }
}
