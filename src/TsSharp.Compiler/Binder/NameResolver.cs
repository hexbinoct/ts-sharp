// Ported from TypeScript v7.1.2: tsc/internal/binder/nameresolver.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using static TsSharp.Ast.AstUtil;
using static TsSharp.Binding.BinderUtil;

namespace TsSharp.Binding;

/// <summary>Go: the type of <c>NameResolver.Error</c>.</summary>
public delegate Diagnostic NameResolverError(Node location, Message message, params ReadOnlySpan<object> args);

/// <summary>Go: the type of <c>NameResolver.OnSuccessfullyResolvedSymbol</c>.</summary>
public delegate void NameResolverOnSuccessfullyResolvedSymbol(Node location, Symbol result, SymbolFlags meaning, Node lastLocation, Node associatedDeclarationForContainingInitializerOrBindingName, bool withinDeferredContext);

public sealed class NameResolver
{
    public CompilerOptions CompilerOptions;
    public Func<Node, Symbol> GetSymbolOfDeclaration;
    public NameResolverError Error;
    public SymbolTable Globals;
    public Symbol ArgumentsSymbol;
    public Symbol RequireSymbol;
    public Func<SymbolTable, string, SymbolFlags, Symbol> Lookup;
    public Action<Symbol, SymbolFlags> SymbolReferenced;
    public Action<Node, Tristate> SetRequiresScopeChangeCache;
    public Func<Node, Tristate> GetRequiresScopeChangeCache;
    public Func<Node, string, Node, Symbol, bool> OnPropertyWithInvalidInitializer;
    public Action<Node, string, SymbolFlags, Message> OnFailedToResolveSymbol;
    public NameResolverOnSuccessfullyResolvedSymbol OnSuccessfullyResolvedSymbol;

