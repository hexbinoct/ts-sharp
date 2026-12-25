// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 11954-13399: deprecation of uncalled
// references, property use before declaration, property accessibility, this expressions and this containers,
// type assertions, binary expressions, destructuring assignments, operator errors, NaN and nullish checks,
// syntactic truthiness/nullishness, instanceof and in expressions).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal bool isUncalledFunctionReference(Node node, Symbol symbol)
    {
        if ((symbol.Flags() & (SymbolFlags.Function | SymbolFlags.Method)) != 0)
        {
            var parent = AstUtil.FindAncestor(node.Parent, n => !AstUtil.IsAccessExpression(n));
            if (parent == null)
            {
                parent = node.Parent;
            }
            if (AstUtil.IsCallLikeExpression(parent))
            {
                return AstUtil.IsCallOrNewExpression(parent) && AstUtil.IsIdentifier(node) && hasMatchingArgument(parent, node);
            }
            return CoreUtil.Every(symbol.Declarations(), d => !AstUtil.IsFunctionLike(d) || IsDeprecatedDeclaration(d));
        }
        return true;
    }

    internal void checkPropertyNotUsedBeforeDeclaration(Symbol prop, Node node, Node right)
    {
        var valueDeclaration = prop.ValueDeclaration();
        if (valueDeclaration == null || AstUtil.GetSourceFileOfNode(node).IsDeclarationFile)
        {
            return;
        }
        Diagnostic diagnostic = null;
        var declarationName = right.Text();
        if (isInPropertyInitializerOrClassStaticBlock(node, false /*ignoreArrowFunctions*/) &&
            !isOptionalPropertyDeclaration(valueDeclaration) &&
            !(AstUtil.IsAccessExpression(node) && AstUtil.IsAccessExpression(node.Expression())) &&
            !isBlockScopedNameDeclaredBeforeUse(valueDeclaration, right) &&
            !(AstUtil.IsMethodDeclaration(valueDeclaration) && (getCombinedModifierFlagsCached(valueDeclaration) & ModifierFlags.Static) != 0) &&
            (compilerOptions.GetUseDefineForClassFields() || !isPropertyDeclaredInAncestorClass(prop)))
        {
            diagnostic = error(right, Diagnostics.Property_0_is_used_before_its_initialization, declarationName);
        }
        else if (AstUtil.IsClassDeclaration(valueDeclaration) && !AstUtil.IsTypeReferenceNode(node.Parent) && (valueDeclaration.Flags & NodeFlags.Ambient) == 0 && !isBlockScopedNameDeclaredBeforeUse(valueDeclaration, right))
        {
            diagnostic = error(right, Diagnostics.Class_0_used_before_its_declaration, declarationName);
        }
        if (diagnostic != null)
        {
            diagnostic.AddRelatedInfo(NewDiagnosticForNode(valueDeclaration, Diagnostics.X_0_is_declared_here, declarationName));
        }
    }

    internal bool isOptionalPropertyDeclaration(Node node) =>
        AstUtil.IsPropertyDeclaration(node) && !AstUtil.HasAccessorModifier(node) && AstUtil.IsQuestionToken(node.PostfixToken());

    internal bool isPropertyDeclaredInAncestorClass(Symbol prop)
    {
        if ((prop.Parent().Flags() & SymbolFlags.Class) != 0)
        {
            var baseTypes = getBaseTypes(getDeclaredTypeOfSymbol(prop.Parent()));
            if (len(baseTypes) != 0)
            {
                var superProperty = getPropertyOfType(baseTypes[0], prop.Name());
                return superProperty != null && superProperty.ValueDeclaration() != null;
            }
        }
        return false;
    }

    /**
     * Check whether the requested property access is valid.
     * Returns true if node is a valid property access, and false otherwise.
     * @param node The node to be checked.
     * @param isSuper True if the access is from `super.`.
     * @param type The type of the object whose property is being accessed. (Not the type of the property.)
     * @param prop The symbol for the property being accessed.
     */
    internal bool checkPropertyAccessibility(Node node, bool isSuper, bool writing, Type t, Symbol prop) =>
        checkPropertyAccessibilityEx(node, isSuper, writing, t, prop, true /*reportError*/);

    internal bool checkPropertyAccessibilityEx(Node node, bool isSuper, bool writing, Type t, Symbol prop, bool reportError)
    {
        Node errorNode = null;
        if (reportError)
        {
            switch (node.Kind)
            {
                case Kind.PropertyAccessExpression:
                    errorNode = node.Name();
                    break;
                case Kind.QualifiedName:
                    errorNode = node.AsQualifiedName().Right;
                    break;
                case Kind.ImportType:
                    errorNode = node;
                    break;
                case Kind.BindingElement:
                    errorNode = getBindingElementPropertyName(node);
                    break;
                default:
                    errorNode = node.Name();
                    break;
            }
        }
        return checkPropertyAccessibilityAtLocation(node, isSuper, writing, t, prop, errorNode);
    }

    /**
     * Check whether the requested property can be accessed at the requested location.
     * Returns true if node is a valid property access, and false otherwise.
     * @param location The location node where we want to check if the property is accessible.
     * @param isSuper True if the access is from `super.`.
     * @param writing True if this is a write property access, false if it is a read property access.
     * @param containingType The type of the object whose property is being accessed. (Not the type of the property.)
     * @param prop The symbol for the property being accessed.
     * @param errorNode The node where we should report an invalid property access error, or undefined if we should not report errors.
     */
    internal bool checkPropertyAccessibilityAtLocation(Node location, bool isSuper, bool writing, Type containingType, Symbol prop, Node errorNode)
    {
        var flags = getDeclarationModifierFlagsFromSymbolEx(prop, writing);
        if (isSuper)
        {
            // TS 1.0 spec (April 2014): 4.8.2
            // - In a constructor, instance member function, instance member accessor, or
            //   instance member variable initializer where this references a derived class instance,
            //   a super property access is permitted and must specify a public instance member function of the base class.
            // - In a static member function or static member accessor
            //   where this references the constructor function object of a derived class,
            //   a super property access is permitted and must specify a public static member function of the base class.
            if ((flags & ModifierFlags.Abstract) != 0)
            {
                // A method cannot be accessed in a super property access if the method is abstract.
                // This error could mask a private property access error. But, a member
                // cannot simultaneously be private and abstract, so this will trigger an
                // additional error elsewhere.
                if (errorNode != null)
                {
                    error(errorNode, Diagnostics.Abstract_method_0_in_class_1_cannot_be_accessed_via_super_expression, symbolToString(prop), TypeToString(getDeclaringClass(prop)));
                }
                return false;
            }
            // A class field cannot be accessed via super.* from a derived class.
            // This is true for both [[Set]] (old) and [[Define]] (ES spec) semantics.
            if ((flags & ModifierFlags.Static) == 0 && CoreUtil.Some(prop.Declarations(), isClassInstanceProperty))
            {
                if (errorNode != null)
                {
                    error(errorNode, Diagnostics.Class_field_0_defined_by_the_parent_class_is_not_accessible_in_the_child_class_via_super, symbolToString(prop));
                }
                return false;
            }
        }
        // Referencing abstract properties within their own constructors is not allowed
        if ((flags & ModifierFlags.Abstract) != 0 && symbolHasNonMethodDeclaration(prop) && (isThisProperty(location) ||
            isThisInitializedObjectBindingExpression(location) ||
            AstUtil.IsObjectBindingPattern(location.Parent) && isThisInitializedDeclaration(location.Parent.Parent)))
        {
            var parentSymbol = getParentOfSymbol(prop);
            if (parentSymbol != null && (parentSymbol.Flags() & SymbolFlags.Class) != 0 && isNodeUsedDuringClassInitialization(location))
            {
                if (errorNode != null)
                {
                    error(errorNode, Diagnostics.Abstract_property_0_in_class_1_cannot_be_accessed_in_the_constructor, symbolToString(prop), symbolToString(parentSymbol));
                }
                return false;
            }
        }
        // Public properties are otherwise accessible.
        if ((flags & ModifierFlags.NonPublicAccessibilityModifier) == 0)
        {
            return true;
        }
        // Property is known to be private or protected at this point
        // Private property is accessible if the property is within the declaring class
        if ((flags & ModifierFlags.Private) != 0)
        {
            Node declaringClassDeclaration = null;
            var parent = getParentOfSymbol(prop);
            if (parent != null)
            {
                declaringClassDeclaration = AstUtil.GetClassLikeDeclarationOfSymbol(parent);
            }
            if (declaringClassDeclaration == null || !isNodeWithinClass(location, declaringClassDeclaration))
            {
                if (errorNode != null)
                {
                    var @class = getDeclaringClass(prop) ?? containingType;
                    error(errorNode, Diagnostics.Property_0_is_private_and_only_accessible_within_class_1, symbolToString(prop), TypeToString(@class));
                }
                return false;
            }
            return true;
        }
        // Property is known to be protected at this point
        // All protected properties of a supertype are accessible in a super access
        if (isSuper)
        {
            return true;
        }
        // Find the first enclosing class that has the declaring classes of the protected constituents
        // of the property as base classes
        Type enclosingClass = null;
        var container = AstUtil.GetContainingClass(location);
        while (container != null)
        {
            var @class = getDeclaredTypeOfSymbol(getSymbolOfDeclaration(container));
            if (isClassDerivedFromDeclaringClasses(@class, prop, writing))
            {
                enclosingClass = @class;
                break;
            }
            container = AstUtil.GetContainingClass(container);
        }
        // A protected property is accessible if the property is within the declaring class or classes derived from it
        if (enclosingClass == null)
        {
            // allow PropertyAccessibility if context is in function with this parameter
            // static member access is disallowed
            var @class = getEnclosingClassFromThisParameter(location);
            if (@class != null && isClassDerivedFromDeclaringClasses(@class, prop, writing))
            {
                enclosingClass = @class;
            }
            if ((flags & ModifierFlags.Static) != 0 || enclosingClass == null)
            {
                if (errorNode != null)
                {
                    var cls = getDeclaringClass(prop) ?? containingType;
                    error(errorNode, Diagnostics.Property_0_is_protected_and_only_accessible_within_class_1_and_its_subclasses, symbolToString(prop), TypeToString(cls));
                }
                return false;
            }
        }
        // No further restrictions for static properties
        if ((flags & ModifierFlags.Static) != 0)
        {
            return true;
        }
        if ((containingType.flags & TypeFlags.TypeParameter) != 0)
        {
            // get the original type -- represented as the type constraint of the 'this' type
            if (containingType.AsTypeParameter().isThisType)
            {
                containingType = getConstraintOfTypeParameter(containingType);
            }
            else
            {
                containingType = getBaseConstraintOfType(containingType);
            }
        }
        if (containingType == null || !hasBaseType(containingType, enclosingClass))
        {
            if (errorNode != null && containingType != null)
            {
                error(errorNode, Diagnostics.Property_0_is_protected_and_only_accessible_through_an_instance_of_class_1_This_is_an_instance_of_class_2, symbolToString(prop), TypeToString(enclosingClass), TypeToString(containingType));
            }
            return false;
        }
        return true;
    }

    internal bool symbolHasNonMethodDeclaration(Symbol symbol) =>
        forEachProperty(symbol, prop => (prop.Flags() & SymbolFlags.Method) == 0);

    // Invoke the callback for each underlying property symbol of the given symbol and return the first
    // value that isn't undefined.
    internal bool forEachProperty(Symbol prop, Func<Symbol, bool> callback)
    {
        if ((prop.CheckFlags() & CheckFlags.Synthetic) == 0)
        {
            return callback(prop);
        }
        foreach (var t in valueSymbolLinks.Get(prop).getContainingType().Types() ?? [])
        {
            var p = getPropertyOfType(t, prop.Name());
            if (p != null && forEachProperty(p, callback))
            {
                return true;
            }
        }
        return false;
    }

    // Return the declaring class type of a property or undefined if property not declared in class
    internal Type getDeclaringClass(Symbol prop)
    {
        if (prop.Parent() != null && (prop.Parent().Flags() & SymbolFlags.Class) != 0)
        {
            return getDeclaredTypeOfSymbol(getParentOfSymbol(prop));
        }
        return null;
    }

    // Return true if source property is a valid override of protected parts of target property.
    internal bool isValidOverrideOf(Symbol sourceProp, Symbol targetProp) =>
        !forEachProperty(targetProp, tp =>
        {
            if ((getDeclarationModifierFlagsFromSymbol(tp) & ModifierFlags.Protected) != 0)
            {
                return !isPropertyInClassDerivedFrom(sourceProp, getDeclaringClass(tp));
            }
            return false;
        });

    // Return true if some underlying source property is declared in a class that derives
    // from the given base class.
    internal bool isPropertyInClassDerivedFrom(Symbol prop, Type baseClass) =>
        forEachProperty(prop, sp =>
        {
            var sourceClass = getDeclaringClass(sp);
            if (sourceClass != null)
            {
                return hasBaseType(sourceClass, baseClass);
            }
            return false;
        });

    internal bool isNodeUsedDuringClassInitialization(Node node) =>
        AstUtil.FindAncestorOrQuit(node, element =>
        {
            if (AstUtil.IsConstructorDeclaration(element) && AstUtil.NodeIsPresent(element.Body()) || AstUtil.IsPropertyDeclaration(element))
            {
                return FindAncestorResult.True;
            }
            else if (AstUtil.IsClassLike(element) || AstUtil.IsFunctionLikeDeclaration(element))
            {
                return FindAncestorResult.Quit;
            }
            return FindAncestorResult.False;
        }) != null;

    internal bool isNodeWithinClass(Node node, Node classDeclaration) =>
        forEachEnclosingClass(node, n => n == classDeclaration);

    internal bool forEachEnclosingClass(Node node, Func<Node, bool> callback)
    {
        var containingClass = AstUtil.GetContainingClass(node);
        while (containingClass != null)
        {
            var result = callback(containingClass);
            if (result)
            {
                return true;
            }
            containingClass = AstUtil.GetContainingClass(containingClass);
        }
        return false;
    }

    // Return true if the given class derives from each of the declaring classes of the protected
    // constituents of the given property.
    internal bool isClassDerivedFromDeclaringClasses(Type checkClass, Symbol prop, bool writing) =>
        !forEachProperty(prop, p =>
        {
            if ((getDeclarationModifierFlagsFromSymbolEx(p, writing) & ModifierFlags.Protected) != 0)
            {
                return !hasBaseType(checkClass, getDeclaringClass(p));
            }
            return false;
        });

    internal Type getEnclosingClassFromThisParameter(Node node)
    {
        // 'this' type for a node comes from, in priority order...
        // 1. The type of a syntactic 'this' parameter in the enclosing function scope
        var thisParameter = getThisParameterFromNodeContext(node);
        Type thisType = null;
        if (thisParameter != null && thisParameter.Type() != null)
        {
            thisType = getTypeFromTypeNode(thisParameter.Type());
        }
        if (thisType != null)
        {
            // 2. The constraint of a type parameter used for an explicit 'this' parameter
            if ((thisType.flags & TypeFlags.TypeParameter) != 0)
            {
                thisType = getConstraintOfTypeParameter(thisType);
            }
        }
        else
        {
            // 3. The 'this' parameter of a contextual type
            var thisContainer = AstUtil.GetThisContainer(node, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
            if (thisContainer != null && AstUtil.IsFunctionLike(thisContainer))
            {
                thisType = getContextualThisParameterType(thisContainer);
            }
        }
        if (thisType != null && (thisType.objectFlags & (ObjectFlags.ClassOrInterface | ObjectFlags.Reference)) != 0)
        {
            return CheckerUtil.getTargetType(thisType);
        }
        return null;
    }
}

