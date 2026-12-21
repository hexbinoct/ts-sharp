// Ported from TypeScript v7.1.2: tsc/internal/checker/jsx.go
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
using TsSharp.Parsing;
using TsSharp.Scanning;
using static TsSharp.Checking.CheckerUtil;

namespace TsSharp.Checking;

public sealed partial class Checker
{
    internal Type checkJsxElement(Node node, CheckMode checkMode)
    {
        checkNodeDeferred(node);
        return getJsxElementTypeAt(node);
    }

    internal void checkJsxElementDeferred(Node node)
    {
        var jsxElement = node.AsJsxElement();
        checkJsxOpeningLikeElementOrOpeningFragment(jsxElement.OpeningElement);
        // Perform resolution on the closing tag so that rename/go to definition/etc work
        if (isJsxIntrinsicTagName(jsxElement.ClosingElement.TagName()))
        {
            getIntrinsicTagSymbol(jsxElement.ClosingElement);
        }
        else
        {
            checkExpression(jsxElement.ClosingElement.TagName());
        }
        checkJsxChildren(node, CheckMode.Normal);
    }

    internal Type checkJsxExpression(Node node, CheckMode checkMode)
    {
        checkGrammarJsxExpression(node.AsJsxExpression());
        if (node.Expression() == null)
        {
            return errorType;
        }
        var t = checkExpressionEx(node.Expression(), checkMode);
        if (node.AsJsxExpression().DotDotDotToken != null && t != anyType && !isArrayType(t))
        {
            error(node, Diagnostics.JSX_spread_child_must_be_an_array_type);
        }
        return t;
    }

    internal Type checkJsxSelfClosingElement(Node node, CheckMode checkMode)
    {
        checkNodeDeferred(node);
        return getJsxElementTypeAt(node);
    }

    internal void checkJsxSelfClosingElementDeferred(Node node) => checkJsxOpeningLikeElementOrOpeningFragment(node);

    internal Type checkJsxFragment(Node node)
    {
        checkJsxOpeningLikeElementOrOpeningFragment(node.AsJsxFragment().OpeningFragment);
        // by default, jsx:'react' will use jsxFactory = React.createElement and jsxFragmentFactory = React.Fragment
        // if jsxFactory compiler option is provided, ensure jsxFragmentFactory compiler option or @jsxFrag pragma is provided too
        var nodeSourceFile = AstUtil.GetSourceFileOfNode(node);
        if (compilerOptions.GetJSXTransformEnabled() && (compilerOptions.JsxFactory != "" || AstUtil.GetPragmaFromSourceFile(nodeSourceFile, "jsx") != null) && compilerOptions.JsxFragmentFactory == "" && AstUtil.GetPragmaFromSourceFile(nodeSourceFile, "jsxfrag") == null)
        {
            var message = CoreUtil.IfElse(compilerOptions.JsxFactory != "",
                Diagnostics.The_jsxFragmentFactory_compiler_option_must_be_provided_to_use_JSX_fragments_with_the_jsxFactory_compiler_option,
                Diagnostics.An_jsxFrag_pragma_is_required_when_using_an_jsx_pragma_with_JSX_fragments);
            error(node, message);
        }
        checkJsxChildren(node, CheckMode.Normal);
        var t = getJsxElementTypeAt(node);
        return CoreUtil.IfElse(isErrorType(t), anyType, t);
    }

    internal Type checkJsxAttributes(Node node, CheckMode checkMode)
    {
        checkNodeDeferred(node);
        return createJsxAttributesTypeFromAttributesProperty(node.Parent, checkMode);
    }

    internal void checkJsxOpeningLikeElementOrOpeningFragment(Node node)
    {
        var isNodeOpeningLikeElement = AstUtil.IsJsxOpeningLikeElement(node);
        if (isNodeOpeningLikeElement)
        {
            checkGrammarJsxElement(node);
        }
        checkJsxPreconditions(node);
        markJsxAliasReferenced(node);
        var sig = getResolvedSignature(node, null, CheckMode.Normal);
        checkDeprecatedSignature(sig, node);
        if (isNodeOpeningLikeElement)
        {
            var elementTypeConstraint = getJsxElementTypeTypeAt(node);
            if (elementTypeConstraint != null)
            {
                var tagName = node.TagName();
                Type tagType;
                if (isJsxIntrinsicTagName(tagName))
                {
                    tagType = getStringLiteralType(tagName.Text());
                }
                else
                {
                    tagType = checkExpression(tagName);
                }
                var diags = new List<Diagnostic>();
                if (!checkTypeRelatedToEx(tagType, elementTypeConstraint, assignableRelation, tagName, Diagnostics.Its_type_0_is_not_a_valid_JSX_element_type, diags))
                {
                    addDiagnostic(AstUtil.NewDiagnosticChain(diags[0], Diagnostics.X_0_cannot_be_used_as_a_JSX_component, ScannerUtil.GetTextOfNode(tagName)));
                }
            }
            else
            {
                checkJsxReturnAssignableToAppropriateBound(getJsxReferenceKind(node), getReturnTypeOfSignature(sig), node);
            }
        }
    }

    internal void checkJsxPreconditions(Node errorNode)
    {
        // Preconditions for using JSX
        if (compilerOptions.Jsx == JsxEmit.None)
        {
            error(errorNode, Diagnostics.Cannot_use_JSX_unless_the_jsx_flag_is_provided);
        }
        if (noImplicitAny && getJsxElementTypeAt(errorNode) == null)
        {
            error(errorNode, Diagnostics.JSX_element_implicitly_has_type_any_because_the_global_type_JSX_Element_does_not_exist);
        }
    }