    public Symbol Resolve(Node location, string name, SymbolFlags meaning, Message nameNotFoundMessage, bool isUse, bool excludeGlobals)
    {
        Symbol result = null;
        Node lastLocation = null;
        Node lastSelfReferenceLocation = null;
        Node propertyWithInvalidInitializer = null;
        Node associatedDeclarationForContainingInitializerOrBindingName = null;
        var withinDeferredContext = false;
        Node grandparent;
        var originalLocation = location; // needed for did-you-mean error reporting, which gathers candidates starting from the original location
        var nameIsConst = name == "const";
        while (location != null)
        {
            if (nameIsConst && IsConstAssertion(location))
            {
                // `const` in an `as const` has no symbol, but issues no error because there is no *actual* lookup of the type
                // (it refers to the constant type of the expression instead)
                return null;
            }
            if (IsModuleOrEnumDeclaration(location) && lastLocation != null && location.Name() == lastLocation)
            {
                // If lastLocation is the name of a namespace or enum, skip the parent since it will have is own locals that could
                // conflict.
                lastLocation = location;
                location = location.Parent;
            }
            var isModuleAttributes = IsModuleDeclaration(location) &&
                location.AsModuleDeclaration().Attributes != null &&
                lastLocation == location.AsModuleDeclaration().Attributes;
            var locals = location.Locals();
            // Locals of a source file are not in scope (because they get merged into the global symbol table)
            if (locals != null && !IsGlobalSourceFile(location))
            {
                result = lookup(locals, name, meaning);
                if (result != null)
                {
                    var useResult = true;
                    if (isModuleAttributes)
                    {
                        useResult = false;
                    }
                    else if (IsFunctionLike(location) && lastLocation != null && lastLocation != location.Body())
                    {
                        // symbol lookup restrictions for function-like declarations
                        // - Type parameters of a function are in scope in the entire function declaration, including the parameter
                        //   list and return type. However, local types are only in scope in the function body.
                        // - parameters are only in the scope of function body
                        // This restriction does not apply to JSDoc comment types because they are parented
                        // at a higher level than type parameters would normally be
                        if ((meaning & result.Flags() & SymbolFlags.Type) != 0 && lastLocation.Kind != Kind.JSDoc)
                        {
                            // type parameters are visible in parameter list, return type and type parameter list.
                            // Synthetic fake scopes are added for signatures so type parameters are accessible from them.
                            useResult = (result.Flags() & SymbolFlags.TypeParameter) != 0 &&
                                ((lastLocation.Flags & NodeFlags.Synthesized) != 0 ||
                                    lastLocation == location.Type() ||
                                    lastLocation.Kind == Kind.Parameter ||
                                    lastLocation.Kind == Kind.JSDocParameterTag ||
                                    lastLocation.Kind == Kind.JSDocReturnTag ||
                                    lastLocation.Kind == Kind.TypeParameter);
                        }
                        if ((meaning & result.Flags() & (SymbolFlags.Variable | SymbolFlags.Function)) != 0)
                        {
                            // Expressions inside parameters use the outer scope for declarations in the function body.
                            if (useOuterVariableScopeInParameter(result, location, lastLocation))
                            {
                                useResult = false;
                            }
                            else if ((result.Flags() & SymbolFlags.FunctionScopedVariable) != 0)
                            {
                                // parameters are visible only inside function body, parameter list and return type
                                // technically for parameter list case here we might mix parameters and variables declared in function,
                                // however it is detected separately when checking initializers of parameters
                                // to make sure that they reference no variables declared after them.
                                useResult = lastLocation.Kind == Kind.Parameter ||
                                    (lastLocation.Flags & NodeFlags.Synthesized) != 0 ||
                                    lastLocation == location.Type() && FindAncestor(result.ValueDeclaration(), IsParameterDeclaration) != null;
                            }
                        }
                    }
                    else if (location.Kind == Kind.ConditionalType)
                    {
                        // A type parameter declared using 'infer T' in a conditional type is visible only in
                        // the true branch of the conditional type.
                        useResult = lastLocation == location.AsConditionalTypeNode().TrueType;
                    }
                    if (useResult)
                    {
                        goto breakLoop;
                    }
                    result = null;
                }
            }
            withinDeferredContext = withinDeferredContext || getIsDeferredContext(location, lastLocation);
            switch (location.Kind)
            {
                case Kind.SourceFile:
                    if (!IsExternalOrCommonJSModule(location.AsSourceFile()))
                    {
                        break;
                    }
                    goto case Kind.ModuleDeclaration;
                case Kind.ModuleDeclaration:
                    {
                        if (isModuleAttributes)
                        {
                            break;
                        }
                        var moduleSymbol = getSymbolOfDeclaration(location);
                        if (moduleSymbol == null)
                        {
                            break;
                        }
                        var moduleExports = moduleSymbol.Exports();
                        if (IsSourceFile(location) || (IsModuleDeclaration(location) && (location.Flags & NodeFlags.Ambient) != 0 && !IsGlobalScopeAugmentation(location)))
                        {
                            // It's an external module. First see if the module has an export default and if the local
                            // name of that export default matches.
                            result = moduleExports.Get(InternalSymbolNameDefault);
                            if (result != null)
                            {
                                var localSymbol = GetLocalSymbolForExportDefault(result);
                                if (localSymbol != null && (result.Flags() & meaning) != 0 && localSymbol.Name() == name)
                                {
                                    goto breakLoop;
                                }
                                result = null;
                            }
                            // Because of module/namespace merging, a module's exports are in scope,
                            // yet we never want to treat an export specifier as putting a member in scope.
                            // Therefore, if the name we find is purely an export specifier, it is not actually considered in scope.
                            // Two things to note about this:
                            //     1. We have to check this without calling getSymbol. The problem with calling getSymbol
                            //        on an export specifier is that it might find the export specifier itself, and try to
                            //        resolve it as an alias. This will cause the checker to consider the export specifier
                            //        a circular alias reference when it might not be.
                            //     2. We check === SymbolFlags.Alias in order to check that the symbol is *purely*
                            //        an alias. If we used &, we'd be throwing out symbols that have non alias aspects,
                            //        which is not the desired behavior.
                            var moduleExport = moduleExports.Get(name);
                            if (moduleExport != null && moduleExport.Flags() == SymbolFlags.Alias && (GetDeclarationOfKind(moduleExport, Kind.ExportSpecifier) != null || GetDeclarationOfKind(moduleExport, Kind.NamespaceExport) != null))
                            {
                                break;
                            }
                        }
                        if (name != InternalSymbolNameDefault)
                        {
                            if ((result = lookup(moduleExports, name, meaning & SymbolFlags.ModuleMember)) != null)
                            {
                                if (IsSourceFile(location) && location.AsSourceFile().CommonJSModuleIndicator != null && (result.Flags() & SymbolFlags.Type) == 0)
                                {
                                    result = null;
                                }
                                else
                                {
                                    goto breakLoop;
                                }
                            }
                        }
                        break;
                    }
                case Kind.EnumDeclaration:
                    {
                        var enumSymbol = getSymbolOfDeclaration(location);
                        if (enumSymbol == null)
                        {
                            break;
                        }
                        result = lookup(enumSymbol.Exports(), name, meaning & SymbolFlags.EnumMember);
                        if (result != null)
                        {
                            if (nameNotFoundMessage != null && CompilerOptions.GetIsolatedModules() && (location.Flags & NodeFlags.Ambient) == 0 && GetSourceFileOfNode(location) != GetSourceFileOfNode(result.ValueDeclaration()))
                            {
                                var isolatedModulesLikeFlagName = CompilerOptions.VerbatimModuleSyntax == Tristate.TSTrue ? "verbatimModuleSyntax" : "isolatedModules";
                                error(originalLocation, Diagnostics.Cannot_access_0_from_another_file_without_qualification_when_1_is_enabled_Use_2_instead,
                                    name, isolatedModulesLikeFlagName, enumSymbol.Name() + "." + name);
                            }
                            goto breakLoop;
                        }
                        break;
                    }
                case Kind.PropertyDeclaration:
                    if (!IsStatic(location))
                    {
                        var ctor = FindConstructorDeclaration(location.Parent);
                        if (ctor != null && ctor.Locals() != null)
                        {
                            if (lookup(ctor.Locals(), name, meaning & SymbolFlags.Value) != null)
                            {
                                // Remember the property node, it will be used later to report appropriate error
                                propertyWithInvalidInitializer = location;
                            }
                        }
                    }
                    break;
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                case Kind.InterfaceDeclaration:
                    result = lookup(getSymbolOfDeclaration(location).Members(), name, meaning & SymbolFlags.Type);
                    if (result != null)
                    {
                        if (!isTypeParameterSymbolDeclaredInContainer(result, location))
                        {
                            // ignore type parameters not declared in this container
                            result = null;
                            break;
                        }
                        if (lastLocation != null && IsStatic(lastLocation))
                        {
                            // TypeScript 1.0 spec (April 2014): 3.4.1
                            // The scope of a type parameter extends over the entire declaration with which the type
                            // parameter list is associated, with the exception of static member declarations in classes.
                            if (nameNotFoundMessage != null)
                            {
                                error(originalLocation, Diagnostics.Static_members_cannot_reference_class_type_parameters);
                            }
                            return null;
                        }
                        goto breakLoop;
                    }
                    if (IsClassExpression(location) && (meaning & SymbolFlags.Class) != 0)
                    {
                        var className = location.Name();
                        if (className != null && name == className.Text())
                        {
                            result = location.Symbol();
                            goto breakLoop;
                        }
                    }
                    break;
                case Kind.ExpressionWithTypeArguments:
                    if (lastLocation == location.Expression() && IsHeritageClause(location.Parent) && location.Parent.AsHeritageClause().Token == Kind.ExtendsKeyword)
                    {
                        var container = location.Parent.Parent;
                        if (IsClassLike(container))
                        {
                            result = lookup(getSymbolOfDeclaration(container).Members(), name, meaning & SymbolFlags.Type);
                            if (result != null)
                            {
                                if (nameNotFoundMessage != null)
                                {
                                    error(originalLocation, Diagnostics.Base_class_expressions_cannot_reference_class_type_parameters);
                                }
                                return null;
                            }
                        }
                    }
                    break;
                // It is not legal to reference a class's own type parameters from a computed property name that
                // belongs to the class. For example:
                //
                //   function foo<T>() { return '' }
                //   class C<T> { // <-- Class's own type parameter T
                //       [foo<T>()]() { } // <-- Reference to T from class's own computed property
                //   }
                case Kind.ComputedPropertyName:
                    grandparent = location.Parent.Parent;
                    if (IsClassLike(grandparent) || IsInterfaceDeclaration(grandparent))
                    {
                        // A reference to this grandparent's type parameters would be an error
                        result = lookup(getSymbolOfDeclaration(grandparent).Members(), name, meaning & SymbolFlags.Type);
                        if (result != null)
                        {
                            if (nameNotFoundMessage != null)
                            {
                                error(originalLocation, Diagnostics.A_computed_property_name_cannot_reference_a_type_parameter_from_its_containing_type);
                            }
                            return null;
                        }
                    }
                    break;
                case Kind.MethodDeclaration:
                case Kind.Constructor:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                case Kind.FunctionDeclaration:
                    if ((meaning & SymbolFlags.Variable) != 0 && name == "arguments")
                    {
                        result = argumentsSymbol();
                        goto breakLoop;
                    }
                    break;
                case Kind.FunctionExpression:
                    if ((meaning & SymbolFlags.Variable) != 0 && name == "arguments")
                    {
                        result = argumentsSymbol();
                        goto breakLoop;
                    }
                    if ((meaning & SymbolFlags.Function) != 0)
                    {
                        var functionName = location.AsFunctionExpression().Name();
                        if (functionName != null && name == functionName.Text())
                        {
                            result = location.Symbol();
                            goto breakLoop;
                        }
                    }
                    break;
                case Kind.Decorator:
                    // Decorators are resolved at the class declaration. Resolving at the parameter
                    // or member would result in looking up locals in the method.
                    //
                    //   function y() {}
                    //   class C {
                    //       method(@y x, y) {} // <-- decorator y should be resolved at the class declaration, not the parameter.
                    //   }
                    //
                    if (location.Parent != null && location.Parent.Kind == Kind.Parameter)
                    {
                        location = location.Parent;
                    }
                    //   function y() {}
                    //   class C {
                    //       @y method(x, y) {} // <-- decorator y should be resolved at the class declaration, not the method.
                    //   }
                    //
                    // class Decorators are resolved outside of the class to avoid referencing type parameters of that class.
                    //
                    //   type T = number;
                    //   declare function y(x: T): any;
                    //   @param(1 as T) // <-- T should resolve to the type alias outside of class C
                    //   class C<T> {}
                    if (location.Parent != null && (IsClassElement(location.Parent) || location.Parent.Kind == Kind.ClassDeclaration))
                    {
                        location = location.Parent;
                    }
                    break;
                case Kind.Parameter:
                    {
                        var parameterDeclaration = location.AsParameterDeclaration();
                        if (lastLocation != null && (lastLocation == parameterDeclaration.Initializer ||
                            lastLocation == parameterDeclaration.Name() && IsBindingPattern(lastLocation)))
                        {
                            if (associatedDeclarationForContainingInitializerOrBindingName == null)
                            {
                                associatedDeclarationForContainingInitializerOrBindingName = location;
                            }
                        }
                        break;
                    }
                case Kind.BindingElement:
                    {
                        var bindingElement = location.AsBindingElement();
                        if (lastLocation != null && (lastLocation == bindingElement.Initializer ||
                            lastLocation == bindingElement.Name() && IsBindingPattern(lastLocation)))
                        {
                            if (IsPartOfParameterDeclaration(location) && associatedDeclarationForContainingInitializerOrBindingName == null)
                            {
                                associatedDeclarationForContainingInitializerOrBindingName = location;
                            }
                        }
                        break;
                    }
                case Kind.InferType:
                    if ((meaning & SymbolFlags.TypeParameter) != 0)
                    {
                        var parameterName = location.AsInferTypeNode().TypeParameter.AsTypeParameterDeclaration().Name();
                        if (parameterName != null && name == parameterName.Text())
                        {
                            result = location.AsInferTypeNode().TypeParameter.Symbol();
                            goto breakLoop;
                        }
                    }
                    break;
                case Kind.ExportSpecifier:
                    {
                        var exportSpecifier = location.AsExportSpecifier();
                        if (lastLocation != null && lastLocation == exportSpecifier.PropertyName && location.Parent.Parent.ModuleSpecifier() != null)
                        {
                            location = location.Parent.Parent.Parent;
                        }
                        break;
                    }
            }
            if (isSelfReferenceLocation(location, lastLocation))
            {
                lastSelfReferenceLocation = location;
            }
            lastLocation = location;
            // !!! In Strada, JSDocTemplateTag/JSDocParameterTag/JSDocReturnTag locations skip to
            // getEffectiveContainerForJSDocTemplateTag/getHostSignatureFromJSDoc instead of location.parent.
            // This is a no-op currently because JSDoc nodes have no locals and getEffectiveJSDocHost is not
            // fully ported for JS assignment patterns.
            location = location.Parent;
        }
    breakLoop:
        // We just climbed up parents looking for the name, meaning that we started in a descendant node of `lastLocation`.
        // If `result === lastSelfReferenceLocation.symbol`, that means that we are somewhere inside `lastSelfReferenceLocation` looking up a name, and resolving to `lastLocation` itself.
        // That means that this is a self-reference of `lastLocation`, and shouldn't count this when considering whether `lastLocation` is used.
        if (isUse && result != null && (lastSelfReferenceLocation == null || result != lastSelfReferenceLocation.Symbol()))
        {
            if (SymbolReferenced != null)
            {
                SymbolReferenced(result, meaning);
            }
        }
        if (result == null && !excludeGlobals)
        {
            result = lookup(Globals, name, meaning | SymbolFlags.GlobalLookup);
        }
        if (result == null)
        {
            if (originalLocation != null && IsInJSFile(originalLocation) && originalLocation.Parent != null)
            {
                if (IsRequireCall(originalLocation.Parent, false /*requireStringLiteralLikeArgument*/))
                {
                    return RequireSymbol;
                }
            }
        }
        if (nameNotFoundMessage != null)
        {
            if (propertyWithInvalidInitializer != null && OnPropertyWithInvalidInitializer != null && OnPropertyWithInvalidInitializer(originalLocation, name, propertyWithInvalidInitializer, result))
            {
                return null;
            }
            if (result == null)
            {
                if (OnFailedToResolveSymbol != null)
                {
                    OnFailedToResolveSymbol(originalLocation, name, meaning, nameNotFoundMessage);
                }
            }
            else
            {
                if (OnSuccessfullyResolvedSymbol != null)
                {
                    OnSuccessfullyResolvedSymbol(originalLocation, result, meaning, lastLocation, associatedDeclarationForContainingInitializerOrBindingName, withinDeferredContext);
                }
            }
        }
        return result;
    }