public static partial class CheckerUtil
{
    internal static Node getThisParameterFromNodeContext(Node node)
    {
        var thisContainer = AstUtil.GetThisContainer(node, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
        if (thisContainer != null && AstUtil.IsFunctionLike(thisContainer))
        {
            return AstUtil.GetThisParameter(thisContainer);
        }
        return null;
    }
}

public sealed partial class Checker
{
    internal Type getContextualThisParameterType(Node fn)
    {
        if (AstUtil.IsArrowFunction(fn))
        {
            return null;
        }
        if (isContextSensitiveFunctionOrObjectLiteralMethod(fn))
        {
            var contextualSignature = getContextualSignature(fn);
            if (contextualSignature != null)
            {
                var thisParameter = contextualSignature.ThisParameter();
                if (thisParameter != null)
                {
                    return getTypeOfSymbol(thisParameter);
                }
            }
        }
        var inJs = AstUtil.IsInJSFile(fn);
        if (noImplicitThis || inJs)
        {
            var containingLiteral = getContainingObjectLiteral(fn);
            if (containingLiteral != null)
            {
                // We have an object literal method. Check if the containing object literal has a contextual type
                // that includes a ThisType<T>. If so, T is the contextual type for 'this'. We continue looking in
                // any directly enclosing object literals.
                var contextualType = getApparentTypeOfContextualType(containingLiteral, ContextFlags.None);
                var thisType = getThisTypeOfObjectLiteralFromContextualType(containingLiteral, contextualType);
                if (thisType != null)
                {
                    return instantiateType(thisType, getMapperFromContext(getInferenceContext(containingLiteral)));
                }
                // There was no contextual ThisType<T> for the containing object literal, so the contextual type
                // for 'this' is the non-null form of the contextual type for the containing object literal or
                // the type of the object literal itself.
                if (contextualType != null)
                {
                    thisType = GetNonNullableType(contextualType);
                }
                else
                {
                    thisType = checkExpressionCached(containingLiteral);
                }
                return getWidenedType(thisType);
            }
            // In an assignment of the form 'obj.xxx = function(...)' or 'obj[xxx] = function(...)', the
            // contextual type for 'this' is 'obj'.
            var parent = AstUtil.WalkUpParenthesizedExpressions(fn.Parent);
            if (AstUtil.IsAssignmentExpression(parent, false))
            {
                var target = parent.AsBinaryExpression().Left;
                if (AstUtil.IsAccessExpression(target))
                {
                    var expression = target.Expression();
                    // Don't contextually type `this` as `exports` in `exports.Point = function(x, y) { this.x = x; this.y = y; }`
                    if (inJs && AstUtil.IsIdentifier(expression))
                    {
                        var sourceFile = AstUtil.GetSourceFileOfNode(parent);
                        if (sourceFile.CommonJSModuleIndicator != null && (getResolvedSymbol(expression).Flags() & SymbolFlags.ModuleExports) != 0)
                        {
                            return null;
                        }
                    }
                    return getWidenedType(checkExpressionCached(expression));
                }
            }
        }
        return null;
    }