    internal void checkJsxReturnAssignableToAppropriateBound(JsxReferenceKind refKind, Type elemInstanceType, Node openingLikeElement)
    {
        var diags = new List<Diagnostic>();
        switch (refKind)
        {
            case JsxReferenceKind.Function:
            {
                var sfcReturnConstraint = getJsxStatelessElementTypeAt(openingLikeElement);
                if (sfcReturnConstraint != null)
                {
                    checkTypeRelatedToEx(elemInstanceType, sfcReturnConstraint, assignableRelation, openingLikeElement.TagName(), Diagnostics.Its_return_type_0_is_not_a_valid_JSX_element, diags);
                }
                break;
            }
            case JsxReferenceKind.Component:
            {
                var classConstraint = getJsxElementClassTypeAt(openingLikeElement);
                if (classConstraint != null)
                {
                    // Issue an error if this return type isn't assignable to JSX.ElementClass, failing that
                    checkTypeRelatedToEx(elemInstanceType, classConstraint, assignableRelation, openingLikeElement.TagName(), Diagnostics.Its_instance_type_0_is_not_a_valid_JSX_element, diags);
                }
                break;
            }
            default:
            {
                var sfcReturnConstraint = getJsxStatelessElementTypeAt(openingLikeElement);
                var classConstraint = getJsxElementClassTypeAt(openingLikeElement);
                if (sfcReturnConstraint == null || classConstraint == null)
                {
                    return;
                }
                var combined = getUnionType([sfcReturnConstraint, classConstraint]);
                checkTypeRelatedToEx(elemInstanceType, combined, assignableRelation, openingLikeElement.TagName(), Diagnostics.Its_element_type_0_is_not_a_valid_JSX_element, diags);
                break;
            }
        }
        if (diags.Count != 0)
        {
            addDiagnostic(AstUtil.NewDiagnosticChain(diags[0], Diagnostics.X_0_cannot_be_used_as_a_JSX_component, ScannerUtil.GetTextOfNode(openingLikeElement.TagName())));
        }
    }

    internal Type[] inferJsxTypeArguments(Node node, Signature signature, CheckMode checkMode, InferenceContext context)
    {
        var paramType = getEffectiveFirstArgumentForJsxSignature(signature, node);
        var checkAttrType = checkExpressionWithContextualType(node.Attributes(), paramType, context, checkMode);
        inferTypes(context.inferences, checkAttrType, paramType, InferencePriority.None, false);
        return getInferredTypes(context);
    }

    internal Type getContextualTypeForJsxExpression(Node node, ContextFlags contextFlags)
    {
        if (AstUtil.IsJsxAttributeLike(node.Parent))
        {
            return getContextualType(node, contextFlags);
        }
        if (AstUtil.IsJsxElement(node.Parent))
        {
            return getContextualTypeForChildJsxExpression(node.Parent, node, contextFlags);
        }
        return null;
    }

    internal Type getContextualTypeForJsxAttribute(Node attribute, ContextFlags contextFlags)
    {
        // When we trying to resolve JsxOpeningLikeElement as a stateless function element, we will already give its attributes a contextual type
        // which is a type of the parameter of the signature we are trying out.
        // If there is no contextual type (e.g. we are trying to resolve stateful component), get attributes type from resolving element's tagName
        if (AstUtil.IsJsxAttribute(attribute))
        {
            var attributesType = getApparentTypeOfContextualType(attribute.Parent, contextFlags);
            if (attributesType == null || IsTypeAny(attributesType))
            {
                return null;
            }
            return getTypeOfPropertyOfContextualType(attributesType, attribute.Name().Text());
        }
        return getContextualType(attribute.Parent, contextFlags);
    }

    internal Type getContextualJsxElementAttributesType(Node node, ContextFlags contextFlags)
    {
        if (AstUtil.IsJsxOpeningElement(node) && contextFlags != ContextFlags.IgnoreNodeInferences)
        {
            var index = findContextualNode(node.Parent, contextFlags == ContextFlags.None);
            if (index >= 0)
            {
                // Contextually applied type is moved from attributes up to the outer jsx attributes so when walking up from the children they get hit
                // _However_ to hit them from the _attributes_ we must look for them here; otherwise we'll used the declared type
                // (as below) instead!
                return contextualInfos[index].t;
            }
        }
        return getContextualTypeForArgumentAtIndex(node, 0);
    }

    internal Type getContextualTypeForChildJsxExpression(Node node, Node child, ContextFlags contextFlags)
    {
        var attributesType = getApparentTypeOfContextualType(node.AsJsxElement().OpeningElement.Attributes(), contextFlags);
        // JSX expression is in children of JSX Element, we will look for an "children" attribute (we get the name from JSX.ElementAttributesProperty)
        var jsxChildrenPropertyName = getJsxElementChildrenPropertyName(getJsxNamespaceAt(node));
        if (!(attributesType != null && !IsTypeAny(attributesType) && jsxChildrenPropertyName != AstUtil.InternalSymbolNameMissing && jsxChildrenPropertyName != ""))
        {
            return null;
        }
        var realChildren = AstUtil.GetSemanticJsxChildren(node.Children().Nodes);
        var childIndex = CoreUtil.FindIndex(realChildren, n => n == child);
        var childFieldType = getTypeOfPropertyOfContextualType(attributesType, jsxChildrenPropertyName);
        if (childFieldType == null)
        {
            return null;
        }
        if (len(realChildren) == 1)
        {
            return childFieldType;
        }
        return mapTypeEx(childFieldType, t =>
        {
            if (isArrayLikeType(t))
            {
                return getIndexedAccessType(t, getNumberLiteralType((Number)childIndex));
            }
            return t;
        }, true /*noReductions*/);
    }