    internal bool useOuterVariableScopeInParameter(Symbol result, Node location, Node lastLocation)
    {
        if (IsParameterDeclaration(lastLocation))
        {
            var body = location.Body();
            if (body != null && result.ValueDeclaration() != null && result.ValueDeclaration().Pos() >= body.Pos() && result.ValueDeclaration().End() <= body.End())
            {
                // check for several cases where we introduce temporaries that require moving the name/initializer of the parameter to the body
                // - static field in a class expression
                // - optional chaining pre-es2020
                // - nullish coalesce pre-es2020
                // - spread assignment in binding pattern pre-es2017
                var functionLocation = location;
                var declarationRequiresScopeChange = Tristate.TSUnknown;
                if (GetRequiresScopeChangeCache != null)
                {
                    declarationRequiresScopeChange = GetRequiresScopeChangeCache(functionLocation);
                }
                if (declarationRequiresScopeChange == Tristate.TSUnknown)
                {
                    var any = false;
                    foreach (var p in functionLocation.Parameters())
                    {
                        if (requiresScopeChange(p))
                        {
                            any = true;
                            break;
                        }
                    }
                    declarationRequiresScopeChange = any ? Tristate.TSTrue : Tristate.TSFalse;
                    if (SetRequiresScopeChangeCache != null)
                    {
                        SetRequiresScopeChangeCache(functionLocation, declarationRequiresScopeChange);
                    }
                }
                return declarationRequiresScopeChange != Tristate.TSTrue;
            }
        }
        return false;
    }