    internal Type checkThisExpression(Node node)
    {
        // Stop at the first arrow function so that we can
        // tell whether 'this' needs to be captured.
        var container = AstUtil.GetThisContainer(node, true /*includeArrowFunctions*/, true /*includeClassComputedPropertyName*/);
        var capturedByArrowFunction = false;
        var thisInComputedPropertyName = false;
        if (AstUtil.IsConstructorDeclaration(container))
        {
            checkThisBeforeSuper(node, container, Diagnostics.X_super_must_be_called_before_accessing_this_in_the_constructor_of_a_derived_class);
        }
        while (true)
        {
            // Now skip arrow functions to get the "real" owner of 'this'.
            if (AstUtil.IsArrowFunction(container))
            {
                container = AstUtil.GetThisContainer(container, false /*includeArrowFunctions*/, !thisInComputedPropertyName);
                capturedByArrowFunction = true;
            }
            if (AstUtil.IsComputedPropertyName(container))
            {
                container = AstUtil.GetThisContainer(container, !capturedByArrowFunction, false /*includeClassComputedPropertyName*/);
                thisInComputedPropertyName = true;
                continue;
            }
            break;
        }
        checkThisInStaticClassFieldInitializerInDecoratedClass(node, container);
        if (thisInComputedPropertyName)
        {
            error(node, Diagnostics.X_this_cannot_be_referenced_in_a_computed_property_name);
        }
        else
        {
            switch (container.Kind)
            {
                case Kind.ModuleDeclaration:
                    error(node, Diagnostics.X_this_cannot_be_referenced_in_a_module_or_namespace_body);
                    // do not return here so in case if lexical this is captured - it will be reflected in flags on NodeLinks
                    break;
                case Kind.EnumDeclaration:
                    error(node, Diagnostics.X_this_cannot_be_referenced_in_current_location);
                    // do not return here so in case if lexical this is captured - it will be reflected in flags on NodeLinks
                    break;
            }
        }
        var t = tryGetThisTypeAtEx(node, true /*includeGlobalThis*/, container);
        if (noImplicitThis)
        {
            var globalThisType = getTypeOfSymbol(globalThisSymbol);
            if (t == globalThisType && capturedByArrowFunction)
            {
                error(node, Diagnostics.The_containing_arrow_function_captures_the_global_value_of_this);
            }
            else if (t == null)
            {
                // With noImplicitThis, functions may not reference 'this' if it has type 'any'
                var diag = error(node, Diagnostics.X_this_implicitly_has_type_any_because_it_does_not_have_a_type_annotation);
                if (!AstUtil.IsSourceFile(container))
                {
                    var outsideThis = tryGetThisTypeAt(container);
                    if (outsideThis != null && outsideThis != globalThisType)
                    {
                        diag.AddRelatedInfo(createDiagnosticForNode(container, Diagnostics.An_outer_value_of_this_is_shadowed_by_this_container));
                    }
                }
            }
        }
        if (t == null)
        {
            return anyType;
        }
        return t;
    }

    internal Type tryGetThisTypeAt(Node node) => tryGetThisTypeAtEx(node, true /*includeGlobalThis*/, null /*container*/);

    public Type TryGetThisTypeAtEx(Node node, bool includeGlobalThis, Node container)
    {
        var reparsed = AstUtil.GetReparsedNodeForNode(node);
        if ((reparsed.Flags & NodeFlags.JSDoc) != 0 && (reparsed.Flags & NodeFlags.Reparsed) == 0)
        {
            return null; // Binder doesn't process non-reparsed JSDoc nodes
        }
        return tryGetThisTypeAtEx(reparsed, includeGlobalThis, AstUtil.GetReparsedNodeForNode(container));
    }

    internal Type tryGetThisTypeAtEx(Node node, bool includeGlobalThis, Node container)
    {
        if (container == null)
        {
            container = getThisContainer(node, false /*includeArrowFunctions*/, false /*includeClassComputedPropertyName*/);
        }
        if (AstUtil.IsFunctionLike(container) && (!isInParameterInitializerBeforeContainingFunction(node) || AstUtil.GetThisParameter(container) != null))
        {
            var sig = getSignatureOfFullSignatureType(container);
            if (sig == null)
            {
                sig = getSignatureFromDeclaration(container);
            }
            var thisType = getThisTypeOfSignature(sig);
            // Note: a parameter initializer should refer to class-this unless function-this is explicitly annotated.
            // If this is a function in a JS file, it might be a class method.
            if (thisType == null)
            {
                thisType = getContextualThisParameterType(container);
            }
            if (thisType != null)
            {
                return getFlowTypeOfReference(node, thisType);
            }
        }
        if (container.Parent != null && AstUtil.IsClassLike(container.Parent))
        {
            var symbol = getSymbolOfDeclaration(container.Parent);
            Type t;
            if (AstUtil.IsStatic(container))
            {
                t = getTypeOfSymbol(symbol);
            }
            else
            {
                t = getDeclaredTypeOfSymbol(symbol).AsInterfaceType().thisType;
            }
            return getFlowTypeOfReference(node, t);
        }
        if (AstUtil.IsSourceFile(container))
        {
            // look up in the source file's locals or exports
            if (container.AsSourceFile().ExternalModuleIndicator != null)
            {
                // TODO: Maybe issue a better error than 'object is possibly undefined'
                return undefinedType;
            }
            if (includeGlobalThis)
            {
                return getTypeOfSymbol(globalThisSymbol);
            }
        }
        return null;
    }

    internal Node getThisContainer(Node node, bool includeArrowFunctions, bool includeClassComputedPropertyName)
    {
        while (true)
        {
            node = node.Parent;
            if (node == null)
            {
                // If we never pass in a SourceFile, this should be unreachable, since we'll stop when we reach that.
                throw new InvalidOperationException("No parent in getThisContainer");
            }
            switch (node.Kind)
            {
                case Kind.ComputedPropertyName:
                    // If the grandparent node is an object literal (as opposed to a class),
                    // then the computed property is not a 'this' container.
                    // A computed property name in a class needs to be a this container
                    // so that we can error on it.
                    if (includeClassComputedPropertyName && AstUtil.IsClassLike(node.Parent.Parent))
                    {
                        return node;
                    }
                    // If this is a computed property, then the parent should not
                    // make it a this container. The parent might be a property
                    // in an object literal, like a method or accessor. But in order for
                    // such a parent to be a this container, the reference must be in
                    // the *body* of the container.
                    node = node.Parent.Parent;
                    break;
                case Kind.Decorator:
                    // Decorators are always applied outside of the body of a class or method.
                    if (node.Parent.Kind == Kind.Parameter && AstUtil.IsClassElement(node.Parent.Parent))
                    {
                        // If the decorator's parent is a Parameter, we resolve the this container from
                        // the grandparent class declaration.
                        node = node.Parent.Parent;
                    }
                    else if (AstUtil.IsClassElement(node.Parent))
                    {
                        // If the decorator's parent is a class element, we resolve the 'this' container
                        // from the parent class declaration.
                        node = node.Parent;
                    }
                    break;
                case Kind.ArrowFunction:
                    if (!includeArrowFunctions)
                    {
                        continue;
                    }
                    return node;
                case Kind.FunctionDeclaration:
                case Kind.FunctionExpression:
                case Kind.ModuleDeclaration:
                case Kind.ClassStaticBlockDeclaration:
                case Kind.PropertyDeclaration:
                case Kind.PropertySignature:
                case Kind.MethodDeclaration:
                case Kind.MethodSignature:
                case Kind.Constructor:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                case Kind.CallSignature:
                case Kind.ConstructSignature:
                case Kind.IndexSignature:
                case Kind.EnumDeclaration:
                case Kind.SourceFile:
                    return node;
            }
        }
    }

    internal bool isInParameterInitializerBeforeContainingFunction(Node node)
    {
        var inBindingInitializer = false;
        while (node.Parent != null && !AstUtil.IsFunctionLike(node.Parent))
        {
            if (AstUtil.IsParameterDeclaration(node.Parent))
            {
                if (inBindingInitializer || node.Parent.Initializer() == node)
                {
                    return true;
                }
            }

            if (AstUtil.IsBindingElement(node.Parent) && node.Parent.Initializer() == node)
            {
                inBindingInitializer = true;
            }

            node = node.Parent;
        }

        return false;
    }

    internal void checkThisInStaticClassFieldInitializerInDecoratedClass(Node thisExpression, Node container)
    {
        if (AstUtil.IsPropertyDeclaration(container) && AstUtil.HasStaticModifier(container) && legacyDecorators)
        {
            var initializer = container.Initializer();
            if (initializer != null && initializer.Loc.ContainsInclusive(thisExpression.Pos()) && AstUtil.HasDecorators(container.Parent))
            {
                error(thisExpression, Diagnostics.Cannot_use_this_in_a_static_property_initializer_of_a_decorated_class);
            }
        }
    }

    internal void checkThisBeforeSuper(Node node, Node container, Message diagnosticMessage)
    {
        var containingClassDecl = container.Parent;
        var baseTypeNode = AstUtil.GetClassExtendsHeritageElement(containingClassDecl);
        // If a containing class does not have extends clause or the class extends null
        // skip checking whether super statement is called before "this" accessing.
        if (baseTypeNode != null && !classDeclarationExtendsNull(containingClassDecl))
        {
            if (node.FlowNodeData() != null && !isPostSuperFlowNode(node.FlowNodeData().FlowNode, false /*noCacheCheck*/))
            {
                error(node, diagnosticMessage);
            }
        }
    }

    /**
     * Check if the given class-declaration extends null then return true.
     * Otherwise, return false
     * @param classDecl a class declaration to check if it extends null
     */
    internal bool classDeclarationExtendsNull(Node classDecl)
    {
        var classSymbol = getSymbolOfDeclaration(classDecl);
        var classInstanceType = getDeclaredTypeOfSymbol(classSymbol);
        var baseConstructorType = getBaseConstructorTypeOfClass(classInstanceType);
        return baseConstructorType == nullWideningType;
    }

    internal Type checkAssertion(Node node, CheckMode checkMode)
    {
        if (node.Kind == Kind.TypeAssertionExpression)
        {
            var file = AstUtil.GetSourceFileOfNode(node);
            if (file != null && file.FileName().ExtensionIsOneOf([TsPath.TsPathUtil.ExtensionMts, TsPath.TsPathUtil.ExtensionCts]))
            {
                grammarErrorOnNode(node, Diagnostics.This_syntax_is_reserved_in_files_with_the_mts_or_cts_extension_Use_an_as_expression_instead);
            }
            if (shouldCheckErasableSyntax(node))
            {
                addDiagnostic(AstUtil.NewDiagnostic(AstUtil.GetSourceFileOfNode(node), CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(AstUtil.GetSourceFileOfNode(node).Text(), node.Pos()), node.Expression().Pos()), Diagnostics.This_syntax_is_not_allowed_when_erasableSyntaxOnly_is_enabled));
            }
        }
        var typeNode = node.Type();
        var exprType = checkExpressionEx(node.Expression(), checkMode);
        // Always check the type node so its identifiers are resolved. resolveName knows not
        // to resolve (or report an error for) the `const` in a `const` assertion, so this is
        // safe even for `x as const` and keeps diagnostics stable regardless of traversal order.
        checkSourceElement(typeNode);
        if (isConstTypeReference(typeNode))
        {
            if (!isValidConstAssertionArgument(node.Expression()))
            {
                error(node.Expression(), Diagnostics.A_const_assertion_can_only_be_applied_to_references_to_enum_members_or_string_number_boolean_array_or_object_literals);
            }
            return getRegularTypeOfLiteralType(exprType);
        }
        ref var links = ref assertionLinks.Get(node);
        links.exprType = exprType;
        checkNodeDeferred(node);
        return getTypeFromTypeNode(typeNode);
    }