    internal Type discriminateContextualTypeByJSXAttributes(Node node, Type contextualType)
    {
        var key = new DiscriminatedContextualTypeKey { nodeId = AstUtil.GetNodeId(node), typeId = contextualType.id };
        var discriminatedCached = discriminatedContextualTypes.GetValueOrDefault(key);
        if (discriminatedCached != null)
        {
            return discriminatedCached;
        }
        var jsxChildrenPropertyName = getJsxElementChildrenPropertyName(getJsxNamespaceAt(node));
        var discriminantProperties = CoreUtil.Filter(node.Properties(), p =>
        {
            var symbol = p.Symbol();
            if (symbol == null || !AstUtil.IsJsxAttribute(p))
            {
                return false;
            }
            var initializer = p.Initializer();
            return (initializer == null || isPossiblyDiscriminantValue(initializer)) && isDiscriminantProperty(contextualType, symbol.Name());
        });
        var discriminantMembers = CoreUtil.Filter(getPropertiesOfType(contextualType), s =>
        {
            if ((s.Flags() & SymbolFlags.Optional) == 0 || node.Symbol() == null)
            {
                return false;
            }
            var element = node.Parent.Parent;
            if (s.Name() == jsxChildrenPropertyName && AstUtil.IsJsxElement(element) && len(AstUtil.GetSemanticJsxChildren(element.Children().Nodes)) != 0)
            {
                return false;
            }
            return node.Symbol().Members().Get(s.Name()) == null && isDiscriminantProperty(contextualType, s.Name());
        });
        var discriminator = new ObjectLiteralDiscriminator { c = this, props = discriminantProperties, members = discriminantMembers };
        var discriminated = discriminateTypeByDiscriminableItems(contextualType, discriminator);
        discriminatedContextualTypes[key] = discriminated;
        return discriminated;
    }
}

public sealed partial class Checker
{
    internal bool elaborateJsxComponents(Node node, Type source, Type target, Relation relation, List<Diagnostic> diagnosticOutput)
    {
        var reportedError = false;
        foreach (var prop in node.Properties() ?? [])
        {
            if (!AstUtil.IsJsxSpreadAttribute(prop) && !isHyphenatedJsxName(prop.Name().Text()))
            {
                var nameType = getStringLiteralType(prop.Name().Text());
                if (nameType != null && (nameType.flags & TypeFlags.Never) == 0)
                {
                    reportedError = elaborateElement(source, target, relation, prop.Name(), prop.Initializer(), nameType, null, null, diagnosticOutput) || reportedError;
                }
            }
        }
        if (AstUtil.IsJsxOpeningElement(node.Parent) && AstUtil.IsJsxElement(node.Parent.Parent))
        {
            var containingElement = node.Parent.Parent; // Containing JSXElement
            var childrenPropName = getJsxElementChildrenPropertyName(getJsxNamespaceAt(node));
            if (childrenPropName == AstUtil.InternalSymbolNameMissing)
            {
                childrenPropName = "children";
            }
            var childrenNameType = getStringLiteralType(childrenPropName);
            var childrenTargetType = getIndexedAccessType(target, childrenNameType);
            var validChildren = AstUtil.GetSemanticJsxChildren(containingElement.Children().Nodes);
            if (len(validChildren) == 0)
            {
                return reportedError;
            }
            var moreThanOneRealChildren = len(validChildren) > 1;
            Type arrayLikeTargetParts;
            Type nonArrayLikeTargetParts;
            var iterableType = getGlobalIterableType();
            if (iterableType != emptyGenericType)
            {
                var anyIterable = createIterableType(anyType);
                arrayLikeTargetParts = filterType(childrenTargetType, t => isTypeAssignableTo(t, anyIterable));
                nonArrayLikeTargetParts = filterType(childrenTargetType, t => !isTypeAssignableTo(t, anyIterable));
            }
            else
            {
                arrayLikeTargetParts = filterType(childrenTargetType, isArrayOrTupleLikeType);
                nonArrayLikeTargetParts = filterType(childrenTargetType, t => !isArrayOrTupleLikeType(t));
            }
            Message invalidTextDiagnostic = null;
            object[] invalidTextDiagnosticArgs = null;
            (Message, object[]) getInvalidTextualChildDiagnostic()
            {
                if (invalidTextDiagnostic == null)
                {
                    var tagNameText = ScannerUtil.GetTextOfNode(node.Parent.TagName());
                    invalidTextDiagnostic = Diagnostics.X_0_components_don_t_accept_text_as_child_elements_Text_in_JSX_has_the_type_string_but_the_expected_type_of_1_is_2;
                    invalidTextDiagnosticArgs = [tagNameText, childrenPropName, TypeToString(childrenTargetType)];
                }
                return (invalidTextDiagnostic, invalidTextDiagnosticArgs);
            }
            if (moreThanOneRealChildren)
            {
                if (arrayLikeTargetParts != neverType)
                {
                    var realSource = createTupleType(checkJsxChildren(containingElement, CheckMode.Normal));
                    var children = generateJsxChildren(containingElement, getInvalidTextualChildDiagnostic);
                    reportedError = elaborateIterableOrArrayLikeTargetElementwise(children, realSource, arrayLikeTargetParts, relation, diagnosticOutput) || reportedError;
                }
                else if (!isTypeRelatedTo(getIndexedAccessType(source, childrenNameType), childrenTargetType, relation))
                {
                    // arity mismatch
                    var diag = error(containingElement.AsJsxElement().OpeningElement.TagName(), Diagnostics.This_JSX_tag_s_0_prop_expects_a_single_child_of_type_1_but_multiple_children_were_provided, childrenPropName, TypeToString(childrenTargetType));
                    reportDiagnostic(diag, diagnosticOutput);
                    reportedError = true;
                }
            }
            else
            {
                if (nonArrayLikeTargetParts != neverType)
                {
                    var child = validChildren[0];
                    var e = getElaborationElementForJsxChild(child, childrenNameType, getInvalidTextualChildDiagnostic);
                    if (e.errorNode != null)
                    {
                        reportedError = elaborateElement(source, target, relation, e.errorNode, e.innerExpression, e.nameType, null, e.createDiagnostic, diagnosticOutput) || reportedError;
                    }
                }
                else if (!isTypeRelatedTo(getIndexedAccessType(source, childrenNameType), childrenTargetType, relation))
                {
                    // arity mismatch
                    var diag = error(containingElement.AsJsxElement().OpeningElement.TagName(), Diagnostics.This_JSX_tag_s_0_prop_expects_type_1_which_requires_multiple_children_but_only_a_single_child_was_provided, childrenPropName, TypeToString(childrenTargetType));
                    reportDiagnostic(diag, diagnosticOutput);
                    reportedError = true;
                }
            }
        }
        return reportedError;
    }