    internal bool requiresScopeChange(Node node)
    {
        var d = node.AsParameterDeclaration();
        return requiresScopeChangeWorker(d.Name()) || d.Initializer != null && requiresScopeChangeWorker(d.Initializer);
    }

    internal bool requiresScopeChangeWorker(Node node)
    {
        switch (node.Kind)
        {
            case Kind.ArrowFunction:
            case Kind.FunctionExpression:
            case Kind.FunctionDeclaration:
            case Kind.Constructor:
                return false;
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.PropertyAssignment:
                return requiresScopeChangeWorker(node.Name());
            case Kind.PropertyDeclaration:
                if (HasStaticModifier(node))
                {
                    return !CompilerOptions.GetEmitStandardClassFields();
                }
                return requiresScopeChangeWorker(node.AsPropertyDeclaration().Name());
            default:
                if (IsNullishCoalesce(node) || IsOptionalChain(node))
                {
                    return CompilerOptions.GetEmitScriptTarget() < ScriptTarget.ES2020;
                }
                if (IsBindingElement(node) && node.AsBindingElement().DotDotDotToken != null && IsObjectBindingPattern(node.Parent))
                {
                    return CompilerOptions.GetEmitScriptTarget() < ScriptTarget.ES2017;
                }
                if (IsTypeNode(node))
                {
                    return false;
                }
                return node.ForEachChild(requiresScopeChangeWorker);
        }
    }

