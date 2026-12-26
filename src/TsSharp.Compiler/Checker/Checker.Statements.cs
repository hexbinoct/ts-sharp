// Ported from TypeScript v7.1.2: tsc/internal/checker/checker.go (lines 2474-4603: unreachable code, deferred nodes,
// JSDoc comments, type parameters, parameters, properties, signatures, constructors, accessors, type nodes, functions
// and overloads, statements, class declarations and heritage checks)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Evaluation;
using TsSharp.EventTracing;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal bool checkSourceElementUnreachable(Node node)
    {
        if (!AstUtil.IsPotentiallyExecutableNode(node))
        {
            return false;
        }

        if (reportedUnreachableNodes.Has(node))
        {
            return true;
        }

        if (!isSourceElementUnreachable(node))
        {
            return false;
        }

        reportedUnreachableNodes.Add(node);

        var sourceFile = AstUtil.GetSourceFileOfNode(node);

        var startNode = node;
        var endNode = node;

        var parent = node.Parent;
        if (parent.CanHaveStatements())
        {
            var statements = parent.Statements();
            var offset = statements == null ? -1 : Array.IndexOf(statements, node);
            if (offset >= 0)
            {
                // Scan backwards to find the first unreachable unreported node;
                // this may happen when producing region diagnostics where not all nodes
                // will have been visited.
                // TODO: enable this code once we support region diagnostics again.
                var first = offset;
                // for i := offset - 1; i >= 0; i-- {
                // 	prevNode := statements[i]
                // 	if !ast.IsPotentiallyExecutableNode(prevNode) || c.reportedUnreachableNodes.Has(prevNode) || !c.isSourceElementUnreachable(prevNode) {
                // 		break
                // 	}
                // 	firstUnreachableIndex = i
                // 	c.reportedUnreachableNodes.Add(prevNode)
                // }

                var last = offset;
                for (var i = offset + 1; i < statements.Length; i++)
                {
                    var nextNode = statements[i];
                    if (!AstUtil.IsPotentiallyExecutableNode(nextNode) || !isSourceElementUnreachable(nextNode))
                    {
                        break;
                    }
                    last = i;
                    reportedUnreachableNodes.Add(nextNode);
                }

                startNode = statements[first];
                endNode = statements[last];
            }
        }

        var start = ScannerUtil.GetTokenPosOfNode(startNode, sourceFile, false /*includeJSDoc*/);

        var diagnostic = AstUtil.NewDiagnostic(sourceFile, CoreUtil.NewTextRange(start, endNode.End()), Diagnostics.Unreachable_code_detected);
        addErrorOrSuggestion(compilerOptions.AllowUnreachableCode == Tristate.TSFalse, diagnostic);

        return true;
    }

    internal bool isSourceElementUnreachable(Node node)
    {
        // Precondition: ast.IsPotentiallyExecutableNode is true
        if ((node.Flags & NodeFlags.Unreachable) != 0)
        {
            // The binder has determined that this code is unreachable.
            // Ignore const enums unless preserveConstEnums is set.
            switch (node.Kind)
            {
                case Kind.EnumDeclaration:
                    return !AstUtil.IsEnumConst(node) || compilerOptions.ShouldPreserveConstEnums();
                case Kind.ModuleDeclaration:
                    return AstUtil.IsInstantiatedModule(node, compilerOptions.ShouldPreserveConstEnums());
                default:
                    return true;
            }
        }
        else
        {
            var flowNode = node.FlowNodeData().FlowNode;
            if (flowNode != null)
            {
                // For code the binder doesn't know is unreachable, use control flow / types.
                return !isReachableFlowNode(flowNode);
            }
        }
        return false;
    }

    // Function and class expression bodies are checked after all statements in the enclosing body. This is
    // to ensure constructs like the following are permitted:
    //
    //	const foo = function () {
    //	   const s = foo();
    //	   return "hello";
    //	}
    //
    // Here, performing a full type check of the body of the function expression whilst in the process of
    // determining the type of foo would cause foo to be given type any because of the recursive reference.
    // Delaying the type check of the body ensures foo has been assigned a type.
    internal void checkNodeDeferred(Node node)
    {
        var enclosingFile = AstUtil.GetSourceFileOfNode(node);
        var links = sourceFileLinks.Get(enclosingFile);
        if (!links.typeChecked)
        {
            links.deferredNodes.Add(node);
        }
    }

    internal void checkDeferredNodes(SourceFile context)
    {
        var links = sourceFileLinks.Get(context);
        foreach (var node in links.deferredNodes.Values())
        {
            if (isCanceled())
            {
                break;
            }
            checkDeferredNode(node);
        }
        links.deferredNodes = new OrderedSet<Node>();
    }

    internal void checkDeferredNode(Node node)
    {
        Action pop = null;
        var tr = tracer;
        if (tr != null)
        {
            pop = tr.Push(Phase.Check, "checkDeferredNode", new Dictionary<string, object> { ["kind"] = node.Kind, ["pos"] = CheckerUtil.traceOffset(node, node.Pos()), ["end"] = CheckerUtil.traceOffset(node, node.End()), ["path"] = AstUtil.GetSourceFileOfNode(node).FileName() }, false);
        }
        try
        {
            var saveCurrentNode = currentNode;
            currentNode = node;
            instantiationCount = 0;
            switch (node.Kind)
            {
                case Kind.CallExpression:
                case Kind.NewExpression:
                case Kind.TaggedTemplateExpression:
                case Kind.Decorator:
                case Kind.JsxOpeningElement:
                    // These node kinds are deferred checked when overload resolution fails. To save on work,
                    // we ensure the arguments are checked just once in a deferred way.
                    resolveUntypedCall(node);
                    break;
                case Kind.FunctionExpression:
                case Kind.ArrowFunction:
                case Kind.MethodDeclaration:
                case Kind.MethodSignature:
                    checkFunctionExpressionOrObjectLiteralMethodDeferred(node);
                    break;
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                    checkAccessorDeclaration(node);
                    break;
                case Kind.ClassExpression:
                    checkClassExpressionDeferred(node);
                    break;
                case Kind.TypeParameter:
                    checkTypeParameterDeferred(node);
                    break;
                case Kind.JsxSelfClosingElement:
                    checkJsxSelfClosingElementDeferred(node);
                    break;
                case Kind.JsxElement:
                    checkJsxElementDeferred(node);
                    break;
                case Kind.TypeAssertionExpression:
                case Kind.AsExpression:
                    checkAssertionDeferred(node);
                    break;
                case Kind.VoidExpression:
                    checkExpression(node.Expression());
                    break;
                case Kind.BinaryExpression:
                    if (AstUtil.IsInstanceOfExpression(node))
                    {
                        resolveUntypedCall(node);
                    }
                    break;
                case Kind.ObjectLiteralExpression:
                case Kind.JsxAttributes:
                    checkContextualDeprecations(node);
                    break;
            }
            currentNode = saveCurrentNode;
        }
        finally
        {
            pop?.Invoke();
        }
    }

    internal void checkJSDocComments(Node node)
    {
        var comments = node.Comments();
        if (comments == null)
        {
            return;
        }
        foreach (var comment in comments)
        {
            checkJSDocComment(comment);
        }
    }

    internal void checkJSDocComment(Node node)
    {
        // This performs minimal checking of JSDoc nodes to ensure that @link references to entities are recorded
        // for purposes of checking unused identifiers.
        switch (node.Kind)
        {
            case Kind.JSDocLink:
            case Kind.JSDocLinkCode:
            case Kind.JSDocLinkPlain:
                resolveJSDocMemberName(node.Name());
                break;
        }
    }

    internal Symbol resolveJSDocMemberName(Node name)
    {
        if (name != null && AstUtil.IsEntityName(name))
        {
            var meaning = SymbolFlags.Type | SymbolFlags.Namespace | SymbolFlags.Value;
            var symbol = resolveEntityName(name, meaning, true /*ignoreErrors*/, true /*dontResolveAlias*/, AstUtil.GetHostSignatureFromJSDoc(name));
            if (symbol != null)
            {
                return symbol;
            }
            if (AstUtil.IsQualifiedName(name))
            {
                var leftSymbol = resolveJSDocMemberName(name.AsQualifiedName().Left);
                if (leftSymbol != null)
                {
                    Type t = null;
                    if ((leftSymbol.Flags() & SymbolFlags.Value) != 0)
                    {
                        var proto = getPropertyOfType(getTypeOfSymbol(leftSymbol), "prototype");
                        if (proto != null)
                        {
                            t = getTypeOfSymbol(proto);
                        }
                    }
                    if (t == null)
                    {
                        t = getDeclaredTypeOfSymbol(leftSymbol);
                    }
                    return getPropertyOfType(t, name.AsQualifiedName().Right.Text());
                }
            }
        }
        return null;
    }

    internal void checkJSDocType(Node node)
    {
        checkJSDocTypeIsInJsFile(node);
        node.ForEachChild(checkSourceElement);
    }

    internal void checkJSDocTypeIsInJsFile(Node node)
    {
        if (!AstUtil.IsInJSFile(node))
        {
            if (AstUtil.IsJSDocNonNullableType(node) || AstUtil.IsJSDocNullableType(node))
            {
                var token = CoreUtil.IfElse(AstUtil.IsJSDocNonNullableType(node), "!", "?");
                var postfix = node.Pos() == node.Type().Pos();
                var message = CoreUtil.IfElse(postfix,
                    Diagnostics.X_0_at_the_end_of_a_type_is_not_valid_TypeScript_syntax_Did_you_mean_to_write_1,
                    Diagnostics.X_0_at_the_start_of_a_type_is_not_valid_TypeScript_syntax_Did_you_mean_to_write_1);
                var t = getTypeFromTypeNode(node.Type());
                if (AstUtil.IsJSDocNullableType(node) && t != neverType && t != voidType)
                {
                    t = getNullableType(t, CoreUtil.IfElse(postfix, TypeFlags.Undefined, TypeFlags.Nullable));
                }
                grammarErrorOnNode(node, message, token, TypeToString(t));
            }
            else
            {
                grammarErrorOnNode(node, Diagnostics.JSDoc_types_can_only_be_used_inside_documentation_comments);
            }
        }
    }

    internal void checkTypeParameter(Node node)
    {
        // Grammar Checking
        checkGrammarModifiers(node);
        var expr = node.AsTypeParameterDeclaration().Expression;
        if (expr != null)
        {
            grammarErrorOnFirstToken(expr, Diagnostics.Type_expected);
        }
        var tpNode = node.AsTypeParameterDeclaration();
        checkSourceElement(tpNode.Constraint);
        checkSourceElement(tpNode.DefaultType);
        var typeParameter = getDeclaredTypeOfTypeParameter(getSymbolOfDeclaration(node));
        // Resolve base constraint to reveal circularity errors
        getBaseConstraintOfType(typeParameter);
        if (getResolvedTypeParameterDefault(typeParameter) == circularConstraintType)
        {
            error(tpNode.DefaultType, Diagnostics.Type_parameter_0_has_a_circular_default, TypeToString(typeParameter));
        }
        var constraintType = getConstraintOfTypeParameter(typeParameter);
        var defaultType = getDefaultFromTypeParameter(typeParameter);
        if (constraintType != null && defaultType != null)
        {
            checkTypeAssignableTo(defaultType, getTypeWithThisArgument(instantiateType(constraintType, newSimpleTypeMapper(typeParameter, defaultType)), defaultType, false), tpNode.DefaultType, Diagnostics.Type_0_does_not_satisfy_the_constraint_1);
        }
        checkTypeNameIsReserved(node.Name(), Diagnostics.Type_parameter_name_cannot_be_0);
        checkNodeDeferred(node);
    }

    internal void checkTypeParameterDeferred(Node node)
    {
        if (AstUtil.IsInterfaceDeclaration(node.Parent) || AstUtil.IsClassLike(node.Parent) || AstUtil.IsTypeOrJSTypeAliasDeclaration(node.Parent))
        {
            var typeParameter = getDeclaredTypeOfTypeParameter(getSymbolOfDeclaration(node));
            var modifiers = getTypeParameterModifiers(typeParameter) & (ModifierFlags.In | ModifierFlags.Out);
            if (modifiers != 0)
            {
                var symbol = getSymbolOfDeclaration(node.Parent);
                if (AstUtil.IsTypeOrJSTypeAliasDeclaration(node.Parent) && (getDeclaredTypeOfSymbol(symbol).objectFlags & (ObjectFlags.Anonymous | ObjectFlags.Mapped)) == 0)
                {
                    error(node, Diagnostics.Variance_annotations_are_only_supported_in_type_aliases_for_object_function_constructor_and_mapped_types);
                }
                else if (modifiers == ModifierFlags.In || modifiers == ModifierFlags.Out)
                {
                    Action pop = null;
                    var tr = tracer;
                    if (tr != null)
                    {
                        pop = tr.Push(Phase.CheckTypes, "checkTypeParameterDeferred", new Dictionary<string, object> { ["parent"] = getDeclaredTypeOfSymbol(symbol).id, ["id"] = typeParameter.id }, false);
                    }
                    try
                    {
                        var source = createMarkerType(symbol, typeParameter, CoreUtil.IfElse(modifiers == ModifierFlags.Out, markerSubTypeForCheck, markerSuperTypeForCheck));
                        var target = createMarkerType(symbol, typeParameter, CoreUtil.IfElse(modifiers == ModifierFlags.Out, markerSuperTypeForCheck, markerSubTypeForCheck));
                        var saveVarianceTypeParameter = varianceTypeParameter;
                        varianceTypeParameter = typeParameter;
                        checkTypeAssignableTo(source, target, node, Diagnostics.Type_0_is_not_assignable_to_type_1_as_implied_by_variance_annotation);
                        varianceTypeParameter = saveVarianceTypeParameter;
                    }
                    finally
                    {
                        pop?.Invoke();
                    }
                }
            }
        }
    }

    internal bool shouldCheckErasableSyntax(Node node) =>
        compilerOptions.ErasableSyntaxOnly.IsTrue() && !AstUtil.IsInJSFile(node);

    internal void checkParameter(Node node)
    {
        // Grammar checking
        // It is a SyntaxError if the Identifier "eval" or the Identifier "arguments" occurs as the
        // Identifier in a PropertySetParameterList of a PropertyAssignment that is contained in strict code
        // or if its FunctionBody is strict code(11.1.5).
        checkGrammarModifiers(node);
        checkVariableLikeDeclaration(node);
        var fn = AstUtil.GetContainingFunction(node);
        string paramName = "";
        if (node.Name() != null && AstUtil.IsIdentifier(node.Name()))
        {
            paramName = node.Name().Text();
        }
        if (AstUtil.HasSyntacticModifier(node, ModifierFlags.ParameterPropertyModifier))
        {
            if (shouldCheckErasableSyntax(node))
            {
                error(node, Diagnostics.This_syntax_is_not_allowed_when_erasableSyntaxOnly_is_enabled);
            }
            if (!(AstUtil.IsConstructorDeclaration(fn) && AstUtil.NodeIsPresent(fn.Body())))
            {
                error(node, Diagnostics.A_parameter_property_is_only_allowed_in_a_constructor_implementation);
            }
            if (AstUtil.IsConstructorDeclaration(fn) && paramName == "constructor")
            {
                error(node.Name(), Diagnostics.X_constructor_cannot_be_used_as_a_parameter_property_name);
            }
        }
        if (node.Initializer() == null && isOptionalDeclaration(node) && AstUtil.IsBindingPattern(node.Name()) && fn.Body() != null)
        {
            error(node, Diagnostics.A_binding_pattern_parameter_cannot_be_optional_in_an_implementation_signature);
        }
        if (paramName == "this" || paramName == "new")
        {
            if (Array.IndexOf(fn.Parameters(), node) != 0)
            {
                error(node, Diagnostics.A_0_parameter_must_be_the_first_parameter, paramName);
            }
            if (AstUtil.IsConstructorDeclaration(fn) || AstUtil.IsConstructSignatureDeclaration(fn) || AstUtil.IsConstructorTypeNode(fn))
            {
                error(node, Diagnostics.A_constructor_cannot_have_a_this_parameter);
            }
            if (AstUtil.IsArrowFunction(fn))
            {
                error(node, Diagnostics.An_arrow_function_cannot_have_a_this_parameter);
            }
            if (AstUtil.IsAccessor(fn))
            {
                error(node, Diagnostics.X_get_and_set_accessors_cannot_declare_this_parameters);
            }
        }
        // Only check rest parameter type if it's not a binding pattern. Since binding patterns are
        // not allowed in a rest parameter, we already have an error from checkGrammarParameterList.
        if (hasDotDotDotToken(node) && !AstUtil.IsBindingPattern(node.Name()) && !isTypeAssignableTo(getReducedType(getTypeOfSymbol(node.Symbol())), anyReadonlyArrayType))
        {
            error(node, Diagnostics.A_rest_parameter_must_be_of_an_array_type);
        }
    }

    internal void checkPropertyDeclaration(Node node)
    {
        // Grammar checking
        if (!checkGrammarModifiers(node) && !checkGrammarProperty(node))
        {
            checkGrammarComputedPropertyName(node.Name());
        }
        checkVariableLikeDeclaration(node);
        setNodeLinksForPrivateIdentifierScope(node);
        // property signatures already report "initializer not allowed in ambient context" elsewhere
        if (AstUtil.HasSyntacticModifier(node, ModifierFlags.Abstract) && AstUtil.IsPropertyDeclaration(node))
        {
            if (node.Initializer() != null)
            {
                error(node, Diagnostics.Property_0_cannot_have_an_initializer_because_it_is_marked_abstract, ScannerUtil.DeclarationNameToString(node.Name()));
            }
        }
    }

    internal void checkPropertySignature(Node node)
    {
        if (AstUtil.IsPrivateIdentifier(node.AsPropertySignatureDeclaration().Name()))
        {
            error(node, Diagnostics.Private_identifiers_are_not_allowed_outside_class_bodies);
        }
        checkPropertyDeclaration(node);
    }

    internal void checkSignatureDeclaration(Node node)
    {
        // Grammar checking
        switch (node.Kind)
        {
            case Kind.IndexSignature:
                checkGrammarIndexSignature(node.AsIndexSignatureDeclaration());
                break;
            case Kind.FunctionType:
            case Kind.FunctionDeclaration:
            case Kind.ConstructorType:
            case Kind.CallSignature:
            case Kind.Constructor:
            case Kind.ConstructSignature:
                checkGrammarFunctionLikeDeclaration(node);
                break;
        }
        var functionFlags = AstUtil.GetFunctionFlags(node);
        if ((functionFlags & FunctionFlags.Invalid) == 0)
        {
            // Async generators prior to ES2018 require the __await and __asyncGenerator helpers
            if ((functionFlags & FunctionFlags.AsyncGenerator) == FunctionFlags.AsyncGenerator &&
                languageVersion < LanguageFeatureMinimumTarget.AsyncGenerators)
            {
                checkExternalEmitHelpers(node, ExternalEmitHelpers.AsyncGeneratorIncludes);
            }
            if ((functionFlags & FunctionFlags.AsyncGenerator) == FunctionFlags.Async && languageVersion < LanguageFeatureMinimumTarget.AsyncFunctions)
            {
                checkExternalEmitHelpers(node, ExternalEmitHelpers.Awaiter);
            }
        }
        checkTypeParameters(node.TypeParameters());
        checkUnmatchedJSDocParameters(node);
        checkSourceElements(node.Parameters());
        var returnTypeNode = node.Type();
        if (returnTypeNode != null)
        {
            checkSourceElement(returnTypeNode);
        }
        if (noImplicitAny && returnTypeNode == null)
        {
            switch (node.Kind)
            {
                case Kind.ConstructSignature:
                    error(node, Diagnostics.Construct_signature_which_lacks_return_type_annotation_implicitly_has_an_any_return_type);
                    break;
                case Kind.CallSignature:
                    error(node, Diagnostics.Call_signature_which_lacks_return_type_annotation_implicitly_has_an_any_return_type);
                    break;
                case Kind.IndexSignature:
                    error(node, Diagnostics.Index_signature_which_lacks_type_annotation_implicitly_has_an_any_type);
                    break;
            }
        }
        if (returnTypeNode != null)
        {
            if ((functionFlags & (FunctionFlags.Invalid | FunctionFlags.Generator)) == FunctionFlags.Generator)
            {
                var returnType = getTypeFromTypeNode(returnTypeNode);
                if (returnType == voidType)
                {
                    error(returnTypeNode, Diagnostics.A_generator_cannot_have_a_void_type_annotation);
                }
                else
                {
                    checkGeneratorInstantiationAssignabilityToReturnType(returnType, functionFlags, returnTypeNode);
                }
            }
            else if ((functionFlags & FunctionFlags.AsyncGenerator) == FunctionFlags.Async)
            {
                checkAsyncFunctionReturnType(node, returnTypeNode);
            }
        }
        if (!AstUtil.IsIndexSignatureDeclaration(node))
        {
            registerForUnusedIdentifiersCheck(node);
        }
    }

    // Checks the return type of an async function to ensure it is a compatible
    // Promise implementation.
    //
    // This checks that an async function has a valid Promise-compatible return type.
    // An async function has a valid Promise-compatible return type if the resolved value
    // of the return type has a construct signature that takes in an `initializer` function
    // that in turn supplies a `resolve` function as one of its arguments and results in an
    // object with a callable `then` signature.
    internal void checkAsyncFunctionReturnType(Node node, Node returnTypeNode)
    {
        var returnType = getTypeFromTypeNode(returnTypeNode);
        if (isErrorType(returnType))
        {
            return;
        }
        var globalPromiseType = getGlobalPromiseTypeChecked();
        if (globalPromiseType != emptyGenericType && !isReferenceToType(returnType, globalPromiseType))
        {
            // The promise type was not a valid type reference to the global promise type, so we
            // report an error and return the unknown type.
            error(returnTypeNode, Diagnostics.The_return_type_of_an_async_function_or_method_must_be_the_global_Promise_T_type_Did_you_mean_to_write_Promise_0, TypeToString(CoreUtil.OrElse(getAwaitedTypeNoAlias(returnType), voidType)));
            return;
        }
        checkAwaitedType(returnType, false /*withAlias*/, node, Diagnostics.The_return_type_of_an_async_function_must_either_be_a_valid_promise_or_must_not_contain_a_callable_then_member);
    }

    internal void checkMethodDeclaration(Node node)
    {
        // Grammar checking
        if (!checkGrammarMethod(node))
        {
            checkGrammarComputedPropertyName(node.Name());
            if (AstUtil.IsMethodDeclaration(node) && node.AsMethodDeclaration().AsteriskToken != null && AstUtil.IsIdentifier(node.Name()) && node.Name().Text() == "constructor")
            {
                error(node.Name(), Diagnostics.Class_constructor_may_not_be_a_generator);
            }
        }
        // Grammar checking for modifiers is done inside the function checkGrammarFunctionLikeDeclaration
        checkFunctionOrMethodDeclaration(node);
        // method signatures already report "implementation not allowed in ambient context" elsewhere
        if (AstUtil.HasSyntacticModifier(node, ModifierFlags.Abstract) && AstUtil.IsMethodDeclaration(node) && node.Body() != null)
        {
            error(node, Diagnostics.Method_0_cannot_have_an_implementation_because_it_is_marked_abstract, ScannerUtil.DeclarationNameToString(node.Name()));
        }
        // Private named methods are only allowed in class declarations
        if (AstUtil.IsPrivateIdentifier(node.Name()) && AstUtil.GetContainingClass(node) == null)
        {
            error(node, Diagnostics.Private_identifiers_are_not_allowed_outside_class_bodies);
        }
        setNodeLinksForPrivateIdentifierScope(node);
    }

    internal void checkClassStaticBlockDeclaration(Node node)
    {
        // Grammar checking
        checkGrammarModifiers(node);
        node.ForEachChild(checkSourceElement);
        if (node.Locals().Len() != 0)
        {
            registerForUnusedIdentifiersCheck(node);
        }
    }

    internal void checkConstructorDeclaration(Node node)
    {
        // Grammar check on signature of constructor and modifier of the constructor is done in checkSignatureDeclaration function.
        checkSignatureDeclaration(node);
        // Grammar check for checking only related to constructorDeclaration
        var ctor = node.AsConstructorDeclaration();
        if (!checkGrammarConstructorTypeParameters(ctor))
        {
            checkGrammarConstructorTypeAnnotation(ctor);
        }
        checkSourceElement(node.Body());
        var symbol = getSymbolOfDeclaration(node);
        checkFunctionOrConstructorSymbol(symbol);
        // exit early in the case of signature - super checks are not relevant to them
        if (AstUtil.NodeIsMissing(node.Body()))
        {
            return;
        }
        // TS 1.0 spec (April 2014): 8.3.2
        // Constructors of classes with no extends clause may not contain super calls, whereas
        // constructors of derived classes must contain at least one super call somewhere in their function body.
        var containingClassDecl = node.Parent;
        if (AstUtil.GetClassExtendsHeritageElement(containingClassDecl) == null)
        {
            return;
        }
        var classExtendsNull = classDeclarationExtendsNull(containingClassDecl);
        var superCall = findFirstSuperCall(node.Body());
        if (superCall != null)
        {
            if (classExtendsNull)
            {
                error(superCall, Diagnostics.A_constructor_cannot_contain_a_super_call_when_its_class_extends_null);
            }
            // A super call must be root-level in a constructor if both of the following are true:
            // - The containing class is a derived class.
            // - The constructor declares parameter properties
            //   or the containing class declares instance member variables with initializers.
            var superCallShouldBeRootLevel = !emitStandardClassFields &&
                (CoreUtil.Some(node.Parent.Members(), isInstancePropertyWithInitializerOrPrivateIdentifierProperty) ||
                    CoreUtil.Some(node.Parameters(), p => AstUtil.HasSyntacticModifier(p, ModifierFlags.ParameterPropertyModifier)));
            if (superCallShouldBeRootLevel)
            {
                // Until we have better flow analysis, it is an error to place the super call within any kind of block or conditional
                // See GH #8277
                if (!superCallIsRootLevelInConstructor(superCall, node.Body()))
                {
                    error(superCall, Diagnostics.A_super_call_must_be_a_root_level_statement_within_a_constructor_of_a_derived_class_that_contains_initialized_properties_parameter_properties_or_private_identifiers);
                }
                else
                {
                    Node superCallStatement = null;
                    foreach (var statement in node.Body().Statements() ?? [])
                    {
                        if (AstUtil.IsExpressionStatement(statement) && isSuperCall(AstUtil.SkipOuterExpressions(statement.Expression(), OuterExpressionKinds.OEKAll)))
                        {
                            superCallStatement = statement;
                            break;
                        }
                        if (nodeImmediatelyReferencesSuperOrThis(statement))
                        {
                            break;
                        }
                    }
                    // Until we have better flow analysis, it is an error to place the super call within any kind of block or conditional
                    // See GH #8277
                    if (superCallStatement == null)
                    {
                        error(node, Diagnostics.A_super_call_must_be_the_first_statement_in_the_constructor_to_refer_to_super_or_this_when_a_derived_class_contains_initialized_properties_parameter_properties_or_private_identifiers);
                    }
                }
            }
        }
        else if (!classExtendsNull)
        {
            error(node, Diagnostics.Constructors_for_derived_classes_must_contain_a_super_call);
        }
    }

    internal Node findFirstSuperCall(Node node)
    {
        Node superCall = null;
        bool visit(Node node)
        {
            if (isSuperCall(node))
            {
                superCall = node;
                return true;
            }
            else if (AstUtil.IsFunctionLike(node))
            {
                return false;
            }
            return node.ForEachChild(visit);
        }
        visit(node);
        return superCall;
    }

    internal void checkAccessorDeclaration(Node node)
    {
        // Grammar checking accessors
        if (!checkGrammarFunctionLikeDeclaration(node) && !checkGrammarAccessor(node))
        {
            checkGrammarComputedPropertyName(node.Name());
        }
        var name = node.Name();
        if (AstUtil.IsIdentifier(name) && name.Text() == "constructor" && AstUtil.IsClassLike(node.Parent))
        {
            error(node.Name(), Diagnostics.Class_constructor_may_not_be_an_accessor);
        }
        checkDecorators(node);
        checkSignatureDeclaration(node);
        if (AstUtil.IsGetAccessorDeclaration(node))
        {
            if ((node.Flags & NodeFlags.Ambient) == 0 && AstUtil.NodeIsPresent(node.Body()) && (node.Flags & NodeFlags.HasImplicitReturn) != 0)
            {
                if ((node.Flags & NodeFlags.HasExplicitReturn) == 0)
                {
                    error(name, Diagnostics.A_get_accessor_must_return_a_value);
                }
            }
        }
        // Do not use hasDynamicName here, because that returns false for well known symbols.
        // We want to perform checkComputedPropertyName for all computed properties, including
        // well known symbols.
        if (AstUtil.IsComputedPropertyName(name))
        {
            checkComputedPropertyName(name);
        }
        if (hasBindableName(node))
        {
            // TypeScript 1.0 spec (April 2014): 8.4.3
            // Accessors for the same member name must specify the same accessibility.
            var symbol = getSymbolOfDeclaration(node);
            var getter = AstUtil.GetDeclarationOfKind(symbol, Kind.GetAccessor);
            var setter = AstUtil.GetDeclarationOfKind(symbol, Kind.SetAccessor);
            if (getter != null && setter != null && (nodeLinks.Get(getter).flags & NodeCheckFlags.TypeChecked) == 0)
            {
                nodeLinks.Get(getter).flags |= NodeCheckFlags.TypeChecked;
                var getterFlags = getter.ModifierFlags();
                var setterFlags = setter.ModifierFlags();
                if ((getterFlags & ModifierFlags.Abstract) != (setterFlags & ModifierFlags.Abstract))
                {
                    error(getter.Name(), Diagnostics.Accessors_must_both_be_abstract_or_non_abstract);
                    error(setter.Name(), Diagnostics.Accessors_must_both_be_abstract_or_non_abstract);
                }
                if (((getterFlags & ModifierFlags.Protected) != 0 && (setterFlags & (ModifierFlags.Protected | ModifierFlags.Private)) == 0) || ((getterFlags & ModifierFlags.Private) != 0 && (setterFlags & ModifierFlags.Private) == 0))
                {
                    error(getter.Name(), Diagnostics.A_get_accessor_must_be_at_least_as_accessible_as_the_setter);
                    error(setter.Name(), Diagnostics.A_get_accessor_must_be_at_least_as_accessible_as_the_setter);
                }
            }
        }
        var returnType = getTypeOfAccessors(getSymbolOfDeclaration(node));
        if (node.Kind == Kind.GetAccessor)
        {
            checkAllCodePathsInNonVoidFunctionReturnOrThrow(node, returnType);
        }
        checkSourceElement(node.Body());
        setNodeLinksForPrivateIdentifierScope(node);
    }

    internal void checkTypeReferenceNode(Node node)
    {
        checkGrammarTypeArguments(node, node.TypeArgumentList());
        if (AstUtil.IsTypeReferenceNode(node) && (node.Flags & NodeFlags.JSDoc) == 0)
        {
            var data = node.AsTypeReferenceNode();
            if (data.TypeArguments != null && data.TypeName.End() != data.TypeArguments.Pos())
            {
                // If there was a token between the type name and the type arguments, check if it was a DotToken
                var sourceFile = AstUtil.GetSourceFileOfNode(node);
                if (ScannerUtil.ScanTokenAtPosition(sourceFile, data.TypeName.End()) == Kind.DotToken)
                {
                    grammarErrorAtPos(node, ScannerUtil.SkipTrivia(sourceFile.Text(), data.TypeName.End()), 1, Diagnostics.JSDoc_types_can_only_be_used_inside_documentation_comments);
                }
            }
        }
        checkSourceElements(node.TypeArguments());
        if (!(isConstTypeReference(node) && AstUtil.IsAssertionExpression(node.Parent)))
        {
            checkTypeReferenceOrImport(node);
        }
    }

    internal void checkTypeReferenceOrImport(Node node)
    {
        var t = getTypeFromTypeNode(node);
        if (!isErrorType(t))
        {
            if (len(node.TypeArguments()) != 0)
            {
                var typeParameters = getTypeParametersForTypeReferenceOrImport(node);
                if (len(typeParameters) != 0)
                {
                    checkTypeArgumentConstraints(node, typeParameters);
                }
            }
            var symbol = getResolvedSymbolOrNil(node);
            if (symbol != null)
            {
                if (CoreUtil.Some(symbol.Declarations(), this, static (c, d) => AstUtil.IsTypeDeclaration(d) && c.IsDeprecatedDeclaration(d)))
                {
                    addDeprecatedSuggestion(getDeprecatedSuggestionNode(node), symbol.Declarations(), symbol.Name());
                }
            }
        }
    }

    internal bool checkTypeArgumentConstraints(Node node, Type[] typeParameters)
    {
        Type[] typeArguments = null;
        TypeMapper mapper = null;
        var result = true;
        for (var i = 0; i < len(typeParameters); i++)
        {
            var typeParameter = typeParameters[i];
            var constraint = getConstraintOfTypeParameter(typeParameter);
            if (constraint != null)
            {
                if (typeArguments == null)
                {
                    typeArguments = getEffectiveTypeArguments(node, typeParameters);
                    mapper = newTypeMapper(typeParameters, typeArguments);
                }
                result = result && checkTypeAssignableTo(typeArguments[i], instantiateType(constraint, mapper), CoreUtil.ElementOrNil<Node>(node.TypeArguments(), i), Diagnostics.Type_0_does_not_satisfy_the_constraint_1);
            }
        }
        return result;
    }

    internal Node getDeprecatedSuggestionNode(Node node)
    {
        node = AstUtil.SkipParentheses(node);
        switch (node.Kind)
        {
            case Kind.CallExpression:
            case Kind.Decorator:
            case Kind.NewExpression:
                return getDeprecatedSuggestionNode(node.Expression());
            case Kind.TaggedTemplateExpression:
                return getDeprecatedSuggestionNode(node.AsTaggedTemplateExpression().Tag);
            case Kind.JsxOpeningElement:
            case Kind.JsxSelfClosingElement:
                return getDeprecatedSuggestionNode(node.TagName());
            case Kind.ElementAccessExpression:
                return node.AsElementAccessExpression().ArgumentExpression;
            case Kind.PropertyAccessExpression:
                return node.Name();
            case Kind.TypeReference:
                var typeName = node.AsTypeReferenceNode().TypeName;
                if (AstUtil.IsQualifiedName(typeName))
                {
                    return typeName.AsQualifiedName().Right;
                }
                break;
        }
        return node;
    }

    internal void checkTypePredicate(Node node)
    {
        // Always check the predicate's type so nested type errors are reported even when the
        // predicate is in an invalid position, keeping diagnostics stable.
        checkSourceElement(node.Type());
        var parent = getTypePredicateParent(node);
        if (parent == null)
        {
            // The parent must not be valid.
            error(node, Diagnostics.A_type_predicate_is_only_allowed_in_return_type_position_for_functions_and_methods);
            return;
        }
        var signature = getSignatureFromDeclaration(parent);
        var typePredicate = getTypePredicateOfSignature(signature);
        if (typePredicate == null)
        {
            return;
        }
        var parameterName = node.AsTypePredicateNode().ParameterName;
        if (typePredicate.kind != TypePredicateKind.This && typePredicate.kind != TypePredicateKind.AssertsThis)
        {
            if (typePredicate.parameterIndex >= 0)
            {
                if (signatureHasRestParameter(signature) && (int)typePredicate.parameterIndex == len(signature.parameters) - 1)
                {
                    error(parameterName, Diagnostics.A_type_predicate_cannot_reference_a_rest_parameter);
                }
                else
                {
                    if (typePredicate.t != null)
                    {
                        var diags = new List<Diagnostic>();
                        if (!checkTypeAssignableToEx(typePredicate.t, getTypeOfSymbol(signature.parameters[typePredicate.parameterIndex]), node.Type(), null /*headMessage*/, diags))
                        {
                            addDiagnostic(AstUtil.NewDiagnosticChain(diags[0], Diagnostics.A_type_predicate_s_type_must_be_assignable_to_its_parameter_s_type));
                        }
                    }
                }
            }
            else if (parameterName != null)
            {
                var hasReportedError = false;
                foreach (var param in parent.Parameters() ?? [])
                {
                    var name = param.Name();
                    if (AstUtil.IsBindingPattern(name) && checkIfTypePredicateVariableIsDeclaredInBindingPattern(name, parameterName, typePredicate.parameterName))
                    {
                        hasReportedError = true;
                        break;
                    }
                }
                if (!hasReportedError)
                {
                    error(parameterName, Diagnostics.Cannot_find_parameter_0, typePredicate.parameterName);
                }
            }
        }
    }

    internal Node getTypePredicateParent(Node node)
    {
        var parent = node.Parent;
        switch (parent.Kind)
        {
            case Kind.ArrowFunction:
            case Kind.CallSignature:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.FunctionType:
            case Kind.MethodDeclaration:
            case Kind.MethodSignature:
                if (node == parent.Type())
                {
                    return parent;
                }
                break;
        }
        return null;
    }

    internal bool checkIfTypePredicateVariableIsDeclaredInBindingPattern(Node pattern, Node predicateVariableNode, string predicateVariableName)
    {
        foreach (var element in pattern.Elements() ?? [])
        {
            var name = element.Name();
            if (name == null)
            {
                continue;
            }
            if (AstUtil.IsIdentifier(name) && name.Text() == predicateVariableName)
            {
                error(predicateVariableNode, Diagnostics.A_type_predicate_cannot_reference_element_0_in_a_binding_pattern, predicateVariableName);
                return true;
            }
            if (AstUtil.IsArrayBindingPattern(name) || AstUtil.IsObjectBindingPattern(name))
            {
                if (checkIfTypePredicateVariableIsDeclaredInBindingPattern(name, predicateVariableNode, predicateVariableName))
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal void checkTypeQuery(Node node)
    {
        getTypeFromTypeQueryNode(node);
    }

    internal void checkTypeLiteral(Node node)
    {
        checkSourceElements(node.Members());
        var t = getTypeFromTypeLiteralOrFunctionOrConstructorTypeNode(node);
        checkIndexConstraints(t, t.symbol, false /*isStaticIndex*/);
        checkTypeForDuplicateIndexSignatures(node);
        checkObjectTypeForDuplicateDeclarations(node, false /*checkPrivateNames*/);
    }

    internal void checkObjectTypeForDuplicateDeclarations(Node node, bool checkPrivateNames)
    {
        Dictionary<string, int> instanceNames = null;
        Dictionary<string, int> staticNames = null;
        Dictionary<string, int> privateNames = null;
        var nodeInAmbientContext = (node.Flags & NodeFlags.Ambient) != 0;
        void checkPropertyOrAccessor(Symbol symbol, int kind, bool isStatic)
        {
            if (len(symbol.Declarations()) > 1)
            {
                Dictionary<string, int> names;
                if (isStatic)
                {
                    staticNames ??= new();
                    names = staticNames;
                }
                else
                {
                    instanceNames ??= new();
                    names = instanceNames;
                }
                names.TryGetValue(symbol.Name(), out var state);
                if (state == 0)
                {
                    // On first occurrence just record the kind
                    names[symbol.Name()] = kind;
                }
                else if (state == 1 || state == 2 && kind != 2)
                {
                    // Error on second property or combination of property and accessor
                    reportDuplicateMemberErrors(node, symbol.Name(), true, isStatic, Diagnostics.Duplicate_identifier_0);
                    // Record that errors have been reported
                    names[symbol.Name()] = 3;
                }
            }
        }
        foreach (var member in node.Members() ?? [])
        {
            if (AstUtil.IsConstructorDeclaration(member))
            {
                foreach (var param in member.Parameters() ?? [])
                {
                    if (AstUtil.IsParameterPropertyDeclaration(param, member) && !AstUtil.IsBindingPattern(param.Name()))
                    {
                        checkPropertyOrAccessor(getSymbolOfDeclaration(param), 1, false /*isStatic*/);
                    }
                }
            }
            else
            {
                var symbol = getSymbolOfDeclaration(member);
                var isStatic = AstUtil.HasStaticModifier(member);
                // In non-ambient contexts, check that static members are not named 'prototype'.
                if (!nodeInAmbientContext && isStatic && symbol != null && symbol.Name() == "prototype")
                {
                    error(member.Name(), Diagnostics.Static_property_0_conflicts_with_built_in_property_Function_0_of_constructor_function_1, symbol.Name(), symbolToString(getSymbolOfDeclaration(node)));
                }
                // Check that this object type declaration doesn't contain multiple declarations of the same property,
                // or accessor and property declarations with the same name.
                if (AstUtil.IsPropertyDeclaration(member) && !AstUtil.HasAccessorModifier(member) || AstUtil.IsPropertySignatureDeclaration(member))
                {
                    checkPropertyOrAccessor(symbol, 1, isStatic);
                }
                else if (AstUtil.IsAccessor(member) || AstUtil.IsPropertyDeclaration(member) && AstUtil.HasAccessorModifier(member))
                {
                    checkPropertyOrAccessor(symbol, 2, isStatic);
                }
                // Check that each private identifier is used only for instance members or only for static members. It is an
                // error for an instance and a static member to have the same private identifier.
                if (checkPrivateNames && member.Name() != null && AstUtil.IsPrivateIdentifier(member.Name()))
                {
                    var flags = 0;
                    privateNames?.TryGetValue(symbol.Name(), out flags);
                    if (flags != 3)
                    {
                        flags |= CoreUtil.IfElse(AstUtil.IsStatic(member), 2, 1);
                        privateNames ??= new();
                        privateNames[symbol.Name()] = flags;
                        if (flags == 3)
                        {
                            reportDuplicateMemberErrors(node, symbol.Name(), false, false, Diagnostics.Duplicate_identifier_0_Static_and_instance_elements_cannot_share_the_same_private_name);
                        }
                    }
                }
            }
        }
    }

    internal void reportDuplicateMemberErrors(Node node, string name, bool checkStatic, bool isStatic, Message message)
    {
        foreach (var member in node.Members() ?? [])
        {
            if (AstUtil.IsConstructorDeclaration(member))
            {
                foreach (var param in member.Parameters() ?? [])
                {
                    if (AstUtil.IsParameterPropertyDeclaration(param, member) && !AstUtil.IsBindingPattern(param.Name()))
                    {
                        var symbol = getSymbolOfDeclaration(param);
                        if (symbol.Name() == name)
                        {
                            error(param.Name(), message, symbolToString(symbol));
                        }
                    }
                }
            }
            else
            {
                var symbol = getSymbolOfDeclaration(member);
                if (symbol != null && symbol.Name() == name && (!checkStatic || isStatic == AstUtil.IsStatic(member)))
                {
                    error(member.Name(), message, symbolToString(symbol));
                }
            }
        }
    }

    internal void checkArrayType(Node node)
    {
        checkSourceElement(node.AsArrayTypeNode().ElementType);
    }

    internal void checkTupleType(Node node)
    {
        var seenOptionalElement = false;
        var seenRestElement = false;
        var elements = node.Elements();
        foreach (var e in elements ?? [])
        {
            var flags = getTupleElementFlags(e);
            if ((flags & ElementFlags.Variadic) != 0)
            {
                var t = getTypeFromTypeNode(e.Type());
                if (!isArrayLikeType(t))
                {
                    error(e, Diagnostics.A_rest_element_type_must_be_an_array_type);
                    break;
                }
                if (isArrayType(t) || isTupleType(t) && (t.TargetTupleType().combinedFlags & ElementFlags.Rest) != 0)
                {
                    flags |= ElementFlags.Rest;
                }
            }
            if ((flags & ElementFlags.Rest) != 0)
            {
                if (seenRestElement)
                {
                    grammarErrorOnNode(e, Diagnostics.A_rest_element_cannot_follow_another_rest_element);
                    break;
                }
                seenRestElement = true;
            }
            else if ((flags & ElementFlags.Optional) != 0)
            {
                if (seenRestElement)
                {
                    grammarErrorOnNode(e, Diagnostics.An_optional_element_cannot_follow_a_rest_element);
                    break;
                }
                seenOptionalElement = true;
            }
            else if ((flags & ElementFlags.Required) != 0 && seenOptionalElement)
            {
                grammarErrorOnNode(e, Diagnostics.A_required_element_cannot_follow_an_optional_element);
                break;
            }
        }
        checkSourceElements(elements);
        getTypeFromTypeNode(node);
    }

    internal void checkUnionOrIntersectionType(Node node)
    {
        node.ForEachChild(checkSourceElement);
        getTypeFromTypeNode(node);
    }

    internal void checkThisType(Node node)
    {
        getTypeFromThisTypeNode(node);
    }

    internal void checkTypeOperator(Node node)
    {
        checkGrammarTypeOperatorNode(node.AsTypeOperatorNode());
        checkSourceElement(node.Type());
    }

    internal void checkConditionalType(Node node)
    {
        node.ForEachChild(checkSourceElement);
    }

    internal void checkInferType(Node node)
    {
        if (AstUtil.FindAncestor(node, n => n.Parent != null && n.Parent.Kind == Kind.ConditionalType && n.Parent.AsConditionalTypeNode().ExtendsType == n) == null)
        {
            grammarErrorOnNode(node, Diagnostics.X_infer_declarations_are_only_permitted_in_the_extends_clause_of_a_conditional_type);
        }
        var typeParameterDeclarationNode = node.AsInferTypeNode().TypeParameter;
        checkSourceElement(typeParameterDeclarationNode);
        var symbol = getSymbolOfDeclaration(typeParameterDeclarationNode);
        if (len(symbol.Declarations()) > 1)
        {
            ref var links = ref declaredTypeLinks.Get(symbol);
            if (!links.typeParametersChecked)
            {
                links.typeParametersChecked = true;
                var typeParameter = getDeclaredTypeOfTypeParameter(symbol);
                var declarations = getDeclarationsOfKind(symbol, Kind.TypeParameter);
                if (!areTypeParametersIdentical(declarations, [typeParameter], decl => [decl]))
                {
                    // Report an error on every conflicting declaration.
                    var name = symbolToString(symbol);
                    foreach (var declaration in declarations ?? [])
                    {
                        error(declaration.Name(), Diagnostics.All_declarations_of_0_must_have_identical_constraints, name);
                    }
                }
            }
        }
        registerForUnusedIdentifiersCheck(node);
    }

    internal void checkTemplateLiteralType(Node node)
    {
        foreach (var span in node.AsTemplateLiteralTypeNode().TemplateSpans.Nodes ?? [])
        {
            checkSourceElement(span.Type());
            var t = getTypeFromTypeNode(span.Type());
            checkTypeAssignableTo(t, templateConstraintType, span.Type(), null);
        }
        getTypeFromTypeNode(node);
    }

    internal void checkImportType(Node node)
    {
        checkSourceElement(node.AsImportTypeNode().Argument);
        var attributes = node.AsImportTypeNode().Attributes;
        if (attributes != null)
        {
            var importAttributes = attributes.AsImportAttributes();
            checkGrammarImportAttributeValues(importAttributes);
            getResolutionModeOverride(importAttributes, true /*reportErrors*/);
        }
        checkTypeReferenceOrImport(node);
        checkImportAttributes(node);
    }

    internal ModuleKind getResolutionModeOverride(ImportAttributes node, bool reportErrors)
    {
        GrammarErrorOnNode grammarErrorOnNode = null;
        if (reportErrors)
        {
            grammarErrorOnNode = this.grammarErrorOnNode;
        }
        var (mode, _) = node.GetResolutionModeOverride(grammarErrorOnNode);
        return mode;
    }

    internal void checkNamedTupleMember(Node node)
    {
        var tupleMember = node.AsNamedTupleMember();
        if (tupleMember.DotDotDotToken != null && tupleMember.QuestionToken != null)
        {
            grammarErrorOnNode(node, Diagnostics.A_tuple_member_cannot_be_both_optional_and_rest);
        }
        if (tupleMember.Type.Kind == Kind.OptionalType)
        {
            grammarErrorOnNode(tupleMember.Type, Diagnostics.A_labeled_tuple_element_is_declared_as_optional_with_a_question_mark_after_the_name_and_before_the_colon_rather_than_after_the_type);
        }
        if (tupleMember.Type.Kind == Kind.RestType)
        {
            grammarErrorOnNode(tupleMember.Type, Diagnostics.A_labeled_tuple_element_is_declared_as_rest_with_a_before_the_name_rather_than_before_the_type);
        }
        checkSourceElement(node.Type());
        getTypeFromTypeNode(node);
    }

    internal void checkIndexedAccessType(Node node)
    {
        node.ForEachChild(checkSourceElement);
        checkIndexedAccessIndexType(getTypeFromIndexedAccessTypeNode(node), node);
    }

    internal void checkMappedType(Node node)
    {
        var mappedTypeNode = node.AsMappedTypeNode();
        checkGrammarMappedType(mappedTypeNode);
        checkSourceElement(mappedTypeNode.TypeParameter);
        checkSourceElement(mappedTypeNode.NameType);
        checkSourceElement(mappedTypeNode.Type);
        if (mappedTypeNode.Type == null)
        {
            reportImplicitAny(node, anyType, WideningKind.Normal);
        }
        var t = getTypeFromMappedTypeNode(node);
        var nameType = getNameTypeFromMappedType(t);
        if (nameType != null)
        {
            checkTypeAssignableTo(nameType, stringNumberSymbolType, mappedTypeNode.NameType, null);
        }
        else
        {
            var constraintType = getConstraintTypeFromMappedType(t);
            checkTypeAssignableTo(constraintType, stringNumberSymbolType, mappedTypeNode.TypeParameter.AsTypeParameterDeclaration().Constraint, null);
        }
    }

    internal void checkFunctionDeclaration(Node node)
    {
        checkFunctionOrMethodDeclaration(node);
        checkGrammarForGenerator(node);
        checkCollisionsForDeclarationName(node, node.Name());
    }

    internal void checkFunctionOrMethodDeclaration(Node node)
    {
        checkDecorators(node);
        checkSignatureDeclaration(node);
        var functionFlags = AstUtil.GetFunctionFlags(node);
        // Do not use hasDynamicName here, because that returns false for well known symbols.
        // We want to perform checkComputedPropertyName for all computed properties, including
        // well known symbols.
        if (node.Name() != null && AstUtil.IsComputedPropertyName(node.Name()))
        {
            // This check will account for methods in class/interface declarations,
            // as well as accessors in classes/object literals
            checkComputedPropertyName(node.Name());
        }
        if (hasBindableName(node))
        {
            // first we want to check the local symbol that contain this declaration
            // - if node.localSymbol !== undefined - this is current declaration is exported and localSymbol points to the local symbol
            // - if node.localSymbol === undefined - this node is non-exported so we can just pick the result of getSymbolOfNode
            var symbol = getSymbolOfDeclaration(node);
            var localSymbol = CoreUtil.OrElse(node.LocalSymbol(), symbol);
            // Since the javascript won't do semantic analysis like typescript, ignore javascript function
            // declarations so that redeclaring a function in a JS file is not reported as a duplicate.
            if ((node.Flags & NodeFlags.JavaScriptFile) == 0)
            {
                checkFunctionOrConstructorSymbol(localSymbol);
            }
            if (symbol.Parent() != null)
            {
                // run check on export symbol to check that modifiers agree across all exported declarations
                checkFunctionOrConstructorSymbol(symbol);
            }
        }
        var body = node.Body();
        checkSourceElement(body);
        checkAllCodePathsInNonVoidFunctionReturnOrThrow(node, getReturnTypeFromAnnotation(node));
        if (node.FunctionLikeData().FullSignature != null)
        {
            checkSourceElement(node.FunctionLikeData().FullSignature);
            if (getContextualCallSignature(getTypeFromTypeNode(node.FunctionLikeData().FullSignature), node) == null)
            {
                error(node.FunctionLikeData().FullSignature, Diagnostics.A_JSDoc_type_tag_on_a_function_must_have_a_signature_with_the_correct_number_of_arguments);
            }
        }
        if (node.Type() == null)
        {
            // Report an implicit any error if there is no body, no explicit return type, and node is not a private method
            // in an ambient context
            if (AstUtil.NodeIsMissing(body) && !isPrivateWithinAmbient(node))
            {
                reportImplicitAny(node, anyType, WideningKind.Normal);
            }
            if ((functionFlags & FunctionFlags.Generator) != 0 && AstUtil.NodeIsPresent(body))
            {
                // A generator with a body and no type annotation can still cause errors. It can error if the
                // yielded values have no common supertype, or it can give an implicit any error if it has no
                // yielded values. The only way to trigger these errors is to try checking its return type.
                getReturnTypeOfSignature(getSignatureFromDeclaration(node));
            }
        }
    }

    internal void checkFunctionOrConstructorSymbol(Symbol symbol)
    {
        // Only check the symbol once
        if (constructorOrFunctionChecked.AddIfAbsent(symbol))
        {
            checkFunctionOrConstructorSymbolWorker(symbol);
        }
    }

    internal void checkFunctionOrConstructorSymbolWorker(Symbol symbol)
    {
        var flagsToCheck = ModifierFlags.Export | ModifierFlags.Ambient | ModifierFlags.Private | ModifierFlags.Protected | ModifierFlags.Abstract;
        var someNodeFlags = ModifierFlags.None;
        var allNodeFlags = flagsToCheck;
        var someHaveQuestionToken = false;
        var allHaveQuestionToken = true;
        var hasOverloads = false;
        Node bodyDeclaration = null;
        Node lastSeenNonAmbientDeclaration = null;
        Node previousDeclaration = null;
        var declarations = symbol.Declarations();
        var isConstructor = (symbol.Flags() & SymbolFlags.Constructor) != 0;
        var duplicateFunctionDeclaration = false;
        var multipleConstructorImplementation = false;
        var hasNonAmbientClass = false;
        // Go collects them in functionDeclarations, which is only needed for two errors.
        static bool isFunctionDeclaration(Node node) =>
            AstUtil.IsFunctionDeclaration(node) || AstUtil.IsMethodDeclaration(node) || AstUtil.IsMethodSignatureDeclaration(node) || AstUtil.IsConstructorDeclaration(node);
        Node getCanonicalOverload(IReadOnlyList<Node> overloads, Node implementation)
        {
            // Consider the canonical set of flags to be the flags of the bodyDeclaration or the first declaration
            // Error on all deviations from this canonical set of flags
            // The caveat is that if some overloads are defined in lib.d.ts, we don't want to
            // report the errors on those. To achieve this, we will say that the implementation is
            // the canonical signature only if it is in the same container as the first overload
            var implementationSharesContainerWithFirstOverload = implementation != null && implementation.Parent == overloads[0].Parent;
            if (implementationSharesContainerWithFirstOverload)
            {
                return implementation;
            }
            return overloads[0];
        }
        void checkFlagAgreementBetweenOverloads(Node[] overloads, Node implementation, ModifierFlags flagsToCheck, ModifierFlags someOverloadFlags, ModifierFlags allOverloadFlags)
        {
            // Error if some overloads have a flag that is not shared by all overloads. To find the
            // deviations, we XOR someOverloadFlags with allOverloadFlags
            var someButNotAllOverloadFlags = someOverloadFlags ^ allOverloadFlags;
            if (someButNotAllOverloadFlags != 0)
            {
                var canonicalFlags = getEffectiveDeclarationFlags(getCanonicalOverload(overloads, implementation), flagsToCheck);
                var groups = new Dictionary<SourceFile, List<Node>>();
                foreach (var overload in overloads ?? [])
                {
                    var sourceFile = AstUtil.GetSourceFileOfNode(overload);
                    if (!groups.TryGetValue(sourceFile, out var group))
                    {
                        group = new();
                        groups[sourceFile] = group;
                    }
                    group.Add(overload);
                }
                foreach (var (_, overloadsInFile) in groups)
                {
                    var canonicalFlagsForFile = getEffectiveDeclarationFlags(getCanonicalOverload(overloadsInFile, implementation), flagsToCheck);
                    foreach (var overload in overloadsInFile)
                    {
                        var deviation = getEffectiveDeclarationFlags(overload, flagsToCheck) ^ canonicalFlags;
                        var deviationInFile = getEffectiveDeclarationFlags(overload, flagsToCheck) ^ canonicalFlagsForFile;
                        if ((deviationInFile & ModifierFlags.Export) != 0)
                        {
                            // Overloads in different files need not all have export modifiers. This is ok:
                            //   // lib.d.ts
                            //   declare function foo(s: number): string;
                            //   declare function foo(s: string): number;
                            //   export { foo };
                            //
                            //   // app.ts
                            //   declare module "lib" {
                            //     export function foo(s: boolean): boolean;
                            //   }
                            error(AstUtil.GetNameOfDeclaration(overload), Diagnostics.Overload_signatures_must_all_be_exported_or_non_exported);
                        }
                        else if ((deviationInFile & ModifierFlags.Ambient) != 0)
                        {
                            // Though rare, a module augmentation (necessarily ambient) is allowed to add overloads
                            // to a non-ambient function in an implementation file.
                            error(AstUtil.GetNameOfDeclaration(overload), Diagnostics.Overload_signatures_must_all_be_ambient_or_non_ambient);
                        }
                        else if ((deviation & (ModifierFlags.Private | ModifierFlags.Protected)) != 0)
                        {
                            error(CoreUtil.OrElse(AstUtil.GetNameOfDeclaration(overload), overload), Diagnostics.Overload_signatures_must_all_be_public_private_or_protected);
                        }
                        else if ((deviation & ModifierFlags.Abstract) != 0)
                        {
                            error(AstUtil.GetNameOfDeclaration(overload), Diagnostics.Overload_signatures_must_all_be_abstract_or_non_abstract);
                        }
                    }
                }
            }
        }
        void checkQuestionTokenAgreementBetweenOverloads(Node[] overloads, Node implementation, bool someHaveQuestionToken, bool allHaveQuestionToken)
        {
            if (someHaveQuestionToken != allHaveQuestionToken)
            {
                var canonicalHasQuestionToken = isOptionalDeclaration(getCanonicalOverload(overloads, implementation));
                foreach (var o in overloads ?? [])
                {
                    if (isOptionalDeclaration(o) != canonicalHasQuestionToken)
                    {
                        error(AstUtil.GetNameOfDeclaration(o), Diagnostics.Overload_signatures_must_all_be_optional_or_required);
                    }
                }
            }
        }
        void reportImplementationExpectedError(Node node)
        {
            var name = node.Name();
            if (name != null && AstUtil.NodeIsMissing(name))
            {
                return;
            }
            var seen = false;
            Node subsequentNode = null;
            node.Parent.ForEachChild(child =>
            {
                if (seen)
                {
                    subsequentNode = child;
                    return true;
                }
                seen = child == node;
                return false;
            });
            // We may be here because of some extra nodes between overloads that could not be parsed into a valid node.
            // In this case the subsequent node is not really consecutive (.pos !== node.end), and we must ignore it here.
            if (subsequentNode != null && subsequentNode.Pos() == node.End())
            {
                if (subsequentNode.Kind == node.Kind)
                {
                    var subsequentName = subsequentNode.Name();
                    var subsequentErrorNode = CoreUtil.OrElse(subsequentName, subsequentNode);
                    if (name != null && subsequentName != null &&
                        (AstUtil.IsPrivateIdentifier(name) && AstUtil.IsPrivateIdentifier(subsequentName) && name.Text() == subsequentName.Text() ||
                            AstUtil.IsComputedPropertyName(name) && AstUtil.IsComputedPropertyName(subsequentName) && isTypeIdenticalTo(checkComputedPropertyName(name), checkComputedPropertyName(subsequentName)) ||
                            AstUtil.IsPropertyNameLiteral(name) && AstUtil.IsPropertyNameLiteral(subsequentName) && name.Text() == subsequentName.Text()))
                    {
                        var reportError = (AstUtil.IsMethodDeclaration(node) || AstUtil.IsMethodSignatureDeclaration(node)) && AstUtil.IsStatic(node) != AstUtil.IsStatic(subsequentNode);
                        // we can get here in two cases
                        // 1. mixed static and instance class members
                        // 2. something with the same name was defined before the set of overloads that prevents them from merging
                        // here we'll report error only for the first case since for second we should already report error in binder
                        if (reportError)
                        {
                            var diagnostic = CoreUtil.IfElse(AstUtil.IsStatic(node), Diagnostics.Function_overload_must_be_static, Diagnostics.Function_overload_must_not_be_static);
                            error(subsequentErrorNode, diagnostic);
                        }
                        return;
                    }
                    // Abstract methods can't have an implementation in the same class, so the next method can't be a misnamed one.
                    if (AstUtil.NodeIsPresent(subsequentNode.Body()) && !AstUtil.HasSyntacticModifier(node, ModifierFlags.Abstract))
                    {
                        error(subsequentErrorNode, Diagnostics.Function_implementation_name_must_be_0, ScannerUtil.DeclarationNameToString(name));
                        return;
                    }
                }
            }
            var errorNode = CoreUtil.OrElse(name, node);
            if (isConstructor)
            {
                error(errorNode, Diagnostics.Constructor_implementation_is_missing);
            }
            else
            {
                // Report different errors regarding non-consecutive blocks of declarations depending on whether
                // the node in question is abstract.
                if (AstUtil.HasSyntacticModifier(node, ModifierFlags.Abstract))
                {
                    error(errorNode, Diagnostics.All_declarations_of_an_abstract_method_must_be_consecutive);
                }
                else
                {
                    error(errorNode, Diagnostics.Function_implementation_is_missing_or_not_immediately_following_the_declaration);
                }
            }
        }
        foreach (var node in declarations ?? [])
        {
            var inAmbientContext = (node.Flags & NodeFlags.Ambient) != 0;
            var inAmbientContextOrInterface = inAmbientContext || node.Parent != null && (AstUtil.IsInterfaceDeclaration(node.Parent) || AstUtil.IsTypeLiteralNode(node.Parent));
            if (inAmbientContextOrInterface)
            {
                // check if declarations are consecutive only if they are non-ambient
                // 1. ambient declarations can be interleaved
                // i.e. this is legal
                //     declare function foo();
                //     declare function bar();
                //     declare function foo();
                // 2. mixing ambient and non-ambient declarations is a separate error that will be reported - do not want to report an extra one
                previousDeclaration = null;
            }
            if (AstUtil.IsClassLike(node) && !inAmbientContext)
            {
                hasNonAmbientClass = true;
            }
            if (isFunctionDeclaration(node))
            {
                var currentNodeFlags = getEffectiveDeclarationFlags(node, flagsToCheck);
                someNodeFlags |= currentNodeFlags;
                allNodeFlags &= currentNodeFlags;
                someHaveQuestionToken = someHaveQuestionToken || isOptionalDeclaration(node);
                allHaveQuestionToken = allHaveQuestionToken && isOptionalDeclaration(node);
                var bodyIsPresent = AstUtil.NodeIsPresent(node.Body());
                if (bodyIsPresent && bodyDeclaration != null)
                {
                    if (isConstructor)
                    {
                        multipleConstructorImplementation = true;
                    }
                    else
                    {
                        duplicateFunctionDeclaration = true;
                    }
                }
                else if (previousDeclaration != null && previousDeclaration.Parent == node.Parent && previousDeclaration.End() != node.Pos() && (previousDeclaration.Flags & NodeFlags.Reparsed) == 0)
                {
                    reportImplementationExpectedError(previousDeclaration);
                }
                if (bodyIsPresent)
                {
                    if (bodyDeclaration == null)
                    {
                        bodyDeclaration = node;
                    }
                }
                else
                {
                    hasOverloads = true;
                }
                previousDeclaration = node;
                if (!inAmbientContextOrInterface)
                {
                    lastSeenNonAmbientDeclaration = node;
                }
            }
        }
        if (multipleConstructorImplementation)
        {
            foreach (var declaration in declarations.Where(isFunctionDeclaration))
            {
                error(declaration, Diagnostics.Multiple_constructor_implementations_are_not_allowed);
            }
        }
        if (duplicateFunctionDeclaration)
        {
            foreach (var declaration in declarations.Where(isFunctionDeclaration))
            {
                error(CoreUtil.OrElse(AstUtil.GetNameOfDeclaration(declaration), declaration), Diagnostics.Duplicate_function_implementation);
            }
        }
        if (hasNonAmbientClass && !isConstructor && (symbol.Flags() & SymbolFlags.Function) != 0 && len(declarations) != 0)
        {
            List<Diagnostic> relatedDiagnostics = null;
            foreach (var declaration in declarations ?? [])
            {
                if (AstUtil.IsClassDeclaration(declaration))
                {
                    (relatedDiagnostics ??= new()).Add(createDiagnosticForNode(declaration, Diagnostics.Consider_adding_a_declare_modifier_to_this_class));
                }
            }
            foreach (var declaration in declarations ?? [])
            {
                Message diagnostic = null;
                switch (declaration.Kind)
                {
                    case Kind.ClassDeclaration:
                        diagnostic = Diagnostics.Class_declaration_cannot_implement_overload_list_for_0;
                        break;
                    case Kind.FunctionDeclaration:
                        diagnostic = Diagnostics.Function_with_bodies_can_only_merge_with_classes_that_are_ambient;
                        break;
                }
                if (diagnostic != null)
                {
                    error(CoreUtil.OrElse(AstUtil.GetNameOfDeclaration(declaration), declaration), diagnostic, symbol.Name()).SetRelatedInfo(relatedDiagnostics);
                }
            }
        }
        // Abstract methods can't have an implementation -- in particular, they don't need one.
        if (lastSeenNonAmbientDeclaration != null && lastSeenNonAmbientDeclaration.Body() == null && !AstUtil.HasSyntacticModifier(lastSeenNonAmbientDeclaration, ModifierFlags.Abstract) && !isOptionalDeclaration(lastSeenNonAmbientDeclaration))
        {
            reportImplementationExpectedError(lastSeenNonAmbientDeclaration);
        }
        if (hasOverloads)
        {
            checkFlagAgreementBetweenOverloads(declarations, bodyDeclaration, flagsToCheck, someNodeFlags, allNodeFlags);
            checkQuestionTokenAgreementBetweenOverloads(declarations, bodyDeclaration, someHaveQuestionToken, allHaveQuestionToken);
            if (bodyDeclaration != null)
            {
                var signatures = getSignaturesOfSymbol(symbol);
                var bodySignature = getSignatureFromDeclaration(bodyDeclaration);
                foreach (var signature in signatures ?? [])
                {
                    if (!isImplementationCompatibleWithOverload(bodySignature, signature))
                    {
                        var errorNode = signature.declaration;
                        error(errorNode, Diagnostics.This_overload_signature_is_not_compatible_with_its_implementation_signature).AddRelatedInfo(createDiagnosticForNode(bodyDeclaration, Diagnostics.The_implementation_signature_is_declared_here));
                        break;
                    }
                }
            }
        }
    }

    internal ModifierFlags getEffectiveDeclarationFlags(Node n, ModifierFlags flagsToCheck)
    {
        var flags = getCombinedModifierFlagsCached(n);
        // children of classes (even ambient classes) should not be marked as ambient or export
        // because those flags have no useful semantics there.
        if (!AstUtil.IsInterfaceDeclaration(n.Parent) && !AstUtil.IsClassDeclaration(n.Parent) && !AstUtil.IsClassExpression(n.Parent) && (n.Flags & NodeFlags.Ambient) != 0)
        {
            var container = getEnclosingContainer(n);
            if (container != null && (container.Flags & NodeFlags.ExportContext) != 0 && (flags & ModifierFlags.Ambient) == 0 && !(AstUtil.IsModuleBlock(n.Parent) && AstUtil.IsGlobalScopeAugmentation(n.Parent.Parent)))
            {
                // It is nested in an ambient export context, which means it is automatically exported
                flags |= ModifierFlags.Export;
            }
            flags |= ModifierFlags.Ambient;
        }
        return flags & flagsToCheck;
    }

    internal bool isImplementationCompatibleWithOverload(Signature implementation, Signature overload)
    {
        var erasedSource = getErasedSignature(implementation);
        var erasedTarget = getErasedSignature(overload);
        // First see if the return types are compatible in either direction.
        var sourceReturnType = getReturnTypeOfSignature(erasedSource);
        var targetReturnType = getReturnTypeOfSignature(erasedTarget);
        if (targetReturnType == voidType || isTypeRelatedTo(targetReturnType, sourceReturnType, assignableRelation) || isTypeRelatedTo(sourceReturnType, targetReturnType, assignableRelation))
        {
            return isSignatureAssignableTo(erasedSource, erasedTarget, true /*ignoreReturnTypes*/);
        }
        return false;
    }

    internal void checkAllCodePathsInNonVoidFunctionReturnOrThrow(Node fn, Type returnType)
    {
        var functionFlags = AstUtil.GetFunctionFlags(fn);
        Type t = null;
        if (returnType != null)
        {
            t = unwrapReturnType(returnType, functionFlags);
        }
        // Functions with an explicitly specified return type that includes `void` or is exactly `any` or `undefined` don't
        // need any return statements.
        if (t != null && (maybeTypeOfKind(t, TypeFlags.Void) || (t.flags & (TypeFlags.Any | TypeFlags.Undefined)) != 0))
        {
            return;
        }
        // If all we have is a function signature, or an arrow function with an expression body, then there is nothing to check.
        // also if HasImplicitReturn flag is not set this means that all codepaths in function body end with return or throw
        if (AstUtil.IsMethodSignatureDeclaration(fn) || AstUtil.NodeIsMissing(fn.Body()) || !AstUtil.IsBlock(fn.Body()) || !functionHasImplicitReturn(fn))
        {
            return;
        }
        var hasExplicitReturn = (fn.Flags & NodeFlags.HasExplicitReturn) != 0;
        var errorNode = fn.Type();
        if (errorNode == null)
        {
            var data = fn.FunctionLikeData();
            if (data != null && data.FullSignature != null)
            {
                errorNode = data.FullSignature;
            }
        }
        if (errorNode == null)
        {
            errorNode = fn;
        }
        if (t != null && (t.flags & TypeFlags.Never) != 0)
        {
            error(errorNode, Diagnostics.A_function_returning_never_cannot_have_a_reachable_end_point);
        }
        else if (t != null && !hasExplicitReturn)
        {
            // minimal check: function has syntactic return type annotation and no explicit return statements in the body
            // this function does not conform to the specification.
            error(errorNode, Diagnostics.A_function_whose_declared_type_is_neither_undefined_void_nor_any_must_return_a_value);
        }
        else if (t != null && strictNullChecks && !isTypeAssignableTo(undefinedType, t))
        {
            error(errorNode, Diagnostics.Function_lacks_ending_return_statement_and_return_type_does_not_include_undefined);
        }
        else if (compilerOptions.NoImplicitReturns == Tristate.TSTrue)
        {
            if (t == null)
            {
                // If return type annotation is omitted check if function has any explicit return statements.
                // If it does not have any - its inferred return type is void - don't do any checks.
                // Otherwise get inferred return type from function body and report error only if it is not void / anytype
                if (!hasExplicitReturn)
                {
                    return;
                }
                var inferredReturnType = getReturnTypeOfSignature(getSignatureFromDeclaration(fn));
                if (isUnwrappedReturnTypeUndefinedVoidOrAny(fn, inferredReturnType))
                {
                    return;
                }
            }
            error(errorNode, Diagnostics.Not_all_code_paths_return_a_value);
        }
    }

    internal bool isUnwrappedReturnTypeUndefinedVoidOrAny(Node fn, Type returnType)
    {
        var t = unwrapReturnType(returnType, AstUtil.GetFunctionFlags(fn));
        return t != null && (maybeTypeOfKind(t, TypeFlags.Void) || (t.flags & (TypeFlags.Any | TypeFlags.Undefined)) != 0);
    }

    internal void checkBlock(Node node)
    {
        // Grammar checking for SyntaxKind.Block
        if (node.Kind == Kind.Block)
        {
            checkGrammarStatementInAmbientContext(node);
        }
        if (AstUtil.IsFunctionOrModuleBlock(node))
        {
            var saveFlowAnalysisDisabled = flowAnalysisDisabled;
            checkSourceElements(node.Statements());
            flowAnalysisDisabled = saveFlowAnalysisDisabled;
        }
        else
        {
            checkSourceElements(node.Statements());
        }
        if (node.Locals().Len() != 0)
        {
            registerForUnusedIdentifiersCheck(node);
        }
    }

    internal void checkIfStatement(Node node)
    {
        checkGrammarStatementInAmbientContext(node);
        var t = checkTruthinessExpression(node.Expression(), CheckMode.Normal);
        var data = node.AsIfStatement();
        checkTestingKnownTruthyCallableOrAwaitableOrEnumMemberType(node.Expression(), t, data.ThenStatement);
        checkSourceElement(data.ThenStatement);
        if (AstUtil.IsEmptyStatement(data.ThenStatement))
        {
            error(data.ThenStatement, Diagnostics.The_body_of_an_if_statement_cannot_be_the_empty_statement);
        }
        checkSourceElement(data.ElseStatement);
    }

    internal void checkTestingKnownTruthyCallableOrAwaitableOrEnumMemberType(Node condExpr, Type condType, Node body)
    {
        if (!strictNullChecks)
        {
            return;
        }
        checkTestingKnownTruthyTypes(condExpr, condType, body);
    }

    internal void checkTestingKnownTruthyTypes(Node condExpr, Type condType, Node body)
    {
        condExpr = AstUtil.SkipParentheses(condExpr);
        checkTestingKnownTruthyType(condExpr, condType, body);
        while (AstUtil.IsBinaryExpression(condExpr) && (condExpr.AsBinaryExpression().OperatorToken.Kind == Kind.BarBarToken || condExpr.AsBinaryExpression().OperatorToken.Kind == Kind.QuestionQuestionToken))
        {
            condExpr = AstUtil.SkipParentheses(condExpr.AsBinaryExpression().Left);
            checkTestingKnownTruthyType(condExpr, condType, body);
        }
    }

    internal void checkTestingKnownTruthyType(Node condExpr, Type condType, Node body)
    {
        var location = condExpr;
        if (AstUtil.IsLogicalOrCoalescingBinaryExpression(condExpr))
        {
            location = AstUtil.SkipParentheses(condExpr.AsBinaryExpression().Right);
        }
        if (AstUtil.IsModuleExportsAccessExpression(location))
        {
            return;
        }
        if (AstUtil.IsLogicalOrCoalescingBinaryExpression(location))
        {
            checkTestingKnownTruthyTypes(location, condType, body);
            return;
        }
        var t = condType;
        if (location != condExpr)
        {
            t = checkExpression(location);
        }
        if ((t.flags & TypeFlags.EnumLiteral) != 0 && AstUtil.IsPropertyAccessExpression(location) && (CoreUtil.OrElse(getResolvedSymbolOrNil(location.Expression()), unknownSymbol).Flags() & SymbolFlags.Enum) != 0)
        {
            // EnumLiteral type at condition with known value is always truthy or always falsy, likely an error
            error(location, Diagnostics.This_condition_will_always_return_0, CoreUtil.IfElse(EvaluatorUtil.IsTruthy(t.AsLiteralType().value), "true", "false"));
            return;
        }
        var isPropertyExpressionCast = AstUtil.IsPropertyAccessExpression(location) && isTypeAssertion(location.Expression());
        if (!hasTypeFacts(t, TypeFacts.Truthy) || isPropertyExpressionCast)
        {
            return;
        }
        // While it technically should be invalid for any known-truthy value
        // to be tested, we de-scope to functions and Promises unreferenced in
        // the block as a heuristic to identify the most common bugs. There
        // are too many false positives for values sourced from type
        // definitions without strictNullChecks otherwise.
        var callSignatures = getSignaturesOfType(t, SignatureKind.Call);
        var isPromise = getAwaitedTypeOfPromise(t) != null;
        if (len(callSignatures) == 0 && !isPromise)
        {
            return;
        }
        Node testedNode = null;
        if (AstUtil.IsIdentifier(location))
        {
            testedNode = location;
        }
        else if (AstUtil.IsPropertyAccessExpression(location))
        {
            testedNode = location.Name();
        }
        Symbol testedSymbol = null;
        if (testedNode != null)
        {
            testedSymbol = getSymbolAtLocation(testedNode, false);
        }
        if (testedSymbol == null && !isPromise)
        {
            return;
        }
        var isUsed = testedSymbol != null && AstUtil.IsBinaryExpression(condExpr.Parent) && isSymbolUsedInBinaryExpressionChain(condExpr.Parent, testedSymbol) ||
            testedSymbol != null && body != null && isSymbolUsedInConditionBody(condExpr, body, testedNode, testedSymbol);
        if (!isUsed)
        {
            if (isPromise)
            {
                errorAndMaybeSuggestAwait(location, true, Diagnostics.This_condition_will_always_return_true_since_this_0_is_always_defined, getTypeNameForErrorDisplay(t));
            }
            else
            {
                error(location, Diagnostics.This_condition_will_always_return_true_since_this_function_is_always_defined_Did_you_mean_to_call_it_instead);
            }
        }
    }

    internal bool isSymbolUsedInBinaryExpressionChain(Node node, Symbol testedSymbol)
    {
        bool visit(Node child)
        {
            if (AstUtil.IsIdentifier(child))
            {
                var symbol = getSymbolAtLocation(child, false);
                if (symbol != null && symbol == testedSymbol)
                {
                    return true;
                }
            }
            return child.ForEachChild(visit);
        }
        while (AstUtil.IsBinaryExpression(node) && node.AsBinaryExpression().OperatorToken.Kind == Kind.AmpersandAmpersandToken)
        {
            var isUsed = node.AsBinaryExpression().Right.ForEachChild(visit);
            if (isUsed)
            {
                return true;
            }
            node = node.Parent;
        }
        return false;
    }

    internal bool isSymbolUsedInConditionBody(Node expr, Node body, Node testedNode, Symbol testedSymbol)
    {
        bool visit(Node childNode)
        {
            if (AstUtil.IsIdentifier(childNode))
            {
                var childSymbol = getSymbolAtLocation(childNode, false);
                if (childSymbol != null && childSymbol == testedSymbol)
                {
                    // If the test was a simple identifier, the above check is sufficient
                    if (AstUtil.IsIdentifier(expr) || AstUtil.IsIdentifier(testedNode) && AstUtil.IsBinaryExpression(testedNode.Parent))
                    {
                        return true;
                    }
                    // Otherwise we need to ensure the symbol is called on the same target
                    var testedExpression = testedNode.Parent;
                    var childExpression = childNode.Parent;
                    while (testedExpression != null && childExpression != null)
                    {
                        if (AstUtil.IsIdentifier(testedExpression) && AstUtil.IsIdentifier(childExpression) || testedExpression.Kind == Kind.ThisKeyword && childExpression.Kind == Kind.ThisKeyword)
                        {
                            return getSymbolAtLocation(testedExpression, false) == getSymbolAtLocation(childExpression, false);
                        }
                        else if (AstUtil.IsPropertyAccessExpression(testedExpression) && AstUtil.IsPropertyAccessExpression(childExpression))
                        {
                            if (getSymbolAtLocation(testedExpression.Name(), false) != getSymbolAtLocation(childExpression.Name(), false))
                            {
                                return false;
                            }
                            childExpression = childExpression.Expression();
                            testedExpression = testedExpression.Expression();
                        }
                        else if (AstUtil.IsCallExpression(testedExpression) && AstUtil.IsCallExpression(childExpression))
                        {
                            childExpression = childExpression.Expression();
                            testedExpression = testedExpression.Expression();
                        }
                        else
                        {
                            return false;
                        }
                    }
                }
            }
            return childNode.ForEachChild(visit);
        }
        return body.ForEachChild(visit);
    }

    internal void checkDoStatement(Node node)
    {
        checkGrammarStatementInAmbientContext(node);
        checkSourceElement(node.Statement());
        checkTruthinessExpression(node.Expression(), CheckMode.Normal);
    }

    internal void checkWhileStatement(Node node)
    {
        checkGrammarStatementInAmbientContext(node);
        checkTruthinessExpression(node.Expression(), CheckMode.Normal);
        checkSourceElement(node.Statement());
    }

    internal void checkForStatement(Node node)
    {
        if (!checkGrammarStatementInAmbientContext(node))
        {
            var init = node.Initializer();
            if (init != null && init.Kind == Kind.VariableDeclarationList)
            {
                checkGrammarVariableDeclarationList(init.AsVariableDeclarationList());
            }
        }
        var data = node.AsForStatement();
        if (data.Initializer != null)
        {
            if (AstUtil.IsVariableDeclarationList(data.Initializer))
            {
                checkVariableDeclarationList(data.Initializer);
            }
            else
            {
                checkExpression(data.Initializer);
            }
        }
        if (data.Condition != null)
        {
            checkTruthinessExpression(data.Condition, CheckMode.Normal);
        }
        if (data.Incrementor != null)
        {
            checkExpression(data.Incrementor);
        }
        checkSourceElement(data.Statement);
        if (node.Locals() != null)
        {
            registerForUnusedIdentifiersCheck(node);
        }
    }

    internal void checkForInStatement(Node node)
    {
        var data = node.AsForInOrOfStatement();
        checkGrammarForInOrForOfStatement(data);
        var rightType = getNonNullableTypeIfNeeded(checkExpression(data.Expression));
        // TypeScript 1.0 spec (April 2014): 5.4
        // In a 'for-in' statement of the form
        // for (let VarDecl in Expr) Statement
        //   VarDecl must be a variable declaration without a type annotation that declares a variable of type Any,
        //   and Expr must be an expression of type Any, an object type, or a type parameter type.
        if (AstUtil.IsVariableDeclarationList(data.Initializer))
        {
            var declarations = data.Initializer.AsVariableDeclarationList().Declarations.Nodes;
            if (len(declarations) != 0 && AstUtil.IsBindingPattern(declarations[0].Name()))
            {
                error(declarations[0].Name(), Diagnostics.The_left_hand_side_of_a_for_in_statement_cannot_be_a_destructuring_pattern);
            }
            checkVariableDeclarationList(data.Initializer);
        }
        else
        {
            // In a 'for-in' statement of the form
            // for (Var in Expr) Statement
            //   Var must be an expression classified as a reference of type Any or the String primitive type,
            //   and Expr must be an expression of type Any, an object type, or a type parameter type.
            var varExpr = data.Initializer;
            var leftType = checkExpression(varExpr);
            if (AstUtil.IsArrayLiteralExpression(varExpr) || AstUtil.IsObjectLiteralExpression(varExpr))
            {
                error(varExpr, Diagnostics.The_left_hand_side_of_a_for_in_statement_cannot_be_a_destructuring_pattern);
            }
            else if (!isTypeAssignableTo(getIndexTypeOrString(rightType), leftType))
            {
                error(varExpr, Diagnostics.The_left_hand_side_of_a_for_in_statement_must_be_of_type_string_or_any);
            }
            else
            {
                // run check only former check succeeded to avoid cascading errors
                checkReferenceExpression(varExpr, Diagnostics.The_left_hand_side_of_a_for_in_statement_must_be_a_variable_or_a_property_access, Diagnostics.The_left_hand_side_of_a_for_in_statement_may_not_be_an_optional_property_access);
            }
        }
        // unknownType is returned i.e. if node.expression is identifier whose name cannot be resolved
        // in this case error about missing name is already reported - do not report extra one
        if (rightType == neverType || !isTypeAssignableToKind(rightType, TypeFlags.NonPrimitive | TypeFlags.InstantiableNonPrimitive))
        {
            error(data.Expression, Diagnostics.The_right_hand_side_of_a_for_in_statement_must_be_of_type_any_an_object_type_or_a_type_parameter_but_here_has_type_0, TypeToString(rightType));
        }
        checkSourceElement(data.Statement);
        if (node.Locals() != null)
        {
            registerForUnusedIdentifiersCheck(node);
        }
    }

    internal Type getIndexTypeOrString(Type t)
    {
        var indexType = getExtractStringType(getIndexType(t));
        return CoreUtil.IfElse((indexType.flags & TypeFlags.Never) != 0, stringType, indexType);
    }

    internal void checkForOfStatement(Node node)
    {
        var data = node.AsForInOrOfStatement();
        checkGrammarForInOrForOfStatement(data);
        var container = getContainingFunctionOrClassStaticBlock(node);
        if (data.AwaitModifier != null)
        {
            if (container != null && AstUtil.IsClassStaticBlockDeclaration(container))
            {
                grammarErrorOnNode(data.AwaitModifier, Diagnostics.X_for_await_loops_cannot_be_used_inside_a_class_static_block);
            }
            else
            {
                var functionFlags = AstUtil.GetFunctionFlags(container);
                if ((functionFlags & (FunctionFlags.Invalid | FunctionFlags.Async)) == FunctionFlags.Async && languageVersion < LanguageFeatureMinimumTarget.ForAwaitOf)
                {
                    // for..await..of in an async function or async generator function prior to ESNext requires the __asyncValues helper
                    checkExternalEmitHelpers(node, ExternalEmitHelpers.ForAwaitOfIncludes);
                }
            }
        } // Check the LHS and RHS
        // If the LHS is a declaration, just check it as a variable declaration, which will in turn check the RHS
        // via checkRightHandSideOfForOf.
        // If the LHS is an expression, check the LHS, as a destructuring assignment or as a reference.
        // Then check that the RHS is assignable to it.
        if (AstUtil.IsVariableDeclarationList(data.Initializer))
        {
            checkVariableDeclarationList(data.Initializer);
        }
        else
        {
            var varExpr = data.Initializer;
            var iteratedType = checkRightHandSideOfForOf(node);
            // There may be a destructuring assignment on the left side
            if (AstUtil.IsArrayLiteralExpression(varExpr) || AstUtil.IsObjectLiteralExpression(varExpr))
            {
                // iteratedType may be undefined. In this case, we still want to check the structure of
                // varExpr, in particular making sure it's a valid LeftHandSideExpression. But we'd like
                // to short circuit the type relation checking as much as possible, so we pass the unknownType.
                checkDestructuringAssignment(varExpr, CoreUtil.OrElse(iteratedType, errorType), CheckMode.Normal, false);
            }
            else
            {
                var leftType = checkExpression(varExpr);
                checkReferenceExpression(varExpr, Diagnostics.The_left_hand_side_of_a_for_of_statement_must_be_a_variable_or_a_property_access, Diagnostics.The_left_hand_side_of_a_for_of_statement_may_not_be_an_optional_property_access);
                // iteratedType will be undefined if the rightType was missing properties/signatures
                // required to get its iteratedType (like [Symbol.iterator] or next). This may be
                // because we accessed properties from anyType, or it may have led to an error inside
                // getElementTypeOfIterable.
                if (iteratedType != null)
                {
                    checkTypeAssignableToAndOptionallyElaborate(iteratedType, leftType, varExpr, data.Expression, null, null);
                }
            }
        }
        checkSourceElement(data.Statement);
        if (node.Locals() != null)
        {
            registerForUnusedIdentifiersCheck(node);
        }
    }

    internal void checkBreakOrContinueStatement(Node node)
    {
        if (!checkGrammarStatementInAmbientContext(node))
        {
            checkGrammarBreakOrContinueStatement(node);
        }
    }

    internal void checkReturnStatement(Node node)
    {
        // Always check the return expression so its identifiers are resolved even when the
        // return statement is misplaced (grammar error), keeping diagnostics stable
        // regardless of traversal order.
        var exprNode = node.Expression();
        var exprType = undefinedType;
        if (exprNode != null)
        {
            exprType = checkExpressionCached(exprNode);
        }
        if (checkGrammarStatementInAmbientContext(node))
        {
            return;
        }
        var container = getContainingFunctionOrClassStaticBlock(node);
        if (container != null && AstUtil.IsClassStaticBlockDeclaration(container))
        {
            grammarErrorOnFirstToken(node, Diagnostics.A_return_statement_cannot_be_used_inside_a_class_static_block);
            return;
        }
        if (container == null)
        {
            grammarErrorOnFirstToken(node, Diagnostics.A_return_statement_can_only_be_used_within_a_function_body);
            return;
        }
        var signature = getSignatureFromDeclaration(container);
        var returnType = getReturnTypeOfSignature(signature);
        var functionFlags = AstUtil.GetFunctionFlags(container);
        if (strictNullChecks || exprNode != null || (returnType.flags & TypeFlags.Never) != 0)
        {
            if (AstUtil.IsSetAccessorDeclaration(container))
            {
                if (exprNode != null)
                {
                    error(node, Diagnostics.Setters_cannot_return_a_value);
                }
            }
            else if (AstUtil.IsConstructorDeclaration(container))
            {
                if (exprNode != null && !checkTypeAssignableToAndOptionallyElaborate(exprType, returnType, node, exprNode, null, null))
                {
                    error(node, Diagnostics.Return_type_of_constructor_signature_must_be_assignable_to_the_instance_type_of_the_class);
                }
            }
            else if (getReturnTypeFromAnnotation(container) != null)
            {
                var unwrappedReturnType = CoreUtil.OrElse(unwrapReturnType(returnType, functionFlags), returnType);
                checkReturnExpression(container, unwrappedReturnType, node, node.Expression(), exprType, false);
            }
        }
        else if (!AstUtil.IsConstructorDeclaration(container) && compilerOptions.NoImplicitReturns.IsTrue() && !isUnwrappedReturnTypeUndefinedVoidOrAny(container, returnType))
        {
            // The function has a return type, but the return statement doesn't have an expression.
            error(node, Diagnostics.Not_all_code_paths_return_a_value);
        }
    }

    // When checking an arrow expression such as `(x) => exp`, then `node` is the expression `exp`.
    // Otherwise, `node` is a return statement.
    internal void checkReturnExpression(Node container, Type unwrappedReturnType, Node node, Node expr, Type exprType, bool inConditionalExpression)
    {
        var unwrappedExprType = exprType;
        var functionFlags = AstUtil.GetFunctionFlags(container);
        if (expr != null)
        {
            var unwrappedExpr = AstUtil.SkipParentheses(expr);
            if (AstUtil.IsConditionalExpression(unwrappedExpr))
            {
                var whenTrue = unwrappedExpr.AsConditionalExpression().WhenTrue;
                var whenFalse = unwrappedExpr.AsConditionalExpression().WhenFalse;
                checkReturnExpression(container, unwrappedReturnType, node, whenTrue, checkExpression(whenTrue), true /*inConditionalExpression*/);
                checkReturnExpression(container, unwrappedReturnType, node, whenFalse, checkExpression(whenFalse), true /*inConditionalExpression*/);
                return;
            }
        }
        var inReturnStatement = node.Kind == Kind.ReturnStatement;
        if ((functionFlags & FunctionFlags.Async) != 0)
        {
            unwrappedExprType = checkAwaitedType(exprType, false /*withAlias*/, node, Diagnostics.The_return_type_of_an_async_function_must_either_be_a_valid_promise_or_must_not_contain_a_callable_then_member);
        }
        var effectiveExpr = expr; // The effective expression for diagnostics purposes.
        if (expr != null)
        {
            effectiveExpr = getEffectiveCheckNode(expr);
        }
        var errorNode = CoreUtil.IfElse(inReturnStatement && !inConditionalExpression, node, effectiveExpr);
        checkTypeAssignableToAndOptionallyElaborate(unwrappedExprType, unwrappedReturnType, errorNode, effectiveExpr, null, null);
    }

    internal void checkWithStatement(Node node)
    {
        if (!checkGrammarStatementInAmbientContext(node))
        {
            if ((node.Flags & NodeFlags.AwaitContext) != 0)
            {
                grammarErrorOnFirstToken(node, Diagnostics.X_with_statements_are_not_allowed_in_an_async_function_block);
            }
        }
        checkExpression(node.Expression());
        var sourceFile = AstUtil.GetSourceFileOfNode(node);
        if (!hasParseDiagnostics(sourceFile))
        {
            var start = ScannerUtil.SkipTrivia(sourceFile.Text(), node.Pos());
            var end = node.Statement().Pos();
            grammarErrorAtPos(sourceFile.AsNode(), start, end - start, Diagnostics.The_with_statement_is_not_supported_All_symbols_in_a_with_block_will_have_type_any);
        }
    }

    internal void checkSwitchStatement(Node node)
    {
        // Grammar checking
        checkGrammarStatementInAmbientContext(node);
        Node firstDefaultClause = null;
        var hasDuplicateDefaultClause = false;
        var expressionType = checkExpression(node.Expression());
        var caseBlock = node.AsSwitchStatement().CaseBlock;
        foreach (var clause in caseBlock.AsCaseBlock().Clauses.Nodes ?? [])
        {
            // Grammar check for duplicate default clauses, skip if we already report duplicate default clause
            if (AstUtil.IsDefaultClause(clause) && !hasDuplicateDefaultClause)
            {
                if (firstDefaultClause == null)
                {
                    firstDefaultClause = clause;
                }
                else
                {
                    grammarErrorOnNode(clause, Diagnostics.A_default_clause_cannot_appear_more_than_once_in_a_switch_statement);
                    hasDuplicateDefaultClause = true;
                }
            }
            if (AstUtil.IsCaseClause(clause))
            {
                var caseType = checkExpression(clause.Expression());
                if (!isTypeEqualityComparableTo(expressionType, caseType))
                {
                    // expressionType is not comparable to caseType, try the reversed check and report errors if it fails
                    checkTypeComparableTo(caseType, expressionType, clause.Expression(), null /*headMessage*/);
                }
            }
            checkSourceElements(clause.Statements());
            if (compilerOptions.NoFallthroughCasesInSwitch.IsTrue())
            {
                var flowNode = clause.CaseOrDefaultClauseData().FallthroughFlowNode;
                if (flowNode != null && isReachableFlowNode(flowNode))
                {
                    error(clause, Diagnostics.Fallthrough_case_in_switch);
                }
            }
        }
        if (caseBlock.Locals() != null)
        {
            registerForUnusedIdentifiersCheck(caseBlock);
        }
    }

    internal void checkLabeledStatement(Node node)
    {
        var labeledStatement = node.AsLabeledStatement();
        var labelNode = labeledStatement.Label;
        var labelText = labelNode.Text();
        if (!checkGrammarStatementInAmbientContext(node))
        {
            for (var current = node.Parent; current != null && !AstUtil.IsFunctionLike(current); current = current.Parent)
            {
                if (AstUtil.IsLabeledStatement(current) && current.Label().Text() == labelText)
                {
                    grammarErrorOnNode(labelNode, Diagnostics.Duplicate_label_0, labelText);
                    break;
                }
            }
        }
        if ((labelNode.Flags & NodeFlags.Unreachable) != 0 && compilerOptions.AllowUnusedLabels != Tristate.TSTrue)
        {
            errorOrSuggestion(compilerOptions.AllowUnusedLabels == Tristate.TSFalse, labelNode, Diagnostics.Unused_label);
        }
        checkSourceElement(labeledStatement.Statement);
    }

    internal void checkThrowStatement(Node node)
    {
        var throwExpr = node.Expression();
        if (!checkGrammarStatementInAmbientContext(node))
        {
            if (AstUtil.IsIdentifier(throwExpr) && throwExpr.Text().Length == 0)
            {
                grammarErrorAtPos(node, throwExpr.Pos(), 0 /*length*/, Diagnostics.Line_break_not_permitted_here);
            }
        }
        checkExpression(throwExpr);
    }

    internal void checkTryStatement(Node node)
    {
        checkGrammarStatementInAmbientContext(node);
        var data = node.AsTryStatement();
        checkBlock(data.TryBlock);
        if (data.CatchClause != null)
        {
            checkCatchClause(data.CatchClause);
        }
        if (data.FinallyBlock != null)
        {
            checkBlock(data.FinallyBlock);
        }
    }

    internal void checkCatchClause(Node node)
    {
        var declaration = node.AsCatchClause().VariableDeclaration;
        if (declaration != null)
        {
            checkVariableLikeDeclaration(declaration);
            var typeNode = declaration.Type();
            if (typeNode != null)
            {
                var t = getTypeFromTypeNode(typeNode);
                if (t != null && (t.flags & TypeFlags.AnyOrUnknown) == 0)
                {
                    grammarErrorOnFirstToken(typeNode, Diagnostics.Catch_clause_variable_type_annotation_must_be_any_or_unknown_if_specified);
                }
            }
            else if (declaration.Initializer() != null)
            {
                grammarErrorOnFirstToken(declaration.Initializer(), Diagnostics.Catch_clause_variable_cannot_have_an_initializer);
            }
            else
            {
                var blockLocals = node.AsCatchClause().Block.Locals();
                if (blockLocals != null)
                {
                    foreach (var (caughtName, _) in node.Locals().All())
                    {
                        var blockLocal = blockLocals.Get(caughtName);
                        if (blockLocal != null && blockLocal.ValueDeclaration() != null && (blockLocal.Flags() & SymbolFlags.BlockScopedVariable) != 0)
                        {
                            grammarErrorOnNode(blockLocal.ValueDeclaration(), Diagnostics.Cannot_redeclare_identifier_0_in_catch_clause, caughtName);
                        }
                    }
                }
            }
        }
        checkBlock(node.AsCatchClause().Block);
    }

    internal void checkBindingElement(Node node)
    {
        checkGrammarBindingElement(node.AsBindingElement());
        checkVariableLikeDeclaration(node);
    }

    internal void checkClassDeclaration(Node node)
    {
        var firstDecorator = CoreUtil.Find(node.ModifierNodes(), AstUtil.IsDecorator);
        if (legacyDecorators && firstDecorator != null && CoreUtil.Some(node.Members(), p => AstUtil.HasStaticModifier(p) && AstUtil.IsPrivateIdentifierClassElementDeclaration(p)))
        {
            grammarErrorOnNode(firstDecorator, Diagnostics.Class_decorators_can_t_be_used_with_static_private_identifier_Consider_removing_the_experimental_decorator);
        }
        if (node.Name() == null && !AstUtil.HasSyntacticModifier(node, ModifierFlags.Default))
        {
            grammarErrorOnFirstToken(node, Diagnostics.A_class_declaration_without_the_default_modifier_must_have_a_name);
        }
        if (!containerAllowsBlockScopedVariable(node.Parent))
        {
            grammarErrorOnNode(node, Diagnostics.X_0_declarations_can_only_be_declared_inside_a_block, "class");
        }
        checkClassLikeDeclaration(node);
        checkSourceElements(node.Members());
        checkConstructorDeclaredProperties(node);
        registerForUnusedIdentifiersCheck(node);
    }

    internal void checkConstructorDeclaredProperties(Node node)
    {
        if (!AstUtil.IsInJSFile(node))
        {
            return;
        }
        var classType = getDeclaredTypeOfSymbol(getSymbolOfDeclaration(node));
        foreach (var property in getPropertiesOfType(classType) ?? [])
        {
            var (kind, constructor) = isConstructorDeclaredThisProperty(property);
            if (kind == thisAssignmentDeclarationKind.thisAssignmentDeclarationConstructor && constructor.Parent == node)
            {
                getTypeOfSymbol(property);
            }
        }
    }

    internal void checkClassLikeDeclaration(Node node)
    {
        checkGrammarClassLikeDeclaration(node);
        checkDecorators(node);
        checkCollisionsForDeclarationName(node, node.Name());
        checkTypeParameters(node.TypeParameters());
        checkExportsOnMergedDeclarations(node);
        var symbol = getSymbolOfDeclaration(node);
        var classType = getDeclaredTypeOfSymbol(symbol);
        var classTypeData = classType.AsInterfaceType();
        var typeWithThis = getTypeWithThisArgument(classType, null, false);
        var staticType = getTypeOfSymbol(symbol);
        checkTypeParameterListsIdentical(symbol);
        checkFunctionOrConstructorSymbol(symbol);
        checkObjectTypeForDuplicateDeclarations(node, true /*checkPrivateNames*/);

        // Only check for reserved static identifiers on non-ambient context.
        var nodeInAmbientContext = (node.Flags & NodeFlags.Ambient) != 0;
        if (!nodeInAmbientContext)
        {
            checkClassForStaticPropertyNameConflicts(node);
        }
        var baseTypeNode = AstUtil.GetClassExtendsHeritageElement(node);
        if (baseTypeNode != null)
        {
            checkSourceElements(baseTypeNode.TypeArguments());
            var baseTypes = getBaseTypes(classType);
            if (len(baseTypes) != 0)
            {
                var baseType = baseTypes[0];
                var baseConstructorType = getBaseConstructorTypeOfClass(classType);
                checkJSDocAugmentsTagMatchesExtends(node, baseTypeNode, baseType);
                var staticBaseType = getApparentType(baseConstructorType);
                checkBaseTypeAccessibility(staticBaseType, baseTypeNode);
                checkSourceElement(baseTypeNode.Expression());
                if (len(baseTypeNode.TypeArguments()) != 0)
                {
                    checkSourceElements(baseTypeNode.TypeArguments());
                    foreach (var constructor in getConstructorsForTypeArguments(staticBaseType, baseTypeNode.TypeArguments(), baseTypeNode) ?? [])
                    {
                        if (!checkTypeArgumentConstraints(baseTypeNode, constructor.TypeParameters()))
                        {
                            break;
                        }
                    }
                }
                var baseWithThis = getTypeWithThisArgument(baseType, classTypeData.thisType, false);
                if (!checkTypeAssignableTo(typeWithThis, baseWithThis, null, null))
                {
                    issueMemberSpecificError(node, typeWithThis, baseWithThis, Diagnostics.Class_0_incorrectly_extends_base_class_1);
                }
                else
                {
                    // Report static side error only when instance type is assignable
                    checkTypeAssignableTo(staticType, getTypeWithoutSignatures(staticBaseType), CoreUtil.OrElse(node.Name(), node), Diagnostics.Class_static_side_0_incorrectly_extends_base_class_static_side_1);
                }
                if ((baseConstructorType.flags & TypeFlags.TypeVariable) != 0)
                {
                    if (!isMixinConstructorType(staticType))
                    {
                        error(CoreUtil.OrElse(node.Name(), node), Diagnostics.A_mixin_class_must_have_a_constructor_with_a_single_rest_parameter_of_type_any);
                    }
                    else
                    {
                        var constructSignatures = getSignaturesOfType(baseConstructorType, SignatureKind.Construct);
                        if (CoreUtil.Some(constructSignatures, signature => (signature.flags & SignatureFlags.Abstract) != 0) && !AstUtil.HasSyntacticModifier(node, ModifierFlags.Abstract))
                        {
                            error(CoreUtil.OrElse(node.Name(), node), Diagnostics.A_mixin_class_that_extends_from_a_type_variable_containing_an_abstract_construct_signature_must_also_be_declared_abstract);
                        }
                    }
                }
                if (!(staticBaseType.symbol != null && (staticBaseType.symbol.Flags() & SymbolFlags.Class) != 0) && (baseConstructorType.flags & TypeFlags.TypeVariable) == 0)
                {
                    // When the static base type is a "class-like" constructor function (but not actually a class), we verify
                    // that all instantiated base constructor signatures return the same type.
                    var constructors = getInstantiatedConstructorsForTypeArguments(staticBaseType, baseTypeNode.TypeArguments(), baseTypeNode);
                    if (!CoreUtil.Every(constructors, sig => isTypeIdenticalTo(getReturnTypeOfSignature(sig), baseType)))
                    {
                        error(baseTypeNode.Expression(), Diagnostics.Base_constructors_must_all_have_the_same_return_type);
                    }
                }
                checkKindsOfPropertyMemberOverrides(classType, baseType);
            }
        }
        checkMembersForOverrideModifier(node, classType, typeWithThis, staticType);
        var implementedTypeNodes = AstUtil.GetImplementsHeritageClauseElements(node);
        foreach (var typeRefNode in implementedTypeNodes ?? [])
        {
            if (AstUtil.IsExpressionWithTypeArguments(typeRefNode))
            {
                var expr = typeRefNode.Expression();
                if (!AstUtil.IsEntityNameExpression(expr) || AstUtil.IsOptionalChain(expr))
                {
                    error(expr, Diagnostics.A_class_can_only_implement_an_identifier_Slashqualified_name_with_optional_type_arguments);
                }
            }
            checkTypeReferenceNode(typeRefNode);
            var t = getReducedType(getTypeFromTypeNode(typeRefNode));
            if (!isErrorType(t))
            {
                if (isValidBaseType(t))
                {
                    var genericDiag = CoreUtil.IfElse(t.symbol != null && (t.symbol.Flags() & SymbolFlags.Class) != 0,
                        Diagnostics.Class_0_incorrectly_implements_class_1_Did_you_mean_to_extend_1_and_inherit_its_members_as_a_subclass,
                        Diagnostics.Class_0_incorrectly_implements_interface_1);
                    var baseWithThis = getTypeWithThisArgument(t, classType.AsInterfaceType().thisType, false);
                    if (!checkTypeAssignableTo(typeWithThis, baseWithThis, null, null))
                    {
                        issueMemberSpecificError(node, typeWithThis, baseWithThis, genericDiag);
                    }
                }
                else
                {
                    error(typeRefNode, Diagnostics.A_class_can_only_implement_an_object_type_or_intersection_of_object_types_with_statically_known_members);
                }
            }
        }
        checkIndexConstraints(classType, symbol, false /*isStaticIndex*/);
        checkIndexConstraints(staticType, symbol, true /*isStaticIndex*/);
        checkClassOrInterfaceForDuplicateIndexSignatures(node);
        checkPropertyInitialization(node);
    }

    internal void checkClassForStaticPropertyNameConflicts(Node node)
    {
        if (compilerOptions.GetUseDefineForClassFields())
        {
            return;
        }
        foreach (var member in node.Members() ?? [])
        {
            var memberNameNode = member.Name();
            var isStaticMember = AstUtil.IsStatic(member);
            if (isStaticMember && memberNameNode != null)
            {
                var (memberName, _) = getEffectivePropertyNameForPropertyNameNode(memberNameNode);
                switch (memberName)
                {
                    case "name":
                    case "length":
                    case "caller":
                    case "arguments":
                        error(
                            memberNameNode,
                            Diagnostics.Static_property_0_conflicts_with_built_in_property_Function_0_of_constructor_function_1,
                            memberName,
                            symbolToString(getSymbolOfDeclaration(node)));
                        break;
                }
            }
        }
    }

    // Check that type parameter lists are identical across multiple declarations
    internal void checkTypeParameterListsIdentical(Symbol symbol)
    {
        if (len(symbol.Declarations()) == 1)
        {
            return;
        }
        ref var links = ref declaredTypeLinks.Get(symbol);
        if (!links.typeParametersChecked)
        {
            links.typeParametersChecked = true;
            var declarations = getClassOrInterfaceDeclarationsOfSymbol(symbol);
            if (len(declarations) <= 1)
            {
                return;
            }
            var t = getDeclaredTypeOfSymbol(symbol);
            if (!areTypeParametersIdentical(declarations, t.AsInterfaceType().LocalTypeParameters(), n => n.TypeParameters()))
            {
                // Report an error on every conflicting declaration.
                var name = symbolToString(symbol);
                foreach (var declaration in declarations ?? [])
                {
                    error(declaration.Name(), Diagnostics.All_declarations_of_0_must_have_identical_type_parameters, name);
                }
            }
        }
    }

    internal Node[] getClassOrInterfaceDeclarationsOfSymbol(Symbol symbol)
    {
        return CoreUtil.Filter(symbol.Declarations(), d => AstUtil.IsClassDeclaration(d) || AstUtil.IsInterfaceDeclaration(d));
    }

    internal bool areTypeParametersIdentical(Node[] declarations, Type[] targetParameters, Func<Node, Node[]> getTypeParameterDeclarations)
    {
        var maxTypeArgumentCount = len(targetParameters);
        var minTypeArgumentCount = getMinTypeArgumentCount(targetParameters);
        foreach (var declaration in declarations ?? [])
        {
            // If this declaration has too few or too many type parameters, we report an error
            var sourceParameters = getTypeParameterDeclarations(declaration);
            if (len(sourceParameters) < minTypeArgumentCount || len(sourceParameters) > maxTypeArgumentCount)
            {
                return false;
            }
            for (var i = 0; i < len(sourceParameters); i++)
            {
                var source = sourceParameters[i];
                var target = targetParameters[i];
                // If the type parameter node does not have the same name as the resolved type
                // parameter at this position, we report an error.
                if (source.Name().Text() != target.symbol.Name())
                {
                    return false;
                }
                // If the type parameter node does not have an identical constraintNode as the resolved
                // type parameter at this position, we report an error.
                var constraintNode = source.AsTypeParameterDeclaration().Constraint;
                var targetConstraint = getConstraintOfTypeParameter(target);
                // relax check if later interface augmentation has no constraint, it's more broad and is OK to merge with
                // a more constrained interface (this could be generalized to a full hierarchy check, but that's maybe overkill)
                if (constraintNode != null && targetConstraint != null && !isTypeIdenticalTo(getTypeFromTypeNode(constraintNode), targetConstraint))
                {
                    return false;
                }
                // If the type parameter node has a default and it is not identical to the default
                // for the type parameter at this position, we report an error.
                var defaultNode = source.AsTypeParameterDeclaration().DefaultType;
                var targetDefault = getDefaultFromTypeParameter(target);
                if (defaultNode != null && targetDefault != null && !isTypeIdenticalTo(getTypeFromTypeNode(defaultNode), targetDefault))
                {
                    return false;
                }
            }
        }
        return true;
    }

    internal void checkBaseTypeAccessibility(Type t, Node node)
    {
        var signatures = getSignaturesOfType(t, SignatureKind.Construct);
        var accessibilityError = getConstructorAccessibilityError(node, signatures, ModifierFlags.Private);
        if (accessibilityError != null)
        {
            error(node, Diagnostics.Cannot_extend_a_class_0_Class_constructor_is_marked_as_private, getFullyQualifiedName(accessibilityError.declaringClass.symbol, null));
        }
    }

    internal void issueMemberSpecificError(Node node, Type typeWithThis, Type baseWithThis, Message broadDiag)
    {
        // iterate over all implemented properties and issue errors on each one which isn't compatible, rather than the class as a whole, if possible
        var issuedMemberError = false;
        foreach (var member in node.Members() ?? [])
        {
            if (AstUtil.IsStatic(member))
            {
                continue;
            }
            var declaredProp = getSymbolOfDeclaration(member);
            if (declaredProp != null && declaredProp.Name() != AstUtil.InternalSymbolNameComputed)
            {
                var prop = getPropertyOfType(typeWithThis, declaredProp.Name());
                var baseProp = getPropertyOfType(baseWithThis, declaredProp.Name());
                if (prop != null && baseProp != null)
                {
                    var diags = new List<Diagnostic>();
                    if (!checkTypeAssignableToEx(getTypeOfSymbol(prop), getTypeOfSymbol(baseProp), CoreUtil.OrElse(member.Name(), member), null /*headMessage*/, diags))
                    {
                        addDiagnostic(AstUtil.NewDiagnosticChain(diags[0], Diagnostics.Property_0_in_type_1_is_not_assignable_to_the_same_property_in_base_type_2, symbolToString(declaredProp), TypeToString(typeWithThis), TypeToString(baseWithThis)));
                        issuedMemberError = true;
                    }
                }
            }
        }
        if (!issuedMemberError)
        {
            // check again with diagnostics to generate a less-specific error
            checkTypeAssignableTo(typeWithThis, baseWithThis, CoreUtil.OrElse(node.Name(), node), broadDiag);
        }
    }
}

public static partial class CheckerUtil
{
    internal static bool isInstancePropertyWithInitializerOrPrivateIdentifierProperty(Node n) =>
        AstUtil.IsPrivateIdentifierClassElementDeclaration(n) || AstUtil.IsPropertyDeclaration(n) && !AstUtil.IsStatic(n) && n.Initializer() != null;

    internal static bool superCallIsRootLevelInConstructor(Node superCall, Node body)
    {
        var superCallParent = AstUtil.WalkUpParenthesizedExpressions(superCall.Parent);
        return AstUtil.IsExpressionStatement(superCallParent) && superCallParent.Parent == body;
    }

    internal static bool nodeImmediatelyReferencesSuperOrThis(Node node)
    {
        switch (node.Kind)
        {
            case Kind.SuperKeyword:
            case Kind.ThisKeyword:
                return true;
            case Kind.ArrowFunction:
            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.PropertyDeclaration:
                return false;
            case Kind.Block:
                switch (node.Parent.Kind)
                {
                    case Kind.Constructor:
                    case Kind.MethodDeclaration:
                    case Kind.GetAccessor:
                    case Kind.SetAccessor:
                        return false;
                }
                break;
        }
        return node.ForEachChild(nodeImmediatelyReferencesSuperOrThis);
    }
}