    internal void checkAssertionDeferred(Node node)
    {
        var typeNode = node.Type();
        var exprType = getRegularTypeOfObjectLiteral(getBaseTypeOfLiteralType(assertionLinks.Get(node).exprType));
        var targetType = getTypeFromTypeNode(typeNode);
        if (!isErrorType(targetType))
        {
            var widenedType = getWidenedType(exprType);
            if (!isTypeComparableTo(targetType, widenedType))
            {
                var errNode = node;
                if ((typeNode.Flags & NodeFlags.Reparsed) != 0)
                {
                    errNode = typeNode;
                }
                checkTypeComparableTo(exprType, targetType, errNode, Diagnostics.Conversion_of_type_0_to_type_1_may_be_a_mistake_because_neither_type_sufficiently_overlaps_with_the_other_If_this_was_intentional_convert_the_expression_to_unknown_first);
            }
        }
    }

    internal Type checkBinaryExpression(Node node, CheckMode checkMode)
    {
        var binary = node.AsBinaryExpression();
        return checkBinaryLikeExpression(binary.Left, binary.OperatorToken, binary.Right, checkMode, node);
    }
}

public sealed partial class Checker
{
    internal Type checkBinaryLikeExpression(Node left, Node operatorToken, Node right, CheckMode checkMode, Node errorNode)
    {
        var @operator = operatorToken.Kind;
        if (@operator == Kind.EqualsToken && (left.Kind == Kind.ObjectLiteralExpression || left.Kind == Kind.ArrayLiteralExpression))
        {
            return checkDestructuringAssignment(left, checkExpressionEx(right, checkMode), checkMode, right.Kind == Kind.ThisKeyword);
        }
        var leftType = checkExpressionEx(left, checkMode);
        var rightType = checkExpressionEx(right, checkMode);
        if (AstUtil.IsLogicalOrCoalescingBinaryOperator(@operator))
        {
            var parent = left.Parent.Parent;
            while (AstUtil.IsParenthesizedExpression(parent) || AstUtil.IsLogicalOrCoalescingBinaryExpression(parent))
            {
                parent = parent.Parent;
            }
            if (@operator == Kind.AmpersandAmpersandToken || AstUtil.IsIfStatement(parent))
            {
                Node body = null;
                if (AstUtil.IsIfStatement(parent))
                {
                    body = parent.AsIfStatement().ThenStatement;
                }
                checkTestingKnownTruthyCallableOrAwaitableOrEnumMemberType(left, leftType, body);
            }
            if (AstUtil.IsLogicalBinaryOperator(@operator))
            {
                checkTruthinessOfType(leftType, left);
            }
        }
        switch (@operator)
        {
            case Kind.AsteriskToken:
            case Kind.AsteriskAsteriskToken:
            case Kind.AsteriskEqualsToken:
            case Kind.AsteriskAsteriskEqualsToken:
            case Kind.SlashToken:
            case Kind.SlashEqualsToken:
            case Kind.PercentToken:
            case Kind.PercentEqualsToken:
            case Kind.MinusToken:
            case Kind.MinusEqualsToken:
            case Kind.LessThanLessThanToken:
            case Kind.LessThanLessThanEqualsToken:
            case Kind.GreaterThanGreaterThanToken:
            case Kind.GreaterThanGreaterThanEqualsToken:
            case Kind.GreaterThanGreaterThanGreaterThanToken:
            case Kind.GreaterThanGreaterThanGreaterThanEqualsToken:
            case Kind.BarToken:
            case Kind.BarEqualsToken:
            case Kind.CaretToken:
            case Kind.CaretEqualsToken:
            case Kind.AmpersandToken:
            case Kind.AmpersandEqualsToken:
            {
                if (leftType == silentNeverType || rightType == silentNeverType)
                {
                    return silentNeverType;
                }
                leftType = checkNonNullType(leftType, left);
                rightType = checkNonNullType(rightType, right);
                // if a user tries to apply a bitwise operator to 2 boolean operands
                // try and return them a helpful suggestion
                if ((leftType.flags & TypeFlags.BooleanLike) != 0 && (rightType.flags & TypeFlags.BooleanLike) != 0)
                {
                    var suggestedOperator = getSuggestedBooleanOperator(@operator);
                    if (suggestedOperator != Kind.Unknown)
                    {
                        error(operatorToken, Diagnostics.The_0_operator_is_not_allowed_for_boolean_types_Consider_using_1_instead, ScannerUtil.TokenToString(operatorToken.Kind), ScannerUtil.TokenToString(suggestedOperator));
                        return numberType;
                    }
                }
                // otherwise just check each operand separately and report errors as normal
                var leftOk = checkArithmeticOperandType(left, leftType, Diagnostics.The_left_hand_side_of_an_arithmetic_operation_must_be_of_type_any_number_bigint_or_an_enum_type, true /*isAwaitValid*/);
                var rightOk = checkArithmeticOperandType(right, rightType, Diagnostics.The_right_hand_side_of_an_arithmetic_operation_must_be_of_type_any_number_bigint_or_an_enum_type, true /*isAwaitValid*/);
                Type resultType;
                // If both are any or unknown, allow operation; assume it will resolve to number
                if (isTypeAssignableToKind(leftType, TypeFlags.AnyOrUnknown) && isTypeAssignableToKind(rightType, TypeFlags.AnyOrUnknown) || !maybeTypeOfKind(leftType, TypeFlags.BigIntLike) && !maybeTypeOfKind(rightType, TypeFlags.BigIntLike))
                {
                    resultType = numberType;
                }
                else if (bothAreBigIntLike(leftType, rightType))
                {
                    switch (@operator)
                    {
                        case Kind.GreaterThanGreaterThanGreaterThanToken:
                        case Kind.GreaterThanGreaterThanGreaterThanEqualsToken:
                            reportOperatorError(leftType, @operator, rightType, errorNode, null);
                            break;
                        case Kind.AsteriskAsteriskToken:
                        case Kind.AsteriskAsteriskEqualsToken:
                            if (languageVersion < ScriptTarget.ES2016)
                            {
                                error(errorNode, Diagnostics.Exponentiation_cannot_be_performed_on_bigint_values_unless_the_target_option_is_set_to_es2016_or_later);
                            }
                            break;
                    }
                    resultType = bigintType;
                }
                else
                {
                    reportOperatorError(leftType, @operator, rightType, errorNode, bothAreBigIntLike);
                    resultType = errorType;
                }
                if (leftOk && rightOk)
                {
                    checkAssignmentOperator(left, @operator, right, leftType, resultType);
                    switch (@operator)
                    {
                        case Kind.LessThanLessThanToken:
                        case Kind.LessThanLessThanEqualsToken:
                        case Kind.GreaterThanGreaterThanToken:
                        case Kind.GreaterThanGreaterThanEqualsToken:
                        case Kind.GreaterThanGreaterThanGreaterThanToken:
                        case Kind.GreaterThanGreaterThanGreaterThanEqualsToken:
                            var rhsEval = evaluate(right, right);
                            if (rhsEval.Value is Number numValue && numValue.Abs() >= 32)
                            {
                                // Elevate from suggestion to error within an enum member
                                errorOrSuggestion(AstUtil.IsEnumMember(AstUtil.WalkUpParenthesizedExpressions(right.Parent.Parent)), errorNode, Diagnostics.This_operation_can_be_simplified_This_shift_is_identical_to_0_1_2, ScannerUtil.GetTextOfNode(left), ScannerUtil.TokenToString(@operator), numValue.Remainder(32));
                            }
                            break;
                    }
                }
                return resultType;
            }
            case Kind.PlusToken:
            case Kind.PlusEqualsToken:
            {
                if (leftType == silentNeverType || rightType == silentNeverType)
                {
                    return silentNeverType;
                }
                if (!isTypeAssignableToKind(leftType, TypeFlags.StringLike) && !isTypeAssignableToKind(rightType, TypeFlags.StringLike))
                {
                    leftType = checkNonNullType(leftType, left);
                    rightType = checkNonNullType(rightType, right);
                }
                Type resultType = null;
                if (isTypeAssignableToKindEx(leftType, TypeFlags.NumberLike, true /*strict*/) && isTypeAssignableToKindEx(rightType, TypeFlags.NumberLike, true /*strict*/))
                {
                    // Operands of an enum type are treated as having the primitive type Number.
                    // If both operands are of the Number primitive type, the result is of the Number primitive type.
                    resultType = numberType;
                }
                else if (isTypeAssignableToKindEx(leftType, TypeFlags.BigIntLike, true /*strict*/) && isTypeAssignableToKindEx(rightType, TypeFlags.BigIntLike, true /*strict*/))
                {
                    // If both operands are of the BigInt primitive type, the result is of the BigInt primitive type.
                    resultType = bigintType;
                }
                else if (isTypeAssignableToKindEx(leftType, TypeFlags.StringLike, true /*strict*/) || isTypeAssignableToKindEx(rightType, TypeFlags.StringLike, true /*strict*/))
                {
                    // If one or both operands are of the String primitive type, the result is of the String primitive type.
                    resultType = stringType;
                }
                else if (IsTypeAny(leftType) || IsTypeAny(rightType))
                {
                    // Otherwise, the result is of type Any.
                    // NOTE: unknown type here denotes error type. Old compiler treated this case as any type so do we.
                    if (isErrorType(leftType) || isErrorType(rightType))
                    {
                        resultType = errorType;
                    }
                    else
                    {
                        resultType = anyType;
                    }
                }
                // Symbols are not allowed at all in arithmetic expressions
                if (resultType != null && !checkForDisallowedESSymbolOperand(left, right, leftType, rightType, @operator))
                {
                    return resultType;
                }
                if (resultType == null)
                {
                    // Types that have a reasonably good chance of being a valid operand type.
                    // If both types have an awaited type of one of these, we'll assume the user
                    // might be missing an await without doing an exhaustive check that inserting
                    // await(s) will actually be a completely valid binary expression.
                    var closeEnoughKind = TypeFlags.NumberLike | TypeFlags.BigIntLike | TypeFlags.StringLike | TypeFlags.AnyOrUnknown;
                    reportOperatorError(leftType, @operator, rightType, errorNode, (left, right) =>
                        isTypeAssignableToKind(left, closeEnoughKind) && isTypeAssignableToKind(right, closeEnoughKind));
                    return anyType;
                }
                if (@operator == Kind.PlusEqualsToken)
                {
                    checkAssignmentOperator(left, @operator, right, leftType, resultType);
                }
                return resultType;
            }
            case Kind.LessThanToken:
            case Kind.GreaterThanToken:
            case Kind.LessThanEqualsToken:
            case Kind.GreaterThanEqualsToken:
                if (checkForDisallowedESSymbolOperand(left, right, leftType, rightType, @operator))
                {
                    leftType = getBaseTypeOfLiteralTypeForComparison(checkNonNullType(leftType, left));
                    rightType = getBaseTypeOfLiteralTypeForComparison(checkNonNullType(rightType, right));
                    reportOperatorErrorUnless(leftType, @operator, rightType, errorNode, (left, right) =>
                    {
                        if (IsTypeAny(left) || IsTypeAny(right))
                        {
                            return true;
                        }
                        var leftAssignableToNumber = isTypeAssignableTo(left, numberOrBigIntType);
                        var rightAssignableToNumber = isTypeAssignableTo(right, numberOrBigIntType);
                        return leftAssignableToNumber && rightAssignableToNumber || !leftAssignableToNumber && !rightAssignableToNumber && areTypesComparable(left, right);
                    });
                }
                return booleanType;
            case Kind.EqualsEqualsToken:
            case Kind.ExclamationEqualsToken:
            case Kind.EqualsEqualsEqualsToken:
            case Kind.ExclamationEqualsEqualsToken:
                // We suppress errors in CheckMode.TypeOnly (meaning the invocation came from getTypeOfExpression). During
                // control flow analysis it is possible for operands to temporarily have narrower types, and those narrower
                // types may cause the operands to not be comparable. We don't want such errors reported (see #46475).
                if ((checkMode & CheckMode.TypeOnly) == 0)
                {
                    if ((isLiteralExpressionOfObject(left) || isLiteralExpressionOfObject(right)) &&
                        // only report for === and !== in JS, not == or !=
                        (!AstUtil.IsInJSFile(left) || (@operator == Kind.EqualsEqualsEqualsToken || @operator == Kind.ExclamationEqualsEqualsToken)))
                    {
                        var eqType = @operator == Kind.EqualsEqualsToken || @operator == Kind.EqualsEqualsEqualsToken;
                        error(errorNode, Diagnostics.This_condition_will_always_return_0_since_JavaScript_compares_objects_by_reference_not_value, CoreUtil.IfElse(eqType, "false", "true"));
                    }
                    checkNaNEquality(errorNode, @operator, left, right);
                    reportOperatorErrorUnless(leftType, @operator, rightType, errorNode, (left, right) =>
                        isTypeEqualityComparableTo(left, right) || isTypeEqualityComparableTo(right, left));
                }
                return booleanType;
            case Kind.InstanceOfKeyword:
                return checkInstanceOfExpression(left, right, leftType, rightType, checkMode);
            case Kind.InKeyword:
                return checkInExpression(left, right, leftType, rightType);
            case Kind.AmpersandAmpersandToken:
            case Kind.AmpersandAmpersandEqualsToken:
            {
                var resultType = leftType;
                if (hasTypeFacts(leftType, TypeFacts.Truthy))
                {
                    var t = leftType;
                    if (!strictNullChecks)
                    {
                        t = getBaseTypeOfLiteralType(rightType);
                    }
                    resultType = getUnionType([extractDefinitelyFalsyTypes(t), rightType]);
                }
                if (@operator == Kind.AmpersandAmpersandEqualsToken)
                {
                    checkAssignmentOperator(left, @operator, right, leftType, rightType);
                }
                return resultType;
            }
            case Kind.BarBarToken:
            case Kind.BarBarEqualsToken:
            {
                var resultType = leftType;
                if (hasTypeFacts(leftType, TypeFacts.Falsy))
                {
                    resultType = getUnionTypeEx([GetNonNullableType(removeDefinitelyFalsyTypes(leftType)), rightType], UnionReduction.Subtype, null, null);
                }
                if (@operator == Kind.BarBarEqualsToken)
                {
                    checkAssignmentOperator(left, @operator, right, leftType, rightType);
                }
                return resultType;
            }
            case Kind.QuestionQuestionToken:
            case Kind.QuestionQuestionEqualsToken:
            {
                if (@operator == Kind.QuestionQuestionToken)
                {
                    checkNullishCoalesceOperands(left, right);
                }
                var resultType = leftType;
                if (hasTypeFacts(leftType, TypeFacts.EQUndefinedOrNull))
                {
                    resultType = getUnionTypeEx([GetNonNullableType(leftType), rightType], UnionReduction.Subtype, null, null);
                }
                if (@operator == Kind.QuestionQuestionEqualsToken)
                {
                    checkAssignmentOperator(left, @operator, right, leftType, rightType);
                }
                return resultType;
            }
            case Kind.EqualsToken:
                checkAssignmentOperator(left, @operator, right, leftType, rightType);
                return rightType;
            case Kind.CommaToken:
                if (!compilerOptions.AllowUnreachableCode.IsTrue() && isSideEffectFree(left) && !isIndirectCall(left.Parent))
                {
                    var sf = AstUtil.GetSourceFileOfNode(left);
                    var start = ScannerUtil.SkipTrivia(sf.Text(), left.Pos());
                    var isInDiag2657 = CoreUtil.Some(sf.Diagnostics(), d =>
                    {
                        if (d.Code() != Diagnostics.JSX_expressions_must_have_one_parent_element.Code())
                        {
                            return false;
                        }
                        return d.Loc().Contains(start);
                    });
                    if (!isInDiag2657)
                    {
                        error(left, Diagnostics.Left_side_of_comma_operator_is_unused_and_has_no_side_effects);
                    }
                }
                return rightType;
        }
        throw new InvalidOperationException("Unhandled case in checkBinaryLikeExpression");
    }
}