    internal IEnumerable<JsxElaborationElement> generateJsxChildren(Node node, Func<(Message, object[])> getInvalidTextDiagnostic)
    {
        var memberOffset = 0;
        var children = node.Children().Nodes;
        for (var i = 0; i < len(children); i++)
        {
            var child = children[i];
            var nameType = getNumberLiteralType((Number)(i - memberOffset));
            var e = getElaborationElementForJsxChild(child, nameType, getInvalidTextDiagnostic);
            if (e.errorNode != null)
            {
                yield return e;
            }
            else
            {
                memberOffset++;
            }
        }
    }

    internal JsxElaborationElement getElaborationElementForJsxChild(Node child, Type nameType, Func<(Message, object[])> getInvalidTextDiagnostic)
    {
        switch (child.Kind)
        {
            case Kind.JsxExpression:
                // child is of the type of the expression
                return new JsxElaborationElement { errorNode = child, innerExpression = child.Expression(), nameType = nameType };
            case Kind.JsxText:
                if (child.AsJsxText().ContainsOnlyTriviaWhiteSpaces)
                {
                    // Whitespace only jsx text isn't real jsx text
                    return default;
                }
                // child is a string
                return new JsxElaborationElement
                {
                    errorNode = child,
                    innerExpression = null,
                    nameType = nameType,
                    createDiagnostic = prop =>
                    {
                        var (errorMessage, errorArgs) = getInvalidTextDiagnostic();
                        return NewDiagnosticForNode(prop, errorMessage, errorArgs);
                    },
                };
            case Kind.JsxElement:
            case Kind.JsxSelfClosingElement:
            case Kind.JsxFragment:
                // child is of type JSX.Element
                return new JsxElaborationElement { errorNode = child, innerExpression = child, nameType = nameType };
        }
        throw new InvalidOperationException("Unhandled case in getElaborationElementForJsxChild");
    }

    internal bool elaborateIterableOrArrayLikeTargetElementwise(IEnumerable<JsxElaborationElement> iterator, Type source, Type target, Relation relation, List<Diagnostic> diagnosticOutput)
    {
        var tupleOrArrayLikeTargetParts = filterType(target, isArrayOrTupleLikeType);
        var nonTupleOrArrayLikeTargetParts = filterType(target, t => !isArrayOrTupleLikeType(t));
        // If `nonTupleOrArrayLikeTargetParts` is not `never`, then that should mean `Iterable` is defined.
        Type iterationType = null;
        if (nonTupleOrArrayLikeTargetParts != neverType)
        {
            iterationType = getIterationTypeOfIterable(IterationUse.ForOf, IterationTypeKind.Yield, nonTupleOrArrayLikeTargetParts, null /*errorNode*/);
        }
        var reportedError = false;
        foreach (var e in iterator)
        {
            var prop = e.errorNode;
            var next = e.innerExpression;
            var nameType = e.nameType;
            var targetPropType = iterationType;
            Type targetIndexedPropType = null;
            if (tupleOrArrayLikeTargetParts != neverType)
            {
                targetIndexedPropType = getBestMatchIndexedAccessTypeOrUndefined(source, tupleOrArrayLikeTargetParts, nameType);
            }
            if (targetIndexedPropType != null && (targetIndexedPropType.flags & TypeFlags.IndexedAccess) == 0)
            {
                if (iterationType != null)
                {
                    targetPropType = getUnionType([iterationType, targetIndexedPropType]);
                }
                else
                {
                    targetPropType = targetIndexedPropType;
                }
            }
            if (targetPropType == null)
            {
                continue;
            }
            var sourcePropType = getIndexedAccessTypeOrUndefined(source, nameType, AccessFlags.None, null, null);
            if (sourcePropType == null)
            {
                continue;
            }
            var propName = getPropertyNameFromIndex(nameType, null /*accessNode*/);
            if (!checkTypeRelatedTo(sourcePropType, targetPropType, relation, null /*errorNode*/))
            {
                var elaborated = next != null && elaborateError(next, sourcePropType, targetPropType, relation, null /*headMessage*/, diagnosticOutput);
                reportedError = true;
                if (!elaborated)
                {
                    // Issue error on the prop itself, since the prop couldn't elaborate the error. Use the expression type, if available.
                    var specificSource = sourcePropType;
                    if (next != null)
                    {
                        specificSource = checkExpressionForMutableLocationWithContextualType(next, sourcePropType);
                    }
                    if (e.createDiagnostic != null)
                    {
                        // Use the custom diagnostic factory if provided (e.g., for JSX text children with dynamic error messages)
                        reportDiagnostic(e.createDiagnostic(prop), diagnosticOutput);
                    }
                    else if (exactOptionalPropertyTypes && isExactOptionalPropertyMismatch(specificSource, targetPropType))
                    {
                        var diag = createDiagnosticForNode(prop, Diagnostics.Type_0_is_not_assignable_to_type_1_with_exactOptionalPropertyTypes_Colon_true_Consider_adding_undefined_to_the_type_of_the_target, TypeToString(specificSource), TypeToString(targetPropType));
                        reportDiagnostic(diag, diagnosticOutput);
                    }
                    else
                    {
                        var targetIsOptional = propName != AstUtil.InternalSymbolNameMissing && ((getPropertyOfType(tupleOrArrayLikeTargetParts, propName) ?? unknownSymbol).Flags() & SymbolFlags.Optional) != 0;
                        var sourceIsOptional = propName != AstUtil.InternalSymbolNameMissing && ((getPropertyOfType(source, propName) ?? unknownSymbol).Flags() & SymbolFlags.Optional) != 0;
                        targetPropType = removeMissingType(targetPropType, targetIsOptional);
                        sourcePropType = removeMissingType(sourcePropType, targetIsOptional && sourceIsOptional);
                        var result = checkTypeRelatedToEx(specificSource, targetPropType, relation, prop, null, diagnosticOutput);
                        if (result && specificSource != sourcePropType)
                        {
                            // If for whatever reason the expression type doesn't yield an error, make sure we still issue an error on the sourcePropType
                            checkTypeRelatedToEx(sourcePropType, targetPropType, relation, prop, null, diagnosticOutput);
                        }
                    }
                }
            }
        }
        return reportedError;
    }