    internal void error(Node location, Message message, params ReadOnlySpan<object> args)
    {
        if (Error != null)
        {
            Error(location, message, args);
        }
        // Default implementation does not report errors
    }

    internal Symbol getSymbolOfDeclaration(Node node)
    {
        if (GetSymbolOfDeclaration != null)
        {
            return GetSymbolOfDeclaration(node);
        }

        // Default implementation does not support merged symbols
        return node.Symbol();
    }

    internal Symbol lookup(SymbolTable symbols, string name, SymbolFlags meaning)
    {
        if (Lookup != null)
        {
            return Lookup(symbols, name, meaning);
        }
        // Default implementation does not support following aliases or merged symbols
        if (meaning != 0)
        {
            var symbol = symbols.Get(name);
            if (symbol != null)
            {
                if ((symbol.Flags() & meaning) != 0)
                {
                    return symbol;
                }
            }
        }
        return null;
    }

    internal Symbol argumentsSymbol()
    {
        if (ArgumentsSymbol == null)
        {
            // Default implementation synthesizes a transient symbol for `arguments`
            ArgumentsSymbol = NewSymbol();
            ArgumentsSymbol.SetName("arguments");
            ArgumentsSymbol.SetFlags(SymbolFlags.Property | SymbolFlags.Transient);
        }
        return ArgumentsSymbol;
    }
}