public sealed partial class Checker
{
    internal Type checkDestructuringAssignment(Node node, Type sourceType, CheckMode checkMode, bool rightIsThis)
    {
        Node target;
        if (AstUtil.IsShorthandPropertyAssignment(node))
        {
            var initializer = node.AsShorthandPropertyAssignment().ObjectAssignmentInitializer;
            if (initializer != null)
            {
                // In strict null checking mode, if a default value of a non-undefined type is specified, remove
                // undefined from the final type.
                if (strictNullChecks && !hasTypeFacts(checkExpression(initializer), TypeFacts.IsUndefined))
                {
                    sourceType = getTypeWithFacts(sourceType, TypeFacts.NEUndefined);
                }
                checkBinaryLikeExpression(node.Name(), node.AsShorthandPropertyAssignment().EqualsToken, initializer, checkMode, null);
            }
            target = node.Name();
        }
        else
        {
            target = node;
        }
        if (AstUtil.IsBinaryExpression(target) && target.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken)
        {
            checkBinaryExpression(target, checkMode);
            target = target.AsBinaryExpression().Left;
            // A default value is specified, so remove undefined from the final type.
            if (strictNullChecks)
            {
                sourceType = getTypeWithFacts(sourceType, TypeFacts.NEUndefined);
            }
        }
        if (AstUtil.IsObjectLiteralExpression(target))
        {
            return checkObjectLiteralAssignment(target, sourceType, rightIsThis);
        }
        if (AstUtil.IsArrayLiteralExpression(target))
        {
            return checkArrayLiteralAssignment(target, sourceType, checkMode);
        }
        return checkReferenceAssignment(target, sourceType, checkMode);
    }

    internal Type checkObjectLiteralAssignment(Node node, Type sourceType, bool rightIsThis)
    {
        var properties = node.PropertyList();
        if (strictNullChecks && len(properties.Nodes) == 0)
        {
            return checkNonNullType(sourceType, node);
        }
        for (var i = 0; i < len(properties.Nodes); i++)
        {
            checkObjectLiteralDestructuringPropertyAssignment(node, sourceType, i, properties, rightIsThis);
        }
        return sourceType;
    }