    internal Symbol getSuggestedSymbolForNonexistentJSXAttribute(string name, Type containingType)
    {
        var properties = getPropertiesOfType(containingType);
        Symbol jsxSpecific = null;
        switch (name)
        {
            case "for":
                jsxSpecific = CoreUtil.Find(properties, x => AstUtil.SymbolName(x) == "htmlFor");
                break;
            case "class":
                jsxSpecific = CoreUtil.Find(properties, x => AstUtil.SymbolName(x) == "className");
                break;
        }
        if (jsxSpecific != null)
        {
            return jsxSpecific;
        }
        return getSpellingSuggestionForName(name, properties ?? [], SymbolFlags.Value);
    }

    internal Type getJSXFragmentType(Node node)
    {
        // An opening fragment is required in order for `getJsxNamespace` to give the fragment factory
        var links = sourceFileLinks.Get(AstUtil.GetSourceFileOfNode(node));
        if (links.jsxFragmentType != null)
        {
            return links.jsxFragmentType;
        }
        var jsxFragmentFactoryName = getJsxNamespace(node);
        // #38720/60122, allow null as jsxFragmentFactory
        var shouldResolveFactoryReference = (compilerOptions.Jsx == JsxEmit.React || compilerOptions.JsxFragmentFactory != "") && jsxFragmentFactoryName != "null";
        if (!shouldResolveFactoryReference)
        {
            links.jsxFragmentType = anyType;
            return links.jsxFragmentType;
        }
        var jsxFactorySymbol = getJsxNamespaceContainerForImplicitImport(node);
        if (jsxFactorySymbol == null)
        {
            var shouldModuleRefErr = compilerOptions.Jsx != JsxEmit.Preserve && compilerOptions.Jsx != JsxEmit.ReactNative;
            var flags = SymbolFlags.Value;
            if (!shouldModuleRefErr)
            {
                flags &= ~SymbolFlags.Enum;
            }
            jsxFactorySymbol = resolveName(node, jsxFragmentFactoryName, flags, Diagnostics.Using_JSX_fragments_requires_fragment_factory_0_to_be_in_scope_but_it_could_not_be_found, true /*isUse*/, false /*excludeGlobals*/);
        }
        if (jsxFactorySymbol == null)
        {
            links.jsxFragmentType = errorType;
            return links.jsxFragmentType;
        }
        if (jsxFactorySymbol.Name() == ReactNames.Fragment)
        {
            links.jsxFragmentType = getTypeOfSymbol(jsxFactorySymbol);
            return links.jsxFragmentType;
        }
        var resolvedAlias = jsxFactorySymbol;
        if ((jsxFactorySymbol.Flags() & SymbolFlags.Alias) != 0)
        {
            resolvedAlias = resolveAlias(jsxFactorySymbol);
        }

        var reactExports = getExportsOfSymbol(resolvedAlias);
        var typeSymbol = getSymbol(reactExports, ReactNames.Fragment, SymbolFlags.BlockScopedVariable);
        if (typeSymbol != null)
        {
            links.jsxFragmentType = getTypeOfSymbol(typeSymbol);
        }
        else
        {
            links.jsxFragmentType = errorType;
        }
        return links.jsxFragmentType;
    }

    internal Signature resolveJsxOpeningLikeElement(Node node, List<Signature> candidatesOutArray, CheckMode checkMode)
    {
        var isJsxOpenFragment = AstUtil.IsJsxOpeningFragment(node);
        Type exprTypes;
        if (!isJsxOpenFragment)
        {
            if (isJsxIntrinsicTagName(node.TagName()))
            {
                var result = getIntrinsicAttributesTypeFromJsxOpeningLikeElement(node);
                var fakeSignature = createSignatureForJSXIntrinsic(node, result);
                checkTypeAssignableToAndOptionallyElaborate(checkExpressionWithContextualType(node.Attributes(), getEffectiveFirstArgumentForJsxSignature(fakeSignature, node), null /*inferenceContext*/, CheckMode.Normal), result, node.TagName(), node.Attributes(), null, null);
                var typeArguments = node.TypeArguments();
                if (len(typeArguments) != 0)
                {
                    checkSourceElements(typeArguments);
                    var sourceFile = AstUtil.GetSourceFileOfNode(node);
                    var typeArgumentList = node.TypeArgumentList();
                    var loc = CoreUtil.NewTextRange(ScannerUtil.SkipTrivia(sourceFile.Text(), typeArgumentList.Loc.Pos), typeArgumentList.Loc.End);
                    addDiagnostic(AstUtil.NewDiagnostic(sourceFile, loc, Diagnostics.Expected_0_type_arguments_but_got_1, 0, len(typeArguments)));
                }
                return fakeSignature;
            }
            exprTypes = checkExpression(node.TagName());
        }
        else
        {
            exprTypes = getJSXFragmentType(node);
        }
        var apparentType = getApparentType(exprTypes);
        if (isErrorType(apparentType))
        {
            return resolveErrorCall(node);
        }
        var signatures = getUninstantiatedJsxSignaturesOfType(exprTypes, node);
        if (isUntypedFunctionCall(exprTypes, apparentType, len(signatures), 0 /*constructSignatures*/))
        {
            return resolveUntypedCall(node);
        }
        if (len(signatures) == 0)
        {
            // We found no signatures at all, which is an error
            if (isJsxOpenFragment)
            {
                error(node, Diagnostics.JSX_element_type_0_does_not_have_any_construct_or_call_signatures, ScannerUtil.GetTextOfNode(node));
            }
            else
            {
                error(node.TagName(), Diagnostics.JSX_element_type_0_does_not_have_any_construct_or_call_signatures, ScannerUtil.GetTextOfNode(node.TagName()));
            }
            return resolveErrorCall(node);
        }
        return resolveCall(node, signatures, candidatesOutArray, checkMode, SignatureFlags.None, null);
    }
}