public static partial class BinderUtil
{
    public static Symbol GetLocalSymbolForExportDefault(Symbol symbol)
    {
        if (!isExportDefaultSymbol(symbol) || symbol.Declarations().Length == 0)
        {
            return null;
        }
        foreach (var decl in symbol.Declarations())
        {
            var localSymbol = decl.LocalSymbol();
            if (localSymbol != null)
            {
                return localSymbol;
            }
        }
        return null;
    }

    internal static bool isExportDefaultSymbol(Symbol symbol) =>
        symbol != null && symbol.Declarations() != null && symbol.Declarations().Length > 0 && HasSyntacticModifier(symbol.Declarations()[0], ModifierFlags.Default);

    internal static bool getIsDeferredContext(Node location, Node lastLocation)
    {
        if (location.Kind != Kind.ArrowFunction && location.Kind != Kind.FunctionExpression)
        {
            // initializers in instance property declaration of class like entities are executed in constructor and thus deferred
            // A name is evaluated within the enclosing scope - so it shouldn't count as deferred
            return IsTypeQueryNode(location) ||
                (IsFunctionLikeDeclaration(location) || location.Kind == Kind.PropertyDeclaration && !IsStatic(location)) &&
                    (lastLocation == null || lastLocation != location.Name());
        }
        if (lastLocation != null && lastLocation == location.Name())
        {
            return false;
        }
        // generator functions and async functions are not inlined in control flow when immediately invoked
        if (location.BodyData().AsteriskToken != null || HasSyntacticModifier(location, ModifierFlags.Async))
        {
            return true;
        }
        return GetImmediatelyInvokedFunctionExpression(location) == null;
    }

    internal static bool isTypeParameterSymbolDeclaredInContainer(Symbol symbol, Node container)
    {
        var declarations = symbol.Declarations();
        if (declarations != null)
        {
            foreach (var decl in declarations)
            {
                if (decl.Kind == Kind.TypeParameter)
                {
                    var parent = decl.Parent;
                    if (parent == container)
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    internal static bool isSelfReferenceLocation(Node node, Node lastLocation)
    {
        switch (node.Kind)
        {
            case Kind.Parameter:
                return lastLocation != null && lastLocation == node.Name();
            case Kind.FunctionDeclaration:
            case Kind.ClassDeclaration:
            case Kind.InterfaceDeclaration:
            case Kind.EnumDeclaration:
            case Kind.TypeAliasDeclaration:
            case Kind.JSTypeAliasDeclaration:
            case Kind.ModuleDeclaration: // For `namespace N { N; }`
                return true;
        }
        return false;
    }
}