    // Note: If property cannot be a SpreadAssignment, then allProperties does not need to be provided
    internal Type checkObjectLiteralDestructuringPropertyAssignment(Node node, Type objectLiteralType, int propertyIndex, NodeList allProperties, bool rightIsThis)
    {
        var properties = node.Properties();
        var property = properties[propertyIndex];
        if (AstUtil.IsPropertyAssignment(property) || AstUtil.IsShorthandPropertyAssignment(property))
        {
            var name = property.Name();

            if (name != null && AstUtil.IsPrivateIdentifier(name))
            {
                grammarErrorOnNode(name, Diagnostics.Private_identifiers_cannot_be_used_in_destructuring_patterns);
            }

            var exprType = getLiteralTypeFromPropertyName(name);
            if (isTypeUsableAsPropertyName(exprType))
            {
                var text = getPropertyNameFromType(exprType);
                var prop = getPropertyOfType(objectLiteralType, text);
                if (prop != null)
                {
                    markPropertyAsReferenced(prop, property, rightIsThis);
                    checkPropertyAccessibility(property, false /*isSuper*/, true /*writing*/, objectLiteralType, prop);
                }
            }
            var elementType = getIndexedAccessTypeEx(objectLiteralType, exprType, AccessFlags.ExpressionPosition | CoreUtil.IfElse(hasDefaultValue(property), AccessFlags.AllowMissing, AccessFlags.None), name, null);
            var t = getFlowTypeOfDestructuring(property, elementType);
            var expr = property;
            if (AstUtil.IsPropertyAssignment(property))
            {
                expr = property.Initializer();
            }
            return checkDestructuringAssignment(expr, t, CheckMode.Normal, false);
        }
        if (AstUtil.IsSpreadAssignment(property))
        {
            if (propertyIndex < len(properties) - 1)
            {
                error(property, Diagnostics.A_rest_element_must_be_last_in_a_destructuring_pattern);
                return null;
            }
            if (languageVersion < LanguageFeatureMinimumTarget.ObjectSpreadRest)
            {
                checkExternalEmitHelpers(property, ExternalEmitHelpers.Rest);
            }
            List<Node> nonRestNames = null;
            if (allProperties != null)
            {
                foreach (var otherProperty in allProperties.Nodes)
                {
                    if (!AstUtil.IsSpreadAssignment(otherProperty))
                    {
                        (nonRestNames ??= new()).Add(otherProperty.Name());
                    }
                }
            }
            var t = getRestType(objectLiteralType, nonRestNames?.ToArray(), objectLiteralType.symbol);
            checkGrammarForDisallowedTrailingComma(allProperties, Diagnostics.A_rest_parameter_or_binding_pattern_may_not_have_a_trailing_comma);
            return checkDestructuringAssignment(property.Expression(), t, CheckMode.Normal, false);
        }
        error(property, Diagnostics.Property_assignment_expected);
        return null;
    }

    internal Type checkArrayLiteralAssignment(Node node, Type sourceType, CheckMode checkMode)
    {
        var elements = node.Elements();
        // This elementType will be used if the specific property corresponding to this index is not
        // present (aka the tuple element property). This call also checks that the parentType is in
        // fact an iterable or array (depending on target language).
        var possiblyOutOfBoundsType = checkIteratedTypeOrElementType(IterationUse.Destructuring | IterationUse.PossiblyOutOfBounds, sourceType, undefinedType, node) ?? errorType;
        var inBoundsType = CoreUtil.IfElse(compilerOptions.NoUncheckedIndexedAccess == Tristate.TSTrue, null, possiblyOutOfBoundsType);
        for (var i = 0; i < len(elements); i++)
        {
            var t = possiblyOutOfBoundsType;
            if (elements[i].Kind == Kind.SpreadElement)
            {
                if (inBoundsType == null)
                {
                    inBoundsType = checkIteratedTypeOrElementType(IterationUse.Destructuring, sourceType, undefinedType, node) ?? errorType;
                }
                t = inBoundsType;
            }
            checkArrayLiteralDestructuringElementAssignment(node, sourceType, i, t, checkMode);
        }
        return sourceType;
    }

    internal Type checkArrayLiteralDestructuringElementAssignment(Node node, Type sourceType, int elementIndex, Type elementType, CheckMode checkMode)
    {
        var elements = node.ElementList();
        var element = elements.Nodes[elementIndex];
        if (!AstUtil.IsOmittedExpression(element))
        {
            if (!AstUtil.IsSpreadElement(element))
            {
                var indexType = getNumberLiteralType((Number)elementIndex);
                if (isArrayLikeType(sourceType))
                {
                    // We create a synthetic expression so that getIndexedAccessType doesn't get confused
                    // when the element is a SyntaxKind.ElementAccessExpression.
                    var accessFlags = AccessFlags.ExpressionPosition | CoreUtil.IfElse(hasDefaultValue(element), AccessFlags.AllowMissing, AccessFlags.None);
                    var elemType = getIndexedAccessTypeOrUndefined(sourceType, indexType, accessFlags, createSyntheticExpression(element, indexType, false, null), null) ?? errorType;
                    var assignedType = elemType;
                    if (hasDefaultValue(element))
                    {
                        assignedType = getTypeWithFacts(elemType, TypeFacts.NEUndefined);
                    }
                    var t = getFlowTypeOfDestructuring(element, assignedType);
                    return checkDestructuringAssignment(element, t, checkMode, false);
                }
                return checkDestructuringAssignment(element, elementType, checkMode, false);
            }
            if (elementIndex < len(elements.Nodes) - 1)
            {
                error(element, Diagnostics.A_rest_element_must_be_last_in_a_destructuring_pattern);
            }
            else
            {
                var restExpression = element.Expression();
                if (AstUtil.IsBinaryExpression(restExpression) && restExpression.AsBinaryExpression().OperatorToken.Kind == Kind.EqualsToken)
                {
                    error(restExpression.AsBinaryExpression().OperatorToken, Diagnostics.A_rest_element_cannot_have_an_initializer);
                }
                else
                {
                    checkGrammarForDisallowedTrailingComma(elements, Diagnostics.A_rest_parameter_or_binding_pattern_may_not_have_a_trailing_comma);
                    Type t;
                    if (everyType(sourceType, isTupleType))
                    {
                        t = mapType(sourceType, t => sliceTupleType(t, elementIndex, 0));
                    }
                    else
                    {
                        t = createArrayType(elementType);
                    }
                    return checkDestructuringAssignment(restExpression, t, checkMode, false);
                }
            }
        }
        return null;
    }

    internal Type checkReferenceAssignment(Node target, Type sourceType, CheckMode checkMode)
    {
        var targetType = checkExpressionEx(target, checkMode);
        var message = CoreUtil.IfElse(AstUtil.IsSpreadAssignment(target.Parent),
            Diagnostics.The_target_of_an_object_rest_assignment_must_be_a_variable_or_a_property_access,
            Diagnostics.The_left_hand_side_of_an_assignment_expression_must_be_a_variable_or_a_property_access);
        var optionalMessage = CoreUtil.IfElse(AstUtil.IsSpreadAssignment(target.Parent),
            Diagnostics.The_target_of_an_object_rest_assignment_may_not_be_an_optional_property_access,
            Diagnostics.The_left_hand_side_of_an_assignment_expression_may_not_be_an_optional_property_access);
        if (checkReferenceExpression(target, message, optionalMessage))
        {
            checkTypeAssignableToAndOptionallyElaborate(sourceType, targetType, target, target, null, null);
        }
        return sourceType;
    }

    internal void reportOperatorError(Type leftType, Kind @operator, Type rightType, Node errorNode, Func<Type, Type, bool> isRelated)
    {
        var wouldWorkWithAwait = false;
        if (isRelated != null)
        {
            var awaitedLeftType = getAwaitedTypeNoAlias(leftType);
            var awaitedRightType = getAwaitedTypeNoAlias(rightType);
            wouldWorkWithAwait = !(awaitedLeftType == leftType && awaitedRightType == rightType) && awaitedLeftType != null && awaitedRightType != null && isRelated(awaitedLeftType, awaitedRightType);
        }
        var effectiveLeft = leftType;
        var effectiveRight = rightType;
        if (!wouldWorkWithAwait && isRelated != null)
        {
            (effectiveLeft, effectiveRight) = getBaseTypesIfUnrelated(leftType, rightType, isRelated);
        }
        var (leftStr, rightStr) = getTypeNamesForErrorDisplay(effectiveLeft, effectiveRight);
        switch (@operator)
        {
            case Kind.EqualsEqualsEqualsToken:
            case Kind.EqualsEqualsToken:
            case Kind.ExclamationEqualsEqualsToken:
            case Kind.ExclamationEqualsToken:
                errorAndMaybeSuggestAwait(errorNode, wouldWorkWithAwait, Diagnostics.This_comparison_appears_to_be_unintentional_because_the_types_0_and_1_have_no_overlap, leftStr, rightStr);
                break;
            default:
                errorAndMaybeSuggestAwait(errorNode, wouldWorkWithAwait, Diagnostics.Operator_0_cannot_be_applied_to_types_1_and_2, ScannerUtil.TokenToString(@operator), leftStr, rightStr);
                break;
        }
    }

    internal void reportOperatorErrorUnless(Type leftType, Kind @operator, Type rightType, Node errorNode, Func<Type, Type, bool> typesAreCompatible)
    {
        if (!typesAreCompatible(leftType, rightType))
        {
            reportOperatorError(leftType, @operator, rightType, errorNode, typesAreCompatible);
        }
    }

    internal (Type, Type) getBaseTypesIfUnrelated(Type leftType, Type rightType, Func<Type, Type, bool> isRelated)
    {
        var effectiveLeft = leftType;
        var effectiveRight = rightType;
        var leftBase = getBaseTypeOfLiteralType(leftType);
        var rightBase = getBaseTypeOfLiteralType(rightType);
        if (!isRelated(leftBase, rightBase))
        {
            effectiveLeft = leftBase;
            effectiveRight = rightBase;
        }
        return (effectiveLeft, effectiveRight);
    }