public sealed partial class Checker
{
    // Check if the given signature can possibly be a signature called by the JSX opening-like element.
    // @param node a JSX opening-like element we are trying to figure its call signature
    // @param signature a candidate signature we are trying whether it is a call signature
    // @param relation a relationship to check parameter and argument type
    internal bool checkApplicableSignatureForJsxCallLikeElement(Node node, Signature signature, Relation relation, CheckMode checkMode, bool reportErrors, List<Diagnostic> diagnosticOutput)
    {
        // Stateless function components can have maximum of three arguments: "props", "context", and "updater".
        // However "context" and "updater" are implicit and can't be specify by users. Only the first parameter, props,
        // can be specified by users through attributes property.
        var paramType = getEffectiveFirstArgumentForJsxSignature(signature, node);
        Type attributesType;
        if (AstUtil.IsJsxOpeningFragment(node))
        {
            attributesType = createJsxAttributesTypeFromAttributesProperty(node, CheckMode.Normal);
        }
        else
        {
            attributesType = checkExpressionWithContextualType(node.Attributes(), paramType, null /*inferenceContext*/, checkMode);
        }
        Type checkAttributesType;
        bool checkTagNameDoesNotExpectTooManyArguments()
        {
            if (getJsxNamespaceContainerForImplicitImport(node) != null)
            {
                return true; // factory is implicitly jsx/jsxdev - assume it fits the bill, since we don't strongly look for the jsx/jsxs/jsxDEV factory APIs anywhere else (at least not yet)
            }
            // We assume fragments have the correct arity since the node does not have attributes
            Type tagType = null;
            if ((AstUtil.IsJsxOpeningElement(node) || AstUtil.IsJsxSelfClosingElement(node)) && !(isJsxIntrinsicTagName(node.TagName()) || AstUtil.IsJsxNamespacedName(node.TagName())))
            {
                tagType = checkExpression(node.TagName());
            }
            if (tagType == null)
            {
                return true;
            }
            var tagCallSignatures = getSignaturesOfType(tagType, SignatureKind.Call);
            if (len(tagCallSignatures) == 0)
            {
                return true;
            }
            var factory = getJsxFactoryEntity(node);
            if (factory == null)
            {
                return true;
            }
            var factorySymbol = resolveEntityName(factory, SymbolFlags.Value, true /*ignoreErrors*/, false /*dontResolveAlias*/, node);
            if (factorySymbol == null)
            {
                return true;
            }

            var factoryType = getTypeOfSymbol(factorySymbol);
            var callSignatures = getSignaturesOfType(factoryType, SignatureKind.Call);
            if (len(callSignatures) == 0)
            {
                return true;
            }
            var hasFirstParamSignatures = false;
            var maxParamCount = 0;
            // Check that _some_ first parameter expects a FC-like thing, and that some overload of the SFC expects an acceptable number of arguments
            foreach (var sig in callSignatures)
            {
                var firstparam = getTypeAtPosition(sig, 0);
                var signaturesOfParam = getSignaturesOfType(firstparam, SignatureKind.Call);
                if (len(signaturesOfParam) == 0)
                {
                    continue;
                }
                foreach (var paramSig in signaturesOfParam)
                {
                    hasFirstParamSignatures = true;
                    if (hasEffectiveRestParameter(paramSig))
                    {
                        return true; // some signature has a rest param, so function components can have an arbitrary number of arguments
                    }
                    var paramCount = getParameterCount(paramSig);
                    if (paramCount > maxParamCount)
                    {
                        maxParamCount = paramCount;
                    }
                }
            }
            if (!hasFirstParamSignatures)
            {
                // Not a single signature had a first parameter which expected a signature - for back compat, and
                // to guard against generic factories which won't have signatures directly, do not error
                return true;
            }
            var absoluteMinArgCount = int.MaxValue;
            foreach (var tagSig in tagCallSignatures)
            {
                var tagRequiredArgCount = getMinArgumentCount(tagSig);
                if (tagRequiredArgCount < absoluteMinArgCount)
                {
                    absoluteMinArgCount = tagRequiredArgCount;
                }
            }
            if (absoluteMinArgCount <= maxParamCount)
            {
                return true; // some signature accepts the number of arguments the function component provides
            }
            if (reportErrors)
            {
                var tagName = node.TagName();
                // We will not report errors in this function for fragments, since we do not check them in this function
                var diag = NewDiagnosticForNode(tagName, Diagnostics.Tag_0_expects_at_least_1_arguments_but_the_JSX_factory_2_provides_at_most_3, entityNameToString(tagName), absoluteMinArgCount, entityNameToString(factory), maxParamCount);
                var tagNameSymbol = getSymbolAtLocation(tagName, false);
                if (tagNameSymbol != null && tagNameSymbol.ValueDeclaration() != null)
                {
                    diag.AddRelatedInfo(NewDiagnosticForNode(tagNameSymbol.ValueDeclaration(), Diagnostics.X_0_is_declared_here, entityNameToString(tagName)));
                }
                reportDiagnostic(diag, diagnosticOutput);
            }
            return false;
        }
        if ((checkMode & CheckMode.SkipContextSensitive) != 0)
        {
            checkAttributesType = getRegularTypeOfObjectLiteral(attributesType);
        }
        else
        {
            checkAttributesType = attributesType;
        }
        if (!checkTagNameDoesNotExpectTooManyArguments())
        {
            return false;
        }
        Node errorNode = null;
        if (reportErrors)
        {
            if (AstUtil.IsJsxOpeningFragment(node))
            {
                errorNode = node;
            }
            else
            {
                errorNode = node.TagName();
            }
        }
        Node attributes = null;
        if (!AstUtil.IsJsxOpeningFragment(node))
        {
            attributes = node.Attributes();
        }
        return checkTypeRelatedToAndOptionallyElaborate(checkAttributesType, paramType, relation, errorNode, attributes, null, diagnosticOutput);
    }