    internal void checkAssignmentOperator(Node left, Kind @operator, Node right, Type leftType, Type rightType)
    {
        if (AstUtil.IsAssignmentOperator(@operator))
        {
            // We ignore assignments of undefined to CommonJS exports when there are multiple assignment declarations
            if (AstUtil.IsDeclarationNode(left.Parent) && AstUtil.GetAssignmentDeclarationKind(left.Parent) == JSDeclarationKind.ExportsProperty)
            {
                var symbol = symbolNodeLinks.Get(left).resolvedSymbol;
                if (symbol != null && len(symbol.Declarations()) > 1 && (rightType.flags & TypeFlags.Undefined) != 0)
                {
                    return;
                }
            }
            // getters can be a subtype of setters, so to check for assignability we use the setter's type instead
            if (AstUtil.IsCompoundAssignment(@operator) && AstUtil.IsPropertyAccessExpression(left))
            {
                leftType = checkPropertyAccessExpression(left, CheckMode.Normal, true /*writeOnly*/);
            }
            if (checkReferenceExpression(left, Diagnostics.The_left_hand_side_of_an_assignment_expression_must_be_a_variable_or_a_property_access, Diagnostics.The_left_hand_side_of_an_assignment_expression_may_not_be_an_optional_property_access))
            {
                Message headMessage = null;
                if (exactOptionalPropertyTypes && AstUtil.IsPropertyAccessExpression(left) && maybeTypeOfKind(rightType, TypeFlags.Undefined))
                {
                    var target = getTypeOfPropertyOfType(getTypeOfExpression(left.Expression()), left.Name().Text());
                    if (isExactOptionalPropertyMismatch(rightType, target))
                    {
                        headMessage = Diagnostics.Type_0_is_not_assignable_to_type_1_with_exactOptionalPropertyTypes_Colon_true_Consider_adding_undefined_to_the_type_of_the_target;
                    }
                }
                // to avoid cascading errors check assignability only if 'isReference' check succeeded and no errors were reported
                checkTypeAssignableToAndOptionallyElaborate(rightType, leftType, left, right, headMessage, null);
            }
        }
    }

    internal bool bothAreBigIntLike(Type left, Type right) =>
        isTypeAssignableToKind(left, TypeFlags.BigIntLike) && isTypeAssignableToKind(right, TypeFlags.BigIntLike);

    internal Kind getSuggestedBooleanOperator(Kind @operator)
    {
        switch (@operator)
        {
            case Kind.BarToken:
            case Kind.BarEqualsToken:
                return Kind.BarBarToken;
            case Kind.CaretToken:
            case Kind.CaretEqualsToken:
                return Kind.ExclamationEqualsEqualsToken;
            case Kind.AmpersandToken:
            case Kind.AmpersandEqualsToken:
                return Kind.AmpersandAmpersandToken;
        }
        return Kind.Unknown;
    }

    internal bool checkArithmeticOperandType(Node operand, Type t, Message diagnostic, bool isAwaitValid)
    {
        if (!isTypeAssignableTo(t, numberOrBigIntType))
        {
            Type awaitedType = null;
            if (isAwaitValid)
            {
                awaitedType = getAwaitedTypeOfPromise(t);
            }
            errorAndMaybeSuggestAwait(operand, awaitedType != null && isTypeAssignableTo(awaitedType, numberOrBigIntType), diagnostic);
            return false;
        }
        return true;
    }

    // Return true if there was no error, false if there was an error.
    internal bool checkForDisallowedESSymbolOperand(Node left, Node right, Type leftType, Type rightType, Kind @operator)
    {
        Node offendingSymbolOperand = null;
        if (maybeTypeOfKindConsideringBaseConstraint(leftType, TypeFlags.ESSymbolLike))
        {
            offendingSymbolOperand = left;
        }
        else if (maybeTypeOfKindConsideringBaseConstraint(rightType, TypeFlags.ESSymbolLike))
        {
            offendingSymbolOperand = right;
        }
        if (offendingSymbolOperand != null)
        {
            error(offendingSymbolOperand, Diagnostics.The_0_operator_cannot_be_applied_to_type_symbol, ScannerUtil.TokenToString(@operator));
            return false;
        }
        return true;
    }
}

public sealed partial class Checker
{
    internal void checkNaNEquality(Node errorNode, Kind @operator, Node left, Node right)
    {
        var isLeftNaN = isGlobalNaN(AstUtil.SkipParentheses(left));
        var isRightNaN = isGlobalNaN(AstUtil.SkipParentheses(right));
        if (isLeftNaN || isRightNaN)
        {
            var err = error(errorNode, Diagnostics.This_condition_will_always_return_0, ScannerUtil.TokenToString(CoreUtil.IfElse(@operator == Kind.EqualsEqualsEqualsToken || @operator == Kind.EqualsEqualsToken, Kind.FalseKeyword, Kind.TrueKeyword)));
            if (isLeftNaN && isRightNaN)
            {
                return;
            }
            var operatorString = "";
            if (@operator == Kind.ExclamationEqualsEqualsToken || @operator == Kind.ExclamationEqualsToken)
            {
                operatorString = ScannerUtil.TokenToString(Kind.ExclamationToken);
            }
            var location = left;
            if (isLeftNaN)
            {
                location = right;
            }
            var expression = AstUtil.SkipParentheses(location);
            var entityName = "...";
            if (AstUtil.IsEntityNameExpression(expression))
            {
                entityName = entityNameToString(expression);
            }
            var suggestion = operatorString + "Number.isNaN(" + entityName + ")";
            err.AddRelatedInfo(createDiagnosticForNode(location, Diagnostics.Did_you_mean_0, suggestion));
        }
    }

    internal bool isGlobalNaN(Node expr)
    {
        if (AstUtil.IsIdentifier(expr) && expr.Text() == "NaN")
        {
            var globalNaNSymbol = getGlobalNaNSymbolOrNil();
            return globalNaNSymbol != null && globalNaNSymbol == getResolvedSymbol(expr);
        }
        return false;
    }

    internal bool isTypeEqualityComparableTo(Type source, Type target) =>
        (target.flags & TypeFlags.Nullable) != 0 || isTypeComparableTo(source, target);

    internal Type checkTruthinessOfType(Type t, Node node)
    {
        if ((t.flags & TypeFlags.Void) != 0)
        {
            error(node, Diagnostics.An_expression_of_type_void_cannot_be_tested_for_truthiness);
            return t;
        }
        var semantics = getSyntacticTruthySemantics(node);
        if (semantics != PredicateSemantics.Sometimes)
        {
            error(node, CoreUtil.IfElse(semantics == PredicateSemantics.Always, Diagnostics.This_kind_of_expression_is_always_truthy, Diagnostics.This_kind_of_expression_is_always_falsy));
        }
        return t;
    }

    internal PredicateSemantics getSyntacticTruthySemantics(Node node)
    {
        node = AstUtil.SkipOuterExpressions(node, OuterExpressionKinds.OEKAll);
        switch (node.Kind)
        {
            case Kind.NumericLiteral:
                // Allow `while(0)` or `while(1)`
                if (node.Text() == "0" || node.Text() == "1")
                {
                    return PredicateSemantics.Sometimes;
                }
                return PredicateSemantics.Always;
            case Kind.ArrayLiteralExpression:
            case Kind.ArrowFunction:
            case Kind.BigIntLiteral:
            case Kind.ClassExpression:
            case Kind.FunctionExpression:
            case Kind.JsxElement:
            case Kind.JsxSelfClosingElement:
            case Kind.ObjectLiteralExpression:
            case Kind.RegularExpressionLiteral:
                return PredicateSemantics.Always;
            case Kind.VoidExpression:
            case Kind.NullKeyword:
                return PredicateSemantics.Never;
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.StringLiteral:
                if (node.Text() != "")
                {
                    return PredicateSemantics.Always;
                }
                return PredicateSemantics.Never;
            case Kind.ConditionalExpression:
                return getSyntacticTruthySemantics(node.AsConditionalExpression().WhenTrue) | getSyntacticTruthySemantics(node.AsConditionalExpression().WhenFalse);
            case Kind.Identifier:
                if (getResolvedSymbol(node) == undefinedSymbol)
                {
                    return PredicateSemantics.Never;
                }
                break;
        }
        return PredicateSemantics.Sometimes;
    }

    internal void checkNullishCoalesceOperands(Node left, Node right)
    {
        if (AstUtil.IsBinaryExpression(left.Parent.Parent))
        {
            var grandparentLeft = left.Parent.Parent.AsBinaryExpression().Left;
            var grandparentOperatorToken = left.Parent.Parent.AsBinaryExpression().OperatorToken;
            if (AstUtil.IsBinaryExpression(grandparentLeft) && grandparentOperatorToken.Kind == Kind.BarBarToken)
            {
                grammarErrorOnNode(grandparentLeft, Diagnostics.X_0_and_1_operations_cannot_be_mixed_without_parentheses, ScannerUtil.TokenToString(Kind.QuestionQuestionToken), ScannerUtil.TokenToString(grandparentOperatorToken.Kind));
            }
        }
        else if (AstUtil.IsBinaryExpression(left))
        {
            var operatorToken = left.AsBinaryExpression().OperatorToken;
            if (operatorToken.Kind == Kind.BarBarToken || operatorToken.Kind == Kind.AmpersandAmpersandToken)
            {
                grammarErrorOnNode(left, Diagnostics.X_0_and_1_operations_cannot_be_mixed_without_parentheses, ScannerUtil.TokenToString(operatorToken.Kind), ScannerUtil.TokenToString(Kind.QuestionQuestionToken));
            }
        }
        else if (AstUtil.IsBinaryExpression(right))
        {
            var operatorToken = right.AsBinaryExpression().OperatorToken;
            if (operatorToken.Kind == Kind.AmpersandAmpersandToken)
            {
                grammarErrorOnNode(right, Diagnostics.X_0_and_1_operations_cannot_be_mixed_without_parentheses, ScannerUtil.TokenToString(Kind.QuestionQuestionToken), ScannerUtil.TokenToString(operatorToken.Kind));
            }
        }
        checkNullishCoalesceOperandLeft(left);
    }

    internal void checkNullishCoalesceOperandLeft(Node left)
    {
        var leftTarget = AstUtil.SkipOuterExpressions(left, OuterExpressionKinds.OEKAll);
        var nullishSemantics = getSyntacticNullishnessSemantics(leftTarget);
        if (nullishSemantics != PredicateSemantics.Sometimes)
        {
            if (nullishSemantics == PredicateSemantics.Always)
            {
                error(leftTarget, Diagnostics.This_expression_is_always_nullish);
            }
            else
            {
                error(leftTarget, Diagnostics.Right_operand_of_is_unreachable_because_the_left_operand_is_never_nullish);
            }
        }
    }

    internal PredicateSemantics getSyntacticNullishnessSemantics(Node node)
    {
        node = AstUtil.SkipOuterExpressions(node, OuterExpressionKinds.OEKAll);
        switch (node.Kind)
        {
            case Kind.AwaitExpression:
            case Kind.CallExpression:
            case Kind.TaggedTemplateExpression:
            case Kind.ElementAccessExpression:
            case Kind.MetaProperty:
            case Kind.NewExpression:
            case Kind.PropertyAccessExpression:
            case Kind.YieldExpression:
            case Kind.ThisKeyword:
                return PredicateSemantics.Sometimes;
            case Kind.BinaryExpression:
                // List of operators that can produce null/undefined:
                // || ||= && &&= ?? ??=
                switch (node.AsBinaryExpression().OperatorToken.Kind)
                {
                    case Kind.BarBarToken:
                    case Kind.BarBarEqualsToken:
                    case Kind.AmpersandAmpersandToken:
                    case Kind.AmpersandAmpersandEqualsToken:
                        return PredicateSemantics.Sometimes;
                    // For these operator kinds, the right operand is effectively controlling
                    case Kind.CommaToken:
                    case Kind.EqualsToken:
                        return getSyntacticNullishnessSemantics(node.AsBinaryExpression().Right);
                    // For nullish coalescing: result is the left operand when left is non-null,
                    // or the right operand when left is null/undefined. The nullishness of the
                    // result combines both paths: the left's non-null path contributes Never,
                    // and when left can be null, the right's semantics are also included.
                    case Kind.QuestionQuestionToken:
                    case Kind.QuestionQuestionEqualsToken:
                        var leftSemantics = getSyntacticNullishnessSemantics(node.AsBinaryExpression().Left);
                        // The non-null path (left is non-null): left branch taken, result has Never bit
                        var result = leftSemantics & PredicateSemantics.Never;
                        // The null path (left is null/undefined): right branch taken, result inherits right's semantics
                        if ((leftSemantics & PredicateSemantics.Always) != 0)
                        {
                            result |= getSyntacticNullishnessSemantics(node.AsBinaryExpression().Right);
                        }
                        return result;
                }
                return PredicateSemantics.Never;
            case Kind.ConditionalExpression:
                return getSyntacticNullishnessSemantics(node.AsConditionalExpression().WhenTrue) | getSyntacticNullishnessSemantics(node.AsConditionalExpression().WhenFalse);
            case Kind.NullKeyword:
                return PredicateSemantics.Always;
            case Kind.Identifier:
                if (getResolvedSymbol(node) == undefinedSymbol)
                {
                    return PredicateSemantics.Always;
                }
                return PredicateSemantics.Sometimes;
        }
        return PredicateSemantics.Never;
    }

    /**
     * This is a *shallow* check: An expression is side-effect-free if the
     * evaluation of the expression *itself* cannot produce side effects.
     * For example, x++ / 3 is side-effect free because the / operator
     * does not have side effects.
     * The intent is to "smell test" an expression for correctness in positions where
     * its value is discarded (e.g. the left side of the comma operator).
     */
    internal bool isSideEffectFree(Node node)
    {
        node = AstUtil.SkipParentheses(node);
        switch (node.Kind)
        {
            case Kind.Identifier:
            case Kind.StringLiteral:
            case Kind.RegularExpressionLiteral:
            case Kind.TaggedTemplateExpression:
            case Kind.TemplateExpression:
            case Kind.NoSubstitutionTemplateLiteral:
            case Kind.NumericLiteral:
            case Kind.BigIntLiteral:
            case Kind.TrueKeyword:
            case Kind.FalseKeyword:
            case Kind.NullKeyword:
            case Kind.UndefinedKeyword:
            case Kind.FunctionExpression:
            case Kind.ClassExpression:
            case Kind.ArrowFunction:
            case Kind.ArrayLiteralExpression:
            case Kind.ObjectLiteralExpression:
            case Kind.TypeOfExpression:
            case Kind.NonNullExpression:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxElement:
                return true;
            case Kind.ConditionalExpression:
                return isSideEffectFree(node.AsConditionalExpression().WhenTrue) && isSideEffectFree(node.AsConditionalExpression().WhenFalse);
            case Kind.BinaryExpression:
                if (AstUtil.IsAssignmentOperator(node.AsBinaryExpression().OperatorToken.Kind))
                {
                    return false;
                }
                return isSideEffectFree(node.AsBinaryExpression().Left) && isSideEffectFree(node.AsBinaryExpression().Right);
            case Kind.PrefixUnaryExpression:
                // Unary operators ~, !, +, and - have no side effects.
                // The rest do.
                switch (node.AsPrefixUnaryExpression().Operator)
                {
                    case Kind.ExclamationToken:
                    case Kind.PlusToken:
                    case Kind.MinusToken:
                    case Kind.TildeToken:
                        return true;
                }
                break;
        }
        return false;
    }

    // Return true for "indirect calls", (i.e. `(0, x.f)(...)` or `(0, eval)(...)`), which prevents passing `this`.
    internal bool isIndirectCall(Node node)
    {
        var left = node.AsBinaryExpression().Left;
        var right = node.AsBinaryExpression().Right;
        return AstUtil.IsParenthesizedExpression(node.Parent) && AstUtil.IsNumericLiteral(left) && left.Text() == "0" &&
            (AstUtil.IsCallExpression(node.Parent.Parent) && node.Parent.Parent.Expression() == node.Parent ||
                AstUtil.IsTaggedTemplateExpression(node.Parent.Parent)) && (AstUtil.IsAccessExpression(right) || AstUtil.IsIdentifier(right) && right.Text() == "eval");
    }

    internal Type checkInstanceOfExpression(Node left, Node right, Type leftType, Type rightType, CheckMode checkMode)
    {
        if (leftType == silentNeverType || rightType == silentNeverType)
        {
            return silentNeverType;
        }
        // TypeScript 1.0 spec (April 2014): 4.15.4
        // The instanceof operator requires the left operand to be of type Any, an object type, or a type parameter type,
        // and the right operand to be of type Any, a subtype of the 'Function' interface type, or have a call or construct signature.
        // The result is always of the Boolean primitive type.
        // NOTE: do not raise error if leftType is unknown as related error was already reported
        if (!IsTypeAny(leftType) && allTypesAssignableToKind(leftType, TypeFlags.Primitive))
        {
            error(left, Diagnostics.The_left_hand_side_of_an_instanceof_expression_must_be_of_type_any_an_object_type_or_a_type_parameter);
        }
        var signature = getResolvedSignature(left.Parent, null /*candidatesOutArray*/, checkMode);
        if (signature == resolvingSignature)
        {
            // CheckMode.SkipGenericFunctions is enabled and this is a call to a generic function that
            // returns a function type. We defer checking and return silentNeverType.
            return silentNeverType;
        }
        // If rightType has a `[Symbol.hasInstance]` method that is not `(value: unknown) => boolean`, we
        // must check the expression as if it were a call to `right[Symbol.hasInstance](left)`. The call to
        // `getResolvedSignature`, below, will check that leftType is assignable to the type of the first
        // parameter.
        var returnType = getReturnTypeOfSignature(signature);
        // We also verify that the return type of the `[Symbol.hasInstance]` method is assignable to
        // `boolean`. According to the spec, the runtime will actually perform `ToBoolean` on the result,
        // but this is more type-safe.
        checkTypeAssignableTo(returnType, booleanType, right, Diagnostics.An_object_s_Symbol_hasInstance_method_must_return_a_boolean_value_for_it_to_be_used_on_the_right_hand_side_of_an_instanceof_expression);
        return booleanType;
    }

    internal Type checkInExpression(Node left, Node right, Type leftType, Type rightType)
    {
        if (leftType == silentNeverType || rightType == silentNeverType)
        {
            return silentNeverType;
        }
        if (AstUtil.IsPrivateIdentifier(left))
        {
            if (languageVersion < LanguageFeatureMinimumTarget.PrivateNamesAndClassStaticBlocks ||
                languageVersion < LanguageFeatureMinimumTarget.ClassAndClassElementDecorators ||
                !compilerOptions.GetUseDefineForClassFields())
            {
                checkExternalEmitHelpers(left, ExternalEmitHelpers.ClassPrivateFieldIn);
            }
            // Unlike in 'checkPrivateIdentifierExpression' we now have access to the RHS type
            // which provides us with the opportunity to emit more detailed errors
            if (symbolNodeLinks.Get(left).resolvedSymbol == null && AstUtil.GetContainingClass(left) != null)
            {
                var isUncheckedJS = isUncheckedJSSuggestion(left, rightType.symbol, true /*excludeClasses*/);
                reportNonexistentProperty(left, rightType, isUncheckedJS);
            }
        }
        else
        {
            // The type of the left operand must be assignable to string, number, or symbol.
            checkTypeAssignableTo(checkNonNullType(leftType, left), stringNumberSymbolType, left, null);
        }
        // The type of the right operand must be assignable to 'object'.
        if (checkTypeAssignableTo(checkNonNullType(rightType, right), nonPrimitiveType, right, null))
        {
            // The {} type is assignable to the object type, yet {} might represent a primitive type. Here we
            // detect and error on {} that results from narrowing the unknown type, as well as intersections
            // that include {} (we know that the other types in such intersections are assignable to object
            // since we already checked for that).
            if (hasEmptyObjectIntersection(rightType))
            {
                error(right, Diagnostics.Type_0_may_represent_a_primitive_value_which_is_not_permitted_as_the_right_operand_of_the_in_operator, TypeToString(rightType));
            }
        }
        // The result is always of the Boolean primitive type.
        return booleanType;
    }

    internal bool hasEmptyObjectIntersection(Type t) =>
        someType(t, t => t == unknownEmptyObjectType || (t.flags & TypeFlags.Intersection) != 0 && IsEmptyAnonymousObjectType(getBaseConstraintOrType(t)));
}