    // Get attributes type of the JSX opening-like element. The result is from resolving "attributes" property of the opening-like element.
    //
    // @param openingLikeElement a JSX opening-like element
    // @param filter a function to remove attributes that will not participate in checking whether attributes are assignable
    // @return an anonymous type (similar to the one returned by checkObjectLiteral) in which its properties are attributes property.
    // @remarks Because this function calls getSpreadType, it needs to use the same checks as checkObjectLiteral,
    // which also calls getSpreadType.
    internal Type createJsxAttributesTypeFromAttributesProperty(Node openingLikeElement, CheckMode checkMode)
    {
        SymbolTable allAttributesTable = null;
        if (strictNullChecks)
        {
            allAttributesTable = AstUtil.NewSymbolTable();
        }
        var attributesTable = AstUtil.NewSymbolTable();
        Symbol attributesSymbol = null;
        var attributeParent = openingLikeElement;
        var spread = emptyJsxObjectType;
        var hasSpreadAnyType = false;
        Type typeToIntersect = null;
        var explicitlySpecifyChildrenAttribute = false;
        var objectFlags = ObjectFlags.JsxAttributes;
        Type createJsxAttributesType()
        {
            objectFlags |= ObjectFlags.FreshLiteral;
            var result = newAnonymousType(attributesSymbol, attributesTable, null, null, null);
            result.objectFlags |= objectFlags | ObjectFlags.ObjectLiteral | ObjectFlags.ContainsObjectOrArrayLiteral;
            return result;
        }
        var jsxChildrenPropertyName = getJsxElementChildrenPropertyName(getJsxNamespaceAt(openingLikeElement));
        var isJsxOpenFragment = AstUtil.IsJsxOpeningFragment(openingLikeElement);
        if (!isJsxOpenFragment)
        {
            var attributes = openingLikeElement.Attributes();
            attributesSymbol = attributes.Symbol();
            attributeParent = attributes;
            var contextualType = getContextualType(attributes, ContextFlags.None);
            // Create anonymous type from given attributes symbol table.
            // @param symbol a symbol of JsxAttributes containing attributes corresponding to attributesTable
            // @param attributesTable a symbol table of attributes property
            foreach (var attributeDecl in attributes.Properties() ?? [])
            {
                var member = attributeDecl.Symbol();
                if (AstUtil.IsJsxAttribute(attributeDecl))
                {
                    var exprType = checkJsxAttribute(attributeDecl, checkMode);
                    objectFlags |= exprType.objectFlags & ObjectFlags.PropagatingFlags;
                    var attributeSymbol = newSymbol(SymbolFlags.Property | member.Flags(), member.Name());
                    attributeSymbol.SetDeclarations(member.Declarations());
                    attributeSymbol.SetParent(member.Parent());
                    if (member.ValueDeclaration() != null)
                    {
                        attributeSymbol.SetValueDeclaration(member.ValueDeclaration());
                    }
                    var links = valueSymbolLinks.Get(attributeSymbol);
                    links.resolvedType = exprType;
                    links.target = member;
                    attributesTable.Set(attributeSymbol.Name(), attributeSymbol);
                    if (allAttributesTable != null)
                    {
                        allAttributesTable.Set(attributeSymbol.Name(), attributeSymbol);
                    }
                    if (attributeDecl.Name().Text() == jsxChildrenPropertyName)
                    {
                        explicitlySpecifyChildrenAttribute = true;
                    }
                    if (contextualType != null && (checkMode & CheckMode.Inferential) != 0 && (checkMode & CheckMode.SkipContextSensitive) == 0 && isContextSensitive(attributeDecl))
                    {
                        var inferenceContext = getInferenceContext(attributes);
                        Debug.Assert(inferenceContext != null);
                        // In CheckMode.Inferential we should always have an inference context
                        var inferenceNode = attributeDecl.Initializer().Expression();
                        addIntraExpressionInferenceSite(inferenceContext, inferenceNode, exprType);
                    }
                }
                else
                {
                    Debug.Assert(attributeDecl.Kind == Kind.JsxSpreadAttribute);
                    if (attributesTable.Len() != 0)
                    {
                        spread = getSpreadType(spread, createJsxAttributesType(), attributesSymbol, objectFlags, false /*readonly*/);
                        attributesTable = AstUtil.NewSymbolTable();
                    }
                    var exprType = getReducedType(checkExpressionEx(attributeDecl.Expression(), checkMode & CheckMode.Inferential));
                    if (IsTypeAny(exprType))
                    {
                        hasSpreadAnyType = true;
                    }
                    if (isValidSpreadType(exprType))
                    {
                        spread = getSpreadType(spread, exprType, attributesSymbol, objectFlags, false /*readonly*/);
                        if (allAttributesTable != null)
                        {
                            checkSpreadPropOverrides(exprType, allAttributesTable, attributeDecl);
                        }
                    }
                    else
                    {
                        error(attributeDecl.Expression(), Diagnostics.Spread_types_may_only_be_created_from_object_types);
                        if (typeToIntersect != null)
                        {
                            typeToIntersect = getIntersectionType([typeToIntersect, exprType]);
                        }
                        else
                        {
                            typeToIntersect = exprType;
                        }
                    }
                }
            }
            if (!hasSpreadAnyType)
            {
                if (attributesTable.Len() != 0)
                {
                    spread = getSpreadType(spread, createJsxAttributesType(), attributesSymbol, objectFlags, false /*readonly*/);
                }
            }
        }
        static bool parentHasSemanticJsxChildren(Node openingLikeElement)
        {
            // Handle children attribute
            var parent = openingLikeElement.Parent;
            if (parent == null)
            {
                return false;
            }
            Node[] children = null;

            if (AstUtil.IsJsxElement(parent))
            {
                // We have to check that openingElement of the parent is the one we are visiting as this may not be true for selfClosingElement
                if (parent.AsJsxElement().OpeningElement == openingLikeElement)
                {
                    children = parent.Children().Nodes;
                }
            }
            else if (AstUtil.IsJsxFragment(parent))
            {
                if (parent.AsJsxFragment().OpeningFragment == openingLikeElement)
                {
                    children = parent.Children().Nodes;
                }
            }
            return len(AstUtil.GetSemanticJsxChildren(children)) != 0;
        }
        if (parentHasSemanticJsxChildren(openingLikeElement))
        {
            var childTypes = checkJsxChildren(openingLikeElement.Parent, checkMode);
            if (!hasSpreadAnyType && jsxChildrenPropertyName != AstUtil.InternalSymbolNameMissing && jsxChildrenPropertyName != "")
            {
                // Error if there is a attribute named "children" explicitly specified and children element.
                // This is because children element will overwrite the value from attributes.
                // Note: we will not warn "children" attribute overwritten if "children" attribute is specified in object spread.
                if (explicitlySpecifyChildrenAttribute)
                {
                    error(attributeParent, Diagnostics.X_0_are_specified_twice_The_attribute_named_0_will_be_overwritten, jsxChildrenPropertyName);
                }
                Type childrenContextualType = null;
                if (AstUtil.IsJsxOpeningElement(openingLikeElement))
                {
                    var contextualType = getApparentTypeOfContextualType(openingLikeElement.Attributes(), ContextFlags.None);
                    if (contextualType != null)
                    {
                        childrenContextualType = getTypeOfPropertyOfContextualType(contextualType, jsxChildrenPropertyName);
                    }
                }
                // If there are children in the body of JSX element, create dummy attribute "children" with the union of children types so that it will pass the attribute checking process
                var childrenPropSymbol = newSymbol(SymbolFlags.Property, jsxChildrenPropertyName);
                var links = valueSymbolLinks.Get(childrenPropSymbol);
                if (len(childTypes) == 1)
                {
                    links.resolvedType = childTypes[0];
                }
                else if (childrenContextualType != null && someType(childrenContextualType, isTupleLikeType))
                {
                    links.resolvedType = createTupleType(childTypes);
                }
                else
                {
                    links.resolvedType = createArrayType(getUnionType(childTypes));
                }
                // Fake up a property declaration for the children
                childrenPropSymbol.SetValueDeclaration(factory.NewPropertySignatureDeclaration(null, factory.NewIdentifier(jsxChildrenPropertyName), null /*postfixToken*/, null /*type*/, null /*initializer*/));
                childrenPropSymbol.ValueDeclaration().Parent = attributeParent;
                childrenPropSymbol.ValueDeclaration().AsPropertySignatureDeclaration().Symbol = childrenPropSymbol;
                var childPropMap = AstUtil.NewSymbolTable();
                childPropMap.Set(jsxChildrenPropertyName, childrenPropSymbol);
                spread = getSpreadType(spread, newAnonymousType(attributesSymbol, childPropMap, null, null, null), attributesSymbol, objectFlags | getPropagatingFlagsOfTypes(childTypes, TypeFlags.None), false /*readonly*/);
            }
        }
        if (hasSpreadAnyType)
        {
            return anyType;
        }
        if (typeToIntersect != null)
        {
            if (spread != emptyJsxObjectType)
            {
                return getIntersectionType([typeToIntersect, spread]);
            }
            return typeToIntersect;
        }
        if (spread == emptyJsxObjectType)
        {
            return createJsxAttributesType();
        }
        return spread;
    }

    internal Type checkJsxAttribute(Node node, CheckMode checkMode)
    {
        if (node.Initializer() != null)
        {
            return checkExpressionForMutableLocation(node.Initializer(), checkMode);
        }
        // <Elem attr /> is sugar for <Elem attr={true} />
        return trueType;
    }

    internal Type[] checkJsxChildren(Node node, CheckMode checkMode)
    {
        List<Type> childTypes = null;
        foreach (var child in node.Children().Nodes)
        {
            // In React, JSX text that contains only whitespaces will be ignored so we don't want to type-check that
            // because then type of children property will have constituent of string type.
            if (AstUtil.IsJsxText(child))
            {
                if (!child.AsJsxText().ContainsOnlyTriviaWhiteSpaces)
                {
                    (childTypes ??= new()).Add(stringType);
                }
            }
            else if (AstUtil.IsJsxExpression(child) && child.Expression() == null)
            {
                // empty jsx expressions don't *really* count as present children
                continue;
            }
            else
            {
                (childTypes ??= new()).Add(checkExpressionForMutableLocation(child, checkMode));
            }
        }
        return childTypes?.ToArray();
    }
}
